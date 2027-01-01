using System.Security.Cryptography;
using System.Text;
using static MultiTunnelDL.Core.AirPlayHap;

namespace MultiTunnelDL.Core;

internal sealed record AirPlayReceiverController(string Identifier,string PublicKey,DateTimeOffset Paired);
internal sealed record AirPlayReceiverIdentity(string DeviceId,string Seed,AirPlayReceiverController[] Controllers)
{
    public override string ToString()=>"Local AirPlay receiver identity";
    internal static AirPlayReceiverIdentity Create()
    {
        byte[] seed=RandomNumberGenerator.GetBytes(32);
        try
        {
            byte[] mac=SHA256.HashData(AirPlayHapCrypto.SigningPublic(seed));mac[0]=(byte)((mac[0]&0xfc)|2);
            return new(string.Join(':',mac.Take(6).Select(value=>value.ToString("X2"))),Convert.ToBase64String(seed),[]);
        }
        finally{CryptographicOperations.ZeroMemory(seed);}
    }
    internal byte[] Public()
    {
        byte[] seed=Convert.FromBase64String(Seed);
        try{return AirPlayHapCrypto.SigningPublic(seed);}
        finally{CryptographicOperations.ZeroMemory(seed);}
    }
}

// The receiver side of pair-setup and pair-verify, using the same TLV and
// cryptographic primitives as the existing AirPlay sender.
internal sealed class AirPlayHapServer:IDisposable
{
    private readonly byte[] seed,deviceId,key;
    private readonly Func<bool,string?> pairingPin;
    private readonly Func<string,AirPlayReceiverController?> lookup;
    private readonly Func<AirPlayReceiverController,bool> remember;
    private readonly Action failure;
    private AirPlayHapCrypto.SrpServer? srp;
    private byte[]? handshakeKey,verifyPeer,verifyPublic,shared,eventRead,eventWrite,mediaSecret;
    private readonly bool retainMediaSecret;
    private bool transient;
    internal bool Authenticated{get;private set;}
    internal string? Controller{get;private set;}
    internal bool Temporary=>Authenticated && transient;
    internal AirPlayHapServer(AirPlayReceiverIdentity identity,Func<bool,string?> pairingPin,
        Func<string,AirPlayReceiverController?> lookup,Func<AirPlayReceiverController,bool> remember,Action failure,bool retainMediaSecret=false)
    {
        seed=Convert.FromBase64String(identity.Seed);deviceId=Encoding.ASCII.GetBytes(identity.DeviceId);
        key=AirPlayHapCrypto.SigningPublic(seed);this.pairingPin=pairingPin;this.lookup=lookup;this.remember=remember;this.failure=failure;
        this.retainMediaSecret=retainMediaSecret;
    }
    private static void Erase(ref byte[]? value)
    {if(value!=null)CryptographicOperations.ZeroMemory(value);value=null;}
    private void ClearHandshake()
    {
        srp?.Dispose();srp=null;Erase(ref handshakeKey);Erase(ref verifyPeer);Erase(ref verifyPublic);Erase(ref shared);
    }
    private static byte MessageState(Dictionary<byte,byte[]> fields)=>Field(fields,AirPlayHap.State,1,1)[0];
    private static bool IsTransient(Dictionary<byte,byte[]> fields)
    {
        if(!fields.TryGetValue(Flags,out var flags) || flags.All(value=>value==0))return false;
        if(flags.Length<=4 && flags[^1]==0x10 && flags.Take(flags.Length-1).All(value=>value==0))return true;
        if(flags.Length<=4 && flags[0]==0x10 && flags.Skip(1).All(value=>value==0))return true;
        throw new IOException(I18n.Diagnostic("This AirPlay coupling variant is not supported.", "b13d54819d7f"));
    }
    private static Task Reply(AirPlayHapTransport transport,AirPlayHapTransport.Incoming request,byte[] body,CancellationToken token)=>
        transport.Respond(request,200,token,body,"application/octet-stream");
    private static Task ErrorReply(AirPlayHapTransport transport,AirPlayHapTransport.Incoming request,byte state,byte error,CancellationToken token)=>
        Reply(transport,request,Encode((AirPlayHap.State,[state]),(Error,[error])),token);
    private void Secure(AirPlayHapTransport transport,byte[] sharedKey,string controller)
    {
        byte[] output=AirPlayHapCrypto.Derive(sharedKey,"Control-Salt","Control-Read-Encryption-Key");
        byte[] input=AirPlayHapCrypto.Derive(sharedKey,"Control-Salt","Control-Write-Encryption-Key");
        try
        {
            transport.Secure(output,input);
            eventWrite=AirPlayHapCrypto.Derive(sharedKey,"Events-Salt","Events-Write-Encryption-Key");
            eventRead=AirPlayHapCrypto.Derive(sharedKey,"Events-Salt","Events-Read-Encryption-Key");
            if(retainMediaSecret&&!transient)mediaSecret=sharedKey.ToArray();
            Controller=controller;Authenticated=true;
        }
        finally{CryptographicOperations.ZeroMemory(output);CryptographicOperations.ZeroMemory(input);ClearHandshake();}
    }
    internal void SecureEvent(AirPlayHapTransport transport)
    {
        if(!Authenticated || eventWrite==null || eventRead==null)throw new CryptographicException(I18n.Diagnostic("AirPlay Event Channel is not authenticated.", "07502c165072"));
        transport.Secure(eventWrite,eventRead);
    }
    internal byte[] MixFairPlayKey(byte[] key)
    {
        if(!Authenticated||Temporary||mediaSecret==null||key.Length!=16)
            throw new CryptographicException(I18n.Diagnostic("FairPlay requires a verified permanent coupling.", "3734945b0e5e"));
        using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA512);
        digest.AppendData(key);digest.AppendData(mediaSecret);
        byte[] hash=digest.GetHashAndReset();
        try{return hash[..16];}finally{CryptographicOperations.ZeroMemory(hash);Erase(ref mediaSecret);}
    }
    internal async Task<bool> Setup(AirPlayHapTransport transport,AirPlayHapTransport.Incoming request,CancellationToken token)
    {
        if(Authenticated){await transport.Respond(request,455,token).ConfigureAwait(false);return false;}
        byte responseState=2;
        try
        {
            var fields=Decode(request.Body);byte state=MessageState(fields);responseState=(byte)(state+1);
            if(state==1)
            {
                ClearHandshake();
                if(Field(fields,Method,1,1)[0]!=0)throw new IOException(I18n.Diagnostic("AirPlay coupling method is not available.", "21e89d5113b8"));
                transient=IsTransient(fields);
                string? pin=pairingPin(transient);
                if(pin==null){await ErrorReply(transport,request,2,6,token).ConfigureAwait(false);return false;}
                srp=new(pin);
                if(transient)await Reply(transport,request,Encode((AirPlayHap.State,[2]),(Salt,srp.Salt),(PublicKey,srp.Public),(Flags,[0x10])),token).ConfigureAwait(false);
                else await Reply(transport,request,Encode((AirPlayHap.State,[2]),(Salt,srp.Salt),(PublicKey,srp.Public)),token).ConfigureAwait(false);
                return true;
            }
            if(state==3 && srp!=null && handshakeKey==null)
            {
                var proof=srp.Verify(Field(fields,PublicKey,1,384),Field(fields,Proof,64,64));
                handshakeKey=proof.Key;
                await Reply(transport,request,Encode((AirPlayHap.State,[4]),(Proof,proof.Proof)),token).ConfigureAwait(false);
                if(transient)Secure(transport,handshakeKey,"temporary");
                return true;
            }
            if(state==5 && srp!=null && handshakeKey!=null && !transient)
            {
                byte[] encryption=AirPlayHapCrypto.Derive(handshakeKey,"Pair-Setup-Encrypt-Salt","Pair-Setup-Encrypt-Info");
                byte[] clientSign=AirPlayHapCrypto.Derive(handshakeKey,"Pair-Setup-Controller-Sign-Salt","Pair-Setup-Controller-Sign-Info");
                byte[] serverSign=AirPlayHapCrypto.Derive(handshakeKey,"Pair-Setup-Accessory-Sign-Salt","Pair-Setup-Accessory-Sign-Info");
                try
                {
                    var data=Decode(AirPlayHapCrypto.Decrypt(encryption,"PS-Msg05",Field(fields,Encrypted,16,8192)));
                    byte[] clientId=Field(data,Identifier,1,256),clientKey=Field(data,PublicKey,32,32);
                    AirPlayHapCrypto.Verify(clientKey,AirPlayHapCrypto.Join(clientSign,clientId,clientKey),Field(data,Signature,64,64));
                    if(!remember(new(Convert.ToBase64String(clientId),Convert.ToBase64String(clientKey),DateTimeOffset.UtcNow)))
                        throw new CryptographicException(I18n.Diagnostic("AirPlay coupling has been revoked or modified.", "1c2c9d0dd2e2"));
                    byte[] signature=AirPlayHapCrypto.Sign(seed,AirPlayHapCrypto.Join(serverSign,deviceId,key));
                    byte[] encrypted=AirPlayHapCrypto.Encrypt(encryption,"PS-Msg06",Encode((Identifier,deviceId),(PublicKey,key),(Signature,signature)));
                    await Reply(transport,request,Encode((AirPlayHap.State,[6]),(Encrypted,encrypted)),token).ConfigureAwait(false);
                    ClearHandshake();return true;
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(encryption);CryptographicOperations.ZeroMemory(clientSign);
                    CryptographicOperations.ZeroMemory(serverSign);
                }
            }
            throw new IOException(I18n.Diagnostic("Unexpected AirPlay coupling sequence.", "d70026599064"));
        }
        catch(Exception error)when(error is CryptographicException or FormatException or IOException)
        {
            ClearHandshake();failure();
            await ErrorReply(transport,request,responseState,2,token).ConfigureAwait(false);return false;
        }
    }
    internal async Task<bool> Verify(AirPlayHapTransport transport,AirPlayHapTransport.Incoming request,CancellationToken token)
    {
        if(Authenticated){await transport.Respond(request,455,token).ConfigureAwait(false);return false;}
        byte responseState=2;
        try
        {
            var fields=Decode(request.Body);byte state=MessageState(fields);responseState=(byte)(state+1);
            if(state==1)
            {
                ClearHandshake();transient=false;
                verifyPeer=Field(fields,PublicKey,32,32);byte[] secret=RandomNumberGenerator.GetBytes(32);
                try{verifyPublic=AirPlayHapCrypto.EphemeralPublic(secret);shared=AirPlayHapCrypto.Shared(secret,verifyPeer);}
                finally{CryptographicOperations.ZeroMemory(secret);}
                handshakeKey=AirPlayHapCrypto.Derive(shared,"Pair-Verify-Encrypt-Salt","Pair-Verify-Encrypt-Info");
                byte[] signature=AirPlayHapCrypto.Sign(seed,AirPlayHapCrypto.Join(verifyPublic,deviceId,verifyPeer));
                byte[] encrypted=AirPlayHapCrypto.Encrypt(handshakeKey,"PV-Msg02",Encode((Identifier,deviceId),(Signature,signature)));
                await Reply(transport,request,Encode((AirPlayHap.State,[2]),(PublicKey,verifyPublic),(Encrypted,encrypted)),token).ConfigureAwait(false);
                return true;
            }
            if(state==3 && handshakeKey!=null && shared!=null && verifyPeer!=null && verifyPublic!=null)
            {
                var data=Decode(AirPlayHapCrypto.Decrypt(handshakeKey,"PV-Msg03",Field(fields,Encrypted,16,8192)));
                byte[] clientId=Field(data,Identifier,1,256);
                string identifier=Convert.ToBase64String(clientId);
                var controller=lookup(identifier)??throw new CryptographicException(I18n.Diagnostic("The AirPlay device was not paired.", "0ca02a47a51c"));
                byte[] publicKey=Convert.FromBase64String(controller.PublicKey);
                AirPlayHapCrypto.Verify(publicKey,AirPlayHapCrypto.Join(verifyPeer,clientId,verifyPublic),Field(data,Signature,64,64));
                await Reply(transport,request,Encode((AirPlayHap.State,[4])),token).ConfigureAwait(false);
                Secure(transport,shared,identifier);return true;
            }
            throw new IOException(I18n.Diagnostic("Unexpected AirPlay Verify sequence.", "2f1c81a723a1"));
        }
        catch(Exception error)when(error is CryptographicException or FormatException or IOException)
        {
            ClearHandshake();failure();
            await ErrorReply(transport,request,responseState,2,token).ConfigureAwait(false);return false;
        }
    }
    public void Dispose()
    {
        ClearHandshake();Erase(ref eventRead);Erase(ref eventWrite);Erase(ref mediaSecret);CryptographicOperations.ZeroMemory(seed);
    }
}
