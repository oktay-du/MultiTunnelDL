using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Org.BouncyCastle.X509;

namespace MultiTunnelDL.Core;

public sealed record XiaomiLyraIdentityView(bool Available,int DeviceType=0,string? DeviceId=null,DateTimeOffset? Expires=null,string? Issue=null,
    string? CertificateFingerprint=null);

// Account-bound Lyra credentials. Certificate verification is confined to
// this provider's imported issuer, without adding roots to the Windows store.
internal sealed class XiaomiLyraIdentity:IDisposable
{
    private sealed record Saved(string UserId,string DeviceId,int Type,byte[] PrivateKey,byte[] Issuer,byte[] Certificate);
    private sealed record CachedPeer(string ShortId,int Type,byte[] Certificate);
    private static readonly object Gate=new();
    private readonly ECDsa signing;
    private readonly byte[] issuer;
    private readonly string profile;
    internal string UserId{get;}
    internal int Type{get;}
    internal string FullId{get;}
    internal string ShortId=>FullId[..8];
    internal string AccountId=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(UserId)));
    internal byte[] Certificate{get;}
    internal DateTimeOffset Expires{get;}
    private static string PathName(int type)=>Path.Combine(Storage.Root,type==21?"xiaomi-lyra-receive.dat":"xiaomi-lyra-send.dat");
    private string PeerCache=>Path.Combine(profile,Type==21?"xiaomi-lyra-peer-receive.dat":"xiaomi-lyra-peer-send.dat");

    private XiaomiLyraIdentity(Saved saved)
    {
        if(saved.Type is not (4 or 21)||saved.UserId.Length is <1 or >128||saved.DeviceId.Length is <1 or >256)
            throw new FormatException(I18n.Diagnostic("Xiaomi Lyra identity is invalid.", "efd50471284a"));
        UserId=saved.UserId;Type=saved.Type;profile=Storage.Root;
        FullId=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(saved.DeviceId)));
        Certificate=saved.Certificate;issuer=saved.Issuer;
        signing=ECDsa.Create();
        try
        {
            signing.ImportPkcs8PrivateKey(saved.PrivateKey,out int count);
            if(count!=saved.PrivateKey.Length||signing.KeySize!=256)throw new CryptographicException(I18n.Diagnostic("Lyra requires a P-256 device key.", "df46583acbc4"));
            using var verified=Verify(Certificate,Type,FullId);
            if(!verified.ExportSubjectPublicKeyInfo().AsSpan().SequenceEqual(signing.ExportSubjectPublicKeyInfo()))
                throw new CryptographicException(I18n.Diagnostic("Lyra device identifiers and private keys do not match.", "1231941d0686"));
            using var certificate=X509CertificateLoader.LoadCertificate(Certificate);
            Expires=new DateTimeOffset(certificate.NotAfter.ToUniversalTime());
        }
        catch{signing.Dispose();throw;}
    }

    private static string Base64Url(byte[] bytes)=>Convert.ToBase64String(bytes).TrimEnd('=').Replace('+','-').Replace('/','_');
    internal static string DeviceHash(string deviceId)=>Base64Url(SHA256.HashData(Encoding.UTF8.GetBytes(deviceId)));
    internal static string DeviceSubject(string userId,string deviceId,int type)
    {
        string device=DeviceHash(deviceId);
        string account=Base64Url(SHA256.HashData(Encoding.UTF8.GetBytes(device+userId)));
        return "lyra."+account+"."+device+"."+type;
    }
    private static byte[] FromBase64Url(string encoded)
    {
        string value=encoded.Replace('-','+').Replace('_','/');
        return Convert.FromBase64String(value.PadRight((value.Length+3)/4*4,'='));
    }
    internal ECDsa Verify(byte[] encoded,int kind,string id)
    {
        if(encoded.Length is <1 or >32768||issuer.Length is <1 or >32768||
            id.Length is not (8 or 64)||!id.All(Uri.IsHexDigit))
            throw new CryptographicException(I18n.Diagnostic("Invalid Lyra Device Certificate.", "a362042204b7"));
        var parser=new X509CertificateParser();
        var authority=parser.ReadCertificate(issuer);
        var leaf=parser.ReadCertificate(encoded);
        authority.CheckValidity();leaf.CheckValidity();
        if(!leaf.IssuerDN.Equivalent(authority.SubjectDN))
            throw new CryptographicException(I18n.Diagnostic("Lyra exhibitors are not right.", "4db503cb980c"));
        leaf.Verify(authority.GetPublicKey());
        using var cert=X509CertificateLoader.LoadCertificate(encoded);
        string[] parts=cert.GetNameInfo(X509NameType.SimpleName,false).Split('.');
        if(parts.Length is not (4 or 5)||parts[0]!="lyra"||!int.TryParse(parts[3],out int foundKind)||foundKind!=kind||
            parts.Length==5&&(!uint.TryParse(parts[4],out uint flags)||(flags&1)!=0))
            throw new CryptographicException(I18n.Diagnostic("Lyra certificate does not belong to the announced device type.", "175819beb69c"));
        string expectedAccount=Base64Url(SHA256.HashData(Encoding.UTF8.GetBytes(parts[2]+UserId)));
        byte[] device=FromBase64Url(parts[2]);
        if(parts[1]!=expectedAccount||device.Length!=32||!Convert.ToHexString(device).StartsWith(id,StringComparison.OrdinalIgnoreCase))
            throw new CryptographicException(I18n.Diagnostic("Lyra device does not belong to the selected Xiaomi account.", "65d461e5917c"));
        var publicKey=cert.GetECDsaPublicKey();
        if(publicKey?.KeySize==256)return publicKey;
        publicKey?.Dispose();
        throw new CryptographicException(I18n.Diagnostic("Lyra certificate does not use a P-256 key.", "d363788c39f2"));
    }
    internal byte[] Sign(byte[] message)=>signing.SignData(message,HashAlgorithmName.SHA256,DSASignatureFormat.Rfc3279DerSequence);

    internal byte[]? Cached(string shortId,int type)
    {
        lock(Gate)
        {
            TvLibrary.Require(profile);
            return (Storage.ReadProtected<CachedPeer[]>(PeerCache)??[]).FirstOrDefault(item=>item.Type==type&&
                item.ShortId.Equals(shortId,StringComparison.OrdinalIgnoreCase))?.Certificate;
        }
    }
    internal void Remember(string shortId,int type,byte[] certificate)
    {
        lock(Gate)
        {
            TvLibrary.Require(profile);
            var previous=Storage.ReadProtected<CachedPeer[]>(PeerCache)??[];
            var entries=previous.Where(item=>item.Type!=type||!item.ShortId.Equals(shortId,StringComparison.OrdinalIgnoreCase)).Take(127);
            Storage.WriteProtected(PeerCache,new[]{new CachedPeer(shortId,type,certificate)}.Concat(entries).ToArray());
        }
    }

    private static byte[] ReadSmall(string directory,string file,int maximum)
    {
        string path=LocalShareFiles.ValidatePath(Path.Combine(directory,file));
        using var stream=LocalShareFiles.Open(path);
        if(stream.Length is <1||stream.Length>maximum)throw new FormatException((I18n.Diagnostic("The Xiaomi identity file", "2e21b6497617") + " ")+file+(" " + I18n.Diagnostic("It has an invalid size.", "7449ad2c4875")));
        var bytes=new byte[(int)stream.Length];stream.ReadExactly(bytes);return bytes;
    }
    internal static XiaomiLyraIdentityView Import(string folder)
    {
        TvLibrary.Require();
        string profile=Storage.Root;
        string directory=LocalShareFiles.ValidatePath(folder);
        byte[] credentials=ReadSmall(directory,"credentials.json",65536);
        try
        {
            using var account=JsonDocument.Parse(credentials);
            using var device=JsonDocument.Parse(ReadSmall(directory,"device.json",65536));
            var identity=account.RootElement;
            var advertised=device.RootElement;
            string user=HuaweiDiscovery.Text(identity,"UserId"),deviceId=HuaweiDiscovery.Text(advertised,"DeviceId");
            if(user.Length==0)user=HuaweiDiscovery.Text(identity,"user_id");
            if(deviceId.Length==0)deviceId=HuaweiDiscovery.Text(advertised,"device_id");
            int type=HuaweiDiscovery.Number(advertised,"DeviceType");
            if(type<0)type=HuaweiDiscovery.Number(advertised,"device_type");
            string sid=HuaweiDiscovery.Text(identity,"Sid");
            if(sid.Length==0)sid=HuaweiDiscovery.Text(identity,"sid");
            if(sid!="miconnect"||type is not (4 or 21))
                throw new FormatException(I18n.Diagnostic("Select a registered Xiaomi HyperConnect device identity.", "e87da53b6270"));
            using var key=ECDsa.Create();
            byte[] keyFile=ReadSmall(directory,"device-key.pem",32768);
            try{key.ImportFromPem(Encoding.UTF8.GetString(keyFile));}
            finally{CryptographicOperations.ZeroMemory(keyFile);}
            using var authority=X509Certificate2.CreateFromPem(Encoding.UTF8.GetString(ReadSmall(directory,"cert2.pem",65536)));
            using var certificate=X509Certificate2.CreateFromPem(Encoding.UTF8.GetString(ReadSmall(directory,"cert3.pem",65536)));
            var saved=new Saved(user,deviceId,type,key.ExportPkcs8PrivateKey(),authority.RawData,certificate.RawData);
            try
            {
                using var validated=new XiaomiLyraIdentity(saved);
                lock(Gate){TvLibrary.Require(profile);Storage.WriteProtected(PathName(type),saved);}
                return validated.View();
            }
            finally{CryptographicOperations.ZeroMemory(saved.PrivateKey);}
        }
        finally{CryptographicOperations.ZeroMemory(credentials);}
    }

    internal static XiaomiLyraIdentity Load(bool receiving)
    {
        lock(Gate)
        {
            TvLibrary.Require();
            var saved=Storage.ReadProtected<Saved>(PathName(receiving?21:4));
            if(saved==null&&!receiving)saved=Storage.ReadProtected<Saved>(PathName(21));
            if(saved==null)throw new IOException(I18n.Diagnostic("Set up a suitable registered Xiaomi device identity.", "3396449150be"));
            try{return new XiaomiLyraIdentity(saved);}
            finally{CryptographicOperations.ZeroMemory(saved.PrivateKey);}
        }
    }
    internal static (string DeviceId,byte[] Key) RegistrationKey(string userId,int type,string profile)
    {
        lock(Gate)
        {
            TvLibrary.Require(profile);
            var saved=Storage.ReadProtected<Saved>(PathName(type));
            if(saved!=null)
            {
                if(saved.UserId==userId&&saved.Type==type)return (saved.DeviceId,saved.PrivateKey);
                CryptographicOperations.ZeroMemory(saved.PrivateKey);
            }
            using var key=ECDsa.Create(ECCurve.NamedCurves.nistP256);
            return ("windows-"+Guid.NewGuid().ToString("N"),key.ExportPkcs8PrivateKey());
        }
    }
    internal static XiaomiLyraIdentityView SaveRegistered(string userId,string deviceId,int type,byte[] key,byte[] authority,
        byte[] certificate,string profile)
    {
        var saved=new Saved(userId,deviceId,type,key,authority,certificate);
        using var validated=new XiaomiLyraIdentity(saved);
        lock(Gate)
        {
            TvLibrary.Require(profile);
            Storage.WriteProtected(PathName(type),saved);
            return validated.View();
        }
    }
    internal static XiaomiLyraIdentityView Inspect(bool receiving)
    {
        try{using var identity=Load(receiving);return identity.View();}
        catch(Exception error)when(error is not OutOfMemoryException){return new(false,Issue:TvLibrary.Title(error.Message,160));}
    }
    internal static bool Forget(int type)
    {
        TvLibrary.Require();
        if(type is not (4 or 21))throw new FormatException(I18n.Diagnostic("Select Xiaomi device type.", "83b117d017bb"));
        lock(Gate)
        {
            string path=PathName(type);
            if(!File.Exists(path))return false;
            File.Delete(path);
            string cache=Path.Combine(Storage.Root,type==21?"xiaomi-lyra-peer-receive.dat":"xiaomi-lyra-peer-send.dat");
            if(File.Exists(cache))File.Delete(cache);
            return true;
        }
    }
    private XiaomiLyraIdentityView View()=>new(true,Type,ShortId,Expires,CertificateFingerprint:Convert.ToHexString(SHA256.HashData(Certificate)));
    public void Dispose()=>signing.Dispose();
}
