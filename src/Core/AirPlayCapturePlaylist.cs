using System.Globalization;
using System.Text;

namespace MultiTunnelDL.Core;

// The local encoder produces a single program with fixed video/PMT PIDs
// and regular IDR pictures. Preserve its media clock and packet framing;
// each retained HLS segment starts with tables and a random access picture.
internal sealed class AirPlayCapturePlaylist:IDisposable
{
    private const int PacketSize=188,VideoPid=256,PmtPid=4096,MaxSegment=8*1024*1024,MaxBuffered=48*1024*1024;
    internal sealed record Segment(long Number,double Seconds,byte[] Data);
    private readonly object gate=new();
    private readonly Queue<Segment> segments=new();
    private readonly MemoryStream building=new();
    private readonly int[] continuity=Enumerable.Repeat(-1,8192).ToArray();
    private readonly TaskCompletionSource ready=new(TaskCreationOptions.RunContinuationsAsynchronously);
    private byte[]? pat,pmt;
    private long firstPts=-1,next;
    private int buffered;
    private bool complete;
    internal Task Ready=>ready.Task;
    internal long Count{get{lock(gate)return next;}}
    internal double BufferedSeconds{get{lock(gate)return segments.Sum(item=>item.Seconds);}}

    internal void Push(byte[] packet)
    {
        if(packet.Length!=PacketSize||packet[0]!=0x47||(packet[1]&0x80)!=0||(packet[3]&0xc0)!=0)
            throw new IOException(I18n.Diagnostic("The screen encoder delivers damaged transport packages.", "008a5cf2e20f"));
        int pid=((packet[1]&31)<<8)|packet[2],mode=(packet[3]>>4)&3;
        if(mode==0)throw new IOException(I18n.Diagnostic("Invalid MPEG-TS package.", "21039b70349f"));
        bool start=(packet[1]&0x40)!=0,random=false;
        int offset=4;
        if(mode is 2 or 3)
        {
            int length=packet[4];offset=5+length;
            if(offset>PacketSize)throw new IOException(I18n.Diagnostic("Invalid MPEG-TS adjustment range.", "bee037a7f1c4"));
            random=length>0&&(packet[5]&0x40)!=0;
        }
        if(mode==2)offset=PacketSize;
        if(start&&offset<PacketSize&&(pid is 0 or PmtPid)&&CompleteTable(packet.AsSpan(offset),pid==0?0:2))
        {
            if(pid==0)pat=packet.ToArray();else pmt=packet.ToArray();
        }
        if(start&&random&&pid==VideoPid&&Presentation(packet.AsSpan(offset)) is long pts)
        {
            if(firstPts<0||TransportStreamSignal.UnwrapPts(pts,firstPts)>=90000)
            {
                if(pat==null||pmt==null)throw new IOException(I18n.Diagnostic("Program assignment of the screen encoder is missing.", "2ff9461665de"));
                if(firstPts>=0)
                {
                    double seconds=TransportStreamSignal.UnwrapPts(pts,firstPts)/90000d;
                    if(seconds is <1 or >4)throw new IOException(I18n.Diagnostic("The screen encoder does not provide regular HLS key images.", "48b80b83e5f1"));
                    Publish(seconds);
                }
                firstPts=pts;
                WritePacket(pat.ToArray());WritePacket(pmt.ToArray());
            }
        }
        if(firstPts>=0)
        {
            if(building.Length>MaxSegment-PacketSize)throw new IOException(I18n.Diagnostic("The running HLS segment exceeds the media buffer.", "3080e3ed00d8"));
            WritePacket(packet);
        }
    }
    private static bool CompleteTable(ReadOnlySpan<byte> payload,int tableId)
    {
        if(payload.Length<4||payload[0]>payload.Length-4)return false;
        var section=payload[(1+payload[0])..];
        int length=((section[1]&15)<<8)|section[2];
        return section[0]==tableId&&length>=9&&length+3<=section.Length;
    }
    private static long? Presentation(ReadOnlySpan<byte> bytes)
    {
        if(bytes.Length<14||!bytes[..3].SequenceEqual(new byte[]{0,0,1})||bytes[3] is <0xe0 or >0xef||
            (bytes[6]&0xc0)!=0x80||(bytes[7]&0x80)==0||bytes[8]<5)return null;
        var pts=bytes.Slice(9,5);
        if(pts[0]>>4 is not (2 or 3)||(pts[0]&1)==0||(pts[2]&1)==0||(pts[4]&1)==0)return null;
        return ((long)(pts[0]&14)<<29)|((long)pts[1]<<22)|((long)(pts[2]&254)<<14)|((long)pts[3]<<7)|(uint)(pts[4]>>1);
    }
    private void WritePacket(byte[] packet)
    {
        int pid=((packet[1]&31)<<8)|packet[2],mode=(packet[3]>>4)&3;
        int count=continuity[pid];
        if(mode is 1 or 3)count=(count+1)&15;
        else if(count<0)count=0;
        continuity[pid]=count;
        // The inserted tables must remain continuous with the preceding
        // segment and the encoder's later periodic tables.
        packet[3]=(byte)((packet[3]&0xf0)|count);building.Write(packet);
    }
    private void Publish(double seconds)
    {
        byte[] data=building.ToArray();building.SetLength(0);
        if(data.Length<3*PacketSize)throw new IOException(I18n.Diagnostic("Empty HLS segment.", "e48e9853fab5"));
        lock(gate)
        {
            if(complete)return;
            segments.Enqueue(new(next++,seconds,data));buffered+=data.Length;
            while(segments.Count>8||buffered>MaxBuffered)
                buffered-=segments.Dequeue().Data.Length;
            if(segments.Count>=3)ready.TrySetResult();
        }
    }
    internal byte[] Manifest()
    {
        lock(gate)
        {
            if(segments.Count==0)return [];
            var text=new StringBuilder("#EXTM3U\n#EXT-X-VERSION:3\n#EXT-X-TARGETDURATION:4\n#EXT-X-INDEPENDENT-SEGMENTS\n");
            text.Append("#EXT-X-MEDIA-SEQUENCE:").Append(segments.Peek().Number.ToString(CultureInfo.InvariantCulture)).Append('\n');
            foreach(var segment in segments)
                text.Append("#EXTINF:").Append(segment.Seconds.ToString("0.000000",CultureInfo.InvariantCulture)).Append(",\nseg-")
                    .Append(segment.Number.ToString(CultureInfo.InvariantCulture)).Append(".ts\n");
            if(complete)text.Append("#EXT-X-ENDLIST\n");
            return Encoding.ASCII.GetBytes(text.ToString());
        }
    }
    internal Segment? Find(long id){lock(gate)return segments.FirstOrDefault(item=>item.Number==id);}
    internal void Complete()
    {
        lock(gate)
        {
            complete=true;
            ready.TrySetException(new IOException(I18n.Diagnostic("The screen encoder was terminated before live sharing.", "7d1bdf599b78")));
        }
    }
    public void Dispose(){Complete();building.Dispose();}
}
