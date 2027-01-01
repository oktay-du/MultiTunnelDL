using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

internal sealed class AirPlayResponseException(int status):IOException($"{I18n.Diagnostic("AirPlay device reports HTTP", "deb3de747bb8")} {status}.")
{
    internal int Status{get;}=status;
}

internal sealed partial class AirPlayHapTransport:IDisposable
{
    private const int MaximumReply=256*1024;
    private readonly NetworkStream stream;
    private readonly Uri address;
    private readonly LocalTheaterBinding? binding;
    private readonly IPAddress peerAddress;
    private readonly byte[] raw=new byte[8192];
    private int rawOffset,rawCount;
    private byte[] decoded=[];
    private int decodedOffset;
    private ChaCha20Poly1305? writer,reader;
    private byte[]? eventWrite,eventRead,screenSecret,audioSecret;
    private bool screenKeyMix;
    private ulong writeCounter,readCounter;
    private int rtspSequence=1;
    private readonly string rtspIdentifier=Convert.ToHexString(RandomNumberGenerator.GetBytes(8));
    private readonly string activeRemote=RandomNumberGenerator.GetInt32(1,int.MaxValue).ToString(CultureInfo.InvariantCulture);
    private string? rtspSession;
    private bool disposed;
    internal bool SecureChannel=>reader!=null&&writer!=null&&!disposed;
    internal IPAddress LocalAddress{get;}
    internal IPAddress PeerAddress=>peerAddress;
    internal uint StreamConnectionId=>uint.Parse(activeRemote,CultureInfo.InvariantCulture);
    private AirPlayHapTransport(Uri address,NetworkStream stream,IPAddress local,IPAddress peer,LocalTheaterBinding? binding=null)
    {this.address=address;this.stream=stream;LocalAddress=local;peerAddress=peer;this.binding=binding;}

    internal static async Task<AirPlayHapTransport> Connect(Uri address,CancellationToken token,IPAddress? localAddress=null,LocalTheaterBinding? binding=null)
    {
        OfflineTestGuard.RequireLive("Manually selected AirPlay receiver");
        address=AirPlayRenderer.Address(address.AbsoluteUri);
        var endpoint=new IPEndPoint(IPAddress.Parse(address.IdnHost),address.Port);
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        if(binding!=null)
        {
            var link=LocalTheaterTransport.Link(address,binding)!;
            if(localAddress!=null&&!localAddress.Equals(link.Address))
                throw new FormatException(I18n.Diagnostic("The AirPlay connection uses a different adapter than the saved one.", "92de1f635995"));
            IPAddress remote=link.Peer(endpoint.Address.ToString());
            var network=await link.Connect(remote,endpoint.Port,timeout.Token).ConfigureAwait(false);
            return new(address,network,link.Address,remote,binding);
        }
        if(endpoint.Address.IsIPv6LinkLocal)throw new FormatException(I18n.Diagnostic("For AirPlay via IPv6 select the saved local adapter.", "2eb030a5788a"));
        OfflineTestGuard.RequireLive();
        var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        try
        {
            if(localAddress!=null)
            {
                if(!TunerConfig.PrivateAddress(localAddress) || endpoint.Address.Equals(localAddress))
                    throw new FormatException(I18n.Diagnostic("Invalid AirPlay home net adapter.", "e987af14118f"));
                LocalSendProtocol.BindPrivateSocket(socket,localAddress);
            }
            await socket.ConnectAsync(endpoint,timeout.Token).ConfigureAwait(false);
            var local=((IPEndPoint)socket.LocalEndPoint!).Address;
            if(!TunerConfig.PrivateAddress(local) || localAddress!=null && !local.Equals(localAddress))
                throw new IOException(I18n.Diagnostic("AirPlay does not use a suitable private adapter.", "79fc5a12657d"));
            return new(address,new NetworkStream(socket,true),local,endpoint.Address);
        }
        catch{socket.Dispose();throw;}
    }

