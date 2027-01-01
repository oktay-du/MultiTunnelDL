using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

// MS-CDP v3 framing. TCP carries the same common header as the UDP
// presence messages. Lengths include the header and authentication tag.
internal static class CdpWire
{
    internal const int FragmentBytes=16384,MaximumMessage=512*1024;
    internal const byte Discovery=1,Connect=2,Control=3,Session=4,Ack=5,Disconnect=7;
    internal const ulong HostFlag=0x80000000;
    internal sealed record Header(byte Type,ushort Flags,uint Sequence,ulong Request,ushort Part,ushort Parts,
        ulong SessionId,ulong Channel,Dictionary<byte,byte[]> Extra);
    internal sealed record Frame(Header Header,byte[] Payload);
    internal sealed class Writer
    {
        private readonly MemoryStream output=new();
        internal void Byte(byte value)=>output.WriteByte(value);
        internal void U16(ushort value){Span<byte> bytes=stackalloc byte[2];BinaryPrimitives.WriteUInt16BigEndian(bytes,value);output.Write(bytes);}
        internal void U32(uint value){Span<byte> bytes=stackalloc byte[4];BinaryPrimitives.WriteUInt32BigEndian(bytes,value);output.Write(bytes);}
        internal void U64(ulong value){Span<byte> bytes=stackalloc byte[8];BinaryPrimitives.WriteUInt64BigEndian(bytes,value);output.Write(bytes);}
        internal void Bytes(ReadOnlySpan<byte> value)=>output.Write(value);
        internal void Sized(ReadOnlySpan<byte> value){if(value.Length>ushort.MaxValue)throw Invalid();U16((ushort)value.Length);Bytes(value);}
        internal void Text(string value)
        {
            if(value.Contains('\0'))throw Invalid();
            Sized(new UTF8Encoding(false,true).GetBytes(value));Byte(0);
        }
        internal byte[] Finish()=>output.ToArray();
    }
    internal sealed class Reader(byte[] bytes)
    {
        private int offset;
        internal int Remaining=>bytes.Length-offset;
        internal int Position=>offset;
        internal ReadOnlySpan<byte> Slice(int length)
        {
            if(length<0 || length>Remaining)throw Invalid();var result=bytes.AsSpan(offset,length);offset+=length;return result;
        }
        internal byte Byte()=>Slice(1)[0];
        internal ushort U16()=>BinaryPrimitives.ReadUInt16BigEndian(Slice(2));
        internal uint U32()=>BinaryPrimitives.ReadUInt32BigEndian(Slice(4));
        internal ulong U64()=>BinaryPrimitives.ReadUInt64BigEndian(Slice(8));
        internal byte[] Sized(int maximum)
        {
            int length=U16();if(length>maximum)throw Invalid();return Slice(length).ToArray();
        }
        internal string Text(int maximum)
        {
            try
            {
                string value=new UTF8Encoding(false,true).GetString(Sized(maximum));
                if(Byte()!=0 || value.Contains('\0'))throw Invalid();return value;
            }
            catch(DecoderFallbackException){throw Invalid();}
        }
        internal void End(){if(Remaining!=0)throw Invalid();}
    }
    internal static IOException Invalid()=>new("Invalid CDP message.");
    internal static byte[] U32(uint value){byte[] bytes=new byte[4];BinaryPrimitives.WriteUInt32BigEndian(bytes,value);return bytes;}
    internal static byte[] U64(ulong value,bool little=false)
    {
        byte[] bytes=new byte[8];
        if(little)BinaryPrimitives.WriteUInt64LittleEndian(bytes,value);else BinaryPrimitives.WriteUInt64BigEndian(bytes,value);
        return bytes;
    }
    internal static byte[] EncodeHeader(Header header,int contentLength)
    {
        if(header.Extra.Count>20 || header.Type is <1 or >7 || header.Parts is <1 or >32 || header.Part>=header.Parts ||
            header.Extra.Any(field=>field.Key==0 || field.Value.Length>255))throw Invalid();
        int length=42+header.Extra.Sum(field=>field.Value.Length+2)+contentLength;
        if(length>ushort.MaxValue || contentLength<0)throw Invalid();
        var writer=new Writer();
        writer.U16(0x3030);writer.U16((ushort)length);writer.Byte(3);writer.Byte(header.Type);writer.U16(header.Flags);
        writer.U32(header.Sequence);writer.U64(header.Request);writer.U16(header.Part);writer.U16(header.Parts);
        writer.U64(header.SessionId);writer.U64(header.Channel);
        foreach(var field in header.Extra){writer.Byte(field.Key);writer.Byte((byte)field.Value.Length);writer.Bytes(field.Value);}
        writer.U16(0);return writer.Finish();
    }
    internal static (Header Header,int Offset) ParseHeader(byte[] bytes)
    {
        var input=new Reader(bytes);
        if(bytes.Length<42 || bytes.Length>ushort.MaxValue || input.U16()!=0x3030 || input.U16()!=bytes.Length || input.Byte()!=3)
            throw Invalid();
        byte type=input.Byte();ushort flags=input.U16();uint sequence=input.U32();ulong request=input.U64();
        ushort part=input.U16(),parts=input.U16();ulong session=input.U64(),channel=input.U64();
        if(type is <1 or >7 || (flags&~15)!=0 || parts is <1 or >32 || part>=parts)throw Invalid();
        var fields=new Dictionary<byte,byte[]>();
        while(true)
        {
            byte field=input.Byte();int length=input.Byte();
            if(field==0){if(length!=0)throw Invalid();break;}
            if(fields.Count>=20 || !fields.TryAdd(field,input.Slice(length).ToArray()))throw Invalid();
        }
        return (new(type,flags,sequence,request,part,parts,session,channel,fields),input.Position);
    }
    internal static byte[] Plain(Header header,byte[] payload)=>AirPlayHapCrypto.Join(EncodeHeader(header,payload.Length),payload);
    internal static Frame DecodePlain(byte[] message)
    {
        var parsed=ParseHeader(message);if((parsed.Header.Flags&6)!=0)throw Invalid();
        return new(parsed.Header,message.AsSpan(parsed.Offset).ToArray());
    }
    internal static async Task<byte[]> Read(Stream stream,CancellationToken token)
    {
        byte[] prefix=new byte[4];await stream.ReadExactlyAsync(prefix,token).ConfigureAwait(false);
        int length=BinaryPrimitives.ReadUInt16BigEndian(prefix.AsSpan(2));
        if(prefix[0]!=0x30 || prefix[1]!=0x30 || length<42 || length>FragmentBytes+1024)throw Invalid();
        var packet=new byte[length];prefix.CopyTo(packet,0);
        await stream.ReadExactlyAsync(packet.AsMemory(4),token).ConfigureAwait(false);return packet;
    }
}

