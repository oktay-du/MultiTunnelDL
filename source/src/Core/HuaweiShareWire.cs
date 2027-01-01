using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Digests;
using Org.BouncyCastle.Crypto.Encodings;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Modes;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Security;

namespace MultiTunnelDL.Core;

// DSoftBus application and channel encodings used by Huawei Share.
internal static class HuaweiShareWire
{
    internal const uint Magic=0xBABEFACE,Meta=0xFFFF0002,MetaAck=0xFFFF0008,Channel=0xFFFF0004;
    internal const string Package="ohos.InterConnection.iShare",AuthBus="IShareEcologyAuthSession";
    internal sealed record Frame(uint Magic,uint Module,ulong Sequence,uint Flags,byte[] Body);
    internal sealed record Envelope(byte[] Hash,int Mode,byte[] Metadata,byte[] Body);

    internal static byte[] FrameBytes(Frame frame)
    {
        if(frame.Body.Length>65536)throw new IOException(I18n.Diagnostic("DSoftBus message is too big.", "18021777f1c6"));
        byte[] bytes=new byte[24+frame.Body.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes,frame.Magic);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4),frame.Module);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(8),frame.Sequence);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(16),frame.Flags);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(20),frame.Body.Length);
        frame.Body.CopyTo(bytes,24);
        return bytes;
    }

    private static Frame ParseHeader(ReadOnlySpan<byte> bytes,byte[] body)
    {
        if(bytes.Length!=24||body.Length!=BinaryPrimitives.ReadInt32LittleEndian(bytes[20..]))
            throw new IOException(I18n.Diagnostic("DSoftBus frame length is not right.", "918ce8a2bb0e"));
        return new(BinaryPrimitives.ReadUInt32LittleEndian(bytes),BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..]),
            BinaryPrimitives.ReadUInt64LittleEndian(bytes[8..]),BinaryPrimitives.ReadUInt32LittleEndian(bytes[16..]),body);
    }

    internal static Frame ParseFrame(byte[] bytes)
    {
        if(bytes.Length<24||bytes.Length>65560)throw new IOException(I18n.Diagnostic("DSoftBus frame is invalid.", "5662b847359a"));
        return ParseHeader(bytes.AsSpan(0,24),bytes[24..]);
    }

    internal static async Task<Frame> Read(Stream stream,CancellationToken token,int seconds=15)
    {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(seconds));
        byte[] header=new byte[24];
        await stream.ReadExactlyAsync(header,deadline.Token).ConfigureAwait(false);
        int length=BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(20));
        if(length is <0 or >65536)throw new IOException(I18n.Diagnostic("Invalid DSoftBus message size.", "d84d7d7cead2"));
        byte[] body=new byte[length];
        await stream.ReadExactlyAsync(body,deadline.Token).ConfigureAwait(false);
        var frame=ParseHeader(header,body);
        if(frame.Magic!=Magic)throw new IOException(I18n.Diagnostic("Invalid external DSoftBus format.", "04967014e035"));
        return frame;
    }

    internal static async Task Write(Stream stream,byte[] bytes,CancellationToken token,int seconds=30)
    {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(seconds));
        await stream.WriteAsync(bytes,deadline.Token).ConfigureAwait(false);
        await stream.FlushAsync(deadline.Token).ConfigureAwait(false);
    }

    // Seven-bit integers in this format use the high bit on the final octet.
    private static void PutNumber(Stream output,int value)
    {
        if(value<0||value>=1<<28)throw new ArgumentOutOfRangeException(nameof(value));
        do
        {
            int digit=value&127;
            value>>=7;
            output.WriteByte((byte)(digit|(value==0?128:0)));
        }while(value!=0);
    }

    private static int GetNumber(byte[] bytes,ref int position)
    {
        int value=0;
        for(int index=0;index<4&&position<bytes.Length;index++)
        {
            int digit=bytes[position++];
            value|=(digit&127)<<(index*7);
            if((digit&128)!=0)return value;
        }
        throw new IOException(I18n.Diagnostic("DSoftBus field length is invalid.", "7b09eb3e7548"));
    }

    private static byte[] ReadValue(byte[] bytes,ref int position)
    {
        int size=GetNumber(bytes,ref position);
        if(size>bytes.Length-position)throw new IOException(I18n.Diagnostic("DSoftBus field is incomplete.", "0ea4778c80bc"));
        byte[] result=bytes.AsSpan(position,size).ToArray();
        position+=size;
        return result;
    }

    internal static byte[] Field(int id,byte[] bytes)
    {
        using var buffer=new MemoryStream();
        PutNumber(buffer,id);
        PutNumber(buffer,bytes.Length);
        buffer.Write(bytes);
        return buffer.ToArray();
    }
    internal static byte[] Field(int id,string value)=>Field(id,Encoding.UTF8.GetBytes(value));
    internal static byte[] Fields(params (int Id,byte[] Value)[] entries)
    {
        using var buffer=new MemoryStream();
        foreach(var entry in entries)buffer.Write(Field(entry.Id,entry.Value));
        return buffer.ToArray();
    }
    internal static Dictionary<int,byte[]> DecodeFields(byte[] bytes)
    {
        var fields=new Dictionary<int,byte[]>();
        int position=0;
        while(position<bytes.Length)
        {
            int id=GetNumber(bytes,ref position);
            if(fields.Count==64||!fields.TryAdd(id,ReadValue(bytes,ref position)))
                throw new IOException(I18n.Diagnostic("DSoftBus fields are duplicate or too numerous.", "92f5c42b58cf"));
        }
        return fields;
    }
    internal static byte[] Required(Dictionary<int,byte[]> fields,int id)=>fields.TryGetValue(id,out var value)?value:
        throw new IOException(I18n.Diagnostic("A DSoftBus mandatory field is missing.", "aa44f2da2b67"));
    internal static byte[] Unwrap(byte[] bytes,int id)
    {
        var fields=DecodeFields(bytes);
        if(fields.Count!=1)throw new IOException(I18n.Diagnostic("Unexpected DSoftBus message.", "3fd987629b5c"));
        return Required(fields,id);
    }
    internal static string Text(byte[] bytes)=>new UTF8Encoding(false,true).GetString(bytes);

    internal static byte[] Wrap(byte[] hash,int mode,byte[] metadata,byte[] body)
    {
        if(hash.Length!=16||mode is not (0 or 2 or 3))throw new IOException(I18n.Diagnostic("Invalid Huawei security envelope.", "9c5de7f80aee"));
        using var output=new MemoryStream();
        output.Write(hash);
        PutNumber(output,1);
        PutNumber(output,101);
        PutNumber(output,mode);
        PutNumber(output,metadata.Length);
        output.Write(metadata);
        PutNumber(output,body.Length);
        output.Write(body);
        return output.ToArray();
    }
    internal static Envelope Open(byte[] bytes)
    {
        if(bytes.Length<21)throw new IOException(I18n.Diagnostic("Huawei security envelope is incomplete.", "289b5ead03ac"));
        int position=16;
        if(GetNumber(bytes,ref position)!=1||GetNumber(bytes,ref position)!=101)
            throw new IOException(I18n.Diagnostic("Huawei security envelope uses an unknown version.", "805c1e5d1eb7"));
        int mode=GetNumber(bytes,ref position);
        byte[] meta=ReadValue(bytes,ref position),body=ReadValue(bytes,ref position);
        if(position!=bytes.Length||mode is not (0 or 2 or 3))throw new IOException(I18n.Diagnostic("Invalid Huawei security envelope.", "9c5de7f80aee"));
        return new(bytes[..16],mode,meta,body);
    }

    internal static byte[] Crypt(bool encrypt,byte[] key,byte[] nonce,byte[] data,byte[]? aad=null)
    {
        if(key.Length is not (16 or 32)||nonce.Length is not (12 or 16)||
            (!encrypt&&data.Length<16))throw new CryptographicException(I18n.Diagnostic("Invalid AES-GCM framework.", "c5ae8ac1ad24"));
        var cipher=new GcmBlockCipher(new AesEngine());
        cipher.Init(encrypt,new AeadParameters(new KeyParameter(key),128,nonce,aad??[]));
        byte[] output=new byte[cipher.GetOutputSize(data.Length)];
        try
        {
            int size=cipher.ProcessBytes(data,0,data.Length,output,0);
            size+=cipher.DoFinal(output,size);
            if(size!=output.Length)throw new CryptographicException(I18n.Diagnostic("Unexpected AES-GCM output length.", "7aa203d1e7c9"));
            return output;
        }
        catch(InvalidCipherTextException error)
        {
            CryptographicOperations.ZeroMemory(output);
            throw new CryptographicException(I18n.Diagnostic("Huawei news audit failed.", "eb3c55f98026"),error);
        }
    }

    internal static byte[] RsaTransform(bool encrypt,AsymmetricKeyParameter key,bool sha1Mask,byte[] data)
    {
        if(key is not RsaKeyParameters rsa||rsa.Modulus.BitLength!=2048||key.IsPrivate==encrypt)
            throw new CryptographicException(I18n.Diagnostic("Huawei Share requires an RSA-2048 key.", "7a8174e7750b"));
        IDigest mask=sha1Mask?new Sha1Digest():new Sha256Digest();
        var codec=new OaepEncoding(new RsaBlindedEngine(),new Sha256Digest(),mask,null);
        codec.Init(encrypt,key);
        try{return codec.ProcessBlock(data,0,data.Length);}
        catch(InvalidCipherTextException error){throw new CryptographicException(I18n.Diagnostic("Huawei RSA key exchange failed.", "5229c42fa076"),error);}
    }

    internal static byte[] Json(object value,bool terminate=false)
    {
        byte[] bytes=JsonSerializer.SerializeToUtf8Bytes(value);
        return terminate?[..bytes,0]:bytes;
    }
    internal static JsonDocument ParseJson(byte[] bytes)
    {
        int length=bytes.Length;
        while(length>0&&bytes[length-1]==0)length--;
        var result=JsonDocument.Parse(bytes.AsMemory(0,length),new JsonDocumentOptions{MaxDepth=16});
        if(result.RootElement.ValueKind==JsonValueKind.Object)return result;
        result.Dispose();
        throw new IOException(I18n.Diagnostic("Huawei Share expects a JSON object.", "336909bdaec3"));
    }
    internal static ulong RandomSequence()=>BinaryPrimitives.ReadUInt64LittleEndian(RandomNumberGenerator.GetBytes(8));
    internal static byte[] Command(int id,string value)=>Field(1,Field(id,value));
    internal static bool Refused(byte[] value)
    {
        var fields=DecodeFields(value);
        return fields.TryGetValue(1,out var command)&&DecodeFields(command).Values.Any(item=>
            Text(item) is "user_reject" or "receiverCancel" or "senderCancel");
    }
}

