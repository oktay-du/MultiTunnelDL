using System.Net;
using System.Net.Sockets;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Globalization;
using static MultiTunnelDL.Core.DnsSdWire;

namespace MultiTunnelDL.Core;

internal static class AirDropMdns
{
    private const string Service=AirDropProtocol.Service;
    private sealed record Detail(string Instance,string? Host=null,int Port=0,int? Flags=null,long Until=0);
    private static bool Instance(string name)
    {
        if(!name.EndsWith("."+Service,StringComparison.OrdinalIgnoreCase))return false;
        string id=name[..^(Service.Length+1)];
        return id.Length==12 && id.All(char.IsAsciiHexDigit);
    }
    internal static string ServiceId()=>Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(6));

    private static bool Host(string name)=>name.EndsWith(".local",StringComparison.OrdinalIgnoreCase) &&
        name.Length<=253 && name.Split('.').All(label=>label.Length is >0 and <=63);
    private static bool MatchingRecord(LocalLink link,IPAddress peer,int type,ReadOnlySpan<byte> address)
    {
        if(type!=(link.IsIpv6?28:1) || address.Length!=(link.IsIpv6?16:4))return false;
        return address.SequenceEqual(peer.GetAddressBytes()) && link.IsPeer(peer);
    }
    internal static async Task<AirDropPeer[]> Discover(LocalLink link,int seconds,Func<bool> allowed,CancellationToken owner)
    {
        OfflineTestGuard.RequireLive("AirDrop device detection");
        if(seconds is <3 or >30 || !allowed())throw new FormatException(I18n.Diagnostic("Confirm AirDrop device search for 3 to 30 seconds.", "bb242e22bca8"));
        link.RequireAvailable();
        using var socket=link.NewSocket(SocketType.Dgram,ProtocolType.Udp);
        link.MulticastOutput(socket);
        socket.SetSocketOption(link.IsIpv6?SocketOptionLevel.IPv6:SocketOptionLevel.IP,SocketOptionName.PacketInformation,true);
        socket.Bind(new IPEndPoint(link.Address,0));
        var group=new IPEndPoint(link.MdnsGroup,5353);
        var any=new IPEndPoint(link.IsIpv6?IPAddress.IPv6Any:IPAddress.Any,0);
        int id=RandomNumberGenerator.GetInt32(1,65536);
        var devices=new Dictionary<(string Address,string Instance),Detail>();
        var addresses=new Dictionary<(string Address,string Host),long>();
        var pending=new Dictionary<string,long>(StringComparer.OrdinalIgnoreCase);
        using var duration=CancellationTokenSource.CreateLinkedTokenSource(owner);
        duration.CancelAfter(TimeSpan.FromSeconds(seconds));var token=duration.Token;
        byte[] buffer=new byte[16384];
        async Task Ask(string name,int type)
        {
            if(!allowed())throw new OperationCanceledException();
            await socket.SendToAsync(Query(id,name,type).AsMemory(),SocketFlags.None,group,token).ConfigureAwait(false);
        }
        Task<SocketReceiveMessageFromResult>? incoming=null;
        Task? refresh=null;
        try
        {
            await Ask(Service,12).ConfigureAwait(false);
            incoming=socket.ReceiveMessageFromAsync(buffer.AsMemory(),SocketFlags.None,any,token).AsTask();
            refresh=Task.Delay(1800,token);
            while(allowed() && !token.IsCancellationRequested)
            {
                await Task.WhenAny(incoming,refresh).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                long now=Environment.TickCount64;
                if(incoming.IsCompleted)
                {
                    var reply=await incoming.ConfigureAwait(false);
                    if(reply.RemoteEndPoint is IPEndPoint endpoint && endpoint.Port==5353 && link.IsPeer(endpoint.Address) &&
                        reply.PacketInformation.Interface==link.Index && (reply.SocketFlags&SocketFlags.Truncated)==0)
                    {
                        string address=link.Peer(endpoint.Address.ToString()).ToString();
                        byte[] packet=buffer.AsSpan(0,reply.ReceivedBytes).ToArray();
                        try
                        {
                            var parsed=Parse(packet);
                            if((parsed.Flags&0x8000)!=0 && (parsed.Id==0 || parsed.Id==id))
                            {
                                foreach(var record in parsed.Records)
                                {
                                    if((record.Class&0x7fff)!=1)continue;
                                    int offset=record.Offset,end=offset+record.Length;
                                    long expiry=now+Math.Min((long)record.Ttl*1000,120000);
                                    if(Host(record.Owner) && MatchingRecord(link,endpoint.Address,record.Type,packet.AsSpan(offset,record.Length)))
                                    {
                                        var key=(address,record.Owner.ToLowerInvariant());
                                        if(record.Ttl==0)addresses.Remove(key);
                                        else if(addresses.Count<512 || addresses.ContainsKey(key))addresses[key]=expiry;
                                        continue;
                                    }
                                    string instance=record.Owner;
                                    if(record.Type==12 && record.Owner.Equals(Service,StringComparison.OrdinalIgnoreCase))
                                    {
                                        instance=Name(packet,ref offset);
                                        if(offset!=end)continue;
                                    }
                                    if(!Instance(instance))continue;
                                    var keyInstance=(address,instance.ToLowerInvariant());
                                    if(record.Ttl==0){devices.Remove(keyInstance);continue;}
                                    if(!devices.TryGetValue(keyInstance,out var detail))
                                    {
                                        if(devices.Count>=128)continue;
                                        detail=new(instance);
                                    }
                                    if(record.Type==33 && record.Length>=7)
                                    {
                                        _=U16(packet,ref offset);_=U16(packet,ref offset);
                                        int port=U16(packet,ref offset);
                                        string host=Name(packet,ref offset);
                                        if(offset==end && port>0 && Host(host))detail=detail with{Host=host.ToLowerInvariant(),Port=port};
                                    }
                                    else if(record.Type==16)detail=detail with{Flags=AirDropProtocol.ParseFlags(Txt(packet,record))};
                                    devices[keyInstance]=detail with{Until=expiry};
                                }
                            }
                        }
                        catch(Exception error)when(error is IOException or FormatException or ArgumentException){}
                    }
                    incoming=socket.ReceiveMessageFromAsync(buffer.AsMemory(),SocketFlags.None,any,token).AsTask();
                }
                if(refresh.IsCompleted)
                {
                    link.RequireAvailable();
                    await Ask(Service,12).ConfigureAwait(false);
                    foreach(var device in devices.Values.Where(device=>device.Until>now).Take(32))
                    {
                        int type=device.Host==null?255:link.IsIpv6?28:1;
                        string name=device.Host??device.Instance;
                        string key=type+":"+name;
                        if(pending.TryGetValue(key,out long last) && now-last<4000)continue;
                        if(pending.Count>=256 && !pending.ContainsKey(key))continue;
                        pending[key]=now;await Ask(name,type).ConfigureAwait(false);
                    }
                    refresh=Task.Delay(1800,token);
                }
            }
        }
        catch(OperationCanceledException)when(!owner.IsCancellationRequested){}
        finally
        {
            await duration.CancelAsync().ConfigureAwait(false);
            if(incoming!=null)await ((Task)incoming).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if(refresh!=null)await refresh.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
        owner.ThrowIfCancellationRequested();
        if(!allowed() || !link.Available())throw new IOException(I18n.Diagnostic("AirDrop device detection has been terminated.", "a83d142781c5"));
        long endTime=Environment.TickCount64;
        return devices.Where(row=>row.Value.Until>endTime && row.Value.Port>0 && row.Value.Host!=null &&
                addresses.TryGetValue((row.Key.Address,row.Value.Host),out long expiry) && expiry>endTime)
            .Select(row=>new AirDropPeer(row.Key.Address,row.Value.Port,row.Value.Instance,row.Value.Flags))
            .DistinctBy(peer=>(peer.Address,peer.Port)).Take(24).ToArray();
    }

    internal static Task Advertise(LocalLink link,string serviceId,int port,IPAddress? expected,Func<bool> allowed,
        Action<string> report,CancellationToken owner)=>
        LocalServiceMdns.Advertise(link,Service,serviceId+"."+Service,"mtdl-"+serviceId+".local",port,
            ["flags="+AirDropProtocol.Flags.ToString(CultureInfo.InvariantCulture)],expected,allowed,report,owner);
}

