using System.Buffers.Binary;
using System.Diagnostics;

namespace MultiTunnelDL.Core;

// Both tracks use the sender's presentation clock. Audio RTP timestamps are
// converted with the paired RTCP synchronization message; the two packet
// layouts can use either the same epoch or epochs separated by 1900–1970.
internal sealed class AirPlayMirrorMux:IDisposable
{
    private const long EpochSeconds=2208988800;
    private const long UnitsPerSecond=1L<<32;
    private const int MaximumAudioQueue=256;
    private const int MaximumQueuedBytes=20*1024*1024;
    private sealed record AudioPacket(uint Rtp,byte[] Bytes);
    private sealed record Frame(int Track,long Milliseconds,byte[] Bytes,bool Key,long Arrived);
    private readonly BroadcastSink sink;
    private readonly SemaphoreSlim serial=new(1,1);
    private readonly Queue<AudioPacket> pendingAudio=new();
    private readonly PriorityQueue<Frame,(long Time,long Order)> frames=new();
    private LiveMatroska? writer;
    private AirPlayReceiveFormat? audio;
    private ulong? videoOrigin,audioAnchor;
    private uint audioRtpAnchor;
    private long? audioEpochOffset;
    private long lastVideo=-1,lastAudio=-1,order;
    private int pendingBytes,queuedBytes;
    private bool ready,disposed;
    private long audioGaps;
    internal long AudioGaps=>Interlocked.Read(ref audioGaps);

