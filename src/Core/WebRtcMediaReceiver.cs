using System.Buffers.Binary;
using System.Diagnostics;

namespace MultiTunnelDL.Core;

public sealed record WebRtcMediaTelemetry(long VideoFrames=0,long AudioPackets=0,long Bytes=0,long Gaps=0,int Width=0,int Height=0,
    string Synchronization="waiting");

internal sealed class WebRtcMediaReceiver
{
    private sealed record Packet(WebRtcMediaNative.Frame Frame,byte[] Data,bool Key);
    private sealed record Anchor(uint Rtp,ulong Ntp);
    private sealed record Timed(Packet Packet,long Milliseconds);
    private readonly WebRtcMediaNative native;
    private readonly BroadcastSink sink;
    private readonly bool video,audio;
    private readonly Action<WebRtcMediaTelemetry> report;
    private readonly Dictionary<string,Anchor> anchors=new(StringComparer.Ordinal);
    private readonly Dictionary<string,(uint Rtp,long Arrival)> arrivalOrigins=new(StringComparer.Ordinal);
    private readonly Dictionary<string,long> latest=new(StringComparer.Ordinal);
    private readonly List<Packet> startup=[];
    private readonly PriorityQueue<Timed,(long Time,long Order)> queue=new();
    private AirPlayAvcConfig? config;
    private byte[]? sps,pps;
    private LiveMatroska? mux;
    private ulong ntpOrigin;
    private long arrivalOrigin,order,lastKeyRequest,firstArrival,lastGap;
    private int startupBytes,queuedBytes;
    private long videoFrames,audioPackets,bytes,localGaps;
    private bool startupKey,anchored;
    internal WebRtcMediaReceiver(WebRtcMediaNative native,BroadcastSink sink,bool video,bool audio,Action<WebRtcMediaTelemetry> report)
    {this.native=native;this.sink=sink;this.video=video;this.audio=audio;this.report=report;}
    private static long Milliseconds(ulong value,ulong origin)=>(long)(((Int128)unchecked((long)(value-origin))*1000)/(1L<<32));
    private static int Clock(string kind)=>kind=="video"?90000:48000;
    private static ulong Time(Anchor anchor,uint rtp,string kind)=>
        unchecked(anchor.Ntp+(ulong)(long)((Int128)unchecked((int)(rtp-anchor.Rtp))*(1L<<32)/Clock(kind)));
    private void Gap()
    {localGaps++;sink.AddPacketGaps(1);}
    private void ObserveAnchor(WebRtcMediaNative.Frame frame)
    {
        if(frame.NtpAnchor==0||frame.RtpAnchor>uint.MaxValue)return;
        var next=new Anchor((uint)frame.RtpAnchor,frame.NtpAnchor);
        if(anchors.TryGetValue(frame.Kind,out var previous)&&previous!=next)
        {
            int rtp=unchecked((int)(next.Rtp-previous.Rtp));
            long predicted=(long)rtp*1000/Clock(frame.Kind),observed=Milliseconds(next.Ntp,previous.Ntp);
            if(rtp<0||Math.Abs(predicted-observed)>500)return;
        }
        anchors[frame.Kind]=next;
    }
    private Packet? Video(WebRtcMediaNative.Frame frame)
    {
        byte[][] nals=H264AccessUnits.AnnexB(frame.Data);
        bool picture=false,key=false,changed=false;
        foreach(var nal in nals)
        {
            int type=nal[0]&31;
            if(type==7&&(sps==null||!sps.AsSpan().SequenceEqual(nal))){sps=nal;changed=true;}
            if(type==8&&(pps==null||!pps.AsSpan().SequenceEqual(nal))){pps=nal;changed=true;}
            if(type is >=1 and <=5){picture=true;key|=type==5;}
        }
        if((config==null||changed)&&sps!=null&&pps!=null)config=H264AccessUnits.Config(sps,pps);
        if(!picture||config==null||!startupKey&&!key)return null;
        if(key)startupKey=true;
        byte[] data=H264AccessUnits.Avcc(nals);
        if(key)data=config.Prepend(data);
        return new(frame,data,key);
    }
    private static LiveMatroskaTrack Opus(int track)
    {
        byte[] header=new byte[19];"OpusHead"u8.CopyTo(header);header[8]=1;header[9]=2;
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(12),48000);
        return new(track,"A_OPUS",48000,2,16,Private:header,SeekPreRollNs:80000000);
    }
    private bool EnoughTiming=>!video||!audio||anchors.ContainsKey("video")&&anchors.ContainsKey("audio");
    private async Task Start(CancellationToken token)
    {
        if(mux!=null||startup.Count==0||video&&(!startupKey||config==null))return;
        if(!EnoughTiming&&Stopwatch.GetElapsedTime(firstArrival)<TimeSpan.FromSeconds(4))return;
        Packet first=video?startup.First(value=>value.Frame.Kind=="video"&&value.Key):startup.First(value=>value.Frame.Kind=="audio");
        anchored=video&&audio&&EnoughTiming;
        if(anchored)ntpOrigin=Time(anchors[first.Frame.Kind],first.Frame.Rtp,first.Frame.Kind);
        arrivalOrigin=first.Frame.Arrival;
        foreach(var item in startup)
            arrivalOrigins.TryAdd(item.Frame.Kind,(item.Frame.Rtp,item.Frame.Arrival));
        var tracks=new List<LiveMatroskaTrack>();if(video)tracks.Add(config!.Track());
        if(audio)tracks.Add(Opus(video?2:1));
        mux=new(sink.Video,tracks.ToArray());await mux.Start(token).ConfigureAwait(false);sink.Ready(false);
        foreach(var item in startup)Enqueue(item);
        startup.Clear();startupBytes=0;
        await Drain(true,token).ConfigureAwait(false);
    }
    private long Presentation(Packet packet)
    {
        var frame=packet.Frame;
        if(anchored&&anchors.TryGetValue(frame.Kind,out var anchor))
            return Milliseconds(Time(anchor,frame.Rtp,frame.Kind),ntpOrigin);
        if(!arrivalOrigins.TryGetValue(frame.Kind,out var origin))
        {
            origin=(frame.Rtp,frame.Arrival);arrivalOrigins[frame.Kind]=origin;
        }
        long baseTime=(long)((Int128)(origin.Arrival-arrivalOrigin)*1000/Stopwatch.Frequency);
        return baseTime+(long)unchecked((int)(frame.Rtp-origin.Rtp))*1000/Clock(frame.Kind);
    }
    private void Enqueue(Packet packet)
    {
        long time=Presentation(packet);
        if(time<0)return;
        string kind=packet.Frame.Kind;
        long previous=latest.GetValueOrDefault(kind,-1);
        if(previous>=0&&(time<previous-250||time-previous>30000)){Gap();return;}
        latest[kind]=Math.Max(previous,time);
        if(queuedBytes+packet.Data.Length>20*1024*1024||queue.Count>=512){Gap();return;}
        queue.Enqueue(new(packet,time),(time,order++));queuedBytes+=packet.Data.Length;
    }
    private async Task Drain(bool startupFlush,CancellationToken token)
    {
        if(mux==null)return;
        while(queue.TryPeek(out var item,out _))
        {
            long watermark=video&&audio?Math.Min(latest.GetValueOrDefault("video",-1),latest.GetValueOrDefault("audio",-1)):
                latest.GetValueOrDefault(video?"video":"audio",-1);
            bool expired=Stopwatch.GetElapsedTime(item.Packet.Frame.Arrival)>=TimeSpan.FromMilliseconds(180);
            if(!startupFlush&&!expired&&item.Milliseconds>watermark-60&&queuedBytes<8*1024*1024)break;
            queue.Dequeue();queuedBytes-=item.Packet.Data.Length;
            bool isVideo=item.Packet.Frame.Kind=="video";
            await mux.Packet(isVideo||!video?1:2,item.Milliseconds,item.Packet.Data,item.Packet.Key,token).ConfigureAwait(false);
            if(isVideo)videoFrames++;else audioPackets++;
            bytes+=item.Packet.Data.Length;
            startupFlush=false;
        }
        await mux.Flush(token).ConfigureAwait(false);
    }
    private void Publish()
    {
        report(new(videoFrames,audioPackets,bytes,localGaps+native.Gaps,config?.Width??0,config?.Height??0,
            mux==null?"waiting":anchored?"rtcp":video&&audio?"arrival":"rtp"));
    }
    internal async Task Run(CancellationToken token)
    {
        long lastReport=0;
        try
        {
            while(!token.IsCancellationRequested)
            {
                var frame=await native.Read(token).ConfigureAwait(false);
                if(Stopwatch.GetElapsedTime(frame.Arrival)>TimeSpan.FromSeconds(4)&&mux==null){Gap();continue;}
                if(firstArrival==0)firstArrival=frame.Arrival;
                ObserveAnchor(frame);
                Packet? packet;
                try{packet=frame.Kind=="video"?Video(frame):new(frame,frame.Data,true);}
                catch(IOException)
                {
                    Gap();startupKey=false;
                    if(mux==null){startup.Clear();startupBytes=0;firstArrival=frame.Arrival;}
                    if(video)native.RequestKeyframe();
                    continue;
                }
                if(packet!=null)
                {
                    if(mux==null)
                    {
                        if(startupBytes+packet.Data.Length>20*1024*1024||startup.Count>=384)
                        {
                            startup.Clear();startupBytes=0;startupKey=false;firstArrival=frame.Arrival;Gap();
                            if(video)native.RequestKeyframe();
                        }
                        else{startup.Add(packet);startupBytes+=packet.Data.Length;}
                        await Start(token).ConfigureAwait(false);
                    }
                    else{Enqueue(packet);await Drain(false,token).ConfigureAwait(false);}
                }
                long now=Stopwatch.GetTimestamp(),gaps=native.Gaps+localGaps;
                if(video&&(!startupKey||gaps>lastGap)&&
                    (lastKeyRequest==0||Stopwatch.GetElapsedTime(lastKeyRequest,now)>TimeSpan.FromSeconds(1)))
                {native.RequestKeyframe();lastKeyRequest=now;lastGap=gaps;}
                if(lastReport==0||Stopwatch.GetElapsedTime(lastReport,now)>TimeSpan.FromMilliseconds(200))
                {Publish();lastReport=now;}
            }
        }
        finally{Publish();sink.Complete();}
    }
}
