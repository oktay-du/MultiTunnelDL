using System.Threading.Channels;

namespace MultiTunnelDL.Core;

// Each decoder reads only bytes supplied by the existing, pinned transport.
// No localhost server, persisted URLs, helper processes or decoder network access.
internal sealed class BroadcastSink : IDisposable
{
    internal readonly BroadcastPipe Video, Audio;
    internal readonly TaskCompletionSource<bool> Tracks=new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal readonly RadioClipBuffer RadioBuffer=new();
    internal readonly BroadcastCaptions Captions=new();
    private TransportSample? transportSample;
    internal TvTransportProgramme[] TransportProgrammes=>Volatile.Read(ref transportSample)?.Programmes??[];
    internal void EnableTransportInspection()
    {
        if(transportSample!=null)return;
        var sample=new TransportSample();
        if(Interlocked.CompareExchange(ref transportSample,sample,null)==null)
            Video.SetInspector(sample.Append);
    }
    private Stream? direct;
    internal Stream Media=>direct??(Stream)Video;
    internal bool CanSeek=>direct?.CanSeek==true;
    private string radioTitle="";
    private long packetGaps;
    private MediaReceiverFeedback? playbackFeedback;
    private string playbackReportStatus="";
    private int playbackEnded;
    private int playbackCompleted;
    private int presentationOffsetMs;
    internal int PresentationOffsetMs=>Volatile.Read(ref presentationOffsetMs);
    internal void SetPresentationOffset(int milliseconds)=>Volatile.Write(ref presentationOffsetMs,Math.Max(0,milliseconds));
    internal MediaReceiverFeedback? LastPlayback=>Volatile.Read(ref playbackFeedback);
    internal string PlaybackReportStatus=>Volatile.Read(ref playbackReportStatus);
    internal void SetPlaybackReportStatus(string status)=>Volatile.Write(ref playbackReportStatus,status);
    internal bool HasEndedPlayback=>Volatile.Read(ref playbackEnded)!=0;
    internal bool PlaybackCompleted=>Volatile.Read(ref playbackCompleted)!=0;
    internal void PlaybackFeedback(MediaReceiverFeedback feedback)=>Volatile.Write(ref playbackFeedback,feedback);
    internal void PlaybackEnded(bool completed=false)
    {
        if(completed)Interlocked.Exchange(ref playbackCompleted,1);
        Interlocked.Exchange(ref playbackEnded,1);
    }
    internal BroadcastSink(bool lowLatency=false)
    {
        Video=new(lowLatency,()=>AddPacketGaps(1));
        Audio=new();
    }
    internal string RadioTitle=>Volatile.Read(ref radioTitle);
    internal void SetRadioTitle(string title,long? sourcePosition=null)
    {
        Volatile.Write(ref radioTitle,title);
        RadioBuffer.Title(title,sourcePosition);
    }
    internal long PacketGaps=>Interlocked.Read(ref packetGaps);
    internal void AddPacketGaps(int count)=>Interlocked.Add(ref packetGaps,count);
    internal void Ready(bool separate)=>Tracks.TrySetResult(separate);
    internal void Ready(ProtectedMediaStream stream)
    {
        direct=stream;
        if(!Tracks.TrySetResult(false))stream.Interrupt();
    }
    internal void ReadyLocal(ReaderMediaStream stream)
    {
        direct=stream;
        if(!Tracks.TrySetResult(false))stream.Interrupt();
    }
    internal void Complete()
    {
        direct?.Dispose();Video.Dispose();Audio.Dispose();
        Tracks.TrySetCanceled();
    }
    public void Dispose()
    {
        Video.Interrupt();Audio.Interrupt();Complete();
    }

