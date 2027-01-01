using System.Security.Cryptography;
using System.Text;
using Org.BouncyCastle.Crypto.Digests;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Parameters;

namespace MultiTunnelDL.Core;

// A temporary share credential belongs to MultiTunnelDL only. NTLMv2
// challenge verification and the SMB session key are handled here without
// creating a Windows account or using the host credential database.
internal sealed class SmbNtlmServer:IDisposable
{
    private const uint Unicode=1,RequestTarget=4,Sign=16,Seal=32,Ntlm=0x200,AlwaysSign=0x8000,
        TargetServer=0x20000,Extended=0x80000,TargetInfo=0x800000,Version=0x2000000,
        Bits128=0x20000000,KeyExchange=0x40000000,Bits56=0x80000000;
    private const uint Required=Unicode|Sign|Ntlm|Extended|Bits128;
    private readonly string user;
    private readonly byte[] passwordHash;
    private readonly byte[] random=RandomNumberGenerator.GetBytes(8);
    private byte[]? negotiate,challenge;
    private uint flags;
    private long timestamp;
    private bool completed;
    private static readonly UnicodeEncoding StrictUnicode=new(false,false,true);
    internal SmbNtlmServer(string user,byte[] passwordHash)
    {this.user=user;this.passwordHash=passwordHash.ToArray();}
    internal static byte[] PasswordHash(string password)
    {
        byte[] bytes=Encoding.Unicode.GetBytes(password),hash=new byte[16];
        try{var md4=new MD4Digest();md4.BlockUpdate(bytes,0,bytes.Length);md4.DoFinal(hash,0);return hash;}
        finally{CryptographicOperations.ZeroMemory(bytes);}
    }
    internal static bool Type(byte[] message,uint type)=>message.Length>=12&&message.AsSpan(0,8).SequenceEqual("NTLMSSP\0"u8)&&SmbWire.U32(message,8)==type;
    private static void Field(byte[] output,int descriptor,int offset,byte[] value)
    {
        SmbWire.U16(output,descriptor,(ushort)value.Length);SmbWire.U16(output,descriptor+2,(ushort)value.Length);
        SmbWire.U32(output,descriptor+4,(uint)offset);value.CopyTo(output,offset);
    }
    private static byte[] Av(ushort id,byte[] data)
    {
        byte[] value=new byte[4+data.Length];SmbWire.U16(value,0,id);SmbWire.U16(value,2,(ushort)data.Length);data.CopyTo(value,4);return value;
    }
    internal byte[] Challenge(byte[] message)
    {
        if(negotiate!=null||!Type(message,1)||message.Length is <32 or >65536)throw new IOException(I18n.Diagnostic("Invalid SMB-NTLMv2 negotiation.", "ef6eb62f4f1b"));
        uint proposed=SmbWire.U32(message,12);
        if((proposed&Required)!=Required)throw new IOException(I18n.Diagnostic("The SMB login requires NTLMv2 with session signature and 128-bit keys.", "67e982500dca"));
        flags=Required|RequestTarget|AlwaysSign|TargetServer|TargetInfo|(proposed&(Seal|Version|KeyExchange|Bits56));
        if((flags&(Sign|Seal))==0)flags&=~KeyExchange;
        byte[] name=Encoding.Unicode.GetBytes("MULTITUNNELDL"),domain=Encoding.Unicode.GetBytes("MTDL");
        timestamp=DateTime.UtcNow.ToFileTimeUtc();
        byte[] stamp=new byte[8];SmbWire.U64(stamp,0,(ulong)timestamp);
        byte[] avFlags=new byte[4];SmbWire.U32(avFlags,0,2);
        byte[] target=[..Av(1,name),..Av(2,domain),..Av(3,name),..Av(4,domain),..Av(6,avFlags),..Av(7,stamp),..Av(0,[])];
        int header=(flags&Version)!=0?56:48;
        byte[] result=new byte[header+name.Length+target.Length];
        "NTLMSSP\0"u8.CopyTo(result);SmbWire.U32(result,8,2);SmbWire.U32(result,20,flags);
        random.CopyTo(result,24);
        if(header==56){result[48]=10;result[49]=0;SmbWire.U16(result,50,19041);result[55]=15;}
        Field(result,12,header,name);Field(result,40,header+name.Length,target);
        negotiate=message.ToArray();challenge=result.ToArray();return result;
    }
    private static byte[] Extract(byte[] message,int field,int minimum,int limit)
    {
        int length=SmbWire.U16(message,field);uint offset=SmbWire.U32(message,field+4);
        if(length>limit||length!=0&&(offset<minimum||offset>message.Length||length>message.Length-offset))
            throw new IOException(I18n.Diagnostic("Invalid NTLMv2 data field boundary.", "364b79150fab"));
        return length==0?[]:message.AsSpan((int)offset,length).ToArray();
    }
    private static string Text(byte[] data)
    {
        if(data.Length%2!=0)throw new IOException(I18n.Diagnostic("Invalid NTLMv2 string.", "16d02e01c78b"));
        string result=StrictUnicode.GetString(data);
        if(result.Any(char.IsControl))throw new IOException(I18n.Diagnostic("Invalid NTLMv2 account identifier.", "a1a8b826df6c"));
        return result;
    }
    private void CheckBlob(byte[] blob)
    {
        if(blob.Length is <32 or >49152||blob[0]!=1||blob[1]!=1||blob.AsSpan(2,6).IndexOfAnyExcept((byte)0)>=0||
            blob.AsSpan(24,4).IndexOfAnyExcept((byte)0)>=0||SmbWire.U64(blob,8)!=(ulong)timestamp||
            Math.Abs((DateTime.UtcNow-DateTime.FromFileTimeUtc(timestamp)).TotalMinutes)>5)
            throw new IOException(I18n.Diagnostic("Invalid or expired SMB-NTLMv2 detection.", "e3972c33c039"));
        int offset=28;var found=new HashSet<ushort>();bool mic=false,stamp=false,end=false;
        while(offset+4<=blob.Length)
        {
            ushort id=SmbWire.U16(blob,offset),length=SmbWire.U16(blob,offset+2);offset+=4;
            if(length>blob.Length-offset||!found.Add(id))throw new IOException(I18n.Diagnostic("Invalid NTLMv2 target information.", "683da2f7ae1b"));
            if(id==0)
            {
                if(length!=0||blob.AsSpan(offset).IndexOfAnyExcept((byte)0)>=0)throw new IOException(I18n.Diagnostic("Invalid NTLMv2 end field.", "24ecd310b4af"));
                end=true;break;
            }
            if(id==6)mic=length==4&&(SmbWire.U32(blob,offset)&2)!=0;
            if(id==7)stamp=length==8&&SmbWire.U64(blob,offset)==(ulong)timestamp;
            offset+=length;
        }
        if(!end||!mic||!stamp)throw new IOException(I18n.Diagnostic("SMB-NTLMv2 requires the session integrity proof.", "d850155ab315"));
    }
    internal byte[] Verify(byte[] message)
    {
        if(completed||negotiate==null||challenge==null||!Type(message,3)||message.Length is <80 or >65536)
            throw new IOException(I18n.Diagnostic("Invalid SMB-NTLMv2 application.", "e0a03e8365a1"));
        completed=true; // A challenge can be consumed only once.
        uint responseFlags=SmbWire.U32(message,60);
        if((responseFlags&Required)!=Required||(responseFlags&KeyExchange)!=(flags&KeyExchange))
            throw new IOException(I18n.Diagnostic("SMB-NTLMv2 registration flags have been changed.", "45f88f93dbb5"));
        int micOffset=(responseFlags&Version)!=0?72:64,header=micOffset+16;
        if(message.Length<header)throw new IOException(I18n.Diagnostic("SMB-NTLMv2 integrity proof is missing.", "b6ae544e6924"));
        byte[] nt=Extract(message,20,header,49168),encryptedKey=Extract(message,52,header,16),
            suppliedMic=message.AsSpan(micOffset,16).ToArray();
        string account=Text(Extract(message,36,header,512)),domain=Text(Extract(message,28,header,512));
        _=Extract(message,12,header,24);_=Extract(message,44,header,512);
        if(!account.Equals(user,StringComparison.OrdinalIgnoreCase)||nt.Length<48)
            throw new IOException(I18n.Diagnostic("SMB-NTLMv2 application rejected.", "ca6a7ff979ea"));
        byte[] key=HMACMD5.HashData(passwordHash,Encoding.Unicode.GetBytes(account.ToUpperInvariant()+domain));
        byte[]? baseKey=null,exported=null;
        try
        {
            byte[] blob=nt[16..];CheckBlob(blob);
            byte[] proof=HMACMD5.HashData(key,(byte[])[..random,..blob]);
            if(!CryptographicOperations.FixedTimeEquals(proof,nt.AsSpan(0,16)))
                throw new IOException(I18n.Diagnostic("SMB-NTLMv2 application rejected.", "ca6a7ff979ea"));
            baseKey=HMACMD5.HashData(key,proof);
            if((flags&KeyExchange)!=0)
            {
                if(encryptedKey.Length!=16)throw new IOException(I18n.Diagnostic("SMB-NTLMv2 session key is missing.", "5e325ec3989d"));
                var rc4=new RC4Engine();rc4.Init(false,new KeyParameter(baseKey));
                exported=new byte[16];rc4.ProcessBytes(encryptedKey,0,16,exported,0);
            }
            else
            {
                if(encryptedKey.Length!=0)throw new IOException(I18n.Diagnostic("Unexpected SMB-NTLMv2 session key.", "12b176ed928e"));
                exported=baseKey.ToArray();
            }
            byte[] cleared=message.ToArray();cleared.AsSpan(micOffset,16).Clear();
            byte[] mic=HMACMD5.HashData(exported,(byte[])[..negotiate,..challenge,..cleared]);
            if(!CryptographicOperations.FixedTimeEquals(mic,suppliedMic))
                throw new IOException(I18n.Diagnostic("SMB-NTLMv2 session integrity is invalid.", "58c67996e6df"));
            return exported.ToArray();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);CryptographicOperations.ZeroMemory(nt);
            if(baseKey!=null)CryptographicOperations.ZeroMemory(baseKey);
            if(exported!=null)CryptographicOperations.ZeroMemory(exported);
        }
    }
    public void Dispose()
    {
        CryptographicOperations.ZeroMemory(passwordHash);
        CryptographicOperations.ZeroMemory(random);
        if(negotiate!=null)CryptographicOperations.ZeroMemory(negotiate);
        if(challenge!=null)CryptographicOperations.ZeroMemory(challenge);
    }
}
