using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record RecordingMediaVerification(string Status,string Format,long Bytes,double? Seconds,int? VideoTracks,int? AudioTracks,
    int? SubtitleTracks=null,string[]? AudioLanguages=null,string[]? SubtitleLanguages=null,bool? AudioDescription=null,bool? HearingImpaired=null,
    string? AudioDescriptionEvidence=null,string? HearingImpairedEvidence=null,string? AudioLanguageEvidence=null,
    bool? SelectionVerified=null,int? SelectedProgramme=null,int? SourceVideoPid=null,int[]? SourceAudioPids=null,
    int[]? SourceSubtitlePids=null);

internal static partial class MediaMuxer
{
    internal static async Task<RecordingMediaVerification> VerifyRecording(string file,string extension,string? ffmpeg,
        BroadcastRecording recording,DateTimeOffset? capturedStart,DateTimeOffset? capturedEnd,CancellationToken token,
        AudioMetadata? declaredAudio=null,bool declaredHearingImpairedSubtitles=false)
    {
        using var input=LocalShareFiles.Open(file,true);
        byte[] header=new byte[1024];
        int count=await input.ReadAtLeastAsync(header,header.Length,throwOnEndOfStream:false,cancellationToken:token).ConfigureAwait(false);
        if(!RecordingHeader(header,count,extension))
        {
            string? audioFormat=recording.Radio && extension.Equals(".ts",StringComparison.OrdinalIgnoreCase)?
                new[]{".aac",".mp3",".ogg",".flac",".wav"}.FirstOrDefault(ext=>RecordingHeader(header,count,ext)):null;
            extension=audioFormat??throw new IOException(I18n.Diagnostic("The received media format is incomplete or not readable.", "ed8c8dc979c1"));
        }
        long size=input.Length;
        string? probe=RecordingProbe(ffmpeg);
        if(probe==null)
        {
            if(recording.StreamSelection!=null || recording.Route==TunerConfig.Route && recording.Track!=null)
                throw new IOException(I18n.Diagnostic("FFprobe is required for the examination of the selected tonal languages.", "186289ec1b33"));
            return new("header",extension,size,null,null,null);
        }
        using var document=await ProbeRecording(probe,input.Name,false,token).ConfigureAwait(false);
        var root=document.RootElement;
        if(!root.TryGetProperty("streams",out var streams) || streams.ValueKind!=JsonValueKind.Array)
            throw new IOException(I18n.Diagnostic("No readable media traces were found in the recording.", "4e019185a921"));
        int videos=0,audio=0,subtitles=0;
        var languages=new HashSet<string>(StringComparer.Ordinal);
        var subtitleLanguages=new HashSet<string>(StringComparer.Ordinal);
        bool audioDescription=false,hearingImpaired=false;
        foreach(var stream in streams.EnumerateArray())
        {
            if(!stream.TryGetProperty("codec_type",out var type))continue;
            if(type.GetString()=="video")videos++;
            if(type.GetString()=="audio")
            {
                audio++;
                languages.Add(TrackLanguage(stream));
                audioDescription|=TrackDisposition(stream,"visual_impaired") || TrackDisposition(stream,"descriptions");
            }
            if(type.GetString()=="subtitle")
            {
                subtitles++;
                subtitleLanguages.Add(TrackLanguage(stream));
            }
            hearingImpaired|=TrackDisposition(stream,"hearing_impaired");
        }
        if(recording.Radio?audio==0:videos==0 || recording.Track!=null && audio==0)
            throw new IOException(I18n.Diagnostic("A required image or sound track is missing from the recording.", "22f2a8ca38c8"));
        if(recording.Route==TunerConfig.Route && recording.Track is {} required &&
            required.Split('+').Any(code=>!languages.Contains(code)))
            throw new IOException(I18n.Diagnostic("A selected tonal language is missing from the recording.", "e3e6e00e6311"));
        string? descriptionEvidence=audioDescription?"stream-disposition":null;
        string? hearingEvidence=hearingImpaired?"stream-disposition":null;
        string? languageEvidence=languages.Any(code=>code!="")?"stream-tags":null;
        if(audio>0 && declaredAudio!=null && (declaredAudio.Exact || audio==1))
        {
            string declaredLanguage=TvLibrary.Code(declaredAudio.Language);
            if(declaredLanguage!="")
            {
                if(!languages.Contains(declaredLanguage))languages.Add(declaredLanguage);
                languageEvidence="manifest-declared-audio";
            }
            if(declaredAudio.AudioDescription){audioDescription=true;descriptionEvidence="manifest-declared-audio";}
            if(declaredAudio.EnhancedSpeech){hearingImpaired=true;hearingEvidence="manifest-declared-audio";}
        }
        if(subtitles>0 && declaredHearingImpairedSubtitles && hearingEvidence!="manifest-declared-audio")
        {hearingImpaired=true;hearingEvidence="manifest-declared-subtitle";}
        if(recording.Route!=TunerConfig.Route && recording.Track is {} selectedLanguage &&
            selectedLanguage.Split('+').Select(TvLibrary.Code).Any(code=>code!=""&&!languages.Contains(code)))
            throw new IOException(I18n.Diagnostic("The selected tone language could not be confirmed in the recorded media file.", "9b44ca1ac7f5"));
        double? seconds=null;
        if(root.TryGetProperty("format",out var format) && format.TryGetProperty("duration",out var duration) &&
            duration.ValueKind==JsonValueKind.String && double.TryParse(duration.GetString(),NumberStyles.Float,
                CultureInfo.InvariantCulture,out var measured) && double.IsFinite(measured) && measured>0)
            seconds=measured;
        if(seconds is double actual && capturedStart is {} first && capturedEnd is {} last)
        {
            double expected=Math.Max(0,(last-first).TotalSeconds);
            if(actual+Math.Clamp(expected*.05,8,30)<expected)
                throw new IOException(I18n.Diagnostic("The readable media duration is shorter than the received recording time.", "04d9703e629f"));
        }
        return new(seconds.HasValue?"tracks-duration":"tracks",extension,size,seconds,videos,audio,subtitles,
            languages.Where(code=>code!="").Order(StringComparer.Ordinal).ToArray(),
            subtitleLanguages.Where(code=>code!="").Order(StringComparer.Ordinal).ToArray(),audioDescription,hearingImpaired,
            descriptionEvidence,hearingEvidence,languageEvidence);
    }

