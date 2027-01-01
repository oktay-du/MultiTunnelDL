using System.Security.Cryptography;
using static MultiTunnelDL.Core.NearbyWire;

namespace MultiTunnelDL.Core;

// Protobuf field layouts are derived from HyperClix's MIT Lyra/auth schemas.
internal static class XiaomiLyraCrypto
{
    internal static byte[] Seal(byte[] key,byte[] plain)
    {
        byte[] result=new byte[12+plain.Length+16];
        RandomNumberGenerator.Fill(result.AsSpan(0,12));
        using var cipher=new AesGcm(key,16);
        cipher.Encrypt(result.AsSpan(0,12),plain,result.AsSpan(12,plain.Length),result.AsSpan(12+plain.Length,16));
        return result;
    }
    internal static byte[] Open(byte[] key,byte[] data)
    {
        if(data.Length<28)throw new CryptographicException(I18n.Diagnostic("Lyra message is too short.", "041ee9b4582e"));
        byte[] result=new byte[data.Length-28];
        using var cipher=new AesGcm(key,16);
        cipher.Decrypt(data.AsSpan(0,12),data.AsSpan(12,result.Length),data.AsSpan(data.Length-16),result);
        return result;
    }
}

internal sealed class XiaomiLyraAuth:IDisposable
{
    private const int PairFamily=2,PairSubkind=4,CertFamily=4,CertSubkind=5;
    private static readonly byte[] PairSalt=Convert.FromHexString("329bfc53393655d75ab08398ca9191effaa337f2e0beb573b1f9a3d015576480");
    private static readonly byte[] CertSalt=Convert.FromHexString("5ed5a3f836f6b54f7b1efad02714d5177b8a1f0f19e369cc0be8d98ba6297317");
    private readonly XiaomiLyraIdentity identity;
    private readonly int peerType;
    private readonly string peerId;
    private readonly ECDiffieHellman own=ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
    private readonly byte[] nonce=RandomNumberGenerator.GetBytes(32);
    private readonly byte[] point;
    private byte[]? peer,shared,pending;
    private bool cached;
    internal XiaomiLyraAuth(XiaomiLyraIdentity identity,int peerType,string peerId)
    {
        if(peerType<=0||peerId.Length!=8||!peerId.All(Uri.IsHexDigit))throw new FormatException(I18n.Diagnostic("Invalid Lyra counterpart identity.", "337c92403cec"));
        this.identity=identity;this.peerType=peerType;this.peerId=peerId;
        var publicKey=own.ExportParameters(false);
        point=[4,..publicKey.Q.X!,..publicKey.Q.Y!];
    }
    private byte[] Suite()=>Write(Integer(1,1),Data(2,nonce),Integer(3,cached?64:16),Integer(4,cached?2:8),
        Data(5,Write(Integer(1,1),Data(2,point))));
    private static byte[] Flag()=>Write(Integer(1,1));
    private byte[] Envelope(int stage,int field,byte[] message)=>Write(Integer(1,cached?CertFamily:PairFamily),
        Integer(2,cached?CertSubkind:PairSubkind),Data(cached?7:6,Write(Integer(1,stage),Data(field,message))));
    private NearbyWire Stage(byte[] bytes,int stage,int field)
    {
        var outer=Read(bytes,65536);
        if(outer.Number(1)!=(cached?CertFamily:PairFamily)||outer.Number(2)!=(cached?CertSubkind:PairSubkind))
            throw new CryptographicException(I18n.Diagnostic("Lyra selection of authentication is not true.", "1504a420d34d"));
        var inner=outer.Message(cached?7:6);
        if(inner.Number(1)!=stage)throw new CryptographicException(I18n.Diagnostic("Lyra authentication steps are reversed.", "6b466cbc1d82"));
        return inner.Message(field);
    }
    internal byte[] ClientHello()=>Envelope(1,2,Write(Data(1,Suite()),Data(2,Flag()),Data(3,Flag())));

