using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record DacpPairRequest(string Profile,string Name="MultiTunnelDL",bool Announce=true,int Minutes=3,bool Confirm=false);
public sealed record DacpPairStatus(string? Id=null,string State="idle",string? Profile=null,DateTimeOffset? Until=null,int Port=0,
    string Discovery="off",int Rejected=0,string? Issue=null);
public sealed record DacpPairAccess(string Id,bool Confirm=false);
public sealed record DacpPairSecret(string Name,string Pin,DateTimeOffset Until);
public sealed record DacpPairStop(string Id,bool Confirm=false);

internal sealed class DacpPairing:IAsyncDisposable
{
    private readonly LocalLink link;
    private readonly IPAddress peer;
    private readonly Socket listener;
    private readonly string name,pin,code,credential,remoteId;
    private readonly bool announce;
    private readonly Func<bool> allowed;
    private readonly Func<string,bool> remember;
    private readonly CancellationTokenSource stop;
    private readonly object gate=new();
    private DacpPairStatus status;
    private Task work=Task.CompletedTask;
    private bool started,disposed;
    internal string Id{get;}=Guid.NewGuid().ToString("N");
    internal bool Active=>!disposed&&!stop.IsCancellationRequested&&!work.IsCompleted;
    internal DacpPairing(DacpPairRequest request,LocalLink link,IPAddress peer,Func<bool> allowed,Func<string,bool> remember,CancellationToken owner)
    {
        OfflineTestGuard.RequireLive("DACP device coupling");
        this.link=link;this.peer=peer;this.allowed=allowed;this.remember=remember;name=request.Name;announce=request.Announce;
        pin=RandomNumberGenerator.GetInt32(10000).ToString("D4",CultureInfo.InvariantCulture);
        code=Convert.ToHexString(RandomNumberGenerator.GetBytes(8));
        credential=Convert.ToHexString(RandomNumberGenerator.GetBytes(8));
        remoteId=Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(20));
        stop=CancellationTokenSource.CreateLinkedTokenSource(owner);stop.CancelAfter(TimeSpan.FromMinutes(request.Minutes));
        try
        {
            listener=link.NewSocket(SocketType.Stream,ProtocolType.Tcp);
            try{listener.Bind(new IPEndPoint(link.Address,0));listener.Listen(4);}
            catch{listener.Dispose();throw;}
        }
        catch{stop.Dispose();throw;}
        status=new(Id,"waiting",request.Profile,DateTimeOffset.UtcNow.AddMinutes(request.Minutes),((IPEndPoint)listener.LocalEndPoint!).Port);
    }
    internal void Start(){if(started)throw new InvalidOperationException();started=true;work=Run();}
    internal DacpPairStatus View(){lock(gate)return status;}
    private void Update(Func<DacpPairStatus,DacpPairStatus> update){lock(gate)status=update(status);}
    private bool Allowed()=>!stop.IsCancellationRequested&&allowed();
    internal DacpPairSecret Access(DacpPairAccess request)
    {
        if(!request.Confirm||request.Id!=Id||!Allowed()||!Active)throw new FormatException(I18n.Diagnostic("Expressly display the active DACP coupling PIN.", "40264193b3ac"));
        return new(name,pin,status.Until!.Value);
    }
    private static byte[] Tag(string type,byte[] data)
    {
        var result=new byte[8+data.Length];Encoding.ASCII.GetBytes(type).CopyTo(result,0);
        BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(4),(uint)data.Length);data.CopyTo(result,8);return result;
    }
    private byte[] Response()=>Tag("cmpa",AirPlayHapCrypto.Join(Tag("cmpg",Convert.FromHexString(credential)),
        Tag("cmnm",Encoding.UTF8.GetBytes(name)),Tag("cmty",Encoding.ASCII.GetBytes("iPhone"))));
    private bool Valid(string start)
    {
        string[] fields=start.Split(' ');
        if(fields.Length!=3||fields[0]!="GET"||fields[2] is not ("HTTP/1.1" or "HTTP/1.0")||
            !fields[1].StartsWith("/pair?",StringComparison.Ordinal))return false;
        var parameters=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach(string parameter in fields[1][6..].Split('&'))
        {
            int separator=parameter.IndexOf('=');
            if(separator<1||!parameters.TryAdd(parameter[..separator],Uri.UnescapeDataString(parameter[(separator+1)..])))return false;
        }
        if(!parameters.TryGetValue("pairingcode",out string? value)||value.Length!=32||!value.All(char.IsAsciiHexDigit)||
            !parameters.TryGetValue("servicename",out string? serviceName)||serviceName.Length is <1 or >64)return false;
        byte[] digest=MD5.HashData(AirPlayHapCrypto.Join(Encoding.ASCII.GetBytes(code),Encoding.Unicode.GetBytes(pin)));
        return CryptographicOperations.FixedTimeEquals(digest,Convert.FromHexString(value));
    }
    private async Task<bool> Client(Socket socket,CancellationToken token)
    {
        using var stream=new NetworkStream(socket,true);
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);limit.CancelAfter(TimeSpan.FromSeconds(5));
        var http=new AirDropHttp(stream,Allowed);
        try
        {
            var head=await http.ReadHead(limit.Token).ConfigureAwait(false);
            bool accepted=!head.Chunked&&(head.Length is null or 0)&&Valid(head.Start)&&Allowed();
            if(!accepted)
            {
                Update(old=>old with{Rejected=old.Rejected+1});
                await http.WriteHead("HTTP/1.1 403 Forbidden",new Dictionary<string,string>{{"Connection","close"},{"Content-Length","0"}},limit.Token).ConfigureAwait(false);
                return false;
            }
            byte[] response=Response();
            await http.WriteHead("HTTP/1.1 200 OK",new Dictionary<string,string>{{"Connection","close"},{"Content-Type","application/x-dmap-tagged"},
                {"Content-Length",response.Length.ToString(CultureInfo.InvariantCulture)}},limit.Token).ConfigureAwait(false);
            await stream.WriteAsync(response,limit.Token).ConfigureAwait(false);await stream.FlushAsync(limit.Token).ConfigureAwait(false);
            if(!remember(credential))throw new IOException(I18n.Diagnostic("DACP coupling could not be saved in the selected profile.", "d4cc7e19a584"));
            Update(old=>old with{State="paired"});return true;
        }
        catch(Exception error)when(error is IOException or FormatException or UnauthorizedAccessException or OperationCanceledException)
        {
            Update(old=>old with{Issue=error is OperationCanceledException?"Interconnection request expired.":TvLibrary.Title(error.Message,160)});return false;
        }
    }
    private async Task Run()
    {
        Task mdns=LocalServiceMdns.Advertise(link,"_touch-remote._tcp.local",remoteId+"._touch-remote._tcp.local",
            "mtdl-"+remoteId+".local",status.Port,["DvNm="+name,"RemV=10000","DvTy=iPod","RemN=Remote","txtvers=1","Pair="+code],
            announce?null:peer,Allowed,value=>Update(old=>old with{Discovery=value}),stop.Token);
        async Task Guard()
        {
            try{while(Allowed()&&link.Available())await Task.Delay(600,stop.Token).ConfigureAwait(false);}
            catch(OperationCanceledException){}
            finally{if(!stop.IsCancellationRequested)await stop.CancelAsync().ConfigureAwait(false);}
        }
        Task guard=Guard();
        try
        {
            while(Allowed()&&View().Rejected<5)
            {
                Socket socket=await listener.AcceptAsync(stop.Token).ConfigureAwait(false);
                if(socket.RemoteEndPoint is not IPEndPoint endpoint||!link.IsPeer(endpoint.Address,peer)){socket.Dispose();continue;}
                if(await Client(socket,stop.Token).ConfigureAwait(false))return;
            }
            if(View().Rejected>=5)Update(old=>old with{State="failed",Issue="Too many invalid DACP coupling attempts."});
        }
        catch(OperationCanceledException){}
        catch(Exception error)when(error is IOException or SocketException or ObjectDisposedException)
        {if(Allowed())Update(old=>old with{State="failed",Issue=TvLibrary.Title(error.Message,160)});}
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);listener.Dispose();
            await Task.WhenAll(mdns,guard).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            Update(old=>old with{State=old.State is "paired" or "failed"?old.State:"closed",Discovery="off"});
        }
    }
    public async ValueTask DisposeAsync()
    {
        lock(gate){if(disposed)return;disposed=true;}
        await stop.CancelAsync().ConfigureAwait(false);
        listener.Dispose();await work.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);stop.Dispose();
    }
}
