using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using static MultiTunnelDL.Core.DnsSdWire;

namespace MultiTunnelDL.Core;

public sealed record QuickShareDiscoveryRequest(string Adapter,int Seconds=8,bool Confirm=false,bool Wake=false);
public sealed record QuickSharePeer(string Address,int Port,string Name,string EndpointId,int DeviceType);

internal static class QuickShareMdns
{
    private const string Service="_FC9F5ED42C8A._tcp.local";
    private static readonly IPAddress Group=IPAddress.Parse("224.0.0.251");
    private sealed record Detail(string Instance,string? Name=null,string? Target=null,int Port=0,int Device=0,long Until=0);
    private static string DeviceName(int type)=>type switch
    {1=>"Telephone",2=>"Tablet",3=>"Computer",4=>"TV",_=>"Quick share device"};
    private static string Url64(byte[] bytes)=>Convert.ToBase64String(bytes).TrimEnd('=').Replace('+','-').Replace('/','_');
    private static byte[] Decode64(string value)
    {
        if(value.Length>512 || !value.All(c=>char.IsAsciiLetterOrDigit(c) || c is '_' or '-'))throw new FormatException(I18n.Diagnostic("Invalid nearby device identifier.", "e46890779b52"));
        string base64=value.Replace('_','/').Replace('-','+');
        return Convert.FromBase64String(base64.PadRight((base64.Length+3)/4*4,'='));
    }
    private static string? Endpoint(string instance)
    {
        if(!instance.EndsWith("."+Service,StringComparison.OrdinalIgnoreCase))return null;
        try
        {
            var bytes=Decode64(instance[..^(Service.Length+1)]);
            if(bytes.Length!=10 || bytes[0]!=0x23 || bytes[5]!=0xfc || bytes[6]!=0x9f || bytes[7]!=0x5e)return null;
            string id=Encoding.ASCII.GetString(bytes,1,4);
            return id.All(char.IsAsciiLetterOrDigit)?id:null;
        }
        catch(FormatException){return null;}
    }
    private static byte[] Announcement(int id,string instance,string host,int port,byte[] info,IPAddress adapter,uint ttl,bool legacy,
        Question[]? questions=null)
    {
        using var stream=new MemoryStream();
        Question[] echoed=legacy?(questions??[]):[];
        Put16(stream,id);Put16(stream,0x8400);Put16(stream,echoed.Length);Put16(stream,4);Put16(stream,0);Put16(stream,0);
        foreach(var question in echoed)
        {PutName(stream,question.Name);Put16(stream,question.Type);Put16(stream,question.Class&0x7fff);}
        void Resource(string owner,int type,bool flush,byte[] bytes)
        {
            PutName(stream,owner);Put16(stream,type);Put16(stream,flush && !legacy?0x8001:1);
            Put32(stream,ttl);Put16(stream,bytes.Length);stream.Write(bytes);
        }
        Resource(Service,12,false,NameData(instance));
        using var srv=new MemoryStream();Put16(srv,0);Put16(srv,0);Put16(srv,port);PutName(srv,host);
        Resource(instance,33,true,srv.ToArray());
        byte[] txt=Encoding.ASCII.GetBytes("n="+Url64(info));
        Resource(instance,16,true,[(byte)txt.Length,..txt]);
        Resource(host,1,true,adapter.GetAddressBytes());
        return stream.ToArray();
    }
    internal static async Task<QuickSharePeer[]> Discover(IPAddress adapter,int seconds,Func<bool> allowed,CancellationToken owner,string? adapterId=null)
    {
        OfflineTestGuard.RequireLive("Quick-Share-mDNS");
        if(!TunerConfig.PrivateAddress(adapter) || seconds is <2 or >15 || !allowed())throw new FormatException(I18n.Diagnostic("Select a home home adapter for Quick Share.", "9aa4c9ec7de5"));
        var link=LocalLink.Select(adapter.ToString(),adapterId);
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(owner);
        timeout.CancelAfter(TimeSpan.FromSeconds(seconds));
        using var socket=link.NewSocket(SocketType.Dgram,ProtocolType.Udp);
        socket.Bind(new IPEndPoint(adapter,0));link.MulticastOutput(socket);
        socket.SetSocketOption(SocketOptionLevel.IP,SocketOptionName.PacketInformation,true);
        int id=RandomNumberGenerator.GetInt32(1,65536);
        var details=new Dictionary<(IPAddress Peer,string Instance),Detail>();
        var hosts=new Dictionary<(IPAddress Peer,string Host),long>();
        var requested=new Dictionary<string,long>(StringComparer.OrdinalIgnoreCase);
        var buffer=new byte[16384];
        long nextQuery=0;
        async Task QueryName(string name,int type,bool force=false)
        {
            string key=type+":"+name;
            long now=Environment.TickCount64;
            if(!force && requested.TryGetValue(key,out long last) && now-last<2200)return;
            if(requested.Count>=256 && !requested.ContainsKey(key))return;
            requested[key]=now;
            await socket.SendToAsync(Query(id,name,type).AsMemory(),SocketFlags.None,new IPEndPoint(Group,5353),timeout.Token).ConfigureAwait(false);
        }
        try
        {
            while(!timeout.IsCancellationRequested && allowed())
            {
                long now=Environment.TickCount64;
                if(now>=nextQuery)
                {
                    link.RequireAvailable();await QueryName(Service,12,true).ConfigureAwait(false);nextQuery=now+1800;
                    foreach(var key in details.Where(pair=>pair.Value.Until>0 && pair.Value.Until<=now).Select(pair=>pair.Key).ToArray())details.Remove(key);
                    foreach(var key in hosts.Where(pair=>pair.Value<=now).Select(pair=>pair.Key).ToArray())hosts.Remove(key);
                    foreach(var item in details.Values.Where(item=>item.Port==0 || item.Name==null).Take(32))
                        await QueryName(item.Instance,255).ConfigureAwait(false);
                    foreach(var pair in details.Where(pair=>pair.Value.Target!=null && !hosts.ContainsKey((pair.Key.Peer,pair.Value.Target))).Take(32))
                        await QueryName(pair.Value.Target!,1).ConfigureAwait(false);
                }
                using var read=CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);read.CancelAfter(600);
                SocketReceiveMessageFromResult packet;
                try{packet=await socket.ReceiveMessageFromAsync(buffer.AsMemory(),SocketFlags.None,new IPEndPoint(IPAddress.Any,0),read.Token).ConfigureAwait(false);}
                catch(OperationCanceledException)when(!timeout.IsCancellationRequested){continue;}
                if(packet.PacketInformation.Interface!=link.Index || (packet.SocketFlags&SocketFlags.Truncated)!=0 ||
                    packet.RemoteEndPoint is not IPEndPoint remote || !link.IsPeer(remote.Address) || remote.Port!=5353)continue;
                byte[] data=buffer.AsSpan(0,packet.ReceivedBytes).ToArray();
                try
                {
                    var message=Parse(data);
                    if((message.Flags&0x8000)==0 || message.Id!=0 && message.Id!=id)continue;
                    foreach(var record in message.Records)
                    {
                        if((record.Class&0x7fff)!=1)continue;
                        long expiry=now+Math.Clamp((long)record.Ttl,0,120)*1000L;
                        int offset=record.Offset,end=offset+record.Length;
                        if(record.Type==1 && record.Length==4 && hosts.Count<512)
                        {
                            var ip=new IPAddress(data.AsSpan(offset,4));
                            if(ip.Equals(remote.Address))
                            {
                                var addressKey=(remote.Address,record.Owner.ToLowerInvariant());
                                if(record.Ttl==0)hosts.Remove(addressKey);else hosts[addressKey]=expiry;
                            }
                            continue;
                        }
                        if(record.Type==12 && record.Owner.Equals(Service,StringComparison.OrdinalIgnoreCase))
                        {
                            string instance=Name(data,ref offset);
                            if(offset==end && Endpoint(instance)!=null)
                            {
                                var instanceKey=(remote.Address,instance.ToLowerInvariant());
                                if(record.Ttl==0)details.Remove(instanceKey);
                                else if(details.TryGetValue(instanceKey,out var known))details[instanceKey]=known with{Until=expiry};
                                else if(details.Count<128)details.Add(instanceKey,new(instance,Until:expiry));
                            }
                            continue;
                        }
                        if(Endpoint(record.Owner)==null)continue;
                        var key=(remote.Address,record.Owner.ToLowerInvariant());
                        if(record.Ttl==0){details.Remove(key);continue;}
                        if(!details.TryGetValue(key,out var detail))
                        {
                            if(details.Count>=128)continue;
                            detail=new(record.Owner);
                        }
                        if(record.Type==33 && record.Length>=7)
                        {
                            _=U16(data,ref offset);_=U16(data,ref offset);int port=U16(data,ref offset);
                            string host=Name(data,ref offset);
                            if(offset==end && port>0 && host.EndsWith(".local",StringComparison.OrdinalIgnoreCase))
                                detail=detail with{Port=port,Target=host.ToLowerInvariant()};
                        }
                        else if(record.Type==16)
                        {
                            while(offset<end)
                            {
                                int len=data[offset++];if(offset+len>end)throw new IOException(I18n.Diagnostic("Invalid mDNS-TXT field.", "becbeda7e2cc"));
                                string value=Encoding.ASCII.GetString(data,offset,len);offset+=len;
                                if(!value.StartsWith("n=",StringComparison.Ordinal))continue;
                                var info=Decode64(value[2..]);
                                if(info.Length==17)
                                {
                                    int type=(info[0]>>1)&7;detail=detail with{Name=DeviceName(type)+" · Name hidden",Device=type};
                                }
                                else if(info.Length>=18 && (info[0]&16)==0)
                                {
                                    string name=QuickShareTransport.ParseEndpointInfo(info);
                                    if(name!="")detail=detail with{Name=name,Device=(info[0]>>1)&7};
                                }
                            }
                        }
                        details[key]=detail with{Until=expiry};
                    }
                    foreach(var detail in details.Values.Where(detail=>detail.Port==0 || detail.Name==null).Take(32))
                    {
                        await QueryName(detail.Instance,255).ConfigureAwait(false);
                    }
                    foreach(var pair in details.Where(pair=>pair.Value.Target!=null &&
                        !hosts.ContainsKey((pair.Key.Peer,pair.Value.Target))).Take(32))
                    {
                        string host=pair.Value.Target!;
                        await QueryName(host,1).ConfigureAwait(false);
                    }
                }
                catch(Exception error)when(error is IOException or FormatException or ArgumentException){}
            }
        }
        catch(OperationCanceledException)when(!owner.IsCancellationRequested){}
        owner.ThrowIfCancellationRequested();
        if(!allowed() || !link.Available())throw new IOException(I18n.Diagnostic("Quick-Share device recognition has been revoked.", "ca916a386cfd"));
        long finished=Environment.TickCount64;
        return details.Where(pair=>pair.Value.Until>finished && pair.Value.Port>0 && pair.Value.Name!=null && pair.Value.Target!=null &&
            hosts.TryGetValue((pair.Key.Peer,pair.Value.Target),out long expires) && expires>finished)
            .Select(pair=>new QuickSharePeer(pair.Key.Peer.ToString(),pair.Value.Port,pair.Value.Name!,Endpoint(pair.Value.Instance)!,pair.Value.Device))
            .DistinctBy(peer=>(peer.Address,peer.Port)).OrderBy(peer=>peer.Name,StringComparer.CurrentCultureIgnoreCase).ToArray();
    }
    internal static async Task Advertise(IPAddress adapter,IPAddress sender,int port,string name,Func<bool> allowed,
        Action<string> report,CancellationToken token)
    {
        OfflineTestGuard.RequireLive("Quick-Share mDNS announcement");
        string endpoint=QuickShareTransport.NewEndpointId();
        string instance=Url64([0x23,..Encoding.ASCII.GetBytes(endpoint),0xfc,0x9f,0x5e,0,0])+"."+Service;
        string host="mtdl-"+Guid.NewGuid().ToString("N")[..12]+".local";
        byte[] info=QuickShareTransport.EndpointInfo(name);
        Socket? socket=null;
        try
        {
            int index=MulticastTuner.InterfaceIndex(adapter);
            OfflineTestGuard.RequireLive();
            socket=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp){ExclusiveAddressUse=false};
            socket.SetSocketOption(SocketOptionLevel.Socket,SocketOptionName.ReuseAddress,true);
            socket.SetSocketOption(SocketOptionLevel.IP,SocketOptionName.PacketInformation,true);
            // Winsock IP_UNICAST_IF (31) constrains even legacy unicast replies
            // to the selected adapter. This is a socket option only.
            socket.SetSocketOption(SocketOptionLevel.IP,(SocketOptionName)31,IPAddress.HostToNetworkOrder(index));
            socket.SetSocketOption(SocketOptionLevel.IP,SocketOptionName.MulticastInterface,adapter.GetAddressBytes());
            socket.SetSocketOption(SocketOptionLevel.IP,SocketOptionName.MulticastTimeToLive,255);
            socket.Bind(new IPEndPoint(IPAddress.Any,5353));
            socket.SetSocketOption(SocketOptionLevel.IP,SocketOptionName.AddMembership,new MulticastOption(Group,adapter));
            if(!allowed())return;
            await socket.SendToAsync(Announcement(0,instance,host,port,info,adapter,120,false).AsMemory(),SocketFlags.None,
                new IPEndPoint(Group,5353),token).ConfigureAwait(false);
            report("announced");
            var buffer=new byte[16384];
            using var reading=CancellationTokenSource.CreateLinkedTokenSource(token);
            var read=socket.ReceiveMessageFromAsync(buffer.AsMemory(),SocketFlags.None,new IPEndPoint(IPAddress.Any,0),reading.Token).AsTask();
            var refresh=Task.Delay(30000,reading.Token);
            try
            {
                while(!token.IsCancellationRequested && allowed())
                {
                    await Task.WhenAny(read,refresh).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    if(read.IsCompleted)
                    {
                        var packet=await read.ConfigureAwait(false);
                        if(packet.PacketInformation.Interface==index && packet.RemoteEndPoint is IPEndPoint peer &&
                            peer.Address.Equals(sender) && (packet.SocketFlags&SocketFlags.Truncated)==0)
                        {
                            try
                            {
                                var query=Parse(buffer.AsSpan(0,packet.ReceivedBytes).ToArray());
                                if((query.Flags&0x8000)==0 && query.Questions.Any(question=>
                                    (question.Name.Equals(Service,StringComparison.OrdinalIgnoreCase) ||
                                    question.Name.Equals(instance,StringComparison.OrdinalIgnoreCase) ||
                                    question.Name.Equals(host,StringComparison.OrdinalIgnoreCase)) && question.Type is 1 or 12 or 16 or 33 or 255))
                                {
                                    bool legacy=peer.Port!=5353;
                                    bool unicast=legacy || query.Questions.Any(question=>(question.Class&0x8000)!=0);
                                    var destination=unicast?peer:new IPEndPoint(Group,5353);
                                    await socket.SendToAsync(Announcement(legacy?query.Id:0,instance,host,port,info,adapter,120,legacy,query.Questions).AsMemory(),
                                        SocketFlags.None,destination,token).ConfigureAwait(false);
                                }
                            }
                            catch(Exception error)when(error is IOException or FormatException or ArgumentException){}
                        }
                        read=socket.ReceiveMessageFromAsync(buffer.AsMemory(),SocketFlags.None,new IPEndPoint(IPAddress.Any,0),reading.Token).AsTask();
                    }
                    if(refresh.IsCompleted)
                    {
                        if(!allowed())break;
                        await socket.SendToAsync(Announcement(0,instance,host,port,info,adapter,120,false).AsMemory(),SocketFlags.None,
                            new IPEndPoint(Group,5353),token).ConfigureAwait(false);
                        refresh=Task.Delay(30000,reading.Token);
                    }
                }
            }
            finally
            {
                await reading.CancelAsync().ConfigureAwait(false);
                await Task.WhenAll(read,refresh).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                // Withdraw the temporary service only while the socket is still usable.
                if(!token.IsCancellationRequested && allowed())
                {
                    using var goodbye=new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
                    try{await socket.SendToAsync(Announcement(0,instance,host,port,info,adapter,0,false).AsMemory(),
                        SocketFlags.None,new IPEndPoint(Group,5353),goodbye.Token).ConfigureAwait(false);}
                    catch(Exception error)when(error is SocketException or OperationCanceledException or ObjectDisposedException){}
                }
            }
        }
        catch(Exception error)when(error is SocketException or IOException or OperationCanceledException or FormatException)
        {if(!token.IsCancellationRequested)report("unavailable");}
        finally{socket?.Dispose();}
    }
}
