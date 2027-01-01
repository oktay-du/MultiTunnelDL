using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using static MultiTunnelDL.Core.NearbyWire;

namespace MultiTunnelDL.Core;

// P-256/SHA-512 UKEY2 commitment, Nearby's SHA-256 key schedule, and the
// SecureMessage v1 session negotiated by the published UKEY2 protocol.
internal static class NearbyUkey2
{
    private const string NextProtocol="AES_256_CBC-HMAC_SHA256";
    private static readonly byte[] DirectionSalt=Convert.FromHexString("82AA55A0D397F88346CA1CEE8D3909B95F13FA7DEB1D4AB38376B8256DA85510");
    private static readonly byte[] MessageSalt=SHA256.HashData("SecureMessage"u8);
    private static byte[] Derive(byte[] secret,byte[] salt,byte[] context)=>HKDF.DeriveKey(HashAlgorithmName.SHA256,secret,32,salt,context);
    private static byte[] Label(string value)=>Encoding.ASCII.GetBytes(value);
    private static byte[] Wrap(int type,byte[] value)=>Write(Integer(1,type),Data(2,value));
    private static NearbyWire Unwrap(byte[] frame,int expected)
    {
        var parsed=Read(frame,8192);
        if(parsed.Number(1)!=expected)throw new IOException(I18n.Diagnostic("UKEY2 handshake has been rejected or is invalid.", "6fc3154638b4"));
        return parsed.Message(2,limit:8192);
    }
    private static byte[] EncodeCoordinate(byte[] point)
    {
        int start=0;
        while(start<point.Length-1 && point[start]==0)start++;
        return (point[start]&128)!=0?[0,..point[start..]]:point[start..];
    }
    private static byte[] DecodeCoordinate(byte[] point)
    {
        if(point.Length is <1 or >33 || (point[0]&128)!=0 || point.Length==33 && point[0]!=0)
            throw new CryptographicException(I18n.Diagnostic("Invalid UKEY2-P-256 point.", "4822e9d3aca1"));
        int start=point.Length==33?1:0;var result=new byte[32];
        point.AsSpan(start).CopyTo(result.AsSpan(32-(point.Length-start)));return result;
    }
    private static byte[] EncodeKey(ECDiffieHellman key)
    {
        var point=key.ExportParameters(false).Q;
        return Write(Integer(1,1),Data(2,Write(Data(1,EncodeCoordinate(point.X!)),Data(2,EncodeCoordinate(point.Y!)))));
    }
    private static ECDiffieHellman DecodeKey(byte[] bytes)
    {
        var key=Read(bytes,512);
        if(key.Number(1)!=1 || key.Has(3) || key.Has(4))throw new CryptographicException(I18n.Diagnostic("Unsupported UKEY2 key.", "5cad09317abc"));
        var ec=key.Message(2,limit:256);
        // ImportParameters validates the point on P-256 before key agreement.
        return ECDiffieHellman.Create(new ECParameters{Curve=ECCurve.NamedCurves.nistP256,
            Q=new ECPoint{X=DecodeCoordinate(ec.Bytes(1)),Y=DecodeCoordinate(ec.Bytes(2))}});
    }
    internal static async Task<NearbySecureChannel> Exchange(Stream stream,bool initiator,CancellationToken token)
    {
        using var own=ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        byte[] clientInit,serverInit,remoteKey;
        if(initiator)
        {
            byte[] finish=Wrap(4,Write(Data(1,EncodeKey(own))));
            clientInit=Wrap(2,Write(Integer(1,1),Data(2,RandomNumberGenerator.GetBytes(32)),
                Data(3,Write(Integer(1,100),Data(2,SHA512.HashData(finish)))),Text(4,NextProtocol)));
            await WriteFrame(stream,clientInit,token).ConfigureAwait(false);
            serverInit=await ReadFrame(stream,token,8192).ConfigureAwait(false);
            var server=Unwrap(serverInit,3);
            if(server.Number(1)!=1 || server.Bytes(2).Length!=32 || server.Number(3)!=100)
                throw new IOException(I18n.Diagnostic("UKEY2 server parameters invalid.", "3831135176c8"));
            remoteKey=server.Bytes(4);
            using(var checkedKey=DecodeKey(remoteKey)){}
            await WriteFrame(stream,finish,token).ConfigureAwait(false);
        }
        else
        {
            clientInit=await ReadFrame(stream,token,8192).ConfigureAwait(false);
            var client=Unwrap(clientInit,2);
            if(client.Number(1)!=1 || client.Bytes(2).Length!=32 || client.String(4)!=NextProtocol)
                throw new IOException(I18n.Diagnostic("UKEY2 client parameters invalid.", "fbfa171263f8"));
            var commitments=client.Repeated(3).Select(raw=>Read(raw,512)).Where(field=>field.Number(1)==100).ToArray();
            if(commitments.Length!=1 || commitments[0].Bytes(2).Length!=64)
                throw new IOException(I18n.Diagnostic("UKEY2 requires exactly one P-256 commitment.", "cc0086616032"));
            serverInit=Wrap(3,Write(Integer(1,1),Data(2,RandomNumberGenerator.GetBytes(32)),Integer(3,100),Data(4,EncodeKey(own))));
            await WriteFrame(stream,serverInit,token).ConfigureAwait(false);
            var finish=await ReadFrame(stream,token,8192).ConfigureAwait(false);
            if(!CryptographicOperations.FixedTimeEquals(commitments[0].Bytes(2),SHA512.HashData(finish)))
                throw new CryptographicException(I18n.Diagnostic("UKEY2 key is not in line with the obligation.", "d0aef089b816"));
            remoteKey=Unwrap(finish,4).Bytes(1);
        }
        using var remote=DecodeKey(remoteKey);
        byte[] raw=own.DeriveRawSecretAgreement(remote.PublicKey);
        byte[] secret=SHA256.HashData(raw);CryptographicOperations.ZeroMemory(raw);
        byte[] transcript=[..clientInit,..serverInit];
        byte[] auth=Derive(secret,Label("UKEY2 v1 auth"),transcript);
        byte[] next=Derive(secret,Label("UKEY2 v1 next"),transcript);
        byte[] clientDirection=Derive(next,DirectionSalt,Label("client"));
        byte[] serverDirection=Derive(next,DirectionSalt,Label("server"));
        try
        {
            byte[] send=initiator?clientDirection:serverDirection,receive=initiator?serverDirection:clientDirection;
            return new NearbySecureChannel(stream,Pin(auth),Derive(send,MessageSalt,Label("ENC:2")),Derive(send,MessageSalt,Label("SIG:1")),
                Derive(receive,MessageSalt,Label("ENC:2")),Derive(receive,MessageSalt,Label("SIG:1")),
                HMACSHA256.HashData(auth,Label("MultiTunnelDL Quick Share channel binding v1")));
        }
        finally
        {
            foreach(var bytes in new[]{secret,auth,next,clientDirection,serverDirection})CryptographicOperations.ZeroMemory(bytes);
        }
    }
    private static string Pin(byte[] auth)
    {
        int sum=0,power=1;
        foreach(byte value in auth)
        {sum=(sum+unchecked((sbyte)value)*power)%9973;power=power*31%9973;}
        return Math.Abs(sum).ToString("D4",CultureInfo.InvariantCulture);
    }
}

