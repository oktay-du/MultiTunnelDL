using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;
using System.Threading.Channels;

namespace MultiTunnelDL.Core;

public sealed record HlsAudioOption(string Name, string? Language, bool Separate, bool Default, bool Available,
    bool AudioDescription=false,bool EnhancedSpeech=false);
public sealed record HlsSubtitleOption(string Name,string? Language,bool Default,bool Forced,bool HearingImpaired,bool Available);

public sealed record HlsMediaInfo(string OutputName, bool Live, int? Height, long? Bandwidth, string? AudioLanguage,
    bool SeparateAudio, int MediaSegments, int? AudioSegments, TimeSpan? Duration, bool UsesAes128, bool AboveHeightLimit = false)
{
    public HlsAudioOption[] AudioOptions { get; init; } = [];
    public HlsSubtitleOption[] SubtitleOptions { get; init; } = [];
    public string? RequestedAudioLanguage { get; init; }
    public string? RequestedAudioName { get; init; }
    public string? AudioName { get; init; }
    public bool AudioDescription { get; init; }
    public bool AudioEnhancedSpeech { get; init; }
    public string? RequestedSubtitleLanguage { get; init; }
    public string? RequestedSubtitleName { get; init; }
    public string? SubtitleLanguage { get; init; }
    public string? SubtitleName { get; init; }
    public int? SubtitleSegments { get; init; }
    public string? SubtitleAlignment { get; init; }
    public bool SubtitleForced { get; init; }
    public bool SubtitleHearingImpaired { get; init; }
    public string? LiveSubtitleStatus { get; init; }
    public int? LiveSubtitleGaps { get; init; }
    public DateTimeOffset? CapturedFrom { get; init; }
    public DateTimeOffset? CapturedUntil { get; init; }
    public string? CaptureClock { get; init; }
    public string? VideoRevision { get; init; }
    public bool EmbeddedAudioVerificationRequired { get; init; }
    public string? Revision { get; init; }
    internal HlsMediaInfo Copy() => this with { AudioOptions = [.. AudioOptions],SubtitleOptions=[..SubtitleOptions] };
}

public sealed record HlsTrackAttempt(string Track, int CompletedSegments, int InitializationSegments, int Retries,
    long AcceptedBytes, long RolledBackBytes, ulong? LastSequence, int RefreshRequests, string? Boundary);
public sealed record HlsTransferProgress(DateTimeOffset StartedAt, DateTimeOffset ObservedAt, string Phase, string? Revision,
    bool? Live, int? Height, HlsTrackAttempt[] Tracks)
{
    public string? RunId { get; init; }
    public string? RouteId { get; init; }
}
public sealed record HlsTransferAttempt(DateTimeOffset StartedAt, DateTimeOffset FinishedAt, string Outcome, string Phase,
    string? Revision, bool? Live, int? Height, HlsTrackAttempt[] Tracks)
{
    public string? RunId { get; init; }
    public string? RouteId { get; init; }
    public string? TaskOutcome { get; init; }
    public int? HttpStatus { get; init; }
    public DateTimeOffset? RetryAt { get; init; }
    internal HlsTransferAttempt Copy() => this with { Tracks = [.. Tracks] };
}

public sealed class HlsPreviewChangedException()
    : IOException(I18n.Diagnostic("The HLS playlist you selected has changed since the preview.", "3fe4d38def8b"));

internal static partial class Hls
{
    private sealed record KeyInfo(Uri Address, byte[]? Iv);
    private sealed record SegmentRange(long Start, long Length)
    {
        public long End => Start + (Length - 1);
    }

    private sealed record MediaSegment(Uri Address, KeyInfo? Key, ulong Sequence, SegmentRange? Range = null,
        double? DurationSeconds=null,DateTimeOffset? ProgrammeTime=null,ulong Discontinuity=0);
    private sealed record Rendition(string? Link, HlsAudioOption Option, bool AutoSelect);
    private sealed record SubtitleDeclaration(string? Link,HlsSubtitleOption Option);
    private sealed record SubtitleRendition(Uri? Address,HlsSubtitleOption Option);
    private sealed record Variant(string Video, string? Audio, long Bandwidth, int Height, string? AudioLanguage,
        HlsAudioOption[] Options, bool AudioMatched = false)
    {
        public string? AudioName { get; init; }
        public HlsAudioOption? ChosenAudio{get;init;}
        public SubtitleDeclaration[] Subtitles{get;init;}=[];
    }
    private sealed record MediaPlaylist(Uri Uri, string[] Lines)
    {
        internal bool Live => !Lines.Contains("#EXT-X-ENDLIST");
    }
    private sealed record Manifest(MediaPlaylist Video, MediaPlaylist? Audio, Variant? Selected, string? AudioLanguage, string? AudioName)
    {
        public SubtitleRendition[] Subtitles{get;init;}=[];
        public bool EmbeddedAudioVerificationRequired{get;init;}
    }
    private sealed class SegmentInterrupted(string message, Exception? inner = null) : IOException(message, inner);

    private sealed class TrackCounter(string name, Action<HlsTrackAttempt>? update)
    {
        internal int Completed;
        internal int Initialization;
        internal int Retries;
        internal long Bytes;
        internal long RolledBack;
        internal ulong? LastSequence;
        internal int RefreshRequests;
        internal string? Boundary;
        internal HlsTrackAttempt Sample() => new(name, Completed, Initialization, Volatile.Read(ref Retries), Bytes, RolledBack, LastSequence, RefreshRequests, Boundary);
        internal void Publish() => update?.Invoke(Sample());
    }

