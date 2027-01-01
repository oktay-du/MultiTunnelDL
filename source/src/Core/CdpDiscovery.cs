using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

public sealed record CdpDiscoveryRequest(string Adapter,string? AdapterId=null,int Seconds=6,string? Peer=null,bool Confirm=false);
public sealed record CdpPeer(string Address,int Port,string Name,string DeviceType,bool Proximal);

internal static class CdpDiscovery
{
    private const int PresencePort=5050;
    internal const int TransferPort=5040;
    private static byte[] Packet(byte[] body)=>CdpWire.Plain(new(CdpWire.Discovery,0,0,0,0,1,0,0,new()),body);
    private static CdpWire.Reader Parse(byte[] bytes)
    {
        var frame=CdpWire.DecodePlain(bytes);var header=frame.Header;
        if(header.Type!=CdpWire.Discovery || header.Flags!=0 || header.SessionId!=0 || header.Channel!=0 || header.Parts!=1)
            throw CdpWire.Invalid();
        return new(frame.Payload);
    }
    private static IPAddress Broadcast(LocalLink link)
    {
        uint value=BinaryPrimitives.ReadUInt32BigEndian(link.Address.GetAddressBytes());
        if(link.IsIpv6 || link.View.PrefixLength>=31)throw new FormatException(I18n.Diagnostic("For UDP broadcast, select a local IPv4 adapter.", "8b42c83279b0"));
        uint mask=uint.MaxValue>>link.View.PrefixLength;
        return new IPAddress(CdpWire.U32(value|mask));
    }
    private static Socket Open(LocalLink link,bool receiveBroadcast)
    {
        if(link.IsIpv6)throw new FormatException(I18n.Diagnostic("Windows near range detection via UDP requires an IPv4 adapter.", "58a08becf717"));
        var socket=link.NewSocket(SocketType.Dgram,ProtocolType.Udp);
        try
        {
            socket.ExclusiveAddressUse=true;socket.EnableBroadcast=true;
            socket.SetSocketOption(SocketOptionLevel.IP,SocketOptionName.PacketInformation,true);
            socket.Bind(new IPEndPoint(receiveBroadcast?IPAddress.Any:link.Address,PresencePort));
            return socket;
        }
        catch(SocketException error)
        {
            socket.Dispose();
            if(error.SocketErrorCode==SocketError.AddressAlreadyInUse || error.SocketErrorCode==SocketError.AccessDenied)
                throw new IOException(I18n.Diagnostic("The UDP port 5050 is occupied by another service, and the manual device address can still be used.", "6f5a20348f6b"),error);
            throw;
        }
        catch{socket.Dispose();throw;}
    }
    internal static async Task<CdpPeer[]> Discover(LocalLink link,IPAddress? expected,int seconds,Func<bool> allowed,CancellationToken owner)
    {
        OfflineTestGuard.RequireLive("Windows-Nahbereichssuche");
        link.RequireAvailable();if(!allowed())throw new IOException(I18n.Diagnostic("Nearby sharing device search has been revoked.", "ffa6f7230b15"));
        using var socket=Open(link,false);
        using var cancel=CancellationTokenSource.CreateLinkedTokenSource(owner);cancel.CancelAfter(TimeSpan.FromSeconds(seconds));
        var token=cancel.Token;var target=new IPEndPoint(expected??Broadcast(link),PresencePort);
        byte[] request=Packet([0]),buffer=new byte[2048];var found=new Dictionary<string,CdpPeer>(StringComparer.Ordinal);
        var any=new IPEndPoint(IPAddress.Any,0);
        async Task Send()
        {
            while(!token.IsCancellationRequested && allowed() && link.Available())
            {
                await socket.SendToAsync(request.AsMemory(),SocketFlags.None,target,token).ConfigureAwait(false);
                await Task.Delay(800,token).ConfigureAwait(false);
            }
        }
        var send=Send();
        try
        {
            while(allowed() && found.Count<128 && !token.IsCancellationRequested)
            {
                var packet=await socket.ReceiveMessageFromAsync(buffer.AsMemory(),SocketFlags.None,any,token).ConfigureAwait(false);
                if(packet.PacketInformation.Interface!=link.Index || (packet.SocketFlags&SocketFlags.Truncated)!=0 ||
                    packet.RemoteEndPoint is not IPEndPoint remote || remote.Port!=PresencePort || !link.IsPeer(remote.Address,expected))continue;
                try
                {
                    var response=Parse(buffer.AsSpan(0,packet.ReceivedBytes).ToArray());
                    if(response.Byte()!=1)continue;
                    int mode=response.U16(),device=response.U16();string name=TvLibrary.Title(response.Text(256),100);
                    if(mode!=1 || name.Length==0 || response.Remaining is <36 or >80)continue;
                    // Hashes and optional identity fields are intentionally not
                    // retained by the discovery UI. The connection proves its key.
                    string type=device switch{1=>"Xbox",6=>"iPhone",7=>"iPad",8=>"Android",9=>"Windows",
                        11=>"Windows Phone",12=>"Linux",13=>"Windows IoT",14=>"Surface Hub",15=>"Windows Laptop",16=>"Windows Tablet",_=>"Device"};
                    found[remote.Address.ToString()]=new(remote.Address.ToString(),TransferPort,name,type,true);
                }
                catch(IOException){}
            }
        }
        catch(OperationCanceledException)when(!owner.IsCancellationRequested){}
        finally
        {
            await cancel.CancelAsync().ConfigureAwait(false);
            await send.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
        owner.ThrowIfCancellationRequested();return found.Values.OrderBy(peer=>peer.Name,StringComparer.CurrentCultureIgnoreCase).ToArray();
    }
    internal static async Task Advertise(LocalLink link,IPAddress sender,CdpIdentity identity,string name,
        Func<bool> allowed,Action<string> report,CancellationToken token)
    {
        OfflineTestGuard.RequireLive("Windows near-range visibility");
        try
        {
            using var socket=Open(link,true);
            var body=new CdpWire.Writer();body.Byte(1);body.U16(1);body.U16(9);body.Text(name);
            byte[] salt=RandomNumberGenerator.GetBytes(4);body.Bytes(salt);
            body.Bytes(SHA256.HashData(AirPlayHapCrypto.Join(salt,Convert.FromBase64String(identity.DeviceId))));
            byte[] reply=Packet(body.Finish()),buffer=new byte[2048];var any=new IPEndPoint(IPAddress.Any,0);long last=0;
            report("available");
            while(allowed() && !token.IsCancellationRequested)
            {
                var packet=await socket.ReceiveMessageFromAsync(buffer.AsMemory(),SocketFlags.None,any,token).ConfigureAwait(false);
                if(packet.PacketInformation.Interface!=link.Index || (packet.SocketFlags&SocketFlags.Truncated)!=0 ||
                    packet.RemoteEndPoint is not IPEndPoint peer || peer.Port!=PresencePort || !link.IsPeer(peer.Address,sender))continue;
                try
                {
                    var request=Parse(buffer.AsSpan(0,packet.ReceivedBytes).ToArray());
                    if(request.Byte()!=0 || request.Remaining!=0 || Environment.TickCount64-last<150 || !allowed())continue;
                    await socket.SendToAsync(reply.AsMemory(),SocketFlags.None,peer,token).ConfigureAwait(false);last=Environment.TickCount64;
                }
                catch(IOException){}
            }
        }
        catch(Exception error)when(error is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {if(allowed() && !token.IsCancellationRequested)report("unavailable");}
    }
}
