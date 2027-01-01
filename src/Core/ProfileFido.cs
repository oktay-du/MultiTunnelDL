using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MultiTunnelDL.Core;

internal interface IProfileAuthenticator
{
    byte[] Register(string user,byte[] clientData,byte[][] exclude);
    FidoAssertion Assert(byte[] clientData,byte[][] allow,byte[] salt);
}
internal sealed record FidoAssertion(byte[] Credential,byte[] Data,byte[] Signature,byte[] Prf,byte[] User);
internal sealed record FidoBinding(byte[] Id,byte[] X,byte[] Y,byte[] Salt,byte[] Sealed)
{
    internal static bool IsSet(FidoBinding[] list)=>list.Length is >0 and <=4 &&
        list.All(b=>b is {Id.Length:>0 and <=1023,X.Length:32,Y.Length:32,Salt.Length:32,Sealed.Length:60} &&
            b.Salt.AsSpan().SequenceEqual(list[0].Salt)) &&
        list.DistinctBy(b=>Convert.ToHexString(b.Id)).Count()==list.Length;
}

// We verify the signed challenge and require the key-specific PRF for the AEAD operation.
// Attestation is deliberately "none": no vendor trust or hardware provenance claim.
internal static class ProfileFido
{
    internal const string Domain="multitunneldl.localhost";
    private static readonly byte[] Rp=SHA256.HashData(Encoding.UTF8.GetBytes(Domain));
    private static byte[] Client(bool registering)=>JsonSerializer.SerializeToUtf8Bytes(new {
        type=registering?"webauthn.create":"webauthn.get",
        challenge=Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+','-').Replace('/','_'),
        origin="https://"+Domain,crossOrigin=false});

    private static CryptographicException Invalid()=>new("FIDO2 response invalid or key not suitable.");
    private static void CheckHeader(ReadOnlySpan<byte> data,bool creation)
    {
        // Require user presence and user verification. Exclude syncable credentials and unrequested attestation data.
        if(data.Length is <37 or >65536 || !CryptographicOperations.FixedTimeEquals(data[..32],Rp) ||
            (data[32]&0x5d)!=(creation?0x45:5))throw Invalid();
    }

    private static FidoBinding Parse(byte[] data,byte[] salt)
    {
        CheckHeader(data,true);
        if(data.Length<56)throw Invalid();
        int size=BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(53));
        if(size is <1 or >1023 || data.Length<=55+size)throw Invalid();
        var raw=data.AsSpan(55+size);
        // Restricted, canonical-length COSE_Key with exactly kty, alg, crv, x and y. No generic CBOR decoder.
        if(raw.Length<77 || raw[0]!=0xa5)throw Invalid();
        int seen=0,i=1;
        byte[] x=[],y=[];
        for(int n=0;n<5;n++)
        {
            if(i+2>raw.Length)throw Invalid();
            switch(raw[i++])
            {
                case 1 when raw[i++]==2:seen|=1;break;
                case 3 when raw[i++]==0x26:seen|=2;break;
                case 0x20 when raw[i++]==1:seen|=4;break;
                case 0x21:case 0x22:
                    bool first=raw[i-1]==0x21;
                    if(i+34>raw.Length || raw[i++]!=0x58 || raw[i++]!=32)throw Invalid();
                    if(first){seen|=8;x=raw.Slice(i,32).ToArray();}
                    else {seen|=16;y=raw.Slice(i,32).ToArray();}
                    i+=32;
                    break;
                default:throw Invalid();
            }
        }
        if(seen!=31 || (data[32]&128)==0 && raw.Length!=i)throw Invalid();
        return new(data.AsSpan(55,size).ToArray(),x,y,salt,[]);
    }

    internal static FidoBinding Add(IProfileAuthenticator auth,string id,FidoBinding[] previous,byte[] gate,byte[] dataKey)
    {
        if(previous.Length>=4)throw new InvalidOperationException(I18n.Diagnostic("A maximum of four keys per profile.", "83bf70702e9b"));
        var salt=previous.Length==0?RandomNumberGenerator.GetBytes(32):previous[0].Salt;
        var key=Parse(auth.Register(id,Client(true),previous.Select(b=>b.Id).ToArray()),salt);
        if(previous.Any(b=>b.Id.AsSpan().SequenceEqual(key.Id)))throw Invalid();
        var bound=key with {Sealed=Use(auth,id,[key],gate,dataKey)};
        // Confirm a second assertion returns a stable PRF before replacing the password-only slot.
        var check=Open(auth,id,[bound],gate);
        try{if(!CryptographicOperations.FixedTimeEquals(check,dataKey))throw Invalid();}
        finally{CryptographicOperations.ZeroMemory(check);}
        return bound;
    }

    internal static byte[] Open(IProfileAuthenticator auth,string id,FidoBinding[] keys,byte[] gate)
    {
        if(!FidoBinding.IsSet(keys))throw Invalid();
        return Use(auth,id,keys,gate,null);
    }

    private static byte[] Use(IProfileAuthenticator auth,string id,FidoBinding[] keys,byte[] gate,byte[]? toWrap)
    {
        var request=Client(false);
        var response=auth.Assert(request,keys.Select(b=>b.Id).ToArray(),keys[0].Salt);
        Span<byte> combined=stackalloc byte[32];
        try
        {
            var key=keys.SingleOrDefault(k=>k.Id.AsSpan().SequenceEqual(response.Credential))??throw Invalid();
            CheckHeader(response.Data,false);
            if(gate.Length!=32 || response.Prf.Length!=32 || response.Prf.AsSpan().IndexOfAnyExcept((byte)0)<0 ||
               response.User.Length>0 && !response.User.AsSpan().SequenceEqual(Convert.FromHexString(id)))throw Invalid();
            using var verifier=ECDsa.Create(new ECParameters{Curve=ECCurve.NamedCurves.nistP256,Q=new(){X=key.X,Y=key.Y}});
            byte[] signed=[..response.Data,..SHA256.HashData(request)];
            if(!verifier.VerifyData(signed,response.Signature,HashAlgorithmName.SHA256,DSASignatureFormat.Rfc3279DerSequence))
                throw Invalid();
            HKDF.DeriveKey(HashAlgorithmName.SHA256,gate,combined,response.Prf,
                Encoding.UTF8.GetBytes("MultiTunnelDL/FIDO2/v3/"+id+"/"+Convert.ToHexString(key.Id)));
            return UserKeySlot.Transform(combined,id,"key-fido-v3",toWrap??key.Sealed,toWrap!=null);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(response.Prf);
            CryptographicOperations.ZeroMemory(combined);
        }
    }
}
