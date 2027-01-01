using System.Diagnostics;
using System.Globalization;

namespace MultiTunnelDL.Core;

internal static partial class MediaMuxer
{
    internal sealed record TheaterPreparedFile(string File,long Bytes,long Modified,string Mime,string Encoder);
    private sealed class TheaterConversionInterrupted(string message):IOException(message);

    internal static async Task<TheaterPreparedFile> PrepareTheaterFile(string ffmpeg,string source,TheaterMediaInspection inspection,
        TheaterMediaPlan plan,string expectedSample,long expectedModified,Func<bool> allowed,
        Action<string,long,string> progress,CancellationToken token)
    {
        string executable=LocalExecutable(ffmpeg);
        if(executable.Length==0 || !plan.CanPlay || plan.Mode is not ("remux" or "transcode") ||
            plan.EstimatedBytes is not >0 || !inspection.Probed || !inspection.CanConvert)
            throw new FormatException(I18n.Diagnostic("Check the local media output first.", "f1dc469eba36"));
        var profile=TheaterMediaPlanning.Resolve(plan.Profile);
        if(plan.OutputMime!=profile.Mime)throw new FormatException(I18n.Diagnostic("The audited media edition has been changed.", "bffa08450f34"));
        var video=inspection.Streams.FirstOrDefault(stream=>stream.Index==plan.VideoStream && stream.Kind=="video" && !stream.AttachedPicture);
        var audio=inspection.Streams.FirstOrDefault(stream=>stream.Index==plan.AudioStream && stream.Kind=="audio");
        var subtitle=inspection.Streams.FirstOrDefault(stream=>stream.Index==plan.SubtitleStream && stream.Kind=="subtitle");
        if((profile.VideoCodec!=null)!=(video!=null) || plan.AudioStream.HasValue!=(audio!=null) ||
            plan.SubtitleStream.HasValue!=(subtitle!=null) || video==null && audio==null ||
            subtitle!=null && (!profile.TextSubtitles || !TheaterMediaPlanning.TextSubtitle(subtitle.Codec)))
            throw new FormatException(I18n.Diagnostic("The media traces tested were changed.", "66e300a6a4cd"));
        using var original=LocalShareFiles.Open(source,true);
        if(original.Length!=inspection.Bytes || File.GetLastWriteTimeUtc(original.Name).Ticks!=expectedModified ||
            LocalShareFiles.SampleSha256(original)!=expectedSample || !allowed())
            throw new IOException(I18n.Diagnostic("The media file or output service has been changed.", "27ad68766320"));
        string folder=Path.GetDirectoryName(original.Name)!;
        var drive=new DriveInfo(Path.GetPathRoot(folder)!);
        long maximum=plan.EstimatedBytes.Value;
        if(drive.AvailableFreeSpace<maximum || drive.AvailableFreeSpace-maximum<32L*1024*1024)
            throw new IOException(I18n.Diagnostic("Memory for the tested media output is missing on the data carrier.", "6b0c54f8f079"));
        string output=Path.Combine(folder,".mtdl-device-"+Guid.NewGuid().ToString("N")+profile.Extension);
        string[] encoders=plan.Mode=="remux"?["copy"]:profile.VideoCodec!="h264"?["software"]:
            plan.Encoder switch
            {
                "nvenc"=>["h264_nvenc"],"qsv"=>["h264_qsv"],"amf"=>["h264_amf"],"software"=>["libx264"],
                _=>["h264_nvenc","h264_qsv","h264_amf","libx264"]
            };
        bool published=false;
        try
        {
            foreach(string encoder in encoders)
            {
                token.ThrowIfCancellationRequested();
                if(!allowed())throw new OperationCanceledException(I18n.Diagnostic("The device transfer was terminated.", "8ddc072a103e"),token);
                long free=drive.AvailableFreeSpace;
                if(free<maximum || free-maximum<32L*1024*1024)throw new IOException(I18n.Diagnostic("The free memory is not enough for media output.", "4912fbce9a56"));
                progress("encoding",0,encoder);
                var info=TheaterConversionArguments(executable,original.Name,output,profile,plan,video,audio,subtitle,encoder,maximum);
                try
                {
                    await RunTheaterConversion(info,output,maximum,drive,allowed,bytes=>progress("encoding",bytes,encoder),token)
                        .ConfigureAwait(false);
                }
                catch(IOException error) when(error is not TheaterConversionInterrupted && encoders.Length>1 &&
                    encoder!=encoders[^1] && allowed() && !token.IsCancellationRequested)
                {
                    File.Delete(output);
                    continue;
                }
                token.ThrowIfCancellationRequested();
                if(!allowed())throw new OperationCanceledException(I18n.Diagnostic("The device transfer was terminated.", "8ddc072a103e"),token);
                long resultBytes=new FileInfo(output).Length;
                progress("checking",resultBytes,encoder);
                if(resultBytes<=0 || resultBytes>maximum)throw new IOException(I18n.Diagnostic("The media output exceeds its storage limit.", "11b05a42fa46"));
                var verified=await InspectTheaterFile(ffmpeg,output,token).ConfigureAwait(false)
                    ??throw new IOException(I18n.Diagnostic("The produced version could not be checked.", "c6696136b63b"));
                bool hasVideo=verified.Streams.Any(stream=>stream.Kind=="video" && !stream.AttachedPicture && stream.Codec==profile.VideoCodec);
                bool hasAudio=verified.Streams.Any(stream=>stream.Kind=="audio" && stream.Codec==profile.AudioCodec);
                if((video!=null)!=hasVideo || (audio!=null)!=hasAudio ||
                    verified.Streams.Count(stream=>stream.Kind=="video" && !stream.AttachedPicture)!=(video==null?0:1) ||
                    verified.Streams.Count(stream=>stream.Kind=="audio")!=(audio==null?0:1) ||
                    verified.Streams.Count(stream=>stream.Kind=="subtitle")!=(subtitle==null?0:1) ||
                    subtitle!=null && !verified.Streams.Any(stream=>stream.Kind=="subtitle" && stream.Codec=="mov_text"))
                    throw new IOException(I18n.Diagnostic("The tested media or subtitle tracks are missing from the generated version.", "e36f7b2f5cd1"));
                if(inspection.Seconds is double duration && (verified.Seconds is not double seconds ||
                    Math.Abs(seconds-duration)>Math.Clamp(duration*.001,1,3)))
                    throw new IOException(I18n.Diagnostic("The version produced does not correspond to the duration of the original.", "ad22b9168fa7"));
                if(File.GetLastWriteTimeUtc(original.Name).Ticks!=expectedModified ||
                    original.Length!=inspection.Bytes || LocalShareFiles.SampleSha256(original)!=expectedSample || !allowed())
                    throw new IOException(I18n.Diagnostic("The original file or output service has been modified.", "f4a07e69f467"));
                token.ThrowIfCancellationRequested();
                published=true;
                return new(output,resultBytes,File.GetLastWriteTimeUtc(output).Ticks,profile.Mime,encoder);
            }
            throw new IOException(I18n.Diagnostic("No encoder could generate the chosen media output.", "37cc98d33156"));
        }
        finally
        {
            if(!published)try{File.Delete(output);}
            catch(Exception error) when(error is IOException or UnauthorizedAccessException){}
        }
    }