    private void Derive(NearbyWire suite,bool server)
    {
        int capability=cached?64:16,cipher=cached?2:8;
        byte[] remoteNonce=suite.Bytes(2);
        var remotePoint=suite.Message(5);
        byte[] candidate=remotePoint.Bytes(2);
        if(shared!=null||suite.Number(1)!=1||(suite.Number(3)&capability)!=capability||(suite.Number(4)&cipher)!=cipher||
            remoteNonce.Length!=32||remotePoint.Number(1)!=1||candidate.Length!=65||candidate[0]!=4)
            throw new CryptographicException(I18n.Diagnostic("Lyra ECDH parameters are invalid.", "83b60ca81219"));
        peer=candidate;
        using var remote=ECDiffieHellman.Create(new ECParameters{Curve=ECCurve.NamedCurves.nistP256,
            Q=new ECPoint{X=candidate[1..33],Y=candidate[33..]}});
        shared=own.DeriveRawSecretAgreement(remote.PublicKey);
        if(shared.Length!=32)throw new CryptographicException(I18n.Diagnostic("Lyra ECDH session key is invalid.", "05cb0618a11e"));
        byte[] context=server?[..remoteNonce,..nonce]:[..nonce,..remoteNonce];
        pending=HKDF.DeriveKey(HashAlgorithmName.SHA256,shared,32,cached?CertSalt:PairSalt,context);
    }
    private byte[] Proof()
    {
        if(peer==null||shared==null)throw new InvalidOperationException(I18n.Diagnostic("Lyra key exchange was not completed.", "037473773ec6"));
        byte[] signature=identity.Sign([..point,..peer]);
        return XiaomiLyraCrypto.Seal(shared,cached?signature:Write(Data(1,identity.Certificate),Data(2,signature)));
    }
    private void Verify(byte[] data)
    {
        if(shared==null||peer==null)throw new CryptographicException(I18n.Diagnostic("Lyra keys are missing.", "cd4f6102e997"));
        byte[] clear=XiaomiLyraCrypto.Open(shared,data);
        byte[] certificate,signature;
        if(cached)
        {
            certificate=identity.Cached(peerId,peerType)??throw new CryptographicException(I18n.Diagnostic("Lyra vacancy certificate must be exchanged again.", "cc0cba6bdd3b"));
            signature=clear;
        }
        else
        {
            var credential=Read(clear,65536);
            certificate=credential.Bytes(1);signature=credential.Bytes(2);
        }
        using var publicKey=identity.Verify(certificate,peerType,peerId);
        if(!publicKey.VerifyData((byte[])[..peer,..point],signature,HashAlgorithmName.SHA256,DSASignatureFormat.Rfc3279DerSequence))
            throw new CryptographicException(I18n.Diagnostic("Lyra counterpart signature is invalid.", "d2ec85276891"));
        if(!cached)identity.Remember(peerId,peerType,certificate);
    }
    internal byte[] ClientFinish(byte[] response)
    {
        var body=Stage(response,2,3);
        Derive(body.Message(1),false);
        Verify(body.Bytes(2));
        return Envelope(3,4,Write(Data(1,Proof())));
    }
    internal byte[] ClientConfirm(byte[] response)
    {
        if(shared==null||peer==null||pending==null)throw new CryptographicException(I18n.Diagnostic("Lyra authentication is incomplete.", "fb68d9f1f0ff"));
        byte[] proof=XiaomiLyraCrypto.Open(pending,Stage(response,4,5).Bytes(1));
        try
        {
            if(!CryptographicOperations.FixedTimeEquals(proof,[..shared,..peer]))
                throw new CryptographicException(I18n.Diagnostic("Lyra account proof is not true.", "08fa7e48cf9b"));
            return pending.ToArray();
        }
        finally{CryptographicOperations.ZeroMemory(proof);}
    }

    internal byte[] ServerReply(byte[] request)
    {
        var envelope=Read(request,65536);
        cached=envelope.Number(1)==CertFamily&&envelope.Number(2)==CertSubkind;
        var body=Stage(request,1,2);
        if(cached&&body.Number(2)!=4)throw new CryptographicException(I18n.Diagnostic("Lyra certificate authentication is invalid.", "32cc3156cf22"));
        Derive(body.Message(1),true);
        return cached?Envelope(2,3,Write(Data(1,Suite()),Data(2,Proof()),Data(4,Flag()),Data(5,Flag()))):
            Envelope(2,3,Write(Data(1,Suite()),Data(2,Proof()),Data(3,Flag()),Data(4,Flag())));
    }
    internal (byte[] Reply,byte[] Key,byte[] Inline) ServerFinish(byte[] request)
    {
        if(shared==null||pending==null)throw new CryptographicException(I18n.Diagnostic("Lyra authentication is incomplete.", "fb68d9f1f0ff"));
        var body=Stage(request,3,4);
        Verify(body.Bytes(1));
        byte[] privateData=body.Bytes(2,false);
        byte[] inline=privateData.Length==0?[]:XiaomiLyraCrypto.Open(pending,privateData);
        byte[] proof=XiaomiLyraCrypto.Seal(pending,[..shared,..point]);
        return (Envelope(4,5,Write(Data(1,proof))),pending.ToArray(),inline);
    }
    public void Dispose()
    {
        own.Dispose();
        if(shared!=null)CryptographicOperations.ZeroMemory(shared);
        if(pending!=null)CryptographicOperations.ZeroMemory(pending);
    }
}
