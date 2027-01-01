using System.Buffers.Binary;

namespace MultiTunnelDL.Core;

// RFC 9639: FLAC frame numbering is stored in the header, independently
// of the compressed audio subframes. A clip can rebase those numbers
// without decoding audio, provided every original frame is verifiable.
internal sealed class FlacFrameRebaser
{
    internal readonly record struct FrameHeader(bool Variable,ulong Number,int NumberLength,int SampleCount,int HeaderCrc);
    private bool? variable;
    private ulong firstNumber,nextNumber;
    private long samples;
    private int frames;
    private int smallest=int.MaxValue,largest,minBlock=int.MaxValue,maxBlock;
    internal long Samples=>samples;
    internal int MinimumFrameBytes=>frames==0?0:smallest;
    internal int MaximumFrameBytes=>largest;

    internal byte[] Rewrite(ReadOnlySpan<byte> frame)
    {
        if(!TryHeader(frame,out var header)||frame.Length<header.HeaderCrc+4||
            Crc16(frame[..^2])!=BinaryPrimitives.ReadUInt16BigEndian(frame[^2..]))
            throw new IOException(I18n.Diagnostic("FLAC audio frame has an invalid checksum or header structure.", "cc1d36e1822b"));
        if(variable==null){variable=header.Variable;firstNumber=nextNumber=header.Number;}
        if(variable!=header.Variable||header.Number!=nextNumber)throw new IOException(I18n.Diagnostic("The FLAC frame sequence is not gap-free.", "5830629a69a0"));
        ulong index=header.Number-firstNumber;
        byte[] number=EncodeNumber(index,header.Variable);
        int delta=number.Length-header.NumberLength,headerCrc=header.HeaderCrc+delta;
        var result=new byte[checked(frame.Length+delta)];
        frame[..4].CopyTo(result);number.CopyTo(result,4);
        frame.Slice(4+header.NumberLength,header.HeaderCrc-4-header.NumberLength).CopyTo(result.AsSpan(4+number.Length));
        result[headerCrc]=Crc8(result.AsSpan(0,headerCrc));
        frame.Slice(header.HeaderCrc+1,frame.Length-header.HeaderCrc-3).CopyTo(result.AsSpan(headerCrc+1));
        BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(result.Length-2),Crc16(result.AsSpan(0,result.Length-2)));
        nextNumber=checked(nextNumber+(header.Variable?(ulong)header.SampleCount:1));
        samples=checked(samples+header.SampleCount);frames++;
        smallest=Math.Min(smallest,result.Length);largest=Math.Max(largest,result.Length);
        minBlock=Math.Min(minBlock,header.SampleCount);maxBlock=Math.Max(maxBlock,header.SampleCount);
        return result;
    }

    internal static bool TryHeader(ReadOnlySpan<byte> frame,out FrameHeader header)
    {
        header=default;
        if(frame.Length<6||frame[0]!=255||(frame[1]&0xfe)!=0xf8||
            (frame[3]&1)!=0||(frame[3]>>4)>10||((frame[3]>>1)&7)==3)return false;
        int blockCode=frame[2]>>4,rateCode=frame[2]&15;
        if(blockCode==0||rateCode==15)return false;
        bool variable=(frame[1]&1)!=0;
        if(!ReadNumber(frame[4..],variable,out ulong number,out int count))return false;
        int offset=4+count;
        int blockSize;
        if(blockCode==6)
        {
            if(offset>=frame.Length)return false;
            blockSize=frame[offset++]+1;
        }
        else if(blockCode==7)
        {
            if(frame.Length-offset<2)return false;
            blockSize=BinaryPrimitives.ReadUInt16BigEndian(frame[offset..])+1;offset+=2;
        }
        else blockSize=blockCode switch{1=>192,>=2 and <=5=>576<<(blockCode-2),_=>256<<(blockCode-8)};
        if(blockSize>65535)return false;
        int rateBytes=rateCode==12?1:rateCode is 13 or 14?2:0;
        if(frame.Length-offset<=rateBytes)return false;
        if(rateBytes==1&&frame[offset]==0||rateBytes==2&&BinaryPrimitives.ReadUInt16BigEndian(frame[offset..])==0)return false;
        offset+=rateBytes;
        if(Crc8(frame[..offset])!=frame[offset])return false;
        header=new(variable,number,count,blockSize,offset);return true;
    }

    private static readonly ulong[] MaximumNumber=[0x7f,0x7ff,0xffff,0x1fffff,0x3ffffff,0x7fffffff,0xfffffffff];
    private static bool ReadNumber(ReadOnlySpan<byte> bytes,bool variable,out ulong value,out int count)
    {
        value=0;count=0;if(bytes.IsEmpty)return false;
        byte first=bytes[0];
        if(first<128){value=first;count=1;return true;}
        int leading=0;
        for(int mask=128;(first&mask)!=0&&mask>0;mask>>=1)leading++;
        if(leading<2||leading>7||leading>bytes.Length||!variable&&leading>6)return false;
        ulong number=(ulong)(first&((1<<(7-leading))-1));
        for(int i=1;i<leading;i++)
        {
            if((bytes[i]&0xc0)!=0x80)return false;
            number=(number<<6)|(uint)(bytes[i]&63);
        }
        if(number<=MaximumNumber[leading-2]||number>MaximumNumber[leading-1])return false;
        value=number;count=leading;return true;
    }
    internal static byte[] EncodeNumber(ulong value,bool variable)
    {
        int length=Array.FindIndex(MaximumNumber,limit=>value<=limit)+1;
        if(length==0||!variable&&length>6)throw new IOException(I18n.Diagnostic("FLAC number is out of format.", "eb5b93f507de"));
        if(length==1)return [(byte)value];
        var bytes=new byte[length];
        for(int i=length-1;i>0;i--){bytes[i]=(byte)(0x80|(value&63));value>>=6;}
        bytes[0]=(byte)((0xffUL<<(8-length))|value);
        return bytes;
    }
    private static readonly byte[] Crc8Table=Enumerable.Range(0,256).Select(value=>
    {
        int crc=value;
        for(int bit=0;bit<8;bit++)crc=((crc<<1)^((crc&0x80)!=0?7:0))&255;
        return (byte)crc;
    }).ToArray();
    private static readonly ushort[] Crc16Table=Enumerable.Range(0,256).Select(value=>
    {
        int crc=value<<8;
        for(int bit=0;bit<8;bit++)crc=((crc<<1)^((crc&0x8000)!=0?0x8005:0))&65535;
        return (ushort)crc;
    }).ToArray();
    internal static byte Crc8(ReadOnlySpan<byte> bytes)
    {
        byte crc=0;
        foreach(byte value in bytes)crc=Crc8Table[crc^value];
        return crc;
    }
    internal static ushort Crc16(ReadOnlySpan<byte> bytes)
    {
        ushort crc=0;
        foreach(byte value in bytes)crc=(ushort)((crc<<8)^Crc16Table[(crc>>8)^value]);
        return crc;
    }
    internal void UpdateStreamInfo(Span<byte> info)
    {
        if(info.Length!=34||samples<=0||(ulong)samples>MaximumNumber[^1]||
            smallest<0||largest<smallest||largest>0xffffff||minBlock>65535||maxBlock>65535)throw new IOException(I18n.Diagnostic("FLAC-Streaminfo does not fit the neckline.", "5cf20c6c2ff1"));
        int fixedSize=Math.Max(maxBlock,BinaryPrimitives.ReadUInt16BigEndian(info[2..]));
        int minSamples=variable==false?fixedSize:minBlock;
        int maxSamples=variable==false?fixedSize:maxBlock;
        BinaryPrimitives.WriteUInt16BigEndian(info,(ushort)Math.Max(16,minSamples));
        BinaryPrimitives.WriteUInt16BigEndian(info[2..],(ushort)Math.Max(16,maxSamples));
        info[4]=(byte)(smallest>>16);info[5]=(byte)(smallest>>8);info[6]=(byte)smallest;
        info[7]=(byte)(largest>>16);info[8]=(byte)(largest>>8);info[9]=(byte)largest;
        ulong combined=BinaryPrimitives.ReadUInt64BigEndian(info[10..]);
        BinaryPrimitives.WriteUInt64BigEndian(info[10..],(combined&~0xfffffffffUL)|(ulong)samples);
        info[18..34].Clear(); // original stream digest would describe different audio
    }
}
