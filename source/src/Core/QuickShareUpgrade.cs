using System.Net;
using System.Net.Sockets;
using static MultiTunnelDL.Core.NearbyWire;

namespace MultiTunnelDL.Core;

// A route is approved before the Bluetooth session starts. The remote
// peer's Wi-Fi candidate must match this exact local endpoint; receiving a
// bandwidth upgrade message alone never authorizes a different network.
public sealed record NearbyLanCandidate(string Adapter,string Peer,string? AdapterId=null);
public sealed record NearbyLanPath(string Adapter,string Peer,string? AdapterId=null,NearbyLanCandidate[]? Alternatives=null);
public sealed record NearbyLanPathReview(string Adapter,string AdapterId,string Peer,string Name,int InterfaceIndex,
    NearbyLanPathReview[]? Alternatives=null);

internal sealed record NearbyLanRoute(LocalLink Link,IPAddress Peer,NearbyLanRoute[]? Alternatives=null,bool JoinedDirect=false)
{
    internal NearbyLanPathReview View=>new(Link.Address.ToString(),Link.View.Id,Peer.ToString(),Link.View.Name,Link.Index,
        Alternatives?.Select(value=>value.View).ToArray());
    internal NearbyLanRoute[] Choices=>[this,..(Alternatives??[])];
    internal static NearbyLanRoute? Review(NearbyLanPath? path,bool bluetooth,bool allowLinkLocal=false)
    {
        if(path==null)return null;
        if(!bluetooth)throw new FormatException(I18n.Diagnostic("An additional WLAN path is provided for the Bluetooth start.", "d8dd9c718643"));
        if(path.Alternatives is {Length:>3})throw new FormatException(I18n.Diagnostic("Select a maximum of four WLAN paths.", "139e74f97f15"));
        NearbyLanRoute Resolve(NearbyLanCandidate candidate)
        {
            var link=LocalLink.Select(candidate.Adapter,candidate.AdapterId);
            // Nearby's WIFI_LAN upgrade excludes link-local IP addresses.
            bool direct=link.View.WirelessDirect&&!link.View.NativeAwdl;
            if(!allowLinkLocal&&!direct&&(link.IsIpv6||link.Address.GetAddressBytes()[0]==169))
                throw new FormatException(I18n.Diagnostic("Quick Share over Wi-Fi requires IPv4. An existing Wi-Fi Direct connection can also use Link Local.", "36c7020da2aa"));
            return new(link,link.Peer(candidate.Peer));
        }
        var primary=Resolve(new(path.Adapter,path.Peer,path.AdapterId));
        var additional=(path.Alternatives??[]).Select(Resolve).ToArray();
        if(new[]{primary}.Concat(additional).GroupBy(value=>(value.Link.View.Id,value.Link.View.Address,value.Peer.ToString())).Any(group=>group.Count()>1))
            throw new FormatException(I18n.Diagnostic("Select the same WLAN path only once.", "ee0df05954fe"));
        return primary with{Alternatives=additional};
    }
    internal bool Matches(IPAddress address)=>Peer.AddressFamily==address.AddressFamily&&Peer.GetAddressBytes().AsSpan().SequenceEqual(address.GetAddressBytes());
    internal bool WifiLan=>!Link.IsIpv6&&Link.Address.GetAddressBytes()[0]!=169;
    internal bool WifiDirect=>JoinedDirect||Link.View.WirelessDirect&&!Link.View.NativeAwdl;
    internal string TransportName=>WifiDirect?"Wi-Fi Direct":"WLAN";
}
public sealed record NearbyDirectJoinRequest(string AdapterId,string Peer,string? NativeDevice=null);
public sealed record NearbyDirectJoinReview(PrivateWifiCard Adapter,string Peer,string? NativeDevice=null,string? DeviceName=null);

