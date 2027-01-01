using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;

namespace MultiTunnelDL.Core;

// Authenticated AirPlay 2 realtime audio. Media is decoded locally and sent in
// independently authenticated PCM packets; the peer never receives a file URL.
internal sealed partial class AirPlayAudioSession:ITheaterRelay
{
    private const int DefaultLatencyFrames=66150;
    private readonly AirPlaySendAudioFormat format;
    private readonly byte[]? aacSilence;
    private int SampleRate=>format.Rate;
    private int FramesPerPacket=>format.Frames;
    private int PacketBytes=>format.PacketBytes;
    private const int BacklogLength=512;
    private readonly AirPlayHapTransport? control,events;
    private readonly RaopLegacyControl? legacy;
    private readonly RaopLegacyCodec? legacyCodec;
    private readonly uint streamConnectionId;
    private readonly int latencyFrames,bufferedLeadFrames;
    private readonly AirPlayGroupAnchor? initialGroup;
    private readonly IDisposable timing;
    private readonly AirPlayPtpMaster? ptp;
    private readonly Socket audio,feedback;
    private readonly CancellationTokenSource lifetime;
    private Process? decoder;
    private Func<CancellationToken,Task<byte[]?>>? aacReader;
    private Task? decoderError;
    private Task? volumeWorker;
    private readonly string executable;
    private readonly int audioStream;
    private readonly double? duration;
    private readonly FileStream original;
    private readonly string session;
    private readonly Func<bool> allowed;
    private readonly ChaCha20Poly1305? cipher;
    private readonly Task timerWorker,eventWorker,streamWorker;
    private readonly TaskCompletionSource firstPacket=new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly object closeGate=new(),packetGate=new();
    private readonly SemaphoreSlim controlGate=new(1,1);
    private readonly SemaphoreSlim resendGate=new(1,1);
    private sealed record AudioCommand(string Name,double? Position,int? Volume,CancellationToken Caller,TaskCompletionSource<bool> Completion,AirPlayGroupAnchor? GroupAnchor=null);
    private readonly Channel<AudioCommand> commands=Channel.CreateBounded<AudioCommand>(new BoundedChannelOptions(8)
        {SingleReader=true,SingleWriter=false,FullMode=BoundedChannelFullMode.Wait});
    private readonly (ushort Sequence,byte[]? Packet)[] backlog=new (ushort,byte[]?)[BacklogLength];
    private Task? closing;
    private int stopped;
    private string status="starting";
    private long bytes;
    private long positionFrames;
    private int volume=-1;
    public Uri Address{get;}
    public string Revision{get;}=Guid.NewGuid().ToString("N");
    public DateTimeOffset Until{get;}=DateTimeOffset.UtcNow.AddHours(4);
    public bool Active=>Volatile.Read(ref stopped)==0 && !lifetime.IsCancellationRequested;
    internal long Bytes=>Interlocked.Read(ref bytes);
    internal string Status=>Volatile.Read(ref status);
    internal string ClockProtocol=>ptp==null?"NTP":"PTP";
    internal string Mode=>legacyCodec?.Mode??format.Mode;
    internal string FormatLabel=>legacyCodec?.Mode switch{"raop1-pcm"=>"PCM · 44,1 kHz","raop1-rsa" or "raop1-alac"=>"ALAC · 44,1 kHz",_=>format.Label};
    internal bool FairPlayAuthenticated{get;private init;}
    internal double PositionSeconds=>Math.Min(duration??double.MaxValue,Interlocked.Read(ref positionFrames)/(double)SampleRate);
    internal double? DurationSeconds=>duration;
    internal int? VolumePercent=>Volatile.Read(ref volume) is int value&&value>=0?value:null;

