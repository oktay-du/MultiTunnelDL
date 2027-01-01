using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.Tls;
using Org.BouncyCastle.Tls.Crypto;
using Org.BouncyCastle.Tls.Crypto.Impl.BC;
using TlsCertificateChain=Org.BouncyCastle.Tls.Certificate;
using TlsHash=Org.BouncyCastle.Tls.HashAlgorithm;

namespace MultiTunnelDL.Core;

// MS-MICE carries RFC 6347 handshake datagrams inside the established TCP
// control session. Once negotiated, control TLVs and RTP are DTLS
// application records. This transport keeps all cryptographic state in the
// library and does not open a loopback socket or change the Windows trust store.
internal sealed class MiceDtls:IDisposable
{
    private const int RecordLimit=16000;
    private sealed class Server:DefaultTlsServer
    {
        private readonly BcTlsCrypto crypto;
        private readonly AsymmetricKeyParameter key;
        private readonly TlsCertificateChain certificate;
        internal Server(BcTlsCrypto crypto,AsymmetricKeyParameter key,TlsCertificateChain certificate):base(crypto)
        {this.crypto=crypto;this.key=key;this.certificate=certificate;}
        protected override ProtocolVersion[] GetSupportedVersions()=>[ProtocolVersion.DTLSv12];
        protected override int[] GetSupportedCipherSuites()=>
            [CipherSuite.TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256,CipherSuite.TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384,
             CipherSuite.TLS_ECDHE_RSA_WITH_AES_128_CBC_SHA256,CipherSuite.TLS_ECDHE_RSA_WITH_AES_256_CBC_SHA384];
        public override int GetHandshakeTimeoutMillis()=>25000;
        public override bool IgnoreCorruptDtlsRecords=>true;
        protected override TlsCredentialedSigner GetRsaSignerCredentials()
        {
            return new BcDefaultTlsCredentialedSigner(new TlsCryptoParameters(m_context),crypto,key,certificate,
                SignatureAndHashAlgorithm.GetInstance(TlsHash.sha256,SignatureAlgorithm.rsa));
        }
    }
    private sealed class Client:DefaultTlsClient,TlsAuthentication
    {
        private readonly Func<string,string,bool> approve;
        internal bool Verified{get;private set;}
        private string? identity;
        internal Client(BcTlsCrypto crypto,Func<string,string,bool> approve):base(crypto)=>this.approve=approve;
        protected override ProtocolVersion[] GetSupportedVersions()=>[ProtocolVersion.DTLSv12];
        protected override int[] GetSupportedCipherSuites()=>
            [CipherSuite.TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256,CipherSuite.TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384,
             CipherSuite.TLS_ECDHE_ECDSA_WITH_AES_128_GCM_SHA256,CipherSuite.TLS_ECDHE_ECDSA_WITH_AES_256_GCM_SHA384,
             CipherSuite.TLS_ECDHE_RSA_WITH_AES_128_CBC_SHA256,CipherSuite.TLS_ECDHE_RSA_WITH_AES_256_CBC_SHA384];
        public override int GetHandshakeTimeoutMillis()=>90000;
        public override TlsAuthentication GetAuthentication()=>this;
        public void NotifyServerCertificate(TlsServerCertificate serverCertificate)
        {
            var chain=serverCertificate.Certificate.GetCertificateList();
            if(chain.Length==0)throw new CryptographicException(I18n.Diagnostic("The Miracast receiver does not report a certificate.", "63e1fdf30a0f"));
            byte[] encoded=chain[0].GetEncoded();
            using var certificate=X509CertificateLoader.LoadCertificate(encoded);
            if(DateTime.UtcNow<certificate.NotBefore.ToUniversalTime()||DateTime.UtcNow>certificate.NotAfter.ToUniversalTime())
                throw new CryptographicException(I18n.Diagnostic("The Miracast receiver certificate is invalid.", "6912c609cd24"));
            string fingerprint=Convert.ToHexStringLower(SHA256.HashData(encoded));
            if(Verified)
            {
                if(identity!=fingerprint)throw new CryptographicException(I18n.Diagnostic("The Miracast recipient certificate was changed during the session.", "5c707f5d68d6"));
                return;
            }
            if(!approve(fingerprint,TvLibrary.Title(certificate.Subject,180)))throw new CryptographicException(I18n.Diagnostic("The Miracast receiver certificate has not been confirmed.", "57bff887150e"));
            identity=fingerprint;Verified=true;
        }
        public TlsCredentials GetClientCredentials(Org.BouncyCastle.Tls.CertificateRequest request)=>null!;
    }
    private sealed class Records:DatagramTransport,IDisposable
    {
        private readonly CancellationTokenSource stop;
        private readonly Func<CancellationToken,Task<byte[]>> read;
        private readonly Func<byte[],CancellationToken,Task> write;
        private Task<byte[]>? pending;
        private byte[]? input,output;
        private bool application,closed;
        internal Records(byte[]? first,Func<CancellationToken,Task<byte[]>> read,
            Func<byte[],CancellationToken,Task> write,CancellationToken owner)
        {
            input=first;this.read=read;this.write=write;stop=CancellationTokenSource.CreateLinkedTokenSource(owner);
        }
        public int GetReceiveLimit()=>RecordLimit;
        public int GetSendLimit()=>RecordLimit;
        public int Receive(byte[] buf,int off,int len,int waitMillis)=>Receive(buf.AsSpan(off,len),waitMillis);
        public int Receive(Span<byte> buffer,int waitMillis)
        {
            if(closed)throw new IOException(I18n.Diagnostic("Miracast DTLS channel is closed.", "8366b00de99a"));
            if(!application)stop.Token.ThrowIfCancellationRequested();
            if(input==null && !application)
            {
                pending??=read(stop.Token);
                try
                {
                    input=(waitMillis==0?pending.WaitAsync(stop.Token):
                        pending.WaitAsync(TimeSpan.FromMilliseconds(waitMillis),stop.Token)).GetAwaiter().GetResult();
                    pending=null;
                }
                catch(TimeoutException){return -1;}
            }
            if(input==null)return -1;
            byte[] record=input;input=null;
            if(record.Length>buffer.Length || record.Length==0)throw new IOException(I18n.Diagnostic("Miracast DTLS datagram too big.", "30477b4e5564"));
            record.AsSpan().CopyTo(buffer);return record.Length;
        }
        public void Send(byte[] buf,int off,int len)=>Send(buf.AsSpan(off,len));
        public void Send(ReadOnlySpan<byte> buffer)
        {
            if(closed || buffer.Length is <1 or >RecordLimit)throw new IOException(I18n.Diagnostic("Invalid Miracast DTLS dataset.", "e98ba470ae48"));
            if(!application)stop.Token.ThrowIfCancellationRequested();
            if(application)
            {
                if(output!=null)throw new IOException(I18n.Diagnostic("Miracast-DTLS has generated several application datagrams.", "c3620672a6d0"));
                output=buffer.ToArray();
            }
            else write(buffer.ToArray(),stop.Token).GetAwaiter().GetResult();
        }
        internal void Application()
        {
            if(pending!=null || input!=null || closed)throw new IOException(I18n.Diagnostic("Miracast DTLS handshake is incomplete.", "9e27b2c49f20"));
            application=true;
        }
        internal void SetInput(byte[] record){input=record;output=null;}
        internal byte[] TakeOutput()
        {
            byte[] bytes=output??throw new IOException(I18n.Diagnostic("Miracast-DTLS did not generate an encrypted datagram.", "484550baa455"));
            output=null;return bytes;
        }
        internal void Reset(){input=null;output=null;}
        public void Close()
        {
            if(closed)return;closed=true;stop.Cancel();Reset();
        }
        public void Dispose(){Close();stop.Dispose();}
    }
    private readonly Records records;
    private readonly DtlsTransport transport;
    private readonly object gate=new();
    private readonly byte[] buffer=new byte[RecordLimit];
    private bool disposed;
    private MiceDtls(Records records,DtlsTransport transport){this.records=records;this.transport=transport;}

