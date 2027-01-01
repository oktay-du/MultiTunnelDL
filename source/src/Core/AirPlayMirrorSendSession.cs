using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record AirPlayMirrorSendStatus(string? Id=null,string State="idle",string? Receiver=null,string? Source=null,
    int Width=0,int Height=0,long VideoFrames=0,long AudioPackets=0,long Bytes=0,long Retransmissions=0,string? Issue=null,
    string? Clock=null,bool Encrypted=false,string Transport="direct",long Segments=0,double BufferedSeconds=0,bool FairPlayAuthenticated=false);

internal sealed class AirPlayMirrorSendSession(Service service,LocalLink link,IPAddress peer,string session,WebRtcCaptureSource capture,
    string ffmpeg,int height,int fps,int bitrate,Func<bool> allowed,Func<bool> canClose,Action<Func<AirPlayMirrorSendStatus,AirPlayMirrorSendStatus>> update,bool fairPlay=false)
{
    private ProcessStartInfo Encoder()
    {
        var info=new ProcessStartInfo(ffmpeg){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,
            WorkingDirectory=Path.GetDirectoryName(ffmpeg)!};
        void Add(params string[] args){foreach(string arg in args)info.ArgumentList.Add(arg);}
        Add("-hide_banner","-nostdin","-loglevel","error","-protocol_whitelist","file,pipe","-format_whitelist","gdigrab,dshow",
            "-copyts","-start_at_zero");
        var maps=capture.AddInputs(Add,fps);
        int width=height*16/9/2*2;
        string filter=$"scale=w='min({width},iw)':h='min({height},ih)':force_original_aspect_ratio=decrease:force_divisible_by=2";
        string rate=bitrate.ToString(CultureInfo.InvariantCulture)+"k";
        Add("-map",maps.Video,"-vf",filter,"-fpsmax",fps.ToString(CultureInfo.InvariantCulture),"-c:v","libx264","-preset","ultrafast",
            "-tune","zerolatency","-profile:v","baseline","-level:v",fps==60?"4.2":height>720?"4.0":height>480?"3.1":"3.0",
            "-pix_fmt","yuv420p","-bf","0","-g",(fps*2).ToString(CultureInfo.InvariantCulture),"-keyint_min","15","-sc_threshold","0",
            "-x264-params","repeat-headers=1","-b:v",rate,"-maxrate",rate,"-bufsize",(bitrate*2).ToString(CultureInfo.InvariantCulture)+"k");
        if(capture.Audio!=null)Add("-map",maps.Audio,"-af","aresample=async=1:first_pts=0","-c:a","pcm_s16be","-ar","44100","-ac","2");
        else Add("-an");
        Add("-map_metadata","-1","-map_chapters","-1","-sn","-dn","-avoid_negative_ts","make_zero","-f","matroska","-live","1",
            "-cluster_time_limit","80","-cluster_size_limit","524288","-flush_packets","1","pipe:1");
        return info;
    }
    private static ulong NewConnectionId()=>BinaryPrimitives.ReadUInt64LittleEndian(RandomNumberGenerator.GetBytes(8))&0x7fffffffffffffffUL|1;
    private static bool SupportsPcm(Dictionary<string,object?> info)
    {
        if(info.GetValueOrDefault("audioFormats") is not object?[] formats)return false;
        foreach(var format in formats.OfType<Dictionary<string,object?>>())
            if(AirPlayReceiveProtocol.Integer(format,"type")==96&&(AirPlayReceiveProtocol.Integer(format,"audioOutputFormats")&0x800)!=0)return true;
        return false;
    }
    private static int Port(IReadOnlyDictionary<string,object?> fields,string name)
    {
        long value=AirPlayReceiveProtocol.Integer(fields,name);
        return value is >=1 and <=65535?(int)value:throw new IOException((I18n.Diagnostic("AirPlay does not report a valid", "f41bf2a1ee90") + " ")+name+".");
    }
    private static ulong TimeBase()
    {
        byte[] stamp=new byte[8];AirPlayTiming.WriteTimestamp(stamp,DateTimeOffset.UtcNow);
        return BinaryPrimitives.ReadUInt64BigEndian(stamp);
    }
    private static ulong TimeAt(ulong origin,long milliseconds)=>
        unchecked(origin+(ulong)((UInt128)milliseconds*(1UL<<32)/1000u));
    private async Task Encode(Stream stream,AirPlayMirrorFrameWriter writer,AirPlayMirrorAudioSend? audio,CancellationToken token)
    {
        if(!capture.Available()||!allowed())throw new IOException(I18n.Diagnostic("The confirmed screen source is not available.", "41d65c0d136d"));
        using var job=ManagedHelperProcess.CreateJob();
        using var process=ManagedHelperProcess.Start(Encoder(),"The screen recording could not be started.",job);
        var stderr=process.StandardError.BaseStream.CopyToAsync(Stream.Null,token);
        long frames=0,bytes=0,origin=-1,start=0,lastReport=0;ulong wall=0;
        AirPlayAvcConfig? config=null;
        async Task Pace(long milliseconds,CancellationToken ct)
        {
            TimeSpan wait=TimeSpan.FromMilliseconds(milliseconds)-Stopwatch.GetElapsedTime(start);
            if(wait>TimeSpan.FromSeconds(10)||wait<TimeSpan.FromSeconds(-3))throw new IOException(I18n.Diagnostic("The image/sound recording cannot comply with the time.", "428fac547f3e"));
            if(wait>TimeSpan.Zero)await Task.Delay(wait,ct).ConfigureAwait(false);
        }
        void Report()
        {
            update(value=>value with{State=frames>0?"sending":"capturing",Width=config?.Width??0,Height=config?.Height??0,
                VideoFrames=frames,AudioPackets=audio?.Packets??0,Bytes=bytes+(audio?.Bytes??0),Retransmissions=audio?.Resends??0});
        }
        try
        {
            var encoded=new WebRtcEncodedMatroska(process.StandardOutput.BaseStream,true,audio!=null,mirrorPcm:true);
            await foreach(var sample in encoded.Read(token).ConfigureAwait(false))
            {
                token.ThrowIfCancellationRequested();
                if(!allowed())throw new IOException(I18n.Diagnostic("The screen release was revoked.", "7e8385afcbad"));
                if(origin<0){origin=sample.Milliseconds;start=Stopwatch.GetTimestamp();wall=TimeAt(TimeBase(),fairPlay?250:0);}
                long position=Math.Max(0,sample.Milliseconds-origin);
                if(sample.Kind=="video")
                {
                    if(config==null)
                    {
                        if(!sample.Key)continue;
                        config=encoded.VideoConfig??throw new IOException(I18n.Diagnostic("The screen encoder does not provide H.264 parameters.", "341732c2f0ac"));
                        if(config.Width>1920||config.Height>height)throw new IOException(I18n.Diagnostic("The output exceeds the selected resolution.", "bf3c2dab4505"));
                        await writer.Config(stream,TimeAt(wall,position),config,token).ConfigureAwait(false);
                    }
                    await Pace(position,token).ConfigureAwait(false);
                    await writer.Frame(stream,TimeAt(wall,position),sample.Data,sample.Key,token).ConfigureAwait(false);
                    frames++;bytes+=128+sample.Data.Length;
                }
                else if(audio!=null)await audio.Send(position,sample.Data,wall,Pace,token).ConfigureAwait(false);
                long now=Stopwatch.GetTimestamp();
                if(lastReport==0||Stopwatch.GetElapsedTime(lastReport,now)>TimeSpan.FromMilliseconds(200)){lastReport=now;Report();}
            }
            await process.WaitForExitAsync(token).ConfigureAwait(false);
            if(!token.IsCancellationRequested)throw new IOException(I18n.Diagnostic("Live screen recording was unexpectedly terminated.", "286799e70e29"));
        }
        finally
        {
            job.Dispose();
            await stderr.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);Report();
        }
    }
    internal async Task Run(CancellationToken token)
    {
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(token);
        AirPlayHapTransport? control=null,events=null;AirPlayTiming? timing=null;
        AirPlayMirrorAudioSend? audio=null;NetworkStream? mirror=null;AirPlayMirrorFrameWriter? cipher=null;AirPlayFairPlayMediaKeys? keys=null;byte[]? masterKey=null,streamKey=null;
        Task? timingTask=null,eventTask=null,resendTask=null,mediaTask=null,guardTask=null;
        var videoKey=RandomNumberGenerator.GetBytes(16);var audioKey=RandomNumberGenerator.GetBytes(32);
        bool setupStarted=false;ulong audioConnection=0;
        try
        {
            using var setup=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);setup.CancelAfter(TimeSpan.FromSeconds(75));
            var ct=setup.Token;
            if(!allowed()||!link.Available()||!capture.Available())throw new IOException(I18n.Diagnostic("The AirPlay screen sharing has been revoked.", "e5f307492612"));
            control=await AirPlayHap.Verify(service,session,ct,link.Address,screenKey:fairPlay).ConfigureAwait(false);
            if(!link.IsPeer(control.PeerAddress,peer)||!control.LocalAddress.Equals(link.Address))
                throw new IOException(I18n.Diagnostic("AirPlay reports a different connection than the selected one.", "fd89dff8deb9"));
            byte[] infoBytes=await control.Rtsp("GET","/info",session,ct).ConfigureAwait(false);
            var info=AirPlayPlist.ReadObject(infoBytes);
            ulong features=AirPlayRenderer.ReportedFeatures(infoBytes);
            bool chacha=fairPlay&&(features&((1UL<<38)|(1UL<<43)|(1UL<<46)|(1UL<<48)))!=0;
            if((features&(1UL<<7))==0||!fairPlay&&AirPlayReceiveProtocol.Text(info,"model")!="MultiTunnelDL")
                throw new IOException(I18n.Diagnostic("The receiver does not offer the selected direct screen mirroring.", "231603fb28ab"));
            if(fairPlay)
            {
                if((features&(1UL<<14))==0||!AirPlayFairPlayBridge.SupportsWrapping(service.AirPlaySap))
                    throw new IOException(I18n.Diagnostic("The recipient or the setup component does not support FairPlay key negotiation.", "3107416f0637"));
                if(capture.Audio!=null&&!SupportsPcm(info))throw new IOException(I18n.Diagnostic("The receiver does not report a compatible PCM audio track, without sound or with live HLS.", "bde3b840f5d5"));
                keys=await AirPlayFairPlayBridge.Authenticate(service.AirPlaySap!,control,session,allowed,ct).ConfigureAwait(false);
                masterKey=control.FairPlayMediaKey(keys.Raw);
            }
            update(value=>value with{State="negotiating",Encrypted=true,Clock="NTP",FairPlayAuthenticated=fairPlay});
            timing=new AirPlayTiming(link,peer);timingTask=timing.Run(stop.Token);
            byte[] identity=SHA256.HashData(Encoding.UTF8.GetBytes(service.AirPlayPairing!.ControllerId));identity[0]=(byte)((identity[0]&0xfc)|2);
            string identifier=string.Join(':',identity.Take(6).Select(value=>value.ToString("X2",CultureInfo.InvariantCulture)));
            var firstFields=new Dictionary<string,object>
            {
                ["deviceID"]=identifier,["macAddress"]=identifier,["sessionUUID"]=Guid.NewGuid().ToString("D"),
                ["timingProtocol"]="NTP",["timingPort"]=timing.Port,["name"]="MultiTunnelDL",
                ["model"]="Windows",["osName"]="Windows",["osVersion"]=Environment.OSVersion.Version.ToString(),
                ["senderSupportsRelay"]=false,["statsCollectionEnabled"]=false
            };
            if(keys!=null){firstFields["ekey"]=keys.Wrapped;firstFields["eiv"]=keys.Iv;firstFields["et"]=32;}
            audioConnection=fairPlay?NewConnectionId():control.StreamConnectionId;
            ulong videoConnection=fairPlay?NewConnectionId():audioConnection;
            byte[] first=AirPlayPlist.WriteBinary(firstFields);
            Dictionary<string,object?> initial;
            try
            {
                var reply=fairPlay?await control.RtspReceiver("SETUP",audioConnection,session,ct,first).ConfigureAwait(false):
                    await control.Rtsp("SETUP",null,session,ct,first).ConfigureAwait(false);
                initial=AirPlayPlist.ReadObject(reply);
            }
            finally{CryptographicOperations.ZeroMemory(first);}
            setupStarted=true;
            events=await control.EventChannel(Port(initial,"eventPort"),ct).ConfigureAwait(false);
            eventTask=events.ReadEvents(stop.Token);
            streamKey=chacha?control.ScreenEncryptionKey(videoConnection):masterKey?.ToArray()??videoKey.ToArray();
            cipher=new AirPlayMirrorFrameWriter(streamKey,videoConnection,chacha,fairPlay);
            var videoDescriptor=new Dictionary<string,object>{["type"]=110,["streamConnectionID"]=(long)videoConnection,
                ["shk"]=masterKey??videoKey};
            if(keys!=null)
            {
                videoDescriptor["shiv"]=keys.Iv;videoDescriptor["latencyMs"]=250;
                videoDescriptor["timestampInfo"]=new object[]{"SubSu","BePxT","AfPxT","BefEn","EmEnc"}
                    .Select(value=>new Dictionary<string,object>{["name"]=value}).ToArray();
            }
            Dictionary<string,object>? audioDescriptor=null;
            if(capture.Audio!=null)
            {
                audio=fairPlay&&!chacha?new AirPlayMirrorAudioSend(link,masterKey!,keys!.Iv):
                    new AirPlayMirrorAudioSend(link,audioKey);
                audioDescriptor=new Dictionary<string,object>{["type"]=96,["usingScreen"]=true,["ct"]=1,["sr"]=AirPlayMirrorAudioSend.Rate,
                    ["spf"]=AirPlayMirrorAudioSend.Frames,["audioFormat"]=0x800,["controlPort"]=audio.FeedbackPort,
                    ["streamConnectionID"]=(long)audioConnection};
                if(!fairPlay||chacha)audioDescriptor["shk"]=audioKey;
                if(fairPlay)
                {
                    audioDescriptor["audioMode"]="default";audioDescriptor["latencyMin"]=11025;audioDescriptor["latencyMax"]=11025;
                    if(chacha)audioDescriptor["streamConnectionKeyUseStreamEncryptionKey"]=true;
                }
            }
            async Task<Dictionary<string,object?>[]> SetupStreams(ulong id,params object[] descriptors)
            {
                byte[] body=AirPlayPlist.WriteBinary(new Dictionary<string,object>{["streams"]=descriptors});
                try
                {
                    var reply=fairPlay?await control.RtspReceiver("SETUP",id,session,ct,body).ConfigureAwait(false):
                        await control.Rtsp("SETUP",null,session,ct,body).ConfigureAwait(false);
                    return AirPlayReceiveProtocol.Streams(AirPlayPlist.ReadObject(reply));
                }
                finally{CryptographicOperations.ZeroMemory(body);}
            }
            Dictionary<string,object?>[] accepted;
            if(fairPlay)
            {
                Dictionary<string,object?>[] sound=audioDescriptor==null?[]:await SetupStreams(audioConnection,audioDescriptor).ConfigureAwait(false);
                var pictures=await SetupStreams(videoConnection,videoDescriptor).ConfigureAwait(false);
                accepted=[..pictures,..sound];
            }
            else accepted=audioDescriptor==null?await SetupStreams(videoConnection,videoDescriptor).ConfigureAwait(false):
                await SetupStreams(videoConnection,videoDescriptor,audioDescriptor).ConfigureAwait(false);
            if(accepted.Length!=(audio==null?1:2))throw new IOException(I18n.Diagnostic("AirPlay has not offered all confirmed media channels.", "75a0d1247691"));
            var video=accepted.SingleOrDefault(item=>AirPlayReceiveProtocol.Integer(item,"type")==110)??throw new IOException(I18n.Diagnostic("The AirPlay image channel is missing.", "aafa215f967c"));
            mirror=await link.Connect(peer,Port(video,"dataPort"),ct).ConfigureAwait(false);
            if(audio!=null)
            {
                var sound=accepted.SingleOrDefault(item=>AirPlayReceiveProtocol.Integer(item,"type")==96)??throw new IOException(I18n.Diagnostic("The AirPlay audio channel is missing.", "24e370a0e7b5"));
                await audio.Connect(peer,Port(sound,"dataPort"),Port(sound,"controlPort"),ct).ConfigureAwait(false);
                resendTask=audio.Resend(allowed,stop.Token);
            }
            var startInfo=audio==null?((ushort,uint)?)null:(audio.Sequence,audio.Timestamp);
            if(!fairPlay||initial.GetValueOrDefault("skipRecord") is not true)
            {
                if(fairPlay)await control.RtspReceiver("RECORD",audioConnection,session,ct,start:startInfo).ConfigureAwait(false);
                else await control.Rtsp("RECORD",null,session,ct,start:startInfo).ConfigureAwait(false);
            }
            update(value=>value with{State="capturing"});
            async Task Guard()
            {
                long feedbackAt=0;
                while(!stop.IsCancellationRequested)
                {
                    if(!allowed()||!link.Available()||!capture.Available())throw new IOException(I18n.Diagnostic("Screen sharing is no longer allowed.", "93a1b43638de"));
                    await Task.Delay(750,stop.Token).ConfigureAwait(false);
                    if(timingTask.IsCompleted||eventTask.IsCompleted)throw new IOException(I18n.Diagnostic("The AirPlay time or event channel has been terminated.", "8304dac5df2f"));
                    if(Environment.TickCount64>=feedbackAt)
                    {
                        using var ping=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);ping.CancelAfter(TimeSpan.FromSeconds(4));
                        await control.Rtsp("POST","/feedback",session,ping.Token,allowUnavailable:true).ConfigureAwait(false);
                        feedbackAt=Environment.TickCount64+2000;
                    }
                }
            }
            guardTask=Guard();mediaTask=Encode(mirror,cipher,audio,stop.Token);
            var workers=new List<Task>{mediaTask,guardTask,timingTask,eventTask};
            if(resendTask!=null)workers.Add(resendTask);
            var completed=await Task.WhenAny(workers).ConfigureAwait(false);
            await completed.ConfigureAwait(false);
            if(!token.IsCancellationRequested)throw new IOException(I18n.Diagnostic("An AirPlay media channel has been terminated.", "93744cae44d1"));
        }
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);
            mirror?.Dispose();
            if(mediaTask!=null)await mediaTask.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if(guardTask!=null)await guardTask.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if(setupStarted&&control!=null&&canClose()&&link.Available())
            {
                using var end=new CancellationTokenSource(TimeSpan.FromSeconds(2));
                try{
                    if(fairPlay)await control.RtspReceiver("TEARDOWN",audioConnection,session,end.Token).ConfigureAwait(false);
                    else await control.Rtsp("TEARDOWN",null,session,end.Token,allowUnavailable:true).ConfigureAwait(false);
                }
                catch(Exception error)when(error is IOException or OperationCanceledException or ObjectDisposedException or SocketException or CryptographicException){}
            }
            audio?.Dispose();cipher?.Dispose();keys?.Dispose();timing?.Dispose();events?.Dispose();control?.Dispose();
            foreach(var task in new[]{timingTask,eventTask,resendTask})if(task!=null)await task.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            CryptographicOperations.ZeroMemory(videoKey);CryptographicOperations.ZeroMemory(audioKey);
            if(masterKey!=null)CryptographicOperations.ZeroMemory(masterKey);if(streamKey!=null)CryptographicOperations.ZeroMemory(streamKey);
        }
    }
}
