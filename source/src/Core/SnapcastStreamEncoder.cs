using System.Buffers.Binary;
using System.Text;

namespace MultiTunnelDL.Core;

internal sealed record SnapcastEncodedChunk(byte[] Data,long StartFrame,int Frames);

internal sealed class SnapcastStreamEncoder:IDisposable
{
    private readonly string codec;
    private readonly SnapcastCodec.Encoder? native;
    private readonly int predictor;
    private long position;
    internal byte[] Header{get;}
    internal SnapcastStreamEncoder(string codec,int opusBitrate,int opusComplexity,double vorbisQuality,int flacPredictor)
    {
        this.codec=codec;predictor=flacPredictor;
        byte[] header;
        switch(codec)
        {
            case "pcm":header=PcmHeader();break;
            case "flac":header=FlacHeader();break;
            case "opus":case "ogg":
                native=new SnapcastCodec.Encoder(codec,opusBitrate,opusComplexity,vorbisQuality);header=native.Header;break;
            default:throw new FormatException(I18n.Diagnostic("Unknown Snapcast output codec.", "01d09f0acd9a"));
        }
        byte[] name=Encoding.ASCII.GetBytes(codec);
        Header=new byte[8+name.Length+header.Length];
        BinaryPrimitives.WriteInt32LittleEndian(Header,name.Length);name.CopyTo(Header,4);
        BinaryPrimitives.WriteInt32LittleEndian(Header.AsSpan(4+name.Length),header.Length);
        header.CopyTo(Header,8+name.Length);
    }
    private static byte[] PcmHeader()
    {
        var header=new byte[44];
        "RIFF"u8.CopyTo(header);BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4),36);
        "WAVEfmt "u8.CopyTo(header.AsSpan(8));BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(16),16);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(20),1);BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(22),2);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(24),48000);BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(28),192000);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(32),4);BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(34),16);
        "data"u8.CopyTo(header.AsSpan(36));return header;
    }
    private static byte[] FlacHeader()
    {
        var header=new byte[42];"fLaC"u8.CopyTo(header);
        header[4]=0x80;header[7]=34;
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(8),16);
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(10),960);
        // Stream length and MD5 are unknown for a real-time stream.
        BinaryPrimitives.WriteUInt64BigEndian(header.AsSpan(18),(48000UL<<44)|(1UL<<41)|(15UL<<36));
        return header;
    }
    internal SnapcastEncodedChunk? Encode(byte[] pcm,int length)
    {
        if(native!=null)return native.Encode(pcm,length);
        if(length==0)return null;
        if(length<0||length>3840||length>pcm.Length||length%4!=0)throw new FormatException(I18n.Diagnostic("Invalid snapcast PCM data.", "1bc9825641e9"));
        int frames=length/4;
        byte[] data=codec=="flac"?FlacFrame(pcm.AsSpan(0,length),frames,position,predictor):pcm[..length];
        var result=new SnapcastEncodedChunk(data,position,frames);position+=frames;return result;
    }
    private sealed class BitWriter
    {
        private readonly MemoryStream stream;
        private int pending,bits;
        internal BitWriter(MemoryStream stream)=>this.stream=stream;
        internal void Write(uint value,int count)
        {
            for(int remaining=count;remaining>0;)
            {
                int take=Math.Min(remaining,8-bits);remaining-=take;
                pending=(pending<<take)|(int)((value>>remaining)&((1u<<take)-1));
                bits+=take;if(bits==8){stream.WriteByte((byte)pending);pending=bits=0;}
            }
        }
        internal void Unary(uint zeros)
        {
            while(zeros>=8){Write(0,8);zeros-=8;}
            if(zeros>0)Write(0,(int)zeros);Write(1,1);
        }
        internal void Signed(int value,int count)=>Write(unchecked((uint)value),count);
        internal void Finish(){if(bits!=0)Write(0,8-bits);}
    }
    private static uint Residual(int[] samples,int index,int order)
    {
        int expected=order switch{0=>0,1=>samples[index-1],2=>2*samples[index-1]-samples[index-2],
            3=>3*samples[index-1]-3*samples[index-2]+samples[index-3],
            _=>4*samples[index-1]-6*samples[index-2]+4*samples[index-3]-samples[index-4]};
        int delta=samples[index]-expected;
        return unchecked((uint)((delta<<1)^(delta>>31)));
    }
    private static void Subframe(BitWriter writer,int[] samples,int maxOrder)
    {
        if(samples.All(value=>value==samples[0]))
        {writer.Write(0,8);writer.Signed(samples[0],16);return;}
        int order=-1,parameter=0;long best=8+16L*samples.Length;
        for(int candidate=0;candidate<=Math.Min(maxOrder,samples.Length-1);candidate++)
        {
            var residual=new uint[samples.Length-candidate];
            for(int i=candidate;i<samples.Length;i++)residual[i-candidate]=Residual(samples,i,candidate);
            for(int rice=0;rice<15;rice++)
            {
                long cost=8+16L*candidate+10+residual.Length*(rice+1L);
                if(cost>=best)continue;
                foreach(uint value in residual){cost+=value>>rice;if(cost>=best)break;}
                if(cost<best){best=cost;order=candidate;parameter=rice;}
            }
        }
        if(order<0)
        {
            writer.Write(2,8);foreach(int sample in samples)writer.Signed(sample,16);return;
        }
        writer.Write((uint)((8+order)<<1),8);
        for(int i=0;i<order;i++)writer.Signed(samples[i],16);
        writer.Write(0,6);writer.Write((uint)parameter,4);
        for(int index=order;index<samples.Length;index++)
        {
            uint value=Residual(samples,index,order);
            writer.Unary(value>>parameter);
            if(parameter>0)writer.Write(value&((1u<<parameter)-1),parameter);
        }
    }
    private static byte[] FlacFrame(ReadOnlySpan<byte> pcm,int frames,long position,int maxOrder)
    {
        using var output=new MemoryStream(4096);
        output.Write([0xff,0xf9,0x70,0x18]); // Variable block size, sample rate from STREAMINFO, independent 16-bit stereo.
        output.Write(FlacFrameRebaser.EncodeNumber((ulong)position,true));
        Span<byte> block=stackalloc byte[2];BinaryPrimitives.WriteUInt16BigEndian(block,(ushort)(frames-1));output.Write(block);
        output.WriteByte(FlacFrameRebaser.Crc8(output.ToArray()));
        var writer=new BitWriter(output);
        for(int channel=0;channel<2;channel++)
        {
            var samples=new int[frames];
            for(int i=0;i<frames;i++)samples[i]=BinaryPrimitives.ReadInt16LittleEndian(pcm[(i*4+channel*2)..]);
            Subframe(writer,samples,maxOrder);
        }
        writer.Finish();
        BinaryPrimitives.WriteUInt16BigEndian(block,FlacFrameRebaser.Crc16(output.ToArray()));output.Write(block);
        return output.ToArray();
    }
    public void Dispose()=>native?.Dispose();
}
