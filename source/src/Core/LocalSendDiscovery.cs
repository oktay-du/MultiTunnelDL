using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record LocalSendDiscoveryRequest(string Adapter,int Port=53317,int Seconds=8,bool Announce=true,bool Confirm=false,string? AdapterId=null);
public sealed record LocalSendFoundPeer(string Address,int Port,string Name,string Version,string? Fingerprint,string Method);

internal static class LocalSendDiscovery
{
    private static readonly IPAddress Group=IPAddress.Parse("224.0.0.167");
    private sealed record Interface(int Index,int Prefix);
    private static Interface FindInterface(IPAddress ip,string? adapterId)
    {
        var candidates=new List<Interface>();
        OfflineTestGuard.RequireLive();
        foreach(var adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            if(adapter.OperationalStatus!=OperationalStatus.Up || !adapter.SupportsMulticast ||
                (adapterId!=null&&!adapter.Id.Equals(adapterId,StringComparison.OrdinalIgnoreCase)))continue;
            var props=adapter.GetIPProperties();
            if(props.GetIPv4Properties() is not {} ipv4)continue;
            foreach(var address in props.UnicastAddresses)
                if(address.Address.Equals(ip) && address.PrefixLength is >0 and <=32)
                    candidates.Add(new(ipv4.Index,address.PrefixLength));
        }
        if(candidates.Count!=1 || candidates[0].Index<=0)
            throw new IOException(I18n.Diagnostic("The private IPv4 address does not belong to a unique active home network adapter.", "8b95c47966b4"));
        return candidates[0];
    }
    private static bool SameSubnet(IPAddress adapter,IPAddress peer,int prefix)
    {
        if(!TunerConfig.PrivateAddress(peer) || adapter.Equals(peer))return false;
        var left=adapter.GetAddressBytes();var right=peer.GetAddressBytes();
        for(int i=0;i<left.Length;i++)
        {
            int bits=Math.Clamp(prefix-i*8,0,8);
            if(bits>0 && ((left[i]^right[i])>>(8-bits))!=0)return false;
        }
        return true;
    }
    internal static async Task<LocalSendFoundPeer[]> Find(LocalSendDiscoveryRequest request,Func<bool> allowed,CancellationToken token)
    {
        OfflineTestGuard.RequireLive("LocalSend device detection");
        if(!request.Confirm || !IPAddress.TryParse(request.Adapter,out var adapter) || !TunerConfig.PrivateAddress(adapter) ||
            request.Port is <1 or >65535 || request.Seconds is <2 or >15)
            throw new FormatException(I18n.Diagnostic("Confirm device search on a specific private adapter for 2 to 15 seconds.", "6b633966fff0"));
        if(!allowed())throw new IOException(I18n.Diagnostic("The device recognition was revoked.", "98bd97ef2d28"));
        var binding=FindInterface(adapter,request.AdapterId);
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(request.Seconds));
        var ct=timeout.Token;
        var peers=new ConcurrentDictionary<string,LocalSendFoundPeer>(StringComparer.Ordinal);
        OfflineTestGuard.RequireLive();
        using var udp=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp){ExclusiveAddressUse=true};
        udp.SetSocketOption(SocketOptionLevel.IP,SocketOptionName.PacketInformation,true);
        udp.Bind(new IPEndPoint(IPAddress.Any,request.Port));
        var membership=new MulticastOption(Group,adapter);
        udp.SetSocketOption(SocketOptionLevel.IP,SocketOptionName.AddMembership,membership);
        using var own=request.Announce?LocalSendProtocol.Certificate(adapter):null;
        OfflineTestGuard.RequireLive();
        var listener=request.Announce?new TcpListener(adapter,0):null;
        string ownFingerprint=own==null?"":LocalSendProtocol.Fingerprint(own);
        bool PeerAllowed(IPAddress ip)=>SameSubnet(adapter,ip,binding.Prefix);
        void Save(IPAddress ip,JsonElement data,string method)
        {
            if(!PeerAllowed(ip) || data.ValueKind!=JsonValueKind.Object ||
                !StringComparer.OrdinalIgnoreCase.Equals(LocalSendProtocol.String(data,"protocol"),"https") ||
                !data.TryGetProperty("port",out var port) || port.ValueKind!=JsonValueKind.Number ||
                !port.TryGetInt32(out int number) || number is <1 or >65535)return;
            string? version=LocalSendProtocol.String(data,"version");
            if(!LocalSendProtocol.Version2(version))return;
            string name=TvLibrary.Title(LocalSendProtocol.String(data,"alias"),100);
            string? fingerprint=LocalSendProtocol.String(data,"fingerprint");
            if(name=="" || fingerprint==ownFingerprint)return;
            if(fingerprint is not {Length:64} || !fingerprint.All(char.IsAsciiHexDigit))fingerprint=null;
            string key=ip+":"+number;
            if(peers.Count>=64 && !peers.ContainsKey(key))return;
            peers[key]=new(ip.ToString(),number,name,version!,fingerprint?.ToLowerInvariant(),method);
        }
        async Task ListenUdp()
        {
            var buffer=new byte[8192];
            while(!ct.IsCancellationRequested)
            {
                var packet=await udp.ReceiveMessageFromAsync(buffer.AsMemory(),SocketFlags.None,new IPEndPoint(IPAddress.Any,0),ct).ConfigureAwait(false);
                if(packet.PacketInformation.Interface!=binding.Index || packet.RemoteEndPoint is not IPEndPoint peer ||
                    !PeerAllowed(peer.Address) || (packet.SocketFlags&SocketFlags.Truncated)!=0 ||
                    (!packet.PacketInformation.Address.Equals(Group) && !packet.PacketInformation.Address.Equals(adapter)))continue;
                try
                {
                    using var json=JsonDocument.Parse(buffer.AsMemory(0,packet.ReceivedBytes),new JsonDocumentOptions{MaxDepth=8});
                    Save(peer.Address,json.RootElement,"multicast");
                }
                catch(JsonException){}
            }
        }
        async Task Register(TcpClient connection,int localPort)
        {
            using(connection)
            using(var idle=CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                idle.CancelAfter(TimeSpan.FromSeconds(3));
                if(connection.Client.RemoteEndPoint is not IPEndPoint peer || !PeerAllowed(peer.Address))return;
                using var stream=new SslStream(connection.GetStream(),leaveInnerStreamOpen:false);
                try
                {
                    await stream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                    {
                        ServerCertificate=own!,EnabledSslProtocols=SslProtocols.Tls12|SslProtocols.Tls13,
                        CertificateRevocationCheckMode=X509RevocationMode.NoCheck
                    },idle.Token).ConfigureAwait(false);
                    var first=new byte[1];await stream.ReadExactlyAsync(first,idle.Token).ConfigureAwait(false);
                    string header=await AppGateway.ReadHeader(stream,first[0],idle.Token).ConfigureAwait(false);
                    var message=LocalSendReceiver.Parse(header);
                    if(message.Method!="POST" || message.Path!="register" || message.Length>8192)
                    {await LocalSendReceiver.Reply(stream,404,null,idle.Token).ConfigureAwait(false);return;}
                    using var json=await LocalSendReceiver.ReadBody(stream,message,idle.Token).ConfigureAwait(false);
                    Save(peer.Address,json.RootElement,"registration");
                    await LocalSendReceiver.Reply(stream,200,LocalSendProtocol.Identity(own!,localPort),idle.Token).ConfigureAwait(false);
                }
                catch(Exception error)when(error is IOException or SocketException or AuthenticationException or
                    OperationCanceledException or FormatException or JsonException or ObjectDisposedException){}
            }
        }
        async Task ListenTcp(int port)
        {
            var pending=new List<Task>();
            try
            {
                while(!ct.IsCancellationRequested)
                {
                    foreach(var done in pending.Where(task=>task.IsCompleted).ToArray())
                    {pending.Remove(done);await done.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);}
                    if(pending.Count>=4){await Task.WhenAny(pending).ConfigureAwait(false);continue;}
                    var connection=await listener!.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                    pending.Add(Register(connection,port));
                }
            }
            finally {await Task.WhenAll(pending).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);}
        }
        async Task Watch()
        {
            while(!ct.IsCancellationRequested)
            {
                if(!allowed() || FindInterface(adapter,request.AdapterId)!=binding)throw new IOException(I18n.Diagnostic("The selected home network adapter has been changed or blocked.", "7964f1ca8111"));
                await Task.Delay(1000,ct).ConfigureAwait(false);
            }
        }
        Task? tcpTask=null,udpTask=null,watchTask=null;
        try
        {
            udpTask=ListenUdp();watchTask=Watch();
            if(listener!=null)
            {
                listener.Server.ExclusiveAddressUse=true;
                listener.Start(4);
                int localPort=((IPEndPoint)listener.LocalEndpoint).Port;
                tcpTask=ListenTcp(localPort);
                OfflineTestGuard.RequireLive();
                using var announce=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp);
                LocalSendProtocol.BindPrivateSocket(announce,adapter);
                announce.SetSocketOption(SocketOptionLevel.IP,SocketOptionName.MulticastInterface,adapter.GetAddressBytes());
                announce.SetSocketOption(SocketOptionLevel.IP,SocketOptionName.MulticastTimeToLive,1);
                byte[] body=JsonSerializer.SerializeToUtf8Bytes(new
                {
                    alias="MultiTunnelDL",version="2.2",deviceModel="Windows",deviceType="desktop",
                    fingerprint=ownFingerprint,port=localPort,protocol="https",download=false,announce=true
                },Storage.Json);
                await announce.SendToAsync(body.AsMemory(),SocketFlags.None,new IPEndPoint(Group,request.Port),ct).ConfigureAwait(false);
            }
            var tasks=new[]{udpTask,watchTask,tcpTask}.OfType<Task>().ToArray();
            var completed=await Task.WhenAny(tasks).ConfigureAwait(false);
            await completed.ConfigureAwait(false);
        }
        catch(OperationCanceledException)when(!token.IsCancellationRequested && timeout.IsCancellationRequested){}
        finally
        {
            await timeout.CancelAsync().ConfigureAwait(false);
            listener?.Stop();
            await Task.WhenAll(new[]{udpTask,watchTask,tcpTask}.OfType<Task>()).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            try{udp.SetSocketOption(SocketOptionLevel.IP,SocketOptionName.DropMembership,membership);}
            catch(SocketException){}
        }
        token.ThrowIfCancellationRequested();
        if(!allowed())throw new IOException(I18n.Diagnostic("The device recognition was revoked.", "98bd97ef2d28"));
        return peers.Values.OrderBy(peer=>peer.Name,StringComparer.CurrentCultureIgnoreCase).ThenBy(peer=>peer.Address).ToArray();
    }
}
