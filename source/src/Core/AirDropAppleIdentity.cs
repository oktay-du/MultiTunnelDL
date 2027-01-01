using System.Globalization;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Org.BouncyCastle.Cms;

namespace MultiTunnelDL.Core;

public sealed record AirDropIdentityImport(string CertificatePath,string RecordPath,string[] TrustPaths,string? Password=null,bool Confirm=false)
{
    public override string ToString()=>"AirDrop Identity Import";
}
public sealed record AirDropIdentityView(string Fingerprint,DateTimeOffset Expires,int Contacts,string State);
public sealed record AirDropContactRequest(string Name,string[] Identifiers,string? Id=null,bool Confirm=false)
{public override string ToString()=>"AirDrop contact";}
public sealed record AirDropContactView(string Id,string Name,int Identifiers);
public sealed record AirDropContactForget(string Id,bool Confirm=false);
public sealed record AirDropIdentityForget(bool Confirm=false);

internal sealed record AirDropContact(string Id,string Name,string[] Hashes)
{
    internal AirDropContactView View=>new(Id,Name,Hashes.Length);
    internal static string Hash(string input)
    {
        string value=input.Trim();
        if(value.Length is <3 or >256||value.Any(char.IsControl))throw new FormatException(I18n.Diagnostic("Provide a contact email or international telephone number.", "6b7408e2761c"));
        if(value.Contains('@'))
        {
            if(value.Count(c=>c=='@')!=1||value.Any(char.IsWhiteSpace)||value.StartsWith('@')||value.EndsWith('@'))
                throw new FormatException(I18n.Diagnostic("Invalid contact email.", "4567e6499c23"));
            value=value.ToLowerInvariant();
        }
        else
        {
            value=new string(value.Where(c=>c is not (' ' or '-' or '(' or ')' or '.')).ToArray());
            if(value.StartsWith("00",StringComparison.Ordinal))value="+"+value[2..];
            if(value.Length is <8 or >16||value[0]!='+'||!value[1..].All(char.IsAsciiDigit))
                throw new FormatException(I18n.Diagnostic("Provide the telephone number with international code.", "13c35e1942d5"));
        }
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    }
}

internal sealed class AirDropAppleCredentials:IDisposable
{
    internal X509Certificate2 Certificate{get;}
    internal X509Certificate2Collection Chain{get;}
    internal SslStreamCertificateContext Context{get;}
    internal AirDropAppleCredentials(X509Certificate2 certificate,X509Certificate2Collection chain)
    {
        Certificate=certificate;Chain=chain;
        Context=SslStreamCertificateContext.Create(certificate,chain,offline:true);
    }
    public void Dispose()
    {
        Certificate.Dispose();
        foreach(X509Certificate2 item in Chain)item.Dispose();
    }
}

