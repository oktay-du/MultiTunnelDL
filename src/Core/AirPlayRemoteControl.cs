using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using static MultiTunnelDL.Core.NearbyWire;

namespace MultiTunnelDL.Core;

// One-shot MediaRemote commands to an explicitly selected, paired Apple
// receiver. The type-130 channel belongs to this particular HAP verification.
internal sealed class AirPlayRemoteControl(AirPlayHapTransport channel)
{
    private ulong sequence=0x100000000UL+(uint)RandomNumberGenerator.GetInt32(int.MaxValue);
    private const int Limit=256*1024;
    internal static int Command(string action)=>action switch
    {
        "play"=>1,"pause"=>2,"toggle"=>3,"stop"=>4,"next"=>5,"previous"=>6,
        "seek"=>45,_=>throw new FormatException(I18n.Diagnostic("Unknown AirPlay remote control command.", "a41099f99185"))
    };
    private static byte[] Packet(string type,ulong sequence,byte[] body)
    {
        if(body.Length>Limit-32)throw new IOException(I18n.Diagnostic("AirPlay control data exceeds the size limit.", "418365a37696"));
        byte[] bytes=new byte[32+body.Length];
        BinaryPrimitives.WriteUInt32BigEndian(bytes,(uint)bytes.Length);
        Encoding.ASCII.GetBytes(type).CopyTo(bytes,4);
        if(type=="sync")"comm"u8.CopyTo(bytes.AsSpan(16));
        BinaryPrimitives.WriteUInt64BigEndian(bytes.AsSpan(20),sequence);
        body.CopyTo(bytes,32);return bytes;
    }
    private static byte[] Envelope(int type,int field,byte[] body,string? identifier)
    {
        var fields=new List<Field>{Integer(1,type),Integer(4,0),Data(field,body),Text(85,Guid.NewGuid().ToString("D").ToUpperInvariant())};
        if(identifier!=null)fields.Insert(1,Text(2,identifier));
        return Write(fields.ToArray());
    }
    private static byte[] Framed(byte[] payload)
    {
        using var buffer=new MemoryStream();uint count=(uint)payload.Length;
        while(count>=128){buffer.WriteByte((byte)((count&127)|128));count>>=7;}
        buffer.WriteByte((byte)count);buffer.Write(payload);
        return AirPlayPlist.WriteBinary(new Dictionary<string,object>
            {["params"]=new Dictionary<string,object>{["data"]=buffer.ToArray()}});
    }
    private static IReadOnlyList<NearbyWire> Messages(byte[] data)
    {
        var result=new List<NearbyWire>();
        if(data.Length==0)return result;
        if(data[0]==8){result.Add(Read(data,Limit));return result;}
        int offset=0;
        while(offset<data.Length)
        {
            if(result.Count>=128)throw new IOException(I18n.Diagnostic("Too many AirPlay messages in the data frame.", "669a3d43bfb8"));
            uint count=0;bool end=false;
            for(int shift=0;shift<=28;shift+=7)
            {
                if(offset>=data.Length)throw new IOException(I18n.Diagnostic("Incomplete AirPlay message length.", "167a5c2054eb"));
                byte next=data[offset++];
                if(shift==28&&next>15)throw new IOException(I18n.Diagnostic("Invalid AirPlay message length.", "0bd1dc2eb846"));
                count|=(uint)(next&127)<<shift;
                if((next&128)==0){end=true;break;}
            }
            if(!end||count==0||count>data.Length-offset)throw new IOException(I18n.Diagnostic("Invalid AirPlay message length.", "0bd1dc2eb846"));
            result.Add(Read(data.AsSpan(offset,(int)count).ToArray(),Limit));
            offset+=(int)count;
        }
        return result;
    }
    private async Task Send(int type,int field,byte[] body,string? id,CancellationToken token)
    {
        var framed=Framed(Envelope(type,field,body,id));
        await channel.WriteDataFrame(Packet("sync",sequence++,framed),token).ConfigureAwait(false);
    }
    private async Task<NearbyWire> Exchange(int type,int field,byte[] body,CancellationToken token)
    {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));var ct=deadline.Token;
        string id=Guid.NewGuid().ToString("D").ToUpperInvariant();
        await Send(type,field,body,id,ct).ConfigureAwait(false);
        for(int i=0;i<256;i++)
        {
            byte[] frame=await channel.ReadDataFrame(ct).ConfigureAwait(false);
            string kind=Encoding.ASCII.GetString(frame,4,12).TrimEnd('\0');
            if(kind=="rply")continue;
            if(kind is not ("sync" or "asyn" or "async"))throw new IOException(I18n.Diagnostic("AirPlay data frame type is not supported.", "c021d3702c89"));
            if(kind=="sync")
                await channel.WriteDataFrame(Packet("rply",BinaryPrimitives.ReadUInt64BigEndian(frame.AsSpan(20)),[]),ct).ConfigureAwait(false);
            if(frame.Length==32||!frame.AsSpan(16,4).SequenceEqual("comm"u8))continue;
            var root=AirPlayPlist.ReadObject(frame[32..]);
            if(root.GetValueOrDefault("params") is not Dictionary<string,object?> parameters||
                parameters.GetValueOrDefault("data") is not byte[] data)continue;
            foreach(var message in Messages(data))
            {
                if(message.String(2,false)!=id)continue;
                if(message.Number(4,false)!=0)throw new IOException(I18n.Diagnostic("Apple has rejected the MediaRemote command.", "906d2ca84338"));
                return message;
            }
        }
        throw new IOException(I18n.Diagnostic("No suitable MediaRemote confirmation.", "243d914ccf6a"));
    }
    private async Task Register(string controllerId,CancellationToken token)
    {
        var reply=await Exchange(15,20,Write(Text(1,controllerId),Text(2,"MultiTunnelDL"),
            Text(3,"Windows"),Text(4,Environment.OSVersion.Version.ToString()),Text(5,"MultiTunnelDL"),
            Integer(7,1),Integer(8,108),Integer(9,1),Integer(11,1),Text(19,controllerId),Integer(22,1)),token).ConfigureAwait(false);
        if(reply.Number(1)!=15||!reply.Has(20))throw new IOException(I18n.Diagnostic("Apple has not registered the MediaRemote client.", "c971783bdc69"));
        await Send(38,42,Write(Integer(1,2)),null,token).ConfigureAwait(false);
        // Complete client initialization without starting ongoing artwork,
        // keyboard or device-list subscriptions for a single media command.
        await Exchange(16,21,Write(Integer(1,0),Integer(2,0),Integer(3,0),Integer(4,0),Integer(5,0)),token).ConfigureAwait(false);
    }
    private async Task Execute(string action,double? position,CancellationToken token)
    {
        int command=Command(action);var fields=new List<Field>{Integer(1,command)};
        if(action=="seek")
        {
            if(position is not double seconds||!double.IsFinite(seconds)||seconds<0||seconds>604800)
                throw new FormatException(I18n.Diagnostic("Invalid reproduction position.", "8a6aa1c29374"));
            byte[] options=new byte[9];options[0]=0x49; // CommandOptions.playbackPosition, fixed64.
            BinaryPrimitives.WriteDoubleLittleEndian(options.AsSpan(1),seconds);
            fields.Add(Data(2,options));
        }
        var reply=await Exchange(1,6,Write(fields.ToArray()),token).ConfigureAwait(false);
        if(reply.Number(1)!=2||!reply.Has(7))throw new IOException(I18n.Diagnostic("Apple has not reported a command result.", "d18dca352c1f"));
        var result=reply.Message(7);
        if(result.Number(1,false)!=0||result.Number(2,false)!=0)
            throw new IOException(I18n.Diagnostic("Apple could not execute the playback command.", "489065dd826a"));
        if(result.Has(6))
        {
            var detail=result.Message(6);
            if(detail.Number(2,false)!=0||detail.Repeated(3).Any(status=>Read(status).Number(1,false)!=0))
                throw new IOException(I18n.Diagnostic("Apple reports an error in the playback command.", "3dbf40a351b9"));
        }
    }
    private static int Port(Dictionary<string,object?> map,string name)
    {
        if(map.GetValueOrDefault(name) is not long port||port is <1 or >65535)
            throw new IOException((I18n.Diagnostic("Apple does not report a valid", "ed609f34b60d") + " ")+name+".");
        return (int)port;
    }

    internal static async Task Run(Service service,IPAddress adapter,string action,double? position,Func<bool> allowed,CancellationToken token)
    {
        if(!allowed())throw new OperationCanceledException(I18n.Diagnostic("The AirPlay release has been revoked.", "3586bee9a036"));
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(token);stop.CancelAfter(TimeSpan.FromSeconds(25));
        var ct=stop.Token;
        async Task Watch()
        {
            while(!ct.IsCancellationRequested)
            {
                await Task.Delay(250,ct).ConfigureAwait(false);
                if(!allowed()){await stop.CancelAsync().ConfigureAwait(false);return;}
            }
        }
        Task guard=Watch();
        string session=Guid.NewGuid().ToString("D").ToUpperInvariant();
        AirPlayHapTransport? control=null,events=null,data=null;Task? eventTask=null;
        byte[]? shared=null;bool setupComplete=false;
        try
        {
            control=await AirPlayHap.Verify(service,session,ct,adapter,audioKey:true).ConfigureAwait(false);
            shared=control.TakeAudioSecret();
            string client=Encoding.UTF8.GetString(Convert.FromBase64String(service.AirPlayPairing!.ControllerId));
            var identity=SHA256.HashData(Encoding.UTF8.GetBytes(client));identity[0]=(byte)((identity[0]&0xfc)|2);
            string mac=string.Join(':',identity.Take(6).Select(value=>value.ToString("X2",CultureInfo.InvariantCulture)));
            var initial=AirPlayPlist.WriteBinary(new Dictionary<string,object>
            {
                ["isRemoteControlOnly"]=true,["timingProtocol"]="None",["name"]="MultiTunnelDL",
                ["osName"]="Windows",["osVersion"]=Environment.OSVersion.Version.ToString(),["model"]="Windows",
                ["deviceID"]=mac,["macAddress"]=mac,["sessionUUID"]=session,["sourceVersion"]="550.10"
            });
            var response=AirPlayPlist.ReadObject(await control.Rtsp("SETUP",null,session,ct,initial).ConfigureAwait(false));
            int eventPort=Port(response,"eventPort");
            for(int attempt=0;attempt<4;attempt++)
            {
                try{events=await control.EventChannel(eventPort,ct).ConfigureAwait(false);break;}
                catch(System.Net.Sockets.SocketException)when(attempt<3){await Task.Delay(250,ct).ConfigureAwait(false);}
            }
            if(events==null)throw new IOException(I18n.Diagnostic("Apple's event channel is missing.", "1201a75bf0ad"));
            eventTask=events.ReadEvents(ct);
            await control.Rtsp("RECORD",null,session,ct).ConfigureAwait(false);
            ulong seed=BinaryPrimitives.ReadUInt64BigEndian(RandomNumberGenerator.GetBytes(8))&0x7fffffffffffffffUL;
            var setup=AirPlayPlist.WriteBinary(new Dictionary<string,object>{["streams"]=new object[]
            {
                new Dictionary<string,object>
                {
                    ["type"]=130,["controlType"]=2,["seed"]=seed,["wantsDedicatedSocket"]=true,
                    ["channelID"]=Guid.NewGuid().ToString("D").ToUpperInvariant(),
                    ["clientUUID"]=Guid.NewGuid().ToString("D").ToUpperInvariant(),
                    ["clientTypeUUID"]="1910A70F-DBC0-4242-AF95-115DB30604E1"
                }
            }});
            var streams=AirPlayPlist.ReadObject(await control.Rtsp("SETUP",null,session,ct,setup).ConfigureAwait(false));
            setupComplete=true;
            if(streams.GetValueOrDefault("streams") is not object?[] {Length:1} array||
                array[0] is not Dictionary<string,object?> stream)throw new IOException(I18n.Diagnostic("Apple has not offered a MediaRemote channel.", "a5893951af3b"));
            if(stream.TryGetValue("type",out var type)&&type is not 130L)throw new IOException(I18n.Diagnostic("Apple has offered another data channel.", "18840634064f"));
            data=await control.DataChannel(Port(stream,"dataPort"),seed,shared,ct).ConfigureAwait(false);
            var remote=new AirPlayRemoteControl(data);
            await remote.Register(client,ct).ConfigureAwait(false);
            if(!allowed()||eventTask.IsCompleted)throw new IOException(I18n.Diagnostic("The AirPlay remote control is no longer connected.", "3f0607a8c74c"));
            await control.Rtsp("POST","/feedback",session,ct,allowUnavailable:true).ConfigureAwait(false);
            await remote.Execute(action,position,ct).ConfigureAwait(false);
        }
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);
            data?.Dispose();events?.Dispose();
            if(eventTask!=null)await eventTask.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if(setupComplete&&control?.SecureChannel==true&&allowed())
            {
                using var cleanup=new CancellationTokenSource(TimeSpan.FromSeconds(2));
                try{await control.Rtsp("TEARDOWN",null,session,cleanup.Token,allowUnavailable:true).ConfigureAwait(false);}
                catch(Exception error)when(error is not OutOfMemoryException){}
            }
            control?.Dispose();
            if(shared!=null)CryptographicOperations.ZeroMemory(shared);
            await guard.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }
}
