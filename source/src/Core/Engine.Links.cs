using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MultiTunnelDL.Core;

public sealed record LinkRedirectStep(int Status, string Address, string Mechanism, bool OriginChanged,
    string? Destination = null, double? DurationMs = null);
public sealed record LinkPreview(string Target, string? MediaType, bool Download, string[] Hops)
{
    public string? RouteId { get; init; }
    public LinkRedirectStep[] Steps { get; init; } = [];
    public string? StopCode { get; init; }
    public string? StopDetail { get; init; }
    public string? StoppedAt { get; init; }
    public long? ContentLength { get; init; }
    public string? SafeTarget { get; init; }
    public bool TargetRedacted { get; init; }
    public string? RouteRevision { get; init; }
    public string? HandoffReference { get; init; }
    public DateTimeOffset? HandoffExpiresAt { get; init; }
    public DownloadTransportHop[] OpenedPath { get; init; } = [];
    public string? InspectionId { get; init; }
    public bool InspectionSaved { get; init; }
}
public sealed record LinkInspectionHandoff(string? Target = null, string? RouteId = null, string? RouteRevision = null, string? Reference = null)
{
    internal bool FromProtectedReference { get; init; }
    internal string? InspectionId { get; init; }
    internal DateTimeOffset? ExpiresAt { get; init; }
}
public sealed record LinkIntakeReceipt(string RouteId, string RouteLabel, string RouteRevision, DateTimeOffset AcceptedAt,
    bool FromProtectedReference)
{
    public string? InspectionId { get; init; }
    public DateTimeOffset? EvidenceExpiresAt { get; init; }
}
public sealed record LinkInspectionHop(int Status, string? Origin, string Mechanism, string? Destination, bool OriginChanged,
    double? DurationMs);
public sealed record LinkInspectionReceipt(string Id, DateTimeOffset StartedAt, DateTimeOffset FinishedAt, string Status,
    string Origin, string? Target, string? RouteId, string? RouteRevision, bool SameOriginOnly,
    int[] HttpStatuses, string? StopCode, long? ContentLength, DownloadTransportHop[] OpenedPath)
{
    public LinkInspectionHop[] Hops { get; init; } = [];
    public string? StoppedAt { get; init; }
}
public sealed class LinkInspectionReferenceExpiredException() : IOException(
    "The handover reference has expired. Check the link again before rowing it.");
public sealed class LinkInspectionRouteChangedException() : IOException(I18n.Diagnostic("The route you chose has changed since link checking. Check the link again.", "aa59de6fe0b7"));

public sealed record FileCheck(string Status, string? Name, long? Length, string? MediaType,
    string? Account, string? Provider, string? Route, string? Reason)
{
    public DownloadFailure? Failure { get; init; }
}
public sealed record IntakeFileCheck(string Status, string Name, long? Length, string Hoster, string? Detail,
    TorrentFileList? TorrentFiles = null, DashMediaInfo? Media = null)
{
    public DownloadFailure? Failure { get; init; }
    public HlsMediaInfo? Hls { get; init; }
    public int? HlsLiveRecordingMinutes { get; init; }
}