internal sealed record AirDropAppleIdentity(string Certificate,string Record,string[] Authorities,string Fingerprint,DateTimeOffset Expires)
{
    private const string AppleDevicePrefix="com.apple.idms.appleid.prd.";
    private static readonly string[] AppleRootPins=
    [
        "b0b1730ecbc7ff4505142c49f1295e6eda6bcaed7e2c68c5be91b5a11001f024",
        "c2b9b042dd57830e7d117dac55ac8ae19407d38e41d88f3215bc3a890444a050",
        "63343abfb89a6a03ebb57e9b3f5fa7be7c4f5c756f3017b3a8c488c3653e9179"
    ];
    private sealed record ValidatedRecord(string AltId,string EncId,string[] Hashes,DateTimeOffset Expires);
    public override string ToString()=>"Verified Apple AirDrop identity";
    internal AirDropIdentityView View(int contacts)=>new(Fingerprint,Expires,contacts,Expires>DateTimeOffset.UtcNow?"ready":"expired");
    internal byte[] RecordBytes()
    {
        if(Expires<=DateTimeOffset.UtcNow)throw new IOException(I18n.Diagnostic("Apple AirDrop identity has expired.", "d75d71564e0a"));
        return Convert.FromBase64String(Record);
    }
    internal AirDropAppleCredentials Open()
    {
        if(Expires<=DateTimeOffset.UtcNow)throw new IOException(I18n.Diagnostic("Apple AirDrop identity has expired.", "d75d71564e0a"));
        byte[] bytes=Convert.FromBase64String(Certificate);
        X509Certificate2? certificate=null;var chain=new X509Certificate2Collection();
        try
        {
            certificate=X509CertificateLoader.LoadPkcs12(bytes,null,
                OperatingSystem.IsWindows()?X509KeyStorageFlags.UserKeySet:X509KeyStorageFlags.EphemeralKeySet);
            if(!certificate.HasPrivateKey||LocalSendProtocol.Fingerprint(certificate)!=Fingerprint)
                throw new IOException(I18n.Diagnostic("Apple AirDrop keys no longer match.", "f128036fc8c0"));
            foreach(string authority in Authorities)
            {
                var item=X509CertificateLoader.LoadCertificate(Convert.FromBase64String(authority));
                if(!AppleRootPins.Contains(LocalSendProtocol.Fingerprint(item)))chain.Add(item);else item.Dispose();
            }
            var result=new AirDropAppleCredentials(certificate,chain);certificate=null;chain=new X509Certificate2Collection();return result;
        }
        finally
        {
            certificate?.Dispose();foreach(X509Certificate2 item in chain)item.Dispose();CryptographicOperations.ZeroMemory(bytes);
        }
    }
    private static byte[] ReadFile(string path,int maximum)
    {
        using var file=LocalShareFiles.Open(path);
        if(file.Length<=0||file.Length>maximum)throw new FormatException(I18n.Diagnostic("AirDrop identity file is missing or too large.", "4a7608e0e118"));
        var buffer=new byte[(int)file.Length];file.ReadExactly(buffer);return buffer;
    }
    internal static AirDropAppleIdentity Import(AirDropIdentityImport request)
    {
        if(request.TrustPaths is not {Length:>=1 and <=8})throw new FormatException(I18n.Diagnostic("Select Apple root certificate and, if necessary, intermediate certificates.", "817d22030f8d"));
        var authorities=new List<X509Certificate2>();var imported=new X509Certificate2Collection();
        byte[] pfx=ReadFile(request.CertificatePath,1024*1024),record=ReadFile(request.RecordPath,128*1024);
        try
        {
            foreach(string path in request.TrustPaths.Distinct(StringComparer.OrdinalIgnoreCase))
                authorities.Add(X509CertificateLoader.LoadCertificate(ReadFile(path,65536)));
            imported=X509CertificateLoader.LoadPkcs12Collection(pfx,request.Password,X509KeyStorageFlags.EphemeralKeySet|X509KeyStorageFlags.Exportable);
            var privateKeys=imported.Cast<X509Certificate2>().Where(item=>item.HasPrivateKey).ToArray();
            if(privateKeys.Length!=1)throw new FormatException(I18n.Diagnostic("Select an Apple device identity with exactly one private key.", "a7986d61199d"));
            var certificate=privateKeys[0];
            foreach(X509Certificate2 item in imported)
                if(!item.HasPrivateKey)authorities.Add(X509CertificateLoader.LoadCertificate(item.RawData));
            if(!authorities.Any(item=>AppleRootPins.Contains(LocalSendProtocol.Fingerprint(item))))
                throw new FormatException(I18n.Diagnostic("A well-known Apple root certificate from Apple PKI is missing.", "3e3443bac4e1"));
            if(!VerifyChain(certificate,authorities,false))throw new CryptographicException(I18n.Diagnostic("Apple device certificate could not be verified.", "206ef5799530"));
            var validation=VerifyRecord(record,authorities);
            if(!MatchesCertificate(certificate,validation))throw new CryptographicException(I18n.Diagnostic("Apple Device Certificate and Validation Dataset do not belong together.", "e067abf024b9"));
            DateTimeOffset expires=certificate.NotAfter.ToUniversalTime();if(validation.Expires<expires)expires=validation.Expires;
            byte[] normalized=certificate.Export(X509ContentType.Pkcs12);
            try{return new(Convert.ToBase64String(normalized),Convert.ToBase64String(record),
                authorities.Select(item=>Convert.ToBase64String(item.RawData)).Distinct(StringComparer.Ordinal).ToArray(),
                LocalSendProtocol.Fingerprint(certificate),expires);}
            finally{CryptographicOperations.ZeroMemory(normalized);}
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pfx);
            foreach(var certificate in authorities)certificate.Dispose();
            foreach(X509Certificate2 certificate in imported)certificate.Dispose();
        }
    }
    private static bool VerifyChain(X509Certificate2 certificate,IEnumerable<X509Certificate2> authorities,bool validation)
    {
        string leaf=certificate.GetNameInfo(X509NameType.SimpleName,false);
        if(validation?!leaf.StartsWith("Apple ID Validation Record",StringComparison.Ordinal):!leaf.StartsWith(AppleDevicePrefix,StringComparison.Ordinal))return false;
        using var chain=new X509Chain();
        chain.ChainPolicy.TrustMode=X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.DisableCertificateDownloads=true;chain.ChainPolicy.RevocationMode=X509RevocationMode.NoCheck;
        foreach(var item in authorities)
        {
            if(AppleRootPins.Contains(LocalSendProtocol.Fingerprint(item),StringComparer.Ordinal))chain.ChainPolicy.CustomTrustStore.Add(item);
            else chain.ChainPolicy.ExtraStore.Add(item);
        }
        if(chain.ChainPolicy.CustomTrustStore.Count==0||!chain.Build(certificate)||chain.ChainElements.Count<3)return false;
        string issuer=chain.ChainElements[1].Certificate.GetNameInfo(X509NameType.SimpleName,false);
        return validation?issuer.StartsWith("Apple Application Integration 2 CA",StringComparison.Ordinal):
            issuer.StartsWith("Apple Application Integration CA",StringComparison.Ordinal);
    }
    private static bool MatchesCertificate(X509Certificate2 certificate,ValidatedRecord record)
    {
        string subject=certificate.GetNameInfo(X509NameType.SimpleName,false);
        if(!subject.StartsWith(AppleDevicePrefix,StringComparison.Ordinal))return false;
        string id=subject[AppleDevicePrefix.Length..];
        return id.Equals(record.AltId,StringComparison.OrdinalIgnoreCase)||id.Equals(record.EncId,StringComparison.OrdinalIgnoreCase);
    }
    private static ValidatedRecord VerifyRecord(byte[] bytes,IEnumerable<X509Certificate2> authorities)
    {
        if(bytes.Length is <32 or >128*1024)throw new FormatException(I18n.Diagnostic("Apple Validation Dataset invalid.", "0648b12ad741"));
        var data=new CmsSignedData(bytes);var signers=data.GetSignerInfos().GetSigners().ToArray();
        if(signers.Length!=1||data.SignedContent==null)throw new CryptographicException(I18n.Diagnostic("Apple validation dataset does not have a unique signature.", "3519056ef2dd"));
        var store=data.GetCertificates();var signerCertificates=store.EnumerateMatches(signers[0].SignerID).Take(2).ToArray();
        if(signerCertificates.Length!=1||!signers[0].Verify(signerCertificates[0]))
            throw new CryptographicException(I18n.Diagnostic("Apple validation record has an invalid signature.", "fa82fd76849f"));
        var extra=new List<X509Certificate2>();
        try
        {
            foreach(var certificate in store.EnumerateMatches(null).Take(17))
                extra.Add(X509CertificateLoader.LoadCertificate(certificate.GetEncoded()));
            if(extra.Count>16)throw new FormatException(I18n.Diagnostic("Apple’s validation record contains too many certificates.", "602134e7db10"));
            using var signer=X509CertificateLoader.LoadCertificate(signerCertificates[0].GetEncoded());
            if(!VerifyChain(signer,authorities.Concat(extra),true))throw new CryptographicException(I18n.Diagnostic("Apple Validation Certificate is not trustworthy.", "b4419bfa6638"));
            using var content=new MemoryStream();data.SignedContent.Write(content);
            byte[] payload=content.ToArray();
            var map=payload.AsSpan().StartsWith("bplist00"u8)?AirPlayPlist.ReadObject(payload):ReadXml(payload);
            string Id(string key)=>map.TryGetValue(key,out var item)&&item is string id&&id.Length is >0 and <=128&&
                id.All(c=>char.IsAsciiLetterOrDigit(c)||c=='-')?id:throw new FormatException(I18n.Diagnostic("Apple account identifier is missing.", "f969e2a141e5"));
            string alt=Id("altDsID"),enc=Id("encDsID");
            if(!map.TryGetValue("ValidAsOf",out var stamp)||!map.TryGetValue("SuggestValidDuration",out var duration)||
                duration is not long seconds||seconds is <1 or >2592000)
                throw new FormatException(I18n.Diagnostic("Apple Validation Data Set is missing.", "d17eba454b9b"));
            DateTimeOffset valid=stamp switch
            {
                double relative when double.IsFinite(relative)&&relative is >0 and <4000000000d=>
                    new DateTimeOffset(2001,1,1,0,0,0,TimeSpan.Zero).AddSeconds(relative),
                DateTimeOffset xml=>xml,_=>throw new FormatException(I18n.Diagnostic("Apple Validation Date is invalid.", "2d16625bd2d7"))
            };
            DateTimeOffset expires=valid.AddSeconds(seconds),now=DateTimeOffset.UtcNow;
            if(valid>now.AddMinutes(5)||expires<=now)throw new CryptographicException(I18n.Diagnostic("Apple validation record has expired.", "fe1f98420def"));
            var hashes=new List<string>();
            foreach(string key in new[]{"ValidatedEmailHashes","ValidatedPhoneHashes"})
            {
                if(!map.TryGetValue(key,out var list))continue;
                if(list is not object?[] values||values.Length>64)throw new FormatException(I18n.Diagnostic("Apple Validation List is invalid.", "c608ca1b08a9"));
                foreach(var value in values)
                {
                    string? hash=value switch
                    {
                        byte[] binary when binary.Length==32=>Convert.ToHexStringLower(binary),
                        string hex when hex.Length==64&&hex.All(Uri.IsHexDigit)=>hex.ToLowerInvariant(),_=>null
                    };
                    if(hash==null)throw new FormatException(I18n.Diagnostic("Apple contact hash is invalid.", "2852dae0472d"));
                    hashes.Add(hash);
                }
            }
            return new(alt,enc,hashes.Distinct(StringComparer.Ordinal).ToArray(),expires);
        }
        finally{foreach(var item in extra)item.Dispose();}
    }
    private static Dictionary<string,object?> ReadXml(byte[] bytes)
    {
        using var stream=new MemoryStream(bytes,false);
        using var reader=XmlReader.Create(stream,new XmlReaderSettings{DtdProcessing=DtdProcessing.Ignore,XmlResolver=null,MaxCharactersInDocument=128*1024});
        var doc=XDocument.Load(reader);var elements=doc.Root?.Element("dict")?.Elements().ToArray();
        if(elements==null||elements.Length%2!=0||elements.Length>128)throw new FormatException(I18n.Diagnostic("Invalid Apple Validation Content.", "281dbd965f92"));
        object? Value(XElement value,int depth)
        {
            if(depth>3)throw new FormatException(I18n.Diagnostic("Apple validation content is too deep.", "e99cd426ab87"));
            return value.Name.LocalName switch
            {
                "string"=>value.Value,"integer"=>long.Parse(value.Value,NumberStyles.None,CultureInfo.InvariantCulture),
                "date"=>DateTimeOffset.Parse(value.Value,CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal),
                "data"=>Convert.FromBase64String(value.Value),
                "array"=>value.Elements().Take(65).Select(item=>Value(item,depth+1)).ToArray(),
                _=>null
            };
        }
        var result=new Dictionary<string,object?>(StringComparer.Ordinal);
        for(int i=0;i<elements.Length;i+=2)
        {
            if(elements[i].Name!="key"||!result.TryAdd(elements[i].Value,Value(elements[i+1],0)))
                throw new FormatException(I18n.Diagnostic("Invalid Apple Validation Content.", "281dbd965f92"));
        }
        return result;
    }
    internal string? Match(byte[]? data,X509Certificate? peer,byte[][]? observedChain,IReadOnlyList<AirDropContact> contacts)
    {
        if(data==null||peer==null||Expires<=DateTimeOffset.UtcNow)return null;
        var authorities=new List<X509Certificate2>();
        try
        {
            foreach(string value in Authorities)authorities.Add(X509CertificateLoader.LoadCertificate(Convert.FromBase64String(value)));
            foreach(byte[] value in (observedChain??[]).Take(8))authorities.Add(X509CertificateLoader.LoadCertificate(value));
            using var certificate=new X509Certificate2(peer);
            if(!VerifyChain(certificate,authorities,false))return null;
            var record=VerifyRecord(data,authorities);
            if(!MatchesCertificate(certificate,record))return null;
            var matching=contacts.FirstOrDefault(contact=>contact.Hashes.Intersect(record.Hashes,StringComparer.Ordinal).Any());
            return matching?.Name;
        }
        catch(Exception error)when(error is not (OutOfMemoryException or StackOverflowException or OperationCanceledException)){return null;}
        finally{foreach(var certificate in authorities)certificate.Dispose();}
    }
}