internal sealed class HuaweiShareIdentity:IDisposable
{
    private sealed record SavedIdentity(byte[] Private);
    private static readonly object Gate=new();
    private readonly RSA rsa;
    internal byte[] Public{get;}
    internal byte[] Hash{get;}
    internal string Id{get;}
    internal string SenderId{get;}
    internal string NodeId{get;}
    private HuaweiShareIdentity(RSA rsa)
    {
        this.rsa=rsa;
        Public=rsa.ExportSubjectPublicKeyInfo();
        byte[] digest=HMACSHA256.HashData(Public.AsSpan(0,16),Public);
        Id=Convert.ToHexString(digest.AsSpan(0,6));
        Hash=Encoding.ASCII.GetBytes(Convert.ToHexString(digest.AsSpan(0,8)));
        byte[] swapped=digest[..6];
        for(int i=0;i<swapped.Length;i+=2)(swapped[i],swapped[i+1])=(swapped[i+1],swapped[i]);
        SenderId=Convert.ToHexString(swapped);
        NodeId=Convert.ToHexString(HMACSHA256.HashData(Public.AsSpan(0,16),"MultiTunnelDL Huawei Share"u8));
    }
    internal static HuaweiShareIdentity Load()
    {
        lock(Gate)
        {
            TvLibrary.Require();
            string path=Path.Combine(Storage.Root,"huawei-share-identity.dat");
            var saved=Storage.ReadProtected<SavedIdentity>(path);
            var rsa=RSA.Create(2048);
            try
            {
                if(saved!=null)
                {
                    try
                    {
                        rsa.ImportPkcs8PrivateKey(saved.Private,out int read);
                        if(read!=saved.Private.Length||rsa.KeySize!=2048)throw new CryptographicException(I18n.Diagnostic("Huawei identity is invalid.", "8d789128142b"));
                    }
                    finally{CryptographicOperations.ZeroMemory(saved.Private);}
                }
                else
                {
                    byte[] key=rsa.ExportPkcs8PrivateKey();
                    try{Storage.WriteProtected(path,new SavedIdentity(key));}
                    finally{CryptographicOperations.ZeroMemory(key);}
                }
                return new HuaweiShareIdentity(rsa);
            }
            catch{rsa.Dispose();throw;}
        }
    }
    internal byte[] Decrypt(byte[] data,bool sha1Mask)
    {
        byte[] raw=rsa.ExportPkcs8PrivateKey();
        try{return HuaweiShareWire.RsaTransform(false,PrivateKeyFactory.CreateKey(raw),sha1Mask,data);}
        finally{CryptographicOperations.ZeroMemory(raw);}
    }
    public void Dispose()=>rsa.Dispose();
}