    public static async Task<string> Save(HttpClient client, string url, string staging,
        Action<long, long?> progress, CancellationToken token, DownloadPacer? pacer = null, int maximumHeight = 0,
        int segmentRetries = 0, TimeSpan liveDuration = default, int connections = 1, DownloadHttpHeaders? headers = null,
        string? ffmpeg = null, Action<HlsMediaInfo>? completed = null, string? audioLanguage = null, string? expectedRevision = null,
        string? audioName = null, Action<HlsTransferAttempt>? observed = null, Action<HlsTransferProgress>? inProgress = null,
        BroadcastSink? playback = null,bool preserveRecording=false,string? subtitleLanguage=null,string? subtitleName=null,
        bool captureLiveSubtitles=false,string? liveSubtitleLanguage=null,string[]? preferredSubtitles=null,
        Action<long>? captionOutputCheck=null,bool enableAnyLiveSubtitle=false,
        DateTimeOffset? recordingStart=null,DateTimeOffset? recordingEnd=null,
        bool requireAudioDescription=false,bool preferHearingImpaired=false,bool requireHearingImpaired=false,
        bool preferAudioDescription=false,bool preferEnhancedSpeech=false,bool preserveEmbeddedStream=false)
    {
        var revision = ExpectedRevision(expectedRevision);
        var start = DateTimeOffset.UtcNow;
        string phase = "manifest", outcome = "failed";
        int? httpStatus = null;
        DateTimeOffset? retryAt = null;
        HlsMediaInfo? media = null;
        Manifest manifest;
        var snapshotGate = new object();
        var tracks = new Dictionary<string, HlsTrackAttempt>(StringComparer.Ordinal);
        Action<HlsTrackAttempt>? publishTrack = inProgress is null ? null : PublishProgress;
        TrackCounter videoTrack = new("media", publishTrack);
        TrackCounter? audioTrack = null;
        TrackCounter? captionTrack=null;
        LiveMediaClock? videoClock=null,audioClock=null;
        BroadcastCaptions? captionFeed=null;
        Task? captionWork=null;
        CancellationTokenSource? captionLifetime=null;
        PublishProgress();
        try
        {
            bool subtitleOnly=subtitleLanguage!=null || subtitleName!=null;
            if(subtitleOnly && (playback!=null || preserveRecording || audioLanguage!=null || audioName!=null))
                throw new FormatException(I18n.Diagnostic("A standalone HLS subtitle download requires a separate task.", "b624b9d42c78"));
            manifest = await ResolveManifest(client, Engine.WebUrl(url), maximumHeight, ffmpeg, token, headers, AudioLanguage(audioLanguage), AudioName(audioName),
                playback is not null || subtitleOnly,skipAudioMedia:subtitleOnly,requireAudioDescription:requireAudioDescription,
                preferAudioDescription:preferAudioDescription,preferEnhancedSpeech:preferEnhancedSpeech,
                allowEmbeddedRecording:preserveRecording&&playback==null);
            if(preserveEmbeddedStream&&manifest.Audio!=null)
                throw new FormatException(I18n.Diagnostic("The recording uses separate manifest tracks, please select the track again.", "0d46bf5dd3ac"));
            phase = "selection";
            string? legacyRevision = null;
            ResolvedSubtitle? subtitle=subtitleOnly?await ResolveSubtitle(client,manifest,maximumHeight,subtitleLanguage,subtitleName,headers,token)
                .ConfigureAwait(false):null;
            media = subtitle?.Info ?? (completed is null && observed is null && inProgress is null && revision is null ? null :
                DescribeManifest(manifest, maximumHeight, out legacyRevision));
            if (revision is not null && !string.Equals(media?.Revision, revision, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(legacyRevision, revision, StringComparison.OrdinalIgnoreCase))
                throw new HlsPreviewChangedException();
            if(subtitle!=null)videoTrack=new("subtitle",publishTrack);
            else if (manifest.Audio is not null) { videoTrack = new("video", publishTrack); audioTrack = new("audio", publishTrack); }
            if(preserveRecording)
            {
                videoClock=new(captureOrigin:false);
                if(manifest.Audio!=null)audioClock=new(captureOrigin:false);
            }
            if(!subtitleOnly && manifest.Video.Live && (playback!=null || preserveRecording && captureLiveSubtitles))
            {
                var available=LiveCaptionTracks(manifest);
                captionFeed=playback?.Captions??new(recording:true);
                string[] preference=preferredSubtitles??[];
                int chosen=SelectLiveCaption(available,preference,liveSubtitleLanguage,any:preserveRecording || enableAnyLiveSubtitle,
                    preferHearingImpaired:preferHearingImpaired,requireHearingImpaired:requireHearingImpaired);
                captionFeed.Configure(available.Select(item=>item.View).ToArray(),chosen);
                if(available.Length!=0 && (playback!=null || chosen!=0))
                {
                    videoClock=new(discontinuity:captionFeed.MarkDiscontinuity);
                    captionTrack=preserveRecording?new("subtitle",publishTrack):null;
                    captionLifetime=CancellationTokenSource.CreateLinkedTokenSource(token);
                    captionWork=CaptureLiveCaptions(client,available,captionFeed,videoClock,headers,pacer,captionTrack,captionLifetime.Token);
                }
            }
            phase = "segments";
            videoTrack.Publish();
            audioTrack?.Publish();
            string result;
            if(subtitle==null)result=await SaveResolved();
            else if(subtitle.Info.Live)
            {
                var captured=await SaveLiveSubtitleFile(client,manifest,subtitle,staging,liveDuration,progress,pacer,headers,videoTrack,token)
                    .ConfigureAwait(false);
                result=captured.Name;media=captured.Info;
            }
            else result=await SaveSubtitleFile(client,subtitle,staging,progress,pacer,headers,videoTrack,token).ConfigureAwait(false);
            if(videoClock!=null)
            {
                videoClock.Finish();audioClock?.Finish();
                if(preserveRecording && captionWork!=null)
                    try{await captionWork.WaitAsync(TimeSpan.FromSeconds(8),token).ConfigureAwait(false);}
                    catch(Exception error) when(!token.IsCancellationRequested &&
                        error is TimeoutException or IOException or FormatException or HttpRequestException or OperationCanceledException)
                    {
                        var selection=captionFeed!.Selection;
                        captionFeed.Progress(selection.Generation,"partial",missing:1);
                    }
            }
            await StopCaptionWorker();
            if(preserveRecording && media!=null && videoClock!=null)
            {
                var video=videoClock.Time;
                var audio=audioClock?.Time;
                DateTimeOffset? from=video.ProgrammeStart,until=video.ProgrammeEnd;
                bool reliable=video.ProgrammeTimeReliable;
                if(audio!=null)
                {
                    reliable&=audio.ProgrammeTimeReliable;
                    if(audio.ProgrammeStart>from)from=audio.ProgrammeStart;
                    if(audio.ProgrammeEnd<until)until=audio.ProgrammeEnd;
                }
                reliable&=from.HasValue && until>from;
                // A programme date far outside the recording request is not
                // a verified clock for this programme.
                if(recordingStart is {} begin && from is {} first && Math.Abs((first-begin).TotalHours)>24)reliable=false;
                if(recordingEnd is {} end && until is {} last && last>end.AddMinutes(10))reliable=false;
                media=media with{CapturedFrom=reliable?from:null,CapturedUntil=reliable?until:null,
                    CaptureClock=reliable?"programme-date-time":"elapsed"};
            }
            if(preserveRecording && captureLiveSubtitles && captionFeed!=null && media!=null)
            {
                var status=captionFeed.Status;
                var chosen=status.Tracks.FirstOrDefault(track=>track.Id==status.Selected);
                bool embedded=false;
                string note=status.Selected==0?(status.Tracks.Length==0?"unavailable":requireHearingImpaired?"accessibility-unavailable":
                    "language-unavailable"):status.State;
                if(chosen!=null && videoClock?.Time is {} clock && clock.DurationMs>0)
                {
                    try
                    {
                        long clipEnd=audioClock==null?clock.DurationMs:Math.Min(clock.DurationMs,audioClock.Time.DurationMs);
                        if(captionFeed.RecordingText(clipEnd) is {} text)
                        {
                            phase="mux";PublishProgress();
                            await MediaMuxer.AddLiveCaptions(ffmpeg,staging,text,chosen,captionOutputCheck,token).ConfigureAwait(false);
                            result=Path.ChangeExtension(result,".mkv");
                            embedded=true;note=status.Gaps>0 || status.State is "limit" or "partial" or "unsupported"?
                                "embedded-partial":"embedded";
                        }
                        else if(note=="ready")note="empty";
                    }
                    catch(Exception error) when(error is IOException or FormatException or UnauthorizedAccessException or
                        System.Text.Json.JsonException or InvalidOperationException)
                    {note="mux-unavailable";}
                }
                media=media with
                {
                    RequestedSubtitleLanguage=liveSubtitleLanguage,LiveSubtitleStatus=note,LiveSubtitleGaps=status.Gaps,
                    SubtitleName=embedded?chosen?.Name:null,SubtitleLanguage=embedded?chosen?.Language:null,
                    SubtitleSegments=status.Segments,SubtitleForced=embedded && chosen?.Forced==true,
                    SubtitleHearingImpaired=embedded && chosen?.HearingImpaired==true,
                    SubtitleAlignment=embedded?"media-timestamp":null
                };
            }
            if (media is not null) completed?.Invoke(media with { OutputName = result });
            outcome = "completed";
            return result;
        }
        catch (HlsPreviewChangedException) { outcome = "preview-changed"; throw; }
        catch (ProviderFailureException error)
        {
            httpStatus = error.Failure.HttpStatus;
            retryAt = error.Failure.RetryAt;
            outcome = retryAt is null ? "failed" : "waiting";
            throw;
        }
        catch (HttpRequestException error) { httpStatus = (int?)error.StatusCode; throw; }
        catch (OperationCanceledException)
        {
            outcome = token.IsCancellationRequested ? "cancelled" : "timed-out";
            throw;
        }
        finally
        {
            await StopCaptionWorker();
            observed?.Invoke(new(start, DateTimeOffset.UtcNow, outcome, phase, media?.Revision, media?.Live, media?.Height,
                phase is "manifest" or "selection" ? [] : new[]{videoTrack,audioTrack,captionTrack}.OfType<TrackCounter>()
                    .Select(track=>track.Sample()).ToArray())
            { HttpStatus = httpStatus, RetryAt = retryAt });
        }

        async Task StopCaptionWorker()
        {
            if(captionLifetime==null)return;
            var lifetime=captionLifetime;
            captionLifetime=null;
            try
            {
                await lifetime.CancelAsync().ConfigureAwait(false);
                if(captionWork!=null)await captionWork.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
            finally{lifetime.Dispose();}
        }

        void PublishProgress(HlsTrackAttempt? track = null)
        {
            if (inProgress is null) return;
            lock (snapshotGate)
            {
                if (track is not null) tracks[track.Track] = track;
                inProgress(new(start, DateTimeOffset.UtcNow, phase, media?.Revision, media?.Live, media?.Height, tracks.Values.ToArray()));
            }
        }

        async Task<string> SaveResolved()
        {
            var (baseUri, lines) = manifest.Video;
            if(preserveRecording && !manifest.Video.Live && manifest.Audio?.Live!=true)
                throw new IOException(I18n.Diagnostic("The transmitter address does not provide a running HLS transmission.", "f94d729cf146"));
            playback?.Ready(manifest.Audio is not null);
            if (manifest.Audio is null)
                return await SaveMedia(client, baseUri, lines, staging, progress, token, pacer, segmentRetries, liveDuration, connections, headers,
                    videoTrack,playback:playback?.Video,mediaClock:videoClock,recordingStart:recordingStart,recordingEnd:recordingEnd);

            var (audioUri, audioLines) = manifest.Audio;
            bool live = manifest.Video.Live || manifest.Audio.Live;
            if (live)
            {
                if (liveDuration <= TimeSpan.Zero) throw new IOException(I18n.Diagnostic("Activate HLS Live recording in HTTP settings.", "9e0d79498d2f"));
                return await RecordRenditions();
            }
            if (playback is not null)
                return await PlayPair(null,null,Stopwatch.StartNew());
            return await MediaMuxer.SaveTracks(ffmpeg!, staging, async (videoFile, audioFile, ct) =>
            {
                string name = await SaveMedia(client, baseUri, lines, videoFile, progress, ct, pacer,
                    segmentRetries, default, connections, headers, videoTrack);
                long videoBytes = new FileInfo(videoFile).Length;
                await SaveMedia(client, audioUri, audioLines, audioFile, (bytes, _) => progress(videoBytes + bytes, null),
                    ct, pacer, segmentRetries, default, connections, headers, audioTrack!);
                phase = "mux";
                PublishProgress();
                return Path.GetFileNameWithoutExtension(name) + ".mkv";
            }, token,audioMetadata:MediaMuxer.ForAudio(manifest.Selected?.ChosenAudio));

            async Task<string> PlayPair(ulong? videoStart,ulong? audioStart,Stopwatch elapsed)
            {
                using var pair=CancellationTokenSource.CreateLinkedTokenSource(token);
                async Task Send(Uri link,string[] playlist,Stream destination,TrackCounter track,ulong? sequence)
                {
                    try
                    {
                        await SaveMedia(client,link,playlist,"",(_,_)=>{},pair.Token,pacer,segmentRetries,
                            liveDuration,1,headers,track,sequence,elapsed,destination,ReferenceEquals(track,videoTrack)?videoClock:audioClock);
                    }
                    catch { await pair.CancelAsync(); throw; }
                    finally { await destination.DisposeAsync(); }
                }
                await Task.WhenAll(Send(baseUri,lines,playback!.Video,videoTrack,videoStart),
                    Send(audioUri,audioLines,playback.Audio,audioTrack!,audioStart));
                return "Live";
            }

            async Task<string> RecordRenditions()
            {
                var elapsed = Stopwatch.StartNew();
                var (videoStart, audioStart) = await AlignRenditions();
                if (playback is not null) return await PlayPair(videoStart,audioStart,elapsed);
                async Task<string> RecordTracks(string videoFile,string audioFile,CancellationToken ct)
                {
                    using var recording = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    long videoBytes = 0, audioBytes = 0;
                    object reporting = new();
                    var video = SaveMedia(client, baseUri, lines, videoFile, (bytes, _) =>
                    {
                        lock (reporting) { videoBytes = bytes; progress(videoBytes + audioBytes, null); }
                    }, recording.Token, pacer, segmentRetries, liveDuration, connections, headers, videoTrack, videoStart, elapsed,
                        mediaClock:videoClock,recordingStart:recordingStart,recordingEnd:recordingEnd);
                    var sound = SaveMedia(client, audioUri, audioLines, audioFile, (bytes, _) =>
                    {
                        lock (reporting) { audioBytes = bytes; progress(videoBytes + audioBytes, null); }
                    }, recording.Token, pacer, segmentRetries, liveDuration, connections, headers, audioTrack!, audioStart, elapsed,
                        mediaClock:audioClock,recordingStart:recordingStart,recordingEnd:recordingEnd);
                    try
                    {
                        var completed = await Task.WhenAny(video, sound);
                        await completed;
                        await Task.WhenAll(video, sound);
                    }
                    finally
                    {
                        await recording.CancelAsync();
                        await Task.WhenAll((Task)video, sound).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                    }
                    phase = "mux";
                    PublishProgress();
                    return Path.GetFileNameWithoutExtension(await video) + ".mkv";
                }
                return preserveRecording?
                    await MediaMuxer.SaveRecordingTracks(ffmpeg!,staging,RecordTracks,token,shortest:true,audioMetadata:MediaMuxer.ForAudio(manifest.Selected?.ChosenAudio)):
                    await MediaMuxer.SaveTracks(ffmpeg!,staging,RecordTracks,token,shortest:true,audioMetadata:MediaMuxer.ForAudio(manifest.Selected?.ChosenAudio));

                async Task<(ulong Video, ulong Audio)> AlignRenditions()
                {
                    var videoSource = baseUri;
                    var audioSource = audioUri;
                    using var alignment = CancellationTokenSource.CreateLinkedTokenSource(token);
                    alignment.CancelAfter(liveDuration < TimeSpan.FromSeconds(20) ? liveDuration : TimeSpan.FromSeconds(20));
                    while (true)
                    {
                        var videoMatches = TimedMedia(baseUri,lines);
                        var audioMatches = TimedMedia(audioUri,audioLines);
                        int vi = 0, ai = 0;
                        while (vi < videoMatches.Length && ai < audioMatches.Length)
                        {
                            var v=videoMatches[vi];var a=audioMatches[ai];
                            var videoTime=v.ProgrammeTime!.Value;var audioTime=a.ProgrammeTime!.Value;
                            var difference = videoTime - audioTime;
                            if (Math.Abs(difference.TotalMilliseconds) <= 10)
                            {
                                if(recordingStart is {} begin && (Before(v,begin) || Before(a,begin))){vi++;ai++;continue;}
                                return (v.Sequence,a.Sequence);
                            }
                            if (difference < TimeSpan.Zero) vi++; else ai++;
                        }
                        if (lines.Contains("#EXT-X-ENDLIST") && audioLines.Contains("#EXT-X-ENDLIST")) break;
                        try
                        {
                            await Task.Delay(ReloadDelay(lines), alignment.Token);
                            if (!lines.Contains("#EXT-X-ENDLIST"))
                                (baseUri, lines) = await Playlist(client, videoSource, alignment.Token, headers, refresh: true);
                            if (!audioLines.Contains("#EXT-X-ENDLIST"))
                                (audioUri, audioLines) = await Playlist(client, audioSource, alignment.Token, headers, refresh: true);
                        }
                        catch (OperationCanceledException) when (alignment.IsCancellationRequested && !token.IsCancellationRequested) { break; }
                    }
                    throw new IOException(I18n.Diagnostic("The HLS Live tracks do not have a common segment time, and the provider must synchronize the tracks by program time.", "d26a99e0dfd2"));
                }
            }
        }
    }

    internal static async Task<HlsMediaInfo> InspectBroadcast(HttpClient client,Uri url,int maximumHeight,CancellationToken token)=>
        DescribeManifest(await ResolveManifest(client,url,maximumHeight,null,token,null,null,null,true).ConfigureAwait(false),maximumHeight,out _);

    internal static async Task<HlsMediaInfo> Inspect(HttpClient client, Uri url, int maximumHeight, string? ffmpeg,
        CancellationToken token, DownloadHttpHeaders? headers = null, string? audioLanguage = null, string? audioName = null,
        string? subtitleLanguage=null,string? subtitleName=null)
    {
        bool subtitleOnly=subtitleLanguage!=null || subtitleName!=null;
        if(subtitleOnly && (audioLanguage!=null || audioName!=null))
            throw new FormatException(I18n.Diagnostic("An HLS subtitle download requires a separate task.", "15fbc90959cd"));
        var manifest=await ResolveManifest(client,url,maximumHeight,ffmpeg,token,headers,AudioLanguage(audioLanguage),AudioName(audioName),subtitleOnly,
            skipAudioMedia:subtitleOnly)
            .ConfigureAwait(false);
        return subtitleOnly?(await ResolveSubtitle(client,manifest,maximumHeight,subtitleLanguage,subtitleName,headers,token).ConfigureAwait(false)).Info:
            DescribeManifest(manifest,maximumHeight,out _);
    }

    private static async Task<Manifest> ResolveManifest(HttpClient client, Uri url, int maximumHeight, string? ffmpeg,
        CancellationToken token, DownloadHttpHeaders? headers, string? audioLanguage, string? audioName,bool separatePlayback=false,bool skipAudioMedia=false,
        bool requireAudioDescription=false,bool preferAudioDescription=false,bool preferEnhancedSpeech=false,bool allowEmbeddedRecording=false)
    {
        var (address, lines) = await Playlist(client, url, token, headers);
        bool canMux = separatePlayback || !string.IsNullOrEmpty(ffmpeg) && File.Exists(ffmpeg);
        Uri? audio = null;
        Variant? selected = null;
        string? language = null;
        string? name = null;
        HlsAudioOption? chosenAudio=null;
        bool audioMatched = false;
        HlsAudioOption[] options = [];
        SubtitleRendition[] subtitles=[];
        int height = 0;
        long bandwidth = 0;
        var visited = new HashSet<Uri> {address};
        for (int depth = 0; lines.Any(line => line.StartsWith("#EXT-X-STREAM-INF", StringComparison.Ordinal)); depth++)
        {
            if (depth == 3) throw new IOException(I18n.Diagnostic("HLS refers to too many interlocked playlists.", "0e572552b428"));
            selected = SelectVariant(lines, maximumHeight, allowExternalAudio: canMux, audio is null ? audioLanguage : null,
                audio is null ? audioName : null,audio is null && requireAudioDescription,preferAudioDescription,preferEnhancedSpeech);
            if(selected.Subtitles.Length>0)
                subtitles=selected.Subtitles.Select(item=>ResolveSubtitleDeclaration(address,item)).ToArray();
            if ((!audioMatched || selected.AudioMatched) && selected.Options.Length > 0) options = selected.Options;
            if (selected.AudioMatched) audioMatched = true;
            if (selected.Audio is string audioLink)
            {
                var rendition = Segment(address, audioLink);
                if (audio is not null && audio != rendition)
                    throw new IOException(I18n.Diagnostic("The HLS master lists indicate different sound tracks.", "c8c2af0ed3e1"));
                audio = rendition;
                language = selected.AudioLanguage ?? language;
                name = selected.AudioName ?? name;
                chosenAudio=selected.ChosenAudio??chosenAudio;
            }
            else if (audio is null && (!audioMatched || selected.AudioMatched))
            {
                language = selected.AudioLanguage ?? language;
                name = selected.AudioName ?? name;
                chosenAudio=selected.ChosenAudio??chosenAudio;
            }
            if (selected.Height > 0) height = selected.Height;
            if (selected.Bandwidth > 0) bandwidth = selected.Bandwidth;
            var child = Segment(address, selected.Video);
            if (!visited.Add(child)) throw new IOException(I18n.Diagnostic("The HLS list refers in a circle.", "0236d455919a"));
            (address, lines) = await Playlist(client, child, token, headers);
            if (address != child && !visited.Add(address)) throw new IOException(I18n.Diagnostic("The HLS redirection points in a circle.", "99f16812d363"));
        }
        if (audioName is not null && (!audioMatched || audio is null || !audioName.Equals(name, StringComparison.Ordinal)))
            throw new FormatException(I18n.Diagnostic("The selected separately retrievable HLS audio track is not available in the playlist.", "3d059787dfb5"));
        bool embeddedCheck=allowEmbeddedRecording&&audio==null&&options.Length==0&&audioName==null&&
            (audioLanguage!=null&&!audioMatched||requireAudioDescription&&chosenAudio?.AudioDescription!=true);
        if (!embeddedCheck&&audioLanguage is not null && (!audioMatched || !AudioMatches(language, audioLanguage)))
            throw new FormatException($"{I18n.Diagnostic("The selected HLS sound language", "febe67d4667d")} {audioLanguage} {I18n.Diagnostic("is not available in the playlist.", "f9de30889f4c")}");
        if(!embeddedCheck&&requireAudioDescription && chosenAudio?.AudioDescription!=true)
            throw new FormatException(I18n.Diagnostic("The selected HLS version does not report audio with audio description.", "ba636d56bba0"));
        if (selected is not null) selected = selected with
        { AudioLanguage = language, AudioName = name, Height = height, Bandwidth = bandwidth, Options = options,ChosenAudio=chosenAudio };
        var video = new MediaPlaylist(address, lines);
        if (audio is null || skipAudioMedia) return new(video, null, selected, audioLanguage, audioName)
            {Subtitles=subtitles,EmbeddedAudioVerificationRequired=embeddedCheck};
        var (audioUri, audioLines) = await Playlist(client, audio, token, headers);
        if (audioLines.Any(line => line.StartsWith("#EXT-X-STREAM-INF", StringComparison.Ordinal)))
            throw new IOException(I18n.Diagnostic("The separate HLS audio track requires a media list.", "2845838ccadb"));
        return new(video, new(audioUri, audioLines), selected, audioLanguage, audioName){Subtitles=subtitles};
    }

    private static HlsMediaInfo DescribeManifest(Manifest manifest, int maximumHeight, out string legacyRevision)
    {
        var video = manifest.Video;
        var (items, fragmented) = ReadMedia(video.Uri, video.Lines, allowEmpty: video.Live);
        var audio = manifest.Audio;
        var (audioItems, audioFragmented) = audio is null ? (Array.Empty<MediaSegment>(), false) :
            ReadMedia(audio.Uri, audio.Lines, allowEmpty: audio.Live);
        bool live = video.Live || audio?.Live == true;
        string extension = audio is not null ? ".mkv" : fragmented ? ".mp4" : ".ts";
        int? height = manifest.Selected is { Height: > 0 } choice ? choice.Height : null;
        legacyRevision = PlaylistRevision(manifest, maximumHeight, live, items, audioItems);
        // Old job revisions already include explicit track names. New previews also bind the automatically selected name.
        string revision = manifest.AudioName is null && manifest.Selected?.AudioName is { } automaticName
            ? HashChoice(legacyRevision, "audio-rendition", automaticName) : legacyRevision;
        return new(MediaName(video.Uri, extension), live, height,
            manifest.Selected is { Bandwidth: > 0 } selected ? selected.Bandwidth : null, manifest.Selected?.AudioLanguage,
            audio is not null, items.Length - (fragmented ? 1 : 0), audio is null ? null : audioItems.Length - (audioFragmented ? 1 : 0),
            live ? null : MediaDuration(video.Lines, items.Length - (fragmented ? 1 : 0)),
            items.Concat(audioItems).Any(item => item.Key is not null),
            maximumHeight > 0 && height > maximumHeight)
        {
            AudioOptions = manifest.Selected?.Options ?? [], RequestedAudioLanguage = manifest.AudioLanguage,
            SubtitleOptions=manifest.Subtitles.Select(item=>item.Option).ToArray(),
            AudioName = manifest.Selected?.AudioName, RequestedAudioName = manifest.AudioName,
            AudioDescription=manifest.Selected?.ChosenAudio?.AudioDescription==true,
            EmbeddedAudioVerificationRequired=manifest.EmbeddedAudioVerificationRequired,
            AudioEnhancedSpeech=manifest.Selected?.ChosenAudio?.EnhancedSpeech==true,
            VideoRevision=live?null:HashChoice(JsonSerializer.Serialize(new{
                Address=video.Uri.AbsoluteUri,Segments=items.Select(segment=>new{Address=segment.Address.AbsoluteUri,
                    segment.Sequence,segment.Range,Key=segment.Key?.Address.AbsoluteUri,Iv=segment.Key?.Iv}).ToArray()
            },Storage.Json)),
            Revision = revision
        };
    }

    private static string PlaylistRevision(Manifest manifest, int maximumHeight, bool live, MediaSegment[] video, MediaSegment[] audio)
    {
        var selected = manifest.Selected;
        var choices = new
        {
            videoAddress = manifest.Video.Uri.AbsoluteUri, audioAddress = manifest.Audio?.Uri.AbsoluteUri, live, maximumHeight,
            height = selected?.Height, bandwidth = selected?.Bandwidth, selectedAudio = selected?.AudioLanguage, requested = manifest.AudioLanguage,
            video = live ? null : CanonicalSegments(video), audio = live ? null : CanonicalSegments(audio)
        };
        string fingerprint = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(choices, Storage.Json)));
        return manifest.AudioName is { } name ? HashChoice(fingerprint, name) : fingerprint;

        static object[] CanonicalSegments(MediaSegment[] segments) => segments.Select(segment => (object)new
        {
            address = segment.Address.AbsoluteUri, segment.Sequence, segment.Range, key = segment.Key?.Address.AbsoluteUri, iv = segment.Key?.Iv
        }).ToArray();
    }