    internal AirPlayMirrorMux(BroadcastSink sink){this.sink=sink;}
    internal async Task<bool> RegisterAudio(AirPlayReceiveFormat format,CancellationToken token)
    {
        await serial.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if(disposed || writer!=null || audio!=null)return false;
            audio=format;return true;
        }
        finally{serial.Release();}
    }

    private static long Milliseconds(ulong value,ulong origin)=>
        (long)(((Int128)unchecked((long)(value-origin))*1000)/UnitsPerSecond);

    private long? AudioMilliseconds(uint timestamp)
    {
        if(videoOrigin is not ulong origin || audioAnchor is not ulong anchor || audio==null)return null;
        int samples=unchecked((int)(timestamp-audioRtpAnchor));
        if(Math.Abs((long)samples)>audio.Rate*60L)return null;
        long delta=(long)((Int128)samples*UnitsPerSecond/audio.Rate);
        ulong raw=unchecked(anchor+(ulong)delta);
        if(audioEpochOffset==null)
        {
            // Legacy screen timestamps can use Unix seconds while RTCP uses
            // NTP seconds. Select the offset once against the first video IDR.
            ulong epoch=unchecked((ulong)EpochSeconds<<32);
            var candidates=new[]{(Offset:0L,Time:Milliseconds(raw,origin)),
                (Offset:unchecked((long)epoch),Time:Milliseconds(unchecked(raw+epoch),origin)),
                (Offset:unchecked(-(long)epoch),Time:Milliseconds(unchecked(raw-epoch),origin))};
            var best=candidates.MinBy(candidate=>Math.Abs(candidate.Time));
            if(Math.Abs(best.Time)>10000)return null;
            audioEpochOffset=best.Offset;
        }
        return Milliseconds(unchecked(raw+(ulong)audioEpochOffset.Value),origin);
    }

    internal async Task Sync(uint rtp,ulong ntp,CancellationToken token)
    {
        if(ntp==0)return;
        await serial.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if(disposed || audio==null)return;
            if(audioAnchor is ulong previous)
            {
                int difference=unchecked((int)(rtp-audioRtpAnchor));
                long expected=(long)((Int128)difference*1000/audio.Rate);
                long actual=Milliseconds(ntp,previous);
                // Ignore stale or discontinuous control packets. A new
                // negotiated stream must start a new presentation timeline.
                if(difference<0 || Math.Abs(actual-expected)>500)return;
            }
            audioRtpAnchor=rtp;audioAnchor=ntp;
            MoveAudio();
            await Drain(token).ConfigureAwait(false);
        }
        finally{serial.Release();}
    }

    internal async Task Audio(uint rtp,byte[] bytes,CancellationToken token)
    {
        await serial.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if(disposed || audio==null)return;
            while(pendingAudio.Count>=MaximumAudioQueue || pendingBytes+bytes.Length>2*1024*1024)
            {
                if(pendingAudio.Count==0)return;
                pendingBytes-=pendingAudio.Dequeue().Bytes.Length;Interlocked.Increment(ref audioGaps);sink.AddPacketGaps(1);
            }
            pendingAudio.Enqueue(new(rtp,bytes));pendingBytes+=bytes.Length;
            MoveAudio();
            await Drain(token).ConfigureAwait(false);
        }
        finally{serial.Release();}
    }

    private void MoveAudio()
    {
        if(writer==null || videoOrigin==null || audioAnchor==null)return;
        while(pendingAudio.TryPeek(out var packet))
        {
            long? time=AudioMilliseconds(packet.Rtp);
            // The initial RTCP packet can arrive after the first audio data.
            // Keep an unanchored queue bounded until another sync arrives.
            if(time==null)return;
            pendingAudio.Dequeue();pendingBytes-=packet.Bytes.Length;
            if(time<0 || time<lastAudio || time-lastVideo>10000)
            {
                Interlocked.Increment(ref audioGaps);sink.AddPacketGaps(1);continue;
            }
            lastAudio=time.Value;
            Queue(new(2,time.Value,packet.Bytes,true,Stopwatch.GetTimestamp()));
        }
    }

    private void Queue(Frame frame)
    {
        if(queuedBytes+frame.Bytes.Length>MaximumQueuedBytes || frames.Count>=512)
            throw new IOException(I18n.Diagnostic("AirPlay image/sound buffer overloaded.", "c36a9746d28f"));
        frames.Enqueue(frame,(frame.Milliseconds,order++));queuedBytes+=frame.Bytes.Length;
    }

    internal async Task Video(AirPlayAvcConfig config,ulong timestamp,byte[] bytes,bool key,CancellationToken token)
    {
        await serial.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(disposed,this);
            if(writer==null)
            {
                if(!key)return;
                videoOrigin=timestamp;
                LiveMatroskaTrack[] tracks=audio==null?[config.Track()]:[config.Track(),audio.Track(2)];
                writer=new(sink.Video,tracks);
                await writer.Start(token).ConfigureAwait(false);
                // The decoder can drain large first frames as soon as the
                // complete track header has been published.
                sink.Ready(false);
            }
            long time=Milliseconds(timestamp,videoOrigin!.Value);
            if(time<0 || time<lastVideo-250 || lastVideo>=0 && time-lastVideo>30000)
                throw new IOException(I18n.Diagnostic("AirPlay timestamp has a jump.", "fe655e974282"));
            lastVideo=Math.Max(lastVideo,time);
            Queue(new(1,time,bytes,key,Stopwatch.GetTimestamp()));
            MoveAudio();
            await Drain(token).ConfigureAwait(false);
        }
        finally{serial.Release();}
    }

    private async Task Drain(CancellationToken token,bool force=false)
    {
        if(writer==null)return;
        while(frames.TryPeek(out var next,out _))
        {
            bool initial=!ready;
            long watermark=audio==null?lastVideo:Math.Min(lastAudio,lastVideo);
            bool expired=Stopwatch.GetElapsedTime(next.Arrived)>=TimeSpan.FromMilliseconds(250);
            if(!force && !initial && next.Milliseconds>watermark-60 && !expired && queuedBytes<8*1024*1024)break;
            frames.Dequeue();queuedBytes-=next.Bytes.Length;
            await writer.Packet(next.Track,next.Milliseconds,next.Bytes,next.Key,token).ConfigureAwait(false);
            if(initial && next.Track==1)
            {
                await writer.Flush(token).ConfigureAwait(false);ready=true;
            }
        }
        if(ready)await writer.Flush(token).ConfigureAwait(false);
    }
    internal async Task Complete(CancellationToken token)
    {
        await serial.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if(disposed)return;
            MoveAudio();
            while(pendingAudio.TryDequeue(out var pending))
            {
                pendingBytes-=pending.Bytes.Length;Interlocked.Increment(ref audioGaps);sink.AddPacketGaps(1);
            }
            await Drain(token,force:true).ConfigureAwait(false);
        }
        finally{serial.Release();}
    }

    public void Dispose()
    {
        disposed=true;
        // Called only after all receive tasks have stopped. The player owns
        // the sink object; closing its media streams signals the end.
        sink.Video.Dispose();sink.Audio.Dispose();
        serial.Dispose();pendingAudio.Clear();frames.Clear();
    }
}