    private static ProcessStartInfo TheaterConversionArguments(string executable,string source,string output,
        TheaterMediaPlanning.Output profile,TheaterMediaPlan plan,TheaterMediaStream? video,TheaterMediaStream? audio,
        TheaterMediaStream? subtitle,string encoder,long maximum)
    {
        var info=new ProcessStartInfo(executable)
        {
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,WorkingDirectory=Path.GetDirectoryName(output)!
        };
        void Add(params string[] values){foreach(string value in values)info.ArgumentList.Add(value);}
        Add("-hide_banner","-nostdin","-loglevel","error","-n","-protocol_whitelist","file","-format_whitelist",
            "mov,mpegts,matroska,webm,aac,mp3,flac,ogg,wav,avi,mpeg,asf,aiff,ac3,eac3","-i",source);
        foreach(var stream in new[]{video,audio,subtitle}.OfType<TheaterMediaStream>())
            Add("-map","0:"+stream.Index.ToString(CultureInfo.InvariantCulture));
        Add("-map_metadata","-1","-map_chapters","-1","-avoid_negative_ts","make_zero");
        if(plan.Mode=="remux")Add("-c","copy");
        else
        {
            if(video!=null)
            {
                int height=plan.MaximumHeight??throw new FormatException(I18n.Diagnostic("Video quality is missing.", "ee992c6316e5"));
                int maxWidth=Math.Max(2,(int)Math.Round(height*16d/9)&~1);
                int width=Math.Max(2,Math.Min(maxWidth,video.Width??maxWidth)&~1);
                string scale=FormattableString.Invariant($"scale=w={width}:h={height}:force_original_aspect_ratio=decrease:force_divisible_by=2");
                if(plan.ToneMap)
                    scale="zscale=t=linear:npl=100,format=gbrpf32le,zscale=p=bt709,tonemap=tonemap=hable:desat=0,"+
                        "zscale=t=bt709:m=bt709:r=tv,format=yuv420p,"+scale;
                Add("-vf",scale);
                if(plan.ToneMap)Add("-color_primaries","bt709","-color_trc","bt709","-colorspace","bt709");
                string codec=profile.VideoCodec=="mpeg2video"?"mpeg2video":encoder;
                Add("-c:v",codec);
                if(codec=="h264_nvenc")Add("-preset","p4","-pix_fmt","yuv420p");
                else if(codec=="h264_qsv")Add("-preset","medium","-pix_fmt","nv12");
                else if(codec=="h264_amf")Add("-quality","balanced","-pix_fmt","nv12");
                else if(codec=="libx264")Add("-preset","fast","-pix_fmt","yuv420p");
                else Add("-pix_fmt","yuv420p");
                if(profile.VideoCodec=="h264")Add("-profile:v","main");
                int rate=TheaterMediaPlanning.VideoRate(profile.Id,height);
                Add("-b:v",rate.ToString(CultureInfo.InvariantCulture),
                    "-maxrate",((int)(rate*1.4)).ToString(CultureInfo.InvariantCulture),
                    "-bufsize",checked(rate*2).ToString(CultureInfo.InvariantCulture));
            }
            if(audio!=null)Add("-c:a",profile.AudioCodec=="mp3"?"libmp3lame":profile.AudioCodec!,
                "-b:a",TheaterMediaPlanning.AudioRate.ToString(CultureInfo.InvariantCulture),"-ac","2","-ar","48000");
        }
        if(subtitle!=null)Add("-c:s","mov_text");
        if(audio?.Language is {Length:>0} spoken)Add("-metadata:s:a:0","language="+spoken);
        if(subtitle?.Language is {Length:>0} written)Add("-metadata:s:s:0","language="+written);
        if(subtitle!=null)Add("-disposition:s:0",subtitle.Forced?"forced":subtitle.HearingImpaired?"hearing_impaired":"0");
        if(profile.Id is "mp4" or "m4a")Add("-movflags","+faststart","-f","mp4");
        else if(profile.Id=="ts")Add("-f","mpegts");
        else if(profile.Id=="mpeg2")Add("-f","mpeg");
        else Add("-f","mp3");
        Add("-fs",maximum.ToString(CultureInfo.InvariantCulture),output);
        return info;
    }