internal sealed record NearbyDirectJoin(PrivateWifiCard Adapter,IPAddress Peer,WindowsNearbyDevice? NativeDevice=null)
{
    internal NearbyDirectJoinReview View=>new(Adapter,Peer.ToString(),NativeDevice?.Id,NativeDevice?.Name);
    internal static NearbyDirectJoin? Review(NearbyDirectJoinRequest? request,bool bluetooth,WindowsNearbyDevice? nativeDevice=null)
    {
        if(request==null)return null;
        if(!bluetooth)throw new FormatException(I18n.Diagnostic("The direct WLAN group connection requires a coupled Bluetooth device.", "fca0ef74fd98"));
        if(request.NativeDevice!=null&&(nativeDevice==null||nativeDevice.Id!=request.NativeDevice||!nativeDevice.Paired||nativeDevice.Name.Length==0))
            throw new FormatException(I18n.Diagnostic("Select the paired Windows Wi-Fi Direct device again.", "e5cb45b9ef37"));
        var card=nativeDevice==null?PrivateWifiGroup.Require(request.AdapterId):PrivateWifiGroup.RequireOwner(request.AdapterId);
        if(!IPAddress.TryParse(request.Peer,out var peer)||peer.AddressFamily!=AddressFamily.InterNetwork||
            !LocalLink.Private(peer)||peer.ToString()==card.Address)
            throw new FormatException(I18n.Diagnostic("Specify private IPv4 address of the confirmed direct WLAN device.", "1c43bcbd78ef"));
        return new(card,peer,nativeDevice);
    }

    internal async Task<(INearbyDirectLease Group,NearbyUpgradeEndpoint Endpoint)> Connect(NearbyWire path,Func<bool> allowed,CancellationToken token)
    {
        var credentials=path.Message(6,limit:4096);
        long port=credentials.Number(3);
        if(NativeDevice!=null)
        {
            string name=credentials.String(9,false);
            string providedGateway=credentials.String(5,false);
            if(port is <1 or >65535||!name.Equals(NativeDevice.Name,StringComparison.Ordinal)||
                providedGateway.Length>0&&providedGateway!="0.0.0.0"&&(!IPAddress.TryParse(providedGateway,out var advertised)||!advertised.Equals(Peer)))
                throw new FormatException(I18n.Diagnostic("The Wi-Fi Direct device offered does not match the confirmed Windows pairing.", "174a7a4f4e7c"));
            var native=await NearbyNativeDirectGroup.Connect(Adapter,NativeDevice,Peer,allowed,token).ConfigureAwait(false);
            try
            {
                var route=new NearbyLanRoute(native.Link,native.Link.Peer(Peer.ToString()),JoinedDirect:true);
                return (native.Group,new(route,(int)port));
            }
            catch{await native.Group.DisposeAsync().ConfigureAwait(false);throw;}
        }
        if(port is <1 or >65535||!IPAddress.TryParse(credentials.String(5,false),out var gateway)||!gateway.Equals(Peer))
            throw new FormatException(I18n.Diagnostic("The offered WLAN group does not match the released counterpart.", "1922f6d90650"));
        string ssid=credentials.String(1,false),password=credentials.String(2,false);
        if(ssid.Length==0||password.Length==0)throw new FormatException(I18n.Diagnostic("The opposite office does not offer a WLAN group with SSID and password.", "da6827625a20"));
        var active=await PrivateWifiGroup.Connect(Adapter,ssid,password,allowed,token).ConfigureAwait(false);
        try
        {
            var route=new NearbyLanRoute(active.Link,active.Link.Peer(Peer.ToString()),JoinedDirect:true);
            return (active.Group,new(route,(int)port));
        }
        catch{await active.Group.DisposeAsync().ConfigureAwait(false);throw;}
    }
}

public sealed record NearbyDirectOfferRequest(string AdapterId,string Peer);
public sealed record NearbyDirectOfferReview(PrivateWifiCard Adapter,string Peer);

internal sealed record NearbyDirectOffer(PrivateWifiCard Adapter,IPAddress Peer)
{
    internal NearbyDirectOfferReview View=>new(Adapter,Peer.ToString());
    internal static NearbyDirectOffer? Review(NearbyDirectOfferRequest? request,bool bluetooth)
    {
        if(request==null)return null;
        if(!bluetooth)throw new FormatException(I18n.Diagnostic("A dedicated direct WLAN group requires a coupled Bluetooth device.", "b8a0bc69f2c5"));
        var card=PrivateWifiGroup.RequireOwner(request.AdapterId);
        if(!IPAddress.TryParse(request.Peer,out var peer)||peer.AddressFamily!=AddressFamily.InterNetwork||!LocalLink.Private(peer))
            throw new FormatException(I18n.Diagnostic("Specify the private IPv4 address of the direct WLAN device.", "b652a65c5e7e"));
        return new(card,peer);
    }
}