    internal static string? ExpectedRevision(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (value.Length != 64 || !value.All(Uri.IsHexDigit)) throw new FormatException(I18n.Diagnostic("Provide the SHA-256 version of the HLS preview.", "1de8f8d8aaa6"));
        return value.ToLowerInvariant();
    }

    private static TimeSpan? MediaDuration(string[] lines, int segmentCount)
    {
        const string tag = "#EXTINF:";
        double total = 0;
        int entries = 0;
        foreach (var line in lines.Where(line => line.StartsWith(tag, StringComparison.Ordinal)))
        {
            var value = line.AsSpan(tag.Length);
            int comma = value.IndexOf(',');
            if (!double.TryParse(comma < 0 ? value : value[..comma], NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out double seconds) || !double.IsFinite(seconds) || seconds < 0) return null;
            total += seconds;
            entries++;
            if (total > TimeSpan.FromDays(365).TotalSeconds) return null;
        }
        return entries == segmentCount && total > 0 ? TimeSpan.FromSeconds(total) : null;
    }

    private static string MediaName(Uri uri, string extension) =>
        Engine.SanitizeFileName(Path.GetFileNameWithoutExtension(uri.AbsolutePath)) + extension;

    private static async Task<string> SaveMedia(HttpClient client, Uri baseUri, string[] lines, string staging,
        Action<long, long?> progress, CancellationToken token, DownloadPacer? pacer, int segmentRetries, TimeSpan liveDuration,
        int connections, DownloadHttpHeaders? headers, TrackCounter counter, ulong? firstSequence = null, Stopwatch? recordingClock = null,
        Stream? playback=null,LiveMediaClock? mediaClock=null,DateTimeOffset? recordingStart=null,DateTimeOffset? recordingEnd=null)
    {
        bool live = !lines.Contains("#EXT-X-ENDLIST");
        if (live && liveDuration <= TimeSpan.Zero)
            throw new IOException(I18n.Diagnostic("Activate the HLS Live recording and select a recording duration in HTTP settings.", "8ec3aa8ce65f"));
        var playlistUri = baseUri;
        var (items, fragmented) = ReadMedia(baseUri, lines, allowEmpty: live);
        MediaSegment? initialMap = null;
        var elapsed = recordingClock ?? Stopwatch.StartNew();
        ulong? last = null;
        // Only release complete segments. A retry must never duplicate bytes in the decoder.
        await using Stream output = playback is null
            ? new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.Asynchronous)
            : new MemoryStream();
        if(playback is not null && live && firstSequence==null && items.Length>(fragmented?3:2))
            firstSequence=items[^2].Sequence;
        byte[] buffer = new byte[65536];
        byte[]? captionSample=null;
        int captionSampleLength=0;
        KeyInfo? activeKey = null;
        byte[]? keyBytes = null;
        try
        {
            if (live || firstSequence is not null) await RecordLive();
            else if (connections > 1 && items.All(item => item.Key is null))
            {
                if (fragmented) await WriteSegment(items[0], token, initialization: true);
                await WriteParallel(items.Skip(fragmented ? 1 : 0));
            }
            else
                for (int index = 0; index < items.Length; index++)
                    await WriteSegment(items[index], token, initialization: fragmented && index == 0);
        }
        finally { if (keyBytes is not null) CryptographicOperations.ZeroMemory(keyBytes); }
        await output.FlushAsync(token);
        counter.Boundary ??= "end-list";
        counter.Publish();
        return MediaName(baseUri, fragmented ? ".mp4" : ".ts");

