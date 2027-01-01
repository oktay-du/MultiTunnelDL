using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

public sealed record MiracastSendStatus(string State="idle",string? Id=null,string? Receiver=null,string? Source=null,
    int Width=0,int Height=0,int Fps=0,string? Audio=null,long Packets=0,long Bytes=0,long VideoUnits=0,
    bool Paused=false,string Connection="direct",string? Security=null,string? Issue=null,string? CertificateFingerprint=null);

// WFD source-side RTSP and RTP on the selected local link. It does not
// launch a system projection dialog or negotiate a separate network path.
internal sealed class MiracastSendSession(LocalLink link,IPAddress receiver,int port,WebRtcCaptureSource capture,string ffmpeg,
    int maximumHeight,int maximumFps,int bitrate,string connection,string name,string security,
    Func<string,string,CancellationToken,Task<bool>> approveCertificate,Func<CancellationToken,Task<string?>> askPin,
    Func<bool> allowed,Func<bool> canClose,
    Action<Func<MiracastSendStatus,MiracastSendStatus>> update)
{
    private int sequence;
    private string session="";
    private bool options,configured,closed,setup,playing;
    private string target="";
    private WfdSourceSelection? selected;
    private MiracastRtpSender? rtp;
    private void Require()
    {
        if(!allowed()||!link.Available()||!capture.Available())throw new IOException(I18n.Diagnostic("The Miracast release has been terminated.", "37035f2e32e7"));
    }
    private ProcessStartInfo Encoder(WfdSourceSelection format)
    {
        var info=new ProcessStartInfo(ffmpeg){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,
            WorkingDirectory=Path.GetDirectoryName(ffmpeg)!};
        void Add(params string[] args){foreach(string arg in args)info.ArgumentList.Add(arg);}
        Add("-hide_banner","-nostdin","-loglevel","error","-protocol_whitelist","file,pipe","-format_whitelist","gdigrab,dshow","-copyts","-start_at_zero");
        var maps=capture.AddInputs(Add,format.Fps);
        string filter=$"scale={format.Width}:{format.Height}:force_original_aspect_ratio=decrease:force_divisible_by=2,"+
            $"pad={format.Width}:{format.Height}:(ow-iw)/2:(oh-ih)/2,setsar=1";
        string rate=bitrate.ToString(CultureInfo.InvariantCulture)+"k";
        Add("-map",maps.Video,"-vf",filter,"-r",format.Fps.ToString(CultureInfo.InvariantCulture),"-c:v","libx264","-preset","ultrafast",
            "-tune","zerolatency","-profile:v",format.Profile,"-level:v",format.Level,"-pix_fmt","yuv420p","-bf","0",
            "-g",format.Fps.ToString(CultureInfo.InvariantCulture),"-keyint_min",format.Fps.ToString(CultureInfo.InvariantCulture),"-sc_threshold","0",
            "-x264-params","repeat-headers=1:open-gop=0","-b:v",rate,"-maxrate",rate,"-bufsize",rate);
        if(format.Audio!="none")Add("-map",maps.Audio,"-af","aresample=async=1:first_pts=0","-c:a","aac","-b:a","160k","-ar","48000","-ac","2");
        else Add("-an");
        Add("-map_metadata","-1","-map_chapters","-1","-sn","-dn","-avoid_negative_ts","make_zero","-f","mpegts","-mpegts_start_pid","256",
            "-mpegts_pmt_start_pid","4096","-mpegts_flags","+resend_headers","-pat_period","0.1","-muxdelay","0","-muxpreload","0","-flush_packets","1","pipe:1");
        return info;
    }
    private async Task Encode(CancellationToken token)
    {
        Require();
        using var job=ManagedHelperProcess.CreateJob();
        using var process=ManagedHelperProcess.Start(Encoder(selected!),"The Miracast encoder could not be opened.",job);
        var stderr=process.StandardError.BaseStream.CopyToAsync(Stream.Null,token);
        try
        {
            await rtp!.Run(process.StandardOutput.BaseStream,allowed,token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
        }
        finally{job.Dispose();await stderr.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);}
    }
    private async Task<NetworkStream> Accept(Socket listener,CancellationToken token)
    {
        while(allowed())
        {
            var client=await listener.AcceptAsync(token).ConfigureAwait(false);
            if(client.RemoteEndPoint is IPEndPoint remote&&link.IsPeer(remote.Address,receiver)&&
                client.LocalEndPoint is IPEndPoint local&&local.Address.GetAddressBytes().AsSpan().SequenceEqual(link.Address.GetAddressBytes()))
            {client.NoDelay=true;return new(client,ownsSocket:true);}
            client.Dispose();
        }
        throw new OperationCanceledException(token);
    }
    private async Task Handle(Stream stream,WfdMessage message,CancellationToken token)
    {
        Require();
        if(message.Response)throw new IOException(I18n.Diagnostic("Unexpected Miracast control response.", "2692e047e00d"));
        string remoteSession=WfdRtsp.Session(message);
        if(session.Length>0&&remoteSession.Length>0&&remoteSession!=session)throw new IOException(I18n.Diagnostic("Miracast session identifier has been changed.", "223f49f8fbca"));
        if(message.Method!="OPTIONS"&&message.Target!=target&&message.Target!=WfdRtsp.Control&&message.Target!="*")
        {await WfdRtsp.Reply(stream,message,400,token).ConfigureAwait(false);return;}
        switch(message.Method)
        {
            case "OPTIONS":
                options=true;
                await WfdRtsp.Reply(stream,message,200,token,fields:new(){{"Public",WfdRtsp.Methods}}).ConfigureAwait(false);
                break;
            case "SETUP":
                if(!configured||setup||selected==null||rtp==null||!WfdSourceFormats.ValidSetup(message,target,selected))
                {await WfdRtsp.Reply(stream,message,461,token).ConfigureAwait(false);return;}
                setup=true;session=Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(12));
                await WfdRtsp.Reply(stream,message,200,token,fields:new(){{"Session",session+";timeout=60"},{"Transport",rtp.Transport(selected)}}).ConfigureAwait(false);
                break;
            case "PLAY":
            case "PAUSE":
                if(!setup||remoteSession!=session||message.Target!=target)
                {await WfdRtsp.Reply(stream,message,455,token).ConfigureAwait(false);return;}
                bool pause=message.Method=="PAUSE";
                if(!pause)playing=true;
                rtp!.Pause(pause);
                await WfdRtsp.Reply(stream,message,200,token,fields:new(){{"Session",session}}).ConfigureAwait(false);
                break;
            case "GET_PARAMETER":
                await WfdRtsp.Reply(stream,message,200,token,fields:session.Length==0?null:new(){{"Session",session}}).ConfigureAwait(false);
                break;
            case "SET_PARAMETER":
                var fields=WfdRtsp.Parameters(message.Body,false);
                if(playing&&fields.Count==1&&fields.ContainsKey("wfd_idr_request"))
                {
                    // The encoder emits an IDR every second. Rejoin it
                    // at the following random-access picture.
                    rtp!.RequestKeyframe();
                    await WfdRtsp.Reply(stream,message,200,token,fields:new(){{"Session",session}}).ConfigureAwait(false);
                }
                else await WfdRtsp.Reply(stream,message,451,token).ConfigureAwait(false);
                break;
            case "TEARDOWN":
                closed=true;
                await WfdRtsp.Reply(stream,message,200,token,fields:session.Length==0?null:new(){{"Session",session}}).ConfigureAwait(false);
                break;
            default:await WfdRtsp.Reply(stream,message,405,token).ConfigureAwait(false);break;
        }
    }
    private async Task<WfdMessage> Exchange(Stream stream,string method,string destination,string body,CancellationToken token,
        Dictionary<string,string>? headers=null)
    {
        int request=++sequence;
        await WfdRtsp.Request(stream,method,destination,request,session,body,token,headers).ConfigureAwait(false);
        while(!closed)
        {
            var answer=await WfdRtsp.Read(stream,token).ConfigureAwait(false);
            if(answer.Response)
            {
                if(answer.Sequence!=request||answer.Status!=200)throw new IOException("Miracast "+method+(" " + I18n.Diagnostic("has been rejected (referred to)", "ebec70cc687e"))+answer.Status+").");
                return answer;
            }
            await Handle(stream,answer,token).ConfigureAwait(false);
        }
        throw new IOException(I18n.Diagnostic("The Miracast receiver has finished the session.", "32e9bfe1ce9e"));
    }
    private async Task Negotiate(Stream stream,CancellationToken token,Func<byte[],byte[]>? protect)
    {
        Require();
        var first=await Exchange(stream,"OPTIONS","*","",token,new(){{"Require",WfdRtsp.Feature}}).ConfigureAwait(false);
        if(!first.Header("Public").Contains(WfdRtsp.Feature,StringComparison.OrdinalIgnoreCase))
            throw new IOException(I18n.Diagnostic("The selected counterpart does not confirm Wi-Fi Display.", "3c95bd5e0848"));
        while(!options&&!closed)await Handle(stream,await WfdRtsp.Read(stream,token).ConfigureAwait(false),token).ConfigureAwait(false);
        var answer=await Exchange(stream,"GET_PARAMETER",WfdRtsp.Control,WfdSourceFormats.Query,token).ConfigureAwait(false);
        selected=WfdSourceFormats.Select(answer.Body,maximumHeight,maximumFps,capture.Audio!=null);
        rtp=new MiracastRtpSender(link,receiver,selected,protect);
        string host=link.IsIpv6?"["+new IPAddress(link.Address.GetAddressBytes())+"]":link.Address.ToString();
        target="rtsp://"+host+":"+port.ToString(CultureInfo.InvariantCulture)+"/wfd1.0/streamid=0";
        string body="wfd_video_formats: "+selected.Video+"\r\nwfd_audio_codecs: "+selected.Audio+"\r\n"+
            "wfd_presentation_URL: "+target+" none\r\nwfd_client_rtp_ports: RTP/AVP/UDP;unicast "+
            selected.RtpPort.ToString(CultureInfo.InvariantCulture)+" "+selected.RtcpPort.ToString(CultureInfo.InvariantCulture)+" mode=play\r\n"+
            "wfd_content_protection: none\r\n";
        await Exchange(stream,"SET_PARAMETER",WfdRtsp.Control,body,token).ConfigureAwait(false);
        configured=true;
        await Exchange(stream,"SET_PARAMETER",WfdRtsp.Control,"wfd_trigger_method: SETUP\r\n",token).ConfigureAwait(false);
        while(!playing&&!closed)await Handle(stream,await WfdRtsp.Read(stream,token).ConfigureAwait(false),token).ConfigureAwait(false);
        if(closed||!setup||!playing)throw new IOException(I18n.Diagnostic("Miracast did not open the media channel.", "a8ddb2a96f93"));
        update(value=>value with{State="sending",Width=selected.Width,Height=selected.Height,Fps=selected.Fps,Audio=selected.Audio!="none"?"AAC":null});
    }
    private async Task Monitor(Stream stream,CancellationToken token)
    {
        Task<WfdMessage> read=WfdRtsp.Read(stream,token);
        long last=Environment.TickCount64,ping=last;int pending=0;
        try
        {
            while(!closed)
            {
                Require();token.ThrowIfCancellationRequested();
                if(await Task.WhenAny(read,Task.Delay(400,token)).ConfigureAwait(false)==read)
                {
                    var message=await read.ConfigureAwait(false);last=Environment.TickCount64;
                    if(message.Response)
                    {
                        if(message.Sequence!=pending||message.Status!=200)throw new IOException(I18n.Diagnostic("The Miracast receiver does not confirm the control channel.", "a8fb64f93ce9"));
                        pending=0;
                    }
                    else await Handle(stream,message,token).ConfigureAwait(false);
                    if(closed)break;
                    read=WfdRtsp.Read(stream,token);
                }
                long now=Environment.TickCount64;
                if(now-last>60000)throw new IOException(I18n.Diagnostic("The Miracast receiver is no longer responding.", "d1ef0f19baf6"));
                if(pending==0&&now-ping>=15000)
                {
                    pending=++sequence;ping=now;
                    await WfdRtsp.Request(stream,"GET_PARAMETER",target,pending,session,"",token).ConfigureAwait(false);
                }
                update(value=>value with{State=rtp!.Paused?"paused":"sending",Packets=rtp.Packets,Bytes=rtp.Bytes,VideoUnits=rtp.VideoUnits,Paused=rtp.Paused});
            }
        }
        finally{_=read.ContinueWith(task=>{_=task.Exception;},CancellationToken.None,TaskContinuationOptions.OnlyOnFaulted|TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);}
    }
    internal async Task Run(CancellationToken token)
    {
        OfflineTestGuard.RequireLive("Miracast-Bildschirmfreigabe");
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(token);
        using var listener=link.NewSocket(SocketType.Stream,ProtocolType.Tcp);
        MiceSession? mice=null;NetworkStream? control=null;Task? encoding=null,monitor=null,remoteStop=null;
        try
        {
            Require();listener.ExclusiveAddressUse=true;listener.Bind(new IPEndPoint(link.Address,port));listener.Listen(4);
            using var handshake=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            handshake.CancelAfter(TimeSpan.FromSeconds(security=="pin"?175:security=="dtls"?110:70));
            update(value=>value with{State="waiting-receiver",Security=connection=="mice"?security:"wifi-direct"});
            if(connection=="mice")
                mice=await MiceSession.Connect(link,receiver,port,name,handshake.Token,security,
                    async(fingerprint,subject,ct)=>
                    {
                        Require();update(value=>value with{State="awaiting-certificate",CertificateFingerprint=fingerprint});
                        bool accepted=await approveCertificate(fingerprint,subject,ct).ConfigureAwait(false);
                        return accepted&&allowed();
                    },askPin,stage=>update(value=>value with{State=stage})).ConfigureAwait(false);
            control=await Accept(listener,handshake.Token).ConfigureAwait(false);
            listener.Dispose();
            update(value=>value with{State="negotiating"});
            await Negotiate(control,handshake.Token,mice is {Security:not "none"}?mice.EncodeRtp:null).ConfigureAwait(false);
            encoding=Encode(stop.Token);monitor=Monitor(control,stop.Token);
            remoteStop=mice?.WatchStop(stop.Token);
            Task[] tasks=remoteStop==null?[encoding,monitor]:[encoding,monitor,remoteStop];
            var completed=await Task.WhenAny(tasks).ConfigureAwait(false);
            await completed.ConfigureAwait(false);
            if(!closed&&completed!=remoteStop&&allowed())throw new IOException(I18n.Diagnostic("A Miracast media channel has been terminated.", "305733058944"));
        }
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);
            if(encoding!=null)await encoding.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if(monitor!=null)await monitor.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if(remoteStop!=null)await remoteStop.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if(!closed&&control!=null&&playing&&canClose()&&link.Available())
            {
                using var ending=new CancellationTokenSource(TimeSpan.FromSeconds(2));
                try
                {
                    await WfdRtsp.Request(control,"SET_PARAMETER",WfdRtsp.Control,++sequence,session,"wfd_trigger_method: TEARDOWN\r\n",ending.Token).ConfigureAwait(false);
                    if(mice!=null)await mice.Stop(ending.Token).ConfigureAwait(false);
                }
                catch(Exception error)when(error is IOException or SocketException or OperationCanceledException or CryptographicException){}
            }
            if(rtp!=null)update(value=>value with{Packets=rtp.Packets,Bytes=rtp.Bytes,VideoUnits=rtp.VideoUnits,Paused=false});
            rtp?.Dispose();control?.Dispose();mice?.Dispose();
        }
    }
}