    internal static async Task<MiceDtls> Accept(byte[] first,Func<CancellationToken,Task<byte[]>> read,
        Func<byte[],CancellationToken,Task> write,CancellationToken owner)
    {
        return await Task.Run(()=>
        {
            owner.ThrowIfCancellationRequested();
            using var rsa=RSA.Create(2048);
            var request=new System.Security.Cryptography.X509Certificates.CertificateRequest("CN=MultiTunnelDL Miracast",rsa,
                HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
            request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature,true));
            using var certificate=request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5),DateTimeOffset.UtcNow.AddDays(1));
            byte[] privateKey=rsa.ExportPkcs8PrivateKey();
            var crypto=new BcTlsCrypto();
            var chain=new TlsCertificateChain([crypto.CreateCertificate(certificate.RawData)]);
            var records=new Records(first,read,write,owner);
            DtlsTransport? established=null;
            try
            {
                var server=new Server(crypto,PrivateKeyFactory.CreateKey(privateKey),chain);
                established=new DtlsServerProtocol().Accept(server,records);
                records.Application();
                return new MiceDtls(records,established);
            }
            catch
            {
                try{established?.Close();}catch(IOException){}
                records.Dispose();throw;
            }
            finally{CryptographicOperations.ZeroMemory(privateKey);}
        },owner).ConfigureAwait(false);
    }
    internal static async Task<MiceDtls> Connect(Func<CancellationToken,Task<byte[]>> read,
        Func<byte[],CancellationToken,Task> write,Func<string,string,CancellationToken,Task<bool>> approve,CancellationToken owner)
    {
        return await Task.Run(()=>
        {
            owner.ThrowIfCancellationRequested();
            var records=new Records(null,read,write,owner);DtlsTransport? established=null;
            try
            {
                var client=new Client(new BcTlsCrypto(),(fingerprint,subject)=>approve(fingerprint,subject,owner).GetAwaiter().GetResult());
                established=new DtlsClientProtocol().Connect(client,records);
                if(!client.Verified)throw new CryptographicException(I18n.Diagnostic("The Miracast receiver certificate has not been confirmed.", "57bff887150e"));
                records.Application();return new MiceDtls(records,established);
            }
            catch
            {
                try{established?.Close();}catch(IOException){}
                records.Dispose();throw;
            }
        },owner).ConfigureAwait(false);
    }

    private static bool IsApplicationRecord(ReadOnlySpan<byte> record)
    {
        return record.Length is >=13 and <=RecordLimit && record[0]==23 && record[1]==0xfe && record[2]==0xfd &&
            BinaryPrimitives.ReadUInt16BigEndian(record[3..])!=0 &&
            BinaryPrimitives.ReadUInt16BigEndian(record[11..])==record.Length-13;
    }
    internal byte[]? Decode(byte[] record)
    {
        if(!IsApplicationRecord(record))return null;
        lock(gate)
        {
            if(disposed)return null;
            records.SetInput(record);
            try
            {
                int count=transport.Receive(buffer,0,Math.Min(buffer.Length,transport.GetReceiveLimit()),1);
                return count>0?buffer.AsSpan(0,count).ToArray():null;
            }
            finally{records.Reset();}
        }
    }
    internal byte[] Encode(byte[] plaintext)
    {
        lock(gate)
        {
            ObjectDisposedException.ThrowIf(disposed,this);
            records.Reset();
            try
            {
                if(plaintext.Length==0 || plaintext.Length>transport.GetSendLimit())throw new IOException(I18n.Diagnostic("Miracast DTLS control message too large.", "97bb8617c3da"));
                transport.Send(plaintext,0,plaintext.Length);return records.TakeOutput();
            }
            finally{records.Reset();}
        }
    }
    public void Dispose()
    {
        lock(gate)
        {
            if(disposed)return;disposed=true;
            try{transport.Close();}catch(Exception error)when(error is IOException or OperationCanceledException){}
            finally{records.Dispose();CryptographicOperations.ZeroMemory(buffer);}
        }
    }
}