        async Task RecordLive()
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
            var available = liveDuration - elapsed.Elapsed;
            limit.CancelAfter(available > TimeSpan.Zero ? available : TimeSpan.Zero);
            long completeBytes = 0;
            try
            {
                while (elapsed.Elapsed < liveDuration)
                {
                    var eligible=items.Skip(fragmented?1:0).Where(item=>!(item.Sequence<firstSequence) &&
                        !(firstSequence==null && recordingStart is {} begin && Before(item,begin)) &&
                        !(recordingEnd is {} end && item.ProgrammeTime>=end)).ToArray();
                    if (eligible.Length>0 && last is null && fragmented && initialMap is null)
                    {
                        initialMap = items[0];
                        await WriteSegment(initialMap, limit.Token, initialization: true);
                    }
                    foreach (var item in eligible)
                    {
                        if (last is ulong observed)
                        {
                            if (item.Sequence <= observed) continue;
                            if (item.Sequence != observed + 1) throw new IOException(I18n.Diagnostic("The HLS Live Playlist has skipped segments.", "6576b856e87e"));
                        }
                        await WriteSegment(item, limit.Token);
                        last = item.Sequence;
                        completeBytes = playback is null ? output.Position : counter.Bytes;
                    }
                    if (lines.Contains("#EXT-X-ENDLIST")) { counter.Boundary = "end-list"; break; }
                    await Task.Delay(ReloadDelay(lines), limit.Token);
                    counter.RefreshRequests++;
                    (baseUri, lines) = await Playlist(client, playlistUri, limit.Token, headers, refresh: true);
                    var (next, nextFragmented) = ReadMedia(baseUri, lines, allowEmpty: true);
                    // Some providers briefly publish empty playlists, including the final snapshot.
                    if (next.Length <= (nextFragmented ? 1 : 0)) { items = []; continue; }
                    if (last is not null && (nextFragmented != fragmented || fragmented && !SameMap(initialMap!, next[0])))
                        throw new IOException(I18n.Diagnostic("HLS initialization changed during admission.", "c47b81d99b4b"));
                    (items, fragmented) = (next, nextFragmented);
                }
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested && limit.IsCancellationRequested)
            {
                RollBack(completeBytes);
                if (completeBytes == 0) { counter.Initialization = 0; counter.Bytes = 0; }
            }
            counter.Boundary ??= "recording-limit";
            if (last is null)
            {
                RollBack(0);
                counter.Initialization = 0;
                counter.Bytes = 0;
                counter.Publish();
                throw new IOException(I18n.Diagnostic("The HLS recording did not deliver any media segments within the selected duration.", "2c06141c3f1c"));
            }
        }

        async Task WriteSegment(MediaSegment item, CancellationToken cancellation, bool initialization = false)
        {
            bool sample=mediaClock?.NeedsSample(item,initialization)==true;
            if(sample)captionSample??=new byte[2*1024*1024];
            if (!ReferenceEquals(item.Key, activeKey))
            {
                if (keyBytes is not null) CryptographicOperations.ZeroMemory(keyBytes);
                keyBytes = null;
                activeKey = null;
                if (item.Key is { } key)
                {
                    keyBytes = await ReadKey(client, key.Address, cancellation, headers);
                    activeKey = key;
                }
            }
            long offset = output.Position;
            for (int attempt = 0; ; attempt++)
            {
                captionSampleLength=0;
                try { await ReadSegment(item, keyBytes, buffer, WriteOutput, cancellation); break; }
                catch (SegmentInterrupted) when (attempt < segmentRetries && !cancellation.IsCancellationRequested)
                {
                    RollBack(offset);
                    counter.Retries++;
                    await Task.Delay(RetryDelay(attempt), cancellation);
                }
                catch { RollBack(offset); throw; }
            }
            if(playback is null)
            {
                try{progress(checked(counter.Bytes+output.Position-offset),null);}
                catch{RollBack(offset);throw;}
            }
            Accepted(item, offset, initialization);
            if(playback is not null)
            {
                var bytes=((MemoryStream)output).GetBuffer();
                await playback.WriteAsync(bytes.AsMemory(0,checked((int)output.Position)),cancellation);
                output.SetLength(0);
                output.Position=0;
            }
            mediaClock?.Accepted(item,initialization,sample && captionSample!=null?captionSample.AsSpan(0,captionSampleLength):default);
            captionSample=null;captionSampleLength=0;
            if(playback is not null)progress(counter.Bytes, null);
        }

        async Task WriteParallel(IEnumerable<MediaSegment> segments)
        {
            foreach (var batch in segments.Chunk(Math.Clamp(connections, 1, 8)))
            {
                using var batchLifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
                ProviderFailureException? cooldown = null;
                var pending = batch.Select(item =>
                {
                    var channel = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(2)
                    {
                        SingleWriter = true,
                        SingleReader = true
                    });
                    return (Item: item, channel.Reader, Producer: FillBatchSegment(item, channel.Writer));
                }).ToArray();
                try
                {
                    foreach (var (item, reader, producer) in pending)
                    {
                        long offset = output.Position;
                        try
                        {
                            await foreach (var chunk in reader.ReadAllAsync(batchLifetime.Token))
                                await WriteOutput(chunk, batchLifetime.Token);
                            await producer;
                        }
                        catch { RollBack(offset); throw; }
                        Accepted(item, offset, initialization: false);
                        progress(output.Position, null);
                    }
                }
                catch (Exception error) when (!token.IsCancellationRequested && Volatile.Read(ref cooldown) is not null &&
                    error is OperationCanceledException or IOException)
                {
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(Volatile.Read(ref cooldown)!);
                    throw;
                }
                finally
                {
                    await batchLifetime.CancelAsync();
                    // Observe all producers before the client's transport can be released.
                    await Task.WhenAll(pending.Select(entry => entry.Producer))
                        .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                }

                async Task FillBatchSegment(MediaSegment item, ChannelWriter<byte[]> writer)
                {
                    try { await Fill(item, writer, batchLifetime.Token); }
                    catch (ProviderFailureException error) when (error.Failure.RetryAt is not null)
                    {
                        Interlocked.CompareExchange(ref cooldown, error, null);
                        await batchLifetime.CancelAsync();
                        throw;
                    }
                }
            }
        }

        async Task Fill(MediaSegment item, ChannelWriter<byte[]> writer, CancellationToken cancellation)
        {
            try
            {
                bool emitted = false;
                var scratch = new byte[65536];
                for (int attempt = 0; ; attempt++)
                {
                    try { await ReadSegment(item, null, scratch, SendChunk, cancellation); break; }
                    catch (SegmentInterrupted) when (!emitted && attempt < segmentRetries && !cancellation.IsCancellationRequested)
                    { Interlocked.Increment(ref counter.Retries); await Task.Delay(RetryDelay(attempt), cancellation); }
                }
                async ValueTask SendChunk(ReadOnlyMemory<byte> chunk, CancellationToken ct)
                {
                    await writer.WriteAsync(chunk.ToArray(), ct);
                    emitted = true;
                }
            }
            finally { writer.TryComplete(); }
        }

        void RollBack(long offset)
        {
            if (output.Length <= offset) return;
            counter.RolledBack += output.Length - offset;
            output.SetLength(offset);
            output.Position = offset;
            counter.Publish();
        }

        void Accepted(MediaSegment item, long offset, bool initialization)
        {
            counter.Bytes += output.Position - offset;
            if (initialization) counter.Initialization++;
            else { counter.Completed++; counter.LastSequence = item.Sequence; }
            counter.Publish();
        }

        async ValueTask WriteOutput(ReadOnlyMemory<byte> chunk, CancellationToken cancellation)
        {
            if(captionSample!=null && captionSampleLength<captionSample.Length)
            {
                int copy=Math.Min(chunk.Length,captionSample.Length-captionSampleLength);
                chunk.Span[..copy].CopyTo(captionSample.AsSpan(captionSampleLength,copy));
                captionSampleLength+=copy;
            }
            if(playback is not null && output.Length+chunk.Length>64*1024*1024)
                throw new IOException(I18n.Diagnostic("A video segment is too large for live preview.", "be99d6ba1c76"));
            if (pacer is not null) await pacer.Pace(chunk.Length, cancellation);
            await output.WriteAsync(chunk, cancellation);
        }

        async Task ReadSegment(MediaSegment item, byte[]? key, byte[] scratch,
            Func<ReadOnlyMemory<byte>, CancellationToken, ValueTask> write, CancellationToken cancellation)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            timeout.CancelAfter(TimeSpan.FromMinutes(2));
            using var response = await GetSegment(client, item, timeout.Token, headers);
            if (ProviderFailureException.HasCooldown(response))
                throw new ProviderFailureException(ProviderFailureException.Http(response, accountApi: false));
            if ((int)response.StatusCode is 408 or 500 or 502 or 503 or 504)
                throw new SegmentInterrupted($"{I18n.Diagnostic("The HLS segment server reports HTTP", "635c2c2fb064")} {(int)response.StatusCode}.");
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentType?.MediaType is "text/html" or "application/xhtml+xml" ||
                response.Content.Headers.ContentEncoding.Count > 0)
                throw new IOException(I18n.Diagnostic("An HLS segment provides an unsupported representation.", "e7d601af7f21"));
            if (item.Range is { } range)
            {
                var contentRange = response.Content.Headers.ContentRange;
                if (response.StatusCode != HttpStatusCode.PartialContent || contentRange?.Unit != "bytes" ||
                    contentRange.From != range.Start || contentRange.To != range.End ||
                    response.Content.Headers.ContentLength is long length && length != range.Length)
                    throw new IOException(I18n.Diagnostic("The server did not confirm the HLS byte range.", "111b45ef8631"));
            }
            else if (response.StatusCode == HttpStatusCode.PartialContent)
                throw new IOException(I18n.Diagnostic("The server has only partially delivered a complete HLS segment.", "b499c1df28b4"));
            await using var raw = await response.Content.ReadAsStreamAsync(timeout.Token);
            var declared = item.Range?.Length ?? response.Content.Headers.ContentLength;
            if (declared == 0) throw new SegmentInterrupted(I18n.Diagnostic("The HLS server provided an empty segment.", "638ba537d198"));
            var bounded = declared is long size ? new RangeStream(raw, size) : null;
            var content = bounded is null ? raw : bounded;
            if (key is null) await Copy(content);
            else
            {
                byte[] iv = item.Key!.Iv ?? new byte[16];
                if (item.Key.Iv is null) BinaryPrimitives.WriteUInt64BigEndian(iv.AsSpan(8), item.Sequence);
                using var aes = Aes.Create();
                using var decryptor = aes.CreateDecryptor(key, iv);
                await using var decrypted = new CryptoStream(content, decryptor, CryptoStreamMode.Read, leaveOpen: true);
                try { await Copy(decrypted); }
                catch (CryptographicException error) { throw new IOException(I18n.Diagnostic("An HLS segment could not be read with the specified key.", "996ee06b37a6"), error); }
            }
            if (bounded is not null)
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(45));
                if (bounded.Remaining > 0 || await raw.ReadAsync(scratch.AsMemory(0, 1), timeout.Token) != 0)
                    throw new SegmentInterrupted(I18n.Diagnostic("The HLS segment does not match the announced length.", "759f7115cb19"));
            }
            async Task Copy(Stream input)
            {
                while (true)
                {
                    timeout.CancelAfter(TimeSpan.FromSeconds(45));
                    int read;
                    try { read = await input.ReadAsync(scratch.AsMemory(0, pacer?.ReadSize(scratch.Length) ?? scratch.Length), timeout.Token); }
                    catch (Exception error) when (!cancellation.IsCancellationRequested && error is IOException or HttpRequestException or OperationCanceledException)
                    { throw new SegmentInterrupted(I18n.Diagnostic("The transmission of an HLS segment was interrupted.", "ae9944518774"), error); }
                    timeout.CancelAfter(Timeout.InfiniteTimeSpan);
                    if (read == 0) break;
                    await write(scratch.AsMemory(0, read), cancellation);
                }
            }
        }
    }

    private static TimeSpan ReloadDelay(string[] lines)
    {
        const string tag = "#EXT-X-TARGETDURATION:";
        var target = lines.FirstOrDefault(line => line.StartsWith(tag, StringComparison.Ordinal));
        return TimeSpan.FromSeconds(target is not null && int.TryParse(target.AsSpan(tag.Length), out int seconds)
            ? Math.Clamp(seconds / 2.0, 0.5, 30) : 3);
    }

    private static (DateTimeOffset Time, ulong Sequence)[] LiveDates(Uri uri, string[] lines)
    {
        return TimedMedia(uri,lines).Select(item=>(Time:item.ProgrammeTime!.Value,item.Sequence)).ToArray();
    }
    private static MediaSegment[] TimedMedia(Uri uri,string[] lines)
    {
        var (media,fragmented)=ReadMedia(uri,lines,allowEmpty:true);
        return media.Skip(fragmented?1:0).Where(item=>item.ProgrammeTime.HasValue)
            .OrderBy(item=>item.ProgrammeTime).ToArray();
    }
    private static bool Before(MediaSegment item,DateTimeOffset start)=>item.ProgrammeTime is {} time &&
        (item.DurationSeconds is double duration?(start-time).TotalSeconds>=duration:time<start);

    private static bool SameMap(MediaSegment first, MediaSegment second) => first.Address == second.Address &&
        first.Range == second.Range &&
        first.Key?.Address == second.Key?.Address &&
        (first.Key?.Iv).AsSpan().SequenceEqual(second.Key?.Iv);

    private static (MediaSegment[] Items, bool Fragmented) ReadMedia(Uri uri, string[] lines, bool allowEmpty)
    {
        if (lines.Any(line => line == "#EXT-X-DISCONTINUITY" || line == "#EXT-X-GAP" ||
            line.StartsWith("#EXT-X-SKIP:", StringComparison.Ordinal)))
            throw new IOException(I18n.Diagnostic("This HLS segment structure requires further processing.", "d65d8ff09184"));
        return ReadSegments(uri, lines, allowEmpty);
    }

    private static async Task<HttpResponseMessage> GetSegment(HttpClient client, MediaSegment item, CancellationToken token,
        DownloadHttpHeaders? headers)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, item.Address);
        headers?.Apply(request);
        request.Headers.AcceptEncoding.ParseAdd("identity");
        if (item.Range is { } range) request.Headers.Range = new RangeHeaderValue(range.Start, range.End);
        try { return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token); }
        catch (Exception error) when (error is HttpRequestException or IOException)
        {
            throw new SegmentInterrupted(I18n.Diagnostic("The HLS segment server could not be reached.", "cb7012d1f167"), error);
        }
    }

    private static TimeSpan RetryDelay(int attempt) => TimeSpan.FromMilliseconds(Math.Min(3000, (attempt + 1) * 400));

    private static (MediaSegment[] Items, bool Fragmented) ReadSegments(Uri root, string[] lines, bool allowEmpty)
    {
        const string sequenceTag = "#EXT-X-MEDIA-SEQUENCE:";
        const string keyTag = "#EXT-X-KEY:";
        const string mapTag = "#EXT-X-MAP:";
        const string rangeTag = "#EXT-X-BYTERANGE:";
        ulong sequence = 0;
        bool seenSequence = false,seenDiscontinuitySequence=false;
        ulong discontinuity=0;
        KeyInfo? key = null;
        MediaSegment? map = null;
        string? pendingRange = null;
        double? duration=null;
        DateTimeOffset? programmeTime=null;
        List<MediaSegment> segments = [];
        foreach (var line in lines)
        {
            if (line.StartsWith(sequenceTag, StringComparison.Ordinal))
            {
                if (seenSequence || segments.Count != 0 || !ulong.TryParse(line.AsSpan(sequenceTag.Length),
                    System.Globalization.NumberStyles.None, null, out sequence))
                    throw new IOException(I18n.Diagnostic("Invalid HLS media sequence.", "87d519d5e461"));
                seenSequence = true;
            }
            else if(line.StartsWith("#EXT-X-DISCONTINUITY-SEQUENCE:",StringComparison.Ordinal))
            {
                if(seenDiscontinuitySequence || segments.Count!=0 || discontinuity!=0 ||
                    !ulong.TryParse(line.AsSpan("#EXT-X-DISCONTINUITY-SEQUENCE:".Length),NumberStyles.None,CultureInfo.InvariantCulture,out discontinuity))
                    throw new IOException(I18n.Diagnostic("Invalid HLS time base sequence.", "d83b148d55e2"));
                seenDiscontinuitySequence=true;
            }
            else if(line=="#EXT-X-DISCONTINUITY")
            {
                if(discontinuity==ulong.MaxValue)throw new IOException(I18n.Diagnostic("Invalid HLS time base sequence.", "d83b148d55e2"));
                discontinuity++;
            }
            else if (line.StartsWith(keyTag, StringComparison.Ordinal))
                key = ReadKeyTag(root, Attributes(line[keyTag.Length..]));
            else if(line.StartsWith("#EXTINF:",StringComparison.Ordinal))
            {
                string raw=line[8..].Split(',',2)[0];
                duration=double.TryParse(raw,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out double seconds) &&
                    seconds is >0 and <=86400?seconds:null;
            }
            else if(line.StartsWith("#EXT-X-PROGRAM-DATE-TIME:",StringComparison.Ordinal))
            {
                programmeTime=DateTimeOffset.TryParse(line.AsSpan("#EXT-X-PROGRAM-DATE-TIME:".Length),CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal|DateTimeStyles.AdjustToUniversal,out var date)?date:null;
            }
            else if (line.StartsWith(rangeTag, StringComparison.Ordinal))
            {
                if (pendingRange is not null) throw new IOException(I18n.Diagnostic("Double HLS byte ranges in front of a segment.", "0331614dbd3e"));
                pendingRange = line[rangeTag.Length..];
            }
            else if (line.StartsWith(mapTag, StringComparison.Ordinal))
            {
                var attributes = Attributes(line[mapTag.Length..]);
                if (key is { Iv: null }) throw new IOException(I18n.Diagnostic("An encrypted HLS initialization requires an explicit IV.", "e35e884324aa"));
                if (attributes.GetValueOrDefault("URI") is not { Length: > 0 } location)
                    throw new IOException(I18n.Diagnostic("HLS initialization does not have a URI.", "6dbf4d714b62"));
                var descriptor = new MediaSegment(Segment(root, location), key, 0,
                    attributes.GetValueOrDefault("BYTERANGE") is { } range ? ParseRange(range, 0) : null);
                if (map is null && segments.Count > 0 || map is not null && !SameMap(map, descriptor))
                    throw new IOException(I18n.Diagnostic("HLS initialization with changing segments is not supported.", "338943e47905"));
                map = descriptor;
            }
            else if (!line.StartsWith('#'))
            {
                if (segments.Count >= 15000 || sequence > ulong.MaxValue - (ulong)segments.Count)
                    throw new IOException(I18n.Diagnostic("Invalid number of HLS segments.", "9b9239764c72"));
                var address = Segment(root, line);
                var previous = segments.LastOrDefault();
                var range = pendingRange is null ? null :
                    ParseRange(pendingRange, previous?.Address == address && previous.Range is { End: < long.MaxValue } last ? last.End + 1 : null);
                segments.Add(new(address, key, sequence + (ulong)segments.Count, range,duration,programmeTime,discontinuity));
                if(programmeTime is {} stamp && duration is double seconds)
                {
                    try{programmeTime=stamp.AddSeconds(seconds);}
                    catch(ArgumentOutOfRangeException){programmeTime=null;}
                }
                else programmeTime=null;
                duration=null;
                pendingRange = null;
            }
        }
        if ((!allowEmpty && segments.Count == 0) || pendingRange is not null)
            throw new IOException(I18n.Diagnostic("Invalid number of HLS segments or missing segment address.", "c682626f4239"));
        return (map is null ? [.. segments] : [map, .. segments], map is not null);
    }

    private static SegmentRange ParseRange(string text, long? implicitStart)
    {
        var values = text.Split('@', 2);
        var style = System.Globalization.NumberStyles.None;
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        if (!long.TryParse(values[0], style, culture, out long length) || length < 1)
            throw new IOException(I18n.Diagnostic("The length of the HLS byte range is invalid.", "b5eaf31ab67a"));
        long? start = values.Length == 1 ? implicitStart : long.TryParse(values[1], style, culture, out var offset) ? offset : null;
        if (start is not long first || first > long.MaxValue - (length - 1))
            throw new IOException(I18n.Diagnostic("The start of the HLS byte range is missing or invalid.", "5e46d86bbfd1"));
        return new(first, length);
    }

    private sealed class RangeStream(Stream source, long bytes) : Stream
    {
        internal long Remaining { get; private set; } = bytes;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count)
        {
            int read = source.Read(buffer, offset, (int)Math.Min(count, Remaining));
            Remaining -= read;
            return read;
        }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            int count = (int)Math.Min(buffer.Length, Remaining);
            if (count == 0) return 0;
            int read = await source.ReadAsync(buffer[..count], token);
            Remaining -= read;
            return read;
        }
    }

    private static KeyInfo? ReadKeyTag(Uri root, Dictionary<string, string> attributes)
    {
        var method = attributes.GetValueOrDefault("METHOD");
        if (method == "NONE") return null;
        if (method != "AES-128" || attributes.GetValueOrDefault("KEYFORMAT") is not (null or "identity") ||
            attributes.GetValueOrDefault("KEYFORMATVERSIONS") is not (null or "1") ||
            attributes.GetValueOrDefault("URI") is not { Length: > 0 } location)
            throw new IOException(I18n.Diagnostic("Only HLS keys in AES-128 identity format are supported.", "af797ee5c0cc"));
        var address = Segment(root, location);
        if (root.Scheme == "https" && address.Scheme != "https")
            throw new IOException(I18n.Diagnostic("An HTTPS playlist must not retrieve the HLS key via HTTP.", "0ce645d1c288"));
        if (attributes.GetValueOrDefault("IV") is not { } raw) return new(address, null);
        if (raw.Length is < 3 or > 34 || !raw.StartsWith("0x", StringComparison.OrdinalIgnoreCase) || !raw.AsSpan(2).ToString().All(Uri.IsHexDigit))
            throw new IOException(I18n.Diagnostic("Invalid HLS initialization vector.", "3fe482f8413e"));
        return new(address, Convert.FromHexString(raw[2..].PadLeft(32, '0')));
    }

    private static Dictionary<string, string> Attributes(string text)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        int consumed = 0;
        foreach (Match match in Regex.Matches(text, "(?:^|,)([A-Z0-9-]+)=(?:\"([^\"]*)\"|([^,]+))"))
        {
            if (match.Index != consumed || !values.TryAdd(match.Groups[1].Value, match.Groups[2].Success ?
                match.Groups[2].Value : match.Groups[3].Value))
                throw new IOException(I18n.Diagnostic("Invalid HLS attributes.", "8701eceac0be"));
            consumed += match.Length;
        }
        if (consumed != text.Length) throw new IOException(I18n.Diagnostic("Invalid HLS attributes.", "8701eceac0be"));
        return values;
    }

    private static async Task<byte[]> ReadKey(HttpClient client, Uri address, CancellationToken token, DownloadHttpHeaders? headers)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        headers?.Apply(request);
        request.Options.Set(Transport.NoRedirect, true);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
        if (ProviderFailureException.HasCooldown(response))
            throw new ProviderFailureException(ProviderFailureException.Http(response, accountApi: false));
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(limit.Token);
        var bytes = await Torrent.ReadBounded(stream, 16, limit.Token);
        if (bytes.Length == 16) return bytes;
        CryptographicOperations.ZeroMemory(bytes);
        throw new IOException(I18n.Diagnostic("An AES-128-HLS key must contain exactly 16 bytes.", "61314dc61dcf"));
    }

    private static async Task<(Uri Uri, string[] Lines)> Playlist(HttpClient client, Uri uri, CancellationToken token,
        DownloadHttpHeaders? headers, bool refresh = false)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        headers?.Apply(request);
        if (refresh) request.Headers.CacheControl = new() { NoCache = true };
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        if (ProviderFailureException.HasCooldown(response))
            throw new ProviderFailureException(ProviderFailureException.Http(response, accountApi: false));
        response.EnsureSuccessStatusCode();
        await using var content = await response.Content.ReadAsStreamAsync(timeout.Token);
        var bytes = await Torrent.ReadBounded(content, 2 * 1024 * 1024, timeout.Token);
        var lines = Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF')
            .Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (lines.FirstOrDefault() != "#EXTM3U") throw new IOException(I18n.Diagnostic("The link does not provide a valid HLS playlist.", "0f34e04e39f7"));
        if (!PlaylistReader.IsHls(lines)) throw new IOException(I18n.Diagnostic("No HLS tracks detected. Open M3U files via the channel list preview.", "ccd9e1f39cb0"));
        return (response.RequestMessage?.RequestUri ?? uri, lines);
    }

    private static Uri Segment(Uri root, string location) => Engine.WebUrl(new Uri(root, location).AbsoluteUri);

    internal static string ChooseVariant(string[] lines, int maximumHeight) => SelectVariant(lines, maximumHeight, false).Video;

    internal static string Key(string link, string? language, string? name = null,string? subtitleLanguage=null,string? subtitleName=null) =>
        subtitleLanguage!=null || subtitleName!=null?$"hls-subtitle:{HashChoice(link,subtitleLanguage??"",subtitleName??"")}":name is not null
        ? $"hls-name:{HashChoice(link, language ?? "", name)}" : language is null ? link : $"hls:{language}:{link}";

    private static string HashChoice(params string[] values) => Convert.ToHexStringLower(
        SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(values, Storage.Json)));

    internal static string? AudioName(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        string value = input;
        if (value.Length > 120 || value.Any(char.IsControl)) throw new FormatException(I18n.Diagnostic("Provide a valid name of the HLS audio track.", "7763a9529737"));
        return value;
    }

    internal static string? AudioLanguage(string? input)
    {
        string? language = input?.Trim();
        if (string.IsNullOrEmpty(language) || language.Equals("auto", StringComparison.OrdinalIgnoreCase)) return null;
        if (!ValidAudioLanguage(language)) throw new FormatException(I18n.Diagnostic("Specify an HLS sound language such as de, en or en-US.", "07477391c789"));
        return language.ToLowerInvariant();
    }

    private static bool ValidAudioLanguage(string value) => value.Length is >= 1 and <= 35 &&
        value.Split('-').All(part => part.Length > 0 && part.All(char.IsAsciiLetterOrDigit));

    private static bool AudioMatches(string? actual, string preferred) => actual is not null &&
        (actual.Equals(preferred, StringComparison.OrdinalIgnoreCase) ||
         !preferred.Contains('-') && actual.StartsWith(preferred + "-", StringComparison.OrdinalIgnoreCase));

    private static Variant SelectVariant(string[] lines, int maximumHeight, bool allowExternalAudio, string? language = null, string? name = null,
        bool requireAudioDescription=false,bool preferAudioDescription=false,bool preferEnhancedSpeech=false)
    {
        const string mediaTag = "#EXT-X-MEDIA:";
        const string streamTag = "#EXT-X-STREAM-INF:";
        var audio = lines.Where(line => line.StartsWith(mediaTag, StringComparison.OrdinalIgnoreCase) &&
            Regex.IsMatch(line, @"(?:^|[:,])TYPE=AUDIO(?:,|$)", RegexOptions.IgnoreCase))
            .Select(line => Attributes(line[mediaTag.Length..]))
            .Where(fields => fields.GetValueOrDefault("TYPE") == "AUDIO" && fields.ContainsKey("GROUP-ID"))
            .GroupBy(fields => fields["GROUP-ID"], StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Select(RenditionOf)
                .OrderBy(item=>preferAudioDescription && !item.Option.AudioDescription)
                .ThenBy(item=>preferEnhancedSpeech && !item.Option.EnhancedSpeech).ThenByDescending(item => item.Option.Default)
                .ThenByDescending(item => item.AutoSelect).ToArray(), StringComparer.Ordinal);
        var subtitles=lines.Where(line=>line.StartsWith(mediaTag,StringComparison.OrdinalIgnoreCase) &&
                Regex.IsMatch(line,@"(?:^|[:,])TYPE=SUBTITLES(?:,|$)",RegexOptions.IgnoreCase))
            .Select(line=>SubtitleFields(line[mediaTag.Length..]))
            .Where(fields=>fields.GetValueOrDefault("TYPE")=="SUBTITLES" && fields.ContainsKey("GROUP-ID"))
            .GroupBy(fields=>fields["GROUP-ID"],StringComparer.Ordinal)
            .ToDictionary(group=>group.Key,group=>group.Select(SubtitleOf).Take(100).ToArray(),StringComparer.Ordinal);
        var variants = lines.Select((line, index) => (line, index))
            .Where(item => item.line.StartsWith(streamTag, StringComparison.Ordinal) &&
                item.index + 1 < lines.Length && !lines[item.index + 1].StartsWith('#'))
            .Select(item =>
            {
                var group = Attribute(item.line, "AUDIO");
                var renditions = group is null ? [] : audio.GetValueOrDefault(group) ?? [];
                var usable = renditions.Where(entry => entry.Option.Available &&
                    (!requireAudioDescription || entry.Option.AudioDescription) &&
                    (name is null || entry.Option.Separate && entry.Option.Name.Equals(name, StringComparison.Ordinal))).ToArray();
                var rendition = language is null ? usable.FirstOrDefault() :
                    usable.FirstOrDefault(entry => entry.Option.Language?.Equals(language, StringComparison.OrdinalIgnoreCase) == true) ??
                    usable.FirstOrDefault(entry => AudioMatches(entry.Option.Language, language));
                string? subtitleGroup=Attribute(item.line,"SUBTITLES");
                return (Usable: rendition is not null || renditions.Length == 0, Variant: new Variant(
                    lines[item.index + 1], rendition?.Link, Bandwidth(item.line), Height(item.line),
                    rendition?.Option.Language, renditions.Select(entry => entry.Option).Take(100).ToArray(),
                    (language is not null || name is not null || requireAudioDescription) && rendition is not null) { AudioName = rendition?.Option.Name,
                        ChosenAudio=rendition?.Option,
                        Subtitles=subtitleGroup==null?[]:subtitles.GetValueOrDefault(subtitleGroup)??[] });
            }).ToArray();
        var eligible = variants.Where(item => item.Usable).Select(item => item.Variant).ToArray();
        if (language is not null || name is not null || requireAudioDescription)
        {
            var matching = eligible.Where(item => item.AudioMatched).ToArray();
            if (matching.Length > 0) eligible = matching;
            else if (eligible.Length == 0)
                throw new FormatException(I18n.Diagnostic("The selected HLS audio track is not available with the current playlist and FFmpeg selection.", "199a4937e755"));
        }
        if (eligible.Length == 0) throw new IOException(I18n.Diagnostic("The HLS master list does not contain a directly usable variant with a common image and sound track.", "e8d62f315d67"));
        if (maximumHeight <= 0) return eligible.OrderByDescending(item => item.Bandwidth).First();
        var limited = eligible.Where(item => item.Height > 0 && item.Height <= maximumHeight)
            .OrderByDescending(item => item.Height).ThenByDescending(item => item.Bandwidth).FirstOrDefault();
        return limited ?? eligible.OrderBy(item => item.Height <= 0 ? int.MaxValue : item.Height)
            .ThenBy(item => item.Bandwidth).First();

        Rendition RenditionOf(Dictionary<string, string> fields)
        {
            string? link = fields.GetValueOrDefault("URI");
            string? code = fields.GetValueOrDefault("LANGUAGE");
            if (code is not null && !ValidAudioLanguage(code)) code = null;
            string? name = fields.GetValueOrDefault("NAME");
            if (name is null || name.Length is < 1 or > 120 || name.Any(char.IsControl)) name = code ?? "Soundtrack";
            var characteristics=(fields.GetValueOrDefault("CHARACTERISTICS")??"").Split(',',StringSplitOptions.TrimEntries);
            return new(link, new(name, code, link is not null, fields.GetValueOrDefault("DEFAULT") == "YES",
                link is null || allowExternalAudio,characteristics.Contains("public.accessibility.describes-video",StringComparer.Ordinal),
                characteristics.Contains("public.accessibility.enhances-speech-intelligibility",StringComparer.Ordinal)),
                fields.GetValueOrDefault("AUTOSELECT") == "YES");
        }
        static SubtitleDeclaration SubtitleOf(Dictionary<string,string> fields)
        {
            string? link=fields.GetValueOrDefault("URI");
            string? language=fields.GetValueOrDefault("LANGUAGE");
            if(language!=null && !ValidAudioLanguage(language))language=null;
            string? name=fields.GetValueOrDefault("NAME");
            if(name is not {Length:>0 and <=120} || name.Any(char.IsControl))name=language??"Subtitles";
            string characteristics=fields.GetValueOrDefault("CHARACTERISTICS")??"";
            return new(link,new(name,language,fields.GetValueOrDefault("DEFAULT")=="YES",
                fields.GetValueOrDefault("FORCED")=="YES",
                characteristics.Contains("public.accessibility.transcribes-spoken-dialog",StringComparison.Ordinal) ||
                characteristics.Contains("public.accessibility.describes-music-and-sound",StringComparison.Ordinal),link!=null));
        }

        static int Height(string attributes)
        {
            var match = Regex.Match(attributes, @"(?:^|[:,])RESOLUTION=\d+x(\d+)(?:,|$)", RegexOptions.IgnoreCase);
            return int.TryParse(match.Groups[1].Value, out int height) ? height : 0;
        }
    }

    private static string? Attribute(string line, string key)
    {
        var match = Regex.Match(line, @"(?:^|[:,])" + key + "=\"([^\"]+)\"");
        return match.Success ? match.Groups[1].Value : null;
    }
    private static long Bandwidth(string text)
    {
        var match = System.Text.RegularExpressions.Regex.Match(text, @"(?:^|[:,])BANDWIDTH=(\d+)");
        return long.TryParse(match.Groups[1].Value, out var bandwidth) ? bandwidth : 0;
    }
}