public sealed partial class Engine
{
    private const string LinkInspectionPurpose = "inspected-download-v1";
    // The reference is encrypted before export. Compact JSON keeps long signed URLs within the input limit.
    private static readonly JsonSerializerOptions LinkReferenceJson = new(Storage.Json)
    { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private sealed record LinkInspectionReference(string Purpose, string Target, string RouteId, string RouteRevision,
        DateTimeOffset ExpiresAt, string? InspectionId = null);

    public static bool CanPrepareProviderLink(string? provider) => provider is not null && AccountProviders.CanPrepareLink(provider);

    public HlsTransferAttempt HlsRun(string taskId, string runId)
    {
        lock (gate) return ReadHlsRun(state, taskId, runId);
    }

    internal static HlsTransferAttempt SavedHlsRun(string taskId, string runId) => ReadHlsRun(Storage.Read(), taskId, runId);

    private static HlsTransferAttempt ReadHlsRun(State saved, string taskId, string runId)
    {
        if (!Guid.TryParseExact(runId, "N", out var key)) throw new FormatException(I18n.Diagnostic("Enter the HLS run identifier.", "98ca1f71b582"));
        var job = saved.Jobs.Find(item => item.Id == taskId && item.Kind == "hls") ??
            throw new FileNotFoundException(I18n.Diagnostic("The HLS job is not stored.", "87bc1471922d"));
        var attempt = job.HlsAttempts?.LastOrDefault(candidate => candidate.RunId == key.ToString("N")) ??
            throw new FileNotFoundException(I18n.Diagnostic("The HLS run is not stored for this order.", "b9a0afea28e2"));
        return attempt.Copy();
    }

    private void RecordDashMedia(DownloadItem job, DashMediaInfo info)
    {
        lock (gate)
        {
            job.DashMedia = info;
            var prior = job.SearchDetails ?? new();
            var language = Language(info.Audio?.Language ?? info.Video?.Language);
            var subtitle = Language(info.Subtitle?.Language);
            job.SearchDetails = prior with
            {
                Height = info.Video?.Height ?? prior.Height, Languages = language is null ? prior.Languages : [language],
                HasSubtitles = info.Subtitle is not null || prior.HasSubtitles,
                Subtitles = subtitle is null ? prior.Subtitles : [subtitle], Extension = Path.GetExtension(info.OutputName)
            };
        }

        static string? Language(string? code) => code is null ? null : SearchMedia.KnownLanguage(code.Split('-', '_')[0]);
    }

    private void RecordHlsMedia(DownloadItem job, HlsMediaInfo info)
    {
        lock (gate)
        {
            job.HlsMedia = info;
            var prior = job.SearchDetails ?? new();
            var language = info.AudioLanguage is string code ? SearchMedia.KnownLanguage(code.Split('-')[0]) : null;
            var subtitle=info.SubtitleLanguage is string subtitleCode?SearchMedia.KnownLanguage(subtitleCode.Split('-')[0]):null;
            job.SearchDetails = prior with
            {
                Height = info.Height ?? prior.Height, Languages = language is null ? prior.Languages : [language],
                HasSubtitles=info.SubtitleName!=null || prior.HasSubtitles,
                Subtitles=subtitle==null?prior.Subtitles:[subtitle],
                Extension = Path.GetExtension(info.OutputName)
            };
        }
    }

    public async Task<IntakeFileCheck> PreviewHls(string link, string route, int? maximumHeight, CancellationToken token, string? audioLanguage = null, string? audioName = null,
        string? subtitleLanguage=null,string? subtitleName=null)
    {
        var draft = await PrepareHlsDraft(link, token);
        draft.SetHlsAudioLanguage(audioLanguage, audioName);
        if(subtitleLanguage!=null || subtitleName!=null)
        {
            if(audioLanguage!=null || audioName!=null)throw new FormatException(I18n.Diagnostic("Create sound and subtitle selection as separate HLS tasks.", "8859dab58baa"));
            draft.SetHlsSubtitle(subtitleLanguage,subtitleName);
        }
        var options = PreviewPackageRule(draft, new(StartPaused: true, HlsMaximumHeight: maximumHeight), route).Options;
        return await CheckIntakeFile(draft, route, null, token, inspectHls: true, hlsMaximumHeight: options.HlsMaximumHeight);
    }

    public async Task<object> QueueHls(string link, string? route, int? maximumHeight, CancellationToken token, string? audioLanguage = null,
        string? expectedRevision = null, string? audioName = null,string? subtitleLanguage=null,string? subtitleName=null)
    {
        var draft = await PrepareHlsDraft(link, token);
        draft.SetHlsAudioLanguage(audioLanguage, audioName);
        if(subtitleLanguage!=null || subtitleName!=null)
        {
            if(audioLanguage!=null || audioName!=null)throw new FormatException(I18n.Diagnostic("Create sound and subtitle selection as separate HLS tasks.", "8859dab58baa"));
            draft.SetHlsSubtitle(subtitleLanguage,subtitleName);
        }
        draft.Job.HlsExpectedRevision = Hls.ExpectedRevision(expectedRevision);
        var selected = route is null or "auto" ? PlanDownloads([draft])[0].SuggestedRoute : route;
        if (selected == DirectRoute) throw new FormatException(I18n.Diagnostic("Select a protected order route for this transfer.", "f2eaf0e37a82"));
        token.ThrowIfCancellationRequested();
        return QueuePreparedDownloads([draft], [selected], new(StartPaused: true, HlsMaximumHeight: maximumHeight));
    }

    private static Task<DownloadDraft> PrepareHlsDraft(string link, CancellationToken token)
    {
        var input = new DownloadInput(link, Kind: "hls");
        _ = WebUrl(link);
        ValidateExternalDownload(input);
        return PrepareDownload(input, token);
    }

    public async Task<IntakeFileCheck> PreviewDash(string link, string route, int? maximumHeight, CancellationToken token, string? output = null,
        string? language = null, int? period = null, bool allPeriods = false,string? audioSelection=null)
    {
        var draft = await PrepareDashDraft(link, output, language, period, allPeriods, token,audioSelection);
        var options = PreviewPackageRule(draft, new(StartPaused: true, HlsMaximumHeight: maximumHeight), route).Options;
        return await CheckIntakeFile(draft, route, null, token, dashMaximumHeight: options.HlsMaximumHeight);
    }

    public async Task<object> QueueDash(string link, string? route, string? output, int? maximumHeight, CancellationToken token,
        string? language = null, int? period = null, bool allPeriods = false, string? expectedRevision = null,string? audioSelection=null)
    {
        var revision = Dash.ExpectedRevision(expectedRevision);
        var draft = await PrepareDashDraft(link, output, language, period, allPeriods, token,audioSelection);
        draft.Job.DashExpectedRevision = revision;
        var selected = route is null or "auto" ? PlanDownloads([draft])[0].SuggestedRoute : route;
        if (selected == DirectRoute) throw new FormatException(I18n.Diagnostic("Select a protected order route for this transfer.", "f2eaf0e37a82"));
        token.ThrowIfCancellationRequested();
        return QueuePreparedDownloads([draft], [selected], new(StartPaused: true, HlsMaximumHeight: maximumHeight));
    }

    private static async Task<DownloadDraft> PrepareDashDraft(string link, string? output, string? language, int? period, bool allPeriods,CancellationToken token,
        string? audioSelection)
    {
        var input = new DownloadInput(link, Kind: "dash");
        ValidateExternalDownload(input);
        _ = WebUrl(link);
        var draft = await PrepareDownload(input, token);
        draft.SetDashOutput(output, language, period, allPeriods,audioSelection);
        return draft;
    }

    public async Task<IntakeFileCheck> CheckIntakeFile(DownloadDraft draft, string routeId, string? accountName, CancellationToken token,
        bool prepare = false, string? filePassword = null, bool inspectTorrent = false, bool inspectNews = false, int? dashMaximumHeight = null,
        bool inspectHls = false, int? hlsMaximumHeight = null)
    {
        var job = draft.Job;
        Lease lease;
        string key;
        Account? account;
        NewsServer? news;
        string? headerRules;
        int mediaHeight, hlsLiveMinutes;
        string ffmpeg;
        bool tor;
        HttpDownloadSession? downloadSession;
        TorrentDiscoveryPolicy torrentPolicy;
        string host = draft.Hoster;
        string name = draft.FileName;
        long? size = null;
        TorrentFileList? fileList = null;
        if (job.Kind == "hls" && inspectHls && routeId == DirectRoute)
            return Result("waiting", "Select a protected order route for the HLS playlist.");
        if (job.Kind == "ed2k")
        {
            var (file, peers, mirrors, _) = Ed2kTransfer.ReadSources(job.Url);
            string detail = peers.Length + mirrors.Length == 0
                ? "This link uses the source search stored under Settings › eD2k."
                : $"The link contains {peers.Length} public peer addresses; and {mirrors.Length} HTTPS-Dateiquellen.";
            return new("unknown", name, file.Size, host, detail);
        }
        if (job.Kind == "gnutella")
        {
            var file = Gnutella.Parse(job.Url);
            return new("unknown", name, file.Size, host, file.PushId is null
                ? "File size and SHA-1 are from the Gnutella link, and the source is contacted at launch."
                : "File size and SHA-1 are from the Gnutella link, and the source needs a confirmed push back channel.");
        }
        if (job.Kind == "ares")
        {
            var file = AresDownload.Describe(job.Url);
            return new("unknown", name, file.Size, host, $"{file.Peers.Length} TCP sources in the Ares link. The finished file is checked by SHA-1.");
        }
        if (job.Kind == "fasttrack")
        {
            var file = FastTrackSource.Parse(job.Url);
            string detail = file.Peers.Length == 0
                ? "At start, the FastTrack identifier is searched for at the stored supernode."
                : $"{file.Peers.Length} direct TCP sources in the FastTrack link.";
            return new("unknown", name, file.Size, host, detail);
        }
        if (job.TorrentData is string metadata)
            (name, size, fileList) = Torrent.LocalMetadata(Convert.FromBase64String(metadata), job.TorrentPreferV2 || Torrent.PrefersV2(job.Url));
        if (job.Kind == I2pTorrentKind)
            return fileList is null
                ? new("unknown", name, size, host, "I2P magnetic link detected. Metadata and availability are checked via SAM at launch.")
                : new("available", name, size, host, "Torrent metadata tested. Trackers and peers are limited to I2P over SAM.", fileList);
        lock (gate)
        {
            var routes = DownloadCandidates(includeI2p: IsI2p(job.Host), includeNewsLauncher: job.Kind == "usenet")
                .OfType<Profile>().ToArray();
            var requestedAccount = FindAccount(accountName);
            if (requestedAccount is not null && AccountBlock(requestedAccount) is { } blocked)
                return Result("waiting", blocked.Message) with { Failure = blocked };
            var choice = IntakeOptions(job, routes, requestedAccount).FirstOrDefault(item =>
                item.Id == routeId && item.Account == accountName);
            if (choice is null) return Result("waiting", "The selected connection or account is currently not available.");
            var route = choice.Id == DirectRoute ? null : routes.First(item => item.Id == choice.Id);
            if (job.Kind == "torrent" && !inspectTorrent &&
                (job.TorrentData is not null || job.Url.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase)))
            {
                var status = DiscoveryStatus(job, route);
                return new(fileList is not null ? "available" : "unknown", name, size, host, status.Detail, fileList);
            }
            account = FindAccount(choice.Account);
            if (prepare && !CanPrepareProviderLink(account?.Provider))
                return Result("waiting", "For this line, a suitable Debrid-Link or Premiumize account is not selected.");
            if (draft.Prepared is { } prepared && prepared.Route == routeId && ReferenceEquals(prepared.Account, account) &&
                prepared.At >= DateTimeOffset.UtcNow.AddMinutes(-10))
                return new(prepared.File.Status, prepared.File.Name ?? name, prepared.File.Length, host, prepared.File.Reason);
            news = state.NewsServer;
            mediaHeight = (job.Kind == "hls" ? hlsMaximumHeight : dashMaximumHeight) ??
                job.HlsMaximumHeight ?? draft.ImportedOptions?.HlsMaximumHeight ?? state.Settings.HlsMaximumHeight;
            if (job.Kind is "hls" or "dash" && mediaHeight is < 0 or > 8640)
                throw new FormatException(I18n.Diagnostic("The resolution limit shall be between 0 and 8640 pixels.", "12c2bcba22d6"));
            ffmpeg = state.Settings.HlsFfmpegPath;
            hlsLiveMinutes = state.Settings.HlsLiveMinutes;
            tor = route?.Type == "tor";
            headerRules = route?.Id != I2pRoute && job.Kind is ("http" or "hls" or "dash") ? state.Settings.HttpDownloadHeaders : null;
            downloadSession = route is not null && route.Id is not (NativeWindowsRoute or I2pRoute) && account is null && job.Kind == "http" && job.Plugin is null &&
                Uri.TryCreate(job.Url, UriKind.Absolute, out var fileAddress) ? DownloadSessionFor(fileAddress) : null;
            torrentPolicy = job.Kind == "torrent" && inspectTorrent ? CurrentTorrentPolicy().Restrict(job.TorrentPeerSources) : new();
            if (job.NzbData is not null && news is not null) host = news.Host;
            var core = CoreFor(route);
            key = TransportKey(route, core);
            lease = Borrow(key, route, core);
        }

        try
        {
            using var time = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
            time.CancelAfter(TimeSpan.FromSeconds(inspectNews && job.Kind == "usenet" ? 35 : 15));
            var ct = time.Token;
            var transport = await lease.Transport.WaitAsync(ct);
            if (job.Kind == "ftp")
            {
                var ftp = await Ftp.Check(transport, job.Url, ct, FtpCredentials(job.Url, routeId));
                return new(ftp.Status, ftp.Name, ftp.Length, host, ftp.Reason);
            }
            if (inspectNews && job.Kind == "usenet")
            {
                if (news is null) return Result("waiting", "A news server is required for the examination.");
                using var filter = UseDomainFilter(DomainFilterUse.News);
                var data = job.NzbData is string stored ? Convert.FromBase64String(stored) :
                    await ReadNzb(transport.Client, WebUrl(job.Url), ct);
                var sample = await CheckNzbArticles(data, news, routeId, inner => OpenNewsSession(transport, news, inner),
                    job with { RequiredRoute = routeId }, ct);
                return new(sample.Status, name, size, news.Host, sample.Detail);
            }
            if (job.NzbData is string nzb)
            {
                if (news is null) return Result("waiting", "A news server is required for the examination.");
                await using var session = await OpenNewsSession(transport, news, ct);
                var sample = await Usenet.CheckArticles(session, Convert.FromBase64String(nzb), ct);
                return Result(sample.Status, sample.Detail);
            }
            bool isTorrent = job.Kind == "torrent";
            if (isTorrent && (job.TorrentData is not null || job.Url.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase)))
            {
                var torrent = await Torrent.Inspect(transport, job.Url, job.TorrentData is string data ? Convert.FromBase64String(data) : null,
                    ct, torrentPolicy, RememberTorrentTrackers, Observe, preferV2: job.TorrentPreferV2);
                return new(torrent.PeersAvailable ? "available" : "unknown", torrent.Name, torrent.Length, host,
                    torrent.PeersAvailable ? null : "The metadata is valid. Peers have not yet been confirmed on this connection.", torrent.FileList);
            }
            var origin = WebUrl(job.Url);
            var headers = DownloadHttpHeaders.Parse(headerRules);
            if (job.Kind == "hls" && inspectHls)
            {
                using var filter = UseDomainFilter(tor ? DomainFilterUse.Web | DomainFilterUse.Tor : DomainFilterUse.Web);
                HlsMediaInfo hls;
                try { hls = await Hls.Inspect(transport.Client, origin, mediaHeight, ffmpeg, ct, headers, job.HlsAudioLanguage, job.HlsAudioName,
                    job.HlsSubtitleLanguage,job.HlsSubtitleName); }
                catch (FormatException error) { return Result("unsupported", error.Message); }
                List<string> detail = [hls.Live ? "HLS-Live-Playlist" : "HLS-Playlist", $"{hls.MediaSegments} Segments"];
                if (hls.Height is int height) detail.Add(height + "p");
                if (hls.AboveHeightLimit) detail.Add("Smallest available resolution is above the limit");
                if (hls.Duration is TimeSpan duration) detail.Add(duration.ToString("c"));
                if (hls.AudioLanguage is string language) detail.Add("Ton " + language);
                if(hls.AudioDescription)detail.Add("Audio description according to HLS Manifesto");
                if(hls.AudioEnhancedSpeech)detail.Add("Intelligibility trace according to HLS Manifesto");
                if (hls.SeparateAudio) detail.Add($"{hls.AudioSegments} separate Audiosegmente");
                if(hls.SubtitleSegments is int subtitles)
                {
                    detail.Add($"{subtitles} WebVTT-Untertitelsegmente");
                    detail.Add("Subtitles "+(hls.SubtitleName??hls.SubtitleLanguage??""));
                    detail.Add(hls.SubtitleAlignment switch
                    {
                        "program-date-time"=>"Program time assigned",
                        "playlist-start"=>"Time basis from list start",
                        "live-media-clock"=>"Live subtexts with media time sample",
                        _=>"Time base uncertain · manual assignment"
                    });
                }
                else if(hls.SubtitleOptions.Length>0)detail.Add($"{hls.SubtitleOptions.Length} Untertitelspuren");
                if (hls.UsesAes128) detail.Add("AES-128");
                if (hls.Live) detail.Add(hlsLiveMinutes > 0 ? $"Aufnahmelimit {hlsLiveMinutes} min" : "Live recording is off");
                return new("manifest", hls.OutputName, null, host, string.Join(" · ", detail))
                {
                    Hls = hls, HlsLiveRecordingMinutes = hls.Live ? hlsLiveMinutes : null
                };
            }
            if (job.Kind == "dash")
            {
                using var filter = UseDomainFilter(tor ? DomainFilterUse.Web | DomainFilterUse.Tor : DomainFilterUse.Web);
                DashMediaInfo media;
                try { media = await Dash.Inspect(transport.Client, origin, mediaHeight, headers, ffmpeg, ct, job.DashOutput, job.DashLanguage,
                    job.DashPeriod, job.DashAllPeriods,job.DashAudioSelection); }
                catch (FormatException error) { return Result("unsupported", error.Message); }
                List<string> detail = ["DASH Manifesto under consideration."];
                if (media.RequiresPeriodSelection) detail.Add($"{media.Periods.Length} Select a section or the entire presentation for export.");
                if (media.SelectedPeriod is int part) detail.Add($"Section 1 {part} von {media.Periods.Length}");
                if (media.AllPeriods) detail.Add($"Total presentation · {media.Periods.Length} Sections");
                if (media.Title is { } title) detail.Add(title);
                if (media.Video?.Height is { } height) detail.Add(height + "p");
                if (media.Duration is { } duration) detail.Add(duration.ToString("c"));
                if (media.Audio is { } audio) detail.Add(audio.Language is { } lang ? "Soundtrack " + lang : "Separate soundtrack");
                if (media.Subtitle is { } subtitle) detail.Add(subtitle.Language is { } language ? "WebVTT " + language : "WebVTT subtitles");
                if (media.RequiresFfmpeg && !media.FfmpegConfigured) detail.Add("For the selected output, FFmpeg is required.");
                return new(media.RequiresPeriodSelection ? "period-selection-required" : "manifest", media.OutputName, null, host, string.Join(" · ", detail), Media: media);
            }
            if (account is not null && AccountProviders.SupportsFileCheck(account.Provider))
            {
                RemoteFileStatus remote;
                if (prepare)
                {
                    var generated = await AccountProviders.PrepareProviderFile(account, transport.Client, origin,
                        account.Provider == "debrid-link" ? filePassword ?? draft.ImportedFilePassword : filePassword, ct);
                    remote = generated.File;
                    if (generated.Target is { } target)
                    {
                        lock (gate)
                        {
                            if (ReferenceEquals(FindAccount(account.Name), account) && !ct.IsCancellationRequested)
                                draft.Prepared = new(routeId, account, target, remote, DateTimeOffset.UtcNow);
                        }
                    }
                }
                else
                    remote = await CheckProviderWithOriginFallback(account, transport.Client, origin, ct, headers);
                return new(remote.Status, remote.Name ?? name, remote.Length, host, remote.Reason);
            }
            if (account is not null && !AccountProviders.UsesHostHeader(account.Provider))
                return Result("unknown", "This account does not yet offer file verification before downloading.");
            var result = await ReadFileHeaders(transport.Client, origin, account, true, ct, headers, downloadSession);
            if (isTorrent && inspectTorrent && result.Status == "available")
            {
                var torrent = await Torrent.Inspect(transport, job.Url, null, ct, torrentPolicy, RememberTorrentTrackers, Observe);
                return new(torrent.PeersAvailable ? "available" : "unknown", torrent.Name, torrent.Length, host,
                    torrent.PeersAvailable ? null : "The metadata is valid. Peers have not yet been confirmed on this connection.", torrent.FileList);
            }
            return new(result.Status, result.Name ?? name, result.Status == "available" && job.Kind is not ("hls" or "dash" or "nzb" or "usenet")
                ? result.Length : null, host, result.Reason);
        }
        catch (Usenet.NewsLoginException error) { return Result("authentication", error.Message); }
        catch (FtpChannelException error)
        { return Result(error.Issue.Code, error.Message) with { Failure = new(error.Issue.Code, error.Message) { Ftp = error.Issue } }; }
        catch (ProviderFailureException error)
        {
            var failure = RecordProviderCooldown(account, error.Failure);
            return Result(failure.Code, failure.Message) with { Failure = failure };
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && !lifetime.IsCancellationRequested)
        { return Result("timeout", "Time limit on the selected connection."); }
        catch (Exception error) when (error is IOException or HttpRequestException or System.Net.Sockets.SocketException or System.Text.Json.JsonException)
        { return Result("unknown", "File not confirmed via the selected connection."); }
        finally { Return(key, lease); }

