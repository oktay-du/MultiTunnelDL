using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using static MultiTunnelDL.Core.NearbyWire;

namespace MultiTunnelDL.Core;

internal sealed class XiaomiLyraSession:IAsyncDisposable
{
    private const uint Conversation=0x12345678;
    private const string NetworkService="00150323",ShareService="com.miui.mishare.connectivity:miLyraShareTransfer",
        CastService="com.xiaomi.mirror:cast",ClipboardPhone="com.milink.service:universalClipboard",
        ClipboardLocal="pcmanager:universalClipboard",CameraMetadata="com.milink.service:distributedHardware",
        CameraCommand="com.milink.service:cameraCommand",CameraP2p="com.milink.service:cameraP2P";
    private sealed class LogicalChannel:IDisposable
    {
        internal uint Local,Remote,Peer,Full;
        internal byte[]? Key,EarlyPort;
        internal byte[] RequireKey()=>Key??throw new CryptographicException(I18n.Diagnostic("Lyra channel is not yet authenticated.", "07cc51eb1cb5"));
        public void Dispose(){if(Key!=null)CryptographicOperations.ZeroMemory(Key);}
    }
    private readonly LocalLink local;
    private readonly IPAddress peer;
    private readonly KcpLocalLink primary;
    private readonly XiaomiLyraIdentity identity;
    private readonly byte[] device;
    private readonly Queue<byte[]> networking=[];
    private readonly bool clipboard;
    private uint nextClientSlot=2,nextServerSlot=128;
    private LogicalChannel? network;
    private string peerId="";
    private int peerType;
    internal string PeerName{get;private set;}="";
    internal string PeerId=>peerId;
    private XiaomiLyraSession(LocalLink local,IPAddress peer,KcpLocalLink primary,XiaomiLyraIdentity identity,string name,bool receiving,
        bool mirror,bool clipboard,bool camera)
    {
        this.local=local;this.peer=peer;this.primary=primary;this.identity=identity;this.clipboard=clipboard;
        byte[] nonce=RandomNumberGenerator.GetBytes(32);
        byte[] credential=Write(Data(1,nonce),Data(2,identity.Certificate),Data(3,identity.Sign(nonce)));
        var fields=new List<Field>{Text(1,name),Integer(2,identity.Type),Text(3,identity.FullId),Text(4,identity.AccountId),
            Data(15,Write(Integer(1,1),Data(3,Write(Integer(1,3),Data(4,credential))))),Text(20,name),
            Integer(21,384),Text(23,identity.ShortId),Integer(25,primary.Port),Text(35,local.Address.ToString())};
        if(receiving)fields.Add(Data(14,Write(Text(1,"miLyraShare"),Text(2,"com.miui.mishare.connectivity"),Integer(4,1))));
        if(mirror)fields.Add(Data(14,Write(Text(1,"cast"),Text(2,"com.xiaomi.mirror"),Data(3,[1,0,0,0x18]),Integer(4,1))));
        if(clipboard)fields.Add(Data(14,Write(Text(1,"universalClipboard"),Text(2,"pcmanager"),Data(3,[1]),Integer(4,1))));
        if(camera)
        {
            fields.Add(Data(14,Write(Text(1,"publicMetadataVersion"),Text(2,"com.milink.service"),Data(3,[0,0]),Integer(4,1))));
            fields.Add(Data(14,Write(Text(1,"cameraP2P"),Text(2,"com.milink.service"),Integer(4,1))));
        }
        device=Write(fields.ToArray());
    }
    private static uint RandomId()=>(uint)RandomNumberGenerator.GetInt32(1,int.MaxValue);
    private static long Clock()=>DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    private static byte[] Logical(int kind,int field,byte[] body)=>Write(Integer(1,kind),Data(field,body));
    private static byte[] Auth(byte[] body)=>Logical(6,7,Write(Integer(1,1),Data(2,body)));
    private static byte[] UserData(byte[] data)=>Write(Integer(1,2),Text(2,"org.xconnect.lab"),Data(4,data),Integer(6,1));

