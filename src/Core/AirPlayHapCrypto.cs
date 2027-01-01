using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

internal static class AirPlayHapCrypto
{
    // SRP-6a group from RFC 5054, appendix A (3072 bits, generator 5).
    private static readonly byte[] Prime=Convert.FromHexString(
        "FFFFFFFFFFFFFFFFC90FDAA22168C234C4C6628B80DC1CD129024E088A67CC74"+
        "020BBEA63B139B22514A08798E3404DDEF9519B3CD3A431B302B0A6DF25F1437"+
        "4FE1356D6D51C245E485B576625E7EC6F44C42E9A637ED6B0BFF5CB6F406B7ED"+
        "EE386BFB5A899FA5AE9F24117C4B1FE649286651ECE45B3DC2007CB8A163BF05"+
        "98DA48361C55D39A69163FA8FD24CF5F83655D23DCA3AD961C62F356208552BB"+
        "9ED529077096966D670C354E4ABC9804F1746C08CA18217C32905E462E36CE3B"+
        "E39E772C180E86039B2783A2EC07A28FB5C55DF06F4C52C9DE2BCBF695581718"+
        "3995497CEA956AE515D2261898FA051015728E5A8AAAC42DAD33170D04507A33"+
        "A85521ABDF1CBA64ECFB850458DBEF0A8AEA71575D060C7DB3970F85A6E1E4C7"+
        "ABF5AE8CDB0933D71E8C94E04A25619DCEE3D2261AD2EE6BF12FFA06D98A0864"+
        "D87602733EC86A64521F2B18177B200CBBE117577A615D6C770988C0BAD946E2"+
        "08E24FA074E5AB3143DB5BFCE0FD108E4B82D120A93AD2CAFFFFFFFFFFFFFFFF");
    private static readonly BigInteger N=Number(Prime);
    private static readonly byte[] Generator=[5];

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int SeedKeyPair([Out]byte[] publicKey,[Out]byte[] privateKey,[In]byte[] seed);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int SignDetached([Out]byte[] signature,out ulong length,[In]byte[] data,ulong size,[In]byte[] privateKey);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int VerifyDetached([In]byte[] signature,[In]byte[] data,ulong size,[In]byte[] publicKey);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int ScalarBase([Out]byte[] publicKey,[In]byte[] privateKey);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Scalar([Out]byte[] shared,[In]byte[] privateKey,[In]byte[] publicKey);

