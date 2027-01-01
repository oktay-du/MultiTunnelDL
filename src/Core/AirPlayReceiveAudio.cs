using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

internal sealed record AirPlayReceiveFormat(int Compression,int Rate,int Bits,int Frames,long Format)
{
    internal const long Supported=0x800L|0x8000L|0x40000L|0x80000L|0x100000L|0x200000L|0x400000L|0x800000L;
    internal const long MirrorSupported=Supported|0x1000000L|0x2000000L;
    internal string Name=>Compression switch{1=>"PCM",2=>"ALAC",8=>"AAC-ELD",_=>"AAC-LC"};
    internal static AirPlayReceiveFormat Parse(IReadOnlyDictionary<string,object?> stream)
    {
        long format=AirPlayReceiveProtocol.Integer(stream,"audioFormat");
        int mode=checked((int)AirPlayReceiveProtocol.Integer(stream,"ct"));
        int rate=checked((int)AirPlayReceiveProtocol.Integer(stream,"sr"));
        int frames=checked((int)AirPlayReceiveProtocol.Integer(stream,"spf"));
        var expected=format switch
        {
            0x800=>(1,44100,16),0x8000=>(1,48000,16),0x40000=>(2,44100,16),0x80000=>(2,44100,24),
            0x100000=>(2,48000,16),0x200000=>(2,48000,24),0x400000=>(4,44100,16),0x800000=>(4,48000,16),
            0x1000000=>(8,44100,16),0x2000000=>(8,48000,16),
            _=>throw new FormatException(I18n.Diagnostic("The AirPlay audio version offered is not available.", "bac914cf22b7"))
        };
        if(rate==0)rate=expected.Item2;
        if(mode!=expected.Item1 && !(mode==3 && expected.Item1==4) || rate!=expected.Item2 ||
            frames is <64 or >4096 || expected.Item1==4 && frames!=1024 || expected.Item1==8 && frames is not (480 or 512))
            throw new FormatException(I18n.Diagnostic("The agreed AirPlay audio parameters do not match.", "73cf4a2b1845"));
        return new(expected.Item1,rate,expected.Item3,frames,format);
    }
    internal LiveMatroskaTrack Track(int number=1)
    {
        string codec=Compression switch{1=>"A_PCM/INT/BIG",2=>"A_ALAC",_=>"A_AAC"};byte[]? privateData=null;
        if(Compression==2)
        {
            // ALACSpecificConfig as used by Matroska A_ALAC. The QuickTime
            // atom wrapper is synthesized by the decoder when required.
            privateData=new byte[24];BinaryPrimitives.WriteUInt32BigEndian(privateData,(uint)Frames);
            privateData[5]=(byte)Bits;privateData[6]=40;privateData[7]=10;privateData[8]=14;privateData[9]=2;
            BinaryPrimitives.WriteUInt16BigEndian(privateData.AsSpan(10),255);
            BinaryPrimitives.WriteUInt32BigEndian(privateData.AsSpan(20),(uint)Rate);
        }
        if(Compression==4)
        {
            int index=Rate==44100?4:3;int config=(2<<11)|(index<<7)|(2<<3);
            privateData=new byte[2];BinaryPrimitives.WriteUInt16BigEndian(privateData,(ushort)config);
        }
        if(Compression==8)
        {
            // MPEG-4 AudioSpecificConfig: escaped object type 39, sample
            // frequency index, two channels, ELD frame-length flag, no SBR.
            int frequency=Rate==44100?4:3;
            uint config=(31u<<27)|(7u<<21)|((uint)frequency<<17)|(2u<<13)|(Frames==480?1u<<12:0);
            privateData=new byte[4];BinaryPrimitives.WriteUInt32BigEndian(privateData,config);
        }
        return new(number,codec,Rate,2,Bits,Frames,privateData);
    }
}

