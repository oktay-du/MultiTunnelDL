using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Threading.Channels;

namespace MultiTunnelDL.Core;

internal sealed class AirPlayBufferedAudio:IDisposable
{
    internal const int BufferBytes=4*1024*1024;
    private sealed record Packet(uint Sequence,uint Timestamp,long Revision,byte[] Bytes);
    private sealed record AnchorState(bool Playing,uint? Timestamp,uint? FlushUntil,long Revision);
    private readonly LocalLink link;
    private readonly IPAddress peer;
    private readonly AirPlayReceiveFormat format;
    private readonly ChaCha20Poly1305 cipher;
    private readonly BroadcastSink sink;
    private readonly AirPlayPtpPacer? pacer;
    private readonly Func<bool> allowed;
    private readonly Socket listener,control;
    private readonly object gate=new();
    private AnchorState anchor=new(false,null,null,0);
    private TaskCompletionSource changed=new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly HashSet<ulong> nonces=[];
    private readonly Queue<ulong> nonceOrder=[];
    private uint? source;
    private uint sequenceMask=0xffffff;
    private bool sequenceChosen;
    private long packets,lost,invalid,bytes;
    internal int DataPort=>((IPEndPoint)listener.LocalEndPoint!).Port;
    internal int ControlPort=>((IPEndPoint)control.LocalEndPoint!).Port;
    internal long Packets=>Interlocked.Read(ref packets);
    internal long Lost=>Interlocked.Read(ref lost);
    internal long Invalid=>Interlocked.Read(ref invalid);
    internal long Bytes=>Interlocked.Read(ref bytes);
    internal AirPlayBufferedAudio(LocalLink link,IPAddress peer,AirPlayReceiveFormat format,byte[] key,BroadcastSink sink,Func<bool> allowed,
        AirPlayPtpClock? ptp=null)
    {
        if(key.Length!=32)throw new FormatException(I18n.Diagnostic("AirPlay audio keys are missing.", "bd918db29b3b"));
        this.link=link;this.peer=peer;this.format=format;this.sink=sink;this.allowed=allowed;cipher=new(key);
        if(ptp!=null)pacer=new(ptp,format.Rate);
        try
        {
            listener=link.NewSocket(SocketType.Stream,ProtocolType.Tcp);
            try
            {
                listener.Bind(new IPEndPoint(link.Address,0));listener.Listen(3);
                control=link.NewSocket(SocketType.Dgram,ProtocolType.Udp);
                try{control.Bind(new IPEndPoint(link.Address,0));}
                catch{control.Dispose();throw;}
            }
            catch{listener.Dispose();throw;}
        }
        catch{cipher.Dispose();throw;}
    }
    private void Change(Func<AnchorState,AnchorState> update)
    {
        lock(gate)
        {
            anchor=update(anchor);var previous=changed;changed=new(TaskCreationOptions.RunContinuationsAsynchronously);previous.TrySetResult();
        }
    }
    internal void Anchor(bool playing,uint? timestamp,AirPlayPtpAnchor? precise=null)
    {
        if(precise!=null)pacer?.Anchor(precise);
        Change(old=>old with{Playing=playing,Timestamp=timestamp??old.Timestamp});
    }
    internal void Flush(uint? until,uint? timestamp){pacer?.Reset();Change(old=>new(false,timestamp,until,old.Revision+1));}
    private int Distance(uint first,uint second)
    {
        uint half=(sequenceMask+1)/2;
        return unchecked((int)((second-first+half)&sequenceMask))-(int)half;
    }
    private Packet? Decode(byte[] packet)
    {
        if(packet.Length<37||packet[0]!=0x80)return null;
        uint selectedMask=sequenceChosen?sequenceMask:(packet[1]&127)==103?0xffffU:0xffffffU;
        uint sequence=(uint)(packet[1]<<16|packet[2]<<8|packet[3])&selectedMask;
        uint timestamp=BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(4)),ssrc=BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(8));
        if(source.HasValue&&source.Value!=ssrc)return null;
        int length=packet.Length-36;
        if(format.Compression==1&&length!=format.Frames*4)return null;
        ulong counter=BinaryPrimitives.ReadUInt64LittleEndian(packet.AsSpan(packet.Length-8));
        if(nonces.Contains(counter))return null;
        byte[] result=new byte[length];Span<byte> nonce=stackalloc byte[12];nonce.Clear();
        packet.AsSpan(packet.Length-8).CopyTo(nonce[4..]);
        try{cipher.Decrypt(nonce,packet.AsSpan(12,length),packet.AsSpan(12+length,16),result,packet.AsSpan(4,8));}
        catch(CryptographicException){return null;}
        nonces.Add(counter);nonceOrder.Enqueue(counter);
        while(nonceOrder.Count>8192)nonces.Remove(nonceOrder.Dequeue());
        source??=ssrc;sequenceMask=selectedMask;sequenceChosen=true;
        lock(gate)
        {
            if(anchor.FlushUntil is uint until)
            {
                if(Distance(until,sequence)<=0)return null;
                anchor=anchor with{FlushUntil=null};
            }
            return new(sequence,timestamp,anchor.Revision,result);
        }
    }
    private async Task<Socket> Accept(CancellationToken token)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);timeout.CancelAfter(TimeSpan.FromSeconds(25));
        while(!timeout.IsCancellationRequested)
        {
            var socket=await listener.AcceptAsync(timeout.Token).ConfigureAwait(false);
            if(socket.RemoteEndPoint is IPEndPoint remote&&link.IsPeer(remote.Address,peer))return socket;
            socket.Dispose();
        }
        throw new IOException(I18n.Diagnostic("AirPlay audio connection has not opened.", "868e53ca5f31"));
    }
    private async Task Consume(ChannelReader<Packet> reader,CancellationToken token)
    {
        var mux=new LiveMatroska(sink.Video,[format.Track()]);
        bool started=false;uint? previousTimestamp=null,previousSequence=null;long revision=-1,position=0;
        await foreach(var packet in reader.ReadAllAsync(token).ConfigureAwait(false))
        {
            long clockWait=System.Diagnostics.Stopwatch.GetTimestamp();
            while(true)
            {
                AnchorState current;Task pulse;
                lock(gate){current=anchor;pulse=changed.Task;}
                if(packet.Revision!=current.Revision)break;
                if(!current.Playing){await pulse.WaitAsync(token).ConfigureAwait(false);clockWait=System.Diagnostics.Stopwatch.GetTimestamp();continue;}
                if(current.Timestamp is uint target&&unchecked((int)(packet.Timestamp-target))<0)break;
                if(pacer!=null)
                {
                    if(!pacer.Delay(packet.Timestamp,out double delay))
                    {
                        if(System.Diagnostics.Stopwatch.GetElapsedTime(clockWait)>TimeSpan.FromSeconds(20))
                            throw new IOException(I18n.Diagnostic("AirPlay PTP time matching does not have a valid time anchor.", "9b8ca3396b01"));
                        await Task.WhenAny(pulse,Task.Delay(25,token)).ConfigureAwait(false);token.ThrowIfCancellationRequested();continue;
                    }
                    if(delay>0)
                    {
                        await Task.WhenAny(pulse,Task.Delay(TimeSpan.FromMilliseconds(Math.Min(100,delay)),token)).ConfigureAwait(false);
                        token.ThrowIfCancellationRequested();continue;
                    }
                    if(delay< -500){Interlocked.Increment(ref lost);sink.AddPacketGaps(1);break;}
                }
                if(revision!=current.Revision)
                {
                    revision=current.Revision;previousTimestamp=previousSequence=null;
                    if(started)position+=format.Frames;
                }
                if(previousTimestamp is uint previous)
                {
                    uint increment=unchecked(packet.Timestamp-previous);
                    position+=increment>0&&increment<=format.Rate*5U?increment:format.Frames;
                }
                if(previousSequence is uint sequence)
                {
                    int delta=Distance(sequence,packet.Sequence);
                    if(delta<=0)break;
                    if(delta>1){int gaps=Math.Min(delta-1,65536);Interlocked.Add(ref lost,gaps);sink.AddPacketGaps(gaps);}
                }
                if(!started){await mux.Start(token).ConfigureAwait(false);started=true;}
                await mux.Packet(1,position*1000/format.Rate,packet.Bytes,true,token).ConfigureAwait(false);
                previousTimestamp=packet.Timestamp;previousSequence=packet.Sequence;
                Interlocked.Increment(ref packets);Interlocked.Add(ref bytes,packet.Bytes.Length);
                if(Packets==1){await mux.Flush(token).ConfigureAwait(false);sink.Ready(false);}
                break;
            }
        }
        await mux.Flush(token).ConfigureAwait(false);
    }
    internal async Task Receive(CancellationToken token)
    {
        using var operation=CancellationTokenSource.CreateLinkedTokenSource(token);
        using var socket=await Accept(operation.Token).ConfigureAwait(false);
        using var stream=new NetworkStream(socket,false);
        var queue=Channel.CreateBounded<Packet>(new BoundedChannelOptions(64)
        {SingleReader=true,SingleWriter=true,FullMode=BoundedChannelFullMode.Wait,AllowSynchronousContinuations=false});
        async Task Reader()
        {
            byte[] length=new byte[2];
            try
            {
                while(!operation.IsCancellationRequested)
                {
                    if(await stream.ReadAsync(length.AsMemory(0,1),operation.Token).ConfigureAwait(false)==0)break;
                    using var timeout=CancellationTokenSource.CreateLinkedTokenSource(operation.Token);timeout.CancelAfter(TimeSpan.FromSeconds(15));
                    await stream.ReadExactlyAsync(length.AsMemory(1,1),timeout.Token).ConfigureAwait(false);
                    int count=BinaryPrimitives.ReadUInt16BigEndian(length)-2;
                    if(count<37)throw new IOException(I18n.Diagnostic("AirPlay buffer package is incomplete.", "0d567916f3b1"));
                    byte[] body=new byte[count];await stream.ReadExactlyAsync(body,timeout.Token).ConfigureAwait(false);
                    var packet=Decode(body);
                    if(packet!=null)await queue.Writer.WriteAsync(packet,operation.Token).ConfigureAwait(false);
                    else Interlocked.Increment(ref invalid);
                }
            }
            finally{queue.Writer.TryComplete();}
        }
        async Task Guard()
        {
            while(!operation.IsCancellationRequested)
            {
                if(!allowed()||!link.Available())throw new IOException(I18n.Diagnostic("AirPlay buffer reception has been revoked.", "82291406ea4f"));
                await Task.Delay(900,operation.Token).ConfigureAwait(false);
            }
        }
        Task receive=Reader(),play=Consume(queue.Reader,operation.Token),guard=Guard();
        try
        {
            var first=await Task.WhenAny(receive,play,guard).ConfigureAwait(false);await first.ConfigureAwait(false);
            if(first==receive)await (await Task.WhenAny(play,guard).ConfigureAwait(false)).ConfigureAwait(false);
        }
        finally
        {
            await operation.CancelAsync().ConfigureAwait(false);
            await Task.WhenAll(receive,play,guard).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            sink.Video.Dispose();sink.Audio.Dispose();
        }
    }
    public void Dispose(){listener.Dispose();control.Dispose();cipher.Dispose();}
}