    private static BigInteger Number(byte[] bytes)=>new(bytes,isUnsigned:true,isBigEndian:true);
    private static byte[] Bytes(BigInteger value)=>value.ToByteArray(isUnsigned:true,isBigEndian:true);
    private static byte[] Pad(byte[] bytes)
    {
        if(bytes.Length>Prime.Length)throw new CryptographicException(I18n.Diagnostic("Invalid SRP value.", "2adcddf7db29"));
        var result=new byte[Prime.Length];
        bytes.CopyTo(result,Prime.Length-bytes.Length);
        return result;
    }
    internal static byte[] Join(params byte[][] fields)
    {
        var result=new byte[fields.Sum(field=>field.Length)];
        int offset=0;
        foreach(var field in fields){field.CopyTo(result,offset);offset+=field.Length;}
        return result;
    }
    private static byte[] Hash(params byte[][] fields)
    {
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA512);
        foreach(var field in fields)hash.AppendData(field);
        return hash.GetHashAndReset();
    }
    internal sealed record SrpProof(byte[] PublicKey,byte[] ClientProof,byte[] ServerProof,byte[] Key):IDisposable
    {
        public void Dispose(){CryptographicOperations.ZeroMemory(Key);CryptographicOperations.ZeroMemory(ServerProof);}
    }
    internal static SrpProof Srp(string pin,byte[] salt,byte[] receiverPublic)
    {
        if(salt.Length!=16 || receiverPublic.Length is <1 or >384)
            throw new CryptographicException(I18n.Diagnostic("Invalid coupling parameters.", "0cb5d1fdfcff"));
        BigInteger b=Number(receiverPublic);
        if(b<=0 || b>=N)throw new CryptographicException(I18n.Diagnostic("Invalid public SRP key.", "b557fcbd978c"));
        var secret=RandomNumberGenerator.GetBytes(32);
        var identity=Encoding.ASCII.GetBytes("Pair-Setup");
        var credentials=Encoding.ASCII.GetBytes("Pair-Setup:"+pin);
        byte[]? premaster=null,passwordHash=null,exponentHash=null;
        try
        {
            BigInteger a=Number(secret);
            BigInteger A=BigInteger.ModPow(5,a,N);
            var publicKey=Bytes(A);
            var bBytes=Bytes(b);
            var k=Number(Hash(Prime,Pad(Generator)));
            var u=Number(Hash(Pad(publicKey),Pad(bBytes)));
            if(u.IsZero)throw new CryptographicException(I18n.Diagnostic("Invalid SRP coupling response.", "4747255c923b"));
            passwordHash=Hash(credentials);
            exponentHash=Hash(salt,passwordHash);
            var x=Number(exponentHash);
            var baseValue=(b-k*BigInteger.ModPow(5,x,N))%N;
            if(baseValue.Sign<0)baseValue+=N;
            if(baseValue.IsZero)throw new CryptographicException(I18n.Diagnostic("Invalid common SRP key.", "8db95f465673"));
            premaster=Bytes(BigInteger.ModPow(baseValue,a+u*x,N));
            var key=Hash(premaster);
            var xor=Hash(Prime);
            var generatorHash=Hash(Generator);
            for(int i=0;i<xor.Length;i++)xor[i]^=generatorHash[i];
            var proof=Hash(xor,Hash(identity),salt,publicKey,bBytes,key);
            return new(publicKey,proof,Hash(publicKey,proof,key),key);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secret);
            CryptographicOperations.ZeroMemory(credentials);
            if(premaster!=null)CryptographicOperations.ZeroMemory(premaster);
            if(passwordHash!=null)CryptographicOperations.ZeroMemory(passwordHash);
            if(exponentHash!=null)CryptographicOperations.ZeroMemory(exponentHash);
        }
    }

    internal sealed class SrpServer:IDisposable
    {
        private BigInteger secret,verifier;
        private bool complete;
        internal byte[] Salt{get;}=RandomNumberGenerator.GetBytes(16);
        internal byte[] Public{get;}
        internal SrpServer(string pin)
        {
            if(!AirPlayHap.ValidPin(pin))throw new FormatException(I18n.Diagnostic("Invalid AirPlay receiver PIN.", "2a00310e11de"));
            byte[] password=Encoding.ASCII.GetBytes("Pair-Setup:"+pin);
            byte[] random=RandomNumberGenerator.GetBytes(32);
            byte[]? inner=null,outer=null;
            try
            {
                inner=Hash(password);outer=Hash(Salt,inner);
                verifier=BigInteger.ModPow(5,Number(outer),N);
                secret=Number(random);
                BigInteger k=Number(Hash(Prime,Pad(Generator)));
                Public=Bytes((k*verifier+BigInteger.ModPow(5,secret,N))%N);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(password);CryptographicOperations.ZeroMemory(random);
                if(inner!=null)CryptographicOperations.ZeroMemory(inner);
                if(outer!=null)CryptographicOperations.ZeroMemory(outer);
            }
        }
        internal (byte[] Key,byte[] Proof) Verify(byte[] clientPublic,byte[] clientProof)
        {
            if(complete || secret.IsZero || clientPublic.Length is <1 or >384 || clientProof.Length!=64)
                throw new CryptographicException(I18n.Diagnostic("Invalid AirPlay Coupling Proof.", "74b6c97601d7"));
            complete=true;
            BigInteger A=Number(clientPublic);
            if(A<=0 || A>=N)throw new CryptographicException(I18n.Diagnostic("Invalid public SRP key.", "b557fcbd978c"));
            byte[] publicKey=Bytes(A);
            BigInteger u=Number(Hash(Pad(publicKey),Pad(Public)));
            if(u.IsZero)throw new CryptographicException(I18n.Diagnostic("Invalid SRP session.", "4ba78d358bd4"));
            var baseValue=(A*BigInteger.ModPow(verifier,u,N))%N;
            if(baseValue.IsZero)throw new CryptographicException(I18n.Diagnostic("Invalid SRP session.", "4ba78d358bd4"));
            byte[] premaster=Bytes(BigInteger.ModPow(baseValue,secret,N));
            byte[] key=Hash(premaster);
            CryptographicOperations.ZeroMemory(premaster);
            secret=verifier=BigInteger.Zero;
            try
            {
                var xor=Hash(Prime);var generator=Hash(Generator);
                for(int i=0;i<xor.Length;i++)xor[i]^=generator[i];
                var expected=Hash(xor,Hash("Pair-Setup"u8.ToArray()),Salt,publicKey,Public,key);
                if(!CryptographicOperations.FixedTimeEquals(expected,clientProof))
                    throw new CryptographicException(I18n.Diagnostic("The AirPlay PIN is not right.", "c59d7c9ccb72"));
                return (key,Hash(publicKey,expected,key));
            }
            catch{CryptographicOperations.ZeroMemory(key);throw;}
        }
        public void Dispose(){complete=true;secret=verifier=BigInteger.Zero;}
    }

    internal static byte[] SigningPublic(byte[] seed)
    {
        var publicKey=new byte[32];var secret=new byte[64];
        try
        {
            if(seed.Length!=32 || SodiumLibrary.Export<SeedKeyPair>("crypto_sign_seed_keypair")(publicKey,secret,seed)!=0)
                throw new CryptographicException(I18n.Diagnostic("The coupling key could not be generated.", "d31aa1fc7467"));
            return publicKey;
        }
        finally{CryptographicOperations.ZeroMemory(secret);}
    }
    internal static byte[] Sign(byte[] seed,byte[] data)
    {
        var publicKey=new byte[32];var secret=new byte[64];var signature=new byte[64];
        try
        {
            if(seed.Length!=32 || SodiumLibrary.Export<SeedKeyPair>("crypto_sign_seed_keypair")(publicKey,secret,seed)!=0 ||
                SodiumLibrary.Export<SignDetached>("crypto_sign_detached")(signature,out ulong length,data,(ulong)data.Length,secret)!=0 || length!=64)
                throw new CryptographicException(I18n.Diagnostic("The AirPlay signature could not be generated.", "59a8d9d78435"));
            return signature;
        }
        finally{CryptographicOperations.ZeroMemory(secret);}
    }
    internal static void Verify(byte[] key,byte[] data,byte[] signature)
    {
        if(key.Length!=32 || signature.Length!=64 ||
            SodiumLibrary.Export<VerifyDetached>("crypto_sign_verify_detached")(signature,data,(ulong)data.Length,key)!=0)
            throw new CryptographicException(I18n.Diagnostic("The signature of the AirPlay device is not correct.", "320d0ab0d878"));
    }
    internal static byte[] EphemeralPublic(byte[] secret)
    {
        var result=new byte[32];
        if(secret.Length!=32 || SodiumLibrary.Export<ScalarBase>("crypto_scalarmult_curve25519_base")(result,secret)!=0)
            throw new CryptographicException(I18n.Diagnostic("The AirPlay session key could not be generated.", "d19d3b4b70aa"));
        return result;
    }
    internal static byte[] Shared(byte[] secret,byte[] peer)
    {
        var result=new byte[32];
        if(secret.Length!=32 || peer.Length!=32 ||
            SodiumLibrary.Export<Scalar>("crypto_scalarmult_curve25519")(result,secret,peer)!=0)
        {
            CryptographicOperations.ZeroMemory(result);
            throw new CryptographicException(I18n.Diagnostic("Invalid AirPlay public session key.", "29248774c016"));
        }
        return result;
    }
    internal static byte[] Derive(byte[] key,string salt,string info)=>
        HKDF.DeriveKey(HashAlgorithmName.SHA512,key,32,Encoding.ASCII.GetBytes(salt),Encoding.ASCII.GetBytes(info));
    private static byte[] MessageNonce(string message)
    {
        if(message.Length!=8)throw new ArgumentException("Invalid HAP message nonce.");
        var nonce=new byte[12];Encoding.ASCII.GetBytes(message).CopyTo(nonce,4);return nonce;
    }
    internal static byte[] Encrypt(byte[] key,string message,byte[] data)
    {
        var result=new byte[data.Length+16];
        using var cipher=new ChaCha20Poly1305(key);
        cipher.Encrypt(MessageNonce(message),data,result.AsSpan(0,data.Length),result.AsSpan(data.Length));
        return result;
    }
    internal static byte[] Decrypt(byte[] key,string message,byte[] data)
    {
        if(data.Length<16)throw new CryptographicException(I18n.Diagnostic("Invalid encrypted AirPlay response.", "d7f419e7b080"));
        var result=new byte[data.Length-16];
        using var cipher=new ChaCha20Poly1305(key);
        cipher.Decrypt(MessageNonce(message),data.AsSpan(0,result.Length),data.AsSpan(result.Length),result);
        return result;
    }
}
