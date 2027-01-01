using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace MultiTunnelDL.Core;

public sealed record LocalLinkAdapter(string Id,string Name,string Description,string Address,int InterfaceIndex,
    int PrefixLength,bool Multicast,string Type,bool WirelessDirect)
{
    public bool NativeAwdl=>NativeAwdlProvider.IsLink(this);
}

// A local link is selected explicitly and identified by the OS interface ID,
// index and address. All sockets are scoped to it; it never changes OS routes,
// DNS, driver state or firewall rules.
internal sealed class LocalLink
{
    internal LocalLinkAdapter View{get;}
    internal IPAddress Address{get;}
    internal AddressFamily Family=>Address.AddressFamily;
    internal int Index=>View.InterfaceIndex;
    internal bool IsIpv6=>Family==AddressFamily.InterNetworkV6;
    private LocalLink(LocalLinkAdapter view)
    {
        View=view;Address=IPAddress.Parse(view.Address);
    }
    internal static bool Private(IPAddress address)
    {
        if(address.AddressFamily==AddressFamily.InterNetworkV6)
            return address.IsIPv6LinkLocal && !address.IsIPv4MappedToIPv6;
        if(address.AddressFamily!=AddressFamily.InterNetwork)return false;
        var bytes=address.GetAddressBytes();
        return TunerConfig.PrivateAddress(address) || bytes[0]==169 && bytes[1]==254 && bytes[2]!=0 && bytes[2]!=255;
    }
    internal static LocalLinkAdapter[] Adapters()
    {
        var result=new List<LocalLinkAdapter>();
        OfflineTestGuard.RequireLive();
        foreach(var item in NetworkInterface.GetAllNetworkInterfaces())
        {
            if(item.OperationalStatus!=OperationalStatus.Up || item.NetworkInterfaceType==NetworkInterfaceType.Loopback)continue;
            var properties=item.GetIPProperties();
            foreach(var unicast in properties.UnicastAddresses)
            {
                var address=unicast.Address;
                if(!Private(address))continue;
                if(item.Name.StartsWith("awdl-mtdl-",StringComparison.OrdinalIgnoreCase)&&
                    !NativeAwdlTun.OwnsAddress(item.Name,address))continue;
                bool v6=address.AddressFamily==AddressFamily.InterNetworkV6;
                int index=v6?properties.GetIPv6Properties()?.Index??0:properties.GetIPv4Properties()?.Index??0;
                if(index<=0 || unicast.PrefixLength<1 || unicast.PrefixLength>(v6?128:32))continue;
                if(v6)address=new(address.GetAddressBytes(),index);
                string label=item.Name+" "+item.Description;
                bool direct=label.Contains("AWDL",StringComparison.OrdinalIgnoreCase) ||
                    label.Contains("Wi-Fi Direct",StringComparison.OrdinalIgnoreCase) ||
                    label.Contains("WFD",StringComparison.OrdinalIgnoreCase);
                result.Add(new(item.Id,item.Name,item.Description,address.ToString(),index,unicast.PrefixLength,item.SupportsMulticast,
                    item.NetworkInterfaceType.ToString(),direct));
            }
        }
        return result.DistinctBy(item=>(item.Id,item.Address,item.InterfaceIndex)).OrderBy(item=>item.Name,StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(item=>item.Address,StringComparer.Ordinal).ToArray();
    }
    private static bool SameAddress(IPAddress left,IPAddress right)=>
        left.AddressFamily==right.AddressFamily && left.GetAddressBytes().AsSpan().SequenceEqual(right.GetAddressBytes());
    internal static LocalLink Select(string? address,string? adapterId=null)
    {
        if(!IPAddress.TryParse(address,out var ip) || !Private(ip))
            throw new FormatException(I18n.Diagnostic("Specify a private IPv4 or localized IPv6 address of the selected adapter.", "268377495732"));
        var found=Adapters().Where(item=>(adapterId==null || item.Id.Equals(adapterId,StringComparison.OrdinalIgnoreCase)) &&
            SameAddress(IPAddress.Parse(item.Address),ip) &&
            (ip.AddressFamily!=AddressFamily.InterNetworkV6 || ip.ScopeId==0 || ip.ScopeId==item.InterfaceIndex)).ToArray();
        if(found.Length!=1)throw new IOException(I18n.Diagnostic("The selected active home network adapter is not clearly available.", "a7181a7933cd"));
        return new(found[0]);
    }
    internal bool Available()
    {
        try{return Adapters().Any(item=>item.Id==View.Id && item.InterfaceIndex==Index &&
            item.Address==View.Address && item.PrefixLength==View.PrefixLength);}
        catch(NetworkInformationException){return false;}
    }
    internal void RequireAvailable()
    {
        if(!Available())throw new IOException(I18n.Diagnostic("The selected home network adapter has been disconnected or changed.", "1ed84a26eff9"));
    }
    internal IPAddress Peer(string? value)
    {
        if(!IPAddress.TryParse(value,out var peer) || peer.AddressFamily!=Family || !Private(peer) || SameAddress(peer,Address))
            throw new FormatException(I18n.Diagnostic("Specify a single counterpart in the same local area network.", "fcee00a3958e"));
        if(IsIpv6)
        {
            if(peer.ScopeId!=0 && peer.ScopeId!=Index)throw new FormatException(I18n.Diagnostic("The IPv6 counterpart belongs to another interface.", "fb5695310c47"));
            return new(peer.GetAddressBytes(),Index);
        }
        byte[] local=Address.GetAddressBytes(),remote=peer.GetAddressBytes();
        for(int i=0;i<4;i++)
        {
            int bits=Math.Clamp(View.PrefixLength-i*8,0,8);
            if(bits>0 && ((local[i]^remote[i])>>(8-bits))!=0)
                throw new FormatException(I18n.Diagnostic("The opposite is outside the selected local subnetwork.", "0937b269ff44"));
        }
        if(View.PrefixLength<31)
        {
            uint hostValue=System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(remote);
            uint mask=uint.MaxValue>>(View.PrefixLength);
            if((hostValue&mask)==0 || (hostValue&mask)==mask)throw new FormatException(I18n.Diagnostic("Network and broadcast addresses are not devices.", "5cd5fe391ea3"));
        }
        return peer;
    }
    internal bool IsPeer(IPAddress value,IPAddress? expected=null)
    {
        try
        {
            var scoped=Peer(value.ToString());
            return expected==null || SameAddress(expected,scoped);
        }
        catch(FormatException){return false;}
    }
    internal Socket NewSocket(SocketType type,ProtocolType protocol)
    {
        OfflineTestGuard.RequireLive();
        var socket=new Socket(Family,type,protocol);
        try
        {
            if(IsIpv6)socket.DualMode=false;
            // IP_UNICAST_IF and IPV6_UNICAST_IF are both option 31 on
            // Winsock; IPv4 takes network order, IPv6 takes host order.
            socket.SetSocketOption(IsIpv6?SocketOptionLevel.IPv6:SocketOptionLevel.IP,(SocketOptionName)31,
                IsIpv6?Index:IPAddress.HostToNetworkOrder(Index));
            if(type==SocketType.Stream)socket.NoDelay=true;
            return socket;
        }
        catch{socket.Dispose();throw;}
    }
    internal async Task<NetworkStream> Connect(IPAddress peer,int port,CancellationToken token)
    {
        OfflineTestGuard.RequireLive("Selected private device connection");
        if(port is <1 or >65535)throw new FormatException(I18n.Diagnostic("Invalid port of equipment.", "f958f2e360cc"));
        peer=Peer(peer.ToString());RequireAvailable();
        var socket=NewSocket(SocketType.Stream,ProtocolType.Tcp);
        try
        {
            socket.Bind(new IPEndPoint(Address,0));
            await socket.ConnectAsync(new IPEndPoint(peer,port),token).ConfigureAwait(false);
            if(socket.LocalEndPoint is not IPEndPoint local || !SameAddress(local.Address,Address) ||
                socket.RemoteEndPoint is not IPEndPoint remote || !IsPeer(remote.Address,peer))
                throw new IOException(I18n.Diagnostic("The selected local connection route has been changed.", "2d0e23630e3f"));
            RequireAvailable();
            return new NetworkStream(socket,ownsSocket:true);
        }
        catch{socket.Dispose();throw;}
    }
    internal Socket ListenTcp(int port,int backlog=8)
    {
        OfflineTestGuard.RequireLive("Selected local file channel");
        if(port is <0 or >65535||backlog is <1 or >32)throw new FormatException(I18n.Diagnostic("Check the local reception port.", "d56ceb610225"));
        RequireAvailable();
        var socket=NewSocket(SocketType.Stream,ProtocolType.Tcp);
        try
        {
            socket.ExclusiveAddressUse=true;
            socket.Bind(new IPEndPoint(Address,port));
            socket.Listen(backlog);
            return socket;
        }
        catch{socket.Dispose();throw;}
    }
    internal async Task<NetworkStream> AcceptTcp(Socket listener,IPAddress peer,CancellationToken token)
    {
        peer=Peer(peer.ToString());
        while(true)
        {
            var socket=await listener.AcceptAsync(token).ConfigureAwait(false);
            if(socket.RemoteEndPoint is IPEndPoint remote&&IsPeer(remote.Address,peer)&&Available())
            {
                socket.NoDelay=true;
                return new NetworkStream(socket,true);
            }
            socket.Dispose();
        }
    }
    internal IPAddress MdnsGroup=>IsIpv6?new(IPAddress.Parse("ff02::fb").GetAddressBytes(),Index):IPAddress.Parse("224.0.0.251");
    internal void MulticastOutput(Socket socket)
    {
        if(!View.Multicast)throw new IOException(I18n.Diagnostic("The selected adapter does not support multicast recognition.", "5046142aff94"));
        if(IsIpv6)
        {
            socket.SetSocketOption(SocketOptionLevel.IPv6,SocketOptionName.MulticastInterface,Index);
            socket.SetSocketOption(SocketOptionLevel.IPv6,SocketOptionName.MulticastTimeToLive,255);
        }
        else
        {
            socket.SetSocketOption(SocketOptionLevel.IP,SocketOptionName.MulticastInterface,Address.GetAddressBytes());
            socket.SetSocketOption(SocketOptionLevel.IP,SocketOptionName.MulticastTimeToLive,255);
        }
    }
    internal void JoinMdns(Socket socket)
    {
        if(IsIpv6)socket.SetSocketOption(SocketOptionLevel.IPv6,SocketOptionName.AddMembership,
            new IPv6MulticastOption(MdnsGroup,Index));
        else socket.SetSocketOption(SocketOptionLevel.IP,SocketOptionName.AddMembership,new MulticastOption(MdnsGroup,Address));
    }
}
