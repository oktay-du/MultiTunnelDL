using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MultiTunnelDL.Core;

internal static class HuaweiDiscovery
{
    internal const int Port=5684;
    private static readonly IPAddress Group=IPAddress.Parse("224.0.0.1");
    private static readonly byte[] Resource="device_discover"u8.ToArray();

    // DSoftBus uses CoAP POST with a JSON description on the local link.
    // Discovery identities are hints only; the transfer handshake owns authentication.
    internal static PrivateMediaDiscovered? Parse(LocalLink link,IPEndPoint sender,ReadOnlySpan<byte> data)
    {
        if(link.IsIpv6||!link.IsPeer(sender.Address)||data.Length is <5 or >8192||
            data[0]>>6!=1||((data[0]>>4)&3)>1||data[1]!=2)return null;
        int tokenSize=data[0]&15;
        if(tokenSize>8||data.Length<=4+tokenSize)return null;
        int position=4+tokenSize,number=0;
        bool path=false;
        var seen=new HashSet<int>();
        while(position<data.Length&&data[position]!=255)
        {
            byte descriptor=data[position++];
            number=checked(number+OptionNumber(data,ref position,descriptor>>4));
            int size=OptionNumber(data,ref position,descriptor&15);
            if(size>data.Length-position||!seen.Add(number))return null;
            var value=data.Slice(position,size);
            position+=size;
            switch(number)
            {
                case 3:
                    string host=Encoding.ASCII.GetString(value);
                    if(host!=link.View.Address&&host!=sender.Address.ToString()&&host!=Group.ToString()&&
                        host!=Broadcast(link).ToString())return null;
                    break;
                case 11: path=value.SequenceEqual(Resource);break;
                case 12: if(!value.SequenceEqual("2"u8))return null;break;
                default: if((number&1)!=0)return null;break;
            }
        }
        if(!path||position>=data.Length-1||data[position++]!=255)return null;
        var json=data[position..];
        while(!json.IsEmpty&&json[^1]==0)json=json[..^1];
        using var document=JsonDocument.Parse(json.ToArray(),new JsonDocumentOptions{MaxDepth=12});
        var root=document.RootElement;
        if(root.ValueKind!=JsonValueKind.Object||root.EnumerateObject().GroupBy(item=>item.Name,StringComparer.Ordinal).Any(group=>group.Count()>1)||Text(root,"wlanIp")!=sender.Address.ToString()||
            Number(root,"bType")!=5||Number(root,"mode") is not (0 or 1 or 2 or 10))return null;
        string identity=Text(root,"deviceId"),name=Text(root,"devicename");
        if(identity.Length is <1 or >512||name.Length is <1 or >100||name.Any(char.IsControl))return null;
        int type=Number(root,"type");
        bool capable=root.TryGetProperty("capabilityBitmap",out var bitmap)&&bitmap.ValueKind==JsonValueKind.Array&&
            bitmap.GetArrayLength() is >0 and <=4&&bitmap[0].ValueKind==JsonValueKind.Number&&bitmap[0].TryGetUInt32(out uint bits)&&(bits&256)!=0;
        if(!capable&&type is not (14 or 17))return null;
        string serviceData=Text(root,"serviceData");
        if(serviceData.Length>256)return null;
        string[] ports=serviceData.Split(',',StringSplitOptions.TrimEntries)
            .Where(item=>item.StartsWith("port:",StringComparison.Ordinal)).ToArray();
        if(ports.Length!=1||!ushort.TryParse(ports[0].AsSpan(5),out ushort port)||port==0)return null;
        string id=Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
        string mode=type switch{12=>"Computer",14=>"Telephone",17=>"Tablet",_=>"Device"};
        return new("huawei-share",name,sender.Address.ToString(),port,link.View.Address,link.View.Id,
            "DSoftBus / Huawei Share",DeviceId:id,Mode:mode,RequiresTls:false);
    }

    private static int OptionNumber(ReadOnlySpan<byte> bytes,ref int offset,int value)
    {
        if(value<13)return value;
        if(value==13&&offset<bytes.Length)return 13+bytes[offset++];
        if(value==14&&bytes.Length-offset>=2)
        {
            int result=269+BinaryPrimitives.ReadUInt16BigEndian(bytes[offset..]);
            offset+=2;
            return result;
        }
        throw new FormatException(I18n.Diagnostic("Invalid CoAP option.", "539864f6eb5f"));
    }

