using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace MultiTunnelDL.Core;

internal sealed record ReaderEmbeddedFontData(ReaderLayoutFont Face,string NativeFamily,byte[] Bytes);

internal static class ReaderEmbeddedFont
{
    internal const int MaximumRecord=16*1024*1024;
    private const int MaximumDecoded=12*1024*1024;
    private static uint U32(ReadOnlySpan<byte> value)=>BinaryPrimitives.ReadUInt32BigEndian(value);
    private static ushort U16(ReadOnlySpan<byte> value)=>BinaryPrimitives.ReadUInt16BigEndian(value);
    internal static bool TryHeader(ReadOnlySpan<byte> head,int length,out int decoded)
    {
        decoded=0;
        if(head.Length<24||!head.StartsWith("FONT"u8)||length>MaximumRecord)return false;
        uint size=U32(head[4..]),flags=U32(head[8..]),start=U32(head[12..]),keyLength=U32(head[16..]),keyOffset=U32(head[20..]);
        if(size is <12 or >MaximumDecoded||flags>3||start<24||start>length-4||
            (flags&2)!=0&&(keyLength is <1 or >1024||keyOffset<24||(ulong)keyOffset+keyLength>start))return false;
        decoded=(int)size;return true;
    }
    internal static ReaderEmbeddedFontData Decode(ReaderLayoutFont face,byte[] record,int expected,CancellationToken token)
    {
        if(!TryHeader(record,record.Length,out int size)||size!=expected)throw new FormatException(I18n.Diagnostic("Invalid Kindle font record.", "8d1e00cb202b"));
        uint flags=U32(record.AsSpan(8)),start=U32(record.AsSpan(12));
        int keyLength=(int)U32(record.AsSpan(16)),keyOffset=(int)U32(record.AsSpan(20));
        byte[] payload=record.AsSpan((int)start).ToArray();
        if((flags&2)!=0)
        {
            for(int index=0;index<Math.Min(payload.Length,1040);index++)payload[index]^=record[keyOffset+index%keyLength];
        }
        byte[] data;
        if((flags&1)!=0)
        {
            using var compressed=new MemoryStream(payload,false);
            using var input=new ZLibStream(compressed,CompressionMode.Decompress);
            data=new byte[size];
            for(int offset=0;offset<size;)
            {
                token.ThrowIfCancellationRequested();
                int read=input.Read(data,offset,Math.Min(65536,size-offset));
                if(read==0)throw new FormatException(I18n.Diagnostic("The embedded script is incomplete.", "ef6cc533b869"));
                offset+=read;
            }
            if(input.ReadByte()!=-1)throw new FormatException(I18n.Diagnostic("The scriptures are larger than their size.", "f2c46a33ee29"));
        }
        else
        {
            if(payload.Length!=size)throw new FormatException(I18n.Diagnostic("The embedded font is of the wrong size.", "b56d7defde2f"));
            data=payload;
        }
        token.ThrowIfCancellationRequested();
        return new(face,ValidateSfnt(data),data);
    }
    private static string ValidateSfnt(byte[] data)
    {
        var bytes=data.AsSpan();
        if(bytes.Length<12||U32(bytes) is not (0x00010000 or 0x4f54544f or 0x74727565))
            throw new FormatException(I18n.Diagnostic("Only individual TrueType or OpenType fonts are supported.", "f4ba5711a64a"));
        int count=U16(bytes[4..]);
        if(count is <1 or >256||12L+16L*count>bytes.Length)throw new FormatException(I18n.Diagnostic("Invalid OpenType table list.", "16781640ad59"));
        var tables=new Dictionary<uint,(int Offset,int Length)>();
        for(int index=0;index<count;index++)
        {
            var table=bytes.Slice(12+index*16,16);
            uint tag=U32(table),offset=U32(table[8..]),length=U32(table[12..]);
            if(offset<12+16*count||(ulong)offset+length>(ulong)bytes.Length||offset%4!=0||
                !tables.TryAdd(tag,((int)offset,(int)length)))
                throw new FormatException(I18n.Diagnostic("Invalid OpenType table.", "999c005687d5"));
        }
        if(!tables.TryGetValue(0x68656164,out var head)||head.Length<54||U32(bytes.Slice(head.Offset+12,4))!=0x5f0f3cf5||
            !tables.ContainsKey(0x636d6170)||!tables.ContainsKey(0x6d617870)||!tables.TryGetValue(0x6e616d65,out var name))
            throw new FormatException(I18n.Diagnostic("The embedded font does not contain a complete SFNT structure.", "867d6ab8759d"));
        return FamilyName(bytes.Slice(name.Offset,name.Length));
    }
    private static string FamilyName(ReadOnlySpan<byte> names)
    {
        if(names.Length<6||U16(names)>1)throw new FormatException(I18n.Diagnostic("Invalid OpenType name table.", "be7703e3def5"));
        int count=U16(names[2..]),start=U16(names[4..]);
        if(count>4096||6L+12L*count>names.Length||start<6+12*count||start>names.Length)
            throw new FormatException(I18n.Diagnostic("Invalid OpenType name references.", "c2e843411d4e"));
        string? best=null;int score=-1;
        for(int index=0;index<count;index++)
        {
            var item=names.Slice(6+12*index,12);
            int platform=U16(item),language=U16(item[4..]),id=U16(item[6..]),length=U16(item[8..]),offset=U16(item[10..]);
            if(id is not (1 or 16)||platform is not (0 or 1 or 3)||length is <1 or >256||start+offset+length>names.Length)continue;
            if(platform!=1&&(length&1)!=0)continue;
            string value=(platform==1?Encoding.Latin1:Encoding.BigEndianUnicode).GetString(names.Slice(start+offset,length)).Trim();
            if(value.Length is <1 or >128||value.Any(char.IsControl))continue;
            int ranking=(id==16?4:0)+(platform==3?2:platform==0?1:0)+(language==0x0409?1:0);
            if(ranking<=score)continue;
            score=ranking;best=value;
        }
        return best??throw new FormatException(I18n.Diagnostic("The embedded font does not contain a usable family name.", "52e14c2d008d"));
    }
}