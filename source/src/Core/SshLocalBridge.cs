using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

// SSH.NET connects through a one-use authenticated SOCKS5 port, which only
// permits the previously selected literal IP address and TCP port. The
// external socket is always created by LocalLink on the reviewed adapter.
internal sealed class SshLocalBridge:IAsyncDisposable
{
    private readonly Socket listener;
    private readonly LocalLink link;
    private readonly IPAddress peer;
    private readonly int port;
    private readonly Func<bool> allowed;
    private readonly CancellationTokenSource stop;
    private readonly Task relay,guard;
    private readonly byte[] credentialHash;
    private int disposed;
    internal int ProxyPort{get;}
    internal string User{get;}="mtdl";
    internal string Password{get;}=Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));
    internal SshLocalBridge(LocalLink link,IPAddress peer,int port,Func<bool> allowed,CancellationToken owner)
    {
        OfflineTestGuard.RequireLive("Selected SSH connection");
        this.link=link;this.peer=peer;this.port=port;this.allowed=allowed;
        credentialHash=SHA256.HashData(Encoding.ASCII.GetBytes(User+":"+Password));
        stop=CancellationTokenSource.CreateLinkedTokenSource(owner);
        listener=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
        try{listener.ExclusiveAddressUse=true;listener.Bind(new IPEndPoint(IPAddress.Loopback,0));listener.Listen(2);}
        catch{listener.Dispose();stop.Dispose();throw;}
        ProxyPort=((IPEndPoint)listener.LocalEndPoint!).Port;
        relay=Task.Run(Relay);guard=Task.Run(Guard);
    }
    private bool Allowed()=>!stop.IsCancellationRequested && allowed() && link.Available();
    private async Task Guard()
    {
        try{while(Allowed())await Task.Delay(750,stop.Token).ConfigureAwait(false);}
        catch(OperationCanceledException){}
        finally{await stop.CancelAsync().ConfigureAwait(false);}
    }
    private static async Task<byte[]> Read(Stream stream,int count,CancellationToken token)
    {byte[] value=new byte[count];await stream.ReadExactlyAsync(value,token).ConfigureAwait(false);return value;}
    private async Task<bool> Authenticate(Stream stream,CancellationToken token)
    {
        byte[] greeting=await Read(stream,2,token).ConfigureAwait(false);
        if(greeting[0]!=5 || greeting[1]==0)return false;
        byte[] choices=await Read(stream,greeting[1],token).ConfigureAwait(false);
        if(!choices.Contains((byte)2)){await stream.WriteAsync(new byte[]{5,255},token).ConfigureAwait(false);return false;}
        await stream.WriteAsync(new byte[]{5,2},token).ConfigureAwait(false);
        byte[] header=await Read(stream,2,token).ConfigureAwait(false);
        if(header[0]!=1 || header[1]==0)return false;
        byte[] user=await Read(stream,header[1],token).ConfigureAwait(false);
        int size=(await Read(stream,1,token).ConfigureAwait(false))[0];
        byte[] password=await Read(stream,size,token).ConfigureAwait(false);
        byte[] credential=[..user,(byte)':',..password];
        bool valid;
        try{valid=CryptographicOperations.FixedTimeEquals(SHA256.HashData(credential),credentialHash);}
        finally{CryptographicOperations.ZeroMemory(password);CryptographicOperations.ZeroMemory(credential);}
        await stream.WriteAsync(new byte[]{1,valid?(byte)0:(byte)1},token).ConfigureAwait(false);return valid;
    }
    private async Task<bool> Target(Stream stream,CancellationToken token)
    {
        byte[] header=await Read(stream,4,token).ConfigureAwait(false);
        if(header[0]!=5 || header[1]!=1 || header[2]!=0)return false;
        IPAddress? address=null;
        if(header[3] is 1 or 4)
            address=new IPAddress(await Read(stream,header[3]==1?4:16,token).ConfigureAwait(false));
        else if(header[3]==3)
        {
            int length=(await Read(stream,1,token).ConfigureAwait(false))[0];
            IPAddress.TryParse(Encoding.UTF8.GetString(await Read(stream,length,token).ConfigureAwait(false)),out address);
        }
        else return false;
        var targetPort=BinaryPrimitives.ReadUInt16BigEndian(await Read(stream,2,token).ConfigureAwait(false));
        return address!=null && targetPort==port && link.IsPeer(address,peer);
    }
    private static Task Reply(Stream stream,byte status,CancellationToken token)=>
        stream.WriteAsync(new byte[]{5,status,0,1,127,0,0,1,0,0},token).AsTask();
    private async Task Relay()
    {
        try
        {
            for(int attempt=0;attempt<8 && Allowed();attempt++)
            {
                using var socket=await listener.AcceptAsync(stop.Token).ConfigureAwait(false);
                if(socket.RemoteEndPoint is not IPEndPoint endpoint || !IPAddress.IsLoopback(endpoint.Address))continue;
                using var local=new NetworkStream(socket,false);
                using var setup=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);setup.CancelAfter(TimeSpan.FromSeconds(8));
                try
                {
                    if(!await Authenticate(local,setup.Token).ConfigureAwait(false))continue;
                    if(!await Target(local,setup.Token).ConfigureAwait(false))
                    {await Reply(local,2,setup.Token).ConfigureAwait(false);continue;}
                    if(!Allowed())break;
                    using var remote=await link.Connect(peer,port,setup.Token).ConfigureAwait(false);
                    await Reply(local,0,setup.Token).ConfigureAwait(false);
                    listener.Dispose();
                    using var pumps=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                    var toRemote=local.CopyToAsync(remote,65536,pumps.Token);
                    var toLocal=remote.CopyToAsync(local,65536,pumps.Token);
                    await Task.WhenAny(toRemote,toLocal).ConfigureAwait(false);
                    await pumps.CancelAsync().ConfigureAwait(false);
                    await Task.WhenAll(toRemote,toLocal).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                    return;
                }
                catch(OperationCanceledException)when(!stop.IsCancellationRequested){}
                catch(IOException)when(!stop.IsCancellationRequested){}
                catch(SocketException)when(!stop.IsCancellationRequested){}
            }
        }
        catch(OperationCanceledException){}
        catch(ObjectDisposedException){}
        finally{listener.Dispose();await stop.CancelAsync().ConfigureAwait(false);}
    }
    public async ValueTask DisposeAsync()
    {
        if(Interlocked.Exchange(ref disposed,1)!=0)return;
        await stop.CancelAsync().ConfigureAwait(false);listener.Dispose();
        await relay.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);await guard.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        CryptographicOperations.ZeroMemory(credentialHash);stop.Dispose();
    }
}
