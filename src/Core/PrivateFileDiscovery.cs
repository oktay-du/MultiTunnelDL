using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace MultiTunnelDL.Core;

public sealed record PrivateFileDiscoverRequest(string Adapter,string Kind,int Seconds=8,string? AdapterId=null,bool Confirm=false);
internal static class PrivateFileDiscovery
{
    internal static bool Supported(string kind)=>kind is "smb" or "nfs" or "webdav" or "sftp" or "ftp" or "syncthing";
    internal static async Task<PrivateMediaDiscovered[]> Discover(LocalLink link,string kind,int seconds,Func<bool> allowed,CancellationToken token)
    {
        if(kind=="syncthing")return await Syncthing(link,seconds,allowed,token).ConfigureAwait(false);
        if(kind!="smb")return await PrivateMediaDiscovery.Discover(link,kind,seconds,allowed,token).ConfigureAwait(false);
        var dns=PrivateMediaDiscovery.Discover(link,"smb",seconds,allowed,token);
        var ws=WindowsShares(link,seconds,allowed,token);
        try{await Task.WhenAll(dns,ws).ConfigureAwait(false);}
        catch(SocketException)when(!token.IsCancellationRequested&&allowed()&&(dns.IsCompletedSuccessfully||ws.IsCompletedSuccessfully)){}
        token.ThrowIfCancellationRequested();
        return (dns.IsCompletedSuccessfully?dns.Result:[]).Concat(ws.IsCompletedSuccessfully?ws.Result:[])
            .DistinctBy(item=>(item.Peer,item.Port)).Take(64).ToArray();
    }
    private static int? SyncthingPort(string address,IPAddress sender,LocalLink link)
    {
        if(address.Length>1024||!address.StartsWith("tcp://",StringComparison.OrdinalIgnoreCase))return null;
        if(address.StartsWith("tcp://:",StringComparison.OrdinalIgnoreCase))
            address="tcp://"+(link.IsIpv6?"[::]":"0.0.0.0")+address[6..];
        if(!Uri.TryCreate(address,UriKind.Absolute,out var uri)||uri.Port is <1 or >65535||uri.UserInfo!=""||
            uri.Query!=""||uri.Fragment!=""||uri.AbsolutePath!="/"||!IPAddress.TryParse(uri.IdnHost.Trim('[',']'),out var host))return null;
        if(host.Equals(IPAddress.Any)||host.Equals(IPAddress.IPv6Any))return uri.Port;
        return link.IsPeer(host,sender)?uri.Port:null;
    }
    internal static async Task AnnounceSyncthing(LocalLink link,byte[] identity,int port,Func<bool> allowed,CancellationToken token)
    {
        OfflineTestGuard.RequireLive("Private Syncthing Visibility");
        link.RequireAvailable();
        if(identity.Length!=32||port is <1 or >65535)throw new FormatException(I18n.Diagnostic("Invalid Syncthing Device Announcement.", "8d308493cacd"));
        using var socket=link.NewSocket(SocketType.Dgram,ProtocolType.Udp);
        IPAddress target;
        if(link.IsIpv6)
        {
            link.MulticastOutput(socket);
            target=new(IPAddress.Parse("ff12::8384").GetAddressBytes(),link.Index);
            socket.SetSocketOption(SocketOptionLevel.IPv6,SocketOptionName.MulticastTimeToLive,1);
        }
        else
        {
            byte[] address=link.Address.GetAddressBytes();
            for(int i=0;i<address.Length;i++)
            {
                int bits=Math.Clamp(link.View.PrefixLength-i*8,0,8);
                address[i]|=(byte)(255>>bits);
            }
            if(link.View.PrefixLength>=31)throw new FormatException(I18n.Diagnostic("The selected adapter does not have a local IPv4 broadcast address.", "a859bae64832"));
            target=new(address);socket.EnableBroadcast=true;
        }
        socket.Bind(new IPEndPoint(link.Address,0));
        long startup=BinaryPrimitives.ReadInt64BigEndian(System.Security.Cryptography.RandomNumberGenerator.GetBytes(8));
        string addressValue=link.IsIpv6?"tcp://[::]:"+port:"tcp://0.0.0.0:"+port;
        byte[] announce=NearbyWire.Write(NearbyWire.Data(1,identity),NearbyWire.Text(2,addressValue),NearbyWire.Integer(3,startup));
        var packet=new byte[4+announce.Length];BinaryPrimitives.WriteUInt32BigEndian(packet,0x2EA7D90B);announce.CopyTo(packet,4);
        var endpoint=new IPEndPoint(target,21027);
        while(allowed()&&!token.IsCancellationRequested)
        {
            link.RequireAvailable();
            await socket.SendToAsync(packet,SocketFlags.None,endpoint,token).ConfigureAwait(false);
            await Task.Delay(TimeSpan.FromSeconds(30),token).ConfigureAwait(false);
        }
    }
    internal static async Task<PrivateMediaDiscovered[]> Syncthing(LocalLink link,int seconds,Func<bool> allowed,CancellationToken owner)
    {
        OfflineTestGuard.RequireLive("Local Syncthing Announcements");
        link.RequireAvailable();
        using var socket=link.NewSocket(SocketType.Dgram,ProtocolType.Udp);
        var any=new IPEndPoint(link.IsIpv6?IPAddress.IPv6Any:IPAddress.Any,21027);
        // A wildcard receive bind is necessary for broadcast reception. All
        // packets are accepted only on the explicitly chosen interface.
        socket.ExclusiveAddressUse=true;
        socket.SetSocketOption(link.IsIpv6?SocketOptionLevel.IPv6:SocketOptionLevel.IP,SocketOptionName.PacketInformation,true);
        socket.Bind(any);
        if(link.IsIpv6)
            socket.SetSocketOption(SocketOptionLevel.IPv6,SocketOptionName.AddMembership,new IPv6MulticastOption(IPAddress.Parse("ff12::8384"),link.Index));
        using var duration=CancellationTokenSource.CreateLinkedTokenSource(owner);duration.CancelAfter(TimeSpan.FromSeconds(seconds));
        var token=duration.Token;
        var found=new Dictionary<(string Id,string Peer,int Port),PrivateMediaDiscovered>();
        var buffer=new byte[8192];
        try
        {
            while(allowed()&&!token.IsCancellationRequested)
            {
                var incoming=await socket.ReceiveMessageFromAsync(buffer.AsMemory(),SocketFlags.None,any,token).ConfigureAwait(false);
                if(incoming.RemoteEndPoint is not IPEndPoint sender||incoming.PacketInformation.Interface!=link.Index||
                    !link.IsPeer(sender.Address)||(incoming.SocketFlags&SocketFlags.Truncated)!=0||incoming.ReceivedBytes<8||
                    BinaryPrimitives.ReadUInt32BigEndian(buffer)!=0x2EA7D90B)continue;
                try
                {
                    var message=NearbyWire.Read(buffer.AsSpan(4,incoming.ReceivedBytes-4).ToArray(),8192,128);
                    byte[] identity=message.Bytes(1);if(identity.Length!=32||!message.Has(3))continue;
                    _=message.Number(3);
                    string id=SyncthingDeviceId.Format(identity),peer=link.Peer(sender.Address.ToString()).ToString();
                    foreach(byte[] encoded in message.Repeated(2).Take(16))
                    {
                        string address=new UTF8Encoding(false,true).GetString(encoded);
                        if(SyncthingPort(address,sender.Address,link) is not int port)continue;
                        var key=(id,peer,port);
                        if(found.Count>=64&&!found.ContainsKey(key))continue;
                        found[key]=new("syncthing","Syncthing · "+id[..7],peer,port,link.View.Address,link.View.Id,"localdisco-v4",DeviceId:id);
                    }
                }
                catch(Exception error)when(error is IOException or FormatException or ArgumentException){}
            }
        }
        catch(OperationCanceledException)when(!owner.IsCancellationRequested){}
        owner.ThrowIfCancellationRequested();
        if(!allowed()||!link.Available())throw new IOException(I18n.Diagnostic("Syncthing device detection has been terminated.", "579fcc38339a"));
        return found.Values.ToArray();
    }

