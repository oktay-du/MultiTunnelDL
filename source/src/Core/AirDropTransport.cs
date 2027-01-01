using System.IO.Compression;
using System.Net;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace MultiTunnelDL.Core;

internal static class AirDropTransport
{
    internal sealed class Connection(SslStream tls,string fingerprint,Func<bool> allowed,byte[][]? peerChain):IAsyncDisposable
    {
        internal AirDropHttp Http{get;}=new(tls,allowed);
        internal string Fingerprint{get;}=fingerprint;
        internal X509Certificate? PeerCertificate=>tls.RemoteCertificate;
        internal byte[][]? PeerChain{get;}=peerChain;
        public ValueTask DisposeAsync()=>tls.DisposeAsync();
    }
    internal static X509Certificate2 Certificate(LocalLink link)
    {
        using var rsa=RSA.Create(2048);
        var request=new CertificateRequest("CN=MultiTunnelDL AirDrop",rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false,false,0,true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature|X509KeyUsageFlags.KeyEncipherment,true));
        var alternative=new SubjectAlternativeNameBuilder();alternative.AddIpAddress(link.Address);
        request.CertificateExtensions.Add(alternative.Build());
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey,false));
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5),DateTimeOffset.UtcNow.AddDays(1));
    }
    internal static async Task<Connection> Connect(LocalLink link,IPAddress peer,int port,string? fingerprint,
        X509Certificate2? own,Func<bool> allowed,CancellationToken owner,SslStreamCertificateContext? context=null)
    {
        OfflineTestGuard.RequireLive("AirDrop TLS connection");
        if(!allowed())throw new OperationCanceledException();
        byte[]? expected=fingerprint==null?null:Convert.FromHexString(LocalSendProtocol.Pin(fingerprint));
        string? observed=null;byte[][]? peerChain=null;
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(owner);timeout.CancelAfter(TimeSpan.FromSeconds(12));
        var token=timeout.Token;
        var network=await link.Connect(peer,port,token).ConfigureAwait(false);
        SslStream? ssl=null;
        try
        {
            ssl=new SslStream(network,false,(_,cert,chain,_)=> 
            {
                if(cert==null)return false;
                byte[] hash=SHA256.HashData(cert.GetRawCertData());
                observed=Convert.ToHexStringLower(hash);
                peerChain=chain?.ChainElements.Cast<X509ChainElement>().Take(8).Select(element=>element.Certificate.RawData).ToArray();
                // Discover may observe a self-signed peer. Sending any content
                // subsequently requires the exact reviewed peer fingerprint.
                return expected==null || CryptographicOperations.FixedTimeEquals(hash,expected);
            });
            var options=new SslClientAuthenticationOptions
            {
                TargetHost=new IPAddress(peer.GetAddressBytes()).ToString(),
                EnabledSslProtocols=SslProtocols.Tls12|SslProtocols.Tls13,
                CertificateRevocationCheckMode=X509RevocationMode.NoCheck,
                CertificateChainPolicy=new X509ChainPolicy{DisableCertificateDownloads=true,RevocationMode=X509RevocationMode.NoCheck},
                AllowTlsResume=false,
                ClientCertificates=context!=null||own==null?null:new X509CertificateCollection{own},
                ClientCertificateContext=context
            };
            if(context==null)options.LocalCertificateSelectionCallback=(_,_,_,_,_)=>own;
            await ssl.AuthenticateAsClientAsync(options,token).ConfigureAwait(false);
            if(observed==null || !allowed() || !link.Available())throw new IOException(I18n.Diagnostic("AirDrop counterpart or adapter has been changed.", "e5e1261502d7"));
            var result=new Connection(ssl,observed,allowed,peerChain);
            ssl=null;return result;
        }
        catch
        {
            if(ssl!=null)ssl.Dispose();else network.Dispose();
            throw;
        }
    }
    internal static async Task<AirDropPeer> Inspect(LocalLink link,AirDropPeer candidate,Func<bool> allowed,CancellationToken owner,
        AirDropAppleIdentity? apple=null,IReadOnlyList<AirDropContact>? contacts=null)
    {
        var peer=link.Peer(candidate.Address);
        using var credentials=apple?.Open();
        await using var session=await Connect(link,peer,candidate.Port,null,credentials?.Certificate,allowed,owner,credentials?.Context).ConfigureAwait(false);
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(owner);timeout.CancelAfter(TimeSpan.FromSeconds(8));
        await session.Http.Post("/Discover",AirDropProtocol.DiscoverRequest(apple?.RecordBytes()),timeout.Token).ConfigureAwait(false);
        var head=await session.Http.ReadResponse(timeout.Token).ConfigureAwait(false);
        if(head.Code!=200)throw new IOException(I18n.Diagnostic("The AirDrop counterpart is currently not publicly visible.", "19e77e2176d9"));
        byte[] payload=await session.Http.ReadSmall(head,AirDropProtocol.MetadataLimit,timeout.Token).ConfigureAwait(false);
        var identity=AirDropProtocol.DiscoverResponse(payload);
        string? contact=apple?.Match(AirDropProtocol.IdentityRecord(payload,"ReceiverRecordData"),session.PeerCertificate,session.PeerChain,contacts??[]);
        return candidate with{Address=peer.ToString(),Name=identity.Name,Model=identity.Model,Fingerprint=session.Fingerprint,Contact=contact};
    }
    internal static async Task<(bool Accepted,Dictionary<string,string> Hashes)> Send(LocalLink link,IPAddress peer,int port,
        string fingerprint,string name,AirDropFileOffer[] offers,string[] links,AirDropArchive.Source[] files,string[] directories,
        string format,string framing,Func<bool> allowed,Action<string,string?,long> progress,CancellationToken owner,AirDropAppleIdentity? apple=null)
    {
        OfflineTestGuard.RequireLive("AirDrop broadcasts");
        using var credentials=apple?.Open();
        using var certificate=apple==null?Certificate(link):null;
        string transfer=AirDropProtocol.TransferId(),serviceId=AirDropMdns.ServiceId();
        await using var session=await Connect(link,peer,port,fingerprint,credentials?.Certificate??certificate,allowed,owner,credentials?.Context).ConfigureAwait(false);
        progress("awaiting-receiver",null,0);
        using(var consent=CancellationTokenSource.CreateLinkedTokenSource(owner))
        {
            consent.CancelAfter(TimeSpan.FromSeconds(45));
            var ask=AirDropProtocol.AskRequest(name,serviceId,transfer,offers,links,apple?.RecordBytes());
            await session.Http.Post("/Ask",ask,consent.Token,chunked:true).ConfigureAwait(false);
            var response=await session.Http.ReadResponse(consent.Token).ConfigureAwait(false);
            if(response.Code!=200)return (false,new(StringComparer.Ordinal));
            _=await session.Http.ReadSmall(response,AirDropProtocol.MetadataLimit,consent.Token).ConfigureAwait(false);
        }
        if(links.Length>0)return (true,new(StringComparer.Ordinal));
        if(!allowed())throw new OperationCanceledException();
        bool dvzip=format=="dvzip";
        bool known=dvzip && framing=="length";
        long? contentLength=known?AirDropDvZip.StoredLength(AirDropArchive.Size(files,directories)):null;
        long total=files.Sum(file=>file.Bytes);
        await session.Http.Request("/Upload",dvzip?"application/x-dvzip":"application/x-cpio",contentLength,transfer,total,owner).ConfigureAwait(false);
        using var output=new AirDropHttp.Outgoing(session.Http,!known,contentLength);
        Dictionary<string,string> hashes;
        if(dvzip)
        {
            using var encoder=new AirDropDvZip.Writer(output,storedOnly:known);
            hashes=await AirDropArchive.Write(encoder,files,directories,allowed,
                (file,bytes)=>progress("sending",file,bytes),owner).ConfigureAwait(false);
            await encoder.Finish(owner).ConfigureAwait(false);
        }
        else
        {
            await using var gzip=new GZipStream(output,CompressionLevel.Fastest,leaveOpen:true);
            hashes=await AirDropArchive.Write(gzip,files,directories,allowed,
                (file,bytes)=>progress("sending",file,bytes),owner).ConfigureAwait(false);
        }
        await output.Finish(owner).ConfigureAwait(false);
        progress("awaiting-receipt",null,0);
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(owner);timeout.CancelAfter(TimeSpan.FromSeconds(40));
        var answer=await session.Http.ReadResponse(timeout.Token).ConfigureAwait(false);
        if(answer.Code!=200)throw new IOException(I18n.Diagnostic("The AirDrop counterpart did not confirm the full transmission.", "e85f0a095459"));
        _=await session.Http.ReadSmall(answer,AirDropProtocol.MetadataLimit,timeout.Token).ConfigureAwait(false);
        return (true,hashes);
    }
}