        IntakeFileCheck Result(string status, string? detail) => new(status, name, size, host, detail, fileList);
        void Observe(Uri[] trackers)
        {
            lock (gate) job.ObservedTrackers = trackers.Select(uri => uri.AbsoluteUri).ToArray();
        }
    }
    public async Task<FileCheck> CheckFileLink(string input, string? accountName, CancellationToken token = default)
    {
        var origin = WebUrl(input);
        Account? account;
        string? route;
        string headerRules;
        HttpDownloadSession? downloadSession;
        bool https = origin.Scheme == "https";
        bool local = Services.Local(origin);
        lock (gate)
        {
            var candidates = Candidates().ToArray();
            var choice = accountName is null && !local && !IsOnion(origin.IdnHost) ?
                EvaluateAccount(origin.IdnHost, https, DownloadCandidates().ToArray(), reserve: false) : null;
            account = accountName is null ? choice?.Account : FindAccount(accountName) ??
                throw new FormatException(I18n.Diagnostic("Unknown download account.", "7c43db147818"));
            if (account is not null && (local || IsOnion(origin.IdnHost) ||
                !MayUseForLink(account, origin.IdnHost, https) || account.Provider == "usenet"))
                throw new FormatException(I18n.Diagnostic("The selected account does not fit this link.", "1c776e963f8d"));
            route = account?.RouteId ?? choice?.GuestRoute;
            if (choice is { Account: null } && choice.Code.StartsWith("rule-", StringComparison.Ordinal))
                return Summary("waiting", ChoiceText(choice.Code));
            if (account is not null && AccountBlock(account) is { } blocked)
                return Summary("waiting", blocked.Message) with { Failure = blocked };
            if (!local && route is null)
            {
                var allowed = candidates.Where(profile => (choice is null || !choice.Avoid.Contains(profile?.Id ?? "direct")) &&
                    (IsOnion(origin.IdnHost) ? profile?.Type == "tor" : profile?.Type != "tor")).ToArray();
                if (allowed.Length == 0) return Summary("waiting", "No permitted output is available for the file check.");
                route = allowed.OfType<Profile>().FirstOrDefault()?.Id ?? "direct";
            }
            headerRules = state.Settings.HttpDownloadHeaders;
            downloadSession = !local && account is null && route is not (null or DirectRoute or NativeWindowsRoute) ? DownloadSessionFor(origin) : null;
        }

        FileCheck Summary(string status, string? reason = null, string? filename = null, long? length = null, string? mediaType = null) =>
            new(status, filename, length, mediaType, account?.Name, account?.Provider, local ? "local" : route, reason);
        try
        {
            var headers = DownloadHttpHeaders.Parse(headerRules);
            if (account is not null && AccountProviders.SupportsFileCheck(account.Provider))
            {
                var result = await ThroughService(AccountProviders.Endpoint(account.Provider),
                    (http, _, ct) => CheckProviderWithOriginFallback(account, http, origin, ct, headers), token, requiredRoute: route, jobRoute: true);
                return Summary(result.Status, result.Reason, filename: result.Name, length: result.Length, mediaType: result.MediaType);
            }
            if (account is not null && !AccountProviders.UsesHostHeader(account.Provider))
                return Summary("unknown", "For this account, no provider verification without download is available yet.");

            return await ThroughService(origin, async (http, _, ct) =>
            {
                var result = await ReadFileHeaders(http, origin, account, false, ct, headers, downloadSession);
                return Summary(result.Status, result.Reason, result.Name, result.Length, result.MediaType);
            }, token, requiredRoute: route, jobRoute: account is not null);
        }
        catch (ProviderFailureException error)
        {
            var failure = RecordProviderCooldown(account, error.Failure);
            return Summary(failure.Code, failure.Message) with { Failure = failure };
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && !lifetime.IsCancellationRequested)
        { return Summary("timeout", "The file check has reached the time limit."); }
        catch (Exception error) when (error is IOException or HttpRequestException or System.Text.Json.JsonException)
        { return Summary("unknown", "The route or provider response did not allow file verification."); }
    }

    private static async Task<RemoteFileStatus> CheckProviderWithOriginFallback(
        Account account, HttpClient http, Uri origin, CancellationToken token, DownloadHttpHeaders headers)
    {
        var result = await AccountProviders.CheckFile(account, http, origin, token);
        if (!AccountProviders.CanPrepareLink(account.Provider) || result.Status != "unknown") return result;
        var source = await ReadFileHeaders(http, origin, null, true, token, headers);
        return source.Status == "unknown" ? result :
            new(source.Status, source.Name, source.Length, source.MediaType,
                string.Join(" ", new[] { result.Reason, source.Reason }.Where(text => !string.IsNullOrEmpty(text))));
    }

    private static async Task<FileCheck> ReadFileHeaders(HttpClient http, Uri origin, Account? account,
        bool follow, CancellationToken token, DownloadHttpHeaders headers, HttpDownloadSession? downloadSession = null)
    {
        var target = origin;
        bool range = false;
        for (int hop = 0; hop < 10; hop++)
        {
            using var request = new HttpRequestMessage(range ? HttpMethod.Get : HttpMethod.Head, target);
            request.Options.Set(Transport.NoRedirect, true);
            if (range) request.Headers.Range = new(0, 0);
            if (account is not null) AccountProviders.AddHostCredential(account, request, target);
            headers.Apply(request);
            downloadSession?.Apply(request);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            int code = (int)response.StatusCode;
            if (follow && code is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is Uri location)
            {
                var next = WebUrl(new Uri(target, location).AbsoluteUri);
                if (IsOnion(origin.IdnHost) != IsOnion(next.IdnHost) || Services.Local(origin) != Services.Local(next) ||
                    target.Scheme == "https" && next.Scheme != "https" ||
                    (Services.Local(origin) || account is not null) &&
                    !origin.Authority.Equals(next.Authority, StringComparison.OrdinalIgnoreCase))
                    return Result("unknown", "The routing changes the network area or the account counterpart.");
                target = next;
                continue;
            }
            if (follow && !range && code is 405 or 501)
            {
                range = true;
                continue;
            }
            if (account is not null && ProviderFailureException.HasCooldown(response))
                throw new ProviderFailureException(ProviderFailureException.Http(response, accountApi: false));
            if (!response.IsSuccessStatusCode) return Result(code switch
            {
                401 => "authentication", 403 => "access-denied", 404 or 410 => "unavailable",
                429 => "rate-limited", _ => "unknown"
            }, $"HTTP {code}");
            var content = response.Content.Headers;
            var type = content.ContentType?.MediaType;
            bool html = type is "text/html" or "application/xhtml+xml";
            if (content.ContentDisposition?.DispositionType != "attachment" &&
                (html || type is null && content.ContentDisposition is null && (!follow || content.ContentLength is null)))
                return Result("unknown", "The server does not confirm a retrievable file.", type: type);
            return Result("available", name: FileName(response),
                length: code == 206 ? content.ContentRange?.Length : content.ContentLength, type: type);
        }
        return Result("unknown", "Too many redirects when checking the file.");

        static FileCheck Result(string status, string? reason = null, string? name = null, long? length = null, string? type = null) =>
            new(status, name, length, type, null, null, null, reason);
    }

    public Task<LinkPreview> InspectLink(string input, CancellationToken token = default) =>
        InspectLink(input, routeId: null, token);

    public Task<LinkPreview> InspectLink(string input, string? routeId, CancellationToken token) =>
        InspectLink(input, routeId, token, reportStops: false);

    public Task<LinkPreview> InspectLinkReport(string input, string? routeId, CancellationToken token = default,
        bool sameOriginOnly = false, bool redactTarget = false)
    {
        if (routeId is null && !Services.Local(LinkInspectionOrigin(input)))
            throw new FormatException(I18n.Diagnostic("Choose a protected route for the link.", "bb8e2a038c96"));
        return InspectLink(input, routeId, token, reportStops: true, sameOriginOnly, redactTarget);
    }

    public RouteServiceChoice[] LinkInspectionRoutes(string input)
    {
        var origin = LinkInspectionOrigin(input);
        lock (gate)
        {
            if (Services.Local(origin)) return LauncherEnabled ? [] : [new("local", "Local service (loopback)")];
            if (LinkScope(origin) is not ("public" or "tor")) return [];
            bool onion = IsOnion(origin.IdnHost);
            return Candidates().OfType<Profile>().Where(profile => (profile.Type == "tor") == onion)
                .Select(profile => new RouteServiceChoice(profile.Id, profile.Name)).DistinctBy(route => route.Id).ToArray();
        }
    }

    private static Uri LinkInspectionOrigin(string input)
    {
        if (input.Length > 16384 || input.Any(char.IsControl))
            throw new FormatException(I18n.Diagnostic("The check link is too long or contains control characters.", "9e9370b8417f"));
        return WebUrl(input);
    }

    private async Task<LinkPreview> InspectLink(string input, string? routeId, CancellationToken token, bool reportStops,
        bool sameOriginOnly = false, bool redactTarget = false)
    {
        var origin = LinkInspectionOrigin(input);
        if (Services.Local(origin))
        {
            if (routeId is not (null or "local")) throw new FormatException(I18n.Diagnostic("Choose the local path for the loopback service.", "721761be4384"));
            routeId = null;
        }
        else if (LinkScope(origin) is not ("public" or "tor") || routeId is "local" or DirectRoute ||
            routeId is not null && string.IsNullOrWhiteSpace(routeId))
            throw new FormatException(I18n.Diagnostic("Choose a public link or a Tor link and an allowed route.", "dcd56400e0dc"));
        string? openedRoute = null;
        DownloadTransportHop[] openedPath = [];
        var started = DateTimeOffset.UtcNow;
        string? inspectionId = reportStops ? Guid.NewGuid().ToString("N") : null;
        try
        {
            return await ThroughService(origin, async (http, route, ct) =>
            {
                var preview = await InspectRedirects(http, origin, route, ct, reportStops, sameOriginOnly, token,
                    () => openedRoute is not null && openedRoute == CurrentLinkRouteRevision(route), redactTarget, keepTargetForHandoff: redactTarget);
                var revision = preview.StopCode is null ? openedRoute : null;
                preview = preview with { RouteRevision = revision, OpenedPath = openedPath };
                if (inspectionId is not null)
                {
                    bool saved = SaveLinkInspection(inspectionId, started, origin, preview, sameOriginOnly);
                    preview = preview with { InspectionId = inspectionId, InspectionSaved = saved };
                }
                if (!reportStops || revision is null || !preview.Download || preview.Target is not { Length: > 0 and <= 16384 } target)
                    return preview with { Target = redactTarget ? "" : preview.Target };
                var expires = DateTimeOffset.UtcNow.AddMinutes(15);
                return preview with
                {
                    Target = redactTarget ? "" : target, HandoffExpiresAt = expires,
                    HandoffReference = EncodeInspectedLink(new(LinkInspectionPurpose, target, route, revision, expires,
                        preview.InspectionSaved ? inspectionId : null))
                };
            }, token, routeId, openedPath: path => openedPath = [.. path],
                captureConfiguration: (profile, key) => openedRoute = LinkRouteRevision(profile, key));
        }
        catch (OperationCanceledException) when (inspectionId is not null && token.IsCancellationRequested)
        {
            _ = SaveLinkInspection(inspectionId, started, origin, new("", null, false, [])
            { RouteId = routeId ?? "local", StopCode = "cancelled", OpenedPath = openedPath }, sameOriginOnly);
            throw;
        }
        catch (Exception error) when (inspectionId is not null && error is IOException or HttpRequestException or OperationCanceledException)
        {
            string code = error is OperationCanceledException ? "inspection_timeout" : "transport_unavailable";
            _ = SaveLinkInspection(inspectionId, started, origin, new("", null, false, [])
            { RouteId = routeId ?? "local", StopCode = code, OpenedPath = openedPath }, sameOriginOnly);
            throw;
        }
    }

    private bool SaveLinkInspection(string id, DateTimeOffset started, Uri origin, LinkPreview preview, bool sameOriginOnly)
    {
        var item = DescribeLinkInspection(id, started, DateTimeOffset.UtcNow, origin, preview, sameOriginOnly);
        lock (gate)
        {
            var previous = state.LinkInspections;
            state.LinkInspections = [item, .. (previous ?? []).Take(31)];
            try { Storage.Save(state); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception)
            { state.LinkInspections = previous; return false; }
            return true;
        }
    }

    internal static LinkInspectionReceipt DescribeLinkInspection(string id, DateTimeOffset started, DateTimeOffset finished,
        Uri origin, LinkPreview preview, bool sameOriginOnly)
    {
        return new(id, started, finished, preview.StopCode switch
        {
            null => preview.Download ? "download" : "page", "cancelled" => "cancelled", _ => "stopped"
        }, LinkAuthority(origin), SafeAuthority(preview.Target) ?? SafeAuthority(preview.SafeTarget),
            preview.RouteId, preview.RouteRevision, sameOriginOnly, preview.Steps.Select(step => step.Status).ToArray(),
            preview.StopCode, preview.ContentLength, [.. preview.OpenedPath])
        {
            Hops = preview.Steps.Select(step => new LinkInspectionHop(step.Status, SafeAuthority(step.Address),
                step.Mechanism, SafeAuthority(step.Destination), step.OriginChanged, step.DurationMs)).ToArray(),
            StoppedAt = SafeAuthority(preview.StoppedAt)
        };

        static string? SafeAuthority(string? value) => Uri.TryCreate(value, UriKind.Absolute, out var address)
            && address.Scheme is ("http" or "https") ? LinkAuthority(address) : null;
    }

    private static string LinkAuthority(Uri address) => address.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped);

    public LinkInspectionReceipt[] LinkInspectionHistory()
    {
        lock (gate) return (state.LinkInspections ?? []).Select(CopyLinkInspection).ToArray();
    }

    internal static LinkInspectionReceipt[] SavedLinkInspections() => (Storage.Read().LinkInspections ?? []).Select(CopyLinkInspection).ToArray();

    public LinkInspectionReceipt LinkInspectionById(string id)
    {
        lock (gate) return FindLinkInspection(state, id);
    }

    internal static LinkInspectionReceipt SavedLinkInspectionById(string id) => FindLinkInspection(Storage.Read(), id);

    private static LinkInspectionReceipt FindLinkInspection(State state, string id)
    {
        if (!Guid.TryParseExact(id, "N", out var key)) throw new FormatException(I18n.Diagnostic("Enter the link check identifier.", "d8cb9f78dd9f"));
        var item = state.LinkInspections?.FirstOrDefault(entry => entry.Id == key.ToString("N"))
            ?? throw new FileNotFoundException(I18n.Diagnostic("The link check is not saved.", "77a5eedfb632"));
        return CopyLinkInspection(item);
    }

    private static LinkInspectionReceipt CopyLinkInspection(LinkInspectionReceipt item) =>
        item with { HttpStatuses = [.. item.HttpStatuses], OpenedPath = [.. item.OpenedPath], Hops = [.. item.Hops] };

    public void RequireLinkPreviewRoute(string routeId, string revision)
    {
        var route = CurrentLinkRouteRevision(routeId);
        if (route is null || !route.Equals(revision, StringComparison.OrdinalIgnoreCase))
            throw new LinkInspectionRouteChangedException();
    }

    internal static void RequireFreshLinkInspection(LinkInspectionHandoff review, DateTimeOffset now)
    {
        if (review.ExpiresAt is { } expires && expires <= now) throw new LinkInspectionReferenceExpiredException();
    }

    public DownloadInput LinkInspectionInput(LinkInspectionHandoff review)
    {
        if (review.Reference is { } reference)
        {
            if (review.Target is not null || review.RouteId is not null || review.RouteRevision is not null)
                throw new FormatException(I18n.Diagnostic("Specify a forwarding reference or destination and route capture.", "3521eaa76580"));
            var protectedLink = DecodeInspectedLink(reference);
            review = new(protectedLink.Target, protectedLink.RouteId, protectedLink.RouteRevision)
            { FromProtectedReference = true, InspectionId = protectedLink.InspectionId, ExpiresAt = protectedLink.ExpiresAt };
        }
        if (review.Target is null || review.RouteId is null || review.RouteRevision is not { Length: 64 } revision || !revision.All(Uri.IsHexDigit))
            throw new FormatException(I18n.Diagnostic("Specify destination, route and revision from the link check.", "f78a4869dedb"));
        var address = LinkInspectionOrigin(review.Target);
        if ((review.RouteId == "local") != Services.Local(address) ||
            review.RouteId == DirectRoute || LinkScope(address) is not ("public" or "tor" or "local"))
            throw new FormatException(I18n.Diagnostic("The tested destination must fit the selected link route.", "3bea2e9ff224"));
        RequireFreshLinkInspection(review, DateTimeOffset.UtcNow);
        RequireLinkPreviewRoute(review.RouteId, revision);
        return new(address.AbsoluteUri) { LinkReview = review };
    }

    public async Task<object> QueueInspectedLink(LinkInspectionHandoff review, CancellationToken token)
    {
        var input = LinkInspectionInput(review);
        var draft = await PrepareDownload(input, token);
        var route = input.LinkReview!.RouteId;
        var selected = route == "local" ? PlanDownloads([draft])[0].SuggestedRoute : route;
        token.ThrowIfCancellationRequested();
        return QueuePreparedDownloads([draft], [selected], new(StartPaused: true));
    }

    private static string EncodeInspectedLink(LinkInspectionReference reference)
    {
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(reference, LinkReferenceJson);
        try { return Convert.ToBase64String(Storage.Protect(data, true)); }
        finally { CryptographicOperations.ZeroMemory(data); }
    }

    private static LinkInspectionReference DecodeInspectedLink(string encoded)
    {
        try
        {
            if (encoded.Length is 0 or > 65536) throw new FormatException();
            byte[] data = Storage.Protect(Convert.FromBase64String(encoded), false);
            try
            {
                var decoded = JsonSerializer.Deserialize<LinkInspectionReference>(data, Storage.Json);
                if (decoded is null || decoded.Purpose != LinkInspectionPurpose) throw new FormatException();
                if (decoded.ExpiresAt <= DateTimeOffset.UtcNow) throw new LinkInspectionReferenceExpiredException();
                return decoded;
            }
            finally { CryptographicOperations.ZeroMemory(data); }
        }
        catch (Exception error) when (error is FormatException or JsonException or Win32Exception)
        { throw new FormatException(I18n.Diagnostic("The forwarding reference has expired or is invalid. Check the link again.", "006c3eff34e8"), error); }
    }

    private string LinkRouteRevision(Profile? profile, string key) => Convert.ToHexStringLower(SHA256.HashData(profile is null
        ? Encoding.UTF8.GetBytes(key)
        : JsonSerializer.SerializeToUtf8Bytes(QueueRouteRevisionBasis(profile, key), Storage.Json)));

    private string? CurrentLinkRouteRevision(string route)
    {
        lock (gate)
        {
            if (route == "local") return LauncherEnabled ? null : LinkRouteRevision(null, "local");
            if (route == DirectRoute) return Candidates().Any(profile => profile is null) ? LinkRouteRevision(null, TransportKey(null, CoreFor(null))) : null;
            var selected = Candidates().OfType<Profile>().FirstOrDefault(profile => profile.Id == route);
            return selected is null ? null : LinkRouteRevision(selected, TransportKey(selected, CoreFor(selected)));
        }
    }

    internal static async Task<LinkPreview> InspectRedirects(HttpClient http, Uri origin, string route, CancellationToken ct,
        bool reportStops = false, bool sameOriginOnly = false, CancellationToken caller = default, Func<bool>? routeReady = null,
        bool redactTarget = false, bool keepTargetForHandoff = false)
    {
        HashSet<string> visited = new(StringComparer.Ordinal);
        List<string> hops = [];
        List<LinkRedirectStep> steps = [];
        var current = origin;
        try
        {
            for (int count = 0; count < 10; count++)
            {
                ct.ThrowIfCancellationRequested();
                if (routeReady is not null && !routeReady())
                    return Stop("route_changed", "The selected route has changed during the link check.");
                string address = current.GetLeftPart(UriPartial.Path) + current.Query;
                if (!visited.Add(address)) return Stop("redirect_loop", "The link contains a forwarding loop.");
                hops.Add(reportStops || redactTarget ? TraceAddress(current) : current.AbsoluteUri);
                using var request = new HttpRequestMessage(HttpMethod.Get, current);
                request.Options.Set(Transport.NoRedirect, true);
                long sentAt = Stopwatch.GetTimestamp();
                using var reply = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
                string mechanism = "final";
                var media = reply.Content.Headers.ContentType?.MediaType;
                Uri? next = null;
                int status = (int)reply.StatusCode;
                if (status is 301 or 302 or 303 or 307 or 308)
                {
                    mechanism = "http-location";
                    if (reply.Headers.Location is not Uri redirect || !Uri.TryCreate(current, redirect, out next))
                    {
                        RecordStep(null);
                        return Stop("invalid_destination", "The server does not report a valid forwarding destination.");
                    }
                }
                else if (reply.IsSuccessStatusCode && media is ("text/html" or "application/xhtml+xml") &&
                    reply.Content.Headers.ContentDisposition?.DispositionType != "attachment")
                {
                    await using var content = await reply.Content.ReadAsStreamAsync(ct);
                    var bytes = new byte[128 * 1024];
                    int length = await content.ReadAtLeastAsync(bytes, bytes.Length, false, ct);
                    if (MetaRefresh(Encoding.UTF8.GetString(bytes, 0, length)) is { } target)
                    {
                        mechanism = "html-meta-refresh";
                        if (!Uri.TryCreate(current, target, out next))
                        {
                            RecordStep(null);
                            return Stop("invalid_destination", "The page contains an invalid forwarding destination.");
                        }
                    }
                }

                if (next is null)
                {
                    RecordStep(null);
                    if (routeReady is not null && !routeReady())
                        return Stop("route_changed", "The selected route has changed during the link check.");
                    if (!reply.IsSuccessStatusCode) return Stop("http_error", $"The target reports HTTP {status}.");
                    var extension = Path.GetExtension(current.AbsolutePath).ToLowerInvariant();
                    bool download = reply.Content.Headers.ContentDisposition?.DispositionType == "attachment" ||
                        media is "application/octet-stream" or "application/x-bittorrent" or "application/x-nzb" or
                            "application/vnd.apple.mpegurl" or "application/x-mpegurl" or "application/dash+xml" ||
                        media?.StartsWith("video/", StringComparison.OrdinalIgnoreCase) == true ||
                        media?.StartsWith("audio/", StringComparison.OrdinalIgnoreCase) == true ||
                        extension is ".m3u8" or ".mpd" or ".torrent" || Usenet.IsNzbName(current.AbsolutePath);
                    return new(redactTarget && !keepTargetForHandoff ? "" : current.AbsoluteUri, media, download, [.. hops])
                    {
                        RouteId = route, Steps = [.. steps], ContentLength = reply.Content.Headers.ContentLength,
                        SafeTarget = TraceAddress(current), TargetRedacted = redactTarget
                    };
                }

                Uri destination;
                try { destination = WebUrl(next.AbsoluteUri); }
                catch (FormatException)
                {
                    RecordStep(null);
                    return Stop("invalid_destination", "The server reports an unsupported forwarding destination.");
                }
                RecordStep(destination);
                if (routeReady is not null && !routeReady())
                    return Stop("route_changed", "The selected route has changed during the link check.");
                if (destination.AbsoluteUri.Length > 16384 || LinkScope(current) != LinkScope(destination))
                    return Stop("scope_changed", "This forwarding switches between separate network areas or is too long.", destination);
                if (current.Scheme == "https" && destination.Scheme == "http" && !IsOnion(destination.IdnHost))
                    return Stop("tls_downgrade", "This forwarding would turn HTTPS off.", destination);
                if (LinkScope(current) == "local" && !SameLinkOrigin(origin, destination))
                    return Stop("local_service_changed", "Local redirects remain on the original service.", destination);
                if (sameOriginOnly && !SameLinkOrigin(origin, destination))
                    return Stop("origin_changed", "The check is limited to the original server and port.", destination);
                current = destination;

                void RecordStep(Uri? nextAddress) => steps.Add(new(status, TraceAddress(current), mechanism,
                    nextAddress is not null && !SameLinkOrigin(current, nextAddress), nextAddress is null ? null : TraceAddress(nextAddress),
                    Stopwatch.GetElapsedTime(sentAt).TotalMilliseconds));
            }
            return Stop("redirect_limit", "Too many redirects.");
        }
        catch (OperationCanceledException) when (reportStops && !caller.IsCancellationRequested)
        { return Stop("inspection_timeout", "The link check has reached its time limit."); }
        catch (RegexMatchTimeoutException) when (reportStops)
        { return Stop("markup_limit", "The HTML section could not be read within the check limit."); }
        catch (Exception error) when (reportStops && error is (HttpRequestException or IOException))
        { return Stop("connection_failed", "The connection failed during link checking."); }

        string TraceAddress(Uri address) => redactTarget ? LinkAuthority(address) : SafeLinkAddress(address);

        LinkPreview Stop(string code, string detail, Uri? rejected = null)
        {
            if (!reportStops) throw new IOException(detail);
            return new("", null, false, [.. hops])
            {
                RouteId = route, Steps = [.. steps], StopCode = code, StopDetail = detail,
                StoppedAt = TraceAddress(rejected ?? current), TargetRedacted = redactTarget
            };
        }
    }

    private static string SafeLinkAddress(Uri address)
    {
        string path = address.GetLeftPart(UriPartial.Path);
        return path.Length <= 1024 ? path : path[..1024] + "…";
    }

    private static bool SameLinkOrigin(Uri first, Uri next) => first.GetLeftPart(UriPartial.Authority)
        .Equals(next.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase);

    private static string LinkScope(Uri uri)
    {
        string host = uri.IdnHost.TrimEnd('.');
        if (IsOnion(host)) return "tor";
        if (IsI2p(host)) return "i2p";
        if (IPAddress.TryParse(host.Trim('[', ']'), out var ip)) return IsPublicTrackerAddress(ip) ? "public" : "local";
        return host.Contains('.') && !host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) &&
            !host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) &&
            !host.Equals("home.arpa", StringComparison.OrdinalIgnoreCase) &&
            !host.EndsWith(".home.arpa", StringComparison.OrdinalIgnoreCase) ? "public" : "local";
    }

    private static string? MetaRefresh(string html)
    {
        const string elements = @"<!--[\s\S]*?(?:-->|\z)|<(?<raw>script|style|template|noscript)\b[^>]*>[\s\S]*?(?:</\k<raw>\s*>|\z)|(?<meta><meta\b[^>]{1,2048}>)";
        foreach (Match tag in Regex.Matches(html, elements, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
            TimeSpan.FromMilliseconds(250)))
        {
            if (!tag.Groups["meta"].Success) continue;
            var attributes = Regex.Matches(tag.Value, """([a-z][a-z0-9-]*)\s*=\s*(?:"([^"]*)"|'([^']*)'|([^\s>]+))""",
                    RegexOptions.IgnoreCase).Cast<Match>().GroupBy(match => match.Groups[1].Value, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => WebUtility.HtmlDecode(
                    group.First().Groups.Cast<Group>().Skip(2).First(item => item.Success).Value), StringComparer.OrdinalIgnoreCase);
            if (attributes.GetValueOrDefault("http-equiv")?.Equals("refresh", StringComparison.OrdinalIgnoreCase) != true ||
                !attributes.TryGetValue("content", out var setting)) continue;
            var redirect = Regex.Match(setting, @"^\s*\d+(?:\.\d+)?\s*;\s*url\s*=\s*(.+?)\s*$", RegexOptions.IgnoreCase);
            if (redirect.Success) return redirect.Groups[1].Value.Trim('"', '\'');
        }
        return null;
    }
}
