using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record DlnaStreamingOptions(bool Enabled=false,int Height=1080,int VideoKbps=4500,string Encoder="auto");
public sealed record DlnaStreamingStatus(int Active=0,long Transferred=0,string? Encoder=null,string? Issue=null);

internal static class DlnaLiveTranscode
{
    internal static DlnaStreamingOptions Validate(DlnaStreamingOptions? requested)
    {
        var options=requested??new();
        if(options.Height is not (480 or 720 or 1080 or 2160)||options.VideoKbps is <500 or >20000||
            options.Encoder is not ("auto" or "software" or "nvenc" or "qsv" or "amf"))
            throw new FormatException(I18n.Diagnostic("Check DLNA streaming quality or encoder.", "c3504ed750a5"));
        return options;
    }
    internal static string? AlternateMime(string path,string mime)
    {
        string extension=Path.GetExtension(path).ToLowerInvariant();
        if(extension is ".m3u" or ".m3u8" or ".mpd" or ".asx" or ".pls" or ".xspf")return null;
        if(mime.StartsWith("video/",StringComparison.Ordinal))return "video/mp2t";
        if(mime.StartsWith("audio/",StringComparison.Ordinal)&&mime!="audio/mpeg")return "audio/mpeg";
        return null;
    }
    internal static string Protocol(string mime)=>"http-get:*:"+mime+":DLNA.ORG_OP=00;DLNA.ORG_CI=1";
    private static string[] Encoders(bool video,DlnaStreamingOptions options)=>!video?["libmp3lame"]:options.Encoder switch
    {
        "nvenc"=>["h264_nvenc"],"qsv"=>["h264_qsv"],"amf"=>["h264_amf"],"software"=>["libx264"],
        _=>["h264_nvenc","h264_qsv","h264_amf","libx264"]
    };
    private static ProcessStartInfo Arguments(string executable,DlnaLibraryServer.FileInput file,string mime,DlnaStreamingOptions options,string encoder)
    {
        var info=new ProcessStartInfo(executable)
        {
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,
            WorkingDirectory=Path.GetDirectoryName(file.Path)!
        };
        void Add(params string[] args){foreach(string arg in args)info.ArgumentList.Add(arg);}
        Add("-hide_banner","-nostdin","-loglevel","error","-protocol_whitelist","file,pipe",
            "-format_whitelist","mov,mpegts,matroska,webm,aac,mp3,flac,ogg,wav,avi,mpeg,asf,aiff,ac3,eac3",
            "-readrate","2","-fflags","+genpts","-i",file.Path,"-map_metadata","-1","-map_chapters","-1","-sn","-dn");
        if(mime=="video/mp2t")
        {
            int width=options.Height*16/9/2*2;
            int rate=options.VideoKbps;
            string scale=FormattableString.Invariant($"scale=w='min({width},iw)':h='min({options.Height},ih)':force_original_aspect_ratio=decrease:force_divisible_by=2");
            string pixels=encoder is "h264_qsv" or "h264_amf"?"nv12":"yuv420p";
            Add("-map","0:V:0","-map","0:a:0?","-vf",scale,"-pix_fmt",pixels,"-c:v",encoder,
                "-profile:v","main","-bf","0","-g","48","-b:v",rate.ToString(CultureInfo.InvariantCulture)+"k",
                "-maxrate",rate.ToString(CultureInfo.InvariantCulture)+"k","-bufsize",(rate*2).ToString(CultureInfo.InvariantCulture)+"k");
            if(encoder=="libx264")Add("-preset","veryfast","-tune","zerolatency");
            if(encoder=="h264_nvenc")Add("-preset","p3","-tune","ll");
            Add("-c:a","aac","-b:a","192k","-ar","48000","-ac","2","-mpegts_flags","+resend_headers",
                "-muxdelay","0","-muxpreload","0","-f","mpegts");
        }
        else Add("-map","0:a:0","-vn","-c:a","libmp3lame","-b:a","192k","-ar","44100","-ac","2",
            "-write_xing","0","-f","mp3");
        Add("-avoid_negative_ts","make_zero","-flush_packets","1","pipe:1");
        return info;
    }
    private static bool InitialData(string mime,ReadOnlySpan<byte> data)
    {
        if(mime=="video/mp2t")return data.Length>=188&&data[0]==0x47&&(data.Length<376||data[188]==0x47);
        return data.Length>=3&&(data[..3].SequenceEqual("ID3"u8)||data[0]==0xff&&(data[1]&0xe0)==0xe0);
    }
    internal static async Task Run(string ffmpeg,DlnaLibraryServer.FileInput file,string mime,DlnaStreamingOptions options,
        Func<bool> allowed,Stream output,Func<CancellationToken,Task> headers,Action<string> active,Action<int> transferred,CancellationToken owner)
    {
        string executable=MediaMuxer.LocalExecutable(ffmpeg);
        if(executable.Length==0)throw new IOException(I18n.Diagnostic("FFmpeg for DLNA streaming.", "94cd48863e56"));
        using var original=LocalShareFiles.Open(file.Path,true);
        if(original.Length!=file.Bytes||File.GetLastWriteTimeUtc(original.Name).Ticks!=file.Modified||
            LocalShareFiles.SampleSha256(original)!=file.Sample||!allowed())throw new IOException(I18n.Diagnostic("The shared media file has been changed.", "0eab4031b16f"));
        string[] encoders=Encoders(mime=="video/mp2t",options);
        foreach(string encoder in encoders)
        {
            owner.ThrowIfCancellationRequested();if(!allowed())throw new OperationCanceledException(owner);
            bool started=false;
            using var job=ManagedHelperProcess.CreateJob();
            using var process=ManagedHelperProcess.Start(Arguments(executable,file,mime,options,encoder),
                "FFmpeg could not open the selected media stream.",job);
            using var idle=CancellationTokenSource.CreateLinkedTokenSource(owner);
            var drain=process.StandardError.BaseStream.CopyToAsync(Stream.Null,owner);
            try
            {
                active(encoder);
                var input=process.StandardOutput.BaseStream;
                byte[] buffer=new byte[65536];int initial=0;
                int minimum=mime=="video/mp2t"?376:3;
                idle.CancelAfter(TimeSpan.FromSeconds(20));
                while(initial<minimum)
                {
                    int count=await input.ReadAsync(buffer.AsMemory(initial),idle.Token).ConfigureAwait(false);
                    if(count==0)break;initial+=count;
                }
                if(!InitialData(mime,buffer.AsSpan(0,initial)))throw new IOException(I18n.Diagnostic("The encoder did not provide compatible stream data.", "c95e5e68165d"));
                if(!allowed())throw new OperationCanceledException(owner);
                started=true;await headers(idle.Token).ConfigureAwait(false);
                await output.WriteAsync(buffer.AsMemory(0,initial),idle.Token).ConfigureAwait(false);transferred(initial);
                while(allowed())
                {
                    idle.CancelAfter(TimeSpan.FromSeconds(25));
                    int count=await input.ReadAsync(buffer,idle.Token).ConfigureAwait(false);
                    if(count==0)break;
                    if(!allowed())throw new OperationCanceledException(owner);
                    await output.WriteAsync(buffer.AsMemory(0,count),idle.Token).ConfigureAwait(false);transferred(count);
                }
                if(!allowed())throw new OperationCanceledException(owner);
                await process.WaitForExitAsync(idle.Token).ConfigureAwait(false);
                if(process.ExitCode!=0||original.Length!=file.Bytes||File.GetLastWriteTimeUtc(original.Name).Ticks!=file.Modified)
                    throw new IOException(I18n.Diagnostic("The ongoing DLNA conversion was interrupted.", "cd8781358689"));
                return;
            }
            catch(Exception error)when(!started&&encoder!=encoders[^1]&&allowed()&&!owner.IsCancellationRequested&&
                (error is IOException or OperationCanceledException))
            {
                // A different encoder may be attempted only before the HTTP body starts.
            }
            finally
            {
                try{if(!process.HasExited)process.Kill(entireProcessTree:true);}
                catch(Exception error)when(error is InvalidOperationException or System.ComponentModel.Win32Exception){}
                job.Dispose();await drain.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
        throw new IOException(I18n.Diagnostic("It was not possible to start a compatible DLNA encoder.", "b3b0617deab8"));
    }
}