internal sealed class HuaweiShareSession(byte[] key,byte[] hash):IDisposable
{
    private readonly HashSet<string> receivedNonces=new(StringComparer.Ordinal);
    private readonly byte[] key=key.Length==32?key:throw new CryptographicException(I18n.Diagnostic("Huawei session key is invalid.", "82462f735126"));
    internal byte[] App(byte[] plain,ulong sequence)
    {
        return HuaweiShareWire.FrameBytes(new(HuaweiShareWire.Magic,9,sequence,0,Message(plain)));
    }
    internal byte[] Message(byte[] plain)
    {
        byte[] nonce=RandomNumberGenerator.GetBytes(16);
        return HuaweiShareWire.Wrap(hash,2,HuaweiShareWire.Field(1,nonce),HuaweiShareWire.Crypt(true,key,nonce,plain));
    }
    internal byte[] OpenMessage(byte[] encoded)
    {
        var envelope=HuaweiShareWire.Open(encoded);
        if(envelope.Mode!=2)throw new CryptographicException(I18n.Diagnostic("Huawei Share expects an encrypted message.", "5967d11ed4bd"));
        byte[] nonce=HuaweiShareWire.Unwrap(envelope.Metadata,1);
        return OpenCipher(nonce,envelope.Body);
    }
    internal byte[] Channel(HuaweiShareWire.Frame header,byte[] data,ulong sequence)=>
        HuaweiShareWire.FrameBytes(new(HuaweiShareWire.Magic,21,sequence,0,Inner(header,data)));
    internal byte[] Inner(HuaweiShareWire.Frame header,byte[] data)
    {
        byte[] nonce=RandomNumberGenerator.GetBytes(12);
        return HuaweiShareWire.FrameBytes(header with{Body=[..nonce,..HuaweiShareWire.Crypt(true,key,nonce,data)]});
    }
    internal HuaweiShareWire.Frame OpenInner(byte[] data)
    {
        var frame=HuaweiShareWire.ParseFrame(data);
        return frame with{Body=OpenChannel(frame.Body)};
    }
    internal byte[] OpenChannel(byte[] body)
    {
        if(body.Length<28)throw new IOException(I18n.Diagnostic("Huawei channel message is incomplete.", "da6d575fef15"));
        return OpenCipher(body[..12],body[12..]);
    }
    private byte[] OpenCipher(byte[] nonce,byte[] body)
    {
        lock(receivedNonces)
        {
            if(receivedNonces.Count>=16384||!receivedNonces.Add(Convert.ToHexString(nonce)))
                throw new CryptographicException(I18n.Diagnostic("Repeated or too many Huawei channel messages.", "229ae31c2cf8"));
        }
        return HuaweiShareWire.Crypt(false,key,nonce,body);
    }
    public void Dispose()=>CryptographicOperations.ZeroMemory(key);
}
