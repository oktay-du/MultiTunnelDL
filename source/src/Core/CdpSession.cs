using System.Buffers.Binary;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace MultiTunnelDL.Core;

internal sealed record CdpIdentity(string Certificate,string DeviceId)
{
    public override string ToString()=>"Local Nearby Sharing Identity";
    internal static CdpIdentity Create()
    {
        using var key=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request=new CertificateRequest("CN=MultiTunnelDL Nearby Sharing",key,HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature,true));
        using var certificate=request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1),DateTimeOffset.UtcNow.AddYears(5));
        byte[] pfx=certificate.Export(X509ContentType.Pkcs12);
        try{return new(Convert.ToBase64String(pfx),Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));}
        finally{CryptographicOperations.ZeroMemory(pfx);}
    }
    internal X509Certificate2 Open()
    {
        byte[] bytes=Convert.FromBase64String(Certificate);
        try{return X509CertificateLoader.LoadPkcs12(bytes,null,X509KeyStorageFlags.EphemeralKeySet);}
        finally{CryptographicOperations.ZeroMemory(bytes);}
    }
}

internal sealed class CdpSession:IDisposable
{
    private static readonly byte[] Prepend=Convert.FromHexString("D637F1AAE2F0418C"),Append=Convert.FromHexString("A8F81A574E228AB7");
    private Stream stream;
    private readonly bool host;
    private readonly CdpIdentity identity;
    private readonly string name,address;
    private readonly int port;
    private readonly Func<bool> allowed;
    private readonly NearbyLanRoute? upgrade;
    private readonly LocalLink? initialLink;
    private NearbyLanRoute? activeUpgrade;
    private bool channelOpen,upgradeAttempted;
    private string transport;
    private long lastRouteCheck;
    private readonly uint self=(uint)RandomNumberGenerator.GetInt32(1,int.MaxValue);
    private readonly ulong nonce=BinaryPrimitives.ReadUInt64BigEndian(RandomNumberGenerator.GetBytes(8));
    private readonly string correlation=Convert.ToBase64String(RandomNumberGenerator.GetBytes(12));
    private uint remote,sequence,remoteSequence;
    private ulong requestId,remoteNonce;
    private CdpCipher? cipher;
    private string? remoteCert,remoteUserCert;
    private bool ready;
    internal string Fingerprint=>remoteCert??throw new InvalidOperationException(I18n.Diagnostic("CDP counterpart not authenticated.", "08fbfde5f800"));
    internal string? UserFingerprint=>remoteUserCert;
    internal string? PeerName{get;private set;}
    internal string Transport=>transport;
    internal NearbyRecoveryPathView? ActivePath{get;private set;}
    internal ulong WireId=>host?((ulong)self<<32)|remote|CdpWire.HostFlag:((ulong)remote<<32)|self;
    private ulong ExpectedId=>WireId^CdpWire.HostFlag;
    private CdpSession(Stream stream,bool host,CdpIdentity identity,string name,string address,int port,Func<bool> allowed,
        NearbyLanRoute? upgrade,bool bluetooth,LocalLink? initialLink)
    {
        this.stream=stream;this.host=host;this.identity=identity;this.name=name;this.address=address;this.port=port;this.allowed=allowed;
        this.upgrade=upgrade;this.initialLink=initialLink;transport=bluetooth?"Bluetooth":"WLAN";
    }
    internal static async Task<CdpSession> Open(Stream stream,bool host,CdpIdentity identity,string name,string address,int port,
        Func<bool> allowed,CancellationToken token,NearbyLanRoute? upgrade=null,bool bluetooth=false,LocalLink? initialLink=null)
    {
        var result=new CdpSession(stream,host,identity,name,address,port,allowed,upgrade,bluetooth,initialLink);
        try
        {
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);deadline.CancelAfter(TimeSpan.FromSeconds(30));
            if(host)await result.ServerHandshake(deadline.Token).ConfigureAwait(false);
            else await result.ClientHandshake(deadline.Token).ConfigureAwait(false);
            result.ready=true;return result;
        }
        catch{result.Dispose();throw;}
    }
    private void Permit(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();if(!allowed())throw new IOException(I18n.Diagnostic("Nearby sharing release has been revoked.", "b6f97fd58213"));
        long now=Environment.TickCount64;
        var selected=activeUpgrade?.Link??initialLink;
        if(selected!=null && now>=lastRouteCheck)
        {
            if(!selected.Available())throw new CdpConnectionLostException(new IOException(I18n.Diagnostic("Confirmed network adapter not available.", "37f8caf8fbcc")));
            lastRouteCheck=now+750;
        }
    }
    private static Dictionary<byte,byte[]> Capabilities()=>new()
    {
        [0x81]=CdpWire.U32(0x70000003),[0x82]=CdpWire.U64(0x14),[0x83]=CdpWire.U64(6)
    };
    private async Task Send(byte type,byte[] data,CancellationToken token,ulong channel=0,ulong request=0,Dictionary<byte,byte[]>? fields=null,
        Stream? destination=null)
    {
        Permit(token);
        if(data.Length>CdpWire.MaximumMessage)throw CdpWire.Invalid();
        uint number=type==CdpWire.Connect?0:checked(++sequence);
        if(type==CdpWire.Session)
        {
            fields??=new();
            fields.Add(2,Encoding.ASCII.GetBytes(correlation+"."+number.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }
        ushort count=(ushort)Math.Max(1,(data.Length+CdpWire.FragmentBytes-1)/CdpWire.FragmentBytes);
        for(ushort index=0;index<count;index++)
        {
            Permit(token);int offset=index*CdpWire.FragmentBytes,length=Math.Min(CdpWire.FragmentBytes,data.Length-offset);
            var header=new CdpWire.Header(type,0,number,request,index,count,WireId,channel,fields??new());
            byte[] packet=cipher==null?CdpWire.Plain(header,data.AsSpan(offset,length).ToArray()):cipher.Protect(header,data.AsSpan(offset,length));
            await (destination??stream).WriteAsync(packet,token).ConfigureAwait(false);
        }
        await (destination??stream).FlushAsync(token).ConfigureAwait(false);
    }
    private async Task<CdpWire.Frame> ReceiveFragment(CancellationToken token)
    {
        Permit(token);byte[] bytes=await CdpWire.Read(stream,token).ConfigureAwait(false);
        Permit(token);return cipher==null?CdpWire.DecodePlain(bytes):cipher.Unprotect(bytes);
    }
    private async Task<CdpWire.Frame> Receive(CancellationToken token,bool initial=false)
    {
        var frame=await ReceiveFragment(token).ConfigureAwait(false);var header=frame.Header;
        if(header.Part!=0 || header.Type==CdpWire.Discovery || !initial && header.SessionId!=ExpectedId)throw CdpWire.Invalid();
        if(initial && (header.Type!=CdpWire.Connect || header.Channel!=0 || header.Parts!=1))throw CdpWire.Invalid();
        if(header.Type!=CdpWire.Connect)
        {
            if(!ready || header.Sequence<=remoteSequence)throw CdpWire.Invalid();
            remoteSequence=header.Sequence;
        }
        if(header.Parts>1)
        {
            using var joined=new MemoryStream();joined.Write(frame.Payload);
            for(int index=1;index<header.Parts;index++)
            {
                var following=await ReceiveFragment(token).ConfigureAwait(false);
                var next=following.Header;
                if(next.Part!=index || next.Parts!=header.Parts || next.Sequence!=header.Sequence || next.SessionId!=header.SessionId ||
                    next.Request!=header.Request || next.Channel!=header.Channel || next.Type!=header.Type || next.Flags!=header.Flags ||
                    joined.Length+following.Payload.Length>CdpWire.MaximumMessage)throw CdpWire.Invalid();
                joined.Write(following.Payload);
            }
            frame=frame with{Payload=joined.ToArray()};
        }
        if((header.Flags&1)!=0)
        {
            if(cipher==null || header.Type==CdpWire.Ack)throw CdpWire.Invalid();
            var ack=new CdpWire.Writer();ack.U32(header.Sequence);ack.U16(0);ack.U16(0);
            await Send(CdpWire.Ack,ack.Finish(),token).ConfigureAwait(false);
        }
        return frame;
    }
    private static byte[] ConnectData(byte type,Action<CdpWire.Writer>? append=null)
    {
        var writer=new CdpWire.Writer();writer.U16(1);writer.Byte(type);append?.Invoke(writer);return writer.Finish();
    }
    private static CdpWire.Reader Connection(CdpWire.Frame frame,byte expected)
    {
        if(frame.Header.Type!=CdpWire.Connect || frame.Header.Channel!=0)throw CdpWire.Invalid();
        var reader=new CdpWire.Reader(frame.Payload);
        if(reader.U16()!=1 || reader.Byte()!=expected)throw CdpWire.Invalid();return reader;
    }
    private byte[] ExchangeKey(byte type,ECDiffieHellman local)=>ConnectData(type,writer=>
    {
        writer.Byte(type==0?(byte)0:(byte)1);writer.U16(32);writer.U64(nonce);writer.U32(CdpWire.FragmentBytes);
        var point=local.ExportParameters(false).Q;writer.Sized(point.X!);writer.Sized(point.Y!);
    });
    private void MakeCipher(CdpWire.Reader reader,ECDiffieHellman local,bool response)
    {
        byte marker=reader.Byte();
        if(marker!=(response?1:0) || reader.U16()!=32)throw new IOException(I18n.Diagnostic("The CDP counterpart has rejected the protected connection.", "d439028bbdfd"));
        remoteNonce=reader.U64();uint size=reader.U32();
        byte[] x=reader.Sized(32),y=reader.Sized(32);reader.End();
        if(size!=CdpWire.FragmentBytes || x.Length!=32 || y.Length!=32)throw CdpWire.Invalid();
        using var peer=ECDiffieHellman.Create(new ECParameters{Curve=ECCurve.NamedCurves.nistP256,Q=new(){X=x,Y=y}});
        byte[] key=local.DeriveKeyFromHash(peer.PublicKey,HashAlgorithmName.SHA512,Prepend,Append);
        try{cipher=new(key);}finally{CryptographicOperations.ZeroMemory(key);}
    }
    private byte[] ProofBytes(byte[] certificate)
    {
        byte[] proof=new byte[16+certificate.Length];
        BinaryPrimitives.WriteUInt64LittleEndian(proof,host?nonce:remoteNonce);
        BinaryPrimitives.WriteUInt64LittleEndian(proof.AsSpan(8),host?remoteNonce:nonce);
        certificate.CopyTo(proof,16);return proof;
    }
    private byte[] Authentication(byte type,X509Certificate2 certificate)
    {
        byte[] encoded=certificate.RawData;
        using var key=certificate.GetECDsaPrivateKey()??throw new CryptographicException(I18n.Diagnostic("Local CDP key missing.", "4cba488d12d1"));
        byte[] signature=key.SignData(ProofBytes(encoded),HashAlgorithmName.SHA256,DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return ConnectData(type,writer=>{writer.Sized(encoded);writer.Sized(signature);});
    }
    private string Authenticate(CdpWire.Reader reader)
    {
        byte[] encoded=reader.Sized(16384),signature=reader.Sized(256);reader.End();
        using var certificate=X509CertificateLoader.LoadCertificate(encoded);
        using var key=certificate.GetECDsaPublicKey()??throw new CryptographicException(I18n.Diagnostic("The CDP counterpart does not have an ECDSA key.", "a615d9c7b68c"));
        if(key.KeySize!=256 || signature.Length!=64 ||
            !key.VerifyData(ProofBytes(encoded),signature,HashAlgorithmName.SHA256,DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
            throw new CryptographicException(I18n.Diagnostic("The CDP counterpart could not prove its device key.", "4074861e50aa"));
        return Convert.ToHexStringLower(SHA256.HashData(encoded));
    }
    private async Task ClientHandshake(CancellationToken token)
    {
        using var local=ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);using var certificate=identity.Open();
        await Send(CdpWire.Connect,ExchangeKey(0,local),token,fields:Capabilities()).ConfigureAwait(false);
        var response=await Receive(token,true).ConfigureAwait(false);
        ulong id=response.Header.SessionId;
        if((uint)id!=(self|(uint)CdpWire.HostFlag) || (id>>32)==0 || (id>>32)>int.MaxValue)throw CdpWire.Invalid();
        remote=(uint)(id>>32);MakeCipher(Connection(response,1),local,true);
        await Send(CdpWire.Connect,Authentication(2,certificate),token).ConfigureAwait(false);
        remoteCert=Authenticate(Connection(await Receive(token).ConfigureAwait(false),3));
        await Send(CdpWire.Connect,Authentication(4,certificate),token).ConfigureAwait(false);
        remoteUserCert=Authenticate(Connection(await Receive(token).ConfigureAwait(false),5));
        await Send(CdpWire.Connect,ConnectData(6),token).ConfigureAwait(false);
        var done=Connection(await Receive(token).ConfigureAwait(false),7);
        if(done.Byte()!=0)throw new IOException(I18n.Diagnostic("CDP coupling was rejected.", "0e5e123a6891"));done.End();
        await Send(CdpWire.Connect,DeviceInformation(),token).ConfigureAwait(false);
    }
    private async Task ServerHandshake(CancellationToken token)
    {
        using var local=ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);using var certificate=identity.Open();
        var request=await Receive(token,true).ConfigureAwait(false);
        ulong id=request.Header.SessionId;
        if(id is 0 or >int.MaxValue)throw CdpWire.Invalid();
        remote=(uint)id;
        var input=Connection(request,0);
        await Send(CdpWire.Connect,ExchangeKey(1,local),token,fields:Capabilities()).ConfigureAwait(false);
        MakeCipher(input,local,false);
        remoteCert=Authenticate(Connection(await Receive(token).ConfigureAwait(false),2));
        await Send(CdpWire.Connect,Authentication(3,certificate),token).ConfigureAwait(false);
        remoteUserCert=Authenticate(Connection(await Receive(token).ConfigureAwait(false),4));
        await Send(CdpWire.Connect,Authentication(5,certificate),token).ConfigureAwait(false);
        Connection(await Receive(token).ConfigureAwait(false),6).End();
        await Send(CdpWire.Connect,ConnectData(7,writer=>writer.Byte(0)),token).ConfigureAwait(false);
    }
    private byte[] DeviceInformation()=>ConnectData(16,writer=>
    {
        byte[] device=Convert.FromBase64String(identity.DeviceId);
        var endpoints=host?new[]{new{endpointType=2,host=address,service=port.ToString(System.Globalization.CultureInfo.InvariantCulture)}}:
            Array.Empty<object>();
        writer.Text(JsonSerializer.Serialize(new{DeduplicationHint=device,connectionModes=1,deviceId=device,
            endpoints,name,type=9}));
    });
    private async Task<bool> HandleDeviceInfo(byte kind,CdpWire.Reader reader,CancellationToken token)
    {
        if(kind==16)
        {
            using var document=JsonDocument.Parse(reader.Text(16384),new JsonDocumentOptions{MaxDepth=8});reader.End();
            if(document.RootElement.ValueKind!=JsonValueKind.Object)throw CdpWire.Invalid();
            if(document.RootElement.TryGetProperty("name",out var field) && field.ValueKind==JsonValueKind.String)
                PeerName=TvLibrary.Title(field.GetString()??"",120);
            await Send(CdpWire.Connect,ConnectData(17),token).ConfigureAwait(false);
            return true;
        }
        if(kind==17){reader.End();return true;}
        return false;
    }
    private async Task<(byte Kind,CdpWire.Reader Payload)> UpgradeReply(byte expected,CancellationToken token)
    {
        for(int count=0;count<16;count++)
        {
            var frame=await Receive(token).ConfigureAwait(false);
            if(frame.Header.Type==CdpWire.Ack)continue;
            if(frame.Header.Type!=CdpWire.Connect || frame.Header.Channel!=0)throw CdpWire.Invalid();
            var reader=new CdpWire.Reader(frame.Payload);
            if(reader.U16()!=1)throw CdpWire.Invalid();
            byte kind=reader.Byte();
            if(await HandleDeviceInfo(kind,reader,token).ConfigureAwait(false))continue;
            if(kind==expected || kind==CdpTransportUpgrade.Failure)return (kind,reader);
            throw CdpWire.Invalid();
        }
        throw CdpWire.Invalid();
    }
    private async Task UpgradeFailure(CancellationToken token)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);timeout.CancelAfter(TimeSpan.FromSeconds(3));
        await Send(CdpWire.Connect,ConnectData(CdpTransportUpgrade.Failure,writer=>writer.U32(uint.MaxValue)),timeout.Token).ConfigureAwait(false);
    }
    private async Task ReadTransportProof(Stream candidate,byte type,byte[] expected,CancellationToken token)
    {
        Permit(token);
        var encrypted=await CdpWire.Read(candidate,token).ConfigureAwait(false);
        var proof=(cipher??throw new CryptographicException(I18n.Diagnostic("CDP session key is missing.", "d14be2f02e1d"))).Unprotect(encrypted);
        if(proof.Header.SessionId!=ExpectedId || proof.Header.Type!=CdpWire.Connect || proof.Header.Channel!=0 ||
            proof.Header.Part!=0 || proof.Header.Parts!=1)throw CdpWire.Invalid();
        var reader=Connection(proof,type);
        if(!CryptographicOperations.FixedTimeEquals(reader.Slice(16),expected))throw new CryptographicException(I18n.Diagnostic("CDP transport proof is not correct.", "49b3c3b42d6f"));
        reader.End();
    }
    private void ReplaceTransport(Stream candidate,NearbyLanRoute route,int port)
    {
        route.Link.RequireAvailable();
        var previous=stream;stream=candidate;activeUpgrade=route;transport=route.TransportName;
        ActivePath=new NearbyRecoveryRoute(route.Link,route.Peer,port).View;
        try{previous.Dispose();}catch(IOException){}
    }
    internal async Task<bool> UpgradeLan(CancellationToken token)
    {
        if(host || !ready || channelOpen || upgradeAttempted || upgrade==null || transport!="Bluetooth")return false;
        upgradeAttempted=true;
        if(!upgrade.Choices.Any(route=>route.Link.Available()))return false;
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);timeout.CancelAfter(TimeSpan.FromSeconds(25));
        var ct=timeout.Token;byte[] id=RandomNumberGenerator.GetBytes(16);
        await Send(CdpWire.Connect,ConnectData(CdpTransportUpgrade.Request,writer=>
        {writer.Bytes(id);CdpTransportUpgrade.WriteMetadata(writer);}),ct).ConfigureAwait(false);
        var response=await UpgradeReply(CdpTransportUpgrade.Response,ct).ConfigureAwait(false);
        if(response.Kind==CdpTransportUpgrade.Failure){_=response.Payload.U32();response.Payload.End();return false;}
        var endpoints=CdpTransportUpgrade.ReadEndpoints(response.Payload,upgrade);
        if(endpoints.Length==0){await UpgradeFailure(token).ConfigureAwait(false);return false;}
        Stream? candidate=null;
        try
        {
            (NearbyLanRoute Route,Stream Stream,int Port)? selected;
            try{selected=await NearbyUpgradeListeners.Connect(endpoints,ct).ConfigureAwait(false);}
            catch(OperationCanceledException)when(!token.IsCancellationRequested)
            {await UpgradeFailure(token).ConfigureAwait(false);return false;}
            if(selected==null){await UpgradeFailure(token).ConfigureAwait(false);return false;}
            candidate=selected.Value.Stream;
            // After FINALIZE the old channel cannot safely be reused if the
            // new encrypted transport confirmation is missing.
            await Send(CdpWire.Connect,ConnectData(CdpTransportUpgrade.Finalize,CdpTransportUpgrade.WriteMetadata),ct).ConfigureAwait(false);
            var final=await UpgradeReply(CdpTransportUpgrade.Finalized,ct).ConfigureAwait(false);
            if(final.Kind!=CdpTransportUpgrade.Finalized)throw new IOException(I18n.Diagnostic("CDP transport change was rejected after release.", "a2a34d09d8a6"));
            final.Payload.End();
            await Send(CdpWire.Connect,ConnectData(CdpTransportUpgrade.TransportRequest,writer=>writer.Bytes(id)),ct,
                destination:candidate).ConfigureAwait(false);
            await ReadTransportProof(candidate,CdpTransportUpgrade.TransportConfirmed,id,ct).ConfigureAwait(false);
            ReplaceTransport(candidate,selected.Value.Route,selected.Value.Port);candidate=null;return true;
        }
        finally{candidate?.Dispose();}
    }
    private async Task HostUpgrade(CdpWire.Reader reader,CancellationToken token)
    {
        byte[] id=reader.Slice(16).ToArray();
        bool tcp=CdpTransportUpgrade.ReadMetadata(reader);reader.End();
        if(!host || !ready || channelOpen || upgradeAttempted || upgrade==null || transport!="Bluetooth" || !tcp)
        {await UpgradeFailure(token).ConfigureAwait(false);return;}
        upgradeAttempted=true;
        NearbyUpgradeListeners listeners;
        try
        {
            listeners=new(upgrade);
        }
        catch(Exception error)when(error is IOException or SocketException)
        {await UpgradeFailure(token).ConfigureAwait(false);return;}
        await using var disposableListeners=listeners;
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);timeout.CancelAfter(TimeSpan.FromSeconds(25));
        var ct=timeout.Token;
        await Send(CdpWire.Connect,ConnectData(CdpTransportUpgrade.Response,writer=>
            CdpTransportUpgrade.WriteEndpoints(writer,listeners.Endpoints)),ct).ConfigureAwait(false);
        var final=await UpgradeReply(CdpTransportUpgrade.Finalize,ct).ConfigureAwait(false);
        if(final.Kind==CdpTransportUpgrade.Failure){_=final.Payload.U32();final.Payload.End();return;}
        if(!CdpTransportUpgrade.ReadMetadata(final.Payload))throw CdpWire.Invalid();
        final.Payload.End();
        await Send(CdpWire.Connect,ConnectData(CdpTransportUpgrade.Finalized),ct).ConfigureAwait(false);
        var accepted=await listeners.Accept(ct).ConfigureAwait(false);
        Stream? candidate=accepted.Stream;
        try
        {
            await ReadTransportProof(candidate,CdpTransportUpgrade.TransportRequest,id,ct).ConfigureAwait(false);
            await Send(CdpWire.Connect,ConnectData(CdpTransportUpgrade.TransportConfirmed,writer=>writer.Bytes(id)),ct,
                destination:candidate).ConfigureAwait(false);
            ReplaceTransport(candidate,accepted.Route,accepted.Port);candidate=null;
        }
        finally{candidate?.Dispose();}
    }
    private async Task<CdpWire.Frame> Next(CancellationToken token)
    {
        for(int count=0;count<32;count++)
        {
            var frame=await Receive(token).ConfigureAwait(false);
            switch(frame.Header.Type)
            {
                case CdpWire.Connect:
                    var reader=new CdpWire.Reader(frame.Payload);
                    if(reader.U16()!=1)throw CdpWire.Invalid();byte kind=reader.Byte();
                    if(await HandleDeviceInfo(kind,reader,token).ConfigureAwait(false))break;
                    if(kind==CdpTransportUpgrade.Request)await HostUpgrade(reader,token).ConfigureAwait(false);
                    else throw new IOException(I18n.Diagnostic("The CDP counterpart requires a non-agreed transport variant.", "4f196d741333"));
                    break;
                case CdpWire.Ack:break;
                case CdpWire.Disconnect:throw new IOException("Nearby Sharing was terminated by the opposite office.");
                default:return frame;
            }
        }
        throw CdpWire.Invalid();
    }
    internal async Task<ulong> OpenChannel(string application,string name,CancellationToken token)
    {
        ulong id=checked(++requestId);
        var data=new CdpWire.Writer();data.Byte(0);data.Text(application);data.Text(name);data.U16(0);data.Text("");
        await Send(CdpWire.Control,data.Finish(),token,request:id).ConfigureAwait(false);
        var result=await Next(token).ConfigureAwait(false);
        if(result.Header.Type!=CdpWire.Control || result.Header.Channel!=0 ||
            !result.Header.Extra.TryGetValue(1,out var reply) || reply.Length!=8 || BinaryPrimitives.ReadUInt64LittleEndian(reply)!=id)
            throw CdpWire.Invalid();
        var input=new CdpWire.Reader(result.Payload);
        if(input.Byte()!=1 || input.Byte()!=0)throw new IOException(I18n.Diagnostic("The Nearby Sharing application is not available on the remote.", "c28946aa0262"));
        ulong channel=input.U64();input.End();if(channel==0)throw CdpWire.Invalid();channelOpen=true;return channel;
    }
    internal async Task<ulong> AnswerChannel(string application,string name,ulong channel,CancellationToken token)
    {
        var result=await Next(token).ConfigureAwait(false);
        if(result.Header.Type!=CdpWire.Control || result.Header.Channel!=0 || result.Header.Request==0)throw CdpWire.Invalid();
        var input=new CdpWire.Reader(result.Payload);
        if(input.Byte()!=0)throw CdpWire.Invalid();
        string app=input.Text(256),title=input.Text(256);_ = input.U16();_ = input.Text(256);input.End();
        bool accepted=app.Equals(application,StringComparison.OrdinalIgnoreCase) && title==name;
        var data=new CdpWire.Writer();data.Byte(1);data.Byte(accepted?(byte)0:(byte)2);data.U64(accepted?channel:0);
        await Send(CdpWire.Control,data.Finish(),token,fields:new(){[1]=CdpWire.U64(result.Header.Request,true),[0x81]=CdpWire.U32(0x30000001)})
            .ConfigureAwait(false);
        if(!accepted)throw new IOException(I18n.Diagnostic("The requested CDP application was rejected.", "a01777406e40"));channelOpen=true;return channel;
    }
    internal async Task WriteValue(ulong channel,uint message,Dictionary<string,object> values,CancellationToken token)
    {
        var data=new CdpWire.Writer();data.U32(1);data.U32(0);data.U32(message);data.Bytes(CdpValueSet.Encode(values));
        await Send(CdpWire.Session,data.Finish(),token,channel).ConfigureAwait(false);
    }
    internal async Task<(uint Message,Dictionary<string,object> Values)> ReadValue(ulong channel,CancellationToken token)
    {
        var frame=await Next(token).ConfigureAwait(false);
        if(frame.Header.Type!=CdpWire.Session || frame.Header.Channel!=channel)throw CdpWire.Invalid();
        var input=new CdpWire.Reader(frame.Payload);
        if(input.U32()!=1 || input.U32()!=0)throw CdpWire.Invalid();
        uint message=input.U32();return (message,CdpValueSet.Decode(input.Slice(input.Remaining).ToArray()));
    }
    public void Dispose()
    {
        cipher?.Dispose();cipher=null;
        try{stream.Dispose();}catch(IOException){}
    }
}