internal sealed class CdpCipher:IDisposable
{
    private readonly Aes payload=Aes.Create(),vector=Aes.Create();
    private readonly byte[] mac;
    internal CdpCipher(byte[] secret)
    {
        if(secret.Length!=64)throw new CryptographicException(I18n.Diagnostic("Invalid CDP session key.", "102e04752db6"));
        payload.Key=secret[..16];vector.Key=secret[16..32];mac=secret[32..];
    }
    private byte[] Iv(CdpWire.Header header)
    {
        Span<byte> input=stackalloc byte[16];
        BinaryPrimitives.WriteUInt64BigEndian(input,header.SessionId);
        BinaryPrimitives.WriteUInt32BigEndian(input[8..],header.Sequence);
        BinaryPrimitives.WriteUInt16BigEndian(input[12..],header.Part);
        BinaryPrimitives.WriteUInt16BigEndian(input[14..],header.Parts);
        return vector.EncryptEcb(input,PaddingMode.None);
    }
    internal byte[] Protect(CdpWire.Header header,ReadOnlySpan<byte> bytes)
    {
        header=header with{Flags=(ushort)(header.Flags|6)};
        int length=bytes.Length+4,padding=(16-length%16)%16;byte[] clear=new byte[length+padding];
        BinaryPrimitives.WriteUInt32BigEndian(clear,(uint)bytes.Length);bytes.CopyTo(clear.AsSpan(4));
        if(padding>0)clear.AsSpan(length).Fill((byte)padding);
        try
        {
            byte[] coded=payload.EncryptCbc(clear,Iv(header),PaddingMode.None);
            byte[] signed=AirPlayHapCrypto.Join(CdpWire.EncodeHeader(header,coded.Length),coded);
            byte[] tag=HMACSHA256.HashData(mac,signed);
            BinaryPrimitives.WriteUInt16BigEndian(signed.AsSpan(2),(ushort)(signed.Length+tag.Length));
            return AirPlayHapCrypto.Join(signed,tag);
        }
        finally{CryptographicOperations.ZeroMemory(clear);}
    }
    internal CdpWire.Frame Unprotect(byte[] message)
    {
        var parsed=CdpWire.ParseHeader(message);var header=parsed.Header;
        int codedLength=message.Length-parsed.Offset-32;
        if((header.Flags&6)!=6 || codedLength<16 || codedLength%16!=0)throw CdpWire.Invalid();
        byte[] signed=message[..^32];BinaryPrimitives.WriteUInt16BigEndian(signed.AsSpan(2),(ushort)signed.Length);
        if(!CryptographicOperations.FixedTimeEquals(HMACSHA256.HashData(mac,signed),message.AsSpan(message.Length-32)))
            throw new CryptographicException(I18n.Diagnostic("CDP message could not be authenticated.", "efdbd9fc3696"));
        byte[] clear=payload.DecryptCbc(message.AsSpan(parsed.Offset,codedLength),Iv(header),PaddingMode.None);
        try
        {
            uint length=BinaryPrimitives.ReadUInt32BigEndian(clear);int available=clear.Length-4;
            if(length>(uint)available || length>CdpWire.FragmentBytes || available-length>15 ||
                clear.AsSpan(4+(int)length).ContainsAnyExcept((byte)(available-length)))throw CdpWire.Invalid();
            return new(header,clear.AsSpan(4,(int)length).ToArray());
        }
        finally{CryptographicOperations.ZeroMemory(clear);}
    }
    public void Dispose(){payload.Dispose();vector.Dispose();CryptographicOperations.ZeroMemory(mac);}
}