internal sealed class AirPlayReceiveAudio:IDisposable
{
    private sealed record Packet(ushort Sequence,uint Timestamp,uint Source,ulong Nonce,byte[] Bytes);
    private readonly LocalLink link;
    private readonly IPAddress peer;
    private readonly Socket data,feedback;
    private readonly AirPlayReceiveFormat format;
    private readonly ChaCha20Poly1305? cipher;
    private readonly Aes? legacyCipher;
    private readonly byte[]? legacyIv;
    private readonly BroadcastSink sink;
    private readonly Func<bool> allowed;
    private readonly AirPlayMirrorMux? mirror;
    private readonly AirPlayPtpPacer? pacer;
    private readonly Dictionary<ushort,Packet> buffered=[];
    private readonly HashSet<ulong> recentNonces=[];
    private readonly Queue<ulong> nonceOrder=new();
    private readonly object flushGate=new();
    private readonly TaskCompletionSource recording=new(TaskCreationOptions.RunContinuationsAsynchronously);
    private ushort? flushSequence;
    private uint? flushTime;
    private long flushRevision;
    private long packets,lost,invalid,receivedBytes;
    private int sourcePort;
    private ushort next,requestNumber;
    private uint? sourceId,previousTime;
    private long positionFrames,gapSince;
    private bool haveSequence;
    internal string Codec=>format.Name;
    internal int Rate=>format.Rate;
    internal int DataPort=>((IPEndPoint)data.LocalEndPoint!).Port;
    internal int ControlPort=>((IPEndPoint)feedback.LocalEndPoint!).Port;
    internal long Packets=>Interlocked.Read(ref packets);
    internal long Lost=>Interlocked.Read(ref lost);
    internal long Invalid=>Interlocked.Read(ref invalid);
    internal long Bytes=>Interlocked.Read(ref receivedBytes);
    internal AirPlayReceiveAudio(LocalLink link,IPAddress peer,int controlPort,AirPlayReceiveFormat format,byte[] key,
        BroadcastSink sink,Func<bool> allowed,AirPlayMirrorMux? mirror=null,AirPlayPtpClock? ptp=null,byte[]? iv=null)
    {
        if((iv==null?key.Length!=32:key.Length!=16||iv.Length!=16)||controlPort is <1 or >65535)
            throw new FormatException(I18n.Diagnostic("Invalid AirPlay audio key or control port.", "0221088406a7"));
        this.link=link;this.peer=peer;this.format=format;this.sink=sink;this.allowed=allowed;this.mirror=mirror;
        if(ptp!=null&&mirror==null)pacer=new(ptp,format.Rate);
        if(iv==null)cipher=new(key);
        else{legacyCipher=Aes.Create();legacyCipher.Key=key;legacyIv=iv.ToArray();}
        try{data=link.NewSocket(SocketType.Dgram,ProtocolType.Udp);}
        catch{DisposeCipher();throw;}
        try{feedback=link.NewSocket(SocketType.Dgram,ProtocolType.Udp);}
        catch{data.Dispose();DisposeCipher();throw;}
        try
        {
            data.ReceiveBufferSize=2*1024*1024;data.Bind(new IPEndPoint(link.Address,0));
            feedback.Bind(new IPEndPoint(link.Address,0));feedback.Connect(new IPEndPoint(peer,controlPort));
        }
        catch{data.Dispose();feedback.Dispose();DisposeCipher();throw;}
    }
    internal void Record()=>recording.TrySetResult();
    internal void Flush(ushort? sequence,uint? timestamp)
    {
        pacer?.Reset();
        lock(flushGate){flushSequence=sequence;flushTime=timestamp;flushRevision++;}
    }
    private Packet? Decode(ReadOnlySpan<byte> packet)
    {
        bool legacy=legacyCipher!=null;
        if(packet.Length<(legacy?13:37) || packet.Length>16384 || packet[0]!=0x80 || (packet[1]&127)!=96)return null;
        int count=packet.Length-(legacy?12:36);
        if(count<=0 || format.Compression==1 && count!=format.Frames*4)return null;
        ushort sequence=BinaryPrimitives.ReadUInt16BigEndian(packet[2..]);
        uint timestamp=BinaryPrimitives.ReadUInt32BigEndian(packet[4..]),source=BinaryPrimitives.ReadUInt32BigEndian(packet[8..]);
        if(sourceId!=null && sourceId!=source)return null;
        ulong counter=legacy?0:BinaryPrimitives.ReadUInt64LittleEndian(packet[^8..]);
        if(!legacy&&recentNonces.Contains(counter))return null;
        byte[] plaintext=new byte[count];
        try
        {
            if(legacy)
            {
                int encrypted=count&~15;
                if(encrypted>0)legacyCipher!.DecryptCbc(packet.Slice(12,encrypted),legacyIv!,plaintext.AsSpan(0,encrypted),PaddingMode.None);
                packet.Slice(12+encrypted,count-encrypted).CopyTo(plaintext.AsSpan(encrypted));
            }
            else
            {
                Span<byte> nonce=stackalloc byte[12];nonce.Clear();packet[^8..].CopyTo(nonce[4..]);
                cipher!.Decrypt(nonce,packet.Slice(12,count),packet.Slice(12+count,16),plaintext,packet.Slice(4,8));
            }
        }
        catch(CryptographicException){return null;}
        if(!legacy)
        {
            recentNonces.Add(counter);nonceOrder.Enqueue(counter);
            while(nonceOrder.Count>8192)recentNonces.Remove(nonceOrder.Dequeue());
        }
        sourceId??=source;return new(sequence,timestamp,source,counter,plaintext);
    }
    private static int Distance(ushort first,ushort second)=>(ushort)(second-first);
    private async Task RequestResend(int missing,CancellationToken token)
    {
        if(missing<=0)return;byte[] request=new byte[8];request[0]=0x80;request[1]=0xd5;
        BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(2),++requestNumber);
        BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(4),next);
        BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(6),(ushort)Math.Min(missing,64));
        await feedback.SendAsync(request,SocketFlags.None,token).ConfigureAwait(false);
    }
    private async Task Insert(Packet packet,LiveMatroska? mux,CancellationToken token)
    {
        if(!haveSequence){next=packet.Sequence;haveSequence=true;}
        int distance=Distance(next,packet.Sequence);
        if(distance>=32768 || buffered.ContainsKey(packet.Sequence))return;
        int capacity=pacer==null?96:512;
        if(distance>capacity)
        {
            await SkipGap(mux,token).ConfigureAwait(false);
            distance=Distance(next,packet.Sequence);
            if(distance>=32768)return;
            if(distance>capacity){Interlocked.Add(ref lost,distance);sink.AddPacketGaps(distance);buffered.Clear();next=packet.Sequence;}
        }
        buffered.Add(packet.Sequence,packet);await Drain(mux,token).ConfigureAwait(false);
        if(buffered.Count>0 && !buffered.ContainsKey(next) && gapSince==0)
        {
            gapSince=Stopwatch.GetTimestamp();
            await RequestResend(buffered.Keys.Min(value=>Distance(next,value)),token).ConfigureAwait(false);
        }
    }
    private async Task Drain(LiveMatroska? mux,CancellationToken token)
    {
        while(buffered.TryGetValue(next,out var packet))
        {
            if(pacer!=null)
            {
                gapSince=0;
                if(!pacer.Delay(packet.Timestamp,out double delay)||delay>0)return;
                if(delay< -500)
                {
                    buffered.Remove(next);next=unchecked((ushort)(next+1));
                    Interlocked.Increment(ref lost);sink.AddPacketGaps(1);continue;
                }
            }
            buffered.Remove(next);
            if(previousTime is uint previous)
            {
                uint increment=unchecked(packet.Timestamp-previous);
                if(increment>0 && increment<=format.Rate*5U)positionFrames+=increment;
                else positionFrames+=format.Frames;
            }
            previousTime=packet.Timestamp;
            if(mirror!=null)await mirror.Audio(packet.Timestamp,packet.Bytes,token).ConfigureAwait(false);
            else await mux!.Packet(1,positionFrames*1000/format.Rate,packet.Bytes,true,token).ConfigureAwait(false);
            Interlocked.Increment(ref packets);Interlocked.Add(ref receivedBytes,packet.Bytes.Length);
            next=unchecked((ushort)(next+1));
            if(Packets==1 && mux!=null){await mux.Flush(token).ConfigureAwait(false);sink.Ready(false);}
        }
        if(buffered.Count==0||buffered.ContainsKey(next))gapSince=0;
    }
    private async Task SkipGap(LiveMatroska? mux,CancellationToken token)
    {
        if(buffered.Count==0)return;
        ushort closest=buffered.Keys.MinBy(value=>Distance(next,value));
        int count=Distance(next,closest);
        Interlocked.Add(ref lost,count);sink.AddPacketGaps(count);next=closest;gapSince=0;
        await Drain(mux,token).ConfigureAwait(false);
    }
    internal async Task Receive(CancellationToken token)
    {
        await recording.Task.WaitAsync(TimeSpan.FromSeconds(20),token).ConfigureAwait(false);
        LiveMatroska? mux=mirror==null?new(sink.Video,[format.Track()]):null;
        if(mux!=null)await mux.Start(token).ConfigureAwait(false);
        long revision=-1,lastSignal=Stopwatch.GetTimestamp(),lastGuard=0;
        byte[] payload=new byte[16384],control=new byte[16388];
        IPEndPoint any=new(link.IsIpv6?IPAddress.IPv6Any:IPAddress.Any,0);
        using var readLifetime=CancellationTokenSource.CreateLinkedTokenSource(token);
        var ct=readLifetime.Token;
        var readData=data.ReceiveFromAsync(payload.AsMemory(),SocketFlags.None,any,ct).AsTask();
        var readFeedback=feedback.ReceiveAsync(control.AsMemory(),SocketFlags.None,ct).AsTask();
        try
        {
            while(!ct.IsCancellationRequested)
            {
                if(Stopwatch.GetElapsedTime(lastGuard)>TimeSpan.FromSeconds(1))
                {
                    if(!allowed() || !link.Available())throw new IOException(I18n.Diagnostic("AirPlay audio reception has ended.", "283a85296281"));
                    lastGuard=Stopwatch.GetTimestamp();
                }
                if(Stopwatch.GetElapsedTime(lastSignal)>TimeSpan.FromSeconds(25))throw new IOException(I18n.Diagnostic("AirPlay does not provide audio data.", "eed93f1b1df0"));
                lock(flushGate)
                {
                    if(revision!=flushRevision)
                    {
                        revision=flushRevision;buffered.Clear();gapSince=0;haveSequence=flushSequence.HasValue;
                        next=flushSequence??0;previousTime=flushTime.HasValue?unchecked(flushTime.Value-(uint)format.Frames):null;
                    }
                }
                var ready=await Task.WhenAny(readData,readFeedback,Task.Delay(70,ct)).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                if(ready==readData)
                {
                    var result=await readData.ConfigureAwait(false);
                    if(result.RemoteEndPoint is IPEndPoint remote && link.IsPeer(remote.Address,peer) && (sourcePort==0 || sourcePort==remote.Port))
                    {
                        var decoded=Decode(payload.AsSpan(0,result.ReceivedBytes));
                        if(decoded!=null)
                        {
                            sourcePort=remote.Port;lastSignal=Stopwatch.GetTimestamp();
                            await Insert(decoded,mux,ct).ConfigureAwait(false);
                        }
                        else Interlocked.Increment(ref invalid);
                    }
                    readData=data.ReceiveFromAsync(payload.AsMemory(),SocketFlags.None,any,ct).AsTask();
                }
                if(ready==readFeedback)
                {
                    int count=await readFeedback.ConfigureAwait(false);
                    if(count>=41 && (control[1]&127)==86)
                    {
                        var decoded=Decode(control.AsSpan(4,count-4));
                        if(decoded!=null){lastSignal=Stopwatch.GetTimestamp();await Insert(decoded,mux,ct).ConfigureAwait(false);}
                    }
                    else if(mirror!=null && count>=20 && (control[0]&0xc0)==0x80 &&
                        (control[1]&127)==0x54)
                    {
                        uint rtp=BinaryPrimitives.ReadUInt32BigEndian(control.AsSpan(4,4));
                        ulong ntp=BinaryPrimitives.ReadUInt64BigEndian(control.AsSpan(8,8));
                        await mirror.Sync(rtp,ntp,ct).ConfigureAwait(false);
                    }
                    else if(pacer!=null&&count>=28&&(control[0]&0xc0)==0x80&&(control[1]&127)==0x57)
                    {
                        uint rtp=BinaryPrimitives.ReadUInt32BigEndian(control.AsSpan(4));
                        ulong network=BinaryPrimitives.ReadUInt64BigEndian(control.AsSpan(8)),timeline=BinaryPrimitives.ReadUInt64BigEndian(control.AsSpan(20));
                        if(timeline!=0&&network<=(ulong)long.MaxValue)
                            pacer.Anchor(new(timeline,rtp,(long)network));
                    }
                    readFeedback=feedback.ReceiveAsync(control.AsMemory(),SocketFlags.None,ct).AsTask();
                }
                if(pacer!=null)await Drain(mux,ct).ConfigureAwait(false);
                if(gapSince!=0 && (buffered.Count>=48 || Stopwatch.GetElapsedTime(gapSince)>TimeSpan.FromMilliseconds(120)))
                    await SkipGap(mux,ct).ConfigureAwait(false);
            }
        }
        finally
        {
            await readLifetime.CancelAsync().ConfigureAwait(false);
            await Task.WhenAll(readData,readFeedback).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }
    private void DisposeCipher()
    {
        cipher?.Dispose();legacyCipher?.Dispose();
        if(legacyIv!=null)CryptographicOperations.ZeroMemory(legacyIv);
    }
    public void Dispose(){data.Dispose();feedback.Dispose();DisposeCipher();}
}