    internal void Secure(byte[] output,byte[] input)
    {
        if(writer!=null || reader!=null)throw new InvalidOperationException(I18n.Diagnostic("AirPlay connection already encrypted.", "b194051a951c"));
        writer=new(output);reader=new(input);
    }
    internal void SetEventKeys(byte[] output,byte[] input)
    {
        eventWrite=output.ToArray();eventRead=input.ToArray();
    }
    internal void SetAudioSecret(byte[] shared)
    {
        if(!SecureChannel||shared.Length!=32||audioSecret!=null)throw new CryptographicException(I18n.Diagnostic("Invalid AirPlay audio key.", "f32bb92b4968"));
        audioSecret=shared.ToArray();
    }
    internal byte[] TakeAudioSecret()
    {
        if(!SecureChannel||audioSecret==null)throw new CryptographicException(I18n.Diagnostic("AirPlay audio keys were not negotiated.", "fba6c3adf3d7"));
        byte[] key=audioSecret;audioSecret=null;return key;
    }
    internal void SetScreenSecret(byte[] secret,bool mix)
    {
        if(!SecureChannel||secret.Length!=32||screenSecret!=null)throw new CryptographicException(I18n.Diagnostic("Invalid AirPlay screen key.", "bc74584a054a"));
        screenSecret=secret.ToArray();screenKeyMix=mix;
    }
    internal byte[] ScreenEncryptionKey(ulong id)
    {
        if(screenSecret==null)throw new CryptographicException(I18n.Diagnostic("The AirPlay screen key was not negotiated.", "5b5c3c04d7d1"));
        return AirPlayHapCrypto.Derive(screenSecret,"DataStream-Salt"+id.ToString(CultureInfo.InvariantCulture),
            "DataStream-Output-Encryption-Key");
    }
    internal byte[] FairPlayMediaKey(byte[] key)
    {
        if(!screenKeyMix)return key.ToArray();
        if(screenSecret==null)throw new CryptographicException(I18n.Diagnostic("The AirPlay key mix was not negotiated.", "43d5eb8449d8"));
        using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA512);
        digest.AppendData(key);digest.AppendData(screenSecret);
        var hash=digest.GetHashAndReset();
        try{return hash[..16];}finally{CryptographicOperations.ZeroMemory(hash);}
    }
    internal async Task<AirPlayHapTransport> EventChannel(int port,CancellationToken token)
    {
        if(eventWrite==null || eventRead==null || port is <1 or >65535)
            throw new IOException(I18n.Diagnostic("Invalid AirPlay Event Channel.", "ce17181d87da"));
        var target=new UriBuilder(address){Port=port}.Uri;
        var channel=await Connect(target,token,LocalAddress,binding).ConfigureAwait(false);
        try{channel.Secure(eventWrite,eventRead);return channel;}
        catch{channel.Dispose();throw;}
    }
    internal async Task<AirPlayHapTransport> DataChannel(int port,ulong seed,byte[] shared,CancellationToken token)
    {
        if(!SecureChannel||port is <1 or >65535||shared.Length!=32)throw new IOException(I18n.Diagnostic("Invalid AirPlay data channel.", "92dee03926d3"));
        string salt="DataStream-Salt"+seed.ToString(CultureInfo.InvariantCulture);
        byte[] output=AirPlayHapCrypto.Derive(shared,salt,"DataStream-Output-Encryption-Key");
        byte[] input=AirPlayHapCrypto.Derive(shared,salt,"DataStream-Input-Encryption-Key");
        AirPlayHapTransport? channel=null;
        try
        {
            channel=await Connect(new UriBuilder(address){Port=port}.Uri,token,LocalAddress,binding).ConfigureAwait(false);
            channel.Secure(output,input);
            var result=channel;channel=null;return result;
        }
        finally
        {
            channel?.Dispose();CryptographicOperations.ZeroMemory(output);CryptographicOperations.ZeroMemory(input);
        }
    }
    // AirPlay type 130 uses a 32-byte network-order frame inside HAP.
    internal async Task<byte[]> ReadDataFrame(CancellationToken token)
    {
        if(!SecureChannel)throw new IOException(I18n.Diagnostic("AirPlay data channel is not encrypted.", "3643a9000f48"));
        byte[] header=new byte[32];await Exactly(header,token).ConfigureAwait(false);
        uint size=BinaryPrimitives.ReadUInt32BigEndian(header);
        if(size<32||size>MaximumReply)throw new IOException(I18n.Diagnostic("Invalid AirPlay data frame length.", "fdb552973bbc"));
        byte[] frame=new byte[(int)size];header.CopyTo(frame,0);
        await Exactly(frame.AsMemory(32),token).ConfigureAwait(false);return frame;
    }
    internal async Task WriteDataFrame(byte[] frame,CancellationToken token)
    {
        if(!SecureChannel||frame.Length<32||frame.Length>MaximumReply||
            BinaryPrimitives.ReadUInt32BigEndian(frame)!=frame.Length)throw new IOException(I18n.Diagnostic("Invalid AirPlay data frame.", "7926d530588d"));
        await Write(frame,token).ConfigureAwait(false);await stream.FlushAsync(token).ConfigureAwait(false);
    }
    private static byte[] Nonce(ulong counter)
    {
        var nonce=new byte[12];BinaryPrimitives.WriteUInt64LittleEndian(nonce.AsSpan(4),counter);return nonce;
    }
    private async Task Write(ReadOnlyMemory<byte> bytes,CancellationToken token)
    {
        if(writer==null){await stream.WriteAsync(bytes,token).ConfigureAwait(false);return;}
        while(bytes.Length>0)
        {
            if(writeCounter==ulong.MaxValue)throw new IOException(I18n.Diagnostic("AirPlay session expired.", "31d433f84dbb"));
            int count=Math.Min(1024,bytes.Length);
            var frame=new byte[2+count+16];
            BinaryPrimitives.WriteUInt16LittleEndian(frame,(ushort)count);
            writer.Encrypt(Nonce(writeCounter++),bytes.Span[..count],frame.AsSpan(2,count),frame.AsSpan(count+2),frame.AsSpan(0,2));
            await stream.WriteAsync(frame,token).ConfigureAwait(false);
            bytes=bytes[count..];
        }
    }
    private async Task<int> RawRead(Memory<byte> destination,CancellationToken token)
    {
        if(rawOffset==rawCount)
        {
            rawCount=await stream.ReadAsync(raw,token).ConfigureAwait(false);rawOffset=0;
            if(rawCount==0)return 0;
        }
        int count=Math.Min(destination.Length,rawCount-rawOffset);
        raw.AsMemory(rawOffset,count).CopyTo(destination);rawOffset+=count;return count;
    }
    private async Task RawExact(Memory<byte> destination,CancellationToken token)
    {
        while(destination.Length>0)
        {
            int count=await RawRead(destination,token).ConfigureAwait(false);
            if(count==0)throw new EndOfStreamException(I18n.Diagnostic("AirPlay connection has been terminated.", "a5d3e7a14a22"));
            destination=destination[count..];
        }
    }
    private async Task<int> Read(Memory<byte> destination,CancellationToken token)
    {
        if(reader==null)return await RawRead(destination,token).ConfigureAwait(false);
        if(decodedOffset==decoded.Length)
        {
            if(readCounter==ulong.MaxValue)throw new IOException(I18n.Diagnostic("AirPlay session expired.", "31d433f84dbb"));
            var header=new byte[2];await RawExact(header,token).ConfigureAwait(false);
            int size=BinaryPrimitives.ReadUInt16LittleEndian(header);
            if(size is <1 or >1024)throw new IOException(I18n.Diagnostic("Invalid encrypted AirPlay data block.", "46f4c2ba00c1"));
            var ciphertext=new byte[size+16];await RawExact(ciphertext,token).ConfigureAwait(false);
            CryptographicOperations.ZeroMemory(decoded);decoded=new byte[size];decodedOffset=0;
            reader.Decrypt(Nonce(readCounter++),ciphertext.AsSpan(0,size),ciphertext.AsSpan(size),decoded,header);
        }
        int count=Math.Min(destination.Length,decoded.Length-decodedOffset);
        decoded.AsMemory(decodedOffset,count).CopyTo(destination);decodedOffset+=count;return count;
    }
    private async Task Exactly(Memory<byte> destination,CancellationToken token)
    {
        while(destination.Length>0)
        {
            int count=await Read(destination,token).ConfigureAwait(false);
            if(count==0)throw new EndOfStreamException(I18n.Diagnostic("Incomplete AirPlay response.", "a9a1d7710dbd"));
            destination=destination[count..];
        }
    }
    private readonly byte[] one=new byte[1];
    private async Task<string> Line(CancellationToken token)
    {
        using var line=new MemoryStream();
        while(line.Length<8192)
        {
            await Exactly(one,token).ConfigureAwait(false);
            if(one[0]==13)
            {
                await Exactly(one,token).ConfigureAwait(false);
                if(one[0]!=10)throw new IOException(I18n.Diagnostic("Invalid AirPlay response format.", "850f178ed2c2"));
                return Encoding.ASCII.GetString(line.ToArray());
            }
            if(one[0]<32 && one[0]!=9 || one[0]>126)throw new IOException(I18n.Diagnostic("Invalid AirPlay response format.", "850f178ed2c2"));
            line.WriteByte(one[0]);
        }
        throw new IOException(I18n.Diagnostic("AirPlay answer head is too big.", "7e9197716c1d"));
    }
    private async Task<Dictionary<string,string>> Headers(CancellationToken token)
    {
        var result=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        int total=0;
        while(result.Count<100)
        {
            string line=await Line(token).ConfigureAwait(false);
            if(line.Length==0)return result;
            total+=line.Length;
            int colon=line.IndexOf(':');
            if(colon<1 || total>32768 || !result.TryAdd(line[..colon].Trim(),line[(colon+1)..].Trim()))
                throw new IOException(I18n.Diagnostic("Invalid AirPlay answer head.", "e0abff60fe95"));
        }
        throw new IOException(I18n.Diagnostic("AirPlay answer head is too big.", "7e9197716c1d"));
    }
    private async Task<byte[]> ReplyBody(Dictionary<string,string> headers,CancellationToken token,int maximum=MaximumReply)
    {
        if(headers.TryGetValue("Transfer-Encoding",out var encoding))
        {
            if(!encoding.Equals("chunked",StringComparison.OrdinalIgnoreCase) || headers.ContainsKey("Content-Length"))
                throw new IOException(I18n.Diagnostic("Invalid AirPlay response length.", "996cfb1539bc"));
            using var buffer=new MemoryStream();
            for(int chunks=0;chunks<8192;chunks++)
            {
                string line=await Line(token).ConfigureAwait(false);
                string value=line.Split(';',2)[0];
                if(!int.TryParse(value,NumberStyles.AllowHexSpecifier,CultureInfo.InvariantCulture,out int size) ||
                    size<0 || size>maximum-buffer.Length)throw new IOException(I18n.Diagnostic("AirPlay response is too big.", "2a211482e931"));
                if(size==0){await Headers(token).ConfigureAwait(false);return buffer.ToArray();}
                var part=new byte[size];await Exactly(part,token).ConfigureAwait(false);buffer.Write(part);
                if(await Line(token).ConfigureAwait(false)!="")throw new IOException(I18n.Diagnostic("Invalid AirPlay data block.", "f8f9c3e1a86c"));
            }
            throw new IOException(I18n.Diagnostic("Too many AirPlay data blocks.", "ea8e986263d6"));
        }
        if(!headers.TryGetValue("Content-Length",out string? length))return [];
        if(!int.TryParse(length,NumberStyles.None,CultureInfo.InvariantCulture,out int count) || count<0 || count>maximum)
            throw new IOException(I18n.Diagnostic("AirPlay response is too big.", "2a211482e931"));
        var body=new byte[count];await Exactly(body,token).ConfigureAwait(false);return body;
    }

    internal static AirPlayHapTransport Accept(NetworkStream stream,LocalLink link,IPAddress peer,int port)
    {
        if(!link.IsPeer(peer) || port is <1 or >65535)throw new IOException(I18n.Diagnostic("AirPlay object is invalid.", "c20a1d9af6a6"));
        var address=new UriBuilder("http",new IPAddress(peer.GetAddressBytes()).ToString(),port).Uri;
        return new(address,stream,link.Address,link.Peer(peer.ToString()),new(link.View.Address,link.View.Id));
    }
    internal sealed record Incoming(string Method,string Target,string Version,Dictionary<string,string> Headers,byte[] Body)
    {
        internal string Header(string name)=>Headers.GetValueOrDefault(name)??"";
    }
    internal async Task<Incoming> ReadRequest(CancellationToken token)
    {
        string start=await Line(token).ConfigureAwait(false);
        var parts=start.Split(' ',3,StringSplitOptions.RemoveEmptyEntries);
        if(parts.Length!=3 || parts[0].Length is <1 or >32 || !parts[0].All(c=>char.IsAsciiLetterUpper(c) || c=='_') ||
            parts[1].Length is <1 or >4096 || parts[2] is not ("RTSP/1.0" or "HTTP/1.1" or "HTTP/1.0"))
            throw new IOException(I18n.Diagnostic("Invalid AirPlay Receive request.", "725561dd9ddc"));
        var headers=await Headers(token).ConfigureAwait(false);
        string target=parts[1];
        int maximum=parts[0]=="PUT" && target=="/photo"?16*1024*1024:
            parts[0]=="SET_PARAMETER" && headers.TryGetValue("Content-Type",out var type) && type.StartsWith("image/",StringComparison.OrdinalIgnoreCase)?
                8*1024*1024:MaximumReply;
        if(parts[2]=="RTSP/1.0" && (!headers.TryGetValue("CSeq",out var cseq) ||
            !int.TryParse(cseq,NumberStyles.None,CultureInfo.InvariantCulture,out int seq) || seq<0))
            throw new IOException(I18n.Diagnostic("AirPlay RTSP sequence is missing.", "a0800d303cfa"));
        return new(parts[0],target,parts[2],headers,await ReplyBody(headers,token,maximum).ConfigureAwait(false));
    }
    internal async Task Respond(Incoming request,int code,CancellationToken token,byte[]? body=null,
        string contentType="application/octet-stream",Dictionary<string,string>? extra=null)
    {
        body??=[];
        string reason=code switch{200=>"OK",400=>"Bad Request",401=>"Unauthorized",403=>"Forbidden",404=>"Not Found",
            405=>"Method Not Allowed",415=>"Unsupported Media Type",453=>"Not Enough Bandwidth",455=>"Method Not Valid in This State",
            461=>"Unsupported Transport",470=>"Connection Authorization Required",501=>"Not Implemented",503=>"Service Unavailable",_=>"Error"};
        var header=new StringBuilder(request.Version).Append(' ').Append(code).Append(' ').Append(reason).Append("\r\n");
        if(request.Version=="RTSP/1.0")header.Append("CSeq: ").Append(request.Header("CSeq")).Append("\r\n");
        header.Append("Server: AirTunes/320.20\r\nContent-Length: ").Append(body.Length).Append("\r\n");
        if(body.Length>0)header.Append("Content-Type: ").Append(contentType).Append("\r\n");
        foreach(var field in extra??new Dictionary<string,string>())
        {
            if(field.Key.Any(char.IsControl) || field.Value.Any(char.IsControl))throw new IOException(I18n.Diagnostic("Invalid AirPlay response field.", "131b693e816e"));
            header.Append(field.Key).Append(": ").Append(field.Value).Append("\r\n");
        }
        header.Append("\r\n");
        await Write(Encoding.ASCII.GetBytes(header.ToString()),token).ConfigureAwait(false);
        if(body.Length>0)await Write(body,token).ConfigureAwait(false);
        await stream.FlushAsync(token).ConfigureAwait(false);
    }

    internal Task<byte[]> Request(string method,string path,string session,CancellationToken token,byte[]? body=null,
        string contentType="application/octet-stream",bool pairing=false,bool allowUnavailable=false,
        string? transition=null,bool videoV2=false,int pairingVersion=3,bool pairMix=false)=>Exchange(method,path,session,token,body,contentType,pairing,allowUnavailable,transition,false,videoV2,pairingVersion:pairingVersion,pairMix:pairMix);

    private string RtspTarget=>"rtsp://"+(LocalAddress.IsIPv6LinkLocal?"["+new IPAddress(LocalAddress.GetAddressBytes())+"]":LocalAddress.ToString())+"/"+activeRemote;
    internal Task<byte[]> Rtsp(string method,string? path,string session,CancellationToken token,byte[]? body=null,
        bool allowUnavailable=false,(ushort Sequence,uint Timestamp)? start=null,string contentType="application/x-apple-binary-plist")=>
        Exchange(method,path??RtspTarget,session,token,body,contentType,
            false,allowUnavailable,null,true,true,start);

    private string ReceiverRtspPrefix=>"rtsp://"+(PeerAddress.AddressFamily==AddressFamily.InterNetworkV6?
        "["+new IPAddress(PeerAddress.GetAddressBytes())+"]":PeerAddress.ToString())+":"+address.Port.ToString(CultureInfo.InvariantCulture)+"/";
    private bool ReceiverRtspTarget(string path)=>path.StartsWith(ReceiverRtspPrefix,StringComparison.Ordinal)&&
        ulong.TryParse(path.AsSpan(ReceiverRtspPrefix.Length),NumberStyles.None,CultureInfo.InvariantCulture,out ulong id)&&id>0;
    internal Task<byte[]> RtspReceiver(string method,ulong connection,string session,CancellationToken token,byte[]? body=null,
        (ushort Sequence,uint Timestamp)? start=null)=>
        Exchange(method,ReceiverRtspPrefix+connection.ToString(CultureInfo.InvariantCulture),session,token,body,
            "application/x-apple-binary-plist",false,false,null,true,true,start);

    internal Task<byte[]> FairPlay(byte[] body,string session,CancellationToken token)
    {
        if(!SecureChannel||body.Length is not (16 or 164))throw new FormatException(I18n.Diagnostic("FairPlay requires an encrypted AirPlay control channel.", "65d55cfa760b"));
        return Exchange("POST","/fp-setup",session,token,body,"application/octet-stream",
            false,false,null,true,true,fairPlay:true);
    }

    private async Task<byte[]> Exchange(string method,string path,string session,CancellationToken token,byte[]? body,
        string contentType,bool pairing,bool allowUnavailable,string? transition,bool rtsp,bool videoV2,
        (ushort Sequence,uint Timestamp)? start=null,int pairingVersion=3,bool fairPlay=false,bool pairMix=false)
    {
        if(disposed)throw new ObjectDisposedException(nameof(AirPlayHapTransport));
        if(method is not ("GET" or "POST" or "PUT" or "SETUP" or "RECORD" or "TEARDOWN" or "FLUSH" or "SET_PARAMETER" or "SETPEERS" or "SETPEERSX" or "SETRATEANCHORTIME" or "FLUSHBUFFERED") ||
            method=="SET_PARAMETER"&&(!rtsp||contentType is not ("text/parameters" or "application/x-dmap-tagged" or "image/jpeg" or "image/png")) ||
            method is ("SETPEERS" or "SETPEERSX" or "SETRATEANCHORTIME" or "FLUSHBUFFERED")&&(!rtsp||!SecureChannel||contentType!="application/x-apple-binary-plist"||body is not {Length:>0})||
            !(path.StartsWith('/') || rtsp && (path==RtspTarget||ReceiverRtspTarget(path))) || path.StartsWith("//") ||
            path.Any(c=>char.IsControl(c) || c==' ') || !Guid.TryParse(session,out _) ||
            contentType.Any(char.IsControl) || transition?.Any(char.IsControl)==true ||
            pairingVersion is not (3 or 4)||start.HasValue && (!rtsp || method is not ("RECORD" or "FLUSH" or "SET_PARAMETER") || method=="SET_PARAMETER"&&contentType=="text/parameters"))
            throw new FormatException(I18n.Diagnostic("Invalid AirPlay request.", "abc8356a6c19"));
        if(body?.Length>32*1024*1024)throw new FormatException(I18n.Diagnostic("The AirPlay file is too large.", "7d0c471b87f6"));
        int sequence=rtsp?rtspSequence++:0;
        var headers=new StringBuilder().Append(method).Append(' ').Append(path).Append(rtsp?" RTSP/1.0\r\nHost: ":" HTTP/1.1\r\nHost: ")
            .Append(address.Authority).Append("\r\nUser-Agent: AirPlay/320.20\r\nConnection: keep-alive\r\nX-Apple-Session-ID: ")
            .Append(session).Append("\r\n");
        if(pairMix&&pairing&&path=="/pair-verify")headers.Append("X-Apple-PD: 1\r\n");
        if(fairPlay)headers.Append("X-Apple-ET: 32\r\n");
        if(pairing)headers.Append("X-Apple-HKP: ").Append(pairingVersion).Append("\r\n");
        if(videoV2)headers.Append("X-Apple-ProtocolVersion: 1\r\nX-Apple-Stream-ID: 1\r\n");
        if(rtsp)
        {
            headers.Append("CSeq: ").Append(sequence.ToString(CultureInfo.InvariantCulture)).Append("\r\nDACP-ID: ").Append(rtspIdentifier)
                .Append("\r\nActive-Remote: ").Append(activeRemote).Append("\r\nClient-Instance: ").Append(rtspIdentifier).Append("\r\n");
            if(rtspSession!=null)headers.Append("Session: ").Append(rtspSession).Append("\r\n");
            if(start is {} mediaStart)headers.Append("Range: npt=0-\r\nRTP-Info: seq=")
                .Append(mediaStart.Sequence.ToString(CultureInfo.InvariantCulture)).Append(";rtptime=")
                .Append(mediaStart.Timestamp.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
        }
        if(transition!=null)headers.Append("X-Apple-Transition: ").Append(transition).Append("\r\n");
        if(body!=null || method!="GET")
            headers.Append("Content-Type: ").Append(contentType).Append("\r\nContent-Length: ")
                .Append((body?.Length??0).ToString(CultureInfo.InvariantCulture)).Append("\r\n");
        headers.Append("\r\n");
        await Write(Encoding.ASCII.GetBytes(headers.ToString()),token).ConfigureAwait(false);
        if(body is {Length:>0})await Write(body,token).ConfigureAwait(false);
        await stream.FlushAsync(token).ConfigureAwait(false);
        for(int count=0;count<4;count++)
        {
            string status=await Line(token).ConfigureAwait(false);
            var parts=status.Split(' ',3,StringSplitOptions.RemoveEmptyEntries);
            if(parts.Length<2 || (rtsp?parts[0]!="RTSP/1.0":parts[0] is not ("HTTP/1.0" or "HTTP/1.1")) ||
                !int.TryParse(parts[1],NumberStyles.None,CultureInfo.InvariantCulture,out int code))
                throw new IOException(I18n.Diagnostic("Invalid AirPlay HTTP response.", "91a89d5b9fb1"));
            var responseHeaders=await Headers(token).ConfigureAwait(false);
            if(code>=100 && code<200)continue;
            if(rtsp && (!responseHeaders.TryGetValue("CSeq",out var returnedSequence) ||
                returnedSequence!=sequence.ToString(CultureInfo.InvariantCulture)))
                throw new IOException(I18n.Diagnostic("The AirPlay RTSP response is part of another request.", "0901a53ba607"));
            if(rtsp && responseHeaders.TryGetValue("Session",out var returnedSession))
            {
                string value=returnedSession.Split(';',2)[0].Trim();
                if(value.Length is <1 or >128 || !value.All(c=>char.IsAsciiLetterOrDigit(c) || c is '-' or '_') ||
                    rtspSession!=null && rtspSession!=value)throw new IOException(I18n.Diagnostic("Invalid AirPlay RTSP session.", "4b4b5f18effe"));
                rtspSession=value;
            }
            var responseBody=await ReplyBody(responseHeaders,token).ConfigureAwait(false);
            if(code is 401 or 403)throw new IOException(I18n.Diagnostic("The AirPlay device requires a valid coupling.", "3b51be6e7c31"));
            if(allowUnavailable && code is 404 or 501)return [];
            if(code<200 || code>=300)throw new AirPlayResponseException(code);
            return responseBody;
        }
        throw new IOException(I18n.Diagnostic("Too many AirPlay interim responses.", "6c79f6f47a00"));
    }
    internal async Task ReadEvents(CancellationToken token,Action<byte[]>? mediaCommand=null)
    {
        if(reader==null || writer==null)throw new InvalidOperationException(I18n.Diagnostic("AirPlay Event Channel is unencrypted.", "f01957602f47"));
        while(!token.IsCancellationRequested)
        {
            string line=await Line(token).ConfigureAwait(false);
            var request=line.Split(' ',3,StringSplitOptions.RemoveEmptyEntries);
            if(request.Length!=3 || request[2] is not ("HTTP/1.1" or "RTSP/1.0"))
                throw new IOException(I18n.Diagnostic("Invalid AirPlay event.", "97b733facc83"));
            var headers=await Headers(token).ConfigureAwait(false);
            byte[] body=await ReplyBody(headers,token).ConfigureAwait(false);
            string sequence=headers.TryGetValue("CSeq",out var value) &&
                int.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out int number)?
                "CSeq: "+number.ToString(CultureInfo.InvariantCulture)+"\r\n":"";
            await Write(Encoding.ASCII.GetBytes(request[2]+" 200 OK\r\nContent-Length: 0\r\nAudio-Latency: 0\r\n"+sequence+"\r\n"),token)
                .ConfigureAwait(false);
            if(mediaCommand!=null&&request[0]=="POST"&&body.AsSpan().StartsWith("bplist00"u8))mediaCommand(body);
        }
    }
    public void Dispose()
    {
        if(disposed)return;disposed=true;
        stream.Dispose();writer?.Dispose();reader?.Dispose();
        if(eventWrite!=null)CryptographicOperations.ZeroMemory(eventWrite);
        if(eventRead!=null)CryptographicOperations.ZeroMemory(eventRead);
        if(screenSecret!=null)CryptographicOperations.ZeroMemory(screenSecret);
        if(audioSecret!=null)CryptographicOperations.ZeroMemory(audioSecret);
        CryptographicOperations.ZeroMemory(raw);CryptographicOperations.ZeroMemory(decoded);
    }
}