    private sealed class TransportSample
    {
        private byte[]? buffer;
        private int used,next=8192;
        private TvTransportProgramme[] programmes=[];
        internal TvTransportProgramme[] Programmes=>Volatile.Read(ref programmes);
        internal void Append(ReadOnlyMemory<byte> data)
        {
            if(used>=256*1024)return;
            lock(this)
            {
                if(used>=256*1024)return;
                buffer??=new byte[256*1024];
                int count=Math.Min(data.Length,buffer.Length-used);
                data.Span[..count].CopyTo(buffer.AsSpan(used));used+=count;
                if(used<next&&used<buffer.Length)return;
                var found=TransportStreamSignal.InspectProgrammes(buffer.AsSpan(0,used));
                if(found.Length>0)Volatile.Write(ref programmes,found);
                while(next<=used&&next<buffer.Length)next=Math.Min(buffer.Length,next*4);
                if(used==buffer.Length)buffer=null;
            }
        }
    }
}

internal sealed class BroadcastPipe : Stream
{
    private readonly Channel<byte[]> queue;
    private Action<ReadOnlyMemory<byte>>? capture;
    private Action<ReadOnlyMemory<byte>>? inspector;
    internal BroadcastPipe(bool lowLatency=false,Action? dropped=null)
    {
        queue=Channel.CreateBounded<byte[]>(new BoundedChannelOptions(80)
        {
            SingleReader=true,SingleWriter=true,FullMode=lowLatency?BoundedChannelFullMode.DropOldest:BoundedChannelFullMode.Wait,
            AllowSynchronousContinuations=false
        },_=>dropped?.Invoke());
    }
    private readonly CancellationTokenSource abort=new();
    private ReadOnlyMemory<byte> current;
    private long delivered;
    internal void AttachCapture(Action<ReadOnlyMemory<byte>> observer)
    {
        if(Interlocked.CompareExchange(ref capture,observer,null)!=null)
            throw new IOException(I18n.Diagnostic("A recording is already running for this media path.", "63b230c7fbba"));
    }
    internal void DetachCapture(Action<ReadOnlyMemory<byte>> observer)
    {
        Interlocked.CompareExchange(ref capture,null,observer);
    }
    internal void SetInspector(Action<ReadOnlyMemory<byte>> observer)=>Volatile.Write(ref inspector,observer);
    internal void Interrupt()
    {
        abort.Cancel();
        queue.Writer.TryComplete();
    }
    public override bool CanSeek=>false;
    public override bool CanRead=>true;
    public override bool CanWrite=>true;
    public override long Length=>throw new NotSupportedException();
    public override long Position{get=>Interlocked.Read(ref delivered);set=>throw new NotSupportedException();}
    public override long Seek(long offset,SeekOrigin origin)=>throw new NotSupportedException();
    public override void SetLength(long value)=>throw new NotSupportedException();
    public override void Flush(){}
    public override void Write(byte[] buffer,int offset,int count)=>throw new NotSupportedException();
    public override Task WriteAsync(byte[] buffer,int offset,int count,CancellationToken token)=>
        WriteAsync(buffer.AsMemory(offset,count),token).AsTask();
    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> bytes,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();
        Volatile.Read(ref inspector)?.Invoke(bytes);
        Volatile.Read(ref capture)?.Invoke(bytes);
        while(!bytes.IsEmpty)
        {
            int n=Math.Min(bytes.Length,65536);
            await queue.Writer.WriteAsync(bytes[..n].ToArray(),token).ConfigureAwait(false);
            bytes=bytes[n..];
        }
    }
    public override int Read(byte[] buffer,int offset,int count)
    {
        if(count==0)return 0;
        abort.Token.ThrowIfCancellationRequested();
        if(current.IsEmpty)
        {
            try{current=queue.Reader.ReadAsync(abort.Token).AsTask().GetAwaiter().GetResult();}
            catch(ChannelClosedException){return 0;}
        }
        int n=Math.Min(count,current.Length);
        current.Span[..n].CopyTo(buffer.AsSpan(offset,n));
        current=current[n..];
        Interlocked.Add(ref delivered,n);
        return n;
    }
    protected override void Dispose(bool disposing)
    {
        // On normal EOF allow the decoder to drain the last buffered bytes.
        if(disposing)queue.Writer.TryComplete();
        base.Dispose(disposing);
    }
}
