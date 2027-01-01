using System.Net;
using System.Net.Sockets;
using System.Text;

namespace MultiTunnelDL.Core;

internal static class LocalUpnpDiscovery
{
    private static readonly IPAddress Group=IPAddress.Parse("239.255.255.250");
    internal static async Task Respond(LocalLink link,IPAddress controller,string uuid,string url,string[] deviceTypes,
        Func<bool> allowed,Action<string> report,CancellationToken token)
    {
        OfflineTestGuard.RequireLive("Local UPnP visibility");
        try
        {
            if(link.IsIpv6)throw new IOException(I18n.Diagnostic("SSDP visibility requires IPv4.", "fc18541afa57"));
            using var socket=link.NewSocket(SocketType.Dgram,ProtocolType.Udp);socket.ExclusiveAddressUse=true;
            socket.SetSocketOption(SocketOptionLevel.IP,SocketOptionName.PacketInformation,true);
            socket.Bind(new IPEndPoint(IPAddress.Any,1900));
            socket.SetSocketOption(SocketOptionLevel.IP,SocketOptionName.AddMembership,new MulticastOption(Group,link.Address));
            using var outgoing=link.NewSocket(SocketType.Dgram,ProtocolType.Udp);
            outgoing.Bind(new IPEndPoint(link.Address,0));
            var targets=new[]{"upnp:rootdevice",uuid}.Concat(deviceTypes).Distinct(StringComparer.Ordinal).ToArray();
            var buffer=new byte[8192];var any=new IPEndPoint(IPAddress.Any,0);long last=0;
            report("listening");
            while(allowed() && !token.IsCancellationRequested)
            {
                var packet=await socket.ReceiveMessageFromAsync(buffer.AsMemory(),SocketFlags.None,any,token).ConfigureAwait(false);
                if(packet.PacketInformation.Interface!=link.Index || !packet.PacketInformation.Address.Equals(Group) ||
                    packet.RemoteEndPoint is not IPEndPoint peer || !link.IsPeer(peer.Address,controller) ||
                    (packet.SocketFlags&SocketFlags.Truncated)!=0 || Environment.TickCount64-last<500)continue;
                var lines=Encoding.ASCII.GetString(buffer,0,packet.ReceivedBytes).Split("\r\n",StringSplitOptions.RemoveEmptyEntries);
                if(lines.Length is <3 or >24 || lines[0]!="M-SEARCH * HTTP/1.1")continue;
                var headers=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);bool valid=true;
                foreach(string line in lines.Skip(1))
                {
                    int colon=line.IndexOf(':');
                    if(colon<1 || !headers.TryAdd(line[..colon].Trim(),line[(colon+1)..].Trim())){valid=false;break;}
                }
                if(!valid || headers.GetValueOrDefault("MAN")!="\"ssdp:discover\"" ||
                    !headers.TryGetValue("ST",out var selected) || selected!="ssdp:all" && !targets.Contains(selected,StringComparer.Ordinal))continue;
                last=Environment.TickCount64;
                foreach(string target in selected=="ssdp:all"?targets:[selected])
                {
                    if(!allowed())return;
                    string usn=target==uuid?uuid:uuid+"::"+target;
                    string response=$"HTTP/1.1 200 OK\r\nCACHE-CONTROL: max-age=30\r\nEXT:\r\nLOCATION: {url}\r\n"+
                        $"SERVER: Windows UPnP/1.0 MultiTunnelDL/1.0\r\nST: {target}\r\nUSN: {usn}\r\n\r\n";
                    await outgoing.SendToAsync(Encoding.ASCII.GetBytes(response).AsMemory(),SocketFlags.None,peer,token).ConfigureAwait(false);
                }
            }
        }
        catch(Exception error)when(error is SocketException or IOException or OperationCanceledException or ObjectDisposedException)
        {if(allowed() && !token.IsCancellationRequested)report("unavailable");}
    }
}
