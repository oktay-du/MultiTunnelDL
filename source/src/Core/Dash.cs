using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace MultiTunnelDL.Core;

public sealed record DashTrackInfo(string MimeType, int? Height, long? Bandwidth, string? Language,
    string? Codecs, int SegmentRequests, string? Label = null, string? Role = null,
    string? AudioSelection=null,bool AudioDescription=false,bool EnhancedSpeech=false,bool HearingImpaired=false,bool ReceiverMixed=false);
public sealed record DashLanguageOption(string Kind, string Language, string? Label, string? Role);
public sealed record DashAudioTrackOption(string Id,string Name,string? Language,bool Default,bool Available,
    bool AudioDescription=false,bool EnhancedSpeech=false,string? Role=null,bool ReceiverMixed=false);
public sealed record DashPeriodInfo(int Number, string? Id, TimeSpan Start, TimeSpan? Duration);
public sealed record DashMediaInfo(string OutputName, string? Title, TimeSpan? Duration, DashTrackInfo? Video,
    DashTrackInfo? Audio, bool RequiresFfmpeg, bool FfmpegConfigured, DashTrackInfo? Subtitle = null)
{
    public DashLanguageOption[] Languages { get; init; } = [];
    public DashAudioTrackOption[] AudioTracks{get;init;}=[];
    public string? RequestedLanguage { get; init; }
    public string? RequestedAudioSelection{get;init;}
    public DashPeriodInfo[] Periods { get; init; } = [];
    public int? SelectedPeriod { get; init; }
    public bool RequiresPeriodSelection { get; init; }
    public bool AllPeriods { get; init; }
    public string? Revision { get; init; }
    public string? LiveSubtitleStatus{get;init;}
    public int? LiveSubtitleGaps{get;init;}
    public int? SubtitleSegments{get;init;}
    public DateTimeOffset? CapturedFrom{get;init;}
    public DateTimeOffset? CapturedUntil{get;init;}
    public string? CaptureClock{get;init;}
}

public sealed record DashPeriodProgress(int Period, int PlannedSegments, int CompletedSegments, int Retries, long AcceptedBytes, long RolledBackBytes);

public sealed record DashTransferAttempt(DateTimeOffset StartedAt, DateTimeOffset FinishedAt, string Outcome, string Phase,
    string? ManifestRevision, int PlannedSegments, int CompletedSegments, int RetriedSegments, long AcceptedBytes)
{
    public string? RouteId { get; init; }
    public string? LastTrackMimeType { get; init; }
    public int? LastTrackSegment { get; init; }
    public long RolledBackBytes { get; init; }
    public int? LastPeriod { get; init; }
    public int? HttpStatus { get; init; }
    public DateTimeOffset? RetryAt { get; init; }
    public DashPeriodProgress[] Periods { get; init; } = [];

    internal DashTransferAttempt Copy() => this with { Periods = [.. Periods] };
}

public sealed class DashPreviewChangedException() : IOException(
    "The DASH manifest or the selected output has changed since the preview.");

