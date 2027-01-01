using System.Buffers.Binary;
using System.Text;

namespace MultiTunnelDL.Core;

// A bounded streaming EBML writer. The segment length is deliberately unknown;
// every cluster and track is complete, so the decoder can consume it as it arrives.
internal sealed record LiveMatroskaTrack(int Number,string Codec,int SampleRate=0,int Channels=0,int BitDepth=0,
    int FramesPerPacket=0,byte[]? Private=null,int Width=0,int Height=0,long CodecDelayNs=0,long SeekPreRollNs=0);
internal sealed class LiveMatroska(Stream destination,LiveMatroskaTrack[] tracks)
{
    private readonly List<byte[]> blocks=[];
    private long clusterTime=-1,lastTime;
    private int buffered;
    private bool started;
    private static byte[] Id(uint id)
    {
        Span<byte> bytes=stackalloc byte[4];BinaryPrimitives.WriteUInt32BigEndian(bytes,id);
        int start=0;while(start<3 && bytes[start]==0)start++;
        return bytes[start..].ToArray();
    }
    private static byte[] Size(int length)
    {
        if(length<0)throw new ArgumentOutOfRangeException(nameof(length));
        int bytes=1;
        while((ulong)length>=((1UL<<(bytes*7))-1))bytes++;
        var result=new byte[bytes];uint value=(uint)length;
        for(int i=bytes-1;i>=0;i--){result[i]=(byte)value;value>>=8;}
        result[0]|=(byte)(1<<(8-bytes));return result;
    }
    private static byte[] Element(uint id,byte[] data)=>AirPlayHapCrypto.Join(Id(id),Size(data.Length),data);
    private static byte[] Group(uint id,params byte[][] children)=>Element(id,AirPlayHapCrypto.Join(children));
    private static byte[] Number(uint id,ulong value)
    {
        Span<byte> data=stackalloc byte[8];BinaryPrimitives.WriteUInt64BigEndian(data,value);
        int offset=0;while(offset<7 && data[offset]==0)offset++;
        return Element(id,data[offset..].ToArray());
    }
    private static byte[] Text(uint id,string value)=>Element(id,Encoding.UTF8.GetBytes(value));
    private static byte[] Real(uint id,double value)
    {
        byte[] bytes=new byte[8];BinaryPrimitives.WriteInt64BigEndian(bytes,BitConverter.DoubleToInt64Bits(value));
        return Element(id,bytes);
    }
    private static byte[] Track(LiveMatroskaTrack track)
    {
        bool audio=track.SampleRate>0;
        if(track.Number is <1 or >126 || audio && (track.SampleRate is <8000 or >192000 || track.Channels is <1 or >8) ||
            !audio && (track.Width is <1 or >8192 || track.Height is <1 or >8192) || track.Private?.Length>65536)
            throw new FormatException(I18n.Diagnostic("Invalid media stream for Matroska.", "45c0255924c0"));
        var fields=new List<byte[]>{Number(0xD7,(ulong)track.Number),Number(0x73C5,(ulong)track.Number),
            Number(0x83,audio?2UL:1UL),Number(0x9C,0),Text(0x86,track.Codec)};
        if(track.Private is {Length:>0})fields.Add(Element(0x63A2,track.Private));
        if(track.CodecDelayNs>0)fields.Add(Number(0x56AA,(ulong)track.CodecDelayNs));
        if(track.SeekPreRollNs>0)fields.Add(Number(0x56BB,(ulong)track.SeekPreRollNs));
        if(audio)
        {
            if(track.FramesPerPacket>0)fields.Add(Number(0x23E383,(ulong)track.FramesPerPacket*1000000000UL/(ulong)track.SampleRate));
            var properties=new List<byte[]>{Real(0xB5,track.SampleRate),Number(0x9F,(ulong)track.Channels)};
            if(track.BitDepth>0)properties.Add(Number(0x6264,(ulong)track.BitDepth));
            fields.Add(Group(0xE1,properties.ToArray()));
        }
        else fields.Add(Group(0xE0,Number(0xB0,(ulong)track.Width),Number(0xBA,(ulong)track.Height)));
        return Group(0xAE,fields.ToArray());
    }
    internal async Task Start(CancellationToken token)
    {
        if(started || tracks.Length is <1 or >4 || tracks.Select(track=>track.Number).Distinct().Count()!=tracks.Length)
            throw new InvalidOperationException(I18n.Diagnostic("Invalid live-Matroska session.", "6a55064d2d60"));
        started=true;
        byte[] header=Group(0x1A45DFA3,Number(0x4286,1),Number(0x42F7,1),Number(0x42F2,4),Number(0x42F3,8),
            Text(0x4282,"matroska"),Number(0x4287,4),Number(0x4285,2));
        byte[] info=Group(0x1549A966,Number(0x2AD7B1,1000000),Text(0x4D80,"MultiTunnelDL"),Text(0x5741,"MultiTunnelDL"));
        byte[] trackBytes=Group(0x1654AE6B,tracks.Select(Track).ToArray());
        await destination.WriteAsync(AirPlayHapCrypto.Join(header,Id(0x18538067),[0x01,0xff,0xff,0xff,0xff,0xff,0xff,0xff],
            info,trackBytes),token).ConfigureAwait(false);
    }
    internal async Task Packet(int track,long milliseconds,byte[] packet,bool keyFrame,CancellationToken token)
    {
        if(!started || !tracks.Any(value=>value.Number==track) || milliseconds<0 || packet.Length is <1 or >16*1024*1024)
            throw new IOException(I18n.Diagnostic("Invalid live Matroska data package.", "830f1ae29698"));
        if(clusterTime<0)clusterTime=milliseconds;
        if(milliseconds<clusterTime || milliseconds-clusterTime>100 || buffered+packet.Length>512*1024)
        {
            await Flush(token).ConfigureAwait(false);
            clusterTime=Math.Max(lastTime,milliseconds);
        }
        long relative=milliseconds-clusterTime;
        if(relative<short.MinValue || relative>short.MaxValue)throw new IOException(I18n.Diagnostic("Invalid Matroska timestamp.", "ba8f1a129e0d"));
        var block=new byte[4+packet.Length];block[0]=(byte)(0x80|track);
        BinaryPrimitives.WriteInt16BigEndian(block.AsSpan(1),(short)relative);
        block[3]=keyFrame?(byte)0x80:(byte)0;packet.CopyTo(block,4);
        blocks.Add(Element(0xA3,block));buffered+=block.Length;
        lastTime=Math.Max(lastTime,milliseconds);
        if(buffered>=512*1024)await Flush(token).ConfigureAwait(false);
    }
    internal async Task Flush(CancellationToken token)
    {
        if(blocks.Count==0){clusterTime=-1;return;}
        var children=new byte[blocks.Count+1][];children[0]=Number(0xE7,(ulong)clusterTime);
        blocks.CopyTo(children,1);
        await destination.WriteAsync(Group(0x1F43B675,children),token).ConfigureAwait(false);
        blocks.Clear();buffered=0;clusterTime=-1;
    }
}
