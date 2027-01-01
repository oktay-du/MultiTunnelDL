using System.Diagnostics;

namespace MultiTunnelDL.Core;

internal sealed class AndroidAutoMedia(BroadcastSink sink,bool playAudio)
{
    private sealed record Packet(int Track,long Time,byte[] Data,bool Key);
    private readonly long origin=Stopwatch.GetTimestamp();
    private readonly CarlinkAudioMixer mixer=new();
    private readonly PriorityQueue<Packet,(long Time,long Sequence)> queue=new();
    private readonly Dictionary<byte,long> lastTimes=[];
    private AirPlayAvcConfig? config;
    private byte[]? sps,pps;
    private LiveMatroska? mux;
    private ulong? clockOrigin;
    private long localOrigin,lastFlush=-1,muxOrigin,ordinal,buffered,gaps,frames,audioPackets,bytes;
    internal bool Ready=>mux!=null;
    internal int Width=>config?.Width??0;
    internal int Height=>config?.Height??0;
    internal long Frames=>frames;
    internal long AudioPackets=>audioPackets;
    internal long Bytes=>bytes;
    internal long Gaps=>gaps+mixer.Dropped;
    internal long Now=>(long)Stopwatch.GetElapsedTime(origin).TotalMilliseconds;
    private void Gap(){gaps++;sink.AddPacketGaps(1);}
    private long Timestamp(byte channel,ulong? stamp,long arrival)
    {
        long time=arrival;
        if(stamp is >0)
        {
            if(clockOrigin==null){clockOrigin=stamp;localOrigin=arrival;}
            double delta=stamp.Value>=clockOrigin.Value?(stamp.Value-clockOrigin.Value)/1000d:-(double)(clockOrigin.Value-stamp.Value)/1000d;
            if(Math.Abs(delta)<int.MaxValue)
            {
                long mapped=localOrigin+(long)delta;
                if(Math.Abs(mapped-arrival)<=2000)time=Math.Max(0,mapped);else Gap();
            }
            else Gap();
        }
        time=Math.Max(time,lastTimes.GetValueOrDefault(channel));lastTimes[channel]=time;return time;
    }
    private void Enqueue(Packet packet)
    {
        if(buffered+packet.Data.Length>16*1024*1024||queue.Count>=512){Gap();return;}
        queue.Enqueue(packet,(packet.Time,ordinal++));buffered+=packet.Data.Length;
    }
    internal async Task Video(byte[] data,ulong? stamp,CancellationToken token)
    {
        if(data.Length is <4 or >8*1024*1024){Gap();return;}
        byte[][] nals;
        try{nals=H264AccessUnits.AnnexB(data);}
        catch(IOException){Gap();return;}
        foreach(var nal in nals)
        {
            int type=nal[0]&31;
            if(type==7)sps=nal;
            if(type==8)pps=nal;
        }
        if(sps!=null&&pps!=null&&(config==null||!config.ParameterSets[0].AsSpan().SequenceEqual(sps)||!config.ParameterSets[1].AsSpan().SequenceEqual(pps)))
        {
            var next=H264AccessUnits.Config(sps,pps);
            if(next.Width>1920||next.Height>1080)throw new IOException(I18n.Diagnostic("Android Auto image format exceeds the offered decoder limit.", "70eaa2b4e527"));
            if(mux!=null&&(config!.Width!=next.Width||config.Height!=next.Height))
                throw new IOException(I18n.Diagnostic("Android Auto changed the current resolution. Reopen session.", "da5098012878"));
            config=next;
        }
        bool key=nals.Any(nal=>(nal[0]&31)==5);
        if(config==null||mux==null&&!key||!nals.Any(nal=>(nal[0]&31) is >=1 and <=5))return;
        if(key&&!nals.Any(nal=>(nal[0]&31)==7))nals=[..config.ParameterSets,..nals];
        long time=Timestamp(3,stamp,Now);bool starting=mux==null;
        if(starting)
        {
            var video=new LiveMatroskaTrack(1,"V_MPEG4/ISO/AVC",Private:config.Avcc,Width:config.Width,Height:config.Height);
            mux=new LiveMatroska(sink.Video,playAudio?[video,new(2,"A_PCM/INT/LIT",48000,2,16,960)]:[video]);
            await mux.Start(token).ConfigureAwait(false);muxOrigin=Math.Max(0,time-100);mixer.Begin(time);
        }
        Enqueue(new(1,time,H264AccessUnits.Avcc(nals),key));frames++;bytes+=data.Length;
        if(starting){await Drain(Math.Max(0,Now-100),true,token).ConfigureAwait(false);sink.Ready(false);}
    }
    internal void Audio(byte channel,byte[] pcm,ulong? stamp,bool duck)
    {
        audioPackets++;bytes+=pcm.Length;
        if(!playAudio)return;
        int rate=channel==4?48000:16000,channels=channel==4?2:1;
        if(pcm.Length==0||pcm.Length>rate*channels*2||pcm.Length%(channels*2)!=0){Gap();return;}
        uint format=channel==4?4u:5u,type=channel==4?1u:2u;
        uint gain=unchecked((uint)BitConverter.SingleToInt32Bits(channel==4&&duck?0.3f:1f));
        long duration=pcm.Length*1000L/(rate*channels*2);
        long end=stamp.HasValue?Timestamp(channel,stamp,Now)+duration:Now;
        mixer.Add([..CarlinkWire.Words(format,gain,type),..pcm],end,channel);
    }
    internal async Task Drain(long now,bool force,CancellationToken token)
    {
        if(mux==null)return;
        long due=force?now:Math.Max(0,now-100);
        if(playAudio)foreach(var (time,pcm) in mixer.Drain(due))Enqueue(new(2,time,pcm,true));
        while(queue.TryPeek(out var packet,out _)&&(force||packet.Time<=due))
        {
            queue.Dequeue();buffered-=packet.Data.Length;
            await mux.Packet(packet.Track,Math.Max(0,packet.Time-muxOrigin),packet.Data,packet.Key,token).ConfigureAwait(false);
        }
        if(force||lastFlush<0||now-lastFlush>=60){await mux.Flush(token).ConfigureAwait(false);lastFlush=now;}
    }
}
