using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

// Slots only exist inside the Windows-protected local index. Password slots never contain a second, plain copy.
internal sealed record UserKeySlot
{
    public int Version {get;init;}=1;
    public byte[] Salt {get;init;}=[];
    public required byte[] Material {get;init;}
    public byte[]? Rescue {get;init;}
    public FidoBinding[] Keys {get;init;}=[];
    internal bool RequiresPassword=>Salt.Length>0;
    internal bool Valid=>Keys!=null && ((Version==1 && Keys.Length==0 && Salt is {Length:0} && Material is {Length:32} && Rescue==null) ||
        (Salt is {Length:16} && Material is {Length:60} && Rescue is null or {Length:60} &&
         (Version is 1 or 2 && Keys.Length==0 || Version==3 && FidoBinding.IsSet(Keys))));

    // Version 1 remains readable for existing installations. No algorithm fallback on authentication failure.
    private static void Derive(int version,ReadOnlySpan<char> password,byte[] salt,Span<byte> destination)
    {
        if(password.Length is <12 or >256 || password.IsWhiteSpace())
            throw new FormatException(I18n.Diagnostic("Enter a password with 12 to 256 characters.", "ee3a830e9a02"));
        if(version==1)Rfc2898DeriveBytes.Pbkdf2(password,salt,destination,1_000_000,HashAlgorithmName.SHA256);
        else if(version is 2 or 3)ArgonKey.Derive(password,salt,destination);
        else throw new CryptographicException(I18n.Diagnostic("Unknown key version.", "12b618815c5c"));
    }

    internal static UserKeySlot Generate(string id,ReadOnlySpan<char> password)
    {
        byte[] key=RandomNumberGenerator.GetBytes(32);
        if(password.IsEmpty)return new(){Material=key};
        try { return Wrap(id,password,key); }
        finally{CryptographicOperations.ZeroMemory(key);}
    }

    internal static UserKeySlot Wrap(string id,ReadOnlySpan<char> password,byte[] key,byte[]? rescue=null,FidoBinding[]? bindings=null)
    {
        if(key.Length!=32)throw new CryptographicException(I18n.Diagnostic("Invalid profile key.", "63ba25b73822"));
        Span<byte> wrap=stackalloc byte[32];
        try
        {
            var salt=RandomNumberGenerator.GetBytes(16);
            int version=bindings is {Length:>0}?3:2;
            Derive(version,password,salt,wrap);
            var slot=new UserKeySlot{Version=version,Salt=salt,Rescue=rescue,Keys=bindings??[],
                Material=Transform(wrap,id,Purpose(version),key,true)};
            if(!slot.Valid)throw new CryptographicException(I18n.Diagnostic("Invalid key binding.", "0a9ed93ce524"));
            return slot;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(wrap);
        }
    }

    internal byte[] Open(string id,ReadOnlySpan<char> password)
    {
        if(Version==3)throw new UnauthorizedAccessException(I18n.Diagnostic("The FIDO2 key is required.", "2d32eab7a381"));
        return OpenGate(id,password);
    }

    private static string Purpose(int version)=>version switch {1=>"wrap",2=>"wrap-argon2id-v2",3=>"gate-fido-v3",_=>throw new CryptographicException()};

    // With FIDO2 this only releases an intermediate secret, never the profile key.
    internal byte[] OpenGate(string id,ReadOnlySpan<char> password)
    {
        if(!Valid)throw new CryptographicException(I18n.Diagnostic("Invalid profile key.", "63ba25b73822"));
        if(!RequiresPassword)return Material.ToArray();
        Span<byte> wrap=stackalloc byte[32];
        try
        {
            Derive(Version,password,Salt,wrap);
            return Transform(wrap,id,Purpose(Version),Material,false);
        }
        finally{CryptographicOperations.ZeroMemory(wrap);}
    }

    internal static byte[] Transform(ReadOnlySpan<byte> key,string id,string purpose,byte[] data,bool encrypt)
    {
        var aad=Encoding.UTF8.GetBytes("MultiTunnelDL/local-user/v1/"+id+"/"+purpose);
        using var cipher=new AesGcm(key,16);
        if(encrypt)
        {
            var result=new byte[checked(28+data.Length)];
            var nonce=result.AsSpan(0,12);
            RandomNumberGenerator.Fill(nonce);
            cipher.Encrypt(nonce,data,result.AsSpan(28),result.AsSpan(12,16),aad);
            return result;
        }
        if(data.Length<28)throw new CryptographicException(I18n.Diagnostic("Invalid profile data.", "b33113323007"));
        var plain=new byte[data.Length-28];
        cipher.Decrypt(data.AsSpan(0,12),data.AsSpan(28),data.AsSpan(12,16),plain,aad);
        return plain;
    }
}
