using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.Tls;
using Org.BouncyCastle.Tls.Crypto;
using Org.BouncyCastle.Tls.Crypto.Impl.BC;
using BcCertificate=Org.BouncyCastle.Tls.Certificate;
using BcHash=Org.BouncyCastle.Tls.HashAlgorithm;
using BcCertificateRequest=Org.BouncyCastle.Tls.CertificateRequest;

namespace MultiTunnelDL.Core;

internal sealed class AndroidAutoIdentity:IDisposable
{
    internal readonly X509Certificate2 Certificate;
    internal readonly byte[][] Chain;
    internal readonly AsymmetricKeyParameter Key;
    internal readonly short Signature;
    internal readonly string FileHash,Pin;
    private AndroidAutoIdentity(X509Certificate2 certificate,byte[][] chain,AsymmetricKeyParameter key,short signature,string fileHash)
    {
        Certificate=certificate;Chain=chain;Key=key;Signature=signature;FileHash=fileHash;
        Pin=Convert.ToHexStringLower(SHA256.HashData(certificate.RawData));
    }
    internal static AndroidAutoIdentity Open(string path,string? password)
    {
        using var source=LocalShareFiles.Open(path,true);
        if(source.Length is <128 or >2097152)throw new FormatException(I18n.Diagnostic("Select a local PKCS#12 device identity up to 2 MiB.", "6418f37d3829"));
        if(password?.Length>512||password?.Any(char.IsControl)==true)throw new FormatException(I18n.Diagnostic("Invalid password for device identity.", "9176071b6887"));
        byte[] bytes=new byte[(int)source.Length];source.ReadExactly(bytes);
        X509Certificate2Collection? certificates=null;X509Certificate2? selected=null;byte[]? keyBytes=null;
        try
        {
            string hash=Convert.ToHexStringLower(SHA256.HashData(bytes));
            certificates=X509CertificateLoader.LoadPkcs12Collection(bytes,password,X509KeyStorageFlags.EphemeralKeySet|X509KeyStorageFlags.Exportable);
            var keys=certificates.Cast<X509Certificate2>().Where(item=>item.HasPrivateKey).ToArray();
            if(keys.Length!=1||certificates.Count>12)throw new FormatException(I18n.Diagnostic("PKCS#12 must contain exactly one private Android auto test identity.", "1e90bb752b0e"));
            var certificate=keys[0];
            if(DateTime.UtcNow<certificate.NotBefore.ToUniversalTime()||DateTime.UtcNow>certificate.NotAfter.ToUniversalTime())
                throw new FormatException(I18n.Diagnostic("The Android Auto client certificate is not valid for time.", "2cfc4d5957bd"));
            short signature;
            using var rsa=certificate.GetRSAPrivateKey();
            if(rsa!=null){if(rsa.KeySize<2048)throw new FormatException(I18n.Diagnostic("The RSA device certificate must use at least 2048 bits.", "91a6876192ff"));keyBytes=rsa.ExportPkcs8PrivateKey();signature=SignatureAlgorithm.rsa;}
            else
            {
                using var ec=certificate.GetECDsaPrivateKey()??throw new FormatException(I18n.Diagnostic("Select an RSA or ECDSA device certificate.", "f7bab2da3857"));
                if(ec.KeySize<256)throw new FormatException(I18n.Diagnostic("The ECDSA device certificate must use at least 256 bits.", "e9c219cc7974"));
                keyBytes=ec.ExportPkcs8PrivateKey();signature=SignatureAlgorithm.ecdsa;
            }
            var chain=new List<byte[]>{certificate.RawData};var current=certificate;
            for(int depth=0;depth<8;depth++)
            {
                if(current.IssuerName.RawData.AsSpan().SequenceEqual(current.SubjectName.RawData))break;
                var parent=certificates.Cast<X509Certificate2>().FirstOrDefault(item=>
                    item.SubjectName.RawData.AsSpan().SequenceEqual(current.IssuerName.RawData)&&
                    !chain.Any(raw=>raw.AsSpan().SequenceEqual(item.RawData)));
                if(parent==null)break;
                chain.Add(parent.RawData);current=parent;
            }
            var result=new AndroidAutoIdentity(certificate,chain.ToArray(),PrivateKeyFactory.CreateKey(keyBytes),signature,hash);
            selected=certificate;return result;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);if(keyBytes!=null)CryptographicOperations.ZeroMemory(keyBytes);
            if(certificates!=null)foreach(X509Certificate2 certificate in certificates)if(certificate!=selected)certificate.Dispose();
        }
    }
    public void Dispose()=>Certificate.Dispose();
}

