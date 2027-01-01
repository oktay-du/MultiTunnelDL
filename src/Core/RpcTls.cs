using System.Net;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace MultiTunnelDL.Core;

public sealed record NfsTlsIdentityRequest(bool Confirm=false);
public sealed record NfsTlsIdentityView(string Fingerprint,DateTimeOffset Expires);

internal sealed record NfsTlsIdentity(string Certificate)
{
    public override string ToString()=>"NFS TLS identity";
    internal static NfsTlsIdentity Create()
    {
        using var key=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request=new CertificateRequest("CN=MultiTunnelDL NFS",key,HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false,false,0,true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature,true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection
        {
            new("1.3.6.1.5.5.7.3.1"),new("1.3.6.1.5.5.7.3.2"),
            new("1.3.6.1.5.5.7.3.33"),new("1.3.6.1.5.5.7.3.34")
        },false));
        using var certificate=request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1),DateTimeOffset.UtcNow.AddYears(5));
        byte[] data=certificate.Export(X509ContentType.Pkcs12);
        try{return new(Convert.ToBase64String(data));}
        finally{CryptographicOperations.ZeroMemory(data);}
    }
    internal X509Certificate2 Open()
    {
        byte[] data=Convert.FromBase64String(Certificate);
        try{return X509CertificateLoader.LoadPkcs12(data,null,OperatingSystem.IsWindows()?X509KeyStorageFlags.UserKeySet:X509KeyStorageFlags.EphemeralKeySet);}
        finally{CryptographicOperations.ZeroMemory(data);}
    }
    internal NfsTlsIdentityView View()
    {
        using var certificate=Open();
        return new(LocalSendProtocol.Fingerprint(certificate),certificate.NotAfter.ToUniversalTime());
    }
}

internal static class RpcTls
{
    private const uint AuthTls=7;
    private static readonly SslApplicationProtocol SunRpc=new("sunrpc");
    internal static string? Fingerprint(string? value)
    {
        if(string.IsNullOrWhiteSpace(value))return null;
        string normalized=value.Replace(":","",StringComparison.Ordinal).Trim().ToLowerInvariant();
        if(normalized.Length!=64||!normalized.All(Uri.IsHexDigit))throw new FormatException(I18n.Diagnostic("NFS-TLS fingerprint shall contain SHA-256.", "fb4c3feb12b7"));
        return normalized;
    }
    private static bool Valid(X509Certificate? certificate,string? pin)
    {
        if(certificate==null)return false;
        using var parsed=new X509Certificate2(certificate);
        DateTime now=DateTime.UtcNow;
        return now>=parsed.NotBefore.ToUniversalTime()&&now<=parsed.NotAfter.ToUniversalTime()&&
            (pin==null||LocalSendProtocol.Fingerprint(parsed)==pin);
    }
    private static void ValidateTransport(SslStream tls)
    {
        if(!tls.IsEncrypted||!tls.IsSigned||tls.SslProtocol!=SslProtocols.Tls13||
            tls.NegotiatedApplicationProtocol!=SunRpc&&tls.NegotiatedApplicationProtocol!=default)
            throw new AuthenticationException(I18n.Diagnostic("RPC-over-TLS could not be manufactured with TLS 1.3.", "e5537dd51bdd"));
    }
    internal static async Task<SslStream> Client(Stream stream,IPAddress peer,string? pin,NfsTlsIdentity? identity,bool probe,CancellationToken token)
    {
        if(pin==null&&!probe)throw new AuthenticationException(I18n.Diagnostic("NFS-TLS requires a confirmed server fingerprint.", "cb9633c12b27"));
        uint xid=(uint)RandomNumberGenerator.GetInt32(1,int.MaxValue);
        byte[] request=new XdrWriter().UInt(xid).UInt(0).UInt(2).UInt(100003).UInt(4).UInt(0)
            .UInt(AuthTls).Opaque([]).UInt(0).Opaque([]).Bytes();
        await OncRpcServer.Send(stream,request,token).ConfigureAwait(false);
        var answer=new XdrReader(await OncRpcServer.Receive(stream,token).ConfigureAwait(false));
        if(answer.UInt()!=xid||answer.UInt()!=1||answer.UInt()!=0||answer.UInt()!=0||
            !answer.Opaque(8).AsSpan().SequenceEqual("STARTTLS"u8))
            throw new AuthenticationException(I18n.Diagnostic("The NFS counterpart does not offer RPC-over-TLS.", "62b0b3ff8e66"));
        _=answer.UInt();
        using var certificate=probe?null:identity?.Open();
        var tls=new SslStream(stream,leaveInnerStreamOpen:false,(_,remote,_,_)=>Valid(remote,pin));
        try
        {
            await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost=peer.ToString(),EnabledSslProtocols=SslProtocols.Tls13,
                ApplicationProtocols=[SunRpc],CertificateRevocationCheckMode=X509RevocationMode.NoCheck,
                AllowTlsResume=false,CertificateChainPolicy=new X509ChainPolicy{DisableCertificateDownloads=true,RevocationMode=X509RevocationMode.NoCheck},
                ClientCertificates=certificate==null?null:new X509CertificateCollection{certificate}
            },token).ConfigureAwait(false);
            ValidateTransport(tls);return tls;
        }
        catch{await tls.DisposeAsync().ConfigureAwait(false);throw;}
    }
    internal static bool IsProbe(byte[] packet,uint program,uint version,out uint xid)
    {
        xid=0;var reader=new XdrReader(packet);
        xid=reader.UInt();
        if(reader.UInt()!=0||reader.UInt()!=2||reader.UInt()!=program||reader.UInt()!=version||reader.UInt()!=0||
            reader.UInt()!=AuthTls)return false;
        return reader.Opaque(400).Length==0&&reader.UInt()==0&&reader.Opaque(400).Length==0&&reader.Remaining==0;
    }
    internal static async Task<SslStream> Server(Stream stream,uint xid,X509Certificate2 certificate,string? clientPin,CancellationToken token)
    {
        byte[] answer=new XdrWriter().UInt(xid).UInt(1).UInt(0).UInt(0).Opaque("STARTTLS"u8).UInt(0).Bytes();
        await OncRpcServer.Send(stream,answer,token).ConfigureAwait(false);
        var tls=new SslStream(stream,leaveInnerStreamOpen:true,(_,remote,_,_)=>clientPin==null||Valid(remote,clientPin));
        try
        {
            await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificate=certificate,EnabledSslProtocols=SslProtocols.Tls13,ApplicationProtocols=[SunRpc],
                ClientCertificateRequired=clientPin!=null,CertificateRevocationCheckMode=X509RevocationMode.NoCheck,
                AllowTlsResume=false,CertificateChainPolicy=new X509ChainPolicy{DisableCertificateDownloads=true,RevocationMode=X509RevocationMode.NoCheck}
            },token).ConfigureAwait(false);
            ValidateTransport(tls);
            if(clientPin!=null&&!Valid(tls.RemoteCertificate,clientPin))
                throw new AuthenticationException(I18n.Diagnostic("The NFS-TLS client does not have the selected fingerprint.", "d09b7008cc5b"));
            return tls;
        }
        catch{await tls.DisposeAsync().ConfigureAwait(false);throw;}
    }
}
