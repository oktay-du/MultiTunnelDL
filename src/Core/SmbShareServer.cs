using System.Net;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

public sealed record SmbShareRequest(string Adapter,string Peer,string[]? Items=null,string[]? Paths=null,string[]? Folders=null,
    string? ReceiveDirectory=null,int Port=0,int Minutes=15,long MaximumBytes=1073741824,string Share="MultiTunnelDL",
    bool RequireEncryption=true,bool AllowLegacy=false,string? AdapterId=null,string? Revision=null,bool Confirm=false,bool Discovery=false,
    bool Multichannel=false,SmbChannelRoute[]? ChannelRoutes=null,SmbKerberosAccess? Kerberos=null,bool PackageUploads=false);
public sealed record SmbShareReview(string Revision,string Adapter,string AdapterId,string Peer,WebDavEntry[] Entries,int Port,int Minutes,
    bool Receive,long MaximumBytes,string Share,bool RequireEncryption,bool AllowLegacy,bool Discovery=false,
    bool Multichannel=false,SmbChannelRoute[]? ChannelRoutes=null,SmbKerberosAccess? Kerberos=null,bool PackageUploads=false);
public sealed record SmbKerberosAccess(string Service,string Principal,bool AllowWindowsAuthentication=false)
{
    internal string Host=>Service[5..].Split('@')[0];
    internal SmbKerberosAccess Validate()
    {
        string service=(Service??"").Trim(),principal=(Principal??"").Trim();
        if(!AllowWindowsAuthentication||!service.StartsWith("cifs/",StringComparison.OrdinalIgnoreCase)||service.Length>320||
            principal.Length is <3 or >256||!principal.Contains('@')||principal.Any(c=>char.IsControl(c)||char.IsWhiteSpace(c))||
            service.Any(c=>char.IsControl(c)||char.IsWhiteSpace(c)))
            throw new FormatException(I18n.Diagnostic("Kerberos service principal, allowed user principle and confirm Windows login.", "f52aaf532a09"));
        string[] parts=service[5..].Split('@');
        if(parts.Length>2||parts.Any(string.IsNullOrWhiteSpace)||IPAddress.TryParse(parts[0],out _)||
            Uri.CheckHostName(parts[0])!=UriHostNameType.Dns)
            throw new FormatException(I18n.Diagnostic("Provide a CIFS service name with optional Kerberos realm.", "dacc4fa2f96b"));
        return new("cifs/"+service[5..],principal,true);
    }
}
public sealed record SmbShareStatus(string? Id=null,string State="idle",string? Address=null,string? Peer=null,int Port=0,
    string? Share=null,DateTimeOffset? Until=null,int Files=0,int Sessions=0,long SentBytes=0,long ReceivedBytes=0,
    string? Dialect=null,string? Security=null,PrivateShareOffer? Offer=null,string? Issue=null,string? Discovery=null,
    SmbChannelView[]? Channels=null,PrivateSharePackage[]? Packages=null,bool PackageUploads=false);
public sealed record SmbShareCredentials(string Address,int Port,string Share,string User,string Domain,string Password,Guid ServerId,
    SmbChannelRoute[]? ChannelRoutes=null,SmbKerberosAccess? Kerberos=null)
{
    public override string ToString()=>"SMB-Freigabezugang";
}
public sealed record SmbShareAccess(string Id,bool Confirm=false);
public sealed record SmbShareStop(string Id,bool Confirm=false);