    internal static Task<RecordingMediaVerification> SelectTunerAudio(string file,string? ffmpeg,BroadcastRecording recording,
        DateTimeOffset? capturedStart,DateTimeOffset? capturedEnd,CancellationToken token)=>
        SelectRecordingStreams(file,ffmpeg,recording,capturedStart,capturedEnd,token);

    internal static async Task<RecordingMediaVerification> SelectRecordingStreams(string file,string? ffmpeg,BroadcastRecording recording,
        DateTimeOffset? capturedStart,DateTimeOffset? capturedEnd,CancellationToken token,Action<long>? outputCheck=null)
    {
        var executable=LocalExecutable(ffmpeg);
        var probe=RecordingProbe(ffmpeg);
        if(executable.Length==0 || probe==null)
            throw new IOException(I18n.Diagnostic("Set up for the sound track selection FFmpeg and FF sample.", "243263fe8499"));
        string path=LocalShareFiles.ValidatePath(file);
        string[] required=recording.Track?.Split('+').Select(TvLibrary.Code).Distinct(StringComparer.Ordinal).ToArray()??[];
        var selection=recording.StreamSelection;
        using var document=await ProbeRecording(probe,path,true,token).ConfigureAwait(false);
        var root=document.RootElement;
        if(!root.TryGetProperty("streams",out var all) || all.ValueKind!=JsonValueKind.Array)
            throw new IOException(I18n.Diagnostic("The transport stream has no legible tracks.", "7afcb128bfa5"));
        var groups=root.TryGetProperty("programs",out var programs) && programs.ValueKind==JsonValueKind.Array &&
            programs.GetArrayLength()>0?programs.EnumerateArray().Where(program=>program.TryGetProperty("streams",out var rows) &&
                rows.ValueKind==JsonValueKind.Array).Select(program=>(Programme:TrackNumber(program,"program_id")??TrackNumber(program,"program_num"),Rows:program.GetProperty("streams"))).ToArray():
                [(Programme:(int?)null,Rows:all)];
        var matches=new List<(int? Programme,JsonElement[] Video,JsonElement[] Audio,JsonElement[] Subtitle)>();
        foreach(var group in groups)
        {
            if(selection?.Programme is int programme&&programme!=group.Programme)continue;
            var rows=group.Rows.EnumerateArray().Where(stream=>TrackNumber(stream,"index").HasValue).ToArray();
            var video=recording.Radio?Array.Empty<JsonElement>():rows.Where(stream=>TrackType(stream)=="video"&&
                !TrackDisposition(stream,"attached_pic")&&(selection?.VideoPid==null||TrackNumber(stream,"id")==selection.VideoPid)).Take(1).ToArray();
            var audio=rows.Where(stream=>TrackType(stream)=="audio"&&!TrackDisposition(stream,"dependent")&&
                (selection?.AudioPids is {} pids?pids.Contains(TrackNumber(stream,"id")??-1):required.Length==0||required.Contains(TrackLanguage(stream)))).ToArray();
            var subtitles=rows.Where(stream=>TrackType(stream)=="subtitle"&&
                (selection?.SubtitlePids==null||selection.SubtitlePids.Contains(TrackNumber(stream,"id")??-1))).ToArray();
            if(!recording.Radio&&video.Length==0||recording.Radio&&audio.Length==0||
                required.Any(language=>!audio.Any(stream=>TrackLanguage(stream)==language))||
                selection?.AudioPids is {} a&&a.Any(pid=>!audio.Any(stream=>TrackNumber(stream,"id")==pid))||
                selection?.SubtitlePids is {} s&&s.Any(pid=>!subtitles.Any(stream=>TrackNumber(stream,"id")==pid)))continue;
            matches.Add((group.Programme,video,audio,subtitles));
        }
        if(matches.Count!=1)
            throw new IOException(matches.Count==0?I18n.Diagnostic("The selected image, sound or subtitle tracks are missing in the received program.", "082f6267fc36"):
                "Several programmes contain the same languages, and the television programme is not clear.");
        var selected=matches[0];
        TransportStreamSignal.DescriptionTimeline[] descriptions=[];
        if(recording.ExpectAudioDescription||selection?.DescriptionPids is {Length:>0})
        {
            descriptions=await TransportStreamSignal.ReadDescriptionTimelines(path,selected.Programme,
                selected.Audio.Select(stream=>TrackNumber(stream,"id")).OfType<int>().ToArray(),required,token,selection?.DescriptionPids).ConfigureAwait(false);
            if(selection?.DescriptionPids is {} expected&&expected.Any(pid=>!descriptions.Any(item=>item.Pair.Description.Pid==pid)))
                throw new IOException(I18n.Diagnostic("The selected DVB diode script is missing.", "54beccc06c0d"));
            if(descriptions.Length>0)
            {
                var rawPids=descriptions.Select(item=>item.Pair.Description.Pid).ToHashSet();
                selected.Audio=selected.Audio.Where(stream=>!rawPids.Contains(TrackNumber(stream,"id")??-1)).ToArray();
                if(selected.Audio.Length==0)throw new IOException(I18n.Diagnostic("Main audio for audio description is missing.", "ceeab57c02a1"));
            }
        }
        var streams=selected.Video.Concat(selected.Audio).Concat(selected.Subtitle).Select(stream=>TrackNumber(stream,"index")!.Value)
            .Distinct().ToArray();
        var folder=Path.GetDirectoryName(path)!;
        long originalLength=new FileInfo(path).Length;
        long estimatedExtra=descriptions.Length==0?0:Math.Min(originalLength,checked((long)Math.Ceiling(Math.Max(1,(recording.End-recording.Start).TotalSeconds)*24000)*descriptions.Length));
        if(new DriveInfo(Path.GetPathRoot(path)!).AvailableFreeSpace<checked(originalLength+estimatedExtra))
            throw new IOException(I18n.Diagnostic("Memories for the sound track selection are missing from the recording data carrier.", "f949224bcbf6"));
        string output=Path.Combine(folder,"mtdl-media-"+Guid.NewGuid().ToString("N")+".part");
        bool transportOutput=selected.Programme.HasValue&&selected.Subtitle.Any(stream=>
            stream.TryGetProperty("codec_name",out var codec)&&codec.GetString()=="dvb_teletext");
        string outputExtension=transportOutput?".ts":".mkv";
        var info=new ProcessStartInfo(executable)
        {
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,WorkingDirectory=folder
        };
        foreach(string value in new[]{"-hide_banner","-nostdin","-loglevel","error","-n",
            "-protocol_whitelist","file","-format_whitelist","mpegts,mov,matroska,webm,aac,mp3,flac,ogg,wav","-i",path})
            info.ArgumentList.Add(value);
        foreach(int stream in streams)
        {
            info.ArgumentList.Add("-map");
            info.ArgumentList.Add("0:"+stream.ToString(CultureInfo.InvariantCulture));
        }
        string? filterScript=null;
        var mixed=new List<(TransportStreamSignal.DescriptionTimeline Timeline,TvDescriptionMetadataFilter.Filter Filter)>();
        if(descriptions.Length>0)
        {
            var rows=groups.First(group=>group.Programme==selected.Programme).Rows.EnumerateArray().ToArray();
            double? start=null;
            if(root.TryGetProperty("format",out var format)&&format.TryGetProperty("start_time",out var value)&&
                value.ValueKind==JsonValueKind.String&&double.TryParse(value.GetString(),NumberStyles.Float,CultureInfo.InvariantCulture,out double seconds)&&double.IsFinite(seconds))
                start=seconds;
            var settings=TvDescriptionMix.Snapshot();
            foreach(var timeline in descriptions)
            {
                var main=rows.FirstOrDefault(stream=>TrackNumber(stream,"id")==timeline.Pair.Main.Pid&&TrackType(stream)=="audio");
                var description=rows.FirstOrDefault(stream=>TrackNumber(stream,"id")==timeline.Pair.Description.Pid&&TrackType(stream)=="audio");
                if(main.ValueKind==JsonValueKind.Undefined||description.ValueKind==JsonValueKind.Undefined||
                    TrackNumber(main,"index") is not int mainIndex||TrackNumber(description,"index") is not int descriptionIndex||
                    timeline.MainFirstPts==null||timeline.DescriptionFirstPts==null)
                    throw new IOException(I18n.Diagnostic("The selected DVB audio tracks could not be assigned in time.", "77b23cff972d"));
                var filter=TvDescriptionMetadataFilter.Build(timeline,mainIndex,descriptionIndex,
                    TrackNumber(main,"channels")??0,start,settings,mixed.Count,
                    main.TryGetProperty("channel_layout",out var layout)&&layout.ValueKind==JsonValueKind.String?layout.GetString():null);
                mixed.Add((timeline,filter));
            }
        }
        try
        {
            if(mixed.Count>0)
            {
                if(mixed.Any(item=>item.Filter.MetadataApplied))
                {
                    // Preserve the demuxer's common presentation line and
                    // rebase it once for all copied and newly encoded tracks.
                    info.ArgumentList.Insert(0,"-start_at_zero");info.ArgumentList.Insert(0,"-copyts");
                }
                filterScript=Path.Combine(folder,"mtdl-ad-"+Guid.NewGuid().ToString("N")+".filter");
                string graph=string.Join(";"+Environment.NewLine,mixed.Select(item=>item.Filter.Graph));
                await File.WriteAllTextAsync(filterScript,graph,new UTF8Encoding(false),token).ConfigureAwait(false);
                info.ArgumentList.Add("-filter_complex_script");info.ArgumentList.Add(filterScript);
                for(int index=0;index<mixed.Count;index++)
                {
                    info.ArgumentList.Add("-map");info.ArgumentList.Add("[ad"+index.ToString(CultureInfo.InvariantCulture)+"]");
                }
            }
            info.ArgumentList.Add("-c");info.ArgumentList.Add("copy");
            for(int index=0;index<mixed.Count;index++)
            {
                string stream=(selected.Audio.Length+index).ToString(CultureInfo.InvariantCulture);
                foreach(string argument in new[]{"-c:a:"+stream,"aac","-b:a:"+stream,"192k",
                    "-metadata:s:a:"+stream,"language="+mixed[index].Timeline.Pair.Language,
                    "-metadata:s:a:"+stream,"title=Audiodeskription (Receiver-Mix)","-disposition:a:"+stream,"visual_impaired+descriptions"})
                    info.ArgumentList.Add(argument);
            }
            foreach(string value in new[]{"-f",transportOutput?"mpegts":"matroska",output})info.ArgumentList.Add(value);
            await RunFfmpeg(info,output,token,"FFmpeg could not take over the soundtracks").ConfigureAwait(false);
            var verified=await VerifyRecording(output,outputExtension,ffmpeg,recording,capturedStart,capturedEnd,token,
                mixed.Count>0?new AudioMetadata("Audio description",mixed[0].Timeline.Pair.Language,true,false,true):null).ConfigureAwait(false);
            if(verified.VideoTracks!=selected.Video.Length||verified.AudioTracks!=selected.Audio.Length+mixed.Count||
                verified.SubtitleTracks!=selected.Subtitle.Length)
                throw new IOException(I18n.Diagnostic("The selected tracks could not be fully confirmed in the new file.", "75ffbf60df64"));
            outputCheck?.Invoke(verified.Bytes);
            token.ThrowIfCancellationRequested();
            File.Move(output,path,overwrite:true);
            return verified with{SelectionVerified=true,SelectedProgramme=selected.Programme,
                SourceVideoPid=selected.Video.Length==0?null:TrackNumber(selected.Video[0],"id"),
                SourceAudioPids=selected.Audio.Select(stream=>TrackNumber(stream,"id")).OfType<int>().Concat(mixed.Select(item=>item.Timeline.Pair.Description.Pid)).Distinct().ToArray(),
                AudioDescriptionEvidence=mixed.Count==0?verified.AudioDescriptionEvidence:mixed.All(item=>item.Filter.MetadataApplied)?"dvb-pes-ad-metadata-mix":
                    mixed.Any(item=>item.Filter.MetadataApplied)?"dvb-ad-metadata-and-signal-mix":"dvb-receiver-mix",
                SourceSubtitlePids=selected.Subtitle.Select(stream=>TrackNumber(stream,"id")).OfType<int>().ToArray()};
        }
        finally{File.Delete(output);if(filterScript!=null)File.Delete(filterScript);}
    }

