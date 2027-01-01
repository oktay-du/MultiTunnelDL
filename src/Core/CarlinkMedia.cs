using System.Buffers.Binary;
using System.Diagnostics;

namespace MultiTunnelDL.Core;

// The adapter sends PCM without a media timestamp. Map arrival and sample
// counts onto the same monotonic timeline as the source's video timestamps.
internal sealed class CarlinkAudioMixer
{
    private const int Rate=48000,BlockFrames=960,Stride=4;
    private sealed record Clock(long Next,int Rate);
    private readonly Dictionary<(int Source,uint Type,uint Format),Clock> clocks=[];
    private readonly SortedDictionary<long,int[]> blocks=[];
    private long nextBlock=-1;
    private bool ducked;
    internal int Dropped{get;private set;}
    internal void Begin(long now)
    {
        nextBlock=Math.Max(0,(now-100)/20);
        foreach(long old in blocks.Keys.Where(key=>key<nextBlock).ToArray())blocks.Remove(old);
    }
    internal static (int Rate,int Channels) Format(uint format)=>format switch
    {
        1 or 2=>(44100,2),3=>(8000,1),4=>(48000,2),5=>(16000,1),6=>(24000,1),7=>(16000,2),_=>default
    };
    internal void Add(byte[] body,long arrival,int source=0)
    {
        if(body.Length<13){Dropped++;return;}
        uint format=CarlinkWire.Number(body),type=CarlinkWire.Number(body.AsSpan(8));
        if(type is not (1 or 2))return; // Only audio sinks; microphone uplink is separate.
        var (rate,channels)=Format(format);
        if(body.Length==13)
        {
            byte command=body[12];
            if(command is 4 or 6 or 8 or 12 or 15)ducked=true;
            if(command is 5 or 7 or 9 or 13 or 16)ducked=false;
            if(command is 1 or 2 or 10 or 11)clocks.Remove((source,type,format));
            return;
        }
        if(body.Length==16)return; // gain ramp control, not PCM
        int payload=body.Length-12;
        if(rate==0||payload%(channels*2)!=0||payload>rate*channels*2){Dropped++;return;}
        float gain=BitConverter.Int32BitsToSingle(unchecked((int)CarlinkWire.Number(body.AsSpan(4))));
        if(!float.IsFinite(gain)||gain<0||gain>1)gain=1;
        if(type==1&&rate>=44100&&ducked)gain*=0.35f;
        int frames=payload/(channels*2),converted=(int)Math.Round(frames*(double)Rate/rate);
        if(converted<=0)return;
        long arrivalStart=Math.Max(0,arrival*48-converted);
        var key=(source,type,format);long start=arrivalStart;
        if(clocks.TryGetValue(key,out var clock)&&clock.Rate==rate&&Math.Abs(clock.Next-arrivalStart)<=Rate/5)
            start=clock.Next;
        clocks[key]=new(start+converted,rate);
        for(int i=0;i<converted;i++)
        {
            long absolute=start+i,block=absolute/BlockFrames;
            if(nextBlock>=0&&block<nextBlock)continue;
            if(!blocks.TryGetValue(block,out var accumulator))
            {
                if(blocks.Count>=80){blocks.Remove(blocks.First().Key);Dropped++;}
                blocks[block]=accumulator=new int[BlockFrames*2];
            }
            double input=i*(double)rate/Rate;int first=Math.Min(frames-1,(int)input),second=Math.Min(frames-1,first+1);
            float fraction=(float)(input-first);
            int offset=(int)(absolute%BlockFrames)*2;
            for(int channel=0;channel<2;channel++)
            {
                int sourceChannel=channels==1?0:channel;
                short a=BinaryPrimitives.ReadInt16LittleEndian(body.AsSpan(12+(first*channels+sourceChannel)*2));
                short b=BinaryPrimitives.ReadInt16LittleEndian(body.AsSpan(12+(second*channels+sourceChannel)*2));
                accumulator[offset+channel]+=(int)Math.Round((a+(b-a)*fraction)*gain);
            }
        }
    }
    internal IEnumerable<(long Time,byte[] Pcm)> Drain(long until)
    {
        if(nextBlock<0)yield break;
        long last=until/20-1;
        if(last-nextBlock>30)
        {
            nextBlock=last-10;Dropped++;
            foreach(long old in blocks.Keys.Where(key=>key<nextBlock).ToArray())blocks.Remove(old);
        }
        while(nextBlock<=last)
        {
            byte[] pcm=new byte[BlockFrames*Stride];
            if(blocks.Remove(nextBlock,out var value))
                for(int i=0;i<value.Length;i++)
                    BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(i*2),(short)Math.Clamp(value[i],short.MinValue,short.MaxValue));
            yield return(nextBlock*20,pcm);nextBlock++;
        }
    }
}

