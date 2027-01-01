using System.Buffers.Binary;

namespace MultiTunnelDL.Core;

internal sealed record SnapAudioFormat(string Codec,int Rate,int Channels,int Bits,int MaximumBlock=65535)
{
    internal int FrameBytes=>Channels*2;
    internal static SnapAudioFormat Parse(string codec,ReadOnlySpan<byte> header)
    {
        if(codec=="pcm")
        {
            if(header.Length<36||!header[..4].SequenceEqual("RIFF"u8)||!header.Slice(8,4).SequenceEqual("WAVE"u8))
                throw new FormatException(I18n.Diagnostic("Snapcast PCM identifier missing.", "5e36b91567e5"));
            int offset=12;
            while(header.Length-offset>=8)
            {
                var kind=header.Slice(offset,4);uint length=BinaryPrimitives.ReadUInt32LittleEndian(header[(offset+4)..]);offset+=8;
                if(length>header.Length-offset)break;
                if(kind.SequenceEqual("fmt "u8))
                {
                    if(length<16||BinaryPrimitives.ReadUInt16LittleEndian(header[offset..])!=1)throw new FormatException(I18n.Diagnostic("Snapcast PCM must be integer.", "6ce34315a200"));
                    int channels=BinaryPrimitives.ReadUInt16LittleEndian(header[(offset+2)..]),rate=checked((int)BinaryPrimitives.ReadUInt32LittleEndian(header[(offset+4)..])),
                        align=BinaryPrimitives.ReadUInt16LittleEndian(header[(offset+12)..]),bits=BinaryPrimitives.ReadUInt16LittleEndian(header[(offset+14)..]);
                    if(bits is not (8 or 16 or 24 or 32)||align!=channels*(bits/8))throw new FormatException(I18n.Diagnostic("Unknown Snapcast PCM format.", "57da4e340a58"));
                    return Validate(new(codec,rate,channels,bits));
                }
                offset+=checked((int)length+(int)(length&1));
            }
            throw new FormatException(I18n.Diagnostic("Snapcast PCM format block is missing.", "5d6219b25bbb"));
        }
        if(codec=="flac")
        {
            if(header.Length<42||!header[..4].SequenceEqual("fLaC"u8)||(header[4]&0x7f)!=0||
                header[5]!=0||header[6]!=0||header[7]!=34)throw new FormatException(I18n.Diagnostic("Snapcast-FLAC-STREAMINFO is missing.", "12b9cee48162"));
            ReadOnlySpan<byte> info=header.Slice(8,34);
            int maximum=BinaryPrimitives.ReadUInt16BigEndian(info[2..]);
            ulong packed=BinaryPrimitives.ReadUInt64BigEndian(info[10..]);
            return Validate(new(codec,(int)(packed>>44),(int)((packed>>41)&7)+1,(int)((packed>>36)&31)+1,maximum));
        }
        throw new FormatException((I18n.Diagnostic("This Snapcast audio version is not yet supported:", "48d7ccf9ca7e") + " ")+codec);
    }
    private static SnapAudioFormat Validate(SnapAudioFormat format)
    {
        if(format.Rate is <8000 or >192000||format.Channels is <1 or >8||format.Bits is <8 or >32||
            format.MaximumBlock is <16 or >65535)throw new FormatException(I18n.Diagnostic("Snapcast audio format is outside the supported limits.", "17a02f793ba8"));
        return format;
    }
    private static short Convert(long value,int bits)
    {
        if(bits>16)value>>=bits-16;
        else if(bits<16)value<<=16-bits;
        return (short)Math.Clamp(value,short.MinValue,short.MaxValue);
    }
    internal byte[] Decode(byte[] payload)
    {
        if(Codec=="flac")return SnapcastFlac.Decode(this,payload);
        // Snapcast transports 24-bit PCM in four-byte sample containers.
        int sampleBytes=Bits==24?4:Bits/8;
        if(payload.Length==0||payload.Length%(sampleBytes*Channels)!=0)throw new IOException(I18n.Diagnostic("Snapcast PCM block is incomplete.", "d739207ac22a"));
        if(Bits==16)return payload;
        byte[] result=new byte[payload.Length/sampleBytes*2];
        for(int i=0,j=0;i<payload.Length;i+=sampleBytes,j+=2)
        {
            long value=Bits switch
            {
                8=>payload[i]-128,
                24=>(payload[i]|payload[i+1]<<8|payload[i+2]<<16)<<8>>8,
                _=>BinaryPrimitives.ReadInt32LittleEndian(payload.AsSpan(i,4))
            };
            BinaryPrimitives.WriteInt16LittleEndian(result.AsSpan(j),Convert(value,Bits));
        }
        return result;
    }
    internal short Sample(long value)=>Convert(value,Bits);
}