    private static string? TrackType(JsonElement stream)=>stream.TryGetProperty("codec_type",out var type)?type.GetString():null;
    private static int? TrackNumber(JsonElement stream,string key)
    {
        if(!stream.TryGetProperty(key,out var value))return null;
        if(value.ValueKind==JsonValueKind.Number&&value.TryGetInt32(out int number))return number;
        if(value.ValueKind!=JsonValueKind.String)return null;
        string? text=value.GetString();
        if(text?.StartsWith("0x",StringComparison.OrdinalIgnoreCase)==true)
            return int.TryParse(text.AsSpan(2),NumberStyles.HexNumber,CultureInfo.InvariantCulture,out number)?number:null;
        return int.TryParse(text,NumberStyles.Integer,CultureInfo.InvariantCulture,out number)?number:null;
    }
    private static string TrackLanguage(JsonElement stream)=>stream.TryGetProperty("tags",out var tags) &&
        tags.TryGetProperty("language",out var language)?TvLibrary.Code(language.GetString()):"";
    private static bool TrackDisposition(JsonElement stream,string key)=>stream.TryGetProperty("disposition",out var disposition) &&
        disposition.TryGetProperty(key,out var value) && value.ValueKind==JsonValueKind.Number && value.TryGetInt32(out int number) && number==1;