    private static async Task RunTheaterConversion(ProcessStartInfo info,string output,long maximum,DriveInfo drive,Func<bool> allowed,
        Action<long> progress,CancellationToken token)
    {
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(token);
        string? failure=null;
        var encoding=RunFfmpeg(info,output,stop.Token,"The compatible media output could not be generated");
        var monitor=Monitor();
        try{await encoding.ConfigureAwait(false);}
        catch(OperationCanceledException) when(!token.IsCancellationRequested && Volatile.Read(ref failure)!=null)
        {throw new TheaterConversionInterrupted(failure!);}
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);
            await monitor.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
        async Task Monitor()
        {
            var lastChange=DateTimeOffset.UtcNow;
            long last=-1;
            while(!stop.IsCancellationRequested && !encoding.IsCompleted)
            {
                await Task.Delay(500,stop.Token).ConfigureAwait(false);
                long bytes=0;
                try{if(File.Exists(output))bytes=new FileInfo(output).Length;}
                catch(IOException){}
                if(bytes!=last){last=bytes;lastChange=DateTimeOffset.UtcNow;progress(bytes);}
                string? error=null;
                try
                {
                    if(!allowed())error="The release for the target device has been terminated.";
                    else if(bytes>maximum || drive.AvailableFreeSpace<32L*1024*1024)error="The storage limit of the media output is reached.";
                    else if(DateTimeOffset.UtcNow-lastChange>TimeSpan.FromMinutes(10))error="The media output is not making any progress.";
                }
                catch(Exception problem) when(problem is IOException or UnauthorizedAccessException or FormatException)
                {error="The output service or data carrier is no longer available.";}
                if(error==null)continue;
                Volatile.Write(ref failure,error);
                await stop.CancelAsync().ConfigureAwait(false);
                return;
            }
        }
    }
}
