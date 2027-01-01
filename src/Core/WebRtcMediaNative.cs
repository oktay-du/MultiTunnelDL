using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading.Channels;

namespace MultiTunnelDL.Core;

internal sealed class WebRtcMediaNative:IAsyncDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct FrameInfo{internal uint Timestamp;internal byte PayloadType;internal double Seconds;}
    [StructLayout(LayoutKind.Sequential)]
    private struct Packetizer
    {
        internal uint Ssrc;internal nint Cname;internal byte PayloadType;internal uint ClockRate;internal ushort Sequence;internal uint Timestamp;
        internal ushort MaxFragment;internal int NalSeparator,ObuPacketization;internal byte PlayoutDelayId;
        internal ushort PlayoutDelayMin,PlayoutDelayMax;
        internal byte ColorSpaceId,ColorChromaSitingHorz,ColorChromaSitingVert,ColorRange,ColorPrimaries,ColorTransfer,ColorMatrix;
    }
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate void FrameCallback(int id,nint data,int length,nint info,nint user);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int FrameSet(int id,FrameCallback callback);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate void UserPointer(int id,nint pointer);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int PacketizerSet(int id,ref Packetizer packetizer);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int NumberCall(int id,int number);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int TimestampCall(int id,uint timestamp);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int TimestampPair(int id,out ulong rtp,out ulong ntp);
    private sealed record Track(WebRtcMediaTrack Media,int Id,uint Ssrc,uint Origin);
    internal sealed record Frame(string Kind,uint Rtp,ulong RtpAnchor,ulong NtpAnchor,long Arrival,byte[] Data);
    private readonly WebRtcApi api;
    private readonly LocalLink link;
    private readonly IPAddress peer;
    private readonly bool send,video,audio;
    private readonly int connection;
    private readonly string cname="mtdl-"+Guid.NewGuid().ToString("N");
    private readonly CancellationTokenSource stop;
    private readonly object gate=new();
    private readonly Dictionary<int,Track> tracks=[];
    private readonly Channel<Frame> frames=Channel.CreateBounded<Frame>(new BoundedChannelOptions(160)
    {SingleReader=true,SingleWriter=false,FullMode=BoundedChannelFullMode.Wait});
    private readonly TaskCompletionSource<bool> gather=new(TaskCreationOptions.RunContinuationsAsynchronously),
        connected=new(TaskCreationOptions.RunContinuationsAsynchronously),ready=new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly WebRtcApi.StateCallback stateCallback,gatherCallback;
    private readonly WebRtcApi.ChannelCallback trackCallback,channelCallback;
    private readonly WebRtcApi.SimpleCallback openCallback,closedCallback;
    private readonly FrameCallback frameCallback;
    private readonly WebRtcApi.TextCall addTrack;
    private readonly WebRtcApi.IdCall deleteTrack,requestKeyframe,opusDepacketizer,chainReceiver,chainSender;
    private readonly WebRtcApi.BufferCall trackDescription;
    private readonly WebRtcApi.ChannelSet setTrack;
    private readonly PacketizerSet h264Packetizer,opusPacketizer;
    private readonly NumberCall h264Depacketizer,chainNack;
    private readonly TimestampCall setTimestamp;
    private readonly TimestampPair syncTimestamp;
    private readonly FrameSet onFrame;
    private readonly UserPointer setPointer;
    private int disposed,queuedBytes;
    private long gaps;
    private int maximumHeight=1080;
    private string? failure;
    private WebRtcMediaTrack[]? selection;
    internal long Gaps=>Interlocked.Read(ref gaps);
    internal int MaximumHeight=>maximumHeight;
    private int Expected=>(video?1:0)+(audio?1:0);
    internal WebRtcMediaNative(LocalLink link,IPAddress peer,bool send,bool video,bool audio,CancellationToken owner)
    {
        OfflineTestGuard.RequireLive("Private WebRTC media connection");
        this.link=link;this.peer=peer;this.send=send;this.video=video;this.audio=audio;api=WebRtcApi.Get();
        addTrack=api.Function<WebRtcApi.TextCall>("rtcAddTrack");deleteTrack=api.Function<WebRtcApi.IdCall>("rtcDeleteTrack");
        setTrack=api.Function<WebRtcApi.ChannelSet>("rtcSetTrackCallback");trackDescription=api.Function<WebRtcApi.BufferCall>("rtcGetTrackDescription");
        requestKeyframe=api.Function<WebRtcApi.IdCall>("rtcRequestKeyframe");h264Packetizer=api.Function<PacketizerSet>("rtcSetH264Packetizer");
        opusPacketizer=api.Function<PacketizerSet>("rtcSetOpusPacketizer");h264Depacketizer=api.Function<NumberCall>("rtcSetH264Depacketizer");
        opusDepacketizer=api.Function<WebRtcApi.IdCall>("rtcSetOpusDepacketizer");chainReceiver=api.Function<WebRtcApi.IdCall>("rtcChainRtcpReceivingSession");
        chainSender=api.Function<WebRtcApi.IdCall>("rtcChainRtcpSrReporter");chainNack=api.Function<NumberCall>("rtcChainRtcpNackResponder");
        setTimestamp=api.Function<TimestampCall>("rtcSetTrackRtpTimestamp");syncTimestamp=api.Function<TimestampPair>("rtcGetTrackRtcpSyncTimestamps");
        onFrame=api.Function<FrameSet>("rtcSetFrameCallback");setPointer=api.Function<UserPointer>("rtcSetUserPointer");
        stop=CancellationTokenSource.CreateLinkedTokenSource(owner);
        stateCallback=(_,state,_)=>{if(state==2)connected.TrySetResult(true);else if(state is 4 or 5)Fail("WebRTC media connection has been terminated.");};
        gatherCallback=(_,state,_)=>{if(state==2)gather.TrySetResult(true);};
        trackCallback=(_,id,_)=>RegisterRemote(id);
        channelCallback=(_,_,_)=>Fail("Unexpected WebRTC data channel in the media session.");
        openCallback=(_,_)=>CheckReady();closedCallback=(_,_)=>Fail("WebRTC media channel has been terminated.");
        frameCallback=(id,data,length,info,_)=>ReceiveFrame(id,data,length,info);
        nint bind=Marshal.StringToCoTaskMemUTF8(link.Address.ToString());
        try
        {
            var config=new WebRtcApi.Configuration{BindAddress=bind,DisableAutoNegotiation=true,ForceMedia=true,Mtu=1200};
            connection=api.CreatePeer(ref config);WebRtcApi.Check(connection);
        }
        catch{stop.Dispose();throw;}
        finally{Marshal.FreeCoTaskMem(bind);}
        try
        {
            WebRtcApi.Check(api.State(connection,stateCallback));WebRtcApi.Check(api.Gathering(connection,gatherCallback));
            WebRtcApi.Check(setTrack(connection,trackCallback));WebRtcApi.Check(api.OnChannel(connection,channelCallback));
        }
        catch{api.DeletePeer(connection);stop.Dispose();throw;}
    }
    private void Fail(string message)
    {
        if(Volatile.Read(ref disposed)!=0)return;
        Volatile.Write(ref failure,message);
        var error=new IOException(message);
        gather.TrySetException(error);connected.TrySetException(error);ready.TrySetException(error);frames.Writer.TryComplete(error);
        try{stop.Cancel();}catch(ObjectDisposedException){}
    }
    private uint Random32()=>System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(RandomNumberGenerator.GetBytes(4));
    private string MediaDescription(WebRtcMediaTrack track,uint ssrc)
    {
        var lines=new List<string>{ $"m={track.Kind} 9 UDP/TLS/RTP/SAVPF {track.Payload}","c=IN IP4 0.0.0.0",
            "a=mid:"+track.Mid,send?"a=sendonly":"a=recvonly","a=rtcp-mux"};
        if(track.Kind=="video")
        {
            lines.Add($"a=rtpmap:{track.Payload} H264/90000");
            lines.Add($"a=fmtp:{track.Payload} level-asymmetry-allowed=1;packetization-mode=1;profile-level-id={track.Profile??"42e01f"}");
            lines.Add($"a=rtcp-fb:{track.Payload} nack");lines.Add($"a=rtcp-fb:{track.Payload} nack pli");
        }
        else
        {
            lines.Add($"a=rtpmap:{track.Payload} opus/48000/2");
            lines.Add($"a=fmtp:{track.Payload} minptime=10;useinbandfec=1;stereo=1");
        }
        if(send)
        {
            lines.Add($"a=ssrc:{ssrc} cname:{cname}");lines.Add($"a=ssrc:{ssrc} msid:{cname} {track.Mid}");
        }
        return string.Join("\r\n",lines)+"\r\n";
    }
    private void Add(WebRtcMediaTrack[] selected)
    {
        lock(gate){if(selection!=null)throw new IOException(I18n.Diagnostic("WebRTC media channels are already set up.", "3316c62d4825"));selection=selected;}
        foreach(var media in selected)
        {
            uint ssrc=Random32();if(ssrc==0)ssrc=1;
            int id=addTrack(connection,MediaDescription(media,ssrc));WebRtcApi.Check(id);
            Register(new(media,id,ssrc,Random32()));
        }
    }
    private void RegisterRemote(int id)
    {
        if(Volatile.Read(ref disposed)!=0)return;
        try
        {
            lock(gate)if(tracks.ContainsKey(id))return;
            byte[] data=new byte[16384];WebRtcApi.Check(trackDescription(id,data,data.Length));
            string sdp=WebRtcApi.String(data);
            string? mid=sdp.Split('\n').Select(line=>line.TrimEnd('\r')).FirstOrDefault(line=>line.StartsWith("a=mid:",StringComparison.Ordinal))?[6..];
            WebRtcMediaTrack? selected;lock(gate)selected=selection?.FirstOrDefault(item=>item.Mid==mid);
            if(send||selected==null)throw new IOException(I18n.Diagnostic("Unexpected WebRTC media channel.", "a70e791b3afd"));
            Register(new(selected,id,0,0));
        }
        catch{Fail("Unexpected WebRTC media channel.");}
    }
    private void Register(Track track)
    {
        lock(gate)
        {
            if(tracks.ContainsKey(track.Id))return;
            if(tracks.Values.Any(value=>value.Media.Mid==track.Media.Mid)||tracks.Count>=Expected)
                throw new IOException(I18n.Diagnostic("Dual WebRTC media channels.", "89d7e856bbb6"));
            tracks.Add(track.Id,track);
        }
        setPointer(track.Id,(nint)1);
        if(send)
        {
            nint nativeName=Marshal.StringToCoTaskMemUTF8(cname);
            try
            {
                var init=new Packetizer{Ssrc=track.Ssrc,Cname=nativeName,PayloadType=(byte)track.Media.Payload,ClockRate=(uint)track.Media.Clock,
                    Sequence=(ushort)RandomNumberGenerator.GetInt32(65536),Timestamp=track.Origin,MaxFragment=1050,NalSeparator=0};
                WebRtcApi.Check((track.Media.Kind=="video"?h264Packetizer:opusPacketizer)(track.Id,ref init));
                WebRtcApi.Check(chainSender(track.Id));WebRtcApi.Check(chainNack(track.Id,512));
            }
            finally{Marshal.FreeCoTaskMem(nativeName);}
        }
        else
        {
            WebRtcApi.Check(track.Media.Kind=="video"?h264Depacketizer(track.Id,1):opusDepacketizer(track.Id));
            WebRtcApi.Check(chainReceiver(track.Id));WebRtcApi.Check(onFrame(track.Id,frameCallback));
        }
        WebRtcApi.Check(api.OnOpen(track.Id,openCallback));WebRtcApi.Check(api.OnClosed(track.Id,closedCallback));
        CheckReady();
    }
    private void CheckReady()
    {
        Track[] current;lock(gate)current=tracks.Values.ToArray();
        if(current.Length==Expected&&current.All(track=>api.IsOpen(track.Id)))ready.TrySetResult(true);
    }
    private void ReceiveFrame(int id,nint data,int length,nint info)
    {
        if(Volatile.Read(ref disposed)!=0||send||!connected.Task.IsCompletedSuccessfully)return;
        bool reserved=false,queued=false;
        try
        {
            Track? track;lock(gate)track=tracks.GetValueOrDefault(id);
            if(track==null||data==0||info==0||length<1||length>(track.Media.Kind=="video"?8*1024*1024:65536))return;
            var frame=Marshal.PtrToStructure<FrameInfo>(info);
            if(frame.PayloadType!=track.Media.Payload)return;
            if(Interlocked.Add(ref queuedBytes,length)>20*1024*1024)
            {Interlocked.Add(ref queuedBytes,-length);Interlocked.Increment(ref gaps);return;}
            reserved=true;
            byte[] bytes=new byte[length];Marshal.Copy(data,bytes,0,length);
            ulong rtp=0,ntp=0;if(syncTimestamp(id,out rtp,out ntp)<0){rtp=0;ntp=0;}
            var value=new Frame(track.Media.Kind,frame.Timestamp,rtp,ntp,Stopwatch.GetTimestamp(),bytes);
            queued=frames.Writer.TryWrite(value);
            if(!queued)Interlocked.Increment(ref gaps);
        }
        catch(Exception error)when(error is not OutOfMemoryException){Interlocked.Increment(ref gaps);}
        finally{if(reserved&&!queued)Interlocked.Add(ref queuedBytes,-length);}
    }
    internal async Task<string> Local(bool offer,CancellationToken token)
    {
        if(offer)Add(WebRtcMediaSdp.Defaults(video,audio));
        using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(token,stop.Token);
        WebRtcApi.Check(api.LocalDescription(connection,offer?"offer":"answer"));
        await gather.Task.WaitAsync(TimeSpan.FromSeconds(20),lifetime.Token).ConfigureAwait(false);
        byte[] buffer=new byte[65536];WebRtcApi.Check(api.GetDescription(connection,buffer,buffer.Length));
        string sdp=WebRtcApi.String(buffer);_=WebRtcMediaSdp.Validate(sdp,link,link.Address,false,send,video,audio);return sdp;
    }
    internal void Remote(string sdp,bool offered)
    {
        link.RequireAvailable();
        var parsed=WebRtcMediaSdp.Validate(sdp,link,peer,true,send,video,audio);
        if(send&&parsed.Tracks.FirstOrDefault(track=>track.Kind=="video")?.Profile is string profile)
        {
            int level=Convert.ToInt32(profile[4..],16);
            maximumHeight=level>=40?1080:level>=31?720:480;
        }
        if(offered)Add(parsed.Tracks);
        else
        {
            WebRtcMediaTrack[] configured;lock(gate)configured=selection??[];
            if(parsed.Tracks.Length!=configured.Length||parsed.Tracks.Any(track=>!configured.Any(item=>item.Kind==track.Kind&&item.Mid==track.Mid&&item.Payload==track.Payload)))
                throw new IOException(I18n.Diagnostic("WebRTC response has changed the negotiated media channels.", "b574f1b39cfa"));
        }
        WebRtcApi.Check(api.RemoteDescription(connection,sdp,offered?"offer":"answer"));
    }
    internal async Task Ready(CancellationToken token)
    {
        using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(token,stop.Token);
        await connected.Task.WaitAsync(TimeSpan.FromSeconds(45),lifetime.Token).ConfigureAwait(false);
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(20),lifetime.Token).ConfigureAwait(false);
        byte[] local=new byte[2048],remote=new byte[2048];
        WebRtcApi.Check(api.CandidatePair(connection,local,local.Length,remote,remote.Length));
        if(!WebRtcSdp.Candidate(WebRtcApi.String(local)).GetAddressBytes().AsSpan().SequenceEqual(link.Address.GetAddressBytes())||
            !link.IsPeer(WebRtcSdp.Candidate(WebRtcApi.String(remote)),peer))throw new IOException(I18n.Diagnostic("WebRTC media connection has chosen a different address pair.", "ef7b6bb073a7"));
        if(!send)RequestKeyframe();
    }
    internal void RequestKeyframe()
    {
        Track? videoTrack;lock(gate)videoTrack=tracks.Values.FirstOrDefault(track=>track.Media.Kind=="video");
        if(videoTrack!=null&&api.IsOpen(videoTrack.Id))_=requestKeyframe(videoTrack.Id);
    }
    internal async Task<Frame> Read(CancellationToken token)
    {
        using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(token,stop.Token);
        try
        {
            var frame=await frames.Reader.ReadAsync(lifetime.Token).ConfigureAwait(false);
            Interlocked.Add(ref queuedBytes,-frame.Data.Length);return frame;
        }
        catch(OperationCanceledException)when(!token.IsCancellationRequested&&Volatile.Read(ref failure)!=null)
        {throw new IOException(Volatile.Read(ref failure));}
    }
    internal void Send(string kind,long milliseconds,byte[] data,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();stop.Token.ThrowIfCancellationRequested();link.RequireAvailable();
        Track track;lock(gate)track=tracks.Values.Single(item=>item.Media.Kind==kind);
        if(!api.IsOpen(track.Id))throw new IOException(I18n.Diagnostic("WebRTC media channel has been closed.", "6d8ecb855649"));
        uint timestamp=unchecked(track.Origin+(uint)((Int128)milliseconds*track.Media.Clock/1000));
        WebRtcApi.Check(setTimestamp(track.Id,timestamp));WebRtcApi.Check(api.Send(track.Id,data,data.Length));
    }
    public ValueTask DisposeAsync()
    {
        if(Interlocked.Exchange(ref disposed,1)==0)
        {
            stop.Cancel();frames.Writer.TryComplete();
            Track[] current;lock(gate){current=tracks.Values.ToArray();tracks.Clear();}
            foreach(var track in current)_=deleteTrack(track.Id);
            _=api.ClosePeer(connection);_=api.DeletePeer(connection);stop.Dispose();
            GC.KeepAlive(stateCallback);GC.KeepAlive(gatherCallback);GC.KeepAlive(trackCallback);GC.KeepAlive(channelCallback);
            GC.KeepAlive(openCallback);GC.KeepAlive(closedCallback);GC.KeepAlive(frameCallback);
        }
        return ValueTask.CompletedTask;
    }
}