// FLAC frame decoder for the stream formats used by Snapcast. The transport
// provides frame boundaries, but a wire chunk can contain more than one frame.
internal static class SnapcastFlac
{
    private ref struct Bits(ReadOnlySpan<byte> bytes)
    {
        private readonly ReadOnlySpan<byte> data=bytes;
        internal int Position{get;private set;}
        internal int BytePosition=>Position/8;
        internal ulong Read(int count)
        {
            if(count is <0 or >36||count>data.Length*8-Position)throw Invalid();
            ulong value=0;
            while(count>0)
            {
                int available=8-(Position&7),take=Math.Min(available,count);
                value=(value<<take)|(uint)((data[Position>>3]>>(available-take))&((1<<take)-1));
                Position+=take;count-=take;
            }
            return value;
        }
        internal long Signed(int count)
        {
            if(count==0)return 0;
            ulong value=Read(count);return (value&(1UL<<(count-1)))!=0?(long)(value-(1UL<<count)):(long)value;
        }
        internal int Unary()
        {
            int zeros=0;
            while(Read(1)==0){if(++zeros>1048576)throw Invalid();}
            return zeros;
        }
        internal void Align()
        {
            int rest=(8-(Position&7))&7;
            if(rest>0&&Read(rest)!=0)throw Invalid();
        }
    }
    private static IOException Invalid()=>new("Invalid or damaged Snapcast FLAC frame.");
    private static byte Crc8(ReadOnlySpan<byte> data)
    {
        int crc=0;
        foreach(byte value in data)
        {
            crc^=value;
            for(int i=0;i<8;i++)crc=((crc<<1)^((crc&0x80)!=0?7:0))&255;
        }
        return (byte)crc;
    }
    private static ushort Crc16(ReadOnlySpan<byte> data)
    {
        int crc=0;
        foreach(byte value in data)
        {
            crc^=value<<8;
            for(int i=0;i<8;i++)crc=((crc<<1)^((crc&0x8000)!=0?0x8005:0))&65535;
        }
        return (ushort)crc;
    }
    private static void SkipFrameNumber(ref Bits bits)
    {
        int first=(int)bits.Read(8);
        if(first<128)return;
        int count=0;for(int mask=128;(first&mask)!=0;mask>>=1)count++;
        if(count is <2 or >7)throw Invalid();
        for(int i=1;i<count;i++)if((bits.Read(8)&0xc0)!=0x80)throw Invalid();
    }
    private static void Residual(ref Bits bits,long[] samples,int order)
    {
        int method=(int)bits.Read(2);if(method>1)throw Invalid();
        int parameterBits=method==0?4:5,escape=(1<<parameterBits)-1;
        int partitions=1<<(int)bits.Read(4);
        if(samples.Length%partitions!=0||samples.Length/partitions<order)throw Invalid();
        int position=order,partitionSize=samples.Length/partitions;
        for(int p=0;p<partitions;p++)
        {
            int count=partitionSize-(p==0?order:0),parameter=(int)bits.Read(parameterBits);
            if(parameter==escape)
            {
                int raw=(int)bits.Read(5);
                for(int i=0;i<count;i++)samples[position++]=bits.Signed(raw);
            }
            else
            {
                for(int i=0;i<count;i++)
                {
                    ulong mapped=((ulong)bits.Unary()<<parameter)|bits.Read(parameter);
                    if(mapped>uint.MaxValue*2UL+1)throw Invalid();
                    samples[position++]=(long)(mapped>>1)^-((long)mapped&1);
                }
            }
        }
        if(position!=samples.Length)throw Invalid();
    }
    private static long[] Subframe(ref Bits bits,int count,int width)
    {
        if(bits.Read(1)!=0)throw Invalid();
        int type=(int)bits.Read(6),waste=bits.Read(1)!=0?bits.Unary()+1:0;
        int sampleBits=width-waste;if(sampleBits is <1 or >33)throw Invalid();
        var samples=new long[count];
        if(type==0)Array.Fill(samples,bits.Signed(sampleBits));
        else if(type==1)
        {
            for(int i=0;i<count;i++)samples[i]=bits.Signed(sampleBits);
        }
        else if(type is >=8 and <=12)
        {
            int order=type-8;if(order>count)throw Invalid();
            for(int i=0;i<order;i++)samples[i]=bits.Signed(sampleBits);
            Residual(ref bits,samples,order);
            for(int i=order;i<count;i++)
            {
                long prediction=order switch
                {0=>0,1=>samples[i-1],2=>2*samples[i-1]-samples[i-2],
                    3=>3*samples[i-1]-3*samples[i-2]+samples[i-3],
                    _=>4*samples[i-1]-6*samples[i-2]+4*samples[i-3]-samples[i-4]};
                samples[i]=checked(samples[i]+prediction);
            }
        }
        else if(type is >=32 and <=63)
        {
            int order=(type&31)+1;if(order>count)throw Invalid();
            for(int i=0;i<order;i++)samples[i]=bits.Signed(sampleBits);
            int precision=(int)bits.Read(4)+1;if(precision==16)throw Invalid();
            int shift=(int)bits.Signed(5);var coefficients=new long[order];
            for(int i=0;i<order;i++)coefficients[i]=bits.Signed(precision);
            Residual(ref bits,samples,order);
            for(int i=order;i<count;i++)
            {
                long prediction=0;
                for(int n=0;n<order;n++)prediction=checked(prediction+coefficients[n]*samples[i-n-1]);
                prediction=shift>=0?prediction>>shift:checked(prediction*(1L<<-shift));
                samples[i]=checked(samples[i]+prediction);
            }
        }
        else throw Invalid();
        long minimum=-(1L<<(sampleBits-1)),maximum=(1L<<(sampleBits-1))-1;
        for(int i=0;i<count;i++)
        {
            if(samples[i]<minimum||samples[i]>maximum)throw Invalid();
            samples[i]<<=waste;
        }
        return samples;
    }
    private static int Frame(SnapAudioFormat format,ReadOnlySpan<byte> data,Stream output)
    {
        var bits=new Bits(data);
        if(bits.Read(14)!=0x3ffe||bits.Read(1)!=0)throw Invalid();
        _=bits.Read(1);int blockCode=(int)bits.Read(4),sampleCode=(int)bits.Read(4),assignment=(int)bits.Read(4),depthCode=(int)bits.Read(3);
        if(bits.Read(1)!=0||blockCode==0||sampleCode==15||depthCode==3||assignment>10)throw Invalid();
        SkipFrameNumber(ref bits);
        int count=blockCode switch{1=>192,>=2 and <=5=>576<<(blockCode-2),6=>(int)bits.Read(8)+1,7=>(int)bits.Read(16)+1,
            _=>256<<(blockCode-8)};
        int rate=sampleCode switch{0=>format.Rate,1=>88200,2=>176400,3=>192000,4=>8000,5=>16000,6=>22050,7=>24000,8=>32000,9=>44100,10=>48000,11=>96000,
            12=>(int)bits.Read(8)*1000,13=>(int)bits.Read(16),14=>(int)bits.Read(16)*10,_=>0};
        int width=depthCode switch{0=>format.Bits,1=>8,2=>12,4=>16,5=>20,6=>24,7=>32,_=>0};
        int channels=assignment<=7?assignment+1:2;
        if(count<1||count>format.MaximumBlock||rate!=format.Rate||width!=format.Bits||channels!=format.Channels)throw Invalid();
        int headerEnd=bits.BytePosition;
        if(bits.Read(8)!=Crc8(data[..headerEnd]))throw Invalid();
        var samples=new long[channels][];
        for(int channel=0;channel<channels;channel++)
        {
            bool side=assignment==8&&channel==1||assignment==9&&channel==0||assignment==10&&channel==1;
            samples[channel]=Subframe(ref bits,count,width+(side?1:0));
        }
        bits.Align();int frameEnd=bits.BytePosition;
        if(bits.Read(16)!=Crc16(data[..frameEnd]))throw Invalid();
        byte[] pcm=new byte[checked(count*channels*2)];
        for(int i=0;i<count;i++)
        {
            if(assignment==8)samples[1][i]=samples[0][i]-samples[1][i];
            else if(assignment==9)samples[0][i]+=samples[1][i];
            else if(assignment==10)
            {
                long side=samples[1][i],mid=(samples[0][i]<<1)|(side&1);
                samples[0][i]=(mid+side)>>1;samples[1][i]=(mid-side)>>1;
            }
            long minimum=-(1L<<(width-1)),maximum=(1L<<(width-1))-1;
            for(int channel=0;channel<channels;channel++)
            {
                if(samples[channel][i]<minimum||samples[channel][i]>maximum)throw Invalid();
                BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan((i*channels+channel)*2),format.Sample(samples[channel][i]));
            }
        }
        output.Write(pcm);return bits.BytePosition;
    }
    internal static byte[] Decode(SnapAudioFormat format,byte[] payload)
    {
        if(payload.Length is <6 or >1048576)throw Invalid();
        using var output=new MemoryStream();int offset=0,frames=0;
        while(offset<payload.Length)
        {
            if(++frames>256||output.Length>8*1024*1024)throw Invalid();
            offset+=Frame(format,payload.AsSpan(offset),output);
        }
        return output.ToArray();
    }
}