    internal static string Text(JsonElement root,string name)=>root.TryGetProperty(name,out var field)&&
        field.ValueKind==JsonValueKind.String?field.GetString()??"":"";
    internal static int Number(JsonElement root,string name)=>root.TryGetProperty(name,out var field)&&
        field.ValueKind==JsonValueKind.Number&&field.TryGetInt32(out int value)?value:-1;

    private static IPAddress Broadcast(LocalLink link)
    {
        uint ip=BinaryPrimitives.ReadUInt32BigEndian(link.Address.GetAddressBytes());
        uint mask=link.View.PrefixLength==32?0:uint.MaxValue>>link.View.PrefixLength;
        var bytes=new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes,ip|mask);
        return new IPAddress(bytes);
    }

    private static byte[] DiscoveryPacket(LocalLink link,int servicePort,string identity,string name,bool active)
    {
        var fields=new Dictionary<string,object>
        {
            ["deviceId"]=JsonSerializer.Serialize(new{UDID=identity}),["devicename"]=name,["type"]=12,
            ["hicomversion"]="",["mode"]=active?1:10,["deviceHash"]="",["serviceData"]="port:"+servicePort+",",
            ["extendServiceData"]="osType:2,nbVer:9,rssi:-58,abl:8",["wlanIp"]=link.Address.ToString(),
            ["capabilityBitmap"]=new[]{256},["bType"]=5,["seqNo"]=RandomNumberGenerator.GetInt32(65536)
        };
        if(active)fields["coapUri"]="coap://"+link.Address+":"+Port+"/device_discover";
        byte[] payload=JsonSerializer.SerializeToUtf8Bytes(fields);
        byte[] prefix=[active?(byte)0x52:(byte)0x42,0x02,..RandomNumberGenerator.GetBytes(4),0xbd,0x02,..Resource,0x11,0x32,0xff];
        return [..prefix,..payload];
    }

    private static async Task Probe(LocalLink link,Socket socket,int servicePort,Func<bool> allowed,CancellationToken token)
    {
        string identity=Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        var targets=new List<IPAddress>{Group};
        if(link.View.PrefixLength<31)targets.Add(Broadcast(link));
        Exception? lastFailure=null;
        bool sent=false;
        for(int round=0;round<3;round++)
        {
            if(round!=0)await Task.Delay(TimeSpan.FromSeconds(round),token).ConfigureAwait(false);
            link.RequireAvailable();
            if(!allowed())throw new IOException(I18n.Diagnostic("Huawei Share search has been revoked.", "9d50b1cd7d9d"));
            foreach(var target in targets)
            {
                try
                {
                    var packet=DiscoveryPacket(link,servicePort,identity,"MultiTunnelDL",true);
                    await socket.SendToAsync(packet.AsMemory(),SocketFlags.None,new IPEndPoint(target,Port),token).ConfigureAwait(false);
                    sent=true;
                }
                catch(SocketException error){lastFailure=error;}
            }
            if(!sent)throw new IOException(I18n.Diagnostic("Huawei Share search query could not be sent.", "94f34a64d6f9"),lastFailure);
        }
    }

    // DSoftBus announcements include a service port. During discovery no file service is offered.
    private static async Task RefuseConnections(Socket listener,CancellationToken token)
    {
        for(int count=0;count<32;count++)
        {
            using var connection=await listener.AcceptAsync(token).ConfigureAwait(false);
        }
        listener.Close();
    }

    internal static async Task Announce(LocalLink link,IPAddress peer,int servicePort,HuaweiShareIdentity identity,
        string name,Func<bool> allowed,CancellationToken token)
    {
        using var socket=link.NewSocket(SocketType.Dgram,ProtocolType.Udp);
        socket.Bind(new IPEndPoint(link.Address,0));
        var endpoint=new IPEndPoint(peer,Port);
        while(allowed()&&!token.IsCancellationRequested)
        {
            link.RequireAvailable();
            byte[] packet=DiscoveryPacket(link,servicePort,identity.Id,name,false);
            await socket.SendToAsync(packet.AsMemory(),SocketFlags.None,endpoint,token).ConfigureAwait(false);
            await Task.Delay(TimeSpan.FromSeconds(3),token).ConfigureAwait(false);
        }
    }

    internal static async Task<PrivateMediaDiscovered[]> Listen(LocalLink link,int seconds,Func<bool> allowed,CancellationToken owner,bool active=false)
    {
        OfflineTestGuard.RequireLive("Huawei Share Device Detection");
        if(link.IsIpv6||!link.View.Multicast)throw new FormatException(I18n.Diagnostic("Select a local IPv4 multicast adapter for Huawei Share.", "584792170896"));
        link.RequireAvailable();
        if(!allowed())throw new IOException(I18n.Diagnostic("Huawei Share has been revoked.", "98e9e91d79e3"));
        using var socket=link.NewSocket(SocketType.Dgram,ProtocolType.Udp);
        socket.ExclusiveAddressUse=true;
        socket.SetSocketOption(SocketOptionLevel.IP,SocketOptionName.PacketInformation,true);
        var endpoint=new IPEndPoint(IPAddress.Any,Port);
        socket.Bind(endpoint);
        socket.SetSocketOption(SocketOptionLevel.IP,SocketOptionName.AddMembership,new MulticastOption(Group,link.Address));
        using var duration=CancellationTokenSource.CreateLinkedTokenSource(owner);
        duration.CancelAfter(TimeSpan.FromSeconds(seconds));
        using var listener=active?link.ListenTcp(0):null;
        if(active)
        {
            socket.EnableBroadcast=true;
            socket.SetSocketOption(SocketOptionLevel.IP,SocketOptionName.MulticastInterface,link.Address.GetAddressBytes());
            socket.SetSocketOption(SocketOptionLevel.IP,SocketOptionName.MulticastTimeToLive,1);
            socket.MulticastLoopback=false;
        }
        int probePort=listener==null?0:((IPEndPoint)listener.LocalEndPoint!).Port;
        var refused=listener==null?Task.CompletedTask:RefuseConnections(listener,duration.Token);
        var probes=listener==null?Task.CompletedTask:Probe(link,socket,probePort,allowed,duration.Token);
        int acknowledgements=0;
        var buffer=new byte[8193];
        var devices=new Dictionary<(string,string,int),PrivateMediaDiscovered>();
        try
        {
            while(allowed()&&!duration.IsCancellationRequested)
            {
                var received=await socket.ReceiveMessageFromAsync(buffer.AsMemory(),SocketFlags.None,endpoint,duration.Token).ConfigureAwait(false);
                if(received.RemoteEndPoint is not IPEndPoint sender||received.PacketInformation.Interface!=link.Index||
                    (received.SocketFlags&SocketFlags.Truncated)!=0)continue;
                try
                {
                    var device=Parse(link,sender,buffer.AsSpan(0,received.ReceivedBytes));
                    if(device!=null)
                    {
                        var key=(device.DeviceId??"",device.Peer,device.Port);
                        if(devices.Count<128||devices.ContainsKey(key))devices[key]=device;
                        if(active&&acknowledgements<128&&((buffer[0]>>4)&3)==0&&received.PacketInformation.Address.Equals(link.Address))
                        {
                            acknowledgements++;
                            byte[] ack=[0x60,0,buffer[2],buffer[3]];
                            try{await socket.SendToAsync(ack.AsMemory(),SocketFlags.None,sender,duration.Token).ConfigureAwait(false);}
                            catch(SocketException){}
                        }
                    }
                }
                catch(Exception error)when(error is JsonException or FormatException or ArgumentException or OverflowException){}
            }
        }
        catch(OperationCanceledException)when(!owner.IsCancellationRequested){}
        finally
        {
            duration.Cancel();
            try{await probes.ConfigureAwait(false);}catch(OperationCanceledException)when(duration.IsCancellationRequested){}
            finally
            {
                try{await refused.ConfigureAwait(false);}catch(OperationCanceledException)when(duration.IsCancellationRequested){}
            }
        }
        owner.ThrowIfCancellationRequested();
        if(!allowed()||!link.Available())throw new IOException(I18n.Diagnostic("Huawei Share Device Detection has been terminated.", "8de9331fe047"));
        return devices.Values.ToArray();
    }
}