    private static async Task<JsonDocument> ProbeRecording(string probe,string file,bool programs,CancellationToken token,bool detailed=false,
        bool chapters=false,bool lyrics=false)
    {

        using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        var info=new ProcessStartInfo(probe)
        {
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,
            WorkingDirectory=Path.GetDirectoryName(probe)!
        };
        foreach(string argument in new[]{"-v","error","-protocol_whitelist","file",
            "-format_whitelist",detailed?"mov,mpegts,matroska,webm,aac,mp3,flac,ogg,wav,avi,mpeg,asf,aiff,ac3,eac3,png_pipe,jpeg_pipe,webp_pipe,gif,bmp_pipe":
                "mov,mpegts,matroska,webm,aac,mp3,flac,ogg,wav",
            "-probesize","8388608","-analyzeduration","5000000"})
            info.ArgumentList.Add(argument);
        if(programs)
        {
            info.ArgumentList.Add("-show_programs");
            info.ArgumentList.Add("-show_format");
            info.ArgumentList.Add("-show_streams");
        }
        else
        {
            info.ArgumentList.Add("-show_entries");
            info.ArgumentList.Add(chapters?
                "chapter=id,start_time,end_time:chapter_tags=title:format=duration:format_tags=title,album,artist,album_artist,genre,date,track,disc":
                detailed?
                "stream=index,codec_type,codec_name,profile,width,height,channels,color_transfer,color_primaries,pix_fmt,avg_frame_rate,sample_rate,bit_rate,channel_layout,bits_per_raw_sample,bits_per_sample:stream_tags"+
                    (lyrics?"":"=language,title")+
                    ":stream_disposition=default,attached_pic,visual_impaired,descriptions,hearing_impaired,forced:format=format_name,duration,bit_rate:format_tags"+
                    (lyrics?"":"=title,album,artist,album_artist,genre,date,track,disc,composer"):
                "stream=codec_type:stream_tags=language:stream_disposition=visual_impaired,descriptions,hearing_impaired:format=duration");
        }
        foreach(string argument in new[]{"-of","json",file})info.ArgumentList.Add(argument);
        using var process=new Process{StartInfo=info};
        OfflineTestGuard.RequireLive();
        try{process.Start();}
        catch(System.ComponentModel.Win32Exception e){throw new IOException(I18n.Diagnostic("The local media check could not be started.", "0479d117b152"),e);}
        var error=process.StandardError.BaseStream.CopyToAsync(Stream.Null,limit.Token);
        string json;
        try
        {
            json=await ReadProbeOutput(process.StandardOutput,limit.Token).ConfigureAwait(false);
            await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
            await error.ConfigureAwait(false);
            if(process.ExitCode!=0)throw new IOException(I18n.Diagnostic("The received file could not be read as a medium.", "9db7db5562db"));
        }
        catch(OperationCanceledException) when(!token.IsCancellationRequested)
        {throw new IOException(I18n.Diagnostic("The local media check has reached the time limit.", "9806aa16635b"));}
        finally
        {
            if(!process.HasExited)
            {
                try{process.Kill();}
                catch(Exception failure) when(failure is InvalidOperationException or System.ComponentModel.Win32Exception){}
                using var closing=new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await process.WaitForExitAsync(closing.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
            await error.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
        return JsonDocument.Parse(json);
    }

    private static string? RecordingProbe(string? ffmpeg)
    {
        string folder=AppContext.BaseDirectory;
        try
        {
            if(!string.IsNullOrWhiteSpace(ffmpeg))
            {
                string executable=LocalShareFiles.ValidateVolumePath(ffmpeg);
                if(File.Exists(executable))folder=Path.GetDirectoryName(LocalExecutable(executable))!;
            }
            string path=LocalShareFiles.ValidateVolumePath(Path.Combine(folder,"ffprobe.exe"));
            return File.Exists(path)?LocalShareFiles.ValidatePath(path):null;
        }
        catch(Exception e) when(e is FormatException or IOException or UnauthorizedAccessException){return null;}
    }
    internal static bool HasLocalMediaProbe(string? ffmpeg)=>RecordingProbe(ffmpeg)!=null;

    private static async Task<string> ReadProbeOutput(StreamReader reader,CancellationToken token)
    {
        var result=new StringBuilder();
        char[] buffer=new char[4096];
        while(true)
        {
            int count=await reader.ReadAsync(buffer.AsMemory(),token).ConfigureAwait(false);
            if(count==0)break;
            if(result.Length+count>256*1024)throw new IOException(I18n.Diagnostic("The media audit is too large.", "29f569a7dc62"));
            result.Append(buffer,0,count);
        }
        return result.ToString();
    }

    private static bool RecordingHeader(byte[] data,int count,string extension)
    {
        var bytes=data.AsSpan(0,count);
        if(count<12)return false;
        return extension.ToLowerInvariant() switch
        {
            ".mp3"=>bytes[..3].SequenceEqual("ID3"u8) || bytes[0]==0xff && (bytes[1]&0xe0)==0xe0 && (bytes[1]&6)!=0,
            ".aac"=>AacHeader(bytes),
            ".flac"=>bytes[..4].SequenceEqual("fLaC"u8),
            ".ogg"=>bytes[..4].SequenceEqual("OggS"u8),
            ".wav"=>(bytes[..4].SequenceEqual("RIFF"u8) || bytes[..4].SequenceEqual("RF64"u8)) && bytes.Slice(8,4).SequenceEqual("WAVE"u8),
            ".mkv" or ".webm"=>bytes[..4].SequenceEqual(new byte[]{0x1a,0x45,0xdf,0xa3}),
            ".mp4" or ".m4a"=>bytes.Slice(4,4).SequenceEqual("ftyp"u8) || bytes.Slice(4,4).SequenceEqual("moov"u8),
            ".ts"=>TransportStreamSignal.HasPacketLayout(bytes),
            _=>false
        };
    }

    private static bool AacHeader(ReadOnlySpan<byte> bytes)
    {
        int start=0;
        if(bytes.Length>=10 && bytes[..3].SequenceEqual("ID3"u8))
        {
            if((bytes[6]|bytes[7]|bytes[8]|bytes[9])>127)return false;
            start=10+(bytes[6]<<21)+(bytes[7]<<14)+(bytes[8]<<7)+bytes[9];
            if((bytes[5]&0x10)!=0)start+=10;
        }
        return start<=bytes.Length-2 && bytes[start]==0xff && (bytes[start+1]&0xf6)==0xf0;
    }
}