internal sealed record NearbyUpgradeEndpoint(NearbyLanRoute Route,int Port);
internal sealed class NearbyUpgradeListeners:IAsyncDisposable
{
    private readonly List<(NearbyLanRoute Route,PrivateTcpPeerListener Listener)> listeners=[];
    internal NearbyUpgradeEndpoint[] Endpoints=>listeners.Select(value=>new NearbyUpgradeEndpoint(value.Route,value.Listener.Port)).ToArray();
    internal NearbyUpgradeListeners(NearbyLanRoute routes,bool wifiLanOnly=false)
    {
        try
        {
            foreach(var route in routes.Choices)
            {
                if(wifiLanOnly&&!route.WifiLan||!route.Link.Available())continue;
                try{listeners.Add((route,new PrivateTcpPeerListener(route.Link,route.Peer,0)));}
                catch(Exception error)when(error is IOException or SocketException){}
            }
        }
        catch
        {
            foreach(var entry in listeners)entry.Listener.DisposeAsync().GetAwaiter().GetResult();
            throw;
        }
        if(listeners.Count==0)throw new IOException(I18n.Diagnostic("None of the confirmed WLAN paths are available.", "8918787c0ddc"));
    }
    internal async Task<(NearbyLanRoute Route,Stream Stream,int Port)> Accept(CancellationToken token,
        Func<Stream,CancellationToken,Task<bool>>? verify=null)
    {
        using var pending=CancellationTokenSource.CreateLinkedTokenSource(token);
        async Task<Stream> AcceptCandidate(PrivateTcpPeerListener listener)
        {
            for(int attempt=0;attempt<4;attempt++)
            {
                var stream=await listener.Accept(pending.Token).ConfigureAwait(false);
                if(verify==null)return stream;
                bool accepted=false;
                using var deadline=CancellationTokenSource.CreateLinkedTokenSource(pending.Token);
                deadline.CancelAfter(TimeSpan.FromSeconds(3));
                try
                {
                    accepted=await verify(stream,deadline.Token).ConfigureAwait(false);
                    if(accepted)return stream;
                }
                catch(Exception error)when(!pending.IsCancellationRequested &&
                    error is IOException or SocketException or FormatException or OperationCanceledException){}
                finally{if(!accepted)stream.Dispose();}
            }
            throw new IOException(I18n.Diagnostic("The counterpart has not proven the confirmed WLAN session.", "42761d20441b"));
        }
        var tasks=listeners.Select(entry=>(entry.Route,Port:entry.Listener.Port,Task:AcceptCandidate(entry.Listener))).ToList();
        Task<Stream>? winner=null;
        try
        {
            while(tasks.Count>0)
            {
                var completed=await Task.WhenAny(tasks.Select(entry=>entry.Task)).ConfigureAwait(false);
                var selected=tasks.First(entry=>entry.Task==completed);
                try
                {
                    var stream=await completed.ConfigureAwait(false);
                    winner=completed;return (selected.Route,stream,selected.Port);
                }
                catch(Exception error)when(!token.IsCancellationRequested&&error is IOException or SocketException or OperationCanceledException)
                {tasks.Remove(selected);}
            }
            throw new IOException(I18n.Diagnostic("No confirmed WLAN path was connected.", "5d462930320a"));
        }
        finally
        {
            await pending.CancelAsync().ConfigureAwait(false);
            foreach(var task in tasks.Where(entry=>entry.Task!=winner))
                try{(await task.Task.ConfigureAwait(false)).Dispose();}catch(Exception error)when(error is IOException or SocketException or OperationCanceledException or ObjectDisposedException){}
        }
    }
    public async ValueTask DisposeAsync()
    {foreach(var entry in listeners)await entry.Listener.DisposeAsync().ConfigureAwait(false);}
    internal static async Task<(NearbyLanRoute Route,Stream Stream,int Port)?> Connect(NearbyUpgradeEndpoint[] endpoints,CancellationToken token)
    {
        foreach(var endpoint in endpoints.Take(8))
        {
            token.ThrowIfCancellationRequested();
            if(!endpoint.Route.Link.Available())continue;
            using var attempt=CancellationTokenSource.CreateLinkedTokenSource(token);attempt.CancelAfter(TimeSpan.FromSeconds(1.8));
            try
            {
                var stream=await endpoint.Route.Link.Connect(endpoint.Route.Peer,endpoint.Port,attempt.Token).ConfigureAwait(false);
                return (endpoint.Route,stream,endpoint.Port);
            }
            catch(Exception error)when(!token.IsCancellationRequested&&error is IOException or SocketException or FormatException or OperationCanceledException){}
        }
        return null;
    }
}
internal static class QuickShareUpgrade
{
    internal const int WifiLan=5,WifiDirect=8;
    internal static byte[] Event(int type)=>Frame(4,Write(Integer(1,type)));
    internal static byte[] Failure(long medium)=>Frame(4,Write(Integer(1,5),Data(2,Write(Integer(1,medium)))));
    internal static byte[] Introduction(string localEndpoint)=>
        Frame(4,Write(Integer(1,4),Data(3,Write(Text(1,localEndpoint),Integer(2,0)))));
    internal static byte[] IntroductionAck()=>Frame(4,Write(Integer(1,6),Data(4,[])));
    internal static byte[] Offer(NearbyUpgradeEndpoint[] endpoints)
    {
        var legacy=endpoints[^1];
        var fields=new List<Field>{Data(1,legacy.Route.Link.Address.GetAddressBytes()),Integer(2,legacy.Port)};
        foreach(var entry in endpoints)fields.Add(Data(3,Write(Data(1,entry.Route.Link.Address.GetAddressBytes()),Integer(2,entry.Port))));
        byte[] path=Write(fields.ToArray());
        return Frame(4,Write(Integer(1,1),Data(2,Write(Integer(1,WifiLan),Data(3,path),Integer(7,0),Integer(9,1)))));
    }
    internal static byte[] OfferDirect(PrivateWifiGroupOwner group,NearbyUpgradeEndpoint endpoint)
    {
        var fields=Write(Text(1,group.Ssid),Text(2,group.Password),Integer(3,endpoint.Port),Text(5,endpoint.Route.Link.View.Address));
        return Frame(4,Write(Integer(1,1),Data(2,Write(Integer(1,WifiDirect),Data(6,fields),Integer(7,0),Integer(9,1)))));
    }
    internal static (NearbyUpgradeEndpoint[] Endpoints,bool Ack) Candidates(NearbyLanRoute route,NearbyWire path)
    {
        long medium=path.Number(1);
        if(medium==WifiDirect)
        {
            // Only an already established and explicitly selected direct link
            // may be reused. Received SSIDs, passwords and PINs never create
            // or modify a Windows wireless connection.
            var credentials=path.Message(6,limit:4096);
            int port=Port(credentials.Number(3));
            var offeredDirect=new List<IPAddress>();
            if(IPAddress.TryParse(credentials.String(5,false),out var gateway)&&gateway.AddressFamily==AddressFamily.InterNetwork)
                offeredDirect.Add(gateway);
            byte[] ipv6=credentials.Bytes(6,false);
            if(ipv6.Length==16)
            {
                var address=new IPAddress(ipv6);
                if(address.IsIPv6LinkLocal)offeredDirect.Add(address);
            }
            var direct=route.Choices.Where(choice=>choice.WifiDirect&&offeredDirect.Any(choice.Matches))
                .Select(choice=>new NearbyUpgradeEndpoint(choice,port)).ToArray();
            if(direct.Length==0)throw new FormatException(I18n.Diagnostic("The offered Wi-Fi Direct counterpart is not available on a shared direct path.", "4e1028642a72"));
            return (direct,path.Number(9,false)==1);
        }
        if(medium!=WifiLan)throw new FormatException(I18n.Diagnostic("This quick share change requires WLAN.", "df3c3fc4fb6b"));
        var socket=path.Message(3,limit:4096);
        var candidates=socket.Repeated(3);
        if(candidates.Length>16)throw new FormatException(I18n.Diagnostic("Too many Quick Share Wi-Fi addresses.", "a47fb051efe3"));
        var offered=new List<(IPAddress Address,int Port)>();
        if(candidates.Length==0)
        {
            var address=socket.Bytes(1);
            if(address.Length==4)offered.Add((new IPAddress(address),Port(socket.Number(2))));
        }
        foreach(byte[] candidate in candidates)
        {
            var value=Read(candidate,256);
            byte[] address=value.Bytes(1);
            if(address.Length==4)offered.Add((new IPAddress(address),Port(value.Number(2))));
        }
        var selected=route.Choices.Where(choice=>choice.WifiLan).SelectMany(choice=>offered.Where(value=>choice.Matches(value.Address))
            .Select(value=>new NearbyUpgradeEndpoint(choice,value.Port))).DistinctBy(value=>(value.Route.Link.View.Id,value.Route.Peer,value.Port)).ToArray();
        if(selected.Length==0)throw new FormatException(I18n.Diagnostic("The Quick-Share-WLAN path was not released.", "beef96e50b5a"));
        return (selected,path.Number(9,false)==1);
    }
    private static int Port(long port)=>port is >=1 and <=65535?(int)port:throw new FormatException(I18n.Diagnostic("Invalid Quick-Share WiFi port.", "b58adbf782fc"));
}
