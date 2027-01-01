using System.Diagnostics;
using System.Globalization;

namespace MultiTunnelDL.Core;

internal static partial class MediaMuxer
{
    internal sealed record AudioMetadata(string? Name,string? Language,bool AudioDescription,bool EnhancedSpeech,bool Exact);
    internal static AudioMetadata? ForAudio(HlsAudioOption? option)=>option==null?null:
        new(option.Name,option.Language,option.AudioDescription,option.EnhancedSpeech,option.Separate);
    internal static AudioMetadata? ForAudio(DashTrackInfo? option)=>option==null?null:
        new(option.Label,option.Language,option.AudioDescription,option.EnhancedSpeech,true);
    internal static AudioMetadata? ForAudio(HlsMediaInfo? info)=>info==null?null:
        new(info.AudioName,info.AudioLanguage,info.AudioDescription,info.AudioEnhancedSpeech,info.SeparateAudio);
    internal static string LocalExecutable(string? value)
    {
        var path = value?.Trim() ?? "";
        if (path.Length == 0) return path;
        if (path.Length > 1024 || !Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal) ||
            path.StartsWith("//", StringComparison.Ordinal) || !Path.GetFileName(path).Equals("ffmpeg.exe", StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(path))
            throw new FormatException(I18n.Diagnostic("For separate image and sound tracks, select a local ffmpeg.exe.", "bad442704688"));
        return Path.GetFullPath(path);
    }

    internal static async Task<string> SaveTracks(string executable, string output,
        Func<string, string, CancellationToken, Task<string>> download, CancellationToken token, bool shortest = false,
        AudioMetadata? audioMetadata=null)
    {
        output = Path.GetFullPath(output);
        var prefix = Path.Combine(Path.GetDirectoryName(output)!, "mtdl-media-" + Guid.NewGuid().ToString("N"));
        string video = prefix + "-video.track";
        string audio = prefix + "-audio.track";
        try
        {
            var name = await download(video, audio, token);
            await Combine(executable, video, audio, output, token, shortest,audioMetadata);
            return name;
        }
        finally
        {
            File.Delete(audio);
            File.Delete(video);
        }
    }