    internal static async Task<XiaomiLyraSession> Connect(LocalLink local,IPAddress peer,int port,XiaomiLyraIdentity identity,
        string name,bool receiving,CancellationToken owner,bool mirror=false,bool clipboard=false,bool camera=false)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(owner);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        var primary=KcpLocalLink.Connect(local,peer,port,Conversation,owner);
        var session=new XiaomiLyraSession(local,peer,primary,identity,name,receiving,mirror,clipboard,camera);
        try
        {
            byte[] advertised=Write(Text(2,identity.ShortId),Integer(3,1),Text(4,identity.AccountId[..4]),
                Integer(5,identity.Type),Text(6,name),Integer(9,128));
            byte[] sync=Write(Integer(1,Clock()),Data(2,advertised),Integer(3,128),Integer(5,128));
            await session.Physical(Write(Integer(1,1),Integer(2,1),Data(3,sync)),timeout.Token).ConfigureAwait(false);
            var reply=Read((await session.Next(1,null,timeout.Token).ConfigureAwait(false)).Body);
            var remote=reply.Message(2);
            string id=remote.String(2);
            if(id.Length<8||!id.AsSpan(0,8).ToArray().All(Uri.IsHexDigit))throw new IOException(I18n.Diagnostic("Lyra counterpart does not have device identifier.", "2138cb439cb1"));
            session.peerId=id[..8].ToUpperInvariant();
            long kind=remote.Number(5);
            if(kind is <=0 or >255)throw new IOException(I18n.Diagnostic("Lyra object reports an unknown device type.", "455cbdbdcd5f"));
            session.peerType=(int)kind;
            session.PeerName=TvLibrary.Title(remote.String(6,false),100);
            session.network=await session.Join(NetworkService,1,timeout.Token).ConfigureAwait(false);
            byte[] networkSync=Write(Integer(1,1),Data(5,Write(Integer(1,1),Data(2,session.device))));
            await session.NetworkMessage(4,session.network.Remote,networkSync,timeout.Token).ConfigureAwait(false);
            var result=Read((await session.Next(4,null,timeout.Token).ConfigureAwait(false)).Body);
            if(result.Number(1,false)!=0)throw new IOException(I18n.Diagnostic("Xiaomi account denies the Lyra network session.", "cff15ea71daf"));
            return session;
        }
        catch{await session.DisposeAsync().ConfigureAwait(false);throw;}
    }

    private async Task Mesh(int kind,byte[] body,CancellationToken token)
    {
        if(body.Length>ushort.MaxValue-4)throw new IOException(I18n.Diagnostic("Lyra network message is too big.", "4cb2f1a6e104"));
        byte[] packet=new byte[4+body.Length];
        packet[0]=(byte)((kind<<3)|1);packet[1]=4;
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(2),(ushort)packet.Length);
        body.CopyTo(packet,4);
        await primary.Send(packet,token).ConfigureAwait(false);
    }
    private Task Physical(byte[] inner,CancellationToken token)=>Mesh(1,Write(Data(2,Write(Data(2,inner)))),token);
    private Task NetworkMessage(int kind,uint slot,byte[] envelope,CancellationToken token)
    {
        byte[] sealedBody=XiaomiLyraCrypto.Seal(network!.RequireKey(),[0,..envelope]);
        if(slot>255)throw new IOException(I18n.Diagnostic("Invalid Lyra network slot.", "4cd3daf66689"));
        return Mesh(kind,kind==5?[(byte)slot,1,..sealedBody]:[(byte)slot,..sealedBody],token);
    }
    private async Task<(uint Slot,byte[] Body)> Next(int wanted,LogicalChannel? receiving,CancellationToken token)
    {
        if(wanted==6&&networking.Count>0)return (6,networking.Dequeue());
        while(true)
        {
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(150));
            byte[] packet=await primary.Read(timeout.Token).ConfigureAwait(false);
            if(packet.Length<4||(packet[1]&15)<4||(packet[1]&15)>packet.Length||
                BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(2))!=packet.Length)
                throw new IOException(I18n.Diagnostic("Invalid Lyra network frame.", "396e886e0d83"));
            int kind=packet[0]>>3;
            byte[] body=packet[(packet[1]&15)..];
            if(kind==1)
            {
                var physical=Read(body).Message(2).Message(2);
                if(physical.Has(8))throw new IOException(I18n.Diagnostic("The Xiaomi device has closed the session.", "b564e0539f3f"));
                if(physical.Has(6))
                {
                    var heartbeat=physical.Message(6);
                    await Physical(Write(Integer(1,0),Integer(2,5),Data(7,Write(Integer(1,Clock()),
                        Integer(2,heartbeat.Number(2,false)),Integer(3,heartbeat.Number(1,false)),Integer(4,0)))),token).ConfigureAwait(false);
                }
                else if(wanted==1&&physical.Has(4))return (1,physical.Bytes(4));
                continue;
            }
            if(kind is 4 or 5)
            {
                int header=kind==5?2:1;
                if(body.Length<=header)throw new IOException(I18n.Diagnostic("Incomplete Lyra channel frame.", "98c6cef0d95a"));
                if(network?.Key is {} key)
                {
                    byte[]? clear=null;
                    try{clear=XiaomiLyraCrypto.Open(key,body[header..]);}
                    catch(CryptographicException){}
                    if(clear is {Length:>1}&&clear[0] is 0 or 1)
                    {
                        if(clear[0]==1&&kind==4&&clipboard&&body[0]==network.Local)
                        {
                            if(wanted==6)return (6,clear[1..]);
                            if(networking.Count>=8)networking.Dequeue();
                            networking.Enqueue(clear[1..]);
                            continue;
                        }
                        NearbyWire? envelope=null;
                        try{envelope=Read(clear[1..]);}
                        catch(IOException)when(clear[0]==1){}
                        if(envelope!=null&&envelope.Number(1,false)==1&&envelope.Has(5))
                        {
                            long version=envelope.Message(5).Number(1,false,1);
                            byte[] answer=Write(Integer(1,2),Data(6,Write(Integer(1,0),Integer(2,version),Data(3,device))));
                            await NetworkMessage(kind,body[0],answer,token).ConfigureAwait(false);
                            continue;
                        }
                        if(wanted==4&&clear[0]==0&&envelope?.Number(1,false)==2&&envelope.Has(6))
                            return (4,envelope.Bytes(6));
                    }
                }
                if(kind==5&&wanted==5)return (body[0],body[1..]);
                if(kind==5&&wanted==2&&receiving?.Key!=null&&body[0]==receiving.Local&&receiving.EarlyPort==null)
                    receiving.EarlyPort=SdkBody(receiving,body[1..],2);
                continue;
            }
            if(kind==2&&wanted==2)return (2,body);
        }
    }
    private static int ServiceTrust(string service)=>service is ShareService or "pcmanager:miLyraShareTransfer"?48:16;
    private byte[] Sync(string service,bool reply)
    {
        byte[] nonce=RandomNumberGenerator.GetBytes(8);
        byte[] digest=SHA256.HashData([..nonce,..SHA256.HashData(Encoding.UTF8.GetBytes(identity.UserId))]);
        return Logical(5,6,Write(Integer(1,reply?10000:30000),Integer(2,reply?16:ServiceTrust(service)),
            Text(4,service),Data(5,Write(Data(1,nonce),Data(2,digest)))));
    }
    private async Task WriteLogical(LogicalChannel channel,byte[] body,CancellationToken token)
    {
        if(channel.Key!=null)body=XiaomiLyraCrypto.Seal(channel.Key,body);
        byte[] frame=Write(Integer(1,channel.Local),Integer(2,channel.Remote),Integer(3,channel.Full),
            Integer(4,channel.Key==null?0:1),Data(5,body));
        await Mesh(2,Write(Data(2,Write(Data(1,frame)))),token).ConfigureAwait(false);
    }
    private async Task<NearbyWire> LogicalFrame(LogicalChannel? channel,CancellationToken token)=>
        Read((await Next(2,channel,token).ConfigureAwait(false)).Body).Message(2).Message(1);
    private static uint Counter(NearbyWire frame,int number,bool required=true)
    {
        long value=frame.Number(number,required);
        if(value<0||value>uint.MaxValue)throw new IOException(I18n.Diagnostic("Lyra channel identifier is out of format.", "bcb1e2208a25"));
        return (uint)value;
    }
    private static NearbyWire Decode(LogicalChannel channel,NearbyWire frame)
    {
        bool encrypted=frame.Number(4,false)!=0;
        if(encrypted!=(channel.Key!=null))throw new CryptographicException(I18n.Diagnostic("Lyra channel uses unexpected encryption.", "b77e6060cd77"));
        byte[] data=frame.Bytes(5);
        var inner=Read(encrypted?XiaomiLyraCrypto.Open(channel.RequireKey(),data):data);
        if(inner.Has(5))throw new IOException(I18n.Diagnostic("Lyra counterpart has closed the logical channel.", "ad83e6d3fd0d"));
        return inner;
    }
    private async Task<NearbyWire> ReadLogical(LogicalChannel channel,bool receiving,CancellationToken token)
    {
        while(true)
        {
            var frame=await LogicalFrame(receiving?channel:null,token).ConfigureAwait(false);
            if(Counter(frame,3)!=channel.Full)continue;
            channel.Peer=Counter(frame,1);
            channel.Remote=receiving?channel.Peer:Counter(frame,2,false);
            return Decode(channel,frame);
        }
    }
    private async Task<byte[]> ReadAuth(LogicalChannel channel,bool receiving,CancellationToken token)
    {
        var data=await ReadLogical(channel,receiving,token).ConfigureAwait(false);
        if(data.Number(1)!=6)throw new IOException(I18n.Diagnostic("Lyra authentication expects a key exchange.", "e3051ea02e51"));
        var auth=data.Message(7);
        if(auth.Number(1)!=1)throw new IOException(I18n.Diagnostic("Unknown Lyra authentication message.", "7a51fd98a8e3"));
        return auth.Bytes(2);
    }
    private async Task<LogicalChannel> Join(string service,uint localSlot,CancellationToken token)
    {
        var channel=new LogicalChannel{Local=localSlot,Full=RandomId()};
        try
        {
            await WriteLogical(channel,Sync(service,false),token).ConfigureAwait(false);
            var sync=await ReadLogical(channel,false,token).ConfigureAwait(false);
            if(sync.Number(1)!=5)throw new IOException(I18n.Diagnostic("Xiaomi object denies the Lyra service.", "64afd3f3d74d"));
            using var auth=new XiaomiLyraAuth(identity,peerType,peerId);
            await WriteLogical(channel,Auth(auth.ClientHello()),token).ConfigureAwait(false);
            byte[] finish=auth.ClientFinish(await ReadAuth(channel,false,token).ConfigureAwait(false));
            await WriteLogical(channel,Auth(finish),token).ConfigureAwait(false);
            channel.Key=auth.ClientConfirm(await ReadAuth(channel,false,token).ConfigureAwait(false));
            byte[] data=service==NetworkService?[]:UserData(service switch
            {
                ShareService=>XiaomiLyraExpress.Initial(),
                CameraCommand=>"{\"serviceVersion\":\"\"}"u8.ToArray(),
                _=>[]
            });
            byte[] request=Write(Integer(1,1),Text(2,service),Data(3,data),Integer(4,ServiceTrust(service)),
                Integer(5,30000),Integer(7,1));
            await WriteLogical(channel,Logical(1,2,request),token).ConfigureAwait(false);
            var response=await ReadLogical(channel,false,token).ConfigureAwait(false);
            if(!response.Has(3)||response.Message(3).Number(1,false)!=0)
                throw new IOException(I18n.Diagnostic("Xiaomi object denies the chosen service.", "14a7fee789eb"));
            await WriteLogical(channel,Logical(3,4,[]),token).ConfigureAwait(false);
            return channel;
        }
        catch{channel.Dispose();throw;}
    }
    private async Task<LogicalChannel> AcceptService(string requested,CancellationToken token)
    {
        LogicalChannel? channel=null;
        string service="";
        try
        {
            while(channel==null)
            {
                var frame=await LogicalFrame(null,token).ConfigureAwait(false);
                if(frame.Number(4,false)!=0)continue;
                uint full=Counter(frame,3),slot=Counter(frame,1);
                if(nextServerSlot>255)throw new IOException(I18n.Diagnostic("Too many Lyra reception channels.", "09e5516c37ab"));
                var candidate=new LogicalChannel{Local=nextServerSlot,Remote=slot,Peer=slot,Full=full};
                var inner=Decode(candidate,frame);
                if(inner.Number(1,false)==5&&inner.Has(6))
                {
                    service=inner.Message(6).String(4,false);
                    if(service==requested||requested==ShareService&&service=="pcmanager:miLyraShareTransfer")
                    {channel=candidate;nextServerSlot++;break;}
                }
                candidate.Dispose();
            }
            await WriteLogical(channel,Sync(service,true),token).ConfigureAwait(false);
            using var auth=new XiaomiLyraAuth(identity,peerType,peerId);
            byte[] response=auth.ServerReply(await ReadAuth(channel,true,token).ConfigureAwait(false));
            await WriteLogical(channel,Auth(response),token).ConfigureAwait(false);
            var finished=auth.ServerFinish(await ReadAuth(channel,true,token).ConfigureAwait(false));
            await WriteLogical(channel,Auth(finished.Reply),token).ConfigureAwait(false);
            channel.Key=finished.Key;
            var request=finished.Inline.Length==0?await ReadLogical(channel,true,token).ConfigureAwait(false):Read(finished.Inline);
            if(!request.Has(2)||request.Message(2).String(2)!=service)throw new IOException(I18n.Diagnostic("Lyra service has changed.", "338ee6b68bdb"));
            await WriteLogical(channel,Logical(2,3,Write(Integer(1,0),Data(2,UserData([])),Integer(3,1))),token).ConfigureAwait(false);
            var ack=await ReadLogical(channel,true,token).ConfigureAwait(false);
            if(ack.Number(1) is not (2 or 3))throw new IOException(I18n.Diagnostic("Xiaomi counterpart has not confirmed the service.", "883aa9b2ac28"));
            return channel;
        }
        catch{channel?.Dispose();throw;}
    }

    private static byte[]? SdkBody(LogicalChannel channel,byte[] frame,int kind)
    {
        if(frame.Length<2)return null;
        byte[] clear=(frame[0]&1)!=0?XiaomiLyraCrypto.Open(channel.RequireKey(),frame[1..]):frame[1..];
        if(clear.Length<16||clear[2]!=kind)return null;
        if(BinaryPrimitives.ReadUInt16BigEndian(clear.AsSpan(4))!=clear.Length)
            throw new IOException(I18n.Diagnostic("Invalid Lyra SDK control head.", "fa77a8ca7fa6"));
        return clear[16..];
    }
    private Task SdkControl(LogicalChannel channel,int kind,byte[] body,CancellationToken token)
    {
        if(body.Length>ushort.MaxValue-16||channel.Peer>255)throw new IOException(I18n.Diagnostic("Lyra SDK message is too big.", "0e0c22c84e93"));
        byte[] clear=new byte[16+body.Length];
        clear[0]=16;clear[2]=(byte)kind;clear[3]=16;
        BinaryPrimitives.WriteUInt16BigEndian(clear.AsSpan(4),(ushort)clear.Length);
        body.CopyTo(clear,16);
        return Mesh(5,[(byte)channel.Peer,1,..XiaomiLyraCrypto.Seal(channel.RequireKey(),clear)],token);
    }
    private async Task<byte[]> ReadSdk(LogicalChannel channel,int kind,CancellationToken token)
    {
        while(true)
        {
            var frame=await Next(5,null,token).ConfigureAwait(false);
            if(frame.Slot==channel.Local&&SdkBody(channel,frame.Body,kind) is {} data)return data;
        }
    }

    private async Task<(KcpLocalLink Link,byte[] Key,uint Id)> OpenClientMedia(string service,CancellationToken owner)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(owner);timeout.CancelAfter(TimeSpan.FromSeconds(60));
        var token=timeout.Token;
        if(nextClientSlot>127)throw new IOException(I18n.Diagnostic("Too many Lyra broadcast channels.", "e0e31796b813"));
        using var channel=await Join(service,nextClientSlot++,token).ConfigureAwait(false);
        uint id=RandomId();
        byte[] key=RandomNumberGenerator.GetBytes(32);
        try
        {
            await SdkControl(channel,2,Write(Integer(1,id),Integer(2,1),Integer(3,channel.Full),Data(4,key)),token).ConfigureAwait(false);
            var response=Read(await ReadSdk(channel,3,token).ConfigureAwait(false));
            long port=response.Number(3);
            if(response.Number(1)!=id||port is <1 or >65535)throw new IOException(I18n.Diagnostic("Invalid Lyra Media Port.", "6f58dfae8f82"));
            uint sdkId=Counter(response,2);
            var data=KcpLocalLink.Connect(local,peer,(int)port,Conversation,owner);
            return (data,key.ToArray(),sdkId);
        }
        finally{CryptographicOperations.ZeroMemory(key);}
    }
    internal async Task<XiaomiLyraExpress> OpenSend(CancellationToken owner)
    {
        var media=await OpenClientMedia(ShareService,owner).ConfigureAwait(false);
        try{return await XiaomiLyraExpress.Open(media.Link,media.Key,media.Id,false,owner).ConfigureAwait(false);}
        finally{CryptographicOperations.ZeroMemory(media.Key);}
    }
    internal async Task<XiaomiLyraSdk> OpenCast(CancellationToken owner)
    {
        var media=await OpenClientMedia(CastService,owner).ConfigureAwait(false);
        try{return await XiaomiLyraSdk.Open(media.Link,media.Key,media.Id,owner).ConfigureAwait(false);}
        finally{CryptographicOperations.ZeroMemory(media.Key);}
    }
    private async Task<XiaomiLyraSdk> OpenCameraService(string service,CancellationToken owner)
    {
        var media=await OpenClientMedia(service,owner).ConfigureAwait(false);
        try{return await XiaomiLyraSdk.Open(media.Link,media.Key,media.Id,owner).ConfigureAwait(false);}
        finally{CryptographicOperations.ZeroMemory(media.Key);}
    }
    internal Task<XiaomiLyraSdk> OpenCameraMetadata(CancellationToken owner)=>OpenCameraService(CameraMetadata,owner);
    internal Task<XiaomiLyraSdk> OpenCameraCommand(CancellationToken owner)=>OpenCameraService(CameraCommand,owner);
    internal async Task<XiaomiLyraSdk> AcceptCameraP2p(CancellationToken owner)
    {
        var media=await AcceptMedia(CameraP2p,owner).ConfigureAwait(false);
        try{return await XiaomiLyraSdk.Accept(media.Link,media.Key,media.Id,owner).ConfigureAwait(false);}
        finally{CryptographicOperations.ZeroMemory(media.Key);}
    }
    internal async Task<XiaomiLyraSdk> OpenClipboard(CancellationToken owner)
    {
        if(!clipboard)throw new InvalidOperationException(I18n.Diagnostic("The Xiaomi clipboard is turned off.", "2a384bf26bbc"));
        var media=await OpenClientMedia(ClipboardPhone,owner).ConfigureAwait(false);
        try{return await XiaomiLyraSdk.Open(media.Link,media.Key,media.Id,owner).ConfigureAwait(false);}
        finally{CryptographicOperations.ZeroMemory(media.Key);}
    }
    internal async Task<XiaomiLyraSdk> AcceptClipboard(CancellationToken owner)
    {
        if(!clipboard)throw new InvalidOperationException(I18n.Diagnostic("The Xiaomi clipboard is turned off.", "2a384bf26bbc"));
        var media=await AcceptMedia(ClipboardLocal,owner).ConfigureAwait(false);
        try{return await XiaomiLyraSdk.Accept(media.Link,media.Key,media.Id,owner).ConfigureAwait(false);}
        finally{CryptographicOperations.ZeroMemory(media.Key);}
    }
    internal Task PublishClipboard(byte[] body,CancellationToken token)
    {
        if(!clipboard||body.Length>16384)throw new FormatException(I18n.Diagnostic("Invalid Xiaomi clipboard announcement.", "0da91e7926b7"));
        byte[] encrypted=XiaomiLyraCrypto.Seal(network!.RequireKey(),[1,..body]);
        if(network.Remote>255)throw new IOException(I18n.Diagnostic("Invalid Lyra network slot.", "4cd3daf66689"));
        return Mesh(4,[(byte)network.Remote,..encrypted],token);
    }
    internal async Task<byte[]> ReadClipboard(CancellationToken token)
    {
        if(!clipboard)throw new InvalidOperationException(I18n.Diagnostic("The Xiaomi clipboard is turned off.", "2a384bf26bbc"));
        return (await Next(6,null,token).ConfigureAwait(false)).Body;
    }
    internal async Task<XiaomiLyraExpress> OpenReceive(CancellationToken owner)
    {
        var media=await AcceptMedia(ShareService,owner).ConfigureAwait(false);
        try{return await XiaomiLyraExpress.Open(media.Link,media.Key,media.Id,true,owner).ConfigureAwait(false);}
        finally{CryptographicOperations.ZeroMemory(media.Key);}
    }
    private async Task<(KcpLocalLink Link,byte[] Key,uint Id)> AcceptMedia(string service,CancellationToken owner)
    {
        // The selected telephone can initiate its file channel later during the
        // bounded receive session. The physical session stays alive meanwhile.
        using var channel=await AcceptService(service,owner).ConfigureAwait(false);
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(owner);timeout.CancelAfter(TimeSpan.FromSeconds(45));
        var token=timeout.Token;
        var request=Read(channel.EarlyPort??await ReadSdk(channel,2,token).ConfigureAwait(false));
        byte[] key=request.Bytes(4);
        if(key.Length!=32)throw new CryptographicException(I18n.Diagnostic("Lyra media channel key is invalid.", "09b25247cae5"));
        var socket=KcpLocalLink.ListeningSocket(local);
        bool owned=true;
        try
        {
            uint id=RandomId();
            await SdkControl(channel,3,Write(Integer(1,request.Number(1)),Integer(2,id),
                Integer(3,((IPEndPoint)socket.LocalEndPoint!).Port),Integer(5,1)),token).ConfigureAwait(false);
            var accepted=await KcpLocalLink.Accept(local,socket,peer,Conversation,owner,token).ConfigureAwait(false);
            owned=false;
            return (accepted,key.ToArray(),id);
        }
        finally
        {
            if(owned)socket.Dispose();
            CryptographicOperations.ZeroMemory(key);
        }
    }
    internal async Task Maintain(CancellationToken token)=>_=await Next(0,null,token).ConfigureAwait(false);
    public async ValueTask DisposeAsync()
    {
        network?.Dispose();
        await primary.DisposeAsync().ConfigureAwait(false);
    }
}
