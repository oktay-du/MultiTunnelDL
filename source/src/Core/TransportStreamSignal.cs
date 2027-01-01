namespace MultiTunnelDL.Core;

// Inspect only complete transport packets from the supplied, bounded sample.
// Rate is derived from PCR clock movement, never from HTTP transfer speed.
internal static partial class TransportStreamSignal
{
    internal sealed record Measurement(int Height,long Rate,TvTransportProgramme[]? Programmes=null,int? SelectedProgramme=null);
    private const int PacketSize=188;
    private const long ClockWrap=(1L<<33)*300;
    internal const long PtsWrap=1L<<33;

    // Presentation timestamps, rather than PCR or wall-clock download time,
    // establish the WebVTT timestamp-map origin of the accepted media.
    internal static long? FirstPresentationTicks(ReadOnlySpan<byte> sample,int? programme=null)
    {
        if(FindLayout(sample) is not {} layout)return null;
        var programs=ReadProgrammes(sample,layout);
        var selected=programme.HasValue?programs.SingleOrDefault(item=>item.Number==programme.Value):
            programs.Length==1?programs[0]:null;
        if(selected==null)return null;
        var tracks=selected.Tracks.Where(track=>track.Kind is "audio" or "video")
            .Select(track=>track.Pid).ToHashSet();
        var stamps=new Dictionary<int,long>();
        for(int offset=layout.First;offset+PacketSize<=sample.Length;offset+=layout.Stride)
        {
            var packet=sample.Slice(offset,PacketSize);
            if(packet[0]!=0x47)continue;
            if((packet[1]&0xc0)!=0x40 || (packet[3]&0xc0)!=0)continue;
            int mode=(packet[3]>>4)&3;
            if(mode is not (1 or 3))continue;
            int payload=mode==3?5+packet[4]:4;
            if(payload>=PacketSize)continue;
            var bytes=packet[payload..];
            int pid=Pid(packet);
            if(!tracks.Contains(pid) || bytes.Length<14 ||
                !bytes[..3].SequenceEqual(new byte[]{0,0,1}) || (bytes[6]&0xc0)!=0x80 ||
                (bytes[7]&0x80)==0 || bytes[8]<5)continue;
            var pts=bytes.Slice(9,5);
            int prefix=pts[0]>>4;
            if(prefix is not (2 or 3) || (pts[0]&1)==0 || (pts[2]&1)==0 || (pts[4]&1)==0)continue;
            long ticks=((long)(pts[0]&14)<<29)|((long)pts[1]<<22)|((long)(pts[2]&254)<<14)|
                ((long)pts[3]<<7)|(uint)(pts[4]>>1);
            if(!stamps.TryGetValue(pid,out long previous))stamps[pid]=ticks;
            else if(UnwrapPts(ticks,previous) is <0 and >= -900000)stamps[pid]=ticks;
        }
        if(stamps.Count==0)return null;
        long basis=stamps.Values.First(),earliest=basis;
        foreach(long value in stamps.Values)
        {
            long delta=UnwrapPts(value,basis);
            // A damaged or unrelated PID cannot move the playback origin.
            if(Math.Abs(delta)<=900000)earliest=Math.Min(earliest,basis+delta);
        }
        return (earliest+PtsWrap)%PtsWrap;
    }
    internal static long UnwrapPts(long value,long reference)
    {
        long delta=(value-reference)%PtsWrap;
        if(delta>PtsWrap/2)delta-=PtsWrap;
        if(delta< -PtsWrap/2)delta+=PtsWrap;
        return delta;
    }
    internal static Measurement Inspect(ReadOnlySpan<byte> sample,int? programme=null)
    {
        if(FindLayout(sample) is not {} layout)return new(0,0);
        var programs=ReadProgrammes(sample,layout);
        var selected=programme.HasValue?programs.SingleOrDefault(item=>item.Number==programme.Value):
            programs.FirstOrDefault(item=>!item.ConditionalAccess&&item.Tracks.Any(track=>track.Kind=="video"&&!track.ConditionalAccess))??
            programs.FirstOrDefault(item=>!item.ConditionalAccess&&item.Tracks.Any(track=>track.Kind=="audio"&&!track.ConditionalAccess));
        var video=selected?.Tracks.FirstOrDefault(track=>track.Kind=="video"&&!track.ConditionalAccess);
        int videoPid=video?.Pid??-1,videoType=video?.StreamType??0,videoContinuity=-1,observedHeight=0;
        var clocks=new Dictionary<int,(int Offset,long Value)>();
        using var coded=new MemoryStream(64*1024);
        long rate=0,bestSpan=0;
        for(int offset=layout.First;offset+PacketSize<=sample.Length;offset+=layout.Stride)
        {
            var packet=sample.Slice(offset,PacketSize);
            if(packet[0]!=0x47)continue;
            if((packet[1]&0x80)!=0 || (packet[3]&0xc0)!=0)continue;
            int pid=Pid(packet);
            int mode=(packet[3]>>4)&3;
            if(mode==0 || pid==0x1fff)continue;
            int payload=4;
            if(mode is 2 or 3)
            {
                int adaptation=packet[4];
                if(adaptation>183)continue;
                payload+=1+adaptation;
                if(adaptation>0 && (packet[5]&0x80)!=0)
                {
                    clocks.Remove(pid);
                    if(pid==videoPid)
                    {
                        if(observedHeight==0)observedHeight=VideoHeight(coded.GetBuffer().AsSpan(0,(int)coded.Length),videoType);
                        coded.SetLength(0);coded.Position=0;videoContinuity=-1;
                    }
                }
                if(adaptation>=7 && (packet[5]&0x10)!=0&&
                    (selected==null||selected.ClockPid==0x1fff||pid==selected.ClockPid))
                {
                    long basis=((long)packet[6]<<25)|((long)packet[7]<<17)|((long)packet[8]<<9)|
                        ((long)packet[9]<<1)|((long)packet[10]>>7);
                    int extension=((packet[10]&1)<<8)|packet[11];
                    if(extension<300)
                    {
                        long clock=basis*300+extension;
                        if(!clocks.TryGetValue(pid,out var origin))clocks[pid]=(offset,clock);
                        else
                        {
                            long delta=(clock-origin.Value+ClockWrap)%ClockWrap;
                            if(delta>=270000 && delta<=270000000 && offset>origin.Offset && delta>bestSpan)
                            {
                                long candidate=(long)(((offset-origin.Offset)/layout.Stride)*PacketSize*8d*27000000/delta);
                                if(candidate is >=8000 and <=200000000){rate=candidate;bestSpan=delta;}
                            }
                        }
                    }
                }
            }
            if(mode==2 || payload>=PacketSize)continue;
            var bytes=packet[payload..];
            bool start=(packet[1]&0x40)!=0;
            if(pid==videoPid&&observedHeight==0)
            {
                int continuity=packet[3]&15;
                if(videoContinuity==continuity)continue;
                if(videoContinuity>=0&&continuity!=((videoContinuity+1)&15))
                {
                    observedHeight=VideoHeight(coded.GetBuffer().AsSpan(0,(int)coded.Length),videoType);
                    coded.SetLength(0);coded.Position=0;
                }
                videoContinuity=continuity;
                if(observedHeight>0||coded.Length>=64*1024)continue;
                if(start)
                {
                    if(bytes.Length<9 || !bytes[..3].SequenceEqual(new byte[]{0,0,1}) ||
                        bytes[3] is <0xe0 or >0xef || 9+bytes[8]>bytes.Length)continue;
                    bytes=bytes[(9+bytes[8])..];
                }
                coded.Write(bytes[..Math.Min(bytes.Length,64*1024-(int)coded.Length)]);
            }
        }
        if(observedHeight==0)observedHeight=VideoHeight(coded.GetBuffer().AsSpan(0,(int)coded.Length),videoType);
        return new(observedHeight,rate,programs,selected?.Number);
    }
    private static int VideoHeight(ReadOnlySpan<byte> bytes,int type)
    {
        for(int index=0;index+8<bytes.Length;index++)
        {
            if(bytes[index]!=0 || bytes[index+1]!=0 || bytes[index+2]!=1)continue;
            var data=bytes[(index+3)..];
            if(type is 1 or 2 && data[0]==0xb3)
            {
                int width=(data[1]<<4)|(data[2]>>4);
                int height=((data[2]&15)<<8)|data[3];
                if(ValidSize(width,height) && (data[4]&15) is >=1 and <=8)return height;
            }
            else if(type==0x1b && (data[0]&31)==7 || type==0x24 && ((data[0]>>1)&63)==33)
            {
                int end=3;
                while(end+2<data.Length && end<4096 && !(data[end]==0 && data[end+1]==0 && data[end+2]==1))end++;
                if(end<5 || end>=4096)continue;
                int header=type==0x1b?1:2;
                byte[] rbsp=new byte[end-header];
                int used=0,zeros=0;
                foreach(byte value in data[header..end])
                {
                    if(zeros>=2 && value==3){zeros=0;continue;}
                    rbsp[used++]=value;zeros=value==0?zeros+1:0;
                }
                try
                {
                    var bits=new Bits(rbsp.AsSpan(0,used));
                    int height=type==0x1b?AvcHeight(ref bits):HevcHeight(ref bits);
                    if(height>0)return height;
                }
                catch(FormatException){}
            }
        }
        return 0;
    }
    private static bool ValidSize(long width,long height)=>width is >=128 and <=8192 && height is >=128 and <=4320;
    private static int AvcHeight(ref Bits bits)
    {
        int profile=bits.Read(8);bits.Skip(16);bits.Unsigned();
        int chroma=1;
        if(profile is 44 or 83 or 86 or 100 or 110 or 118 or 122 or 128 or 134 or 135 or 138 or 139 or 244)
        {
            chroma=bits.Unsigned();
            if(chroma>3)throw new FormatException();
            int scalingLists=chroma==3?12:8;
            if(chroma==3 && bits.Read(1)==1)chroma=0;
            bits.Unsigned();bits.Unsigned();bits.Skip(1);
            if(bits.Read(1)==1)
                for(int list=0;list<scalingLists;list++)
                    if(bits.Read(1)==1)
                    {
                        int next=8,last=8;
                        for(int n=0;n<(list<6?16:64);n++)
                        {
                            if(next!=0)next=(int)(((long)last+bits.Signed())&255);
                            if(next!=0)last=next;
                        }
                    }
        }
        bits.Unsigned();
        int order=bits.Unsigned();
        if(order==0)bits.Unsigned();
        else if(order==1)
        {
            bits.Skip(1);bits.Signed();bits.Signed();
            int count=bits.Unsigned();
            if(count>256)throw new FormatException();
            for(int i=0;i<count;i++)bits.Signed();
        }
        else if(order!=2)throw new FormatException();
        bits.Unsigned();bits.Skip(1);
        long width=((long)bits.Unsigned()+1)*16;
        long height=((long)bits.Unsigned()+1)*16;
        bool frame=bits.Read(1)==1;
        if(!frame){height*=2;bits.Skip(1);}
        bits.Skip(1);
        if(bits.Read(1)==1)
        {
            int x=chroma is 1 or 2?2:1;
            int y=(chroma==1?2:1)*(frame?1:2);
            width-=((long)bits.Unsigned()+bits.Unsigned())*x;
            height-=((long)bits.Unsigned()+bits.Unsigned())*y;
        }
        return ValidSize(width,height)?(int)height:0;
    }
    private static int HevcHeight(ref Bits bits)
    {
        bits.Skip(4);
        int layers=bits.Read(3);
        if(layers>6)throw new FormatException();
        bits.Skip(1+96);
        int[] profiles=new int[layers],levels=new int[layers];
        for(int i=0;i<layers;i++){profiles[i]=bits.Read(1);levels[i]=bits.Read(1);}
        if(layers>0)bits.Skip((8-layers)*2);
        for(int i=0;i<layers;i++){if(profiles[i]!=0)bits.Skip(88);if(levels[i]!=0)bits.Skip(8);}
        bits.Unsigned();
        int chroma=bits.Unsigned();
        if(chroma>3)throw new FormatException();
        if(chroma==3 && bits.Read(1)==1)chroma=0;
        long width=bits.Unsigned(),height=bits.Unsigned();
        if(bits.Read(1)==1)
        {
            width-=((long)bits.Unsigned()+bits.Unsigned())*(chroma is 1 or 2?2:1);
            height-=((long)bits.Unsigned()+bits.Unsigned())*(chroma==1?2:1);
        }
        return ValidSize(width,height)?(int)height:0;
    }
    private ref struct Bits
    {
        private readonly ReadOnlySpan<byte> bytes;
        private int position;
        internal Bits(ReadOnlySpan<byte> bytes){this.bytes=bytes;position=0;}
        internal int Read(int count)
        {
            if(count<0 || count>31 || position>bytes.Length*8-count)throw new FormatException();
            int value=0;
            for(int i=0;i<count;i++,position++)value=(value<<1)|((bytes[position/8]>>(7-position%8))&1);
            return value;
        }
        internal void Skip(int count)
        {
            if(count<0 || position>bytes.Length*8-count)throw new FormatException();
            position+=count;
        }
        internal int Unsigned()
        {
            int zeros=0;
            while(Read(1)==0)
                if(++zeros>30)throw new FormatException();
            return (1<<zeros)-1+Read(zeros);
        }
        internal int Signed()
        {
            int code=Unsigned();
            return (code&1)==0?-code/2:(code+1)/2;
        }
    }
}
