using System.Diagnostics;
using System.Globalization;
using System.Net;

namespace MultiTunnelDL.Core;

// AirPlay video playback with a generated local live playlist. Compatible
// receivers can show a screen/camera without the direct mirror stream key
// exchange, at the cost of the HLS playback buffer.
internal sealed class AirPlayHlsCaptureSession(Service service,LocalLink link,IPAddress peer,string session,WebRtcCaptureSource capture,
    string ffmpeg,int height,int fps,int bitrate,bool transient,Func<bool> allowed,Func<bool> canClose,Action<Func<AirPlayMirrorSendStatus,AirPlayMirrorSendStatus>> update)
{
    private ProcessStartInfo Encoder()
    {
        var info=new ProcessStartInfo(ffmpeg){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,
            WorkingDirectory=Path.GetDirectoryName(ffmpeg)!};
        void Add(params string[] args){foreach(string arg in args)info.ArgumentList.Add(arg);}
        Add("-hide_banner","-nostdin","-loglevel","error","-protocol_whitelist","file,pipe","-format_whitelist","gdigrab,dshow","-copyts","-start_at_zero");
        var maps=capture.AddInputs(Add,fps);
        int width=height*16/9/2*2;
        string filter=$"scale=w='min({width},iw)':h='min({height},ih)':force_original_aspect_ratio=decrease:force_divisible_by=2";
        string rate=bitrate.ToString(CultureInfo.InvariantCulture)+"k";
        Add("-map",maps.Video,"-vf",filter,"-r",fps.ToString(CultureInfo.InvariantCulture),"-c:v","libx264","-preset","veryfast",
            "-tune","zerolatency","-profile:v","main","-level:v",fps==60?"4.2":height>720?"4.0":height>480?"3.1":"3.0",
            "-pix_fmt","yuv420p","-bf","0","-g",(fps*2).ToString(CultureInfo.InvariantCulture),"-keyint_min",fps.ToString(CultureInfo.InvariantCulture),
            "-sc_threshold","0","-force_key_frames","expr:gte(t,n_forced*2)","-x264-params","repeat-headers=1:open-gop=0",
            "-b:v",rate,"-maxrate",rate,"-bufsize",(bitrate*2).ToString(CultureInfo.InvariantCulture)+"k");
        if(capture.Audio!=null)
            Add("-map",maps.Audio,"-af","aresample=async=1:first_pts=0","-c:a","aac","-b:a","160k","-ar","48000","-ac","2");
        else Add("-an");
        Add("-map_metadata","-1","-map_chapters","-1","-sn","-dn","-avoid_negative_ts","make_zero","-f","mpegts",
            "-mpegts_start_pid","256","-mpegts_pmt_start_pid","4096","-mpegts_flags","+resend_headers","-pat_period","0.1",
            "-muxdelay","0","-muxpreload","0","-flush_packets","1","pipe:1");
        return info;
    }
    private async Task Encode(AirPlayCapturePlaylist playlist,CancellationToken token)
    {
        if(!capture.Available()||!allowed())throw new IOException(I18n.Diagnostic("The confirmed screen source is not available.", "41d65c0d136d"));
        using var job=ManagedHelperProcess.CreateJob();
        using var process=ManagedHelperProcess.Start(Encoder(),"The HLS screen encoder could not be started.",job);
        var stderr=process.StandardError.BaseStream.CopyToAsync(Stream.Null,token);
        var packet=new byte[188];
        try
        {
            while(allowed())
            {
                await process.StandardOutput.BaseStream.ReadExactlyAsync(packet,token).ConfigureAwait(false);
                playlist.Push(packet);
            }
            token.ThrowIfCancellationRequested();
        }
        finally
        {
            job.Dispose();playlist.Complete();
            await stderr.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }
    internal async Task Run(CancellationToken owner)
    {
        if(link.IsIpv6)throw new FormatException(I18n.Diagnostic("Select a private IPv4 adapter for live HLS output.", "a7187a119595"));
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(owner);
        using var playlist=new AirPlayCapturePlaylist();
        await using var http=new AirPlayCaptureHttp(link,peer,playlist,allowed,stop.Token);
        Task? encode=null;AirPlayVideoSession? video=null;bool commanded=false;
        var bound=service with{TheaterBinding=new(link.View.Address,link.View.Id)};
        try
        {
            update(value=>value with{State="capturing",Transport=transient?"hls-transient":"hls",Encrypted=service.AirPlayPairing!=null||transient,Clock="MPEG-TS"});
            encode=Encode(playlist,stop.Token);
            using var setup=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            setup.CancelAfter(TimeSpan.FromSeconds(45));
            var wait=playlist.Ready.WaitAsync(setup.Token);
            var first=await Task.WhenAny(encode,wait).ConfigureAwait(false);
            await first.ConfigureAwait(false);
            if(first==encode||!allowed()||!link.Available()||!capture.Available())throw new IOException(I18n.Diagnostic("Screen sharing is no longer available.", "6249e36ea635"));
            update(value=>value with{State="negotiating",Segments=playlist.Count,BufferedSeconds=playlist.BufferedSeconds});
            if(service.AirPlayPairing!=null||transient)
                video=await AirPlayVideoSession.Open(bound,session,http.Address,allowed,stop.Token,setup.Token,link.Address,transient:transient).ConfigureAwait(false);
            else if(!await AirPlayRenderer.LocalMedia(bound,session,http.Address,setup.Token).ConfigureAwait(false))
                throw new IOException(I18n.Diagnostic("The AirPlay receiver has rejected the live stream.", "11747dc81028"));
            commanded=true;
            update(value=>value with{FairPlayAuthenticated=video?.FairPlayAuthenticated==true});
            long started=Environment.TickCount64,lastRequest=0,lastProgress=started,lastSegments=playlist.Count,lastSegmentProgress=started;
            while(allowed()&&link.Available()&&capture.Available()&&http.Active&&(video==null||video.Active))
            {
                owner.ThrowIfCancellationRequested();
                if(encode.IsCompleted){await encode.ConfigureAwait(false);throw new IOException(I18n.Diagnostic("The HLS screen encoder has been terminated.", "b5ed14fae3ac"));}
                long now=Environment.TickCount64,requests=http.Requests,segments=playlist.Count;
                if(requests!=lastRequest){lastRequest=requests;lastProgress=now;}
                if(segments!=lastSegments){lastSegments=segments;lastSegmentProgress=now;}
                if(now-lastSegmentProgress>12000)throw new IOException(I18n.Diagnostic("The HLS screen encoder does not provide new media segments.", "f47182a671c9"));
                if(now-lastProgress>30000)throw new IOException(I18n.Diagnostic("The AirPlay receiver does not retrieve the live stream.", "7eaa99bb00ee"));
                update(value=>value with{State=requests>0?"sending":"negotiating",Segments=segments,BufferedSeconds=playlist.BufferedSeconds,Bytes=http.Bytes});
                await Task.Delay(500,stop.Token).ConfigureAwait(false);
            }
            owner.ThrowIfCancellationRequested();
            if(allowed())throw new IOException(I18n.Diagnostic("The AirPlay live stream or its device connection has been terminated.", "9af58eb71738"));
        }
        finally
        {
            // Stop serving new media immediately. If the capture permission
            // is still active, also end that exact remote playback session.
            if(commanded&&canClose()&&link.Available())
            {
                using var end=new CancellationTokenSource(TimeSpan.FromSeconds(3));
                try
                {
                    if(video is {Active:true})await video.Command("stop",end.Token).ConfigureAwait(false);
                    else if(video==null)await AirPlayRenderer.StopLocalMedia(bound,session,end.Token).ConfigureAwait(false);
                }
                catch(Exception error)when(error is IOException or OperationCanceledException or System.Net.Sockets.SocketException or ObjectDisposedException){}
            }
            await stop.CancelAsync().ConfigureAwait(false);
            if(video!=null)await video.DisposeAsync().ConfigureAwait(false);
            if(encode!=null)await encode.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            update(value=>value with{Segments=playlist.Count,BufferedSeconds=0,Bytes=http.Bytes});
        }
    }
}
