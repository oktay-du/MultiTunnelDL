using System.Diagnostics;
using System.Globalization;

namespace MultiTunnelDL.Core;

internal sealed record WebRtcMediaSource(string File,long Bytes,long Modified,string Sample,string Ffmpeg,WebRtcCaptureSource? Capture=null);

internal sealed class WebRtcMediaSender(WebRtcMediaNative native,WebRtcMediaSource source,bool video,bool audio,int height,int bitrate,
    Action<WebRtcMediaTelemetry> report)
{
    private ProcessStartInfo Decoder()
    {
        string executable=MediaMuxer.LocalExecutable(source.Ffmpeg);
        if(executable.Length==0)throw new IOException(I18n.Diagnostic("FFmpeg for WebRTC media.", "c0df0bfd92ee"));
        var info=new ProcessStartInfo(executable)
        {
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,
            WorkingDirectory=Path.GetDirectoryName(source.Capture==null?source.File:executable)!
        };
        void Add(params string[] args){foreach(string arg in args)info.ArgumentList.Add(arg);}
        Add("-hide_banner","-nostdin","-loglevel","error","-protocol_whitelist","file,pipe");
        string videoMap="0:v:0",audioMap="0:a:0";
        if(source.Capture is {} capture)
        {
            Add("-copyts","-start_at_zero","-format_whitelist","gdigrab,dshow");
            (videoMap,audioMap)=capture.AddInputs(Add);
        }
        else Add("-format_whitelist","mov,mpegts,matroska,webm,aac,mp3,flac,ogg,wav,avi,mpeg,asf,aiff,ac3,eac3",
            "-fflags","+genpts","-i",source.File);
        Add("-map_metadata","-1","-map_chapters","-1","-sn","-dn");
        if(video)
        {
            int limit=Math.Min(height,native.MaximumHeight);
            int width=limit*16/9/2*2;
            string filter=$"scale=w='min({width},iw)':h='min({limit},ih)':force_original_aspect_ratio=decrease:force_divisible_by=2";
            int rate=Math.Min(bitrate,limit<=480?1800:limit<=720?4000:8000);
            Add("-map",videoMap,"-vf",filter,"-fpsmax","30","-c:v","libx264","-preset","veryfast","-tune","zerolatency",
                "-profile:v","baseline","-level:v",limit>720?"4.0":limit>480?"3.1":"3.0",
                "-pix_fmt","yuv420p","-bf","0","-g","60","-keyint_min","15","-sc_threshold","0","-x264-params","repeat-headers=1",
                "-b:v",rate.ToString(CultureInfo.InvariantCulture)+"k","-maxrate",rate.ToString(CultureInfo.InvariantCulture)+"k",
                "-bufsize",(rate*2).ToString(CultureInfo.InvariantCulture)+"k");
        }
        else Add("-vn");
        if(audio)
        {
            Add("-map",audioMap);
            if(source.Capture!=null)Add("-af","aresample=async=1:first_pts=0");
            Add("-c:a","libopus","-ar","48000","-ac","2","-b:a","128k","-frame_duration","20");
        }
        else Add("-an");
        Add("-avoid_negative_ts","make_zero","-f","matroska","-live","1","-cluster_time_limit","100","-cluster_size_limit","524288",
            "-flush_packets","1","pipe:1");
        return info;
    }
    internal async Task Run(CancellationToken token)
    {
        using var local=source.Capture==null?LocalShareFiles.Open(source.File):null;
        if(local!=null&&(local.Length!=source.Bytes||File.GetLastWriteTimeUtc(local.Name).Ticks!=source.Modified||
            LocalShareFiles.SampleSha256(local)!=source.Sample))throw new IOException(I18n.Diagnostic("The confirmed WebRTC media file has been changed.", "8d3297cdf47e"));
        if(source.Capture is {} capture&&!capture.Available())throw new IOException(I18n.Diagnostic("The confirmed screen has been changed.", "5f14377aad62"));
        using var job=ManagedHelperProcess.CreateJob();
        using var process=ManagedHelperProcess.Start(Decoder(),"FFmpeg could not open the WebRTC media file.",job);
        var stderr=process.StandardError.BaseStream.CopyToAsync(Stream.Null,token);
        long videoFrames=0,audioPackets=0,bytes=0,lastReport=0,origin=-1,start=0;
        int actualWidth=0,actualHeight=0;
        try
        {
            var encoded=new WebRtcEncodedMatroska(process.StandardOutput.BaseStream,video,audio);
            await foreach(var sample in encoded.Read(token).ConfigureAwait(false))
            {
                token.ThrowIfCancellationRequested();
                if(origin<0){origin=sample.Milliseconds;start=Stopwatch.GetTimestamp();}
                long position=Math.Max(0,sample.Milliseconds-origin);
                TimeSpan delay=TimeSpan.FromMilliseconds(position)-Stopwatch.GetElapsedTime(start);
                if(delay>TimeSpan.FromSeconds(30))throw new IOException(I18n.Diagnostic("The local media file contains an unexpected time jump.", "bca97d14bb0b"));
                if(source.Capture!=null&&delay<TimeSpan.FromSeconds(-3))throw new IOException(I18n.Diagnostic("The live media transmission can no longer be processed in a timely manner.", "212ade45d555"));
                if(delay>TimeSpan.Zero)await Task.Delay(delay,token).ConfigureAwait(false);
                native.Send(sample.Kind,position,sample.Data,token);
                if(sample.Kind=="video"){videoFrames++;actualWidth=encoded.Width;actualHeight=encoded.Height;}else audioPackets++;
                bytes+=sample.Data.Length;
                long now=Stopwatch.GetTimestamp();
                if(lastReport==0||Stopwatch.GetElapsedTime(lastReport,now)>TimeSpan.FromMilliseconds(200))
                {
                    report(new(videoFrames,audioPackets,bytes,0,actualWidth,actualHeight,source.Capture!=null?"capture":"source"));
                    lastReport=now;
                }
            }
            await process.WaitForExitAsync(token).ConfigureAwait(false);
            if(process.ExitCode!=0||video&&videoFrames==0||audio&&audioPackets==0)
                throw new IOException(I18n.Diagnostic("FFmpeg did not fully deliver the selected WebRTC media tracks.", "7c700d7965ed"));
            await Task.Delay(200,token).ConfigureAwait(false);
        }
        finally
        {
            try{if(!process.HasExited)process.Kill(entireProcessTree:true);}
            catch(Exception error)when(error is InvalidOperationException or System.ComponentModel.Win32Exception){}
            job.Dispose();
            await stderr.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            report(new(videoFrames,audioPackets,bytes,0,actualWidth,actualHeight,source.Capture!=null?"capture":"source"));
        }
    }
}