    private AirPlayAudioSession(Uri address,string session,AirPlayHapTransport? control,AirPlayHapTransport? events,
        IDisposable timing,AirPlayPtpMaster? ptp,Socket audio,Socket feedback,Process decoder,FileStream original,byte[]? key,
        Func<bool> allowed,CancellationTokenSource lifetime,Task timerWorker,Task eventWorker,ushort sequence,uint timestamp,
        string executable,int audioStream,double? duration,RaopLegacyControl? legacy=null,RaopLegacyCodec? legacyCodec=null,
        int latencyFrames=DefaultLatencyFrames,AirPlaySendAudioFormat? negotiated=null,byte[]? aacSilence=null,TrackMetadata? metadata=null,int bufferedLeadFrames=0,AirPlayMediaRemote? mediaRemote=null,AirPlayGroupAnchor? initialGroup=null)
    {
        Address=address;this.session=session;this.control=control;this.events=events;this.timing=timing;this.ptp=ptp;
        this.audio=audio;this.feedback=feedback;this.decoder=decoder;this.original=original;this.allowed=allowed;
        this.lifetime=lifetime;this.timerWorker=timerWorker;this.eventWorker=eventWorker;
        this.executable=executable;this.audioStream=audioStream;this.duration=duration;
        this.legacy=legacy;this.legacyCodec=legacyCodec;this.latencyFrames=latencyFrames;format=negotiated??AirPlaySendAudioFormat.Pcm;this.aacSilence=aacSilence;nowPlaying=metadata;this.bufferedLeadFrames=bufferedLeadFrames;
        streamConnectionId=control?.StreamConnectionId??BinaryPrimitives.ReadUInt32BigEndian(RandomNumberGenerator.GetBytes(4));
        cipher=key==null?null:new(key);
        decoderError=decoder.StandardError.BaseStream.CopyToAsync(Stream.Null,lifetime.Token);
        this.mediaRemote=mediaRemote;this.initialGroup=initialGroup;
        mediaRemoteWorker=mediaRemote==null?null:PublishMediaRemote(lifetime.Token);
        streamWorker=Run(sequence,timestamp);
    }
    internal static async Task<AirPlayAudioSession> Open(Service service,string session,IPAddress adapter,IPAddress receiver,
        string source,string ffmpeg,TheaterMediaInspection inspection,TheaterMediaPlan plan,string sample,long modified,
        bool usePtp,long? advertisedFormats,long? advertisedBufferedFormats,Func<bool> allowed,CancellationToken owner,CancellationToken token,AirPlayGroupAnchor? initialGroup=null)
    {
        OfflineTestGuard.RequireLive("AirPlay-Audiowiedergabe");
        var format=AirPlaySendAudioFormat.Find(plan.Mode);
        if(service.AirPlayPairing==null||!allowed()||format==null||!format.Available(advertisedFormats,advertisedBufferedFormats,usePtp)||!plan.CanPlay||!inspection.Probed||
            !inspection.Streams.Any(stream=>stream.Kind=="audio" && stream.Index==plan.AudioStream))
            throw new FormatException(I18n.Diagnostic("Select a tested audio track and a paired AirPlay device.", "016cb2fb69c2"));
        var address=AirPlayRenderer.Address(service.Url);
        if(!IPAddress.Parse(address.IdnHost).Equals(receiver) || !TunerConfig.PrivateAddress(adapter) ||
            !TunerConfig.PrivateAddress(receiver) || adapter.Equals(receiver))
            throw new FormatException(I18n.Diagnostic("The confirmed AirPlay home net addresses have been changed.", "72f54c8ccf87"));
        string executable=MediaMuxer.LocalExecutable(ffmpeg);
        if(executable=="")throw new FormatException(I18n.Diagnostic("FFmpeg for audio output.", "677ace5fca55"));
        var lifetime=CancellationTokenSource.CreateLinkedTokenSource(owner);
        lifetime.CancelAfter(TimeSpan.FromHours(4));
        AirPlayHapTransport? control=null,events=null;
        IDisposable? timing=null;
        AirPlayPtpMaster? ptp=null;
        Socket? audio=null,feedback=null;
        FileStream? original=null;
        Process? decoder=null;
        Task? timerTask=null,eventTask=null;
        AirPlayAudioSession? result=null;
        byte[] key=[];
        bool success=false;
        try
        {
            using var setup=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token,token);
            setup.CancelAfter(TimeSpan.FromSeconds(35));
            var ct=setup.Token;
            byte[]? silence=format.Aac&&!format.Buffered?await AacSilence(executable,format,ct).ConfigureAwait(false):null;
            original=LocalShareFiles.Open(source,true);
            if(original.Length!=inspection.Bytes || File.GetLastWriteTimeUtc(original.Name).Ticks!=modified ||
                LocalShareFiles.SampleSha256(original)!=sample || !allowed())
                throw new IOException(I18n.Diagnostic("The checked media file or output service has been changed.", "4eb6d4b03b53"));
            control=await AirPlayHap.Verify(service,session,ct,adapter,audioKey:true).ConfigureAwait(false);
            key=control.TakeAudioSecret();
            bool fairPlay=await AirPlayFairPlaySender.Authenticate(service,control,session,allowed,ct).ConfigureAwait(false);
            byte[] currentInfo=await control.Rtsp("GET","/info",session,ct,allowUnavailable:true).ConfigureAwait(false);
            string model=AirPlayRenderer.ReportedModel(currentInfo);
            if(format.Mode!="raop"||advertisedFormats.HasValue)
            {
                var currentFormats=AirPlayRenderer.AudioFormats(currentInfo,format.Buffered?103:96);
                if(format.Buffered?!format.Available(null,currentFormats,usePtp):currentFormats.HasValue&&!format.Available(currentFormats))throw new IOException(I18n.Diagnostic("The AirPlay receiver no longer reports the selected sound version.", "181f83d65aa6"));
            }

            TrackMetadata metadata=TrackInformation(inspection,original.Name,ct);
            var link=LocalLink.Select(adapter.ToString());receiver=link.Peer(receiver.ToString());
            feedback=Bind(link);
            audio=Bind(link,format.Buffered);
            var identity=SHA256.HashData(Encoding.UTF8.GetBytes(service.AirPlayPairing.ControllerId));
            identity[0]=(byte)((identity[0]&0xFC)|2);
            string identifier=string.Join(':',identity.Take(6).Select(value=>value.ToString("X2",CultureInfo.InvariantCulture)));
            string sessionUuid=Guid.NewGuid().ToString("D").ToUpperInvariant(),groupUuid=initialGroup?.GroupId??Guid.NewGuid().ToString("D").ToUpperInvariant();
            string timingId=Guid.NewGuid().ToString("D").ToUpperInvariant();
            AirPlayMediaRemote? mrp=AirPlayMediaRemote.Supported(model)?new(identifier,sessionUuid,usePtp?groupUuid:null):null;
            Dictionary<string,object>? timingPeer=null;
            var initial=new Dictionary<string,object>
            {
                ["deviceID"]=identifier,["macAddress"]=identifier,["sessionUUID"]=sessionUuid,
                ["name"]="MultiTunnelDL",["model"]="Windows",
                ["osName"]="Windows",["osVersion"]=Environment.OSVersion.Version.ToString(),
                ["senderSupportsRelay"]=false,["statsCollectionEnabled"]=false
            };
            if(usePtp)
            {
                ptp=new(link,receiver,identity);timing=ptp;
                initial["timingProtocol"]="PTP";initial["timingPort"]=0;
                timingPeer=TimingPeer(timingId,adapter,ptp.Identity);
                initial["timingPeerInfo"]=timingPeer;initial["timingPeerList"]=new object[]{timingPeer};
                initial["groupUUID"]=groupUuid;initial["groupContainsGroupLeader"]=false;
                if(mrp!=null&&model.StartsWith("AudioAccessory",StringComparison.OrdinalIgnoreCase))
                {initial["senderSupportsRelay"]=true;initial["isMultiSelectAirPlay"]=true;}
                timerTask=ptp.Run(lifetime.Token);
            }
            else
            {
                var ntp=new AirPlayTiming(link,receiver);timing=ntp;
                initial["timingProtocol"]="NTP";initial["timingPort"]=ntp.Port;
                timerTask=ntp.Run(lifetime.Token);
            }
            var firstSetup=AirPlayPlist.WriteBinary(initial);
            byte[] initialResponse=await control.Rtsp("SETUP",null,session,ct,firstSetup).ConfigureAwait(false);
            var reply=AirPlayPlist.Binary(initialResponse);
            if(!int.TryParse(reply.GetValueOrDefault("eventPort"),NumberStyles.None,CultureInfo.InvariantCulture,out int eventPort) ||
                eventPort is <1 or >65535)throw new IOException(I18n.Diagnostic("AirPlay does not report a valid event channel.", "c071409ec6c2"));
            for(int attempt=0;attempt<5;attempt++)
            {
                if(!allowed())throw new OperationCanceledException(I18n.Diagnostic("The audio output was revoked.", "348f6eab79f8"));
                try{events=await control.EventChannel(eventPort,ct).ConfigureAwait(false);break;}
                catch(SocketException)when(attempt<4){await Task.Delay(350,ct).ConfigureAwait(false);}
            }
            if(events==null)throw new IOException(I18n.Diagnostic("The AirPlay event channel is not accessible.", "192a02237e10"));
            eventTask=events.ReadEvents(lifetime.Token,body=>Volatile.Read(ref result)?.ReceiveMediaRemote(body));
            if(usePtp)
            {
                bool extended=AirPlayPlist.ReadObject(initialResponse).ContainsKey("timingPeerInfo");
                if(extended)
                {
                    var peers=AirPlayPlist.WriteBinaryArray([timingPeer!,TimingPeer(Guid.NewGuid().ToString("D"),receiver,null)]);
                    try{await control.Rtsp("SETPEERSX",null,session,ct,peers).ConfigureAwait(false);}
                    catch(AirPlayResponseException error)when(error.Status is 400 or 404 or 405 or 501){extended=false;}
                }
                if(!extended)
                {
                    var peers=AirPlayPlist.WriteBinaryArray([receiver.ToString(),adapter.ToString()]);
                    try{await control.Rtsp("SETPEERS",null,session,ct,peers).ConfigureAwait(false);}
                    catch(AirPlayResponseException error)when(error.Status is 404 or 405 or 501){}
                }
            }
            var descriptor=new Dictionary<string,object>
            {
                ["audioFormat"]=format.Mask,["audioMode"]="default",["controlPort"]=((IPEndPoint)feedback.LocalEndPoint!).Port,
                ["ct"]=format.Compression,["isMedia"]=true,["shk"]=key,["spf"]=format.Frames,["sr"]=format.Rate,
                ["type"]=format.Buffered?103:96,["supportsDynamicStreamID"]=false,["streamConnectionID"]=control.StreamConnectionId
            };
            if(!format.Buffered){descriptor["latencyMax"]=format.Rate*2;descriptor["latencyMin"]=format.Rate/4;}
            bool recorded=false;
            if(format.Buffered)
            {
                try{await control.Rtsp("RECORD",null,session,ct).ConfigureAwait(false);recorded=true;}
                catch(AirPlayResponseException error)when(error.Status is 400 or 405 or 455 or 461 or 501){}
            }
            byte[] streamSetup=AirPlayPlist.WriteBinary(new Dictionary<string,object>{["streams"]=new object[]{descriptor}});
            (int controlPort,int dataPort) ports;int leadFrames=0;
            try
            {
                byte[] response=await control.Rtsp("SETUP",null,session,ct,streamSetup).ConfigureAwait(false);
                ports=format.Buffered?(0,0):AirPlayPlist.StreamPorts(response);
                if(format.Buffered)
                {
                    var confirmed=AirPlayReceiveProtocol.Streams(AirPlayPlist.ReadObject(response));
                    if(confirmed.Length!=1||AirPlayReceiveProtocol.Integer(confirmed[0],"type")!=103)
                        throw new IOException(I18n.Diagnostic("The AirPlay receiver has not confirmed a buffered audio channel.", "26bbc406a653"));
                    long dataPort=AirPlayReceiveProtocol.Integer(confirmed[0],"dataPort"), controlPort=AirPlayReceiveProtocol.Integer(confirmed[0],"controlPort");
                    if(dataPort is <1 or >65535||controlPort is <0 or >65535)throw new IOException(I18n.Diagnostic("Invalid AirPlay buffer port.", "f3cff7ba126f"));
                    ports=((int)controlPort,(int)dataPort);
                    long capacity=AirPlayReceiveProtocol.Integer(confirmed[0],"audioBufferSize",1024*1024);
                    int packetLimit=format.Aac?8256:format.PacketBytes+128;
                    if(capacity<packetLimit*2L||capacity>128*1024*1024L)throw new IOException(I18n.Diagnostic("Invalid AirPlay audio buffer.", "adc7f4e17cb4"));
                    leadFrames=(int)Math.Min(format.Rate*3/2L,Math.Max(format.Frames,capacity/packetLimit*format.Frames/2));
                }
            }
            finally{CryptographicOperations.ZeroMemory(streamSetup);}
            if(!allowed() || eventTask.IsCompleted || timerTask.IsCompleted)
                throw new IOException(I18n.Diagnostic("The AirPlay audio connection has been terminated.", "b156d19b2171"));
            await audio.ConnectAsync(new IPEndPoint(receiver,ports.dataPort),ct).ConfigureAwait(false);
            if(ports.controlPort>0)await feedback.ConnectAsync(new IPEndPoint(receiver,ports.controlPort),ct).ConfigureAwait(false);
            ushort sequence=BinaryPrimitives.ReadUInt16BigEndian(RandomNumberGenerator.GetBytes(2));
            uint timestamp=BinaryPrimitives.ReadUInt32BigEndian(RandomNumberGenerator.GetBytes(4));
            if(format.Buffered)
            {
                if(!recorded)await control.Rtsp("RECORD",null,session,ct).ConfigureAwait(false);
            }
            else
            {
                await control.Rtsp("RECORD",null,session,ct,start:(sequence,timestamp)).ConfigureAwait(false);
                await control.Rtsp("FLUSH",null,session,ct,start:(sequence,timestamp)).ConfigureAwait(false);
            }
            decoder=StartDecoder(executable,original.Name,plan.AudioStream!.Value,format:format);
            result=new(address,session,control,events,timing,ptp,audio,feedback,decoder,original,key,allowed,lifetime,
                timerTask,eventTask,sequence,timestamp,executable,plan.AudioStream.Value,inspection.Seconds,
                latencyFrames:format.Buffered?0:format.Rate*3/2,negotiated:format,aacSilence:silence,metadata:metadata,bufferedLeadFrames:leadFrames,mediaRemote:mrp,initialGroup:initialGroup){FairPlayAuthenticated=fairPlay};
            await result.firstPacket.Task.WaitAsync(ct).ConfigureAwait(false);
            if(!result.Active || !allowed())throw new IOException(I18n.Diagnostic("The AirPlay audio connection has been terminated.", "b156d19b2171"));
            success=true;
            return result;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            if(!success)
            {
                if(result!=null)await result.DisposeAsync().ConfigureAwait(false);
                else
                {
                    await lifetime.CancelAsync().ConfigureAwait(false);
                    StopDecoder(decoder);decoder?.Dispose();original?.Dispose();
                    audio?.Dispose();feedback?.Dispose();events?.Dispose();timing?.Dispose();control?.Dispose();
                    if(timerTask!=null)await timerTask.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                    if(eventTask!=null)await eventTask.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                    lifetime.Dispose();
                }
            }
        }
    }

    private static Socket Bind(LocalLink link,bool stream=false)
    {
        var socket=link.NewSocket(stream?SocketType.Stream:SocketType.Dgram,stream?ProtocolType.Tcp:ProtocolType.Udp);
        try{socket.ExclusiveAddressUse=true;if(stream){socket.NoDelay=true;socket.SendBufferSize=65536;}socket.Bind(new IPEndPoint(link.Address,0));return socket;}
        catch{socket.Dispose();throw;}
    }
    private static Dictionary<string,object> TimingPeer(string id,IPAddress address,ulong? clock)
    {
        var peer=new Dictionary<string,object>
        {
            ["ID"]=id,["Addresses"]=new object[]{address.ToString()},["DeviceType"]=0,
            ["SupportsClockPortMatchingOverride"]=false
        };
        if(clock.HasValue)peer["ClockID"]=clock.Value;
        return peer;
    }

    private static Process StartDecoder(string executable,string file,int stream,double position=0,AirPlaySendAudioFormat? format=null)
    {
        var info=new ProcessStartInfo(executable)
        {
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,
            WorkingDirectory=Path.GetDirectoryName(file)!
        };
        foreach(string option in new[]{"-hide_banner","-nostdin","-loglevel","error","-protocol_whitelist","file,pipe",
            "-format_whitelist","mov,mpegts,matroska,webm,aac,mp3,flac,ogg,wav,avi,mpeg,asf,aiff,ac3,eac3"})info.ArgumentList.Add(option);
        if(position>0)
        {
            info.ArgumentList.Add("-ss");info.ArgumentList.Add(position.ToString("0.######",CultureInfo.InvariantCulture));
        }
        format??=AirPlaySendAudioFormat.Pcm;
        foreach(string option in new[]{"-i",file,"-map","0:"+stream.ToString(CultureInfo.InvariantCulture),"-vn","-sn","-dn","-ac","2","-ar",
            format.Rate.ToString(CultureInfo.InvariantCulture)})info.ArgumentList.Add(option);
        string[] codec=format.Aac?format.EncoderOptions():
            ["-c:a",format.Bits==24?"pcm_s24be":"pcm_s16be","-f",format.Bits==24?"s24be":"s16be","pipe:1"];
        foreach(string option in codec)info.ArgumentList.Add(option);
        return ManagedHelperProcess.Start(info,"FFmpeg could not be started for AirPlay.");
    }
    private static async Task<byte[]> AacSilence(string executable,AirPlaySendAudioFormat format,CancellationToken token)
    {
        var info=new ProcessStartInfo(executable)
        {
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,
            WorkingDirectory=Path.GetDirectoryName(executable)!
        };
        foreach(string argument in new[]{"-hide_banner","-nostdin","-loglevel","error","-f","lavfi","-i",
            "anullsrc=r="+format.Rate.ToString(CultureInfo.InvariantCulture)+":cl=stereo",
            "-t","0.10"})info.ArgumentList.Add(argument);
        foreach(string argument in format.EncoderOptions())info.ArgumentList.Add(argument);
        using var process=ManagedHelperProcess.Start(info,"FFmpeg could not generate the local AAC silence.");
        var errors=process.StandardError.BaseStream.CopyToAsync(Stream.Null,token);
        try
        {
            byte[]? last=null;int count=0;
            var read=format.AacReader(process.StandardOutput.BaseStream);
            while(await read(token).ConfigureAwait(false) is {} packet)
            {
                if(++count>16)throw new IOException(I18n.Diagnostic("Too many packages in the AAC silent buffer.", "0e4de67abb81"));
                last=packet;
            }
            await process.WaitForExitAsync(token).ConfigureAwait(false);
            await errors.ConfigureAwait(false);
            return process.ExitCode==0&&last!=null?last:throw new IOException(format.Eld?I18n.Diagnostic("AAC-ELD requires an FFmpeg installation with libfdk_aac and ELD frame support.", "9f8f85201e93"):I18n.Diagnostic("The local AAC silence could not be coded.", "7e7adfdf49c3"));
        }
        finally{StopDecoder(process);await errors.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);}
    }
    private static void StopDecoder(Process? process)
    {
        if(process==null)return;
        try{if(!process.HasExited)process.Kill(entireProcessTree:true);}
        catch(Exception e)when(e is InvalidOperationException or System.ComponentModel.Win32Exception){}
    }
    private bool Permitted()
    {
        if(lifetime.IsCancellationRequested||Volatile.Read(ref remoteStopRequested)!=0)return false;
        try{return allowed();}
        catch(Exception e)when(e is IOException or FormatException or UnauthorizedAccessException or InvalidOperationException){return false;}
    }

    private byte[] Encode(ReadOnlySpan<byte> input,ushort seq,uint time,uint ssrc,ulong counter,bool marker=false)
    {
        if(legacyCodec!=null)return legacyCodec.Packet(input,seq,time,ssrc,marker||counter==0);
        byte[]? alac=format.Alac?RaopLegacyCodec.AlacFrame(input,format.Frames,format.Bits):null;
        ReadOnlySpan<byte> payload=alac==null?input:alac;
        var packet=new byte[12+payload.Length+16+8];
        packet[0]=0x80;packet[1]=(byte)((format.Buffered?103:96)|((marker||counter==0)?128:0));
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(2),seq);
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(4),time);
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(8),ssrc);
        Span<byte> nonce=stackalloc byte[12];nonce.Clear();
        BinaryPrimitives.WriteUInt64LittleEndian(nonce[4..],counter);
        cipher!.Encrypt(nonce,payload,packet.AsSpan(12,payload.Length),packet.AsSpan(12+payload.Length,16),packet.AsSpan(4,8));
        nonce[4..].CopyTo(packet.AsSpan(packet.Length-8));
        return packet;
    }
    private async Task Sync(uint time,bool first,CancellationToken token)
    {
        var packet=new byte[ptp==null?20:28];packet[0]=first?(byte)0x90:(byte)0x80;packet[1]=ptp==null?(byte)0xD4:(byte)0xD7;packet[3]=7;
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(4),unchecked(time-(uint)latencyFrames));
        if(ptp==null)AirPlayTiming.WriteTimestamp(packet.AsSpan(8),DateTimeOffset.UtcNow);
        else
        {
            BinaryPrimitives.WriteUInt64BigEndian(packet.AsSpan(8),(ulong)ptp.Nanoseconds);
            BinaryPrimitives.WriteUInt64BigEndian(packet.AsSpan(20),ptp.Identity);
        }
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(16),time);
        await feedback.SendAsync(packet,SocketFlags.None,token).ConfigureAwait(false);
    }
    private async Task Resend(CancellationToken token)
    {
        var request=new byte[64];
        long second=-1;int sent=0;
        while(!token.IsCancellationRequested)
        {
            int size=await feedback.ReceiveAsync(request,SocketFlags.None,token).ConfigureAwait(false);
            if(size!=8 || (request[0]&0xC0)!=0x80 || (request[1]&0x7F)!=0x55 || !Permitted())continue;
            ushort first=BinaryPrimitives.ReadUInt16BigEndian(request.AsSpan(4));
            int count=BinaryPrimitives.ReadUInt16BigEndian(request.AsSpan(6));
            if(count is <1 or >64)continue;
            long current=Environment.TickCount64/1000;
            if(current!=second){second=current;sent=0;}
            await resendGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                for(int i=0;i<count && sent<128;i++)
                {
                    ushort sequence=unchecked((ushort)(first+i));
                    byte[]? packet;
                    lock(packetGate)
                    {
                        var entry=backlog[sequence%BacklogLength];
                        packet=entry.Sequence==sequence?entry.Packet:null;
                    }
                    if(packet==null || !Permitted())continue;
                    var reply=new byte[4+packet.Length];reply[0]=0x80;reply[1]=0xD6;
                    if(legacy!=null)BinaryPrimitives.WriteUInt16BigEndian(reply.AsSpan(2),sequence);
                    else request.AsSpan(2,2).CopyTo(reply.AsSpan(2));
                    packet.CopyTo(reply,4);
                    await feedback.SendAsync(reply,SocketFlags.None,token).ConfigureAwait(false);
                    sent++;
                }
            }
            finally{resendGate.Release();}
        }
    }
    private async Task ControlRequest(string method,string? path,CancellationToken token,byte[]? body=null,
        bool unavailable=false,(ushort Sequence,uint Timestamp)? start=null,string contentType="application/x-apple-binary-plist")
    {
        await controlGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            if(legacy!=null)
                await legacy.Request(method,timeout.Token,body,contentType,start).ConfigureAwait(false);
            else
            {
                try{await control!.Rtsp(method,path,session,timeout.Token,body,unavailable,start,contentType).ConfigureAwait(false);}
                catch(Exception error)when(error is not AirPlayResponseException && error is (IOException or OperationCanceledException or CryptographicException or SocketException))
                {control?.Dispose();throw;}
            }
        }
        finally{controlGate.Release();}
    }
    private async Task KeepAlive(CancellationToken token)
    {
        while(Permitted() && !timerWorker.IsCompleted && !eventWorker.IsCompleted)
        {
            await Task.Delay(legacy==null?2000:20000,token).ConfigureAwait(false);
            if(!Permitted())break;
            if(legacy!=null)await ControlRequest("OPTIONS",null,token).ConfigureAwait(false);
            else await ControlRequest("POST","/feedback",token,unavailable:true).ConfigureAwait(false);
        }
        if(!token.IsCancellationRequested)throw new IOException(I18n.Diagnostic("AirPlay control channel has been terminated.", "eda7b2fa0cd9"));
    }
    internal async Task<bool> Command(string name,double? position,int? requestedVolume,CancellationToken token,AirPlayGroupAnchor? groupAnchor=null)
    {
        if(!Active||!Permitted())throw new IOException(I18n.Diagnostic("The AirPlay audio output is finished.", "6813141076c2"));
        if(name=="volume")
        {
            if(requestedVolume is not (>=0 and <=100)||position.HasValue)throw new FormatException(I18n.Diagnostic("Choose volume between 0 and 100.", "7aacb552a990"));
        }
        else if(name is not ("pause" or "resume" or "seek")||requestedVolume.HasValue||
            (name=="seek"?(position is not double seconds||!double.IsFinite(seconds)||seconds<0||seconds>604800||
                duration is not double length||seconds>=length):position.HasValue))
            throw new FormatException(I18n.Diagnostic("Check the AirPlay audio control and playback position.", "08c6d6317ec9"));
        if(groupAnchor!=null&&(!format.Buffered||name!="seek"))throw new FormatException(I18n.Diagnostic("Group time anchors require buffered AirPlay audio and a common position.", "3ecb09fd1281"));
        var command=new AudioCommand(name,position,requestedVolume,token,new(TaskCreationOptions.RunContinuationsAsynchronously),groupAnchor);
        try
        {
            using var linked=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
            await commands.Writer.WriteAsync(command,linked.Token).ConfigureAwait(false);
            return await command.Completion.Task.WaitAsync(linked.Token).ConfigureAwait(false);
        }
        catch(ChannelClosedException){throw new IOException(I18n.Diagnostic("The AirPlay audio output is finished.", "6813141076c2"));}
    }
    private async Task SetVolume(AudioCommand command,CancellationToken token,Task? previous)
    {
        if(previous!=null)await previous.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        if(command.Caller.IsCancellationRequested){command.Completion.TrySetCanceled(command.Caller);return;}
        int requested=command.Volume!.Value;
        double decibels=requested==0?-144:-30+requested*.3;
        byte[] body=Encoding.ASCII.GetBytes("volume: "+decibels.ToString("0.000000",CultureInfo.InvariantCulture)+"\r\n");
        try
        {
            await ControlRequest("SET_PARAMETER",null,token,body,contentType:"text/parameters").ConfigureAwait(false);
            Volatile.Write(ref volume,requested);
            command.Completion.TrySetResult(true);
        }
        catch(AirPlayResponseException error){command.Completion.TrySetException(error);}
        catch(Exception error)
        {
            command.Completion.TrySetException(error);
            await lifetime.CancelAsync().ConfigureAwait(false);
        }
    }
    private async Task Flush(ushort sequence,uint timestamp,CancellationToken token)
    {
        await resendGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await ControlRequest("FLUSH",null,token,start:(sequence,timestamp)).ConfigureAwait(false);
            lock(packetGate)Array.Clear(backlog);
        }
        finally{resendGate.Release();}
    }
    private async Task CloseDecoder()
    {
        var process=decoder;var stderr=decoderError;
        decoder=null;decoderError=null;aacReader=null;
        if(process==null)return;
        StopDecoder(process);
        try
        {
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch(Exception error)when(error is InvalidOperationException or OperationCanceledException or System.ComponentModel.Win32Exception){}
        finally
        {
            process.Dispose();
            if(stderr!=null)await stderr.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }
    private void RestartDecoder(double position)
    {
        if(!Permitted())throw new OperationCanceledException(I18n.Diagnostic("AirPlay audio output has been terminated.", "d8ed7344839d"));
        decoder=StartDecoder(executable,original.Name,audioStream,position,format);
        decoderError=decoder.StandardError.BaseStream.CopyToAsync(Stream.Null,lifetime.Token);
    }
    private async Task Transmit(ushort seq,uint timestamp,CancellationToken token)
    {
        var pcm=new byte[PacketBytes];
        int silentPackets=(latencyFrames+FramesPerPacket-1)/FramesPerPacket;
        ulong counter=0;long frames=0,lastSync=-SampleRate,lastInfo=-SampleRate*5L,origin=0,sourceFrames=0,pacingBase=0;
        var clock=new Stopwatch();
        bool eof=false,paused=false,marker=true;
        while(Permitted())
        {
            AudioCommand? command=null;
            if(commands.Reader.TryRead(out var queued))command=queued;
            if(command!=null)
            {
                if(command.Name=="toggle")command=command with{Name=paused?"resume":"pause"};
                if(command.Caller.IsCancellationRequested){command.Completion.TrySetCanceled(command.Caller);continue;}
                try
                {
                    if(command.Name=="volume")
                    {
                        volumeWorker=SetVolume(command,token,volumeWorker);
                        continue;
                    }
                    if(command.Name=="pause"&&paused||command.Name=="resume"&&!paused)
                    {command.Completion.TrySetResult(true);continue;}
                    if(command.Name=="seek"&&paused)
                    {
                        Interlocked.Exchange(ref positionFrames,checked((long)Math.Round(command.Position!.Value*SampleRate)));
                        SignalMediaRemote();
                        command.Completion.TrySetResult(true);
                        continue;
                    }
                    if(command.Name is "pause" or "resume" or "seek")
                    {
                        await Flush(seq,timestamp,token).ConfigureAwait(false);
                        await CloseDecoder().ConfigureAwait(false);
                    }
                    long target=command.Name=="seek"?checked((long)Math.Round(command.Position!.Value*SampleRate)):
                        Interlocked.Read(ref positionFrames);
                    paused=command.Name=="pause";
                    Interlocked.Exchange(ref positionFrames,target);
                    if(!paused)RestartDecoder(target/(double)SampleRate);
                    origin=target;sourceFrames=target;frames=0;pacingBase=0;lastSync=-SampleRate;lastInfo=-SampleRate*5L;eof=false;marker=true;clock.Reset();
                    silentPackets=(latencyFrames+FramesPerPacket-1)/FramesPerPacket;
                    Volatile.Write(ref status,paused?"paused":"playing");SignalMediaRemote();
                    command.Completion.TrySetResult(true);
                    continue;
                }
                catch(AirPlayResponseException error)
                {
                    command.Completion.TrySetException(error);
                    pacingBase=frames;clock.Restart();
                    continue;
                }
                catch(Exception error)
                {command.Completion.TrySetException(error);throw;}
            }
            int filled=0,realFrames=0;byte[]? aacPacket=null;
            Array.Clear(pcm);
            if(!paused&&!eof)
            {
                using var read=CancellationTokenSource.CreateLinkedTokenSource(token);
                read.CancelAfter(TimeSpan.FromSeconds(4));
                if(format.Aac)
                {
                    aacPacket=await (aacReader??=format.AacReader(decoder!.StandardOutput.BaseStream))(read.Token).ConfigureAwait(false);
                    if(aacPacket==null)eof=true;
                    else{filled=aacPacket.Length;realFrames=format.Frames;}
                }
                else
                {
                    while(filled<pcm.Length)
                    {
                        int count=await decoder!.StandardOutput.BaseStream.ReadAsync(pcm.AsMemory(filled),read.Token).ConfigureAwait(false);
                        if(count==0){eof=true;break;}
                        filled+=count;
                    }
                    if(filled%format.FrameBytes!=0)throw new IOException(I18n.Diagnostic("The decoded audio track ends in an incomplete PCM frame.", "7c311e42930a"));
                    realFrames=filled/format.FrameBytes;
                }
                if(eof)
                {
                    await decoder!.WaitForExitAsync(read.Token).ConfigureAwait(false);
                    if(decoder.ExitCode!=0||frames==0&&filled==0)throw new IOException(I18n.Diagnostic("The soundtrack could not be decoded.", "a09c464a9422"));
                }
            }
            if(eof&&filled==0&&silentPackets--<=0)break;
            if(!clock.IsRunning)clock.Start();
            double delay=(frames-pacingBase)*1000d/SampleRate-clock.Elapsed.TotalMilliseconds;
            if(delay>0)await Task.Delay(TimeSpan.FromMilliseconds(delay),token).ConfigureAwait(false);
            else if(delay<-1000)throw new IOException(I18n.Diagnostic("AirPlay audio playback can no longer be supplied on time.", "1f5a80943241"));
            if(!Permitted())break;
            if(frames-lastSync>=SampleRate){await Sync(timestamp,marker,token).ConfigureAwait(false);lastSync=frames;}
            if(frames-lastInfo>=SampleRate*5L||marker){ScheduleRemoteMetadata(seq,timestamp,token);lastInfo=frames;}
            var packet=Encode(format.Aac?(aacPacket??aacSilence!):pcm,seq,timestamp,streamConnectionId,counter,marker);
            lock(packetGate)backlog[seq%BacklogLength]=(seq,packet);
            await audio.SendAsync(packet,SocketFlags.None,token).ConfigureAwait(false);
            Interlocked.Add(ref bytes,filled);
            sourceFrames+=realFrames;counter++;frames+=FramesPerPacket;seq=unchecked((ushort)(seq+1));
            timestamp=unchecked(timestamp+(uint)FramesPerPacket);marker=false;
            if(!paused)Interlocked.Exchange(ref positionFrames,Math.Min(sourceFrames,origin+Math.Max(0,frames-latencyFrames)));
            if(counter==1)
            {
                Volatile.Write(ref status,"playing");
                SignalMediaRemote();
                firstPacket.TrySetResult();
            }
        }
    }
    private async Task Run(ushort sequence,uint timestamp)
    {
        var token=lifetime.Token;
        var resend=format.Buffered?Task.Delay(Timeout.Infinite,token):Resend(token);
        var maintain=KeepAlive(token);
        var send=format.Buffered?TransmitBuffered(sequence,timestamp,token):Transmit(sequence,timestamp,token);
        try
        {
            var finished=await Task.WhenAny(send,resend,maintain,eventWorker,timerWorker).ConfigureAwait(false);
            await finished.ConfigureAwait(false);
            if(finished!=send && !token.IsCancellationRequested)
                throw new IOException(I18n.Diagnostic("An AirPlay audio channel was terminated prematurely.", "53934907e42e"));
            Volatile.Write(ref status,token.IsCancellationRequested || !Permitted()?"stopped":"finished");
        }
        catch(Exception e)when(e is IOException or SocketException or OperationCanceledException or ObjectDisposedException or CryptographicException or InvalidOperationException or
            System.ComponentModel.Win32Exception or ChannelClosedException or FormatException)
        {
            Volatile.Write(ref status,token.IsCancellationRequested||Volatile.Read(ref remoteStopRequested)!=0?"stopped":"interrupted");
            firstPacket.TrySetException(new IOException(I18n.Diagnostic("The AirPlay audio track could not be started.", "699ef75504ac"),e));
        }
        finally
        {
            Interlocked.Exchange(ref stopped,1);
            firstPacket.TrySetException(new IOException(I18n.Diagnostic("The AirPlay audio output has been terminated.", "4f24278bb721")));
            await lifetime.CancelAsync().ConfigureAwait(false);
            commands.Writer.TryComplete();
            StopDecoder(decoder);
            audio.Dispose();feedback.Dispose();events?.Dispose();timing.Dispose();
            await Task.WhenAll(send,resend,maintain,timerWorker,eventWorker).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if(volumeWorker!=null)await volumeWorker.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if(metadataWorker!=null)await metadataWorker.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if(mediaRemoteWorker!=null)await mediaRemoteWorker.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            await StopMediaRemote().ConfigureAwait(false);
            while(commands.Reader.TryRead(out var pending))
                pending.Completion.TrySetException(new IOException(I18n.Diagnostic("The AirPlay audio output has been terminated.", "4f24278bb721")));
            await CloseDecoder().ConfigureAwait(false);
            try
            {
                using var teardown=new CancellationTokenSource(TimeSpan.FromSeconds(2));
                if(legacy!=null)await legacy.Request("TEARDOWN",teardown.Token).ConfigureAwait(false);
                else await control!.Rtsp("TEARDOWN",null,session,teardown.Token,allowUnavailable:true).ConfigureAwait(false);
            }
            catch(Exception e)when(e is IOException or SocketException or OperationCanceledException or ObjectDisposedException or CryptographicException){}
            finally{control?.Dispose();legacy?.Dispose();legacyCodec?.Dispose();original.Dispose();cipher?.Dispose();}
        }
    }
    public ValueTask DisposeAsync()
    {
        lock(closeGate)return new(closing??=Close());
    }
    private async Task Close()
    {
        await lifetime.CancelAsync().ConfigureAwait(false);
        await streamWorker.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        controlGate.Dispose();resendGate.Dispose();
        lifetime.Dispose();
    }
}
