using System.Net;
using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;
using static MultiTunnelDL.Core.NearbyWire;

namespace MultiTunnelDL.Core;

internal sealed class QuickShareTransport:IAsyncDisposable
{
    internal sealed record Attachment(long Id,string Name,string Mime,long Bytes,int TextType=0,
        long? AttachmentHash=null,long? AttachmentId=null);
    internal sealed record Event(int Type,NearbyWire? Sharing=null,long Id=0,long Total=0,long Offset=0,byte[]? Data=null,
        bool Last=false,string? FileName=null,int? Index=null);
    private sealed class ControlBuffer(long length)
    {
        internal readonly MemoryStream Data=new((int)length);
        internal readonly long Length=length;
    }
    private Stream network;
    private readonly NearbySecureChannel secure;
    private readonly SemaphoreSlim transportWrite=new(1,1);
    private readonly NearbyLanRoute? upgrade;
    private readonly NearbyDirectJoin? directJoin;
    private readonly NearbyDirectOffer? directOffer;
    private PrivateWifiGroupOwner? ownedGroup;
    private INearbyDirectLease? joinedGroup;
    private readonly LocalLink? initialLink;
    private NearbyLanRoute? activeUpgrade;
    private readonly string endpointId;
    private readonly string? remoteEndpointId;
    private readonly bool offerUpgrade;
    private readonly bool safeDisconnect;
    private readonly int connectionsVersion;
    private readonly bool connectionsRecovered;
    private readonly TaskCompletionSource disconnectAcknowledged=new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Queue<byte[]> deferredFrames=new();
    private int deferredBytes;
    private int medium;
    private long lastRouteCheck;
    private readonly CancellationTokenSource lifetime;
    private readonly Channel<Event> events=Channel.CreateBounded<Event>(new BoundedChannelOptions(12)
    {SingleReader=true,SingleWriter=true,FullMode=BoundedChannelFullMode.Wait});
    private readonly Task readLoop,keepAlive;
    private readonly Func<bool> allowed;
    private readonly ConcurrentDictionary<long,long> incomingText=new();
    private readonly object disposeGate=new();
    private Task? closing;
    private int remoteEnded;
    internal string Code=>secure.Code;
    internal NearbyRecoveryPathView? ActivePath{get;private set;}
    internal byte[] ResumeKey()=>secure.ResumeKey();
    internal byte[] ResumeProof(byte[] key,byte[] context)=>secure.ResumeProof(key,context);
    internal bool RemoteEnded=>Volatile.Read(ref remoteEnded)!=0;
    internal bool ConnectionsResumeAvailable=>connectionsVersion>=NearbyConnectionsResume.Version;
    internal bool ConnectionsReconnectAvailable=>connectionsVersion>=NearbyConnectionsResume.ReconnectVersion;
    internal int ConnectionsVersion=>connectionsVersion;
    internal bool PrivateConnectionsResume{get;}
    internal string LocalEndpoint=>endpointId;
    internal string? PeerEndpoint=>remoteEndpointId;
    internal string Medium=>Volatile.Read(ref medium)==QuickShareUpgrade.WifiLan?(activeUpgrade?.TransportName??"WLAN"):"Bluetooth";
    internal static string NewEndpointId()
    {
        const string chars="ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";
        return new string(Enumerable.Range(0,4).Select(_=>chars[RandomNumberGenerator.GetInt32(chars.Length)]).ToArray());
    }
    internal static byte[] EndpointInfo(string name)
    {
        var title=Encoding.UTF8.GetBytes(name);
        if(title.Length is <1 or >120)throw new FormatException(I18n.Diagnostic("Nearby device name is too long.", "d4a95886b5cb"));
        return [6,..RandomNumberGenerator.GetBytes(16),(byte)title.Length,..title];
    }
    internal static string ParseEndpointInfo(byte[] info)
    {
        if(info.Length<18 || info[17]>info.Length-18 || info[17]==0)return "";
        try{return TvLibrary.Title(new UTF8Encoding(false,true).GetString(info,18,info[17]),100);}
        catch(DecoderFallbackException){return "";}
    }
    internal static long NewPayloadId()=>Math.Max(1,System.Buffers.Binary.BinaryPrimitives.ReadInt64BigEndian(RandomNumberGenerator.GetBytes(8)) & long.MaxValue);
    private QuickShareTransport(Stream network,NearbySecureChannel secure,int medium,string endpointId,Func<bool> allowed,
        CancellationToken owner,NearbyLanRoute? upgrade=null,string? remoteEndpointId=null,bool offerUpgrade=false,LocalLink? initialLink=null,
        bool safeDisconnect=false,int connectionsVersion=0,bool privateConnectionsResume=false,bool connectionsRecovered=false,NearbyDirectJoin? directJoin=null,NearbyDirectOffer? directOffer=null)
    {
        this.network=network;this.secure=secure;this.allowed=allowed;
        this.medium=medium;this.endpointId=endpointId;this.upgrade=upgrade;this.remoteEndpointId=remoteEndpointId;this.offerUpgrade=offerUpgrade;
        this.initialLink=initialLink;this.safeDisconnect=safeDisconnect;
        this.connectionsVersion=connectionsVersion;PrivateConnectionsResume=privateConnectionsResume;
        this.connectionsRecovered=connectionsRecovered;this.directJoin=directJoin;this.directOffer=directOffer;
        lifetime=CancellationTokenSource.CreateLinkedTokenSource(owner);
        readLoop=ReadLoop();keepAlive=KeepAlive();
    }
    // Bluetooth uses the public safe-to-disconnect level 4 only when the
    // user selected authenticated Connections recovery. The private LAN
    // extension additionally requires proof of the original session.
    private static byte[] AcceptConnection(int version=1,bool privateRecovery=false)
    {
        var fields=new List<Field>{Integer(1,0),Integer(3,1),Data(4,Write(Integer(1,3))),Integer(7,version)};
        if(privateRecovery)fields.Add(NearbyConnectionsResume.Capability());
        return Frame(2,Write(fields.ToArray()));
    }
    private static (int Version,bool PrivateRecovery) CheckConnection(byte[] frame)
    {
        var response=ParseFrame(frame);
        if(response.Type!=2 || (response.Body.Has(3)?response.Body.Number(3)!=1:response.Body.Number(1,false,-1)!=0))
            throw new IOException(I18n.Diagnostic("Quick Share has refused the connection.", "e1ad0de31db8"));
        long version=response.Body.Number(7,false);
        if(version<0||version>int.MaxValue)throw new IOException(I18n.Diagnostic("Invalid nearby connections version.", "9aa949d12b79"));
        return ((int)version,NearbyConnectionsResume.SupportsPrivate(response.Body));
    }
    internal static async Task<QuickShareTransport> Connect(IPAddress adapter,IPAddress receiver,int port,string name,
        Func<bool> allowed,CancellationToken owner)
    {
        var link=LocalLink.Select(adapter.ToString());
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(owner);timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var stream=await link.Connect(receiver,port,timeout.Token).ConfigureAwait(false);
        return await Connect(stream,name,5,allowed,owner,initialLink:link).ConfigureAwait(false);
    }
    internal static async Task<QuickShareTransport> Connect(Stream network,string name,int medium,
        Func<bool> allowed,CancellationToken owner,NearbyLanRoute? upgrade=null,LocalLink? initialLink=null,
        bool connectionsResume=false,bool authenticatedBluetooth=false,NearbyDirectJoin? directJoin=null)
    {
        NearbySecureChannel? secure=null;
        try
        {
            if(medium is not (2 or 5))throw new FormatException(I18n.Diagnostic("Unsupported Quick Share Transportation.", "aca03dfa6e28"));
            if(directJoin!=null&&medium!=2||(connectionsResume||directJoin!=null)&&medium==2&&!authenticatedBluetooth)
                throw new FormatException(I18n.Diagnostic("The selected Quick Share function requires a coupled Bluetooth connection.", "eb8485b09310"));
            using var limit=CancellationTokenSource.CreateLinkedTokenSource(owner);limit.CancelAfter(TimeSpan.FromSeconds(20));
            var token=limit.Token;
            if(!allowed())throw new IOException(I18n.Diagnostic("Quick share release has been revoked.", "fa0b01b53ca4"));
            string endpoint=NewEndpointId();
            var fields=new List<Field>{Text(1,endpoint),Text(2,name),Integer(4,RandomNumberGenerator.GetInt32(int.MaxValue)),
                Integer(5,medium),Data(6,EndpointInfo(name)),Integer(8,5000),Integer(9,20000)};
            if(connectionsResume)fields.Add(NearbyConnectionsResume.Capability());
            if(medium==2 && (upgrade!=null||directJoin!=null))
            {
                if(upgrade?.Choices.Any(route=>route.WifiLan)==true)fields.Add(Integer(5,QuickShareUpgrade.WifiLan));
                if(upgrade?.Choices.Any(route=>route.WifiDirect)==true||directJoin!=null)fields.Add(Integer(5,QuickShareUpgrade.WifiDirect));
                if(directJoin!=null)fields.Add(Data(7,Write(Integer(13,directJoin.NativeDevice==null?1:3))));
            }
            byte[] request=Frame(1,Write(fields.ToArray()));
            await WriteFrame(network,request,token).ConfigureAwait(false);
            secure=await NearbyUkey2.Exchange(network,true,token).ConfigureAwait(false);
            int advertised=connectionsResume&&authenticatedBluetooth?NearbyConnectionsResume.Version:1;
            await WriteFrame(network,AcceptConnection(advertised,connectionsResume),token).ConfigureAwait(false);
            var response=CheckConnection(await ReadFrame(network,token,8192).ConfigureAwait(false));
            bool privateRecovery=connectionsResume&&response.Version>=1&&response.PrivateRecovery;
            int agreed=privateRecovery?NearbyConnectionsResume.Version:
                connectionsResume&&authenticatedBluetooth&&response.Version>=NearbyConnectionsResume.ReconnectVersion?
                    Math.Min(NearbyConnectionsResume.Version,response.Version):Math.Min(1,response.Version);
            var result=new QuickShareTransport(network,secure,medium,endpoint,allowed,owner,upgrade,initialLink:initialLink,
                safeDisconnect:response.Version>=1,connectionsVersion:agreed,privateConnectionsResume:privateRecovery,directJoin:directJoin);
            secure=null;return result;
        }
        catch{secure?.Dispose();network.Dispose();throw;}
    }
    internal static async Task<(QuickShareTransport Transport,string Sender)> Accept(TcpClient client,Func<bool> allowed,CancellationToken owner)
        =>await Accept(client.GetStream(),allowed,owner).ConfigureAwait(false);
    internal static async Task<(QuickShareTransport Transport,string Sender)> Accept(Stream network,Func<bool> allowed,CancellationToken owner,
        NearbyLanRoute? upgrade=null,int medium=QuickShareUpgrade.WifiLan,LocalLink? initialLink=null,
        bool connectionsResume=false,bool authenticatedBluetooth=false,NearbyDirectOffer? directOffer=null)
    {
        NearbySecureChannel? secure=null;
        try
        {
            using var limit=CancellationTokenSource.CreateLinkedTokenSource(owner);limit.CancelAfter(TimeSpan.FromSeconds(20));
            var token=limit.Token;
            var request=ParseFrame(await ReadFrame(network,token,8192).ConfigureAwait(false));
            if(request.Type!=1 || !allowed())throw new IOException(I18n.Diagnostic("Invalid Quick Share connection request.", "df6dd909189a"));
            string remoteEndpoint=request.Body.String(1,false);
            bool supportsWifi=request.Body.RepeatedNumbers(5).Contains(QuickShareUpgrade.WifiLan);
            bool supportsDirect=directOffer!=null&&authenticatedBluetooth&&request.Body.RepeatedNumbers(5).Contains(QuickShareUpgrade.WifiDirect)&&
                request.Body.Has(7)&&request.Body.Message(7,limit:2048).RepeatedNumbers(13).Contains(1);
            bool canIdentify=remoteEndpoint.Length is >=1 and <=32 && remoteEndpoint.All(char.IsAsciiLetterOrDigit);
            bool privateOffer=connectionsResume&&canIdentify&&NearbyConnectionsResume.SupportsPrivate(request.Body);
            string sender=ParseEndpointInfo(request.Body.Bytes(6,false));
            if(sender=="")sender=TvLibrary.Title(request.Body.String(2,false),100);
            if(sender=="")sender="Quick share device";
            secure=await NearbyUkey2.Exchange(network,false,token).ConfigureAwait(false);
            int advertised=connectionsResume&&canIdentify&&(authenticatedBluetooth||privateOffer)?NearbyConnectionsResume.Version:1;
            await WriteFrame(network,AcceptConnection(advertised,privateOffer),token).ConfigureAwait(false);
            var response=CheckConnection(await ReadFrame(network,token,8192).ConfigureAwait(false));
            bool privateRecovery=privateOffer&&response.Version>=1&&response.PrivateRecovery;
            int agreed=privateRecovery?NearbyConnectionsResume.Version:
                connectionsResume&&canIdentify&&authenticatedBluetooth&&response.Version>=NearbyConnectionsResume.ReconnectVersion?
                    Math.Min(NearbyConnectionsResume.Version,response.Version):Math.Min(1,response.Version);
            var result=new QuickShareTransport(network,secure,medium,NewEndpointId(),allowed,owner,supportsWifi?upgrade:null,
                canIdentify?remoteEndpoint:null,medium==2 && canIdentify&&(upgrade!=null&&supportsWifi||supportsDirect),initialLink,
                response.Version>=1,agreed,privateRecovery,directOffer:supportsDirect&&canIdentify?directOffer:null);
            secure=null;return (result,sender);
        }
        catch{secure?.Dispose();network.Dispose();throw;}
    }
    internal static async Task<QuickShareTransport> Reconnect(Stream network,NearbyConnectionsResume session,int medium,
        Func<bool> allowed,CancellationToken owner,CancellationToken token,LocalLink? initialLink=null,bool authenticatedBluetooth=false)
    {
        NearbySecureChannel? secure=null;
        try
        {
            if(medium is not (2 or 5)||authenticatedBluetooth!=(medium==2))
                throw new FormatException(I18n.Diagnostic("Invalid Google connections reconnection path.", "2aa68f300dd8"));
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(owner,token);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            secure=await session.Handshake(network,authenticatedBluetooth,allowed,timeout.Token).ConfigureAwait(false);
            var result=new QuickShareTransport(network,secure,medium,session.LocalEndpoint,allowed,owner,
                remoteEndpointId:session.RemoteEndpoint,initialLink:initialLink,safeDisconnect:true,
                connectionsVersion:session.NegotiatedVersion,privateConnectionsResume:session.PrivatePeer,connectionsRecovered:true);
            secure=null;return result;
        }
        catch{secure?.Dispose();network.Dispose();throw;}
    }
    private void Check()
    {
        lifetime.Token.ThrowIfCancellationRequested();
        if(!allowed())throw new IOException(I18n.Diagnostic("Quick share release has been revoked.", "fa0b01b53ca4"));
        long now=Environment.TickCount64;
        var selected=activeUpgrade?.Link??initialLink;
        if(selected!=null && now>=Interlocked.Read(ref lastRouteCheck))
        {
            if(!selected.Available()||joinedGroup!=null&&!joinedGroup.Available(selected.View.Address)||
                ownedGroup!=null&&(!ownedGroup.Available||activeUpgrade==null||!ownedGroup.MatchesKnownPeer(activeUpgrade.Peer)))throw new QuickShareConnectionLostException(new IOException(I18n.Diagnostic("Confirmed network adapter not available.", "37f8caf8fbcc")));
            Interlocked.Exchange(ref lastRouteCheck,now+750);
        }
    }
    private byte[] Payload(long id,int kind,long total,long offset,bool last,byte[] bytes,string? filename,int? index=null)
    {
        var fields=new List<Field>{Integer(1,id),Integer(2,kind),Integer(3,total),Integer(4,0)};
        if(filename!=null)
        {
            int slash=filename.LastIndexOf('/');
            fields.Add(Text(5,filename[(slash+1)..]));
            if(slash>=0)fields.Add(Text(6,filename[..slash]));
        }
        byte[] header=Write(fields.ToArray());
        var chunk=new List<Field>{Integer(1,last?1:0),Integer(2,offset),Data(3,bytes)};
        if(index.HasValue)chunk.Add(Integer(4,index.Value));
        return Frame(3,Write(Integer(1,1),Data(2,header),Data(3,Write(chunk.ToArray()))));
    }
    private async Task Send(byte[] payload,CancellationToken token)
    {
        try
        {
            Check();
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            await transportWrite.WaitAsync(timeout.Token).ConfigureAwait(false);
            try
            {
                Check();
                await secure.Send(payload,timeout.Token).ConfigureAwait(false);
            }
            finally{transportWrite.Release();}
        }
        catch(Exception error)when(!token.IsCancellationRequested && allowed() && !RemoteEnded &&
            NearbyTransportInterruption.Recoverable(error))
        {throw new QuickShareConnectionLostException(error);}
    }
    internal async Task SendSharing(int type,byte[] body,CancellationToken token)
    {
        byte[] frame=Frame(type,body);long id=NewPayloadId();
        await Send(Payload(id,1,frame.Length,0,false,frame,null,0),token).ConfigureAwait(false);
        await Send(Payload(id,1,frame.Length,frame.Length,true,[],null,1),token).ConfigureAwait(false);
    }
    internal Task SendChunk(Attachment item,long offset,byte[] bytes,bool last,CancellationToken token)=>
        Send(Payload(item.Id,item.TextType==0?2:1,item.Bytes,offset,last,bytes,item.TextType==0?item.Name:null),token);
    internal Task SendConnectionsChunk(Attachment item,long offset,int index,byte[] bytes,bool last,CancellationToken token)
    {
        if(!ConnectionsResumeAvailable||item.TextType!=0||index<0||offset<0||offset>item.Bytes||
            index!=NearbyConnectionsResume.IndexAt(item.Bytes,offset)||
            (last?offset!=item.Bytes||bytes.Length!=0:bytes.Length!=Math.Min(NearbyConnectionsResume.ChunkBytes,item.Bytes-offset)))
            throw new FormatException(I18n.Diagnostic("Invalid Google Connections file block.", "b6ac3e1db18f"));
        return Send(Payload(item.Id,2,item.Bytes,offset,last,bytes,item.Name,index),token);
    }
    internal Task SendConnectionsSignal(int kind,long id,int next,CancellationToken token)
    {
        if(!ConnectionsResumeAvailable||!connectionsRecovered)throw new FormatException(I18n.Diagnostic("Google Connections sequel was not negotiated.", "36e394340a25"));
        return Send(NearbyConnectionsResume.EncodeSignal(kind,id,next),token);
    }
    internal Task SendNativeChunk(Attachment item,long offset,long resumeBase,int index,byte[] bytes,bool last,CancellationToken token)
    {
        if(resumeBase<0||resumeBase>offset||offset>item.Bytes||bytes.LongLength>item.Bytes-offset||index<0)
            throw new FormatException(I18n.Diagnostic("Invalid native Quick Share file range.", "bbce5010edd9"));
        return Send(Payload(item.Id,2,item.Bytes-resumeBase,offset-resumeBase,last,bytes,item.Name,index),token);
    }
    internal void ExpectText(Attachment item)
    {
        if(item.TextType==0 || item.Bytes is <1 or >LocalSendProtocol.MessageLimit || !incomingText.TryAdd(item.Id,item.Bytes))
            throw new FormatException(I18n.Diagnostic("Invalid Quick Share Text Registration.", "70e28f10bcd4"));
    }
    internal Task Acknowledge(long id,CancellationToken token)=>
        Send(Frame(3,Write(Integer(1,3),Data(2,Write(Integer(1,id),Integer(3,-1))))),token);
    internal async Task End(CancellationToken token)
    {
        if(RemoteEnded)return;
        if(!safeDisconnect){await Send(Frame(6,[]),token).ConfigureAwait(false);return;}
        await Send(Frame(6,Write(Integer(1,1),Integer(2,0))),token).ConfigureAwait(false);
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try{await disconnectAcknowledged.Task.WaitAsync(timeout.Token).ConfigureAwait(false);}
        catch(OperationCanceledException)when(!token.IsCancellationRequested){}
    }
    internal async Task Unpaired(CancellationToken token)
    {
        // The public "everyone" flow has no contact certificate. The four-digit
        // authentication code must subsequently be compared by both users.
        await SendSharing(3,Write(Data(1,RandomNumberGenerator.GetBytes(72)),Data(2,RandomNumberGenerator.GetBytes(6))),token).ConfigureAwait(false);
        var encryption=await NextSharing(token).ConfigureAwait(false);
        if(encryption.Type!=3 || encryption.Sharing==null || encryption.Sharing.Bytes(1,false).Length>8192)
            throw new IOException(I18n.Diagnostic("Quick share key exchange is invalid.", "32f257b4d586"));
        await SendSharing(4,Write(Integer(1,3)),token).ConfigureAwait(false);
        var verification=await NextSharing(token).ConfigureAwait(false);
        if(verification.Type!=4 || verification.Sharing==null || verification.Sharing.Number(1) is not (1 or 3))
            throw new IOException(I18n.Diagnostic("Quick Share has rejected the non-coupled counterpart.", "92aeac905fe6"));
    }
    internal static byte[] Introduction(IEnumerable<Attachment> files,NearbyWire.Field? extension=null,
        string? nativeTransfer=null,bool nativeContinuation=false)
    {
        var metadata=files.Select(file=>
        {
            if(file.TextType!=0)return Data(2,Write(Text(2,file.TextType==2?"Link":"Message"),
                Integer(3,file.TextType),Integer(4,file.Id),Integer(5,file.Bytes),Integer(6,NewPayloadId())));
            int type=file.Mime.StartsWith("image/",StringComparison.Ordinal)?1:
                file.Mime.StartsWith("video/",StringComparison.Ordinal)?2:file.Mime.StartsWith("audio/",StringComparison.Ordinal)?4:
                file.Name.EndsWith(".apk",StringComparison.OrdinalIgnoreCase)?3:5;
            int slash=file.Name.LastIndexOf('/');
            var fields=new List<Field>{Text(1,file.Name[(slash+1)..]),Integer(2,type),Integer(3,file.Id),Integer(4,file.Bytes),
                Text(5,file.Mime),Integer(6,file.AttachmentId??NewPayloadId())};
            if(slash>=0)fields.Add(Text(7,file.Name[..slash]));
            if(file.AttachmentHash.HasValue)fields.Add(Integer(8,file.AttachmentHash.Value));
            return Data(1,Write(fields.ToArray()));
        }).ToList();
        if(extension!=null)metadata.Add(extension);
        if(nativeTransfer!=null)
        {
            metadata.Add(Text(10,nativeTransfer));
            if(nativeContinuation)metadata.Add(Integer(11,1));
        }
        return Write(metadata.ToArray());
    }
    internal static Attachment[] ReadIntroduction(NearbyWire body,long maximum,bool allowNativeContinuation=false)
    {
        long continuation=body.Number(11,false);
        if(body.Has(4) || body.Has(5) || body.Has(7) || continuation is not (0 or 1)||
            continuation!=0&&!allowNativeContinuation || body.Number(12,false)!=0)
            throw new FormatException(I18n.Diagnostic("This Quick Share request contains further or continued user data.", "dfff6aaa7be6"));
        var rows=body.Repeated(1);
        var messages=body.Repeated(2);
        if(messages.Length>1 || rows.Length+messages.Length is <1 or >32)throw new FormatException(I18n.Diagnostic("Quick Share expects up to 32 files or a text message.", "26d5bf9e4734"));
        var files=new List<Attachment>();long total=0;
        foreach(var row in rows)
        {
            var item=Read(row,4096);long id=item.Number(3),length=item.Number(4);
            string name=LocalSendProtocol.FileName(item.String(1));
            string parent=item.String(7,false).Replace('\\','/');
            if(parent!="")name=LocalSendProtocol.RelativeName(parent+"/"+name);
            if(length<0 || length>maximum-total || files.Any(file=>file.Id==id))
                throw new FormatException(I18n.Diagnostic("Quick share file list or memory limit is invalid.", "3772cd8084bc"));
            string mime=TvLibrary.Title(item.String(5,false),100);
            long? hash=item.Has(8)?item.Number(8):null;
            total+=length;files.Add(new(id,name,mime==""?"application/octet-stream":mime,length,
                AttachmentHash:hash,AttachmentId:hash.HasValue&&item.Has(6)?item.Number(6):null));
        }
        foreach(var row in messages)
        {
            var item=Read(row,4096);long id=item.Number(4),length=item.Number(5),type=item.Number(3,false);
            if(type is <1 or >4 || length is <1 or >LocalSendProtocol.MessageLimit || length>maximum-total || files.Any(file=>file.Id==id))
                throw new FormatException(I18n.Diagnostic("Quick-Share text registration invalid.", "63ff3c9135dd"));
            files.Add(new(id,type==2?"Link.txt":"Nachricht.txt","text/plain",length,(int)type));
        }
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var file in files.Where(file=>file.TextType==0))
            if(!names.Add(file.Name))throw new FormatException(I18n.Diagnostic("Double Quick Share Target Names.", "303e715c5459"));
        foreach(string name in names)
            for(int slash=name.IndexOf('/');slash>=0;slash=name.IndexOf('/',slash+1))
                if(names.Contains(name[..slash]))throw new FormatException("A Quick Share target is both file and folder.");
        return files.ToArray();
    }
    internal async Task<Event> Next(CancellationToken token)
    {
        if(!allowed())throw new IOException(I18n.Diagnostic("Quick share release has been revoked.", "fa0b01b53ca4"));
        try{return await events.Reader.ReadAsync(token).ConfigureAwait(false);}
        catch(ChannelClosedException error)when(!token.IsCancellationRequested && allowed() && !RemoteEnded &&
            (error.InnerException==null || NearbyTransportInterruption.Recoverable(error.InnerException)))
        {throw new QuickShareConnectionLostException(error);}
        catch(ChannelClosedException error){throw new IOException(I18n.Diagnostic("The Quick Share item has terminated the connection.", "a9c9891ed2fb"),error);}
    }
    internal async Task<Event> NextSharing(CancellationToken token)
    {
        while(true)
        {
            var next=await Next(token).ConfigureAwait(false);
            if(next.Type==102)continue;
            if(next.Sharing==null)throw new IOException(I18n.Diagnostic("Unexpected Quick Share payload data before acceptance.", "0ca6a7c287b3"));
            return next;
        }
    }
    private async Task KeepAlive()
    {
        try
        {
            while(!lifetime.IsCancellationRequested)
            {
                await Task.Delay(5000,lifetime.Token).ConfigureAwait(false);
                await Send(Frame(5,Write(Integer(1,0))),lifetime.Token).ConfigureAwait(false);
            }
        }
        catch(Exception error)when(error is not OutOfMemoryException)
        {if(!lifetime.IsCancellationRequested)await lifetime.CancelAsync().ConfigureAwait(false);}
    }
    private void Defer(byte[] frame)
    {
        if(deferredFrames.Count>=64 || deferredBytes+frame.Length>4*1024*1024)
            throw new IOException(I18n.Diagnostic("Too many Quick Share messages during the transport change.", "696235c41bc8"));
        deferredFrames.Enqueue(frame);deferredBytes+=frame.Length;
    }
    private async Task<byte[]> ReceiveFrame(CancellationToken token)
    {
        if(deferredFrames.TryDequeue(out var frame))
        {deferredBytes-=frame.Length;return frame;}
        return await secure.Receive(token).ConfigureAwait(false);
    }
    // Executed by the single reader with application writes paused. Once
    // LAST_WRITE is transmitted, a failed upgrade terminates the session:
    // retrying on either stream would corrupt the authenticated sequence.
    private async Task CommitUpgrade(Stream next,NearbyLanRoute route,int port,CancellationToken token)
    {
        Check();
        await secure.Send(QuickShareUpgrade.Event(2),token).ConfigureAwait(false);
        bool remoteLast=false,remoteSafe=false;
        while(!remoteSafe)
        {
            Check();
            byte[] raw=await secure.Receive(token).ConfigureAwait(false);
            var frame=ParseFrame(raw);
            if(frame.Type==6)throw new IOException(I18n.Diagnostic("Quick Share was terminated during the transport change.", "b89f5586c567"));
            if(frame.Type!=4)
            {
                if(remoteLast)throw new IOException(I18n.Diagnostic("Quick share payload data after the last message of the old transport.", "e25bf7ecc8fb"));
                Defer(raw);continue;
            }
            switch(frame.Body.Number(1))
            {
                case 2 when !remoteLast:
                    remoteLast=true;
                    await secure.Send(QuickShareUpgrade.Event(3),token).ConfigureAwait(false);break;
                case 3 when remoteLast:remoteSafe=true;break;
                default:throw new IOException(I18n.Diagnostic("Quick share transport change was interrupted.", "1fcdefc78aa7"));
            }
        }
        // Nearby specifies a final, unencrypted old-channel disconnect;
        // it must not advance the crypto state used on the new channel.
        var previous=network;
        using(var farewell=CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            farewell.CancelAfter(TimeSpan.FromMilliseconds(650));
            try
            {
                await WriteFrame(previous,Frame(6,Write(Integer(1,0),Integer(2,0))),farewell.Token).ConfigureAwait(false);
                _=await ReadFrame(previous,farewell.Token,8192).ConfigureAwait(false);
            }
            catch(Exception error)when(error is IOException or SocketException or OperationCanceledException or ObjectDisposedException){}
        }
        Check();token.ThrowIfCancellationRequested();route.Link.RequireAvailable();
        secure.ReplaceStream(next);
        network=next;activeUpgrade=route;ActivePath=new NearbyRecoveryPathView(route.Link.View.Address,route.Link.View.Id,route.Peer.ToString(),port,route.TransportName);
        Volatile.Write(ref medium,QuickShareUpgrade.WifiLan);
        try{previous.Dispose();}catch(IOException){}
    }
    private async Task ConnectUpgrade(NearbyWire path,CancellationToken token)
    {
        long offered=path.Number(1,false);
        if((upgrade==null&&directJoin==null) || Volatile.Read(ref medium)!=2 || offered is not (QuickShareUpgrade.WifiLan or QuickShareUpgrade.WifiDirect) || remoteEndpointId!=null)
        {
            await Send(QuickShareUpgrade.Failure(offered),token).ConfigureAwait(false);return;
        }
        await transportWrite.WaitAsync(token).ConfigureAwait(false);
        Stream? next=null;INearbyDirectLease? candidateGroup=null;bool introduced=false;
        try
        {
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(18));
            try
            {
                Check();
                bool waitsForAck=path.Number(9,false)==1;
                (NearbyLanRoute Route,Stream Stream,int Port)? selected=null;
                if(upgrade!=null)
                {
                    try
                    {
                        var choices=QuickShareUpgrade.Candidates(upgrade,path);
                        selected=await NearbyUpgradeListeners.Connect(choices.Endpoints,timeout.Token).ConfigureAwait(false);
                    }
                    catch(FormatException)when(offered==QuickShareUpgrade.WifiDirect&&directJoin!=null){}
                }
                if(selected==null&&offered==QuickShareUpgrade.WifiDirect&&directJoin!=null)
                {
                    var joined=await directJoin.Connect(path,allowed,timeout.Token).ConfigureAwait(false);
                    candidateGroup=joined.Group;
                    selected=await NearbyUpgradeListeners.Connect([joined.Endpoint],timeout.Token).ConfigureAwait(false);
                    if(!candidateGroup.Available(joined.Endpoint.Route.Link.View.Address))
                    {
                        selected?.Stream.Dispose();throw new IOException(I18n.Diagnostic("The temporary WLAN group has been changed.", "8b1fb34930da"));
                    }
                }
                if(selected==null)throw new IOException(I18n.Diagnostic("No confirmed WLAN path can be reached.", "6d5bfe71e348"));
                next=selected.Value.Stream;
                introduced=true;
                await WriteFrame(next,QuickShareUpgrade.Introduction(endpointId),timeout.Token).ConfigureAwait(false);
                if(waitsForAck)
                {
                    var ack=ParseFrame(await ReadFrame(next,timeout.Token,8192).ConfigureAwait(false));
                    if(ack.Type!=4 || ack.Body.Number(1)!=6)throw new IOException(I18n.Diagnostic("Quick-share Wi-Fi confirmation is missing.", "5feb9a2a30f5"));
                }
                await CommitUpgrade(next,selected.Value.Route,selected.Value.Port,timeout.Token).ConfigureAwait(false);
                joinedGroup=candidateGroup;candidateGroup=null;next=null;Interlocked.Exchange(ref lastRouteCheck,0);
            }
            catch(Exception error)when(!introduced && !token.IsCancellationRequested &&
                error is IOException or FormatException or SocketException or OperationCanceledException)
            {
                await secure.Send(QuickShareUpgrade.Failure(offered),token).ConfigureAwait(false);
            }
        }
        finally
        {
            try{next?.Dispose();if(candidateGroup!=null)await candidateGroup.DisposeAsync().ConfigureAwait(false);}
            finally{transportWrite.Release();}
        }
    }
    private async Task<bool> OfferDirectUpgrade(CancellationToken token)
    {
        if(directOffer==null||remoteEndpointId==null||Volatile.Read(ref medium)!=2)return false;
        PrivateWifiGroupOwner? candidate=null;Stream? next=null;
        bool locked=false,offering=false,offered=false,acknowledged=false;
        try
        {
            Check();
            var started=await PrivateWifiGroupOwner.Start(directOffer.Adapter,allowed,token).ConfigureAwait(false);
            candidate=started.Group;
            var route=new NearbyLanRoute(started.Link,started.Link.Peer(directOffer.Peer.ToString()),JoinedDirect:true);
            await transportWrite.WaitAsync(token).ConfigureAwait(false);locked=true;
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);timeout.CancelAfter(TimeSpan.FromSeconds(18));
            await using var listeners=new NearbyUpgradeListeners(route);
            await candidate.Arm(timeout.Token).ConfigureAwait(false);
            offering=true;
            await secure.Send(QuickShareUpgrade.OfferDirect(candidate,listeners.Endpoints.Single()),timeout.Token).ConfigureAwait(false);
            offered=true;
            async Task<bool> VerifyIntroduction(Stream stream,CancellationToken ct)
            {
                var intro=ParseFrame(await ReadFrame(stream,ct,8192).ConfigureAwait(false));
                return candidate.Available&&candidate.MatchesKnownPeer(route.Peer)&&intro.Type==4&&intro.Body.Number(1)==4&&
                    intro.Body.Message(3,limit:1024).String(1)==remoteEndpointId;
            }
            var accepted=await listeners.Accept(timeout.Token,VerifyIntroduction).ConfigureAwait(false);
            next=accepted.Stream;acknowledged=true;
            await WriteFrame(next,QuickShareUpgrade.IntroductionAck(),timeout.Token).ConfigureAwait(false);
            if(!candidate.Available||!candidate.MatchesKnownPeer(route.Peer))throw new IOException(I18n.Diagnostic("The direct WLAN group has changed.", "552b9859c4c3"));
            await CommitUpgrade(next,accepted.Route,accepted.Port,timeout.Token).ConfigureAwait(false);
            ownedGroup=candidate;candidate=null;next=null;Interlocked.Exchange(ref lastRouteCheck,0);
            return true;
        }
        catch(Exception error)when(!acknowledged&&(!offering||offered)&&!token.IsCancellationRequested&&
            error is IOException or SocketException or FormatException or OperationCanceledException or TimeoutException or
                System.Runtime.InteropServices.COMException or EntryPointNotFoundException)
        {
            if(offered)await secure.Send(QuickShareUpgrade.Failure(QuickShareUpgrade.WifiDirect),token).ConfigureAwait(false);
            return false;
        }
        finally
        {
            try{next?.Dispose();if(candidate!=null)await candidate.DisposeAsync().ConfigureAwait(false);}
            finally{if(locked)transportWrite.Release();}
        }
    }

    private async Task OfferUpgrade(CancellationToken token)
    {
        if(upgrade==null || remoteEndpointId==null || Volatile.Read(ref medium)!=2 || !upgrade.Choices.Any(route=>route.WifiLan))return;
        await transportWrite.WaitAsync(token).ConfigureAwait(false);
        Stream? next=null;
        bool offerStarted=false,offered=false,acknowledged=false;
        try
        {
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(18));
            try
            {
                Check();
                await using var listeners=new NearbyUpgradeListeners(upgrade,wifiLanOnly:true);
                offerStarted=true;
                await secure.Send(QuickShareUpgrade.Offer(listeners.Endpoints),timeout.Token).ConfigureAwait(false);
                offered=true;
                async Task<bool> VerifyIntroduction(Stream stream,CancellationToken ct)
                {
                    var intro=ParseFrame(await ReadFrame(stream,ct,8192).ConfigureAwait(false));
                    return intro.Type==4 && intro.Body.Number(1)==4 &&
                        intro.Body.Message(3,limit:1024).String(1)==remoteEndpointId;
                }
                var accepted=await listeners.Accept(timeout.Token,VerifyIntroduction).ConfigureAwait(false);
                next=accepted.Stream;
                acknowledged=true;
                await WriteFrame(next,QuickShareUpgrade.IntroductionAck(),timeout.Token).ConfigureAwait(false);
                await CommitUpgrade(next,accepted.Route,accepted.Port,timeout.Token).ConfigureAwait(false);next=null;
            }
            catch(Exception error)when(!acknowledged && (!offerStarted || offered) && !token.IsCancellationRequested &&
                error is IOException or SocketException or OperationCanceledException or FormatException)
            {
                if(offered)await secure.Send(QuickShareUpgrade.Failure(QuickShareUpgrade.WifiLan),token).ConfigureAwait(false);
            }
        }
        finally{next?.Dispose();transportWrite.Release();}
    }
    private async Task ReadLoop()
    {
        var controls=new Dictionary<long,ControlBuffer>();
        Exception? failure=null;var token=lifetime.Token;
        try
        {
            if(offerUpgrade&&!await OfferDirectUpgrade(token).ConfigureAwait(false))await OfferUpgrade(token).ConfigureAwait(false);
            while(!token.IsCancellationRequested)
            {
                Check();
                var frame=ParseFrame(await ReceiveFrame(token).ConfigureAwait(false));
                if(frame.Type==5)
                {
                    if(frame.Body.Number(1,false)==0)
                        await Send(Frame(5,Write(Integer(1,1),Integer(2,frame.Body.Number(2,false)))),token).ConfigureAwait(false);
                    continue;
                }
                if(frame.Type==6)
                {
                    long request=frame.Body.Number(1,false),ack=frame.Body.Number(2,false);
                    if(request is not (0 or 1)||ack is not (0 or 1))throw new IOException(I18n.Diagnostic("Invalid quick share session closure.", "a9d10e96ce81"));
                    if(safeDisconnect&&request==1&&ack==0)
                        await Send(Frame(6,Write(Integer(1,1),Integer(2,1))),token).ConfigureAwait(false);
                    Volatile.Write(ref remoteEnded,1);
                    disconnectAcknowledged.TrySetResult();break;
                }
                if(frame.Type==4)
                {
                    if(frame.Body.Number(1)==1)
                    {
                        await ConnectUpgrade(frame.Body.Message(2,false,4096),token).ConfigureAwait(false);
                    }
                    else if(frame.Body.Number(1) is 2 or 3)
                        throw new IOException(I18n.Diagnostic("Quick-Share item changed without confirmed transport.", "5520826acfcc"));
                    continue;
                }
                if(frame.Type==NearbyConnectionsResume.ResumeType)
                {
                    if(!ConnectionsResumeAvailable||!connectionsRecovered)throw new IOException(I18n.Diagnostic("Unexpected Google Connections resume.", "16843323e7cc"));
                    var signal=NearbyConnectionsResume.DecodeSignal(frame.Body);
                    await events.Writer.WriteAsync(new(104,frame.Body,Id:signal.Payload,Index:signal.NextIndex),token).ConfigureAwait(false);
                    continue;
                }
                if(frame.Type!=3)continue;
                var data=frame.Body;
                long packet=data.Number(1);var header=data.Message(2);
                long id=header.Number(1),kind=header.Number(2,false),total=header.Number(3,false);
                if(packet==2 || packet==3)
                {
                    var control=data.Message(4,false);
                    int eventType=(int)control.Number(1,false);
                    if(packet==3 || eventType==3)
                        await events.Writer.WriteAsync(new(102,Id:id,Total:total,Offset:control.Number(2,false)),token).ConfigureAwait(false);
                    else if(eventType is 1 or 2)
                        await events.Writer.WriteAsync(new(103,Id:id),token).ConfigureAwait(false);
                    continue;
                }
                if(packet!=1 || total<0 || kind is not (1 or 2))throw new IOException(I18n.Diagnostic("Quick share payload format is invalid.", "c312e5b7e9f8"));
                var chunk=data.Message(3);long offset=chunk.Number(2,false),flags=chunk.Number(1,false);
                long? index=chunk.Has(4)?chunk.Number(4):null;
                byte[] bytes=chunk.Bytes(3,false);
                if(offset<0 || offset>total || bytes.LongLength>total-offset || flags is not (0 or 1)||index is <0 or >int.MaxValue)
                    throw new IOException(I18n.Diagnostic("Quick share payload data length is invalid.", "eea0b6845ac3"));
                bool last=flags==1;
                bool declaredText=incomingText.TryGetValue(id,out long textLength);
                if(kind==2 || declaredText)
                {
                    if(declaredText && (kind!=1 || total!=textLength))throw new IOException(I18n.Diagnostic("Quick share text length is not right.", "3b88a48831b5"));
                    string filename=header.String(5,false);
                    string parent=header.String(6,false).Replace('\\','/');
                    if(parent!="")filename=LocalSendProtocol.RelativeName(parent+"/"+filename);
                    await events.Writer.WriteAsync(new(101,Id:id,Total:total,Offset:offset,Data:bytes,Last:last,FileName:filename,
                        Index:(int?)index),token).ConfigureAwait(false);
                    continue;
                }
                if(total>256*1024)throw new IOException(I18n.Diagnostic("Quick share control message too big.", "9a009f48ffe9"));
                if(!controls.TryGetValue(id,out var controlBuffer))
                {
                    if(controls.Count>=8)throw new IOException(I18n.Diagnostic("Too many quick share control messages.", "23ceb0946727"));
                    controls[id]=controlBuffer=new(total);
                }
                if(controlBuffer.Length!=total || controlBuffer.Data.Length!=offset)throw new IOException(I18n.Diagnostic("Quick share control data.", "43b924cbe713"));
                controlBuffer.Data.Write(bytes);
                if(!last)continue;
                if(controlBuffer.Data.Length!=total)throw new IOException(I18n.Diagnostic("Quick share control data is incomplete.", "75f23d8563ca"));
                controls.Remove(id);
                using(controlBuffer.Data)
                {
                    var message=ParseFrame(controlBuffer.Data.ToArray());
                    if(message.Type==6)
                    {Volatile.Write(ref remoteEnded,1);throw new OperationCanceledException(I18n.Diagnostic("Quick share transmission was canceled by the receiver.", "df4cc76724d5"));}
                    await Acknowledge(id,token).ConfigureAwait(false);
                    await events.Writer.WriteAsync(new(message.Type,message.Body),token).ConfigureAwait(false);
                }
            }
        }
        catch(Exception error)when(error is not OutOfMemoryException){failure=error;}
        finally
        {
            foreach(var buffer in controls.Values)buffer.Data.Dispose();
            events.Writer.TryComplete(failure);
            await lifetime.CancelAsync().ConfigureAwait(false);
        }
    }
    public ValueTask DisposeAsync(){lock(disposeGate)return new(closing??=Close());}
    private async Task Close()
    {
        try
        {
            await lifetime.CancelAsync().ConfigureAwait(false);
            try{network.Dispose();}catch(IOException){}
            await Task.WhenAll(readLoop,keepAlive).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
        finally
        {
            try{network.Dispose();}catch(IOException){}
            try{if(joinedGroup!=null)await joinedGroup.DisposeAsync().ConfigureAwait(false);
                if(ownedGroup!=null)await ownedGroup.DisposeAsync().ConfigureAwait(false);}
            finally{secure.Dispose();transportWrite.Dispose();lifetime.Dispose();}
        }
    }
}