internal sealed class SmbShareServer:IAsyncDisposable
{
    private readonly object gate=new();
    private readonly Func<bool> allowed;
    private sealed record ReceiveRoute(LocalLink Link,IPAddress Peer,PrivateTcpPeerListener Listener,CancellationTokenSource Stop)
    {
        internal SmbChannelRoute View=>new(Link.View.Address,Peer.ToString(),Listener.Port,Link.View.Id);
        internal bool Available=>!Stop.IsCancellationRequested&&Link.Available();
    }
    private readonly List<ReceiveRoute> routes=[];
    private readonly SmbServerConnection.SessionRegistry registry=new();
    private readonly PrivateShareStore files;
    private readonly SmbShareCredentials credentials;
    private readonly byte[] passwordHash;
    private readonly CancellationTokenSource stop;
    private readonly SemaphoreSlim workers=new(4,4);
    private readonly HashSet<Task> sessions=[];
    private readonly Queue<DateTimeOffset> failures=[];
    private readonly bool requireEncryption,allowLegacy,multichannel;
    private readonly SmbKerberosAccess? kerberos;
    private readonly Task serve,guard,discovery;
    private SmbShareStatus status;
    private int disposed;
    internal string Id{get;}=Guid.NewGuid().ToString("N");
    internal bool Active=>Volatile.Read(ref disposed)==0&&!stop.IsCancellationRequested&&!serve.IsCompleted;
    internal SmbShareServer(SmbShareReview review,LocalLink link,IPAddress peer,string? directory,WebDavLocalEntry[] entries,
        Func<bool> allowed,Func<string,LocalSendIncomingFile,string,CancellationToken,LocalSendFileResult> publish,
        Action<PrivateShareReceipt> history,CancellationToken owner,Func<string,List<LocalSendFileResult>,CancellationToken,bool>? registerFolder=null)
    {
        OfflineTestGuard.RequireLive("Private SMB-Dateifreigabe");
        this.allowed=allowed;requireEncryption=review.RequireEncryption;allowLegacy=review.AllowLegacy;multichannel=review.Multichannel;kerberos=review.Kerberos;
        if(kerberos!=null){using var credential=new SmbAuthentication();}
        stop=CancellationTokenSource.CreateLinkedTokenSource(owner);stop.CancelAfter(TimeSpan.FromMinutes(review.Minutes));
        void Add(LocalLink path,IPAddress source,int port)
        {
            var listener=new PrivateTcpPeerListener(path,source,port);
            routes.Add(new(path,source,listener,CancellationTokenSource.CreateLinkedTokenSource(stop.Token)));
        }
        try
        {
            Add(link,peer,review.Port);
            foreach(var route in review.ChannelRoutes??[])
            {
                var path=LocalLink.Select(route.Adapter,route.AdapterId);
                Add(path,path.Peer(route.Peer),route.Port);
            }
        }
        catch
        {
            foreach(var route in routes){route.Listener.DisposeAsync().GetAwaiter().GetResult();route.Stop.Dispose();}
            stop.Dispose();throw;
        }
        var primary=routes[0];
        string server=SmbClient.ServerName(link.Address,null);
        string password=kerberos==null?Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24)):"";
        credentials=new(server,primary.Listener.Port,review.Share,kerberos?.Principal??"mtdl",kerberos==null?"MTDL":"",password,Guid.NewGuid(),
            routes.Skip(1).Select(route=>route.View).ToArray(),kerberos);
        passwordHash=kerberos==null?SmbNtlmServer.PasswordHash(password):[];
        status=new(Id,"active",server,peer.ToString(),primary.Listener.Port,review.Share,DateTimeOffset.UtcNow.AddMinutes(review.Minutes),
            entries.Count(item=>!item.Directory),PackageUploads:review.PackageUploads);
        files=new(entries,directory,review.MaximumBytes,peer.ToString(),Allowed,publish,history,
            bytes=>Update(old=>old with{ReceivedBytes=old.ReceivedBytes+bytes}),nested:review.PackageUploads,
            registerFolder:review.PackageUploads?registerFolder:null);
        serve=Task.Run(Serve);guard=Task.Run(Guard);
        discovery=review.Discovery?PrivateFileAdvertisement.Start(link,peer,"_smb",Id,primary.Listener.Port,
            ["path=/"+review.Share],()=>Allowed()&&primary.Available,value=>Update(old=>old with{Discovery=value}),primary.Stop.Token):Task.CompletedTask;
    }
    private bool Allowed()=>!stop.IsCancellationRequested&&allowed()&&routes.Any(route=>route.Available);
    private void Update(Func<SmbShareStatus,SmbShareStatus> change){lock(gate)status=change(status);}
    internal SmbShareStatus View(){var packages=files.Packages();lock(gate)return status with{Offer=files.Offer,Files=files.Files,Packages=packages,
        Channels=routes.Select(route=>new SmbChannelView(route.View,route.Available?"listening":"disconnected")).ToArray()};}
    internal SmbShareCredentials Access(SmbShareAccess request)
    {
        if(request.Id!=Id||!request.Confirm||!Active||!Allowed())throw new FormatException(I18n.Diagnostic("Confirm access to active SMB release.", "04096c9f80e3"));
        return credentials;
    }
    internal bool Approve(PrivateShareApproval request)=>request.Id==Id&&files.Approve(request);
    private async Task Guard()
    {
        try
        {
            while(Allowed())
            {
                foreach(var route in routes)
                    if(!route.Available&&!route.Stop.IsCancellationRequested)
                        await route.Stop.CancelAsync().ConfigureAwait(false);
                await Task.Delay(750,stop.Token).ConfigureAwait(false);
            }
        }
        catch(OperationCanceledException){}
        finally{await stop.CancelAsync().ConfigureAwait(false);}
    }
    private bool CanAuthenticate()
    {
        lock(gate)
        {
            while(failures.TryPeek(out var oldest)&&DateTimeOffset.UtcNow-oldest>TimeSpan.FromMinutes(1))failures.Dequeue();
            return failures.Count<8;
        }
    }
    private async Task Handle(Stream stream,ReceiveRoute route)
    {
        await using var connectionStream=stream;
        using var connection=new SmbServerConnection(stream,files,credentials.Share,kerberos?.Host??SmbClient.ServerName(route.Link.Address,null),credentials.ServerId,credentials.User,
            passwordHash,requireEncryption,allowLegacy,()=>Allowed()&&route.Available,bytes=>Update(old=>old with{SentBytes=old.SentBytes+bytes}),
            (dialect,security)=>Update(old=>old with{Dialect=dialect,Security=security,Issue=null}),registry,multichannel,
            ()=>routes.Where(value=>value.Available&&value.Listener.Port==445).Select(value=>value.Link.View).DistinctBy(value=>value.Address).ToArray(),kerberos);
        Update(old=>old with{Sessions=old.Sessions+1});
        try
        {
            if(!CanAuthenticate())return;
            await connection.Run(route.Stop.Token).ConfigureAwait(false);
        }
        catch(OperationCanceledException)when(route.Stop.IsCancellationRequested){}
        catch(Exception error)when(error is IOException or OperationCanceledException or CryptographicException)
        {
            if(Allowed())Update(old=>old with{Issue=connection.Authenticated?"SMB connection terminated.":"SMB login or connection setup failed."});
        }
        finally
        {
            if(!connection.Authenticated)lock(gate)if(failures.Count<8)failures.Enqueue(DateTimeOffset.UtcNow);
            Update(old=>old with{Sessions=Math.Max(0,old.Sessions-1)});workers.Release();
        }
    }
    private async Task ServeRoute(ReceiveRoute route)
    {
        try
        {
            while(Allowed()&&route.Available)
            {
                Stream stream;
                stream=await route.Listener.Accept(route.Stop.Token).ConfigureAwait(false);
                if(!workers.Wait(0)){await stream.DisposeAsync().ConfigureAwait(false);continue;}
                var session=Task.Run(()=>Handle(stream,route));
                lock(gate){sessions.RemoveWhere(task=>task.IsCompleted);sessions.Add(session);}
            }
        }
        catch(OperationCanceledException){}
        catch(Exception error)when(error is IOException or System.Net.Sockets.SocketException)
        {Update(old=>old with{Issue="An SMB connection path was terminated."});}
        finally
        {
            await route.Stop.CancelAsync().ConfigureAwait(false);await route.Listener.DisposeAsync().ConfigureAwait(false);
        }
    }
    private async Task Serve()
    {
        try{await Task.WhenAll(routes.Select(ServeRoute)).ConfigureAwait(false);}
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);
            Task[] active;lock(gate)active=sessions.ToArray();
            await Task.WhenAll(active).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            Update(old=>old with{State="closed"});
        }
    }
    public async ValueTask DisposeAsync()
    {
        if(Interlocked.Exchange(ref disposed,1)!=0)return;
        await stop.CancelAsync().ConfigureAwait(false);
        await serve.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);await guard.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await discovery.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        foreach(var route in routes)route.Stop.Dispose();
        files.Dispose();workers.Dispose();CryptographicOperations.ZeroMemory(passwordHash);stop.Dispose();
    }
}