internal sealed class CarlinkMedia(BroadcastSink sink)
{
    private sealed record Packet(int Track,long Time,byte[] Bytes,bool KeyFrame);
    private readonly long origin=Stopwatch.GetTimestamp();
    private readonly CarlinkAudioMixer mixer=new();
    private readonly PriorityQueue<Packet,(long Time,long Ordinal)> pending=new();
    private long sequence,buffered,lastVideo=-1,lastFlush=-1,firstArrival,muxBase;
    private uint firstPts,lastPts;
    private bool videoClock;
    private byte[]? sps,pps;
    private AirPlayAvcConfig? config;
    private LiveMatroska? mux;
    private long frames,audioPackets,bytes,gaps;
    internal long Frames=>frames;
    internal long AudioPackets=>audioPackets;
    internal long Bytes=>bytes;
    internal long Gaps=>gaps+mixer.Dropped;
    internal int Width=>config?.Width??0;
    internal int Height=>config?.Height??0;
    internal bool Ready=>mux!=null;
    internal long Now=>(long)Stopwatch.GetElapsedTime(origin).TotalMilliseconds;
    private void Gap(){gaps++;sink.AddPacketGaps(1);}
    private void Queue(Packet packet)
    {
        if(buffered+packet.Bytes.Length>16*1024*1024||pending.Count>=512){Gap();return;}
        pending.Enqueue(packet,(packet.Time,sequence++));buffered+=packet.Bytes.Length;
    }
    private long VideoTime(uint pts,long arrival)
    {
        if(!videoClock){videoClock=true;firstPts=lastPts=pts;firstArrival=arrival;return arrival;}
        long elapsed=unchecked((int)(pts-firstPts)),step=unchecked((int)(pts-lastPts));
        long time=firstArrival+elapsed;
        if(step<0||step>2000||Math.Abs(time-arrival)>300||step==0&&arrival-lastVideo>60)
        {firstPts=pts;firstArrival=arrival;time=arrival;}
        lastPts=pts;return Math.Max(lastVideo,time);
    }
    internal async Task Video(byte[] body,CancellationToken token)
    {
        if(body.Length<24){Gap();return;}
        uint width=CarlinkWire.Number(body),height=CarlinkWire.Number(body.AsSpan(4)),pts=CarlinkWire.Number(body.AsSpan(12));
        if(width is <1 or >4096||height is <1 or >2160){Gap();return;}
        byte[][] nals;
        try{nals=H264AccessUnits.AnnexB(body[20..]);}
        catch(IOException){Gap();return;}
        foreach(var nal in nals)
        {
            if((nal[0]&31)==7)sps=nal;
            if((nal[0]&31)==8)pps=nal;
        }
        bool key=nals.Any(nal=>(nal[0]&31)==5);
        if(sps!=null&&pps!=null&&(config==null||!config.ParameterSets[0].AsSpan().SequenceEqual(sps)||!config.ParameterSets[1].AsSpan().SequenceEqual(pps)))
        {
            var next=H264AccessUnits.Config(sps,pps);
            if(next.Width>4096||next.Height>2160)throw new IOException(I18n.Diagnostic("Carlinkit image format exceeds the agreed decoder limit.", "4efe7ec32e74"));
            config=next;
        }
        if(config==null||mux==null&&!key)return;
        if(!nals.Any(nal=>(nal[0]&31) is >=1 and <=5))return;
        long arrival=Now,time=VideoTime(pts,arrival);lastVideo=time;
        if(key&&!nals.Any(nal=>(nal[0]&31)==7))nals=[..config.ParameterSets,..nals];
        byte[] avcc=H264AccessUnits.Avcc(nals);
        bool starting=mux==null;
        if(starting)
        {
            mux=new LiveMatroska(sink.Video,[new(1,"V_MPEG4/ISO/AVC",Private:config.Avcc,Width:config.Width,Height:config.Height),
                new(2,"A_PCM/INT/LIT",48000,2,16,960)]);
            await mux.Start(token).ConfigureAwait(false);
            muxBase=Math.Max(0,time-100);
            mixer.Begin(time);
        }
        Queue(new(1,time,avcc,key));frames++;bytes+=body.Length;
        if(starting){await Drain(Math.Max(0,arrival-100),true,token).ConfigureAwait(false);sink.Ready(false);}
    }
    internal void Audio(byte[] data)
    {
        mixer.Add(data,Now);
        if(data.Length>16){audioPackets++;bytes+=data.Length;}
    }
    internal async Task Drain(long now,bool force,CancellationToken token)
    {
        if(mux==null)return;
        long due=force?now:Math.Max(0,now-100);
        foreach(var (time,pcm) in mixer.Drain(due))Queue(new(2,time,pcm,true));
        while(pending.TryPeek(out var packet,out _)&&(force||packet.Time<=due))
        {
            pending.Dequeue();buffered-=packet.Bytes.Length;
            await mux.Packet(packet.Track,Math.Max(0,packet.Time-muxBase),packet.Bytes,packet.KeyFrame,token).ConfigureAwait(false);
        }
        if(force||lastFlush<0||now-lastFlush>=60){await mux.Flush(token).ConfigureAwait(false);lastFlush=now;}
    }
}
