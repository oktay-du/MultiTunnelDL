using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace MultiTunnelDL.Core;

internal static class KdeConnectDiscovery
{
    internal static async Task<PrivateMediaDiscovered[]> Listen(LocalLink link,int seconds,Func<bool> allowed,CancellationToken owner)
    {
        OfflineTestGuard.RequireLive("Local KDE Connect device detection");
        link.RequireAvailable();
        if(!allowed())throw new IOException(I18n.Diagnostic("KDE Connect device recognition has been revoked.", "ae97ebfd9fc7"));
        using var socket=link.NewSocket(SocketType.Dgram,ProtocolType.Udp);
        socket.ExclusiveAddressUse=true;
        socket.SetSocketOption(link.IsIpv6?SocketOptionLevel.IPv6:SocketOptionLevel.IP,SocketOptionName.PacketInformation,true);
        var endpoint=new IPEndPoint(link.IsIpv6?IPAddress.IPv6Any:IPAddress.Any,KdeConnectWire.MinPort);
        socket.Bind(endpoint);
        using var duration=CancellationTokenSource.CreateLinkedTokenSource(owner);
        duration.CancelAfter(TimeSpan.FromSeconds(seconds));
        var token=duration.Token;
        var results=new Dictionary<(string Id,string Peer,int Port),PrivateMediaDiscovered>();
        var buffer=new byte[8192];
        try
        {
            while(allowed()&&!token.IsCancellationRequested)
            {
                var received=await socket.ReceiveMessageFromAsync(buffer.AsMemory(),SocketFlags.None,endpoint,token).ConfigureAwait(false);
                if(received.RemoteEndPoint is not IPEndPoint sender||received.PacketInformation.Interface!=link.Index||
                    !link.IsPeer(sender.Address)||(received.SocketFlags&SocketFlags.Truncated)!=0)continue;
                try
                {
                    var packet=KdeConnectWire.Parse(buffer.AsSpan(0,received.ReceivedBytes).ToArray());
                    long protocol=packet.Number("protocolVersion"),port=packet.Number("tcpPort");
                    if(protocol is not (7 or 8)||port is <KdeConnectWire.MinPort or >KdeConnectWire.MaxPort)continue;
                    string id=KdeConnectWire.ValidateIdentity(packet,protocol:(int)protocol);
                    string name=TvLibrary.Title(packet.Text("deviceName"),100);
                    if(name.Length==0)name="KDE Connect · "+id[..8];
                    string peer=link.Peer(sender.Address.ToString()).ToString();
                    var key=(id,peer,(int)port);
                    if(results.Count<64||results.ContainsKey(key))
                        results[key]=new("kde-connect",name,peer,(int)port,link.View.Address,link.View.Id,
                            "kdeconnect.identity",DeviceId:id,Mode:protocol.ToString(),RequiresTls:true);
                }
                catch(Exception error)when(error is IOException or JsonException or FormatException or ArgumentException){}
            }
        }
        catch(OperationCanceledException)when(!owner.IsCancellationRequested){}
        owner.ThrowIfCancellationRequested();
        if(!allowed()||!link.Available())throw new IOException(I18n.Diagnostic("KDE Connect device detection has been terminated.", "eff262428ab9"));
        return results.Values.ToArray();
    }
}
