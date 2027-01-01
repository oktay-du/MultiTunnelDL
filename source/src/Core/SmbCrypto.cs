using System.Buffers.Binary;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

internal sealed class SmbCrypto:IDisposable
{
    private readonly ushort dialect,cipher;
    private readonly byte[] signing,encrypt,decrypt,noncePrefix=RandomNumberGenerator.GetBytes(4);
    private readonly object nonceGate=new();
    private readonly HashSet<(ulong Low,uint High)>? receivedNonces;
    private ulong nonceCounter;
    internal bool CanEncrypt=>cipher is 1 or 2 && encrypt.Length==16;
    internal SmbCrypto(ushort dialect,ushort cipher,byte[] sessionKey,byte[] preauth,bool server=false)
    {
        this.dialect=dialect;this.cipher=cipher;
        if(server)receivedNonces=[];
        if(dialect==0x0311)
        {
            signing=Derive(sessionKey,"SMBSigningKey\0"u8,preauth);
            encrypt=Derive(sessionKey,"SMBC2SCipherKey\0"u8,preauth);
            decrypt=Derive(sessionKey,"SMBS2CCipherKey\0"u8,preauth);
        }
        else if(dialect>=0x0300)
        {
            signing=Derive(sessionKey,"SMB2AESCMAC\0"u8,"SmbSign\0"u8);
            encrypt=Derive(sessionKey,"SMB2AESCCM\0"u8,"ServerIn \0"u8);
            decrypt=Derive(sessionKey,"SMB2AESCCM\0"u8,"ServerOut\0"u8);
        }
        else{signing=sessionKey.ToArray();encrypt=[];decrypt=[];}
        if(server)(encrypt,decrypt)=(decrypt,encrypt);
    }
    private static byte[] Derive(byte[] key,ReadOnlySpan<byte> label,ReadOnlySpan<byte> context)
    {
        byte[] input=new byte[4+label.Length+1+context.Length+4];
        BinaryPrimitives.WriteUInt32BigEndian(input,1);label.CopyTo(input.AsSpan(4));
        context.CopyTo(input.AsSpan(5+label.Length));BinaryPrimitives.WriteUInt32BigEndian(input.AsSpan(input.Length-4),128);
        byte[] hash=HMACSHA256.HashData(key,input);
        try{return hash[..16];}finally{CryptographicOperations.ZeroMemory(hash);}
    }
    private static byte[] Double(byte[] input)
    {
        byte[] result=new byte[16];int carry=0;
        for(int i=15;i>=0;i--){int value=input[i]*2+carry;result[i]=(byte)value;carry=value>>8;}
        if(carry!=0)result[15]^=0x87;return result;
    }
    private static byte[] Cmac(byte[] key,ReadOnlySpan<byte> data)
    {
        using var aes=Aes.Create();aes.Key=key;
        byte[] initial=aes.EncryptEcb(new byte[16],PaddingMode.None);
        byte[] first=Double(initial),second=Double(first),state=new byte[16],block=new byte[16];
        int count=Math.Max(1,(data.Length+15)/16);
        for(int i=0;i<count-1;i++)
        {
            data.Slice(i*16,16).CopyTo(block);
            for(int j=0;j<16;j++)block[j]^=state[j];
            state=aes.EncryptEcb(block,PaddingMode.None);
        }
        int rest=data.Length-(count-1)*16;Array.Clear(block);
        data.Slice((count-1)*16,rest).CopyTo(block);
        byte[] subkey=rest==16?first:second;
        if(rest<16)block[rest]=0x80;
        for(int j=0;j<16;j++)block[j]^=(byte)(subkey[j]^state[j]);
        byte[] tag=aes.EncryptEcb(block,PaddingMode.None);
        CryptographicOperations.ZeroMemory(initial);CryptographicOperations.ZeroMemory(first);CryptographicOperations.ZeroMemory(second);
        CryptographicOperations.ZeroMemory(state);CryptographicOperations.ZeroMemory(block);
        return tag;
    }
    private byte[] Signature(byte[] packet)=>dialect>=0x0300?Cmac(signing,packet):HMACSHA256.HashData(signing,packet)[..16];
    internal void Sign(byte[] packet)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(16),BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(16))|8);
        packet.AsSpan(48,16).Clear();
        Signature(packet).CopyTo(packet,48);
    }
    internal void Validate(byte[] packet)
    {
        if((BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(16))&8)==0)throw new IOException(I18n.Diagnostic("SMB response is not signed.", "04d11d860db7"));
        byte[] supplied=packet.AsSpan(48,16).ToArray();packet.AsSpan(48,16).Clear();
        byte[] calculated=Signature(packet);supplied.CopyTo(packet,48);
        if(!CryptographicOperations.FixedTimeEquals(calculated,supplied))throw new IOException(I18n.Diagnostic("SMB signature does not match.", "2a3e4f4b84ef"));
    }
    internal byte[] Encrypt(byte[] packet,ulong session)
    {
        if(!CanEncrypt)throw new IOException(I18n.Diagnostic("SMB encryption was not negotiated.", "6fd308a2bf79"));
        byte[] result=new byte[52+packet.Length];
        result[0]=0xfd;result[1]=(byte)'S';result[2]=(byte)'M';result[3]=(byte)'B';
        int nonceLength=cipher==2?12:11;
        noncePrefix.AsSpan(0,nonceLength-8).CopyTo(result.AsSpan(20));
        // All bound SMB channels use the same session encryption key and
        // nonce sequence. Reserve a unique counter before encrypting.
        ulong counter;
        lock(nonceGate)
        {
            if(nonceCounter==ulong.MaxValue)throw new IOException(I18n.Diagnostic("SMB nonce limit is reached.", "a7dd95eaf308"));
            counter=++nonceCounter;
        }
        BinaryPrimitives.WriteUInt64LittleEndian(result.AsSpan(20+nonceLength-8),counter);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(36),(uint)packet.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(42),1);BinaryPrimitives.WriteUInt64LittleEndian(result.AsSpan(44),session);
        if(cipher==2)
        {
            using var aes=new AesGcm(encrypt,16);
            aes.Encrypt(result.AsSpan(20,nonceLength),packet,result.AsSpan(52),result.AsSpan(4,16),result.AsSpan(20,32));
        }
        else
        {
            using var aes=new AesCcm(encrypt);
            aes.Encrypt(result.AsSpan(20,nonceLength),packet,result.AsSpan(52),result.AsSpan(4,16),result.AsSpan(20,32));
        }
        return result;
    }
    internal byte[] Decrypt(byte[] packet,ulong session)
    {
        if(!CanEncrypt || packet.Length<116 || BinaryPrimitives.ReadUInt64LittleEndian(packet.AsSpan(44))!=session ||
            BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(42))!=1 || BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(40))!=0 ||
            BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(36))!=(uint)(packet.Length-52))
            throw new IOException(I18n.Diagnostic("Invalid encrypted SMB response.", "2644b035d9f3"));
        byte[] clear=new byte[packet.Length-52];
        int nonceLength=cipher==2?12:11;
        try
        {
            if(cipher==2)
            {
                using var aes=new AesGcm(decrypt,16);
                aes.Decrypt(packet.AsSpan(20,nonceLength),packet.AsSpan(52),packet.AsSpan(4,16),clear,packet.AsSpan(20,32));
            }
            else
            {
                using var aes=new AesCcm(decrypt);
                aes.Decrypt(packet.AsSpan(20,nonceLength),packet.AsSpan(52),packet.AsSpan(4,16),clear,packet.AsSpan(20,32));
            }
            if(receivedNonces!=null)
            {
                ulong low=BinaryPrimitives.ReadUInt64LittleEndian(packet.AsSpan(20));
                uint high=BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(28));
                if(nonceLength==11)high&=0x00ffffff;
                lock(nonceGate)
                    if(receivedNonces.Count>=1_048_576||!receivedNonces.Add((low,high)))
                        throw new CryptographicException(I18n.Diagnostic("Reused or too many SMB channel nonces.", "d8047703fc63"));
            }
            return clear;
        }
        catch(CryptographicException)
        {CryptographicOperations.ZeroMemory(clear);throw new IOException(I18n.Diagnostic("SMB encryption proof is invalid.", "f276a4092496"));}
    }
    public void Dispose()
    {CryptographicOperations.ZeroMemory(signing);CryptographicOperations.ZeroMemory(encrypt);CryptographicOperations.ZeroMemory(decrypt);receivedNonces?.Clear();}
}