internal static class LocalServiceMdns
{
    internal sealed record Service(string Type,string Instance,int Port,string[] Txt);
    private static Answer[] Records(LocalLink link,string service,string instance,string host,int port,string[] txt,uint ttl)=>
    [
        new(service,12,ttl,NameData(instance)),
        new(instance,33,ttl,ServiceData(port,host),true),
        new(instance,16,ttl,TxtData(txt),true),
        new(host,link.IsIpv6?28:1,ttl,link.Address.GetAddressBytes(),true)
    ];
    internal static async Task Advertise(LocalLink link,string service,string instance,string host,int port,string[] txt,
        IPAddress? expected,Func<bool> allowed,Action<string> report,CancellationToken owner)
        =>await Advertise(link,[new(service,instance,port,txt)],host,expected,allowed,report,owner).ConfigureAwait(false);
    internal static async Task Advertise(LocalLink link,Service[] services,string host,
        IPAddress? expected,Func<bool> allowed,Action<string> report,CancellationToken owner)
    {
        OfflineTestGuard.RequireLive("Local mDNS visibility");
        if(!allowed())return;
        try
        {
            link.RequireAvailable();
            using var socket=link.NewSocket(SocketType.Dgram,ProtocolType.Udp);
            socket.ExclusiveAddressUse=false;
            socket.SetSocketOption(SocketOptionLevel.Socket,SocketOptionName.ReuseAddress,true);
            socket.SetSocketOption(link.IsIpv6?SocketOptionLevel.IPv6:SocketOptionLevel.IP,SocketOptionName.PacketInformation,true);
            link.MulticastOutput(socket);
            var any=new IPEndPoint(link.IsIpv6?IPAddress.IPv6Any:IPAddress.Any,0);
            socket.Bind(new IPEndPoint(any.Address,5353));
            link.JoinMdns(socket);
            var group=new IPEndPoint(link.MdnsGroup,5353);
            Answer[] All(uint ttl)=>services.SelectMany(service=>Records(link,service.Type,service.Instance,host,service.Port,service.Txt,ttl))
                .Where(answer=>answer.Type is not (1 or 28)).Append(new Answer(host,link.IsIpv6?28:1,ttl,link.Address.GetAddressBytes(),true)).ToArray();
            byte[] announce=Response(0,All(20));
            using var operation=CancellationTokenSource.CreateLinkedTokenSource(owner);var token=operation.Token;
            byte[] buffer=new byte[16384];
            var incoming=socket.ReceiveMessageFromAsync(buffer.AsMemory(),SocketFlags.None,any,token).AsTask();
            var refresh=Task.Delay(1,token);
            long lastReply=0;int bursts=0;
            try
            {
                while(allowed() && !token.IsCancellationRequested)
                {
                    await Task.WhenAny(incoming,refresh).ConfigureAwait(false);token.ThrowIfCancellationRequested();
                    if(!allowed())break;
                    if(refresh.IsCompleted)
                    {
                        link.RequireAvailable();
                        // An explicitly visible session announces just this
                        // scoped service. An exact-sender session answers its
                        // queries without announcing to all other local devices.
                        if(expected==null)await socket.SendToAsync(announce.AsMemory(),SocketFlags.None,group,token).ConfigureAwait(false);
                        report(expected==null?"announced":"restricted");
                        bursts++;
                        // AWDL peers only hear us during overlapping radio
                        // windows, so repeat each visibility announcement in
                        // an ongoing burst rather than just at startup.
                        int delay=link.View.NativeAwdl?bursts%3==0?2800:RandomNumberGenerator.GetInt32(550,850):
                            bursts<=3?700:4000;
                        refresh=Task.Delay(delay,token);
                    }
                    if(!incoming.IsCompleted)continue;
                    var packet=await incoming.ConfigureAwait(false);
                    if(packet.PacketInformation.Interface==link.Index && packet.RemoteEndPoint is IPEndPoint peer &&
                        link.IsPeer(peer.Address,expected) && (packet.SocketFlags&SocketFlags.Truncated)==0)
                    {
                        long now=Environment.TickCount64;
                        if(now-lastReply>=120)
                        {
                            try
                            {
                                var query=Parse(buffer.AsSpan(0,packet.ReceivedBytes).ToArray());
                                bool relevant=(query.Flags&0x8000)==0 && query.Questions.Any(question=>
                                    (question.Class&0x7fff)==1 && question.Type is 1 or 12 or 16 or 28 or 33 or 255 &&
                                    (services.Any(service=>question.Name.Equals(service.Type,StringComparison.OrdinalIgnoreCase) ||
                                     question.Name.Equals(service.Instance,StringComparison.OrdinalIgnoreCase)) ||
                                     question.Name.Equals(host,StringComparison.OrdinalIgnoreCase)));
                                if(relevant && allowed())
                                {
                                    bool legacy=peer.Port!=5353;
                                    bool unicast=expected!=null || legacy || query.Questions.Any(question=>(question.Class&0x8000)!=0);
                                    byte[] response=Response(legacy?query.Id:0,All(20),legacy?query.Questions:null,legacy);
                                    await socket.SendToAsync(response.AsMemory(),SocketFlags.None,
                                        unicast?new IPEndPoint(link.Peer(peer.Address.ToString()),peer.Port):group,token).ConfigureAwait(false);
                                    lastReply=now;
                                }
                            }
                            catch(Exception error)when(error is IOException or FormatException or ArgumentException){}
                        }
                    }
                    incoming=socket.ReceiveMessageFromAsync(buffer.AsMemory(),SocketFlags.None,any,token).AsTask();
                }
            }
            finally
            {
                await operation.CancelAsync().ConfigureAwait(false);
                await Task.WhenAll((Task)incoming,refresh).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                if(expected==null && allowed() && link.Available())
                {
                    using var goodbye=new CancellationTokenSource(TimeSpan.FromMilliseconds(400));
                    try
                    {
                        byte[] retired=Response(0,All(0));
                        await socket.SendToAsync(retired.AsMemory(),SocketFlags.None,group,goodbye.Token).ConfigureAwait(false);
                    }
                    catch(Exception error)when(error is SocketException or IOException or OperationCanceledException){}
                }
            }
        }
        catch(Exception error)when(error is SocketException or IOException or OperationCanceledException or NetworkInformationException or FormatException)
        {if(allowed() && !owner.IsCancellationRequested)report("unavailable");}
    }
}
