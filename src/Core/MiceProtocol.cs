using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using static MultiTunnelDL.Core.DnsSdWire;

namespace MultiTunnelDL.Core;

internal sealed record MiceMessage(int Command,Dictionary<byte,byte[]> Fields);
internal sealed class MiceSession:IDisposable
{
    private readonly NetworkStream control;
    private readonly byte[] sourceId;
    private readonly byte[] sourceName;
    private readonly MiceDtls? dtls;
    private readonly bool encryptedControl;
    internal string Name{get;}
    internal int Port{get;}
    internal string Security{get;}
    private bool stopped;
    private MiceSession(NetworkStream stream,MiceMessage message,int port,MiceDtls? dtls,bool encryptedControl,bool pin)
    {
        control=stream;sourceId=message.Fields[3];sourceName=message.Fields[0];Port=port;this.dtls=dtls;this.encryptedControl=encryptedControl;
        Security=pin?"pin":dtls!=null?"dtls":"none";
        string decoded=new UnicodeEncoding(false,false,true).GetString(sourceName);
        Name=decoded.StartsWith('\ufeff')?decoded[1..]:decoded;
        if(Name.Length==0 || Name.Any(c=>char.IsControl(c) || char.GetUnicodeCategory(c)==System.Globalization.UnicodeCategory.Format))
            throw new IOException(I18n.Diagnostic("Invalid name of the Miracast source.", "935451ef84fd"));
    }
    private static async Task<(byte Command,byte[] Body)> ReadFrame(Stream stream,CancellationToken token)
    {
        byte[] header=new byte[4];await stream.ReadExactlyAsync(header,token).ConfigureAwait(false);
        int size=BinaryPrimitives.ReadUInt16BigEndian(header);
        if(header[2]!=1 || size is <4 or >16384)throw new IOException(I18n.Diagnostic("Invalid Miracast infrastructure message.", "f6f07a09f4dd"));
        byte[] body=new byte[size-4];await stream.ReadExactlyAsync(body,token).ConfigureAwait(false);
        return (header[3],body);
    }
    private static MiceMessage Parse(int command,byte[] body)
    {
        var fields=new Dictionary<byte,byte[]>();int offset=0;
        while(offset<body.Length)
        {
            if(body.Length-offset<3 || fields.Count>=32)throw new IOException(I18n.Diagnostic("Miracast infrastructure field cut off.", "a58cb66f2d83"));
            byte type=body[offset++];
            int length=BinaryPrimitives.ReadUInt16BigEndian(body.AsSpan(offset,2));offset+=2;
            if(length==0 || length>body.Length-offset || !fields.TryAdd(type,body.AsSpan(offset,length).ToArray()))
                throw new IOException(I18n.Diagnostic("Invalid Miracast Infrastructure field.", "b5607529a6b6"));
            offset+=length;
        }
        return new(command,fields);
    }
    private static async Task<MiceMessage> Read(Stream stream,CancellationToken token,MiceDtls? protection=null)
    {
        var frame=await ReadFrame(stream,token).ConfigureAwait(false);
        byte[] body=protection==null?frame.Body:protection.Decode(frame.Body)??throw new CryptographicException(I18n.Diagnostic("Miracast control message could not be authenticated.", "0345a552897b"));
        return Parse(frame.Command,body);
    }
    private static byte[] Fields(Dictionary<byte,byte[]> fields)
    {
        using var output=new MemoryStream();
        foreach(var (type,value) in fields)
        {
            if(value.Length is <1 or >16000 || output.Length+3+value.Length>16380)throw new IOException(I18n.Diagnostic("Miracast control field too big.", "4fec3d9d8b23"));
            output.WriteByte(type);Put16(output,value.Length);output.Write(value);
        }
        return output.ToArray();
    }
    private static async Task Write(Stream stream,int command,Dictionary<byte,byte[]> fields,CancellationToken token,MiceDtls? protection=null)
    {
        byte[] body=Fields(fields);
        if(protection!=null)body=protection.Encode(body);
        if(body.Length>16380)throw new IOException(I18n.Diagnostic("Miracast infrastructure message too big.", "e5c5ca41897b"));
        byte[] header=new byte[4];BinaryPrimitives.WriteUInt16BigEndian(header,(ushort)(4+body.Length));
        header[2]=1;header[3]=checked((byte)command);
        await stream.WriteAsync(header,token).ConfigureAwait(false);
        await stream.WriteAsync(body,token).ConfigureAwait(false);await stream.FlushAsync(token).ConfigureAwait(false);
    }
    private static byte[] Identity(MiceMessage message)
    {
        if(!message.Fields.TryGetValue(3,out var id) || id.Length!=16)throw new IOException(I18n.Diagnostic("Miracast source identifier is missing.", "e60377c73be1"));
        return id;
    }
    private static void SameIdentity(MiceMessage message,byte[] id)
    {
        if(!CryptographicOperations.FixedTimeEquals(Identity(message),id))throw new IOException(I18n.Diagnostic("Miracast source identifier has been changed.", "68244a7fd752"));
    }
    private static byte[] SecurityToken(MiceMessage frame,byte[] id)
    {
        SameIdentity(frame,id);
        if(frame.Command!=3 || !frame.Fields.TryGetValue(4,out var token) || token.Length is <13 or >16000)
            throw new IOException(I18n.Diagnostic("Invalid Miracast DTLS negotiation.", "2c4672f3b43e"));
        return token;
    }
    private static byte[] PinHash(string pin,IPAddress source)
    {
        byte[] raw=Encoding.ASCII.GetBytes(pin);
        try
        {
            using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            hash.AppendData(raw);hash.AppendData(source.GetAddressBytes());return hash.GetHashAndReset();
        }
        finally{CryptographicOperations.ZeroMemory(raw);}
    }
    internal static async Task<MiceSession> Listen(LocalLink link,IPAddress source,int expectedPort,string name,
        bool discovery,Func<bool> allowed,CancellationToken owner,string security="none",Action<string,string?>? progress=null)
    {
        OfflineTestGuard.RequireLive("Miracast infrastructure reception");
        link.RequireAvailable();
        using var listener=link.NewSocket(SocketType.Stream,ProtocolType.Tcp);
        listener.ExclusiveAddressUse=true;listener.Bind(new IPEndPoint(link.Address,7250));listener.Listen(4);
        using var waiting=CancellationTokenSource.CreateLinkedTokenSource(owner);
        waiting.CancelAfter(TimeSpan.FromSeconds(security is "pin" or "auto"?155:90));
        string id=Guid.NewGuid().ToString("N");string host="mtdl-"+id[..12]+".local";
        string instance=name+"._display._tcp.local";
        Task advertisement=discovery?LocalServiceMdns.Advertise(link,"_display._tcp.local",instance,host,7250,
            ["container_id="+Guid.ParseExact(id,"N").ToString("D")],source,allowed,_=>{},waiting.Token):Task.CompletedTask;
        var guard=Watch(link,allowed,waiting);
        try
        {
            while(!waiting.IsCancellationRequested)
            {
                var accepted=await listener.AcceptAsync(waiting.Token).ConfigureAwait(false);
                if(accepted.RemoteEndPoint is not IPEndPoint peer || !link.IsPeer(peer.Address,source))
                {accepted.Dispose();continue;}
                var stream=new NetworkStream(accepted,ownsSocket:true);bool kept=false;MiceDtls? protection=null;
                try
                {
                    using var header=CancellationTokenSource.CreateLinkedTokenSource(waiting.Token);
                    header.CancelAfter(TimeSpan.FromSeconds(5));
                    var message=await Read(stream,header.Token).ConfigureAwait(false);
                    bool sessionRequest=message.Command==4,pinRequired=false,encrypt=false;
                    byte[]? selectedIdentity=null;
                    string? pin=null;
                    if(sessionRequest)
                    {
                        selectedIdentity=Identity(message);
                        if(!message.Fields.TryGetValue(5,out var options) || options.Length!=1 || (options[0]&~3)!=0 ||
                            (options[0]&2)!=0 && (options[0]&1)==0)throw new IOException(I18n.Diagnostic("Invalid Miracast security options.", "5c72732cb11d"));
                        encrypt=(options[0]&1)!=0;pinRequired=(options[0]&2)!=0;
                        if(encrypt && security=="none" || !encrypt && security is ("dtls" or "pin") ||
                            security=="pin" && !pinRequired)throw new IOException(I18n.Diagnostic("The Miracast source uses a different level of security.", "a43f9c5bd282"));
                        if(pinRequired)
                        {
                            pin=RandomNumberGenerator.GetInt32(100000000).ToString("D8",System.Globalization.CultureInfo.InvariantCulture);
                            progress?.Invoke("waiting-pin",pin);
                        }
                        using var next=CancellationTokenSource.CreateLinkedTokenSource(waiting.Token);next.CancelAfter(TimeSpan.FromSeconds(10));
                        message=await Read(stream,next.Token).ConfigureAwait(false);
                        SameIdentity(message,selectedIdentity);
                        if(encrypt && message.Command!=3)throw new IOException(I18n.Diagnostic("Miracast DTLS negotiation is missing.", "e1fbedd3f34f"));
                    }
                    if(message.Command==3)
                    {
                        if(security=="none" || security=="pin" && !pinRequired || sessionRequest && !encrypt)
                            throw new IOException(I18n.Diagnostic("The Miracast source uses a different level of security.", "a43f9c5bd282"));
                        selectedIdentity??=Identity(message);encrypt=true;
                        byte[] identity=selectedIdentity;
                        if(!pinRequired)progress?.Invoke("securing",null);
                        async Task<byte[]> ReceiveToken(CancellationToken token)
                        {
                            using var read=CancellationTokenSource.CreateLinkedTokenSource(waiting.Token,token);
                            return SecurityToken(await Read(stream,read.Token).ConfigureAwait(false),identity);
                        }
                        async Task SendToken(byte[] value,CancellationToken token)
                        {
                            using var write=CancellationTokenSource.CreateLinkedTokenSource(waiting.Token,token);
                            await Write(stream,3,new(){[4]=value,[3]=identity},write.Token).ConfigureAwait(false);
                        }
                        protection=await MiceDtls.Accept(SecurityToken(message,identity),ReceiveToken,SendToken,owner).ConfigureAwait(false);
                        var controlProtection=sessionRequest?protection:null;
                        if(pinRequired)
                        {
                            using var pinDeadline=CancellationTokenSource.CreateLinkedTokenSource(waiting.Token);
                            pinDeadline.CancelAfter(TimeSpan.FromSeconds(90));
                            var challenge=await Read(stream,pinDeadline.Token,protection).ConfigureAwait(false);
                            SameIdentity(challenge,identity);
                            byte[] hash=PinHash(pin!,source);
                            try
                            {
                                bool valid=challenge.Command==5 && challenge.Fields.TryGetValue(6,out var provided) && provided.Length==32;
                                bool pinAccepted=valid && CryptographicOperations.FixedTimeEquals(hash,challenge.Fields[6]);
                                await Write(stream,6,new(){[6]=pinAccepted?hash:new byte[32],[3]=identity,
                                    [7]=[pinAccepted?(byte)0:valid?(byte)1:(byte)2]},pinDeadline.Token,protection).ConfigureAwait(false);
                                if(!pinAccepted)throw new CryptographicException(I18n.Diagnostic("The Miracast PIN is not right.", "c54fcf9dd48e"));
                            }
                            finally{CryptographicOperations.ZeroMemory(hash);pin=null;progress?.Invoke("securing",null);}
                        }
                        using var ready=CancellationTokenSource.CreateLinkedTokenSource(waiting.Token);ready.CancelAfter(TimeSpan.FromSeconds(15));
                        message=await Read(stream,ready.Token,controlProtection).ConfigureAwait(false);
                        SameIdentity(message,identity);
                    }
                    if(security is ("dtls" or "pin") && protection==null)
                        throw new IOException(I18n.Diagnostic("The confirmed Miracast security level was not negotiated.", "f0f6660dd9e6"));
                    if(message.Command!=1 || !message.Fields.TryGetValue(0,out var friendly) || friendly.Length is <2 or >520 ||
                        friendly.Length%2!=0 || !message.Fields.TryGetValue(2,out var offeredPort) || offeredPort.Length!=2 ||
                        !message.Fields.TryGetValue(3,out var sourceIdentity) || sourceIdentity.Length!=16 ||
                        BinaryPrimitives.ReadUInt16BigEndian(offeredPort)!=expectedPort ||
                        message.Fields.ContainsKey(4) || message.Fields.ContainsKey(5))
                        throw new IOException(I18n.Diagnostic("The Miracast source offers a different session.", "1573d2e3de0d"));
                    if(!allowed() || !link.Available())throw new IOException(I18n.Diagnostic("Miracast reception has been revoked.", "1cdd36da1e75"));
                    var result=new MiceSession(stream,message,expectedPort,protection,sessionRequest && encrypt,pinRequired);
                    kept=true;return result;
                }
                finally{if(!kept){protection?.Dispose();stream.Dispose();}progress?.Invoke("ready",null);}
            }
            throw new OperationCanceledException(waiting.Token);
        }
        finally
        {
            await waiting.CancelAsync().ConfigureAwait(false);
            await Task.WhenAll(advertisement,guard).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }
    private static async Task Watch(LocalLink link,Func<bool> allowed,CancellationTokenSource waiting)
    {
        while(!waiting.IsCancellationRequested)
        {
            await Task.Delay(500,waiting.Token).ConfigureAwait(false);
            if(!allowed() || !link.Available()){await waiting.CancelAsync().ConfigureAwait(false);return;}
        }
    }
    // After SOURCE_READY, only the same source's stop message is expected.
    internal async Task WatchStop(CancellationToken token)
    {
        var message=await Read(control,token,encryptedControl?dtls:null).ConfigureAwait(false);
        if(message.Command!=2 || !message.Fields.TryGetValue(3,out var id) ||
            !id.AsSpan().SequenceEqual(sourceId))throw new IOException(I18n.Diagnostic("Invalid Miracast Infrastructure session change.", "b8dfc8839e34"));
        stopped=true;
    }
    internal async Task Stop(CancellationToken token)
    {
        if(stopped)return;
        stopped=true;
        await Write(control,2,new(){[0]=sourceName,[3]=sourceId},token,encryptedControl?dtls:null).ConfigureAwait(false);
    }
    internal byte[]? DecodeRtp(byte[] packet)=>dtls==null?packet:dtls.Decode(packet);
    internal byte[] EncodeRtp(byte[] packet)=>dtls==null?packet:dtls.Encode(packet);
    internal byte[] EncodeUibc(byte[] body)=>dtls==null?body:dtls.Encode(body);
    internal static async Task<MiceSession> Connect(LocalLink link,IPAddress sink,int port,string name,CancellationToken token,
        string security="none",Func<string,string,CancellationToken,Task<bool>>? approve=null,
        Func<CancellationToken,Task<string?>>? askPin=null,Action<string>? progress=null)
    {
        OfflineTestGuard.RequireLive("Miracast infrastructure transmitter");
        if(port is <1 or >65535||security is not ("none" or "dtls" or "pin")||security!="none"&&approve==null||
            security=="pin"&&askPin==null)throw new FormatException(I18n.Diagnostic("Check Miracast source port and security mode.", "cbc46d377e33"));
        byte[] id=Guid.NewGuid().ToByteArray(),friendly=Encoding.Unicode.GetBytes(name),rtsp=new byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(rtsp,(ushort)port);
        if(friendly.Length is <2 or >520)throw new FormatException(I18n.Diagnostic("Invalid name of the Miracast source.", "935451ef84fd"));
        var fields=new Dictionary<byte,byte[]>{{0,friendly},{2,rtsp},{3,id}};
        var control=await link.Connect(sink,7250,token).ConfigureAwait(false);
        MiceDtls? protection=null;
        try
        {
            if(security!="none")
            {
                progress?.Invoke("securing");
                // Session Request keeps all later control payloads under
                // the same negotiated DTLS keys as the media records.
                await Write(control,4,new(){[0]=friendly,[3]=id,[5]=[security=="pin"?(byte)3:(byte)1]},token).ConfigureAwait(false);
                async Task<byte[]> ReceiveToken(CancellationToken ct)=>SecurityToken(await Read(control,ct).ConfigureAwait(false),id);
                async Task SendToken(byte[] value,CancellationToken ct)=>
                    await Write(control,3,new(){[4]=value,[3]=id},ct).ConfigureAwait(false);
                protection=await MiceDtls.Connect(ReceiveToken,SendToken,approve!,token).ConfigureAwait(false);
                if(security=="pin")
                {
                    progress?.Invoke("waiting-pin");
                    using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);deadline.CancelAfter(TimeSpan.FromSeconds(90));
                    string? pin=await askPin!(deadline.Token).ConfigureAwait(false);
                    if(pin is not {Length:8}||!pin.All(char.IsAsciiDigit))throw new FormatException(I18n.Diagnostic("Enter the eight-digit Miracast PIN at the receiver.", "492a84b8abc1"));
                    byte[] hash=PinHash(pin,link.Address);
                    try
                    {
                        await Write(control,5,new(){[6]=hash,[3]=id},deadline.Token,protection).ConfigureAwait(false);
                        var response=await Read(control,deadline.Token,protection).ConfigureAwait(false);
                        SameIdentity(response,id);
                        if(response.Command!=6||!response.Fields.TryGetValue(7,out var result)||result is not [0]||
                            !response.Fields.TryGetValue(6,out var answer)||!CryptographicOperations.FixedTimeEquals(hash,answer))
                            throw new CryptographicException(I18n.Diagnostic("The Miracast receiver did not confirm the PIN.", "64c522cff181"));
                    }
                    finally{CryptographicOperations.ZeroMemory(hash);}
                }
            }
            await Write(control,1,fields,token,protection).ConfigureAwait(false);
            return new(control,new(1,fields),port,protection,protection!=null,security=="pin");
        }
        catch{protection?.Dispose();control.Dispose();throw;}
    }
    public void Dispose(){dtls?.Dispose();control.Dispose();}
}