internal static partial class Dash
{
    private const int MaximumManifestBytes = 2 * 1024 * 1024;
    private const int MaximumSegments = 12_000;
    internal const int MaximumPeriods = 32;
    private static readonly XNamespace Mpd = "urn:mpeg:dash:schema:mpd:2011";
    private static readonly XNamespace XLink = "http://www.w3.org/1999/xlink";
    private static readonly Regex LanguageRange = new(@"\A[a-z]{1,8}(?:-[a-z0-9]{1,8})*\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    internal sealed record ByteRange(long First, long Last)
    {
        internal long Length => Last - First + 1;
    }

    internal sealed record Segment(Uri Address, ByteRange? Range)
    {
        internal long? StartUnits {get;init;}
        internal long DurationUnits {get;init;}
        internal long TimeScale {get;init;}
        internal long PresentationOffset {get;init;}
        internal long? Sequence {get;init;}
    }
    internal sealed record Track(DashTrackInfo Info, Segment[] Segments)
    {
        internal bool HasPresentationOffset { get; init; }
        internal string? RepresentationId {get;init;}
        internal DashTrackInfo? SourceAudioInfo {get;init;}
    }
    internal sealed record Presentation(Track? Video, Track? Audio, string? Title, TimeSpan? Duration, Track? Subtitle = null)
    {
        internal Track? DescriptionMix {get;init;}
        internal DashLanguageOption[] Languages { get; init; } = [];
        internal DashAudioTrackOption[] AudioTracks{get;init;}=[];
        internal CaptionRendition[] CaptionTracks{get;init;}=[];
        internal string? RequestedLanguage { get; init; }
        internal string? RequestedAudioSelection{get;init;}
        internal DashPeriodInfo[] Periods { get; init; } = [];
        internal int? SelectedPeriod { get; init; }
        internal bool RequiresPeriodSelection { get; init; }
        internal bool AllPeriods { get; init; }
        internal Presentation[] Sections { get; init; } = [];

        internal string OutputName(Uri origin)
        {
            var title = Path.GetFileNameWithoutExtension(Uri.UnescapeDataString(origin.AbsolutePath));
            var name = string.IsNullOrWhiteSpace(title) ? "DASH" : Engine.SanitizeFileName(title);
            if (RequiresPeriodSelection) return name + ".mpd";
            if (SelectedPeriod is { } period) name += ".p" + period.ToString("D2", CultureInfo.InvariantCulture);
            if (RequestedLanguage is { } language)
                name += "." + (LanguageTag((Subtitle ?? Audio)?.Info.Language) ?? language);
            if(RequestedAudioSelection!=null && Audio?.Info is {} audio)
            {
                string suffix=audio.AudioDescription?"ad":audio.EnhancedSpeech?"speech":"track";
                string label=ShortText(audio.Label,40) is {} text?Engine.SanitizeFileName(text):"";
                name+="."+suffix+(label.Length>0?"-"+label:"");
            }
            return name + (Subtitle is not null ? (IsImageCaption(Subtitle)?".sup":".vtt") : Video is null ? ".m4a" : Audio is null ? ".mp4" : ".mkv");
        }
    }

    private sealed class PeriodCounter(int period, int planned)
    {
        internal int Period { get; } = period;
        internal int Completed;
        internal int Retries;
        internal long Bytes;
        internal long RolledBack;
        internal DashPeriodProgress Snapshot() => new(Period, planned, Completed, Retries, Bytes, RolledBack);
    }

    private sealed record Representation(XElement[] Levels, string Mime, int Height, long Bandwidth, bool Main,DashPreselection? Preselection=null)
    {
        internal string? Id => (string?)Levels[^1].Attribute("id");
        internal string? Language => Preselection?.Language??LanguageTag(Inherit(Levels, "lang"));
        internal string? Label => Preselection?.Label??ShortText(Levels.Reverse().Select(level => level.Element(Mpd + "Label")?.Value)
            .FirstOrDefault(label => !string.IsNullOrWhiteSpace(label)), 100);
        internal string? Role => Preselection?.Role??ShortText((string?)Levels[^2].Elements(Mpd + "Role").FirstOrDefault()?.Attribute("value"), 40);
        private bool Descriptor(string scheme,string value)=>Levels.Skip(2).SelectMany(level=>level.Elements())
            .Any(item=>(item.Name==Mpd+"Accessibility" || item.Name==Mpd+"Role" || item.Name==Mpd+"SupplementalProperty") &&
                (string?)item.Attribute("schemeIdUri")==scheme && (string?)item.Attribute("value")==value);
        private bool Purpose(string value)=>Descriptor("urn:tva:metadata:cs:AudioPurposeCS:2007",value);
        private bool DashRole(string value)=>Descriptor("urn:mpeg:dash:role:2011",value);
        internal string? AdaptationId=>(string?)Levels[^2].Attribute("id");
        internal bool PreselectionOnly=>Levels.Skip(2).SelectMany(level=>level.Elements(Mpd+"EssentialProperty"))
            .Any(item=>(string?)item.Attribute("schemeIdUri")=="urn:mpeg:dash:preselection:2016");
        internal string[] Dependencies=>((string?)Levels[^1].Attribute("dependencyId")??"")
            .Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        internal string[] MixAdaptations=>Preselection is {} selection?[selection.Components[0]]:Levels.Skip(2).SelectMany(level=>level.Elements())
            .Where(item=>(item.Name==Mpd+"SupplementalProperty"||item.Name==Mpd+"EssentialProperty")&&
                (string?)item.Attribute("schemeIdUri")=="urn:mpeg:dash:audio-receiver-mix:2014")
            .Select(item=>(string?)item.Attribute("value")??"").Distinct(StringComparer.Ordinal).ToArray();
        internal bool ReceiverMix=>Purpose("1")&&DashRole("commentary")||MixAdaptations.Length>0;
        internal bool AudioDescription=>Mime=="audio/mp4"&&(Preselection?.Description==true||Purpose("1")||DashRole("description"));
        internal bool EnhancedSpeech=>Mime=="audio/mp4" && (Preselection?.Enhanced==true||Purpose("2") || DashRole("enhanced-audio-intelligibility"));
        internal bool FragmentedCaption=>Mime=="application/mp4" && IsCaptionCodec(Inherit(Levels,"codecs"));
        internal bool IsSubtitle=>Mime=="text/vtt" || FragmentedCaption;
        internal bool HearingImpaired=>IsSubtitle && DashRole("caption");
        internal bool ForcedSubtitle=>IsSubtitle && DashRole("forced-subtitle");
        internal string AudioSelection=>Preselection?.SelectionId??"dash:"+Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n',
            (string?)Levels[^2].Attribute("id")??"",Language??"",Label??"",Role??"",
            AudioDescription.ToString(),EnhancedSpeech.ToString(),ReceiverMix.ToString()))));
    }

    internal static async Task<DashMediaInfo> Inspect(HttpClient client, Uri origin, int maximumHeight,
        DownloadHttpHeaders? headers, string ffmpeg, CancellationToken token, string? output = null, string? language = null, int? period = null,
        bool allPeriods = false,string? audioSelection=null)
    {
        var (address, manifest) = await ReadManifest(client, origin, headers, token);
        var plan = Parse(address, manifest, maximumHeight, output, language, period, preview: true, allPeriods: allPeriods,audioSelection:audioSelection);
        return Describe(plan, origin, ffmpeg, plan.RequiresPeriodSelection ? null : Revision(origin, address, manifest, plan));
    }

    internal static async Task<string> Save(HttpClient client, string url, string staging, Action<long, long?> progress,
        CancellationToken token, DownloadPacer? pacer, int maximumHeight, int segmentRetries,
        DownloadHttpHeaders? headers, string ffmpeg, string? output = null, Action<DashMediaInfo>? completed = null, string? language = null,
        int? period = null, bool allPeriods = false, string? expectedRevision = null, Action<DashTransferAttempt>? observed = null,
        string? audioSelection=null)
    {
        _ = ExpectedRevision(expectedRevision);
        var started = DateTimeOffset.UtcNow;
        string? observedRevision = null;
        DownloadFailure? cooldown = null;
        string phase = "manifest-request", outcome = "failed";
        int planned = 0, accepted = 0, retried = 0;
        long bytes = 0, rolledBack = 0;
        string? lastTrack = null;
        int? lastSegment = null, lastPeriod = null;
        PeriodCounter[] sections = [];
        bool imageSubtitleOutput=false;
        TvDescriptionMixSettings? descriptionMix=null;

        try { return await Transfer(); }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        { outcome = "cancelled"; throw; }
        catch (DashPreviewChangedException)
        { outcome = "preview-changed"; throw; }
        catch (ProviderFailureException error) when (error.Failure.RetryAt is not null)
        { outcome = "provider-cooldown"; cooldown = error.Failure; throw; }
        finally
        {
            observed?.Invoke(new(started, DateTimeOffset.UtcNow, outcome, phase, observedRevision, planned, accepted, retried, bytes)
            {
                LastTrackMimeType = lastTrack, LastTrackSegment = lastSegment, RolledBackBytes = rolledBack, LastPeriod = lastPeriod,
                HttpStatus = cooldown?.HttpStatus, RetryAt = cooldown?.RetryAt, Periods = sections.Select(section => section.Snapshot()).ToArray()
            });
        }

        async Task<string> Transfer()
        {
            var origin = Engine.WebUrl(url);
            var (address, manifest) = await ReadManifest(client, origin, headers, token);
            phase = "manifest-plan";
            Presentation plan;
            try { plan = Parse(address, manifest, maximumHeight, output, language, period, allPeriods: allPeriods,audioSelection:audioSelection); }
            catch (FormatException) when (expectedRevision is not null) { throw new DashPreviewChangedException(); }
            phase = "preview-check";
            string revision = Revision(origin, address, manifest, plan);
            observedRevision = revision;
            if (expectedRevision is not null && !revision.Equals(expectedRevision, StringComparison.OrdinalIgnoreCase))
                throw new DashPreviewChangedException();
            var info = Describe(plan, origin, ffmpeg, revision);
            var name = info.OutputName;

            planned = (info.Video?.SegmentRequests ?? 0) + (info.Audio?.SegmentRequests ?? 0) + (info.Subtitle?.SegmentRequests ?? 0);
            sections = plan.Sections.Length == 0 ? [new(plan.SelectedPeriod ?? 1, planned)] :
                plan.Sections.Select((section, index) => new PeriodCounter(plan.Periods[index].Number,
                    (section.Video?.Segments.Length ?? 0) + (section.Audio?.Segments.Length ?? 0) + (section.Subtitle?.Segments.Length ?? 0)+(section.DescriptionMix?.Segments.Length??0))).ToArray();
            phase = "output";
            if(plan.DescriptionMix!=null&&!MixHelperReady(ffmpeg))throw new FormatException(I18n.Diagnostic("Set up FFmpeg for the selected audio description first.", "2cc7bb2ba83f"));
            if (plan.Sections.Length > 0 && plan.Subtitle is not null)
            {
                if(plan.Sections.All(section=>section.Subtitle!=null&&IsFragmentedCaption(section.Subtitle)))
                {
                    var cues=new List<BroadcastCaptionCue>();
                    for(int index=0;index<plan.Sections.Length;index++)
                    {
                        var periodInfo=plan.Periods[index];
                        long offset=(long)periodInfo.Start.TotalMilliseconds;
                        var part=await ReadFragmentedCaptions(plan.Sections[index].Subtitle!,sections[index],token).ConfigureAwait(false);
                        if(part.Any(cue=>periodInfo.Duration.HasValue&&cue.End>periodInfo.Duration.Value.TotalMilliseconds+1))
                            throw new FormatException(I18n.Diagnostic("DASH subtitles are outside the section.", "786b1a3f5fdb"));
                        cues.AddRange(part.Select(cue=>cue with{Start=checked(cue.Start+offset),End=checked(cue.End+offset)}));
                        if(cues.Count>100000||cues.Sum(cue=>(long)(cue.Image?.Png.Length??0))>48*1024*1024)
                            throw new IOException(I18n.Diagnostic("Too many DASH subtitle pictures.", "470dd30338f8"));
                    }
                    await using var output=new FileStream(staging,FileMode.Create,FileAccess.Write,FileShare.None,65536,true);
                    await WriteCaptionOutput(cues,output,IsImageCaption(plan.Subtitle),token).ConfigureAwait(false);
                }
                else
                {
                    if(plan.Sections.Any(section=>section.Subtitle!=null&&IsImageCaption(section.Subtitle)))
                        throw new FormatException(I18n.Diagnostic("Download text and image subtitle sections individually.", "9b465aee13a4"));
                    await SaveJoinedWebVtt(plan,staging,(index,track,stream,ct)=>WriteOutputTrack(track,stream,sections[index],ct),token);
                }
            }
            else if (plan.Sections.Length > 0)
            {
                var executable = MediaMuxer.LocalExecutable(ffmpeg);
                if (executable.Length == 0) throw new FormatException(I18n.Diagnostic("For multiple DASH media sections, select FFmpeg first.", "af1ebbf3514b"));
                await MediaMuxer.SaveDashSections(executable, staging, plan.Periods, plan.Video is not null, plan.Audio is not null,
                    (index, video, file, ct) => video?SaveTrack(plan.Sections[index].Video!,file,sections[index],ct):SaveAudio(plan.Sections[index],file,sections[index],ct), token,
                    audioMetadata:MediaMuxer.ForAudio(plan.Audio?.Info));
            }
            else if (plan is { Video: { } video, Audio: { } audio })
            {
                var executable = MediaMuxer.LocalExecutable(ffmpeg);
                if (executable.Length == 0)
                    throw new FormatException(I18n.Diagnostic("For separate DASH image and audio tracks, select FFmpeg in HTTP settings first.", "7958c1a389ad"));
                await MediaMuxer.SaveTracks(executable, staging, async (videoFile, audioFile, ct) =>
                {
                    await SaveTrack(video, videoFile, sections[0], ct);
                    await SaveAudio(plan,audioFile,sections[0],ct);
                    return name;
                }, token,audioMetadata:MediaMuxer.ForAudio(audio.Info));
            }
            else
            {
                if(plan.DescriptionMix!=null)await SaveAudio(plan,staging,sections[0],token);
                else await SaveTrack(plan.Video ?? plan.Audio ?? plan.Subtitle!, staging, sections[0], token);
                if(plan.Subtitle!=null&&!imageSubtitleOutput)await VerifyWebVtt(staging,token);
            }
            if(imageSubtitleOutput){name=Path.ChangeExtension(name,".sup");info=info with{OutputName=name};}
            outcome = "media-complete";
            completed?.Invoke(info);
            return name;
        }

        async Task SaveAudio(Presentation presentation,string file,PeriodCounter section,CancellationToken ct)
        {
            var track=presentation.Audio??throw new FormatException(I18n.Diagnostic("DASH audio track missing.", "13b3d1848b7f"));
            if(presentation.DescriptionMix is not {} description){await SaveTrack(track,file,section,ct);return;}
            string prefix=file+".mix-"+Guid.NewGuid().ToString("N");
            string mainFile=prefix+".main",descriptionFile=prefix+".description";
            try
            {
                await SaveMixInput(track,mainFile,section,ct).ConfigureAwait(false);
                await SaveMixInput(description,descriptionFile,section,ct).ConfigureAwait(false);
                await MediaMuxer.MixDescription(ffmpeg,mainFile,descriptionFile,file,RelativeDescriptionDelay(track,description),
                    MediaMuxer.ForAudio(track.Info),ct,descriptionMix??=TvDescriptionMix.Snapshot()).ConfigureAwait(false);
            }
            finally{File.Delete(mainFile);File.Delete(descriptionFile);}
        }

        async Task SaveMixInput(Track selected,string file,PeriodCounter section,CancellationToken ct)
        {
            await using var destination=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true);
            HlsFragmentClock? clock=null;int position=0;
            foreach(var segment in selected.Segments)
            {
                using var data=new MemoryStream();
                await WriteTrack(selected with{Segments=[segment]},data,section,ct,position,32L*1024*1024).ConfigureAwait(false);
                VerifyMixFragment(segment,data,ref clock,position==0);
                await destination.WriteAsync(data.GetBuffer().AsMemory(0,(int)data.Length),ct).ConfigureAwait(false);
                position++;
            }
        }

        async Task SaveTrack(Track selected, string file, PeriodCounter section, CancellationToken ct)
        {
            await using var destination = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None, 65536, true);
            await WriteOutputTrack(selected, destination, section, ct);
        }

        async Task WriteOutputTrack(Track selected,Stream destination,PeriodCounter section,CancellationToken ct)
        {
            if(!IsFragmentedCaption(selected)){await WriteTrack(selected,destination,section,ct);return;}
            var cues=await ReadFragmentedCaptions(selected,section,ct).ConfigureAwait(false);
            await WriteCaptionOutput(cues,destination,IsImageCaption(selected),ct).ConfigureAwait(false);
        }
        async Task<List<BroadcastCaptionCue>> ReadFragmentedCaptions(Track selected,PeriodCounter section,CancellationToken ct)
        {
            var cues=new List<BroadcastCaptionCue>();
            var timed=Timed(selected);
            IsoBmffTextTrack? parser=null;
            int position=0,characters=0;long imageBytes=0;
            foreach(var segment in selected.Segments)
            {
                using var buffer=new MemoryStream();
                await WriteTrack(selected with{Segments=[segment]},buffer,section,ct,position,MaximumCaptionSegmentBytes);
                if(position==0)parser=IsoBmffTextTrack.Parse(buffer.ToArray(),IsTtml(selected));
                else
                {
                    var part=timed[position-1];
                    var next=parser!.Read(buffer.ToArray(),segment.Range?.First??0,segment.PresentationOffset,
                        segment.TimeScale,part.Start,part.End,0);
                    characters=checked(characters+next.Sum(cue=>cue.Text.Length));
                    imageBytes+=next.Sum(cue=>(long)(cue.Image?.Png.Length??0));
                    if(cues.Count+next.Length>100000 || characters>MaximumManifestBytes || imageBytes>48*1024*1024)
                        throw new IOException(I18n.Diagnostic("Too many DASH subtitles.", "9a881875959b"));
                    cues.AddRange(next);
                }
                position++;
            }
            return cues;
        }
        async Task WriteCaptionOutput(IEnumerable<BroadcastCaptionCue> cues,Stream destination,bool expectedImage,CancellationToken ct)
        {
            var list=cues.ToArray();bool bitmap=list.Any(cue=>cue.Image!=null);
            if(bitmap)
            {
                if(list.Any(cue=>cue.Image==null&&cue.Text.Length>0))
                    throw new FormatException(I18n.Diagnostic("Select image and text subtitles of this presentation separately.", "07d3f7eecd7a"));
                byte[] pgs=CaptionPgs.Write(list,ct);
                await destination.WriteAsync(pgs,ct);imageSubtitleOutput=true;return;
            }
            if(expectedImage)throw new FormatException(I18n.Diagnostic("The specified DASH image subtitle track does not contain any displayable images.", "70c8102db5e1"));
            string result=CaptionWebVtt(list);
            byte[] data=WebVttUtf8.GetBytes(result);
            if(data.Length>MaximumManifestBytes)throw new IOException(I18n.Diagnostic("The DASH subtitle file is too large.", "54763c7f1ee9"));
            await destination.WriteAsync(data,ct);
        }

        async Task WriteTrack(Track selected, Stream destination, PeriodCounter section, CancellationToken ct,
            int position=0,long maximumBytes=long.MaxValue)
        {
            phase = "segments";
            lastPeriod = section.Period;
            lastTrack = selected.Info.MimeType;
            var buffer = new byte[65536];
            foreach (var item in selected.Segments)
            {
                lastSegment = ++position;
                long start = destination.Position;
                for (int attempt = 0; ; attempt++)
                {
                    long committed = bytes;
                    try
                    {
                        await CopySegment(client, item, destination, buffer, pacer, headers,
                            count => progress(checked(committed + count), null), ct, selected.Info.MimeType == "text/vtt" ? MaximumManifestBytes : maximumBytes);
                        long written = destination.Position - start;
                        bytes = checked(committed + written);
                        section.Bytes = checked(section.Bytes + written);
                        section.Completed++;
                        accepted++;
                        break;
                    }
                    catch (Exception error) when (error is HttpRequestException or IOException or FormatException or OperationCanceledException)
                    {
                        long rejected = Math.Max(0, destination.Length - start);
                        rolledBack = checked(rolledBack + rejected);
                        section.RolledBack = checked(section.RolledBack + rejected);
                        destination.SetLength(start);
                        destination.Position = start;
                        progress(committed, null);
                        if (ct.IsCancellationRequested || attempt >= segmentRetries || !Retryable(error)) throw;
                        retried++;
                        section.Retries++;
                        await Task.Delay(TimeSpan.FromMilliseconds(Math.Min(3000, 400 * (attempt + 1))), ct);
                    }
                }
            }
            phase = "output";
        }
    }

    internal static string? Output(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        null or "" or "media" => null,
        "audio" => "audio",
        "subtitle" => "subtitle",
        _ => throw new FormatException(I18n.Diagnostic("Choose for DASH media, audio or subtitle.", "d06b171ae0c8"))
    };

    internal static string? Language(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return LanguageTag(value) ?? throw new FormatException(I18n.Diagnostic("Enter a language code such as de, en or pt-BR.", "0d3090b0a3eb"));
    }
    internal static string? AudioSelection(string? value)
    {
        if(string.IsNullOrWhiteSpace(value))return null;
        if(value.Length!=69 || !value.StartsWith("dash:",StringComparison.Ordinal) || !value[5..].All(Uri.IsHexDigit))
            throw new FormatException(I18n.Diagnostic("Select a previously displayed DASH audio track identifier.", "6b356195a132"));
        return value.ToLowerInvariant();
    }

    private static string? LanguageTag(string? value)
    {
        var tag = value?.Trim().ToLowerInvariant();
        return tag is { Length: > 0 and <= 63 } && LanguageRange.IsMatch(tag) ? tag : null;
    }

    internal static int? PeriodNumber(int? value) => value is null or >= 1 and <= MaximumPeriods ? value :
        throw new FormatException($"{I18n.Diagnostic("A DASH section between 1 and", "a2d4f16846bf")} {MaximumPeriods} {I18n.Diagnostic("Selection.", "a08a364037a2")}");

    internal static int? SelectedPeriod(int? period, bool allPeriods)
    {
        if (allPeriods && period is not null) throw new FormatException(I18n.Diagnostic("Choose a DASH section or the entire presentation.", "9d42c3fee596"));
        return PeriodNumber(period);
    }

    internal static string Key(string inputKey, string? output, string? language, int? period, bool allPeriods = false,string? audioSelection=null)
    {
        if(audioSelection!=null)inputKey="audio-track:"+audioSelection+":"+inputKey;
        if (allPeriods) inputKey = "period-all:" + inputKey;
        else if (period is { } number) inputKey = "period-" + number.ToString(CultureInfo.InvariantCulture) + ":" + inputKey;
        if (language is null) return output is "audio" or "subtitle" ? "dash-" + output + ":" + inputKey : inputKey;
        return $"dash-{output ?? "media"}:{language}:{inputKey}";
    }

    internal static string? ExpectedRevision(string? value) => value is null ? null :
        value.Length == 64 && value.All(Uri.IsHexDigit) ? value.ToLowerInvariant() :
        throw new FormatException(I18n.Diagnostic("The DASH revision shall consist of 64 hexadecimal characters.", "3a67d4767381"));

    private static string Revision(Uri origin, Uri address, byte[] manifest, Presentation plan)
    {
        using var sha = SHA256.Create();
        using var digest = new CryptoStream(Stream.Null, sha, CryptoStreamMode.Write);
        using var writer = new BinaryWriter(digest, Encoding.UTF8, leaveOpen: true);
        writer.Write("dash-preview-v1");
        writer.Write(origin.AbsoluteUri);
        writer.Write(address.AbsoluteUri);
        writer.Write(manifest.Length);
        writer.Write(manifest);
        writer.Write(plan.RequestedLanguage ?? "");
        writer.Write(plan.SelectedPeriod ?? 0);
        writer.Write(plan.AllPeriods);
        if(plan.RequestedAudioSelection!=null){writer.Write("audio-selection");writer.Write(plan.RequestedAudioSelection);}
        var sections = plan.Sections.Length > 0 ? plan.Sections : [plan];
        writer.Write(sections.Length);
        foreach (var section in sections)
        {
            WriteTrack(section.Video);
            WriteTrack(section.Audio);
            WriteTrack(section.Subtitle);
            if(section.DescriptionMix!=null){writer.Write("receiver-mix");WriteTrack(section.DescriptionMix);}
        }
        writer.Flush();
        digest.FlushFinalBlock();
        return Convert.ToHexStringLower(sha.Hash!);

        void WriteTrack(Track? track)
        {
            writer.Write(track is not null);
            if (track is null) return;
            writer.Write(track.Info.Height ?? 0);
            writer.Write(track.Info.Bandwidth ?? 0);
            writer.Write(track.Info.Language ?? "");
            writer.Write(track.Info.Codecs ?? "");
            writer.Write(track.Segments.Length);
            foreach (var segment in track.Segments)
            {
                writer.Write(segment.Address.AbsoluteUri);
                writer.Write(segment.Range?.First ?? -1);
                writer.Write(segment.Range?.Last ?? -1);
            }
        }
    }

    private static DashMediaInfo Describe(Presentation plan, Uri origin, string ffmpeg, string? revision)
    {
        bool requiresMux = plan.DescriptionMix!=null||plan is { Video: not null, Audio: not null } || plan.Sections.Length > 0 && plan.Subtitle is null;
        return new(plan.OutputName(origin), plan.Title, plan.Duration, TotalTrack(section => section.Video), TotalAudio(),
            requiresMux, !string.IsNullOrEmpty(ffmpeg) && File.Exists(ffmpeg), TotalTrack(section => section.Subtitle))
        {
            Languages = plan.Languages, AudioTracks=plan.AudioTracks,RequestedLanguage = plan.RequestedLanguage,
            RequestedAudioSelection=plan.RequestedAudioSelection,Periods = plan.Periods,
            SelectedPeriod = plan.SelectedPeriod, RequiresPeriodSelection = plan.RequiresPeriodSelection, AllPeriods = plan.AllPeriods, Revision = revision
        };

        DashTrackInfo? TotalAudio()
        {
            var audio=TotalTrack(section=>section.Audio);
            var mix=TotalTrack(section=>section.DescriptionMix);
            return audio==null||mix==null?audio:audio with{Codecs="mp4a.40.2",Bandwidth=(audio.Bandwidth??0)+(mix.Bandwidth??0),
                SegmentRequests=checked(audio.SegmentRequests+mix.SegmentRequests)};
        }
        DashTrackInfo? TotalTrack(Func<Presentation, Track?> track) => track(plan) is { } selected
            ? selected.Info with { SegmentRequests = plan.Sections.Length == 0 ? selected.Segments.Length :
                plan.Sections.Sum(section => track(section)?.Segments.Length ?? 0) }
            : null;
    }

    private static async Task VerifyWebVtt(string file, CancellationToken token)
    {
        await using var stream = File.OpenRead(file);
        var prefix = new byte[10];
        int length = await stream.ReadAtLeastAsync(prefix, prefix.Length, false, token);
        int start = prefix.AsSpan(0, length).StartsWith("\uFEFF"u8) ? 3 : 0;
        if (length <= start + 6 || !prefix.AsSpan(start, 6).SequenceEqual("WEBVTT"u8) ||
            prefix[start + 6] is not (9 or 10 or 13 or 32))
            throw new FormatException(I18n.Diagnostic("The DASH subtitle file does not have a WebVTT header.", "0fca7bf6f8fc"));
    }

    private static bool Retryable(Exception error) => error switch
    {
        HttpRequestException request => request.StatusCode is null or HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests ||
            (int?)request.StatusCode >= 500,
        EndOfStreamException or HttpIOException or OperationCanceledException => true,
        _ => false
    };

    private static async Task<(Uri Address, byte[] Content)> ReadManifest(HttpClient client, Uri address,
        DownloadHttpHeaders? headers, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        headers?.Apply(request);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        if (ProviderFailureException.HasCooldown(response))
            throw new ProviderFailureException(ProviderFailureException.Http(response, accountApi: false));
        response.EnsureSuccessStatusCode();
        await using var body = await response.Content.ReadAsStreamAsync(timeout.Token);
        return (response.RequestMessage?.RequestUri ?? address, await Torrent.ReadBounded(body, MaximumManifestBytes, timeout.Token));
    }

    private static async Task CopySegment(HttpClient client, Segment segment, Stream output, byte[] buffer,
        DownloadPacer? pacer, DownloadHttpHeaders? headers, Action<long> progress, CancellationToken token, long maximumBytes)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var request = new HttpRequestMessage(HttpMethod.Get, segment.Address);
        headers?.Apply(request);
        if (segment.Range is { } requested)
            request.Headers.Range = new RangeHeaderValue(requested.First, requested.Last);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        if (ProviderFailureException.HasCooldown(response))
            throw new ProviderFailureException(ProviderFailureException.Http(response, accountApi: false));
        response.EnsureSuccessStatusCode();
        var length = response.Content.Headers.ContentLength;
        if (segment.Range is { } range)
        {
            var received = response.Content.Headers.ContentRange;
            if (response.StatusCode != HttpStatusCode.PartialContent || received is null ||
                !string.Equals(received.Unit, "bytes", StringComparison.OrdinalIgnoreCase) ||
                received.From != range.First || received.To != range.Last ||
                received.Length is { } total && total <= range.Last || length is { } declared && declared != range.Length)
                throw new FormatException(I18n.Diagnostic("The server did not confirm the requested DASH byte range.", "bb128d072cde"));
            length = range.Length;
        }
        else if (response.StatusCode != HttpStatusCode.OK)
            throw new FormatException(I18n.Diagnostic("The server did not deliver a complete DASH segment.", "cfa9e6629808"));

        string? media = response.Content.Headers.ContentType?.MediaType;
        if (media is "text/html" or "application/json" or "application/problem+json" or "application/dash+xml")
            throw new FormatException(I18n.Diagnostic("The server delivers a page or manifest instead of a DASH segment.", "8a7bd103b91b"));
        if (response.Content.Headers.ContentEncoding.Any(value => !value.Equals("identity", StringComparison.OrdinalIgnoreCase)))
            throw new FormatException(I18n.Diagnostic("DASH segments must be delivered as unchanged media data.", "746ee5176fcc"));

        if (length > maximumBytes) throw new IOException(I18n.Diagnostic("The DASH subtitle file is too large.", "54763c7f1ee9"));
        await using var body = await response.Content.ReadAsStreamAsync(timeout.Token);
        long copied = 0;
        while (true)
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            int count = await body.ReadAsync(buffer.AsMemory(0, pacer?.ReadSize(buffer.Length) ?? buffer.Length), timeout.Token);
            timeout.CancelAfter(Timeout.InfiniteTimeSpan);
            if (count == 0) break;
            copied = checked(copied + count);
            if (copied > maximumBytes) throw new IOException(I18n.Diagnostic("The DASH subtitle file is too large.", "54763c7f1ee9"));
            if (copied > length) throw new FormatException(I18n.Diagnostic("A DASH segment is longer than specified.", "4823534750ea"));
            if (pacer is not null) await pacer.Pace(count, token);
            await output.WriteAsync(buffer.AsMemory(0, count), token);
            progress(copied);
        }
        if (copied == 0 || length is { } expected && copied != expected)
            throw new EndOfStreamException(I18n.Diagnostic("A DASH segment is incomplete.", "ac67ff70b3f8"));
    }

    internal static Presentation Parse(Uri address, byte[] manifest, int maximumHeight, string? output = null, string? language = null,
        int? period = null, bool preview = false, bool allPeriods = false,string? audioSelection=null,bool requireAudioDescription=false,
        bool preferAudioDescription=false,bool preferEnhancedSpeech=false,bool allowReceiverMix=true)
    {
        try
        {
            string? selection=AudioSelection(audioSelection);
            if(output=="subtitle" && (selection!=null || requireAudioDescription))
                throw new FormatException(I18n.Diagnostic("A DASH audio track is part of the image/sound or audio output.", "acd20404b61d"));
            return ParseDocument(address,manifest,maximumHeight,Output(output),Language(language),SelectedPeriod(period,allPeriods),preview,allPeriods,
                selection,requireAudioDescription,preferAudioDescription,preferEnhancedSpeech,allowReceiverMix) with{RequestedAudioSelection=selection};
        }
        catch (Exception error) when (error is XmlException or OverflowException)
        { throw new FormatException(I18n.Diagnostic("The DASH manifest contains invalid XML or time specifications.", "5baeb2791c50"), error); }
    }

    private static Presentation ParseDocument(Uri address, byte[] manifest, int maximumHeight, string? output, string? language,
        int? selectedPeriod, bool preview, bool allPeriods,string? audioSelection,bool requireAudioDescription,bool preferAudioDescription,
        bool preferEnhancedSpeech,bool allowReceiverMix)
    {
        using var input = new MemoryStream(manifest, writable: false);
        using var reader = XmlReader.Create(input, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaximumManifestBytes
        });
        var root = XDocument.Load(reader).Root;
        if (root?.Name != Mpd + "MPD")
            throw new FormatException(I18n.Diagnostic("The link does not provide a valid DASH manifesto.", "8acbc6a648ce"));
        if (((string?)root.Attribute("type") ?? "static") != "static")
            throw new FormatException(I18n.Diagnostic("This DASH download requires a static manifest.", "a79ddf67db6b"));
        if (root.Descendants(Mpd + "ContentProtection").Any())
            throw new FormatException(I18n.Diagnostic("The DASH manifesto contains protected media.", "7273c1925d2d"));
        if (root.DescendantsAndSelf().Attributes(XLink + "href").Any())
            throw new FormatException(I18n.Diagnostic("External DASH manifest sections are not supported.", "e033b7fc3905"));
        var periods = root.Elements(Mpd + "Period").Take(MaximumPeriods + 1).ToArray();
        if (periods.Length is < 1 or > MaximumPeriods)
            throw new FormatException($"{I18n.Diagnostic("DASH requires 1 to", "a80bcacbc911")} {MaximumPeriods} Medienabschnitte.");
        var programDuration = ReadDuration(root, "mediaPresentationDuration");
        var timeline = ReadPeriods(periods, programDuration);
        var title = ShortText(root.Element(Mpd + "ProgramInformation")?.Element(Mpd + "Title")?.Value, 160);
        if (periods.Length > 1 && selectedPeriod is null && !allPeriods)
        {
            if (!preview) throw new FormatException(I18n.Diagnostic("The DASH manifesto has several sections, selecting one for export.", "23959f292352"));
            return new(null, null, title, programDuration ?? (timeline[^1].Start + timeline[^1].Duration))
            { Periods = timeline, RequiresPeriodSelection = true, RequestedLanguage = language };
        }
        if (selectedPeriod > periods.Length) throw new FormatException(I18n.Diagnostic("The selected DASH section is missing from the manifest.", "02d1ea440151"));
        if (!allPeriods || periods.Length == 1)
        {
            int index = (selectedPeriod ?? 1) - 1;
            var single = ParsePeriod(address, root, periods[index], maximumHeight, output, language, title, timeline[index].Duration,
                audioSelection:audioSelection,requireAudioDescription:requireAudioDescription,preferAudioDescription:preferAudioDescription,
                preferEnhancedSpeech:preferEnhancedSpeech,allowReceiverMix:allowReceiverMix);
            return single with { RequestedLanguage = language, Periods = timeline, SelectedPeriod = selectedPeriod, AllPeriods = allPeriods };
        }

        return ReadPresentation(address, root, periods, timeline, maximumHeight, output, language, title,audioSelection,
            requireAudioDescription,preferAudioDescription,preferEnhancedSpeech,allowReceiverMix);
    }

    private static Presentation ReadPresentation(Uri address, XElement root, XElement[] periods, DashPeriodInfo[] timeline,
        int height, string? output, string? language, string? title,string? audioSelection,bool requireAudioDescription,
        bool preferAudioDescription,bool preferEnhancedSpeech,bool allowReceiverMix)
    {
        var sections = new List<Presentation>(periods.Length);
        TimeSpan end = TimeSpan.Zero;
        int requests = 0;
        for (int index = 0; index < periods.Length; index++)
        {
            var range = timeline[index];
            if (range.Start != end || range.Duration is not { } duration)
                throw new FormatException(I18n.Diagnostic("The total output requires continuous DASH sections of known duration.", "97890f516eab"));
            end += duration;
            var section = ParsePeriod(address, root, periods[index], height, output, language, title, duration,
                audioSelection:audioSelection,requireAudioDescription:requireAudioDescription,
                preferAudioDescription:preferAudioDescription,preferEnhancedSpeech:preferEnhancedSpeech,allowReceiverMix:allowReceiverMix);
            if (sections.Count > 0 && !SameTracks(sections[0], section))
                throw new FormatException(I18n.Diagnostic("Track format or language alternate between the DASH sections.", "ac25b7309244"));
            var tracks = new[] { section.Video, section.Audio, section.Subtitle,section.DescriptionMix }.OfType<Track>().ToArray();
            if (tracks.Any(track => track.HasPresentationOffset))
                throw new FormatException(I18n.Diagnostic("This DASH complete edition requires sections without offset of media time.", "43133b832cb3"));
            requests += tracks.Sum(track => track.Segments.Length);
            if (requests > MaximumSegments)
                throw new FormatException(I18n.Diagnostic("The DASH Total output contains too many segment requests.", "ffe0a5205b97"));
            sections.Add(section);
        }

        var sharedLanguages = sections[0].Languages.Where(option => sections.All(section =>
            section.Languages.Any(item => item.Kind == option.Kind && item.Language == option.Language))).ToArray();
        var sharedAudio=sections[0].AudioTracks.Where(option=>sections.All(section=>section.AudioTracks.Any(item=>
            item.Id==option.Id && item.Available==option.Available))).ToArray();
        return sections[0] with
        {
            Duration = end, RequestedLanguage = language, Languages = sharedLanguages,AudioTracks=sharedAudio, Periods = timeline,
            AllPeriods = true, Sections = [.. sections]
        };

        static bool SameTracks(Presentation first, Presentation other) =>
            Compatible(first.Video, other.Video) && Compatible(first.Audio, other.Audio) && Compatible(first.Subtitle, other.Subtitle)&&Compatible(first.DescriptionMix,other.DescriptionMix);

        static bool Compatible(Track? first, Track? other) => first is null || other is null
            ? first is null && other is null
            : first.Info.MimeType == other.Info.MimeType && first.Info.Height == other.Info.Height &&
                string.Equals(first.Info.Codecs, other.Info.Codecs, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(first.Info.Language, other.Info.Language, StringComparison.OrdinalIgnoreCase) &&
                first.Info.AudioDescription==other.Info.AudioDescription && first.Info.EnhancedSpeech==other.Info.EnhancedSpeech&&first.Info.ReceiverMixed==other.Info.ReceiverMixed;
    }

    private static Presentation ParsePeriod(Uri address, XElement root, XElement period, int maximumHeight,
        string? output, string? language, string? title, TimeSpan? duration,TimeSpan? liveFrom=null,string? audioSelection=null,
        bool requireAudioDescription=false,bool preferAudioDescription=false,bool preferEnhancedSpeech=false,bool includeLiveCaptions=false,bool allowReceiverMix=true)
    {
        var all = period.Elements(Mpd + "AdaptationSet").SelectMany(set => set.Elements(Mpd + "Representation").Select(element =>
            new Representation([root, period, set, element],
                (Inherit([set, element], "mimeType") ?? "").ToLowerInvariant(),
                (int)Number(Inherit([set, element], "height"), 0, 0, int.MaxValue),
                Number((string?)element.Attribute("bandwidth"), 0),
                set.Elements(Mpd + "Role").Any(role => (string?)role.Attribute("value") == "main")))).ToArray();
        var video = all.Where(item => item.Mime == "video/mp4")
            .OrderBy(item => maximumHeight > 0 && item.Height > maximumHeight)
            .ThenByDescending(item => item.Main)
            .ThenByDescending(item => maximumHeight > 0 && item.Height > maximumHeight ? -item.Height : item.Height)
            .ThenByDescending(item => item.Bandwidth).FirstOrDefault();
        var rawTracks = all.Where(item => item.Mime=="audio/mp4" || item.IsSubtitle).ToArray();
        var preselections=ReadPreselections(period,rawTracks);
        var mixTracks=preselections.Where(item=>item.IndependentDescription).SelectMany(item=>rawTracks.Where(track=>
            track.AdaptationId==item.Components[1]&&rawTracks.Any(baseTrack=>baseTrack.AdaptationId==item.Components[0]&&
                SupportsPreselectionPair(track,baseTrack))).Select(track=>track with{Preselection=item})).ToArray();
        var dependentSets=mixTracks.Select(track=>track.AdaptationId).ToHashSet(StringComparer.Ordinal);
        var tracks=rawTracks.Concat(mixTracks).ToArray();
        Representation? MixBase(Representation item)
        {
            if(!item.ReceiverMix||!item.AudioDescription)return null;
            var deps=item.Dependencies;var sets=item.MixAdaptations;
            if(deps.Length==0&&sets.Length==0||sets.Length>1||sets.Length==1&&sets[0].Length==0)return null;
            var candidates=tracks.Where(baseTrack=>baseTrack.Mime=="audio/mp4"&&!baseTrack.ReceiverMix&&!baseTrack.AudioDescription&&
                (item.Preselection==null||IndependentAudioCodec(baseTrack))&&
                (deps.Length==0||baseTrack.Id!=null&&deps.Contains(baseTrack.Id,StringComparer.Ordinal))&&
                (sets.Length==0||baseTrack.AdaptationId==sets[0])).ToArray();
            // An explicit dependency ID may offer multiple equivalent encodings of one adaptation.
            if(candidates.Length==0||candidates.Select(baseTrack=>baseTrack.AdaptationId??baseTrack.Id).Distinct(StringComparer.Ordinal).Count()!=1)
                return null;
            return candidates.OrderByDescending(baseTrack=>baseTrack.Main).ThenByDescending(baseTrack=>baseTrack.Bandwidth).First();
        }
        // Older saved selections may refer to the original explicit
        // receiver-mix descriptor of a component now also in a Preselection.
        // Such an ID still resolves to the verified two-component mix.
        bool Available(Representation item)=>(item.Preselection!=null||!item.PreselectionOnly&&
            (!dependentSets.Contains(item.AdaptationId)||item.ReceiverMix))&&
            (!item.ReceiverMix||allowReceiverMix&&MixBase(item)!=null);
        var audioTracks=tracks.Where(item=>item.Mime=="audio/mp4").GroupBy(item=>item.AudioSelection,StringComparer.Ordinal)
            .Select(group=>group.OrderByDescending(Available).ThenByDescending(item=>item.Bandwidth).First())
            .Where(item=>item.Preselection!=null||!item.PreselectionOnly&&(!dependentSets.Contains(item.AdaptationId)||
                item.ReceiverMix&&item.AudioSelection==audioSelection))
            .Select(item=>new DashAudioTrackOption(item.AudioSelection,(item.Label??item.Language??"Soundtrack")+(item.ReceiverMix?" · Audio description with main sound":""),
                item.Language,item.Main,Available(item),item.AudioDescription,item.EnhancedSpeech,item.Role,item.ReceiverMix))
            .Concat(preselections.Where(item=>!item.IndependentDescription).Select(item=>new DashAudioTrackOption(item.SelectionId,
                (item.Label??item.Language??"Tone-capture")+" · Presentation decoder required",item.Language,item.Role=="main",false,
                item.Description,item.Enhanced,item.Role))).Take(100).ToArray();
        var languages = tracks.Where(item => item.Language is not null)
            .DistinctBy(item => (item.Mime, item.Language)).Take(64)
            .Select(item => new DashLanguageOption(item.Mime == "audio/mp4" ? "audio" : "subtitle", item.Language!, item.Label, item.Role))
            .ToArray();
        bool subtitleOutput=output=="subtitle";
        var candidates = tracks.Where(item => (subtitleOutput?item.IsSubtitle:item.Mime=="audio/mp4") &&
                (subtitleOutput || Available(item) && (audioSelection==null || item.AudioSelection==audioSelection) &&
                    (!requireAudioDescription || item.AudioDescription)) &&
                (language is null || item.Language == language || item.Language?.StartsWith(language + "-", StringComparison.Ordinal) == true))
            .OrderByDescending(item => language is not null && item.Language == language)
            .ThenBy(item=>preferAudioDescription && !item.AudioDescription).ThenBy(item=>preferEnhancedSpeech && !item.EnhancedSpeech)
            .ThenByDescending(item => item.Main).ThenBy(item=>item.ReceiverMix)
            .ThenBy(item=>item.Preselection==null&&dependentSets.Contains(item.AdaptationId))
            .ThenByDescending(item => item.Bandwidth).ToArray();
        Representation? chosen=null;
        Track? description=null,selectedAudio=null;
        FormatException? mixError=null;
        foreach(var candidate in candidates)
        {
            if(subtitleOutput){chosen=candidate;break;}
            if(!candidate.ReceiverMix){chosen=candidate;selectedAudio=ReadTrack(address,candidate,duration,liveFrom);break;}
            try
            {
                var baseTrack=MixBase(candidate)??throw new FormatException(I18n.Diagnostic("For this audio description, the linked main sound is missing.", "93feed0cfd93"));
                var main=ReadTrack(address,baseTrack,duration,liveFrom);
                var commentary=ReadTrack(address,candidate,duration,liveFrom);
                RequireMixTimeline(main,commentary,includeLiveCaptions);
                selectedAudio=main with{SourceAudioInfo=main.Info,Info=main.Info with
                {
                    AudioSelection=candidate.AudioSelection,AudioDescription=true,ReceiverMixed=true,
                    Label=candidate.Label??"Audio description with main sound",Language=candidate.Language??baseTrack.Language,
                    Role="description"
                }};
                chosen=candidate;description=commentary;break;
            }
            catch(FormatException error){mixError=error;}
        }
        if(!subtitleOutput&&chosen==null&&preselections.Any(item=>!item.IndependentDescription)&&
            (audioSelection!=null?preselections.Any(item=>item.SelectionId==audioSelection&&!item.IndependentDescription):
                audioTracks.Length>0&&audioTracks.All(item=>!item.Available)))
            throw new FormatException(I18n.Diagnostic("The selected DASH sound capture requires a compatible presentation decoder.", "cd124b2841e3"));
        if(!subtitleOutput&&chosen==null&&(audioSelection!=null||requireAudioDescription))
            throw mixError??new FormatException(I18n.Diagnostic("The selected DASH audio track or audio description is not available.", "bf7eb9373414"));
        if(chosen==null&&language!=null)
            throw mixError??new FormatException($"{I18n.Diagnostic("The DASH manifest offers for", "f9da3d7a30e7")} {language} {I18n.Diagnostic("No suitable", "66b986a6355e")} {(output=="subtitle"?"WebVTT-Spur":I18n.Diagnostic("MP4 soundtrack", "c88569895c9e"))}.");
        Presentation plan;
        if (output == "subtitle")
        {
            if (chosen is null) throw new FormatException(I18n.Diagnostic("The manifest does not contain a separate WebVTT subtitle file.", "773441ac322a"));
            plan = new(null, null, title, duration, ReadTrack(address, chosen, duration,liveFrom));
        }
        else if (output == "audio")
        {
            if (chosen is null) throw new FormatException(I18n.Diagnostic("The manifest does not contain a separate MP4 audio track.", "e4516c306227"));
            plan = new(null, selectedAudio, title, duration);
        }
        else
        {
            if ((video is null && chosen is null) ||
                (video is null && all.Any(item => item.Mime.StartsWith("video/", StringComparison.Ordinal))) ||
                (chosen is null && all.Any(item => item.Mime.StartsWith("audio/", StringComparison.Ordinal))))
                throw new FormatException(I18n.Diagnostic("The DASH manifesto requires supported MP4 tracks for both sound and image.", "98321e73f95d"));
            plan = new(video is null ? null : ReadTrack(address, video, duration,liveFrom),
                selectedAudio, title, duration);
        }
        return plan with { DescriptionMix=description,Languages = languages,AudioTracks=audioTracks,
            CaptionTracks=includeLiveCaptions?ReadCaptionTracks(address,tracks,duration,liveFrom):[] };
    }

    private static DashPeriodInfo[] ReadPeriods(XElement[] periods, TimeSpan? total)
    {
        var starts = periods.Select(period => ReadDuration(period, "start")).ToArray();
        var durations = periods.Select(period => ReadDuration(period, "duration")).ToArray();
        var result = new DashPeriodInfo[periods.Length];
        TimeSpan priorEnd = TimeSpan.Zero;
        for (int index = 0; index < periods.Length; index++)
        {
            var start = starts[index] ?? priorEnd;
            if (index == 0 && start != TimeSpan.Zero || start < priorEnd || start >= total)
                throw new FormatException(I18n.Diagnostic("The DASH section times overlap or are outside the presentation.", "7e5e285ba8ed"));
            var boundary = index + 1 < periods.Length ? starts[index + 1] : total;
            var duration = durations[index] ?? (boundary - start);
            if (duration <= TimeSpan.Zero || index + 1 < periods.Length && duration is null ||
                boundary is { } end && start + duration > end)
                throw new FormatException(I18n.Diagnostic("The duration of a DASH section is not unique or exceeds its limit.", "b32f961ccff5"));
            result[index] = new(index + 1, ShortText((string?)periods[index].Attribute("id"), 100), start, duration);
            if (duration is { } known) priorEnd = start + known;
        }
        return result;
    }

    private static Track ReadTrack(Uri address, Representation track, TimeSpan? duration,TimeSpan? liveFrom=null)
    {
        var root = address;
        var modes = new List<XElement>();
        foreach (var level in track.Levels)
        {
            if (level.Element(Mpd + "BaseURL")?.Value.Trim() is { Length: > 0 } location)
                root = Resolve(root, location);
            var addressing = level.Elements().Where(item => item.Name.Namespace == Mpd &&
                item.Name.LocalName is "SegmentTemplate" or "SegmentList" or "SegmentBase").Take(2).ToArray();
            if (addressing.Length > 1)
                throw new FormatException(I18n.Diagnostic("The DASH section contains several segment addresses.", "2c14a28c6c91"));
            if (addressing.Length == 0) continue;
            var mode = addressing[0];
            if (modes.Count > 0 && modes[^1].Name != mode.Name) modes.Clear();
            modes.Add(mode);
        }

        if (track.Mime == "text/vtt" && modes.Count != 0)
            throw new FormatException(I18n.Diagnostic("DASH subtitles require a coherent WebVTT file.", "4e958cfe7ab1"));
        var segments = modes.LastOrDefault()?.Name.LocalName switch
        {
            "SegmentTemplate" => TemplateSegments(root, track, modes, duration,liveFrom),
            "SegmentList" => ListedSegments(root, modes,liveFrom),
            _ => SingleFile(root, address)
        };
        return new(new(track.Mime, track.Height > 0 ? track.Height : null, track.Bandwidth > 0 ? track.Bandwidth : null,
            track.Language ?? ShortText(Inherit(track.Levels, "lang"), 35), ShortText(Inherit(track.Levels, "codecs"), 100),
            segments.Length, track.Label, track.Role,track.Mime=="audio/mp4"?track.AudioSelection:null,track.AudioDescription,
            track.EnhancedSpeech,track.HearingImpaired), segments)
        {
            HasPresentationOffset = Inherit(modes, "presentationTimeOffset") is { } rawOffset &&
                (!long.TryParse(rawOffset, NumberStyles.None, CultureInfo.InvariantCulture, out long offset) || offset != 0),
            RepresentationId=track.Id
        };
    }

    private static Segment[] SingleFile(Uri root, Uri manifest)
    {
        if (root == manifest || root.AbsolutePath.EndsWith('/'))
            throw new FormatException(I18n.Diagnostic("The DASH track lacks the complete media file.", "7ea25379f308"));
        return [new(root, null)];
    }

    private static Segment[] ListedSegments(Uri root, List<XElement> levels,TimeSpan? liveFrom)
    {
        var init = levels.AsEnumerable().Reverse().Select(item => item.Element(Mpd + "Initialization")).FirstOrDefault(item => item is not null);
        if (init is null) throw new FormatException(I18n.Diagnostic("The DASH segment list lacks MP4 initialization.", "323fd06d3eec"));
        var list = levels.AsEnumerable().Reverse().FirstOrDefault(item => item.Elements(Mpd + "SegmentURL").Any());
        if (list is null) throw new FormatException(I18n.Diagnostic("The DASH segment list does not contain any media data.", "3e191c20f013"));
        var parts = list.Elements(Mpd + "SegmentURL").Take(MaximumSegments + 1).ToArray();
        CheckCount(parts.Length);
        var media=parts.Select(item=>Read(item,"media","mediaRange")).ToArray();
        var timeline=levels.AsEnumerable().Reverse().Select(item=>item.Element(Mpd+"SegmentTimeline")).FirstOrDefault(item=>item!=null);
        long step=Number(Inherit(levels,"duration"),0);
        if(timeline==null && step==0)
            return [Read(init,"sourceURL","range"),..media];
        long timescale=Number(Inherit(levels,"timescale"),1,1,uint.MaxValue);
        long offset=Number(Inherit(levels,"presentationTimeOffset"),0);
        long number=Number(Inherit(levels,"startNumber"),1);
        int position=0;
        long current=0;
        if(timeline==null)
        {
            // A sliding list with only a duration does not identify its
            // current sample time unambiguously.
            if(liveFrom!=null && (number!=1 || offset!=0))
                throw new FormatException(I18n.Diagnostic("DASH Live Segment List requires an explicit timeline.", "8861f3e6397b"));
            Append(0,step,media.Length);
        }
        else
        {
            var entries=timeline.Elements(Mpd+"S").Take(MaximumSegments+1).ToArray();
            CheckCount(entries.Length);
            for(int i=0;i<entries.Length;i++)
            {
                var entry=entries[i];
                long start=Number((string?)entry.Attribute("t"),current);
                long duration=Number((string?)entry.Attribute("d"),0,1);
                long repeat=Number((string?)entry.Attribute("r"),0,-1,MaximumSegments);
                if(duration<=0 || start<current || entry.Attribute("n")!=null)
                    throw new FormatException(I18n.Diagnostic("Invalid DASH segment list time.", "8baba9e7f582"));
                long count=repeat+1;
                if(repeat==-1)
                {
                    if(i==entries.Length-1)count=media.Length-position;
                    else
                    {
                        long boundary=Number((string?)entries[i+1].Attribute("t"),-1);
                        if(boundary<=start || (boundary-start)%duration!=0)
                            throw new FormatException(I18n.Diagnostic("The DASH segment list contains an unclear repetition.", "e5633418cbef"));
                        count=(boundary-start)/duration;
                    }
                }
                Append(start,duration,count);
            }
        }
        if(position!=media.Length)throw new FormatException(I18n.Diagnostic("DASH segment list and timeline have different lengths.", "c3be7205755c"));
        long? lower=liveFrom==null?null:checked(offset+(long)(liveFrom.Value.Ticks*(decimal)timescale/TimeSpan.TicksPerSecond));
        return [Read(init,"sourceURL","range"),..media.Where(segment=>lower==null ||
            checked(segment.StartUnits!.Value+segment.DurationUnits)>lower.Value)];

        void Append(long start,long length,long count)
        {
            if(count<=0 || count>media.Length-position)throw new FormatException(I18n.Diagnostic("DASH segment list and timeline do not match.", "312736d9dc3b"));
            for(long i=0;i<count;i++)
            {
                media[position]=media[position] with{StartUnits=start,DurationUnits=length,TimeScale=timescale,
                    PresentationOffset=offset,Sequence=number};
                position++;number=checked(number+1);start=checked(start+length);
            }
            current=start;
        }

        Segment Read(XElement item, string source, string range)
        {
            var location = (string?)item.Attribute(source);
            var bounds = (string?)item.Attribute(range);
            if (string.IsNullOrWhiteSpace(location) && string.IsNullOrWhiteSpace(bounds))
                throw new FormatException(I18n.Diagnostic("The DASH segment list lacks an address or byte range.", "a7eb9f029e3e"));
            return new(string.IsNullOrWhiteSpace(location) ? root : Resolve(root, location), ReadRange(bounds));
        }
    }

    private static Segment[] TemplateSegments(Uri root, Representation track, List<XElement> levels, TimeSpan? period,
        TimeSpan? liveFrom=null)
    {
        string media = Inherit(levels, "media") ?? throw new FormatException(I18n.Diagnostic("The DASH segment template lacks the media address.", "405dc99d1190"));
        string? init = Inherit(levels, "initialization");
        var initElement = levels.AsEnumerable().Reverse().Select(item => item.Element(Mpd + "Initialization"))
            .FirstOrDefault(item => item is not null);
        if (string.IsNullOrWhiteSpace(init)) init = (string?)initElement?.Attribute("sourceURL");
        var initRange = ReadRange((string?)initElement?.Attribute("range"));
        if (string.IsNullOrWhiteSpace(init) && initRange is null)
            throw new FormatException(I18n.Diagnostic("The DASH segment template lacks MP4 initialization.", "ad27358d6564"));

        long scale = Number(Inherit(levels, "timescale"), 1, 1, uint.MaxValue);
        long offset = Number(Inherit(levels, "presentationTimeOffset"), 0);
        long number = Number(Inherit(levels, "startNumber"), 1);
        long endNumber = Number(Inherit(levels, "endNumber"), long.MaxValue, number);
        long? periodUnits = period is null ? null : (long)Math.Ceiling(period.Value.Ticks * (decimal)scale / TimeSpan.TicksPerSecond);
        long? visibleFrom=liveFrom is null?null:checked(offset+(long)Math.Floor(liveFrom.Value.Ticks*(decimal)scale/TimeSpan.TicksPerSecond));
        var timeline = levels.AsEnumerable().Reverse().Select(item => item.Element(Mpd + "SegmentTimeline"))
            .FirstOrDefault(item => item is not null);
        var segments = new List<Segment>
        {
            new(string.IsNullOrWhiteSpace(init) ? root : Resolve(root, Expand(init, track, number, null)), initRange)
        };
        if (timeline is null)
        {
            long step = Number(Inherit(levels, "duration"), 0, 1);
            if (step == 0) throw new FormatException(I18n.Diagnostic("The DASH segment template lacks the segment duration.", "b00f05f91033"));
            if(liveFrom!=null && offset!=0)
                throw new FormatException(I18n.Diagnostic("DASH-Live without an explicit timeline requires a clear media time.", "2580155b3f8c"));
            long count = CountCovering(periodUnits ?? throw new FormatException(I18n.Diagnostic("The DASH segment template lacks the runtime.", "47a261355f00")), step);
            Add(0, step, count);
        }
        else
        {
            var entries = timeline.Elements(Mpd + "S").Take(MaximumSegments + 1).ToArray();
            CheckCount(entries.Length);
            long current = 0;
            for (int index = 0; index < entries.Length; index++)
            {
                var entry = entries[index];
                long start = Number((string?)entry.Attribute("t"), current);
                long step = Number((string?)entry.Attribute("d"), 0, 1);
                if (step == 0) throw new FormatException(I18n.Diagnostic("A DASH period of time requires its duration.", "c4ca5e47aab1"));
                long repeats = Number((string?)entry.Attribute("r"), 0, -1, liveFrom!=null?int.MaxValue:MaximumSegments);
                if (entry.Attribute("n") is not null || start < current)
                    throw new FormatException(I18n.Diagnostic("The DASH segment timeline uses unsupported numbering or overlap.", "48b01e54787d"));
                long count = repeats + 1;
                if (repeats == -1)
                {
                    long boundary = index < entries.Length - 1
                        ? Number((string?)entries[index + 1].Attribute("t"), -1)
                        : checked(offset + (periodUnits ?? throw new FormatException(I18n.Diagnostic("The repeated DASH timeline is missing the end.", "ff9bf3f42931"))));
                    if (boundary <= start || index < entries.Length - 1 && (boundary - start) % step != 0)
                        throw new FormatException(I18n.Diagnostic("The repeated DASH period does not clearly border on the next segment.", "cd5c9910b18e"));
                    count = CountCovering(boundary - start, step);
                }
                current = Add(start, step, count);
                if (number > endNumber) break;
            }
        }
        return segments.ToArray();

        long Add(long timestamp, long step, long count)
        {
            long remaining = endNumber - number;
            if (remaining < 0) return timestamp;
            if (remaining < count - 1) count = remaining + 1;
            if(visibleFrom is long lower && lower>timestamp)
            {
                long skip=Math.Min(count,(lower-timestamp)/step);
                timestamp=checked(timestamp+skip*step);
                number=checked(number+skip);
                count-=skip;
            }
            if(count==0)return timestamp;
            CheckCount(checked(segments.Count - 1L + count));
            for (long index = 0; index < count; index++)
            {
                segments.Add(new(Resolve(root, Expand(media, track, number, timestamp)), null)
                {
                    StartUnits=timestamp,DurationUnits=step,TimeScale=scale,PresentationOffset=offset,Sequence=number
                });
                timestamp = checked(timestamp + step);
                number = checked(number + 1);
            }
            return timestamp;
        }
    }

    private static long CountCovering(long duration, long step) => 1 + (duration - 1) / step;

    private static void CheckCount(long count)
    {
        if (count is < 1 or > MaximumSegments)
            throw new FormatException($"{I18n.Diagnostic("A DASH track must be between 1 and", "566c33407248")} {MaximumSegments} {I18n.Diagnostic("segments.", "6260aa1450d7")}");
    }

    private static string Expand(string template, Representation track, long number, long? time)
    {
        var result = new StringBuilder(template.Length);
        for (int position = 0; position < template.Length; position++)
        {
            if (template[position] != '$') { result.Append(template[position]); continue; }
            int end = template.IndexOf('$', position + 1);
            if (end < 0) throw new FormatException(I18n.Diagnostic("The DASH address template contains an open placeholder.", "26019762f75e"));
            var field = template.AsSpan(position + 1, end - position - 1);
            position = end;
            if (field.IsEmpty) { result.Append('$'); continue; }
            if (field.SequenceEqual("RepresentationID"))
            {
                result.Append(Uri.EscapeDataString(track.Id ?? throw new FormatException(I18n.Diagnostic("The DASH trace lacks its identifier.", "924fcee8d266"))));
                continue;
            }
            int modifier = field.IndexOf('%');
            var key = modifier < 0 ? field : field[..modifier];
            long value = key switch
            {
                "Number" => number,
                "Time" when time is not null => time.Value,
                "Bandwidth" => track.Bandwidth,
                _ => throw new FormatException(I18n.Diagnostic("The DASH address template contains an unsupported wildcard.", "6e4402af5152"))
            };
            int digits = 0;
            if (modifier >= 0)
            {
                var format = field[modifier..];
                if (format.Length < 4 || !format.StartsWith("%0", StringComparison.Ordinal) || format[^1] != 'd' ||
                    !int.TryParse(format[2..^1], NumberStyles.None, CultureInfo.InvariantCulture, out digits) || digits is < 1 or > 20)
                    throw new FormatException(I18n.Diagnostic("The DASH address template contains an invalid number format.", "cbd9dc66c303"));
            }
            result.Append(value.ToString("D" + digits.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture));
        }
        return result.ToString();
    }

    private static string? ShortText(string? text, int limit)
    {
        if (text is null) return null;
        var clean = new string(text.Where(character => !char.IsControl(character)).Take(limit).ToArray()).Trim();
        return clean.Length == 0 ? null : clean;
    }

    private static string? Inherit(IEnumerable<XElement> levels, string attribute) =>
        levels.Reverse().Select(item => (string?)item.Attribute(attribute)).FirstOrDefault(value => value is not null);

    private static long Number(string? value, long fallback, long minimum = 0, long maximum = long.MaxValue)
    {
        if (value is null) return fallback;
        if (!long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long number) ||
            number < minimum || number > maximum)
            throw new FormatException(I18n.Diagnostic("The DASH manifesto contains an invalid figure.", "6aa8d6d58749"));
        return number;
    }

    private static ByteRange? ReadRange(string? value)
    {
        if (value is null) return null;
        var endpoints = value.Split('-');
        if (endpoints.Length != 2) throw new FormatException(I18n.Diagnostic("The DASH manifesto contains an invalid byte range.", "29f4b8c67065"));
        long first = Number(endpoints[0], 0);
        return new(first, Number(endpoints[1], 0, first, long.MaxValue - 1));
    }

    private static TimeSpan? ReadDuration(XElement level, string field)
    {
        if ((string?)level.Attribute(field) is not { } value) return null;
        if (value.Contains('Y') || value.Split('T')[0].Contains('M'))
            throw new FormatException(I18n.Diagnostic("Time indications in years and months are not supported for DASH.", "307fdc5f9fde"));
        var duration = XmlConvert.ToTimeSpan(value);
        if (duration < TimeSpan.Zero || field != "start" && duration == TimeSpan.Zero)
            throw new FormatException(I18n.Diagnostic("The DASH term is invalid.", "6b2ec40e09b9"));
        return duration;
    }

    private static Uri Resolve(Uri origin, string location)
    {
        if (location.Length > 4096 || !Uri.TryCreate(origin, location.Trim(), out var target) ||
            target.AbsoluteUri.Length > 4096)
            throw new FormatException(I18n.Diagnostic("The DASH manifest contains an invalid segment address.", "0225adf4e710"));
        var result = Engine.WebUrl(target.AbsoluteUri);
        if (origin.Scheme == "https" && result.Scheme != "https")
            throw new FormatException(I18n.Diagnostic("A DASH segment would turn off HTTPS.", "529991fcde42"));
        return new UriBuilder(result) { Fragment = "" }.Uri;
    }
}