internal sealed class NearbySecureChannel:IDisposable
{
    private Stream stream;
    private readonly byte[] sendKey,sendMac,receiveKey,receiveMac;
    private readonly byte[] binding;
    private readonly SemaphoreSlim writeGate=new(1,1);
    private int sendSequence,receiveSequence;
    internal string Code{get;}
    internal NearbySecureChannel(Stream stream,string code,byte[] sendKey,byte[] sendMac,byte[] receiveKey,byte[] receiveMac,byte[] binding)
    {
        this.stream=stream;Code=code;this.sendKey=sendKey;this.sendMac=sendMac;this.receiveKey=receiveKey;this.receiveMac=receiveMac;
        this.binding=binding;
    }
    internal byte[] ResumeKey()=>HMACSHA256.HashData(binding,"MultiTunnelDL Quick Share resume key v1"u8);
    internal byte[] ResumeProof(byte[] key,byte[] context)
    {
        byte[] message=[..binding,..context];
        return HMACSHA256.HashData(key,message);
    }
    // Called only after both endpoints have drained their previous channel.
    // The caller owns the stopped read loop and the transport write gate.
    // Retaining these keys and sequence numbers preserves the UKEY2 session.
    internal void ReplaceStream(Stream replacement)=>stream=replacement;
    internal async Task Send(byte[] payload,CancellationToken token)
    {
        await writeGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var message=Write(Data(1,payload),Integer(2,checked(++sendSequence)));
            byte[] iv=RandomNumberGenerator.GetBytes(16);
            using var aes=Aes.Create();aes.Key=sendKey;
            byte[] encrypted=aes.EncryptCbc(message,iv,PaddingMode.PKCS7);
            CryptographicOperations.ZeroMemory(message);
            byte[] header=Write(Integer(1,1),Integer(2,2),Data(5,iv),Data(6,Write(Integer(1,13),Integer(2,1))));
            byte[] signed=Write(Data(1,header),Data(2,encrypted));
            byte[] frame=Write(Data(1,signed),Data(2,HMACSHA256.HashData(sendMac,signed)));
            await WriteFrame(stream,frame,token).ConfigureAwait(false);
        }
        finally{writeGate.Release();}
    }
    internal async Task<byte[]> Receive(CancellationToken token)
    {
        var frame=Read(await ReadFrame(stream,token).ConfigureAwait(false));
        byte[] signed=frame.Bytes(1);
        if(!CryptographicOperations.FixedTimeEquals(frame.Bytes(2),HMACSHA256.HashData(receiveMac,signed)))
            throw new CryptographicException(I18n.Diagnostic("Nearby message could not be authenticated.", "fd949eae74a5"));
        var message=Read(signed);
        var header=message.Message(1,limit:4096);
        if(header.Number(1)!=1 || header.Number(2)!=2 || header.Number(7,false)!=0 || header.Has(3) || header.Has(4))
            throw new CryptographicException(I18n.Diagnostic("Nearby encryption parameters are invalid.", "1d926d342fba"));
        var metadata=header.Message(6,limit:4096);
        if(metadata.Number(1)!=13 || metadata.Number(2)!=1)throw new CryptographicException(I18n.Diagnostic("Nearby message metadata is invalid.", "904299c5069c"));
        byte[] iv=header.Bytes(5);
        if(iv.Length!=16)throw new CryptographicException(I18n.Diagnostic("Invalid Nearby IV.", "15830c1380d3"));
        using var aes=Aes.Create();aes.Key=receiveKey;
        byte[] clear=aes.DecryptCbc(message.Bytes(2),iv,PaddingMode.PKCS7);
        try
        {
            var decoded=Read(clear);
            if(decoded.Number(2)!=checked(receiveSequence+1))throw new CryptographicException(I18n.Diagnostic("Nearby sequence number invalid.", "e95a21cacacb"));
            receiveSequence++;
            return decoded.Bytes(1);
        }
        finally{CryptographicOperations.ZeroMemory(clear);}
    }
    public void Dispose()
    {
        foreach(var key in new[]{sendKey,sendMac,receiveKey,receiveMac,binding})CryptographicOperations.ZeroMemory(key);
        writeGate.Dispose();
    }
}