internal sealed class AndroidAutoTransport(Stream stream,Func<bool> allowed):IAsyncDisposable
{
    internal sealed record Message(byte Channel,ushort Code,byte[] Data,bool Encrypted,bool Control);
    private sealed record Frame(byte Channel,byte Flags,int? Total,byte[] Data);
    private sealed class Assembly(int total,bool control,bool encrypted):IDisposable
    {
        internal readonly int Total=total;
        internal readonly bool Control=control,Encrypted=encrypted;
        internal readonly MemoryStream Content=new();
        public void Dispose()=>Content.Dispose();
    }
    private sealed class Client:DefaultTlsClient,TlsAuthentication
    {
        private readonly AndroidAutoIdentity identity;
        private readonly BcTlsCrypto crypto;
        private readonly byte[] expectedPeer;
        internal bool PeerVerified{get;private set;}
        internal Client(BcTlsCrypto crypto,AndroidAutoIdentity identity,byte[] peer):base(crypto)
        {this.identity=identity;this.crypto=crypto;expectedPeer=peer;}
        protected override ProtocolVersion[] GetSupportedVersions()=>[ProtocolVersion.TLSv12];
        protected override int[] GetSupportedCipherSuites()=>
            [CipherSuite.TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256,CipherSuite.TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384,
             CipherSuite.TLS_ECDHE_ECDSA_WITH_AES_128_GCM_SHA256,CipherSuite.TLS_ECDHE_ECDSA_WITH_AES_256_GCM_SHA384,
             CipherSuite.TLS_ECDHE_RSA_WITH_AES_128_CBC_SHA256,CipherSuite.TLS_ECDHE_RSA_WITH_AES_256_CBC_SHA384];
        public override TlsAuthentication GetAuthentication()=>this;
        public void NotifyServerCertificate(TlsServerCertificate serverCertificate)
        {
            var certificates=serverCertificate.Certificate.GetCertificateList();
            if(certificates.Length==0)throw new IOException(I18n.Diagnostic("Android Auto does not report a phone certificate.", "3890f876a63c"));
            byte[] encoded=certificates[0].GetEncoded();
            byte[] actual=SHA256.HashData(encoded);
            if(!CryptographicOperations.FixedTimeEquals(actual,expectedPeer))
                throw new IOException((I18n.Diagnostic("Android car phone certificate does not match.", "61c77c6f90b6") + " ")+Convert.ToHexStringLower(actual));
            using var certificate=X509CertificateLoader.LoadCertificate(encoded);
            if(DateTime.UtcNow<certificate.NotBefore.ToUniversalTime()||DateTime.UtcNow>certificate.NotAfter.ToUniversalTime())
                throw new IOException(I18n.Diagnostic("The confirmed Android car phone certificate is time invalid.", "5715ebdf5fda"));
            PeerVerified=true;
        }
        public TlsCredentials GetClientCredentials(BcCertificateRequest request)
        {
            short type=identity.Signature==SignatureAlgorithm.rsa?ClientCertificateType.rsa_sign:ClientCertificateType.ecdsa_sign;
            if(request.CertificateTypes!=null&&!request.CertificateTypes.Contains(type))throw new IOException("The phone does not accept this type of client certificate.");
            var algorithms=request.SupportedSignatureAlgorithms;
            SignatureAndHashAlgorithm? signature=algorithms?.FirstOrDefault(item=>item.Signature==identity.Signature&&item.Hash==BcHash.sha256)??
                algorithms?.FirstOrDefault(item=>item.Signature==identity.Signature&&item.Hash is BcHash.sha384 or BcHash.sha512);
            if(algorithms!=null&&signature==null)throw new IOException(I18n.Diagnostic("No suitable TLS signature procedure for the Android car device identity.", "87b2ea4f0b56"));
            signature??=SignatureAndHashAlgorithm.GetInstance(BcHash.sha256,identity.Signature);
            return new BcDefaultTlsCredentialedSigner(new TlsCryptoParameters(m_context),crypto,identity.Key,
                new BcCertificate(identity.Chain.Select(raw=>crypto.CreateCertificate(raw)).ToArray()),signature);
        }
    }
    private const int MaximumFrame=18432,PlainFragment=16000,MaximumMessage=8*1024*1024;
    private readonly SemaphoreSlim write=new(1,1),cryptography=new(1,1);
    private readonly Dictionary<byte,Assembly> assemblies=[];
    private TlsClientProtocol? tls;
    private bool disposed;
    internal string? Version{get;private set;}
    internal bool Encrypted=>tls?.IsConnected==true;
    private void Guard(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();if(disposed||!allowed())throw new IOException(I18n.Diagnostic("Android Auto connection has been terminated.", "7c8f7892c606"));
    }
    private async Task<Frame> ReadFrame(CancellationToken token)
    {
        Guard(token);byte[] header=new byte[4];await stream.ReadExactlyAsync(header,token).ConfigureAwait(false);
        byte channel=header[0],flags=header[1];int size=BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(2));int? total=null;
        if((flags&0xf0)!=0||size<1||size>MaximumFrame)throw new IOException(I18n.Diagnostic("Invalid Android car frame.", "0485e865ddd0"));
        if((flags&3)==1)
        {
            byte[] length=new byte[4];await stream.ReadExactlyAsync(length,token).ConfigureAwait(false);
            uint full=BinaryPrimitives.ReadUInt32BigEndian(length);
            if(full is <2 or >MaximumMessage)throw new IOException(I18n.Diagnostic("Android car message is too big.", "132bd3e0b5e7"));
            total=(int)full;
        }
        byte[] data=new byte[size];await stream.ReadExactlyAsync(data,token).ConfigureAwait(false);
        return new(channel,flags,total,data);
    }
    private async Task WriteFrame(byte channel,byte flags,int? total,byte[] data,CancellationToken token)
    {
        Guard(token);
        if(data.Length is <1 or >MaximumFrame)throw new IOException(I18n.Diagnostic("Android car frame is too big.", "0d21815636bc"));
        byte[] header=new byte[total.HasValue?8:4];header[0]=channel;header[1]=flags;
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(2),(ushort)data.Length);
        if(total is int length)BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4),(uint)length);
        if(stream is AndroidAutoUsbStream)
        {
            byte[] wire=[..header,..data];
            await stream.WriteAsync(wire,token).ConfigureAwait(false);
        }
        else
        {
            await stream.WriteAsync(header,token).ConfigureAwait(false);await stream.WriteAsync(data,token).ConfigureAwait(false);
        }
    }
    private static byte[] Drain(TlsClientProtocol protocol,bool input)
    {
        int length=input?protocol.GetAvailableInputBytes():protocol.GetAvailableOutputBytes();
        if(length is <0 or >MaximumMessage)throw new IOException(I18n.Diagnostic("Android Auto TLS Buffer is too big.", "6b1abd2a5b5a"));
        byte[] bytes=new byte[length];
        if(length>0&&(input?protocol.ReadInput(bytes,0,length):protocol.ReadOutput(bytes,0,length))!=length)
            throw new IOException(I18n.Diagnostic("Android Auto TLS data is incomplete.", "3e23df3efa53"));
        return bytes;
    }
    private static bool CompleteTlsRecords(byte[] data)
    {
        int offset=0;
        while(offset<data.Length)
        {
            if(data.Length-offset<5||data[offset] is not (21 or 23)||data[offset+1]!=3||data[offset+2]!=3)return false;
            int length=BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(offset+3));
            if(length==0||length>data.Length-offset-5)return false;
            offset+=5+length;
        }
        return offset==data.Length;
    }
    internal async Task Start(AndroidAutoIdentity identity,string fingerprint,bool encryptedAuth,CancellationToken token)
    {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);deadline.CancelAfter(TimeSpan.FromSeconds(30));
        var ct=deadline.Token;
        await Send(0,1,[0,1,0,7],false,false,ct).ConfigureAwait(false);
        var version=await Read(ct).ConfigureAwait(false);
        if(version.Channel!=0||version.Code!=2||version.Encrypted||version.Data.Length!=6)
            throw new IOException(I18n.Diagnostic("Android Auto has not confirmed the protocol version.", "6ad814812a1f"));
        ushort major=BinaryPrimitives.ReadUInt16BigEndian(version.Data),minor=BinaryPrimitives.ReadUInt16BigEndian(version.Data.AsSpan(2));
        if(major!=1||minor is <1 or >7||BinaryPrimitives.ReadUInt16BigEndian(version.Data.AsSpan(4))!=0)
            throw new IOException(I18n.Diagnostic("The Android Auto GAL version offered is not supported.", "885dafc5ce41"));
        Version=$"{major}.{minor}";
        var protocol=new TlsClientProtocol();
        var client=new Client(new BcTlsCrypto(),identity,Convert.FromHexString(fingerprint));
        tls=protocol;protocol.Connect(client);int rounds=0;
        while(true)
        {
            byte[] output=Drain(protocol,false);
            if(output.Length>0)await Send(0,3,output,false,false,ct).ConfigureAwait(false);
            if(protocol.IsConnected)break;
            if(++rounds>48||protocol.IsFailed)throw new IOException(I18n.Diagnostic("Android Auto TLS negotiation failed.", "2fcb55c65022"));
            var next=await Read(ct).ConfigureAwait(false);
            if(next.Channel!=0||next.Code!=3||next.Encrypted||next.Data.Length>256*1024)
                throw new IOException(I18n.Diagnostic("Unexpected message during Android Auto TLS negotiation.", "f416773bbcdc"));
            protocol.OfferInput(next.Data);
        }
        if(!client.PeerVerified||protocol.GetAvailableInputBytes()!=0)
            throw new IOException(I18n.Diagnostic("Android Auto TLS counterpart could not be clearly confirmed.", "7f75e648830d"));
        await Send(0,4,NearbyWire.Write(NearbyWire.Integer(1,0)),encryptedAuth,false,ct).ConfigureAwait(false);
    }
    internal async Task Send(byte channel,ushort code,byte[] payload,bool encrypted,bool control,CancellationToken token)
    {
        if(payload.Length>MaximumMessage-2)throw new FormatException(I18n.Diagnostic("Android car message is too big.", "132bd3e0b5e7"));
        byte[] message=new byte[2+payload.Length];BinaryPrimitives.WriteUInt16BigEndian(message,code);payload.CopyTo(message,2);
        await write.WaitAsync(token).ConfigureAwait(false);
        try
        {
            for(int offset=0;offset<message.Length;)
            {
                int length=Math.Min(PlainFragment,message.Length-offset);bool first=offset==0,last=offset+length==message.Length;
                byte flags=(byte)((first?1:0)|(last?2:0)|(control?4:0)|(encrypted?8:0));
                byte[] data;
                if(encrypted)
                {
                    await cryptography.WaitAsync(token).ConfigureAwait(false);
                    try
                    {
                        Guard(token);var protocol=tls??throw new IOException(I18n.Diagnostic("Android Auto TLS is missing.", "2a3e0ad2e32d"));
                        if(!protocol.IsConnected||protocol.GetAvailableOutputBytes()!=0)throw new IOException(I18n.Diagnostic("Android Auto TLS Output Status is invalid.", "4aa43dbb9432"));
                        protocol.WriteApplicationData(message,offset,length);data=Drain(protocol,false);
                    }
                    finally{cryptography.Release();}
                }
                else data=message.AsSpan(offset,length).ToArray();
                await WriteFrame(channel,flags,first&&!last?message.Length:null,data,token).ConfigureAwait(false);
                offset+=length;
            }
            await stream.FlushAsync(token).ConfigureAwait(false);
        }
        finally{write.Release();}
    }
    internal async Task<Message> Read(CancellationToken token)
    {
        while(true)
        {
            var frame=await ReadFrame(token).ConfigureAwait(false);
            bool encrypted=(frame.Flags&8)!=0,control=(frame.Flags&4)!=0;byte[] plaintext=frame.Data;
            if(encrypted)
            {
                await cryptography.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    var protocol=tls??throw new IOException(I18n.Diagnostic("Encrypted Android Auto data without TLS session.", "7accc5cf4e9b"));
                    if(!protocol.IsConnected||!CompleteTlsRecords(frame.Data)||protocol.GetAvailableInputBytes()!=0)
                        throw new IOException(I18n.Diagnostic("Invalid Android Auto TLS frame.", "da973ad5badd"));
                    protocol.OfferInput(frame.Data);plaintext=Drain(protocol,true);
                    if(!protocol.IsConnected||protocol.GetAvailableOutputBytes()!=0||plaintext.Length==0)
                        throw new IOException(I18n.Diagnostic("Android Auto TLS session was terminated or changed unexpectedly.", "e12e0b0a202b"));
                }
                finally{cryptography.Release();}
            }
            int kind=frame.Flags&3;
            if(kind==3)
            {
                if(assemblies.ContainsKey(frame.Channel))throw new IOException(I18n.Diagnostic("Overlapping Android car messages.", "db62f0297f6d"));
                return Decode(frame.Channel,plaintext,encrypted,control);
            }
            if(kind==1)
            {
                if(assemblies.ContainsKey(frame.Channel)||assemblies.Count>=8||frame.Total==null||frame.Total<=plaintext.Length||
                    assemblies.Values.Sum(item=>item.Total)+frame.Total.Value>16*1024*1024)
                    throw new IOException(I18n.Diagnostic("Invalid Android Auto Fragmentation.", "181198e3ca36"));
                assemblies[frame.Channel]=new(frame.Total.Value,control,encrypted);
            }
            if(!assemblies.TryGetValue(frame.Channel,out var assembly)||assembly.Control!=control||assembly.Encrypted!=encrypted)
                throw new IOException(I18n.Diagnostic("Android car news fragment without beginning.", "bf7c7d40ee47"));
            assembly.Content.Write(plaintext);
            if(assembly.Content.Length>assembly.Total||kind!=2&&assembly.Content.Length==assembly.Total)
                throw new IOException(I18n.Diagnostic("Android car message length does not match.", "d9b0adae1ae3"));
            if(kind==2)
            {
                assemblies.Remove(frame.Channel);
                using(assembly)
                {
                    if(assembly.Content.Length!=assembly.Total)throw new IOException(I18n.Diagnostic("Android car message is incomplete.", "9cfaf7f8f6ac"));
                    return Decode(frame.Channel,assembly.Content.ToArray(),encrypted,control);
                }
            }
        }
    }
    private static Message Decode(byte channel,byte[] content,bool encrypted,bool control)
    {
        if(content.Length<2)throw new IOException(I18n.Diagnostic("Android car message without type.", "d72ce3728bb6"));
        return new(channel,BinaryPrimitives.ReadUInt16BigEndian(content),content[2..],encrypted,control);
    }
    public async ValueTask DisposeAsync()
    {
        if(disposed)return;disposed=true;
        try{await stream.DisposeAsync().ConfigureAwait(false);}
        finally
        {
            await cryptography.WaitAsync().ConfigureAwait(false);
            try{tls?.Close();}catch(IOException){}
            finally{cryptography.Release();}
            foreach(var assembly in assemblies.Values)assembly.Dispose();assemblies.Clear();
        }
    }
}