    private static readonly XNamespace Soap="http://www.w3.org/2003/05/soap-envelope";
    private static readonly XNamespace Addressing="http://schemas.xmlsoap.org/ws/2004/08/addressing";
    private static readonly XNamespace Discovery="http://schemas.xmlsoap.org/ws/2005/04/discovery";
    private static readonly XNamespace DeviceProfile="http://schemas.xmlsoap.org/ws/2006/02/devprof";
    private static readonly XNamespace Computer="http://schemas.microsoft.com/windows/pub/2005/07";
    private static byte[] Probe(string id)
    {
        var envelope=new XElement(Soap+"Envelope",new XAttribute(XNamespace.Xmlns+"s",Soap),new XAttribute(XNamespace.Xmlns+"a",Addressing),
            new XAttribute(XNamespace.Xmlns+"d",Discovery),new XAttribute(XNamespace.Xmlns+"p",DeviceProfile),
            new XElement(Soap+"Header",new XElement(Addressing+"Action",Discovery.NamespaceName+"/Probe"),
                new XElement(Addressing+"MessageID",id),new XElement(Addressing+"To","urn:schemas-xmlsoap-org:ws:2005:04:discovery"),
                new XElement(Addressing+"ReplyTo",new XElement(Addressing+"Address",Addressing.NamespaceName+"/role/anonymous"))),
            new XElement(Soap+"Body",new XElement(Discovery+"Probe",new XElement(Discovery+"Types","p:Device"))));
        return Encoding.UTF8.GetBytes(envelope.ToString(SaveOptions.DisableFormatting));
    }
    private static bool IsComputer(XElement types)
    {
        foreach(string name in types.Value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries))
        {
            int colon=name.IndexOf(':');
            if(colon>0&&name[(colon+1)..]=="Computer"&&types.GetNamespaceOfPrefix(name[..colon])==Computer)return true;
        }
        return false;
    }
    private static bool ComputerResponse(byte[] bytes,int size,string id)
    {
        using var input=new MemoryStream(bytes,0,size,false);
        using var xml=XmlReader.Create(input,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=32768});
        var envelope=XElement.Load(xml);
        var header=envelope.Element(Soap+"Header");
        if(envelope.Name!=Soap+"Envelope"||header?.Element(Addressing+"RelatesTo")?.Value!=id||
            header.Element(Addressing+"Action")?.Value!=Discovery.NamespaceName+"/ProbeMatches")return false;
        return envelope.Element(Soap+"Body")?.Element(Discovery+"ProbeMatches")?.Elements(Discovery+"ProbeMatch")
            .Any(match=>match.Element(Discovery+"Types") is {} types&&IsComputer(types))==true;
    }
    internal static async Task<PrivateMediaDiscovered[]> WindowsShares(LocalLink link,int seconds,Func<bool> allowed,CancellationToken owner)
    {
        OfflineTestGuard.RequireLive("Local WS Discovery Device Detection");
        link.RequireAvailable();using var socket=link.NewSocket(SocketType.Dgram,ProtocolType.Udp);link.MulticastOutput(socket);
        socket.SetSocketOption(link.IsIpv6?SocketOptionLevel.IPv6:SocketOptionLevel.IP,SocketOptionName.PacketInformation,true);
        socket.Bind(new IPEndPoint(link.Address,0));
        IPAddress group=link.IsIpv6?new(IPAddress.Parse("ff02::c").GetAddressBytes(),link.Index):IPAddress.Parse("239.255.255.250");
        var target=new IPEndPoint(group,3702);var any=new IPEndPoint(link.IsIpv6?IPAddress.IPv6Any:IPAddress.Any,0);
        using var duration=CancellationTokenSource.CreateLinkedTokenSource(owner);duration.CancelAfter(TimeSpan.FromSeconds(seconds));
        var token=duration.Token;
        var found=new Dictionary<string,PrivateMediaDiscovered>();byte[] buffer=new byte[32768];
        string id="urn:uuid:"+Guid.NewGuid().ToString("D");byte[] probe=Probe(id);
        try
        {
            if(!allowed())throw new OperationCanceledException(token);
            await socket.SendToAsync(probe,SocketFlags.None,target,token).ConfigureAwait(false);
            while(allowed()&&!token.IsCancellationRequested)
            {
                var incoming=await socket.ReceiveMessageFromAsync(buffer.AsMemory(),SocketFlags.None,any,token).ConfigureAwait(false);
                if(incoming.RemoteEndPoint is not IPEndPoint sender||incoming.PacketInformation.Interface!=link.Index||
                    !link.IsPeer(sender.Address)||(incoming.SocketFlags&SocketFlags.Truncated)!=0)continue;
                try
                {
                    if(!ComputerResponse(buffer,incoming.ReceivedBytes,id))continue;
                    string peer=link.Peer(sender.Address.ToString()).ToString();
                    if(found.Count<64||found.ContainsKey(peer))found[peer]=new("smb","Windows/Samba · "+peer,peer,445,link.View.Address,link.View.Id,"ws-discovery");
                }
                catch(Exception error)when(error is XmlException or IOException or ArgumentException){}
            }
        }
        catch(OperationCanceledException)when(!owner.IsCancellationRequested){}
        owner.ThrowIfCancellationRequested();if(!allowed()||!link.Available())throw new IOException(I18n.Diagnostic("WS-Discovery has been terminated.", "5301e51b0066"));
        return found.Values.ToArray();
    }
}