    // Scheduled recordings keep their captured tracks even if the stream or
    // final mux fails. Publish the completed mux with a rollback path.
    internal static async Task<string> SaveRecordingTracks(string executable,string output,
        Func<string,string,CancellationToken,Task<string>> download,CancellationToken token,bool shortest=false,AudioMetadata? audioMetadata=null)
    {
        output=Path.GetFullPath(output);
        string name=Path.GetFileName(output);
        if(!name.StartsWith(".dna-",StringComparison.Ordinal) || !name.EndsWith(".part",StringComparison.Ordinal) ||
            File.Exists(output) || Directory.Exists(output) || File.Exists(output+".ready") || Directory.Exists(output+".tracks"))
            throw new IOException(I18n.Diagnostic("The recording intermediate status has already been occupied.", "c23511955944"));
        var path=LocalExecutable(executable);
        if(path.Length==0)throw new FormatException(I18n.Diagnostic("Select FFmpeg for recording with separate tracks.", "e3807d696fd8"));
        Directory.CreateDirectory(output);
        string video=Path.Combine(output,"video.track"),audio=Path.Combine(output,"audio.track");
        const string readyName="combined.mkv.partial";
        string ready=Path.Combine(output,readyName),tracks=output+".tracks";
        string result=await download(video,audio,token).ConfigureAwait(false);
        await Combine(path,video,audio,ready,token,shortest,audioMetadata).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        Directory.Move(output,tracks);
        try{File.Move(Path.Combine(tracks,readyName),output);}
        catch
        {
            if(!Directory.Exists(output) && !File.Exists(output))Directory.Move(tracks,output);
            throw;
        }
        try
        {
            File.Delete(Path.Combine(tracks,"video.track"));
            File.Delete(Path.Combine(tracks,"audio.track"));
            Directory.Delete(tracks);
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
        return result;
    }

    internal static async Task SaveDashSections(string executable, string output, DashPeriodInfo[] periods, bool video, bool audio,
        Func<int, bool, string, CancellationToken, Task> download, CancellationToken token,AudioMetadata? audioMetadata=null)
    {
        var path = LocalExecutable(executable);
        if (path.Length == 0) throw new FormatException(I18n.Diagnostic("For multiple DASH media sections, select FFmpeg first.", "af1ebbf3514b"));
        output = Path.GetFullPath(output);
        var folder = Path.GetDirectoryName(output)!;
        var prefix = Path.Combine(folder, "mtdl-media-" + Guid.NewGuid().ToString("N"));
        var temporary = new List<string>();
        try
        {
            var videoFiles = new string[video ? periods.Length : 0];
            var audioFiles = new string[audio ? periods.Length : 0];
            Mp4TrackSignature? videoSignature = null, audioSignature = null;
            for (int index = 0; index < periods.Length; index++)
            {
                if (video) videoSignature = await SavePart(videoFiles, index, "video", video: true, videoSignature);
                if (audio) audioSignature = await SavePart(audioFiles, index, "audio", video: false, audioSignature);
            }

            long bytes = videoFiles.Concat(audioFiles).Sum(file => new FileInfo(file).Length);
            var drive = new DriveInfo(Path.GetPathRoot(output)!);
            if (drive.AvailableFreeSpace < bytes)
                throw new IOException(I18n.Diagnostic("The target drive lacks memory to merge the DASH sections.", "91fe65437a57"));
            // Encoded audio can have a packet at or beyond the next period's start.
            // Trim intermediate periods on the local input timeline before concatenating them.
            for (int index = 0; index + 1 < audioFiles.Length; index++)
            {
                var source = audioFiles[index];
                var trimmed = $"{prefix}-audio-{index + 1}-trimmed.mp4";
                temporary.Add(trimmed);
                var cutter = new ProcessStartInfo(path)
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, WorkingDirectory = folder
                };
                foreach (string argument in new[]
                {
                    "-hide_banner", "-nostdin", "-loglevel", "error", "-xerror", "-n",
                    "-protocol_whitelist", "file", "-format_whitelist", "mov", "-i", source,
                    "-map", "0:a:0", "-t", PeriodSeconds(index), "-c", "copy", "-f", "mp4", trimmed
                }) cutter.ArgumentList.Add(argument);
                await RunFfmpeg(cutter, trimmed, token, "FFmpeg could not limit the DASH sound section");
                token.ThrowIfCancellationRequested();
                File.Move(trimmed, source, overwrite: true);
            }
            var info = new ProcessStartInfo(path)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, WorkingDirectory = folder
            };
            AddArguments("-hide_banner", "-nostdin", "-loglevel", "error", "-xerror", "-n");
            if (video) await AddInput(videoFiles, "video");
            if (audio) await AddInput(audioFiles, "audio");
            if (video) AddArguments("-map", "0:v:0");
            if (audio) AddArguments("-map", video ? "1:a:0" : "0:a:0");
            string result = prefix + "-result.part";
            temporary.Add(result);
            AddArguments("-c", "copy", "-f", video && audio ? "matroska" : "mp4");
            if(audio)AddAudioMetadata(info,audioMetadata,video);
            AddArguments(result);
            await RunFfmpeg(info, result, token, "FFmpeg could not merge the DASH sections");
            token.ThrowIfCancellationRequested();
            File.Move(result, output);

            async Task<Mp4TrackSignature> SavePart(string[] files, int index, string track, bool video, Mp4TrackSignature? previous)
            {
                var part = FormattableString.Invariant($"{prefix}-{track}-{index + 1:D2}.mp4");
                files[index] = part;
                temporary.Add(part);
                await download(index, video, part, token);
                var current = await ReadMp4Signature(part, video, token);
                if (previous is not null && current != previous)
                    throw new FormatException(I18n.Diagnostic("MP4 track or time base alternate between the DASH sections.", "cccb2f9beb37"));
                return current;
            }

            async Task AddInput(string[] files, string track)
            {
                var playlist = $"{prefix}-{track}.ffconcat";
                temporary.Add(playlist);
                List<string> lines = ["ffconcat version 1.0"];
                for (int i = 0; i < files.Length; i++)
                {
                    lines.Add("file '" + Path.GetFileName(files[i]) + "'");
                    lines.Add("duration " + PeriodSeconds(i));
                }
                await File.WriteAllLinesAsync(playlist, lines, token);
                AddArguments("-protocol_whitelist", "file", "-format_whitelist", "concat,mov", "-safe", "1", "-f", "concat", "-i", playlist);
            }

            void AddArguments(params string[] values)
            {
                foreach (string value in values) info.ArgumentList.Add(value);
            }

            string PeriodSeconds(int index) =>
                periods[index].Duration!.Value.TotalSeconds.ToString("0.######", CultureInfo.InvariantCulture);
        }
        finally
        {
            foreach (string file in temporary) File.Delete(file);
        }
    }

    private static async Task Combine(string executable, string video, string audio, string output, CancellationToken token, bool shortest,
        AudioMetadata? audioMetadata=null)
    {
        var path = LocalExecutable(executable);
        if (path.Length == 0) throw new FormatException(I18n.Diagnostic("For separate image and sound tracks, configure FFmpeg first.", "ad8d323a4761"));
        var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(output))!);
        if (drive.AvailableFreeSpace < new FileInfo(video).Length + new FileInfo(audio).Length)
            throw new IOException(I18n.Diagnostic("The target drive lacks memory for merging the media tracks.", "5a377163a04c"));
        var info = new ProcessStartInfo(path)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardError = true, WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(output))!
        };
        const string allowedInputs = "mov,mpegts,matroska,webm,aac,mp3,ac3,eac3";
        foreach (var argument in new[]
        {
            "-hide_banner", "-nostdin", "-loglevel", "error", "-n",
            "-protocol_whitelist", "file", "-format_whitelist", allowedInputs, "-i", video,
            "-protocol_whitelist", "file", "-format_whitelist", allowedInputs, "-i", audio,
            "-map", "0:v:0", "-map", "1:a:0", "-c", "copy", "-f", "matroska"
        }) info.ArgumentList.Add(argument);
        AddAudioMetadata(info,audioMetadata,true);
        if (shortest) info.ArgumentList.Add("-shortest");
        info.ArgumentList.Add(output);
        await RunFfmpeg(info, output, token, "FFmpeg could not combine image and sound");
    }
    private static void AddAudioMetadata(ProcessStartInfo info,AudioMetadata? audioMetadata,bool dispositions)
    {
        if(audioMetadata!=null)
        {
            string language=TvLibrary.Code(audioMetadata.Language);
            if(language!=""){info.ArgumentList.Add("-metadata:s:a:0");info.ArgumentList.Add("language="+language);}
            if(!string.IsNullOrWhiteSpace(audioMetadata.Name))
            {info.ArgumentList.Add("-metadata:s:a:0");info.ArgumentList.Add("title="+TvLibrary.Title(audioMetadata.Name,120));}
            string disposition=(audioMetadata.AudioDescription?"+visual_impaired":"")+
                (audioMetadata.EnhancedSpeech?"+hearing_impaired":"");
            if(dispositions && disposition!=""){info.ArgumentList.Add("-disposition:a:0");info.ArgumentList.Add(disposition);}
        }
    }

    private static async Task RunFfmpeg(ProcessStartInfo info, string output, CancellationToken token, string errorMessage)
    {
        token.ThrowIfCancellationRequested();
        using var process = new Process { StartInfo = info };
        OfflineTestGuard.RequireLive();
        try { process.Start(); }
        catch (System.ComponentModel.Win32Exception error)
        { throw new IOException(I18n.Diagnostic("The configured ffmpeg.exe could not be started.", "9c6211a5c332"), error); }
        var log = process.StandardError.BaseStream.CopyToAsync(Stream.Null, token);
        try
        {
            await process.WaitForExitAsync(token);
            await log;
            if (process.ExitCode != 0 || !File.Exists(output) || new FileInfo(output).Length == 0)
                throw new IOException($"{errorMessage} (Code {process.ExitCode}).");
        }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(); }
                catch (InvalidOperationException) { }
                using var stopping = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await process.WaitForExitAsync(stopping.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
            await log.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }
}
