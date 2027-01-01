using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace MultiTunnelDL.Core;

internal static partial class MediaMuxer
{
    internal static Task AddLiveCaptions(string? ffmpeg,string input,string webVtt,BroadcastCaptionTrack track,
        Action<long>? checkOutput,CancellationToken token)=>AddLiveCaptions(ffmpeg,input,webVtt,null,track,checkOutput,token);

    internal static async Task AddLiveCaptions(string? ffmpeg,string input,string? webVtt,byte[]? pgs,BroadcastCaptionTrack track,
        Action<long>? checkOutput,CancellationToken token)
    {
        string executable=LocalExecutable(ffmpeg);
        string? probe=RecordingProbe(ffmpeg);
        if(executable.Length==0||probe==null)
            throw new IOException(I18n.Diagnostic("Set up for embedding live subtitles FFmpeg and FFprobe.", "b461a28ab060"));
        string media=LocalShareFiles.ValidatePath(input);
        string folder=Path.GetDirectoryName(media)!;
        long sourceBytes=new FileInfo(media).Length;
        byte[]? text=webVtt==null?null:new UTF8Encoding(false).GetBytes(webVtt);
        if(text==null&&pgs==null||text!=null&&(text.Length is <9 or >32*1024*1024)||
            pgs!=null&&(pgs.Length is <13 or >64*1024*1024||!pgs.AsSpan().StartsWith("PG"u8)))
            throw new IOException(I18n.Diagnostic("Invalid subtitle recording.", "6d6699ec34c4"));
        long captionBytes=(text?.LongLength??0)+(pgs?.LongLength??0);
        if(new DriveInfo(Path.GetPathRoot(media)!).AvailableFreeSpace<sourceBytes+captionBytes*2)
            throw new IOException(I18n.Diagnostic("Memory for the subtitle track is missing from the recording data carrier.", "98ae1d31960a"));
        string prefix=Path.Combine(folder,"mtdl-media-"+Guid.NewGuid().ToString("N"));
        string output=prefix+".part";
        var captions=new List<(string Path,string InputFormat,string Code,string OutputCodec,byte[] Data)>();
        if(text!=null)captions.Add((prefix+".vtt","webvtt","srt","subrip",text));
        if(pgs!=null)captions.Add((prefix+".sup","sup","copy","hdmv_pgs_subtitle",pgs));
        try
        {
            using var before=await ProbeRecording(probe,media,false,token).ConfigureAwait(false);
            var original=Streams(before.RootElement);
            int subtitleIndex=original.Count(stream=>TrackType(stream)=="subtitle");
            int videos=original.Count(stream=>TrackType(stream)=="video"),audio=original.Count(stream=>TrackType(stream)=="audio");
            if(videos+audio==0)throw new IOException(I18n.Diagnostic("The recording does not contain any media.", "e7121ec67b24"));
            foreach(var caption in captions)
            {
                await using var file=new FileStream(caption.Path,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true);
                await file.WriteAsync(caption.Data,token).ConfigureAwait(false);
            }
            var info=new ProcessStartInfo(executable)
            {
                UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,WorkingDirectory=folder
            };
            void Add(params string[] arguments){foreach(string argument in arguments)info.ArgumentList.Add(argument);}
            Add("-hide_banner","-nostdin","-loglevel","error","-n",
                "-protocol_whitelist","file","-format_whitelist","mov,mpegts,matroska,webm,aac,mp3,ac3,eac3","-i",media);
            foreach(var caption in captions)
                Add("-protocol_whitelist","file","-format_whitelist",caption.InputFormat,"-f",caption.InputFormat,"-i",caption.Path);
            Add("-map","0:v?","-map","0:a?","-map","0:s?");
            for(int i=0;i<captions.Count;i++)Add("-map",(i+1).ToString(CultureInfo.InvariantCulture)+":0");
            Add("-c","copy");
            for(int i=0;i<captions.Count;i++)
            {
                string index=(subtitleIndex+i).ToString(CultureInfo.InvariantCulture);
                Add("-c:s:"+index,captions[i].Code);
                if(TvLibrary.Code(track.Language) is {Length:>0} language)Add("-metadata:s:s:"+index,"language="+language);
                Add("-disposition:s:"+index,track.Forced?(track.HearingImpaired?"forced+hearing_impaired":"forced"):
                    track.HearingImpaired?"hearing_impaired":"0");
            }
            Add("-f","matroska",output);
            await RunFfmpeg(info,output,token,"FFmpeg could not embed the live subtitles").ConfigureAwait(false);
            using var after=await ProbeRecording(probe,output,false,token).ConfigureAwait(false);
            var combined=Streams(after.RootElement);
            var subtitleTracks=combined.Where(stream=>TrackType(stream)=="subtitle").ToArray();
            if(combined.Count(stream=>TrackType(stream)=="video")!=videos||
                combined.Count(stream=>TrackType(stream)=="audio")!=audio||subtitleTracks.Length!=subtitleIndex+captions.Count)
                throw new IOException(I18n.Diagnostic("The tested recording does not contain the expected traces.", "7065176bd10c"));
            for(int i=0;i<captions.Count;i++)
            {
                var subtitle=subtitleTracks[subtitleIndex+i];
                if(!subtitle.TryGetProperty("codec_name",out var codec)||codec.GetString()!=captions[i].OutputCodec||
                    TvLibrary.Code(track.Language) is {Length:>0} expected&&TrackLanguage(subtitle)!=expected)
                    throw new IOException(I18n.Diagnostic("The tested subtitle track has an unexpected format or incorrect language.", "7e146fde11e7"));
            }
            if(Duration(before.RootElement) is double originalSeconds&&Duration(after.RootElement) is double outputSeconds&&
                Math.Abs(outputSeconds-originalSeconds)>Math.Clamp(originalSeconds*.01,2,10))
                throw new IOException(I18n.Diagnostic("The media duration has changed during embedding.", "57a53616d3c9"));
            token.ThrowIfCancellationRequested();
            checkOutput?.Invoke(new FileInfo(output).Length);
            File.Move(output,media,overwrite:true);
        }
        finally
        {
            foreach(string temporary in captions.Select(caption=>caption.Path).Append(output))
                try{File.Delete(temporary);}
                catch(Exception error)when(error is IOException or UnauthorizedAccessException){}
        }
    }
    private static JsonElement[] Streams(JsonElement root)=>
        root.TryGetProperty("streams",out var streams)&&streams.ValueKind==JsonValueKind.Array?
            streams.EnumerateArray().ToArray():throw new IOException(I18n.Diagnostic("The media traces could not be checked.", "e5833cb3819a"));
    private static double? Duration(JsonElement root)=>
        root.TryGetProperty("format",out var format)&&format.TryGetProperty("duration",out var duration)&&
        duration.ValueKind==JsonValueKind.String&&double.TryParse(duration.GetString(),NumberStyles.Float,
            CultureInfo.InvariantCulture,out double seconds)&&double.IsFinite(seconds)&&seconds>0?seconds:null;
}
