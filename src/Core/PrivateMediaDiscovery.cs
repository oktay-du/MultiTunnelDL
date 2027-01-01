using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using static MultiTunnelDL.Core.DnsSdWire;

namespace MultiTunnelDL.Core;

public sealed record PrivateMediaDiscoverRequest(string Adapter,string Kind,int Seconds=6,string? AdapterId=null,bool Confirm=false);
public sealed record PrivateMediaDiscovered(string Kind,string Name,string Peer,int Port,string Adapter,string AdapterId,string Service,
    string? Path=null,string? DeviceId=null,int? MapperPort=null,int? MountPort=null,string? Mode=null,bool RequiresTls=false,string? Security=null);

internal static class PrivateMediaDiscovery
{
    private sealed record Detail(string Name,string Service,string? Host=null,int Port=0,long Expires=0,long PtrUntil=0,long SrvUntil=0,
        long TxtUntil=0,string? Path=null,int? MapperPort=null,int? MountPort=null,string? Mode=null,bool RequiresTls=false,
        string? FriendlyName=null,string? DeviceId=null,string? Security=null,int LyraPort=0);
    private static string[] Types(string kind)=>kind switch
    {
        "snapcast"=>["_snapcast-ctrl._tcp.local","_snapcast-jsonrpc._tcp.local"],"daap"=>["_daap._tcp.local"],
        "dacp"=>["_dacp._tcp.local","_daap._tcp.local"],"mpd"=>["_mpd._tcp.local"],"soundbridge"=>["_roku-rcp._tcp.local"],
        "smb"=>["_smb._tcp.local"],"nfs"=>["_nfs._tcp.local"],
        "webdav"=>["_webdavs._tcp.local","_webdav._tcp.local"],"sftp"=>["_sftp-ssh._tcp.local","_ssh._tcp.local"],
        "ftp"=>["_ftp._tcp.local","_ftps._tcp.local"],"airplay"=>["_airplay._tcp.local"],
        "raop"=>["_raop._tcp.local"],"cast"=>["_googlecast._tcp.local"],
        "webrtc"=>["_mtdl-rtc._tcp.local"],
        "xiaomi-lyra"=>["_lyra-mdns._udp.local","_mi-connect._udp.local"],
        _=>throw new FormatException(I18n.Diagnostic("Select device protocol.", "8c9b07fa96d7"))
    };
    internal static bool SupportsMdns(string kind)=>kind is "snapcast" or "daap" or "dacp" or "mpd" or "soundbridge" or "smb" or "nfs" or
        "webdav" or "sftp" or "ftp" or "airplay" or "raop" or "cast" or "webrtc" or "xiaomi-lyra";
    internal static Task<PrivateMediaDiscovered[]> Discover(LocalLink link,string kind,int seconds,Func<bool> allowed,CancellationToken token)
        =>kind=="lms"?LmsDiscovery.Discover(link,seconds,allowed,token):
            kind is "roku" or "sonos"?DiscoverSsdp(link,[kind],seconds,allowed,token):DiscoverMdns(link,[kind],seconds,allowed,token);
    internal static async Task<PrivateMediaDiscovered[]> DiscoverMdns(LocalLink link,string[] kinds,int seconds,Func<bool> allowed,CancellationToken owner)
    {
        OfflineTestGuard.RequireLive("Local media device detection");
        if(kinds.Length is <1 or >16||kinds.Any(kind=>!SupportsMdns(kind)))throw new FormatException(I18n.Diagnostic("Select DNS SD protocols.", "08b3d9a0a371"));
        var serviceKinds=kinds.Distinct(StringComparer.Ordinal).SelectMany(kind=>Types(kind).Select(service=>(kind,service)))
            .GroupBy(item=>item.service,StringComparer.OrdinalIgnoreCase).ToDictionary(group=>group.Key,group=>group.Select(item=>item.kind).ToArray(),
                StringComparer.OrdinalIgnoreCase);
        string[] services=serviceKinds.Keys.ToArray();
        if(!allowed())throw new IOException(I18n.Diagnostic("Media device recognition was revoked.", "65b6e6f29c9a"));
        link.RequireAvailable();using var socket=link.NewSocket(SocketType.Dgram,ProtocolType.Udp);link.MulticastOutput(socket);
        socket.SetSocketOption(link.IsIpv6?SocketOptionLevel.IPv6:SocketOptionLevel.IP,SocketOptionName.PacketInformation,true);
        socket.Bind(new IPEndPoint(link.Address,0));var target=new IPEndPoint(link.MdnsGroup,5353);
        var any=new IPEndPoint(link.IsIpv6?IPAddress.IPv6Any:IPAddress.Any,0);
        using var duration=CancellationTokenSource.CreateLinkedTokenSource(owner);duration.CancelAfter(TimeSpan.FromSeconds(seconds));
        var token=duration.Token;int id=RandomNumberGenerator.GetInt32(1,65536);
        var found=new Dictionary<(string Peer,string Instance),Detail>();
        var hosts=new Dictionary<(string Peer,string Host),long>();byte[] buffer=new byte[16384];
        Task<SocketReceiveMessageFromResult>? incoming=null;Task? tick=null;
        async Task Ask(IEnumerable<(string Name,int Type)> questions,bool individual=false)
        {
            if(!allowed())throw new OperationCanceledException(token);
            foreach(var batch in questions.Distinct().Chunk(individual?1:8))
            {
                byte[] query=QueryMany(id,batch);
                if(query.Length<=1232)await socket.SendToAsync(query.AsMemory(),SocketFlags.None,target,token).ConfigureAwait(false);
                else foreach(var question in batch)
                    await socket.SendToAsync(Query(id,question.Name,question.Type).AsMemory(),SocketFlags.None,target,token).ConfigureAwait(false);
            }
        }
        string? ServiceOf(string instance)=>services.FirstOrDefault(service=>instance.EndsWith("."+service,StringComparison.OrdinalIgnoreCase)&&instance.Length>service.Length+1);
        try
        {
            await Ask(services.Select(service=>(service,12))).ConfigureAwait(false);
            int rounds=0;
            incoming=socket.ReceiveMessageFromAsync(buffer.AsMemory(),SocketFlags.None,any,token).AsTask();tick=Task.Delay(1400,token);
            while(allowed()&&!token.IsCancellationRequested)
            {
                await Task.WhenAny(incoming,tick).ConfigureAwait(false);token.ThrowIfCancellationRequested();long now=Environment.TickCount64;
                if(incoming.IsCompleted)
                {
                    var result=await incoming.ConfigureAwait(false);
                    if(result.RemoteEndPoint is IPEndPoint sender&&sender.Port==5353&&result.PacketInformation.Interface==link.Index&&
                        link.IsPeer(sender.Address)&&(result.SocketFlags&SocketFlags.Truncated)==0)
                    {
                        string peer=link.Peer(sender.Address.ToString()).ToString();byte[] packet=buffer.AsSpan(0,result.ReceivedBytes).ToArray();
                        try
                        {
                            var message=Parse(packet);
                            if((message.Flags&0x8000)!=0&&(message.Id==0||message.Id==id))
                            foreach(var record in message.Records)
                            {
                                if((record.Class&0x7fff)!=1)continue;
                                long expiry=now+Math.Min(120000L,record.Ttl*1000L);int offset=record.Offset,end=offset+record.Length;
                                if(record.Type==(link.IsIpv6?28:1)&&packet.AsSpan(offset,record.Length).SequenceEqual(sender.Address.GetAddressBytes()))
                                {
                                    var key=(peer,record.Owner.ToLowerInvariant());
                                    if(record.Ttl==0)hosts.Remove(key);else if(hosts.Count<512||hosts.ContainsKey(key))hosts[key]=expiry;
                                    continue;
                                }
                                string instance=record.Owner;bool ptr=record.Type==12&&services.Contains(record.Owner,StringComparer.OrdinalIgnoreCase);
                                if(ptr){instance=Name(packet,ref offset);if(offset!=end)continue;}
                                string? service=ServiceOf(instance);if(service==null||ptr&&!service.Equals(record.Owner,StringComparison.OrdinalIgnoreCase))continue;
                                var entryKey=(peer,instance.ToLowerInvariant());
                                if(record.Ttl==0){found.Remove(entryKey);continue;}
                                if(!found.TryGetValue(entryKey,out var detail))
                                {
                                    if(found.Count>=512)continue;detail=new(instance,service);
                                }
                                if(ptr)detail=detail with{PtrUntil=expiry};
                                if(record.Type==33&&record.Length>=7)
                                {
                                    _=U16(packet,ref offset);_=U16(packet,ref offset);int port=U16(packet,ref offset);string host=Name(packet,ref offset);
                                    if(offset!=end||port==0||!host.EndsWith(".local",StringComparison.OrdinalIgnoreCase))continue;
                                    detail=detail with{Host=host.ToLowerInvariant(),Port=port,SrvUntil=expiry};
                                }
                                if(record.Type==16)
                                {
                                    var values=Txt(packet,record);
                                    string? path=values.GetValueOrDefault("path");
                                    if(path is {Length:>0 and <=220}&&path.StartsWith('/')&&!path.Any(c=>char.IsControl(c)||c is '?' or '#'))
                                        detail=detail with{Path=path};
                                    if(service.Equals("_nfs._tcp.local",StringComparison.OrdinalIgnoreCase))
                                    {
                                        int? Port(string key)=>int.TryParse(values.GetValueOrDefault(key),out int port)&&port is >0 and <=65535?port:null;
                                        string? version=values.GetValueOrDefault("version");
                                        detail=detail with{MapperPort=Port("rpcbind"),MountPort=Port("mountd"),Mode=version is "3" or "4.0" or "4.1" or "4.2"?version:null,
                                            RequiresTls=values.GetValueOrDefault("tls")=="required",
                                            Security=RpcGssOptions.IsKerberos(values.GetValueOrDefault("auth"))?values.GetValueOrDefault("auth"):null};
                                    }
                                    string? mode=values.GetValueOrDefault("tls");
                                    if(serviceKinds[service].Contains("ftp")&&mode is ("explicit" or "implicit" or "plain"))
                                        detail=detail with{Mode=mode};
                                    if(serviceKinds[service].Contains("webrtc"))
                                    {
                                        string? kind=values.GetValueOrDefault("kind");
                                        detail=detail with{Mode=values.GetValueOrDefault("v")=="1"&&kind is ("files" or "media")?kind:null,
                                            RequiresTls=true};
                                    }
                                    if(serviceKinds[service].Contains("xiaomi-lyra"))
                                    {
                                        var endpoint=XiaomiLyraDiscovery.Parse(values.GetValueOrDefault("AppData"));
                                        detail=detail with{LyraPort=endpoint?.Port??0,FriendlyName=endpoint?.Name,
                                            Mode=endpoint==null?null:endpoint.DeviceType.ToString(),RequiresTls=false};
                                    }
                                    if(serviceKinds[service].Any(kind=>kind is "airplay" or "raop" or "cast"))
                                    {
                                        string? friendly=values.GetValueOrDefault("fn")??values.GetValueOrDefault("name");
                                        string? device=values.GetValueOrDefault("id")??values.GetValueOrDefault("deviceid");
                                        detail=detail with{FriendlyName=TvLibrary.Title(friendly,100),
                                            DeviceId=device is {Length:>0 and <=128}&&!device.Any(char.IsControl)?device:null};
                                    }
                                    if(service.Equals("_daap._tcp.local",StringComparison.OrdinalIgnoreCase))
                                    {
                                        string? library=values.GetValueOrDefault("Machine Name")??values.GetValueOrDefault("name");
                                        string? database=values.GetValueOrDefault("Database ID");
                                        string? password=values.GetValueOrDefault("Password");
                                        detail=detail with{FriendlyName=TvLibrary.Title(library,100),
                                            DeviceId=database is {Length:>0 and <=32}&&database.All(char.IsAsciiHexDigit)?database:null,
                                            Security=string.Equals(password,"true",StringComparison.OrdinalIgnoreCase)?"password":
                                                string.Equals(password,"false",StringComparison.OrdinalIgnoreCase)?"none":null};
                                    }
                                    detail=detail with{TxtUntil=expiry};
                                }
                                found[entryKey]=detail with{Expires=Math.Max(detail.Expires,expiry)};
                            }
                        }
                        catch(Exception error)when(error is IOException or FormatException or ArgumentException){}
                    }
                    incoming=socket.ReceiveMessageFromAsync(buffer.AsMemory(),SocketFlags.None,any,token).AsTask();
                }
                if(tick.IsCompleted)
                {
                    link.RequireAvailable();
                    foreach(var entry in found.Where(item=>item.Value.Expires<=now).ToArray())found.Remove(entry.Key);
                    foreach(var entry in hosts.Where(item=>item.Value<=now).ToArray())hosts.Remove(entry.Key);
                    await Ask(services.Select(service=>(service,12)),individual:++rounds%3==0).ConfigureAwait(false);
                    var follow=new List<(string Name,int Type)>();
                    foreach(var entry in found.Take(24))
                    {
                        var detail=entry.Value;
                        if(detail.Host==null||detail.SrvUntil<=now)follow.Add((detail.Name,33));
                        else if(!hosts.TryGetValue((entry.Key.Peer,detail.Host),out long until)||until<=now)
                            follow.Add((detail.Host,link.IsIpv6?28:1));
                        if(detail.TxtUntil<=now)follow.Add((detail.Name,16));
                    }
                    await Ask(follow).ConfigureAwait(false);
                    tick=Task.Delay(1400,token);
                }
            }
        }
        catch(OperationCanceledException)when(!owner.IsCancellationRequested){}
        finally
        {
            await duration.CancelAsync().ConfigureAwait(false);
            await Task.WhenAll((Task?)incoming??Task.CompletedTask,tick??Task.CompletedTask).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
        owner.ThrowIfCancellationRequested();if(!allowed()||!link.Available())throw new IOException(I18n.Diagnostic("Media device detection has been terminated.", "3290f00b1a3b"));
        long completed=Environment.TickCount64;
        return found.Where(item=>item.Value.PtrUntil>completed&&item.Value.SrvUntil>completed&&item.Value.Host!=null&&item.Value.Port>0&&
                hosts.TryGetValue((item.Key.Peer,item.Value.Host),out long expiry)&&expiry>completed)
            .SelectMany(item=>serviceKinds[item.Value.Service].Select(kind=>
            {
                var value=item.Value;bool fresh=value.TxtUntil>completed;
                string name=fresh&&!string.IsNullOrWhiteSpace(value.FriendlyName)?value.FriendlyName:
                    TvLibrary.Title(value.Name[..^(value.Service.Length+1)],100);
                int port=kind=="xiaomi-lyra"?(fresh?value.LyraPort:0):value.Port;
                return new PrivateMediaDiscovered(kind,name,item.Key.Peer,port,link.View.Address,link.View.Id,value.Service,
                    fresh?value.Path:null,fresh?value.DeviceId:null,MapperPort:fresh?value.MapperPort:null,
                    MountPort:fresh?value.MountPort:null,Mode:fresh?value.Mode:null,RequiresTls:fresh&&value.RequiresTls,Security:fresh?value.Security:null);
            }))
            .Where(item=>item.Kind!="webrtc"||item.Mode is ("files" or "media"))
            .Where(item=>item.Kind!="xiaomi-lyra"||item.Port>0)
            .DistinctBy(item=>(item.Kind,item.Peer,item.Port,item.Service)).GroupBy(item=>item.Kind)
            .SelectMany(group=>group.Take(32)).Take(256).ToArray();
    }
    private static string SsdpType(string kind)=>kind switch
    {
        "roku"=>"roku:ecp","dlna-renderer"=>"urn:schemas-upnp-org:device:MediaRenderer:1",
        "dlna-server"=>"urn:schemas-upnp-org:device:MediaServer:1","sonos"=>"urn:schemas-upnp-org:device:ZonePlayer:1",
        _=>throw new FormatException(I18n.Diagnostic("Select the SSDP service.", "805d9b92ed2f"))
    };
    internal static async Task<PrivateMediaDiscovered[]> DiscoverSsdp(LocalLink link,string[] kinds,int seconds,Func<bool> allowed,CancellationToken owner)
    {
        OfflineTestGuard.RequireLive("Local SSDP device detection");
        if(link.IsIpv6)throw new FormatException(I18n.Diagnostic("This SSDP detection requires the local IPv4 adapter.", "3759c3e1035b"));
        if(kinds.Length is <1 or >4)throw new FormatException(I18n.Diagnostic("Select SSDP services.", "c21af6869cce"));
        var queries=kinds.Distinct(StringComparer.Ordinal).ToDictionary(SsdpType,kind=>kind,StringComparer.OrdinalIgnoreCase);
        link.RequireAvailable();using var socket=link.NewSocket(SocketType.Dgram,ProtocolType.Udp);link.MulticastOutput(socket);
        socket.SetSocketOption(SocketOptionLevel.IP,SocketOptionName.MulticastTimeToLive,2);
        socket.SetSocketOption(SocketOptionLevel.IP,SocketOptionName.PacketInformation,true);
        socket.Bind(new IPEndPoint(link.Address,0));
        var target=new IPEndPoint(IPAddress.Parse("239.255.255.250"),1900);
        using var duration=CancellationTokenSource.CreateLinkedTokenSource(owner);duration.CancelAfter(TimeSpan.FromSeconds(seconds));
        var token=duration.Token;var results=new Dictionary<(string Kind,string Peer,int Port,string Path),PrivateMediaDiscovered>();byte[] buffer=new byte[8192];
        try
        {
            if(!allowed())throw new OperationCanceledException(token);
            foreach(string service in queries.Keys)
            {
                byte[] query=Encoding.ASCII.GetBytes("M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 2\r\nST: "+service+"\r\n\r\n");
                if(!allowed())throw new OperationCanceledException(token);
                await socket.SendToAsync(query.AsMemory(),SocketFlags.None,target,token).ConfigureAwait(false);
            }
            while(allowed()&&!token.IsCancellationRequested)
            {
                var packet=await socket.ReceiveMessageFromAsync(buffer.AsMemory(),SocketFlags.None,new IPEndPoint(IPAddress.Any,0),token).ConfigureAwait(false);
                if(packet.RemoteEndPoint is not IPEndPoint sender||packet.PacketInformation.Interface!=link.Index||!link.IsPeer(sender.Address)||
                    (packet.SocketFlags&SocketFlags.Truncated)!=0)continue;
                string[] lines=Encoding.ASCII.GetString(buffer,0,packet.ReceivedBytes).Split("\r\n",StringSplitOptions.RemoveEmptyEntries);
                if(lines.Length is <3 or >32||!lines[0].StartsWith("HTTP/1.1 200",StringComparison.Ordinal))continue;
                var headers=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);bool valid=true;
                foreach(string line in lines.Skip(1))
                {
                    int separator=line.IndexOf(':');if(separator<=0||!headers.TryAdd(line[..separator].Trim(),line[(separator+1)..].Trim())){valid=false;break;}
                }
                string service=headers.GetValueOrDefault("ST")??"";
                string? kind=queries.GetValueOrDefault(service);
                if(kind==null)
                    kind=queries.FirstOrDefault(query=>query.Value!="roku"&&service.StartsWith(query.Key[..^1],StringComparison.OrdinalIgnoreCase)&&
                        int.TryParse(service[(query.Key.Length-1)..],out int version)&&version is >=1 and <=4).Value;
                if(!valid||kind==null||!Uri.TryCreate(headers.GetValueOrDefault("LOCATION"),UriKind.Absolute,out var location)||
                    location.Scheme is not ("http" or "https")||kind is ("roku" or "sonos")&&location.Scheme!="http"||location.UserInfo.Length>0||
                    location.Port<1||location.Query.Length>0||location.Fragment.Length>0||location.AbsolutePath.Length>512||
                    !IPAddress.TryParse(location.DnsSafeHost,out var ip)||!link.IsPeer(ip,sender.Address))continue;
                string peer=link.Peer(sender.Address.ToString()).ToString();
                string? identity=headers.GetValueOrDefault("USN")?.Split("::",2,StringSplitOptions.None)[0];
                if(identity is not {Length:>0 and <=160}||identity.Any(char.IsControl))identity=null;
                string label=kind switch{"roku"=>"Roku","sonos"=>"Sonos","dlna-renderer"=>"DLNA reproduction apparatus",_=>"DLNA-Medienserver"};
                results[(kind,peer,location.Port,location.AbsolutePath)]=new(kind,label+" "+peer,peer,location.Port,
                    link.View.Address,link.View.Id,service,kind=="roku"?null:location.AbsolutePath,identity,RequiresTls:location.Scheme=="https");
                if(results.Count>=96)break;
            }
        }
        catch(OperationCanceledException)when(!owner.IsCancellationRequested){}
        owner.ThrowIfCancellationRequested();if(!allowed()||!link.Available())throw new IOException(I18n.Diagnostic("SSDP device detection has been terminated.", "8623340da5ad"));
        return results.Values.ToArray();
    }
}
