using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record ProfileView(string Id, string Name, string Type, bool Enabled, int? Latency, string Health, string? ExitAddress,
    double? BytesPerSecond, string Country = "", int? JitterMs = null, double? MeasuredDownload = null, double? MeasuredUpload = null,
    string? SourceName = null, bool TorrentOnly = false, DateTimeOffset? TorrentVerifiedAt = null, bool PublicSource = false,
    string? ImportGroup = null, bool? FreeTier = null, bool ImportIndividually = false);
public sealed record EngineView(bool Started, Settings Settings, ProfileView[] Profiles, DownloadItem[] Jobs, string WaitingReason,
    Dictionary<string, RouteUsage> JobRouteUsage, string? QueueStopAfter = null)
{
    public bool Live { get; init; } = true;
}
public sealed record ProfileExport(string Name, string Extension, string Text);
public sealed record RouteChangeResult(int Reassigned);

public sealed partial class Engine : IAsyncDisposable
{
    public static IReadOnlyDictionary<string, string> Sources { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["thespeedx-http"] = "https://raw.githubusercontent.com/TheSpeedX/PROXY-List/master/http.txt",
        ["thespeedx-socks5"] = "https://raw.githubusercontent.com/TheSpeedX/PROXY-List/master/socks5.txt",
        ["stormsia-http"] = "https://raw.githubusercontent.com/stormsia/proxy-list/main/http.txt",
        ["stormsia-socks5"] = "https://raw.githubusercontent.com/stormsia/proxy-list/main/socks5.txt",
        ["gfpcom-socks5"] = "https://raw.githubusercontent.com/wiki/gfpcom/free-proxy-list/lists/socks5.txt",
        ["Hiddify · Patterniha"] = "https://raw.githubusercontent.com/patterniha/Free-Configs/refs/heads/main/configs.txt",
        ["Hiddify · Anonymous"] = "https://raw.githubusercontent.com/4n0nymou3/multi-proxy-config-fetcher/refs/heads/main/configs/proxy_configs.txt",
        ["Hiddify · Mahsa"] = "https://raw.githubusercontent.com/hiddify/hiddify-app/refs/heads/main/test.configs/mahsa",
        ["Hiddify · WARP & Psiphon"] = "https://raw.githubusercontent.com/hiddify/hiddify-app/refs/heads/main/test.configs/warp",
        ["Hiddify · Anonymous Serverless"] = "https://raw.githubusercontent.com/4n0nymou3/multi-proxy-config-fetcher/refs/heads/main/configs/hiddify/Anonymous_Serverless.jsonc"
    };
    private readonly object gate = new();
    private readonly State state;
    private readonly CancellationTokenSource lifetime = new();
    private CancellationTokenSource directPermission = new();
    private readonly Dictionary<string, Transfer> running = [];
    private readonly HashSet<string> individualStarts = [];
    private readonly Dictionary<string, Lease> transports = [];
    private readonly Dictionary<string, string?> eligibility = [];
    private readonly SemaphoreSlim probes = new(4);
    private readonly Dictionary<string, DateTimeOffset> hostBackoff;
    private readonly Task scheduler;
    private readonly bool allowLocalTestProxy;
    private readonly bool offlineFixture;
    private readonly AdaptiveRoutingFixture? adaptiveRoutingFixture;
    private readonly Func<IPEndPoint, CancellationToken, ValueTask<Stream>>? loopbackFixtureConnect;
    private bool BackgroundNetworkEnabled => !offlineFixture && !allowLocalTestProxy;
    private bool started;
    private readonly DownloadPacer downloadPacer = new();

    private sealed class Lease(Task<Transport> transport)
    {
        public Task<Transport> Transport { get; } = transport;
        public int Users { get; set; } = 1;
        public DateTime Idle { get; set; }
        public string? AdaptiveExit { get; set; }
        public DateTimeOffset AdaptiveExitCheckedAt { get; set; }
    }
    internal sealed record Transfer(string Host, string ProfileId, CancellationTokenSource Cancellation)
    {
        public required DownloadPacer Pacer { get; init; }
        public Torrent.TrackerSession TorrentTrackers { get; } = new();
        public TorrentTransferDiagnostics TorrentDiagnostics { get; } = new();
        public Ed2kTransferObservations? Ed2kObservations { get; set; }
        public GnutellaPeerAttempt? ActiveGnutellaPeer { get; set; }
        public HlsTransferProgress? HlsProgress { get; set; }
        public Dictionary<string, (long Bytes, string Peer, string Route)> TorrentFiles { get; } = [];
        public Dictionary<(string Endpoint, string Route), TorrentPeerStatus> TorrentPeers { get; } = [];
        public Task Task { get; set; } = Task.CompletedTask;
        public bool Reassign { get; set; }
        public bool AutomaticReassign { get; set; }
        public bool Restart { get; set; }
        public bool ManuallyStarted { get; init; }
        public bool StoppedBySchedule { get; set; }
        public string TransportRunId { get; } = Guid.NewGuid().ToString("N");
        public string? SelectedRouteLabel { get; init; }
        public DownloadTransportHop[] ConfiguredPath { get; set; } = [];
        public DownloadTransportHop[] OpenedPath { get; set; } = [];
        public DateTimeOffset? TransportReadyAt { get; set; }
        public DownloadTransportExit? ExitObservation { get; set; }
        public DownloadSecondaryTransport? SecondaryTransport { get; set; }
        public DateTimeOffset? ContentTransferStartedAt { get; set; }
        public bool CompletedLocally { get; set; }
        public long LastBytes { get; set; }
        public long NextSample { get; set; } = Stopwatch.GetTimestamp();
        public int SlowSamples { get; set; }
        public string? AccountName { get; init; }
        public int RouteLimit { get; init; }
        public int? AccountLimit { get; init; }
        public string? ExitAddress { get; set; }
        public string? LogProfileId { get; init; }
        public string? SecondaryProfileId { get; set; }
        public HashSet<string>? FillRoutes { get; set; }
        public bool UsesRoute(string id) => ProfileId == id || SecondaryProfileId == id || FillRoutes?.Contains(id) == true;
        public long? AdaptiveRequestStarted { get; set; }
        public DateTimeOffset? AdaptiveLastPayload { get; set; }
        public double AdaptiveSampleRate { get; set; }
        public double AdaptiveReferenceRate { get; set; }
        public long? AdaptiveFirstPayload { get; set; }
        public int AdaptiveConcurrentAtRequest { get; set; }
        public int? AdaptiveObservedConcurrent { get; set; }
        public HosterSignal AdaptiveSignalKind { get; set; }
        public bool AdaptiveFirstPayloadPending { get; set; } = true;
        public long AdaptiveBaseBytes { get; set; }
        public long AdaptivePayloadBytes;
        public long AdaptiveBytesAtSample { get; set; }
        public string? AdaptiveSignal { get; set; }
        public DateTimeOffset StartedAt { get; } = DateTimeOffset.UtcNow;
    }

    public Engine(bool autoStart) : this(autoStart, allowLocalTestProxy: false) { }

    private Engine(State snapshot)
    {
        state = snapshot;
        hostBackoff = new(state.HostRetryAfter, StringComparer.OrdinalIgnoreCase);
        offlineFixture = true;
        scheduler = Task.CompletedTask;
    }

    internal Engine(bool autoStart, bool allowLocalTestProxy, bool offlineFixture = false,
        Func<IPEndPoint, CancellationToken, ValueTask<Stream>>? loopbackFixtureConnect = null,
        AdaptiveRoutingFixture? adaptiveRoutingFixture = null, OpenI2pSeedSession? i2pSeedFixture = null)
    {
        if (!offlineFixture) OfflineTestGuard.RequireLive("Engine");
        if (loopbackFixtureConnect is not null && !offlineFixture)
            throw new ArgumentException(I18n.Diagnostic("An HTTP test stream is only allowed in the test engine.", "1319aea3a963"), nameof(loopbackFixtureConnect));
        if (adaptiveRoutingFixture is not null && (!offlineFixture || !allowLocalTestProxy))
            throw new ArgumentException(I18n.Diagnostic("Adaptive test transport is only allowed in the offline test engine.", "4b27158e7e1f"), nameof(adaptiveRoutingFixture));
        if (i2pSeedFixture is not null && !offlineFixture)
            throw new ArgumentException(I18n.Diagnostic("A SAM test transport is only allowed in the offline test engine.", "534209b7a682"), nameof(i2pSeedFixture));
        this.adaptiveRoutingFixture = adaptiveRoutingFixture;
        this.i2pSeedFixture = i2pSeedFixture;
        this.allowLocalTestProxy = allowLocalTestProxy;
        this.offlineFixture = offlineFixture;
        this.loopbackFixtureConnect = loopbackFixtureConnect;
        state = Storage.Read();
        RestoreContentGrants();
        ApplyScheduledDownloadLimit(DateTimeOffset.Now);
        ResetProbeSchedule();
        if (PruneRouteLog(DateTimeOffset.UtcNow)) Storage.Save(state);
        hostBackoff = state.HostRetryAfter = new(state.HostRetryAfter, StringComparer.OrdinalIgnoreCase);
        started = autoStart && !state.QueueHeld;
        foreach (var job in state.Jobs.Where(job => job.Archive?.Status is "waiting" or "running"))
            job.Archive = InterruptedArchive(job.Archive!);
        foreach (var job in state.Jobs.Where(job => job.Status == "Downloading"))
        {
            job.Status = "Paused";
            job.Error = "Previous run was finished.";
            if(job.Recording!=null && !job.BroadcastManualStop && job.BroadcastContinuationId==null)
            {
                job.BroadcastInterruption="restart";
                job.BroadcastInterruptedAt=DateTimeOffset.UtcNow;
            }
            if (job.Kind == "usenet") EndUsenetAttempt(job, "interrupted", null);
            if(job.Recording!=null && MatchesStagingName(job,job.File))
                RecoverRecordingStaging(job.File);
            if(HasRecordingPartial(job,job.File))job.Bytes=RecordingPartialBytes(job.File);
            else if (CanResumeHttp(job, job.File)) job.Bytes = job.HttpCommitted ?? new FileInfo(job.File).Length;
            else if (CanResumeFtp(job, job.File) || CanResumeHashedPeerFile(job, job.File))
                job.Bytes = new FileInfo(job.File).Length;
            else
            {
                job.Bytes = 0;
                if (!CanResumeTorrent(job, job.File) && !CanResumeEd2k(job, job.File) &&
                    !CanResumeUsenet(job, job.File) && job.File.Length > 0) DeletePartial(job.File);
            }
        }
        scheduler = offlineFixture && adaptiveRoutingFixture is null ? Task.CompletedTask : Task.Run(ScheduleAsync);
    }

    public EngineView Snapshot()
    {
        lock (gate) return new(started, CopySettings(),
            RankedProfiles().Select(profile => new ProfileView(profile.Id, profile.Name, profile.Type,
                profile.Enabled, profile.Latency, profile.Health == "Unchecked" ? Reason(profile) ?? profile.Health : profile.Health,
                RecentExit(profile), profile.BytesPerSecond, CountryOf(profile), profile.JitterMs,
                profile.MeasuredDownload, profile.MeasuredUpload, profile.SourceName, profile.TorrentOnly, profile.TorrentVerifiedAt,
                profile.PublicSource ?? profile.SourceName is not null, profile.ImportGroup,
                profile.FreeTier ?? (IsWarpLayer(profile) || profile.Type == "upstream/psiphon" ? true : null), profile.ImportIndividually)).ToArray(),
            state.Jobs.Select(SnapshotJob).ToArray(), WaitingReason(), DownloadUsage(), state.QueueStopAfter);
    }

    internal static EngineView SavedSnapshot()
    {
        var saved = Storage.Read();
        var profiles = saved.Profiles.Select(profile => new ProfileView(profile.Id, profile.Name, profile.Type, profile.Enabled,
            profile.Latency, profile.Health, null, profile.BytesPerSecond, CountryOf(profile), profile.JitterMs,
            profile.MeasuredDownload, profile.MeasuredUpload, profile.SourceName, profile.TorrentOnly, profile.TorrentVerifiedAt,
            profile.PublicSource ?? profile.SourceName is not null, profile.ImportGroup,
            profile.FreeTier ?? (IsWarpLayer(profile) || profile.Type == "upstream/psiphon" ? true : null), profile.ImportIndividually)).ToArray();
        return new(false, saved.Settings, profiles, saved.Jobs.Select(job => SnapshotJob(DescribeSavedJob(job))).ToArray(),
            "The transfer engine is switched off.", [], saved.QueueStopAfter) { Live = false };
    }

    private static DownloadItem SnapshotJob(DownloadItem job) => job with
    {
        MediaReceipt = null, ContentProof = null, TorrentData = null, TrackerOverride = null, ObservedTrackers = null, KnownTorrentFiles = null, NzbData = null,
        UsenetSources = null, UsenetMetrics = null, UsenetAttempts = null, GnutellaPeers = null, GnutellaMojitoLookups = null,
        Ed2kVerificationRuns = null, GnutellaAlternates = null, GnutellaDiscoveries = null, AresDownloadEvidence = null, I2pLastSeedRun = null, I2pDownloadRuns = null, TorrentVerificationRuns = null, ResumeTag = null,
        ResolvedAccountLink = null, FastTrackAttempts = null, FastTrackLookups = null, RouteHistory = [], DownloadTransportRuns = null,
        JobArchivePasswords = null, ArchiveInputNames = null, ArchiveRunOptions = null, Archive = job.Archive?.Copy(), ArchiveHistory = null,
        Plugin = null, ContentTags = job.ContentTags?.ToArray(), SearchDetails = job.SearchDetails?.Copy(), HlsMedia = job.HlsMedia?.Copy(), HlsAttempts = null
    };

    public object AddTor(int port)
    {
        if (port is < 1 or > 65535) throw new FormatException(I18n.Diagnostic("Invalid local Tor-SOCKS port.", "286792a2531f"));
        var id = $"tor-{port}";
        lock (gate)
        {
            var profile = state.Profiles.Find(item => item.Id == id);
            if (profile is null)
                state.Profiles.Add(new(id, $"Tor · {port}", "tor", $"socks5://127.0.0.1:{port}"));
            else { profile.Enabled = true; profile.Health = "Unchecked"; }
            Storage.Save(state);
        }
        return new { id, port };
    }

    public object DeleteOffline()
    {
        lock (gate)
        {
            var count = state.Profiles.RemoveAll(profile => profile.Health == "Not available" &&
                profile.Id != state.Settings.RelayProfile && profile.Id != state.Settings.LauncherVpnProfile && !running.Values.Any(transfer => transfer.ProfileId == profile.Id) &&
                !state.AppRoutes.Any(app => app.ProfileId == profile.Id));
            if (count > 0) Storage.Save(state);
            return new { removed = count };
        }
    }

    public RouteChangeResult Reassign(string? jobId)
    {
        lock (gate)
        {
            if (jobId is not null && !state.Jobs.Any(job => job.Id == jobId)) throw new FormatException(I18n.Diagnostic("Unknown download ID.", "0299654def61"));
            var routes = DownloadCandidates().ToArray();
            int requested = 0;
            foreach (var job in state.Jobs.Where(job => jobId is null || job.Id == jobId))
            {
                if (!running.TryGetValue(job.Id, out var active) || active.Cancellation.IsCancellationRequested ||
                    !routes.Any(route => CanSwitch(job, active, route))) continue;
                RecordDecision(job, "manual-reassign", "A change to another approved route was requested.", active.ProfileId);
                active.Reassign = true;
                active.Cancellation.Cancel();
                requested++;
            }
            return new(requested);
        }
    }

    private string WaitingReason()
    {
        var waiting = state.Jobs.Where(job => job.Status == "Waiting");
        if (!waiting.Any()) return "";
        if (started && individualStarts.Count == 0 && !WeeklyQueueAllows(DateTimeOffset.UtcNow))
            return "Wait for the next window in the weekly schedule.";
        if (!started) return "Waiting queue paused";
        if (state.QueueStopAfter is not null && !DispatchQueue().Any()) return "Wait for the job with stop mark";
        if (!DispatchQueue().Any() && waiting.All(job => job.NotBefore > DateTimeOffset.UtcNow))
            return $"Next planned start {waiting.Min(job => job.NotBefore)!.Value.ToLocalTime():g}";
        if (running.Count >= state.Settings.Parallel) return "Wait for free download places";
        var first = waiting.First();
        if (first.Kind == "ed2k" && !Ed2kAccess.CanDownload(state.Settings))
            return "Activate experimental eD2k downloads in the eD2k settings.";
        if (first.Kind == "gnutella" && !state.Settings.GnutellaEnabled)
            return "Activate Gnutella in the settings.";
        if (first.Kind == I2pTorrentKind && !state.I2p.TorrentEnabled)
            return "Under Settings › I2P, activate the local SAM port.";
        if (first.Kind != I2pTorrentKind && IsI2p(first.Host) && !state.I2p.Enabled)
            return "Under Settings › I2P, activate the local HTTP proxy.";
        var candidates = DownloadCandidates(includeI2p: IsI2p(first.Host)).ToArray();
        if (first.Kind == "torrent" && Torrent.RequiresUdp(TorrentDiscoveryMethods(first)) &&
            first.RequiredRoute != DirectRoute &&
            !candidates.Any(profile => profile is not null && Suitable(first, profile)))
            return "Wait for an approved UDP-capable torrent route";
        var detail = WaitingDispatch(first, candidates);
        return detail.Ready ? "Starting …" : detail.Detail;
    }

    public object Add(IEnumerable<string> inputs) => Enqueue(inputs, null);

    public object AddMetadataLink(string link, string kind)
    {
        _ = WebUrl(link);
        if (kind is not ("torrent" or "nzb" or "hls" or "dash")) throw new FormatException(I18n.Diagnostic("Unknown file type.", "75c1d7f669fa"));
        return Enqueue([link], null, kind);
    }

    private object Enqueue(IEnumerable<string> inputs, string? requiredRoute, string? kindOverride = null,
        Account? selected = null, string? searchSource = null, BroadcastRecording? recording = null,int? priority=null,
        DownloadItem? continuationParent=null,string? outputFolder=null,string? expectedChecksum=null)
    {
        var urls = inputs.Select(raw=>
        {
            if(TunerConfig.IsKind(kindOverride) && recording?.Route==TunerConfig.Route)
            {
                var target=TvLibrary.TunerEndpoint(recording.Source,recording.Station);
                if(raw!=target.Address.AbsoluteUri || kindOverride!=target.Kind)throw new FormatException(I18n.Diagnostic("Home network reception path has been changed.", "40f7e7532720"));
                return (Url:target.Address.AbsoluteUri,Host:target.Address.IdnHost,Kind:target.Kind,Key:target.Address.AbsoluteUri);
            }
            return ParseDownloadLink(raw);
        }).ToArray();
        if (urls.Length == 0) throw new FormatException(I18n.Diagnostic("At least one download link.", "91d870b84cc8"));
        string? checksum=ExpectedHash.Parse(expectedChecksum)?.Stored;
        if(checksum!=null&&urls.Length!=1)throw new FormatException(I18n.Diagnostic("A checksum belongs to exactly one file.", "4f6d07e9b8d0"));
        if (kindOverride is not (null or "torrent") && urls.Any(link => link.Kind == I2pTorrentKind))
            throw new FormatException(I18n.Diagnostic("An I2P magnet link must remain on its I2P route.", "ba32cc7c69f4"));
        lock (gate)
        {
            if (kindOverride is null && urls.Any(link => link.Kind == "youtube") &&
                (!state.YouTube.Enabled || selected is not null || requiredRoute == DirectRoute))
                throw new FormatException(I18n.Diagnostic("YouTube Downloads in Settings → Enable plugins and use a protected app route.", "4093b807ac33"));
            int duplicates = 0;
            int filtered = 0;
            List<DownloadItem> staged = [];
            var known = state.Jobs.Select(JobInputKey).ToHashSet(StringComparer.Ordinal);
            foreach (var (url, host, kind, key) in urls)
            {
                if (!known.Add(recording?.Identity ?? key)) { duplicates++; continue; }
                var id = Guid.NewGuid().ToString("N")[..12];
                var effectiveKind = kind == I2pTorrentKind && kindOverride == "torrent" ? kind : kindOverride ?? kind;
                if (effectiveKind == "nzb" && requiredRoute is null && !IsOnion(host))
                    effectiveKind = "usenet";
                bool auto = selected is null && requiredRoute is null && effectiveKind == "http" && !IsOverlayHost(host);
                var job = new DownloadItem(id, url, host)
                {
                    Kind = effectiveKind, AutoAccountEligible = auto, SearchSource = searchSource,
                    ExpectedChecksum=checksum,
                    Recording=recording, NotBefore=recording?.Start, HlsAudioLanguage=recording?.Route==TunerConfig.Route||
                        recording?.StreamSelection!=null?null:recording?.Track,
                    HlsAudioName=recording?.AudioName,
                    OutputFolder=outputFolder,
                    Priority=priority??0,
                    ContentCategory=recording==null?null:recording.Radio?ContentCategories.Music:ContentCategories.Television,
                    Status = effectiveKind == I2pTorrentKind ? "Paused" : "Waiting",
                    TorrentDiscovery = effectiveKind == "torrent" ? Torrent.Discovery(url) : null
                };
                if (MatchingDownloadLinkFilter(state.DownloadLinkFilters, host, url, TaskName(job)) is { Allow: false })
                { filtered++; continue; }
                if (effectiveKind == "usenet")
                {
                    var draft = new DownloadDraft(job, key);
                    var match = ResolvePackageRule(draft, new(), null);
                    job = ApplyBatchOptions(draft, match, staged.Count + 1, captureArchiveDefault: false);
                }
                staged.Add(job);
            }
            if(continuationParent!=null && staged.Count!=1)
                throw new FormatException(I18n.Diagnostic("The continuation was rejected by an existing order or link filter.", "719e333d69ea"));
            var eventsBefore=continuationParent==null?null:state.TaskEvents.ToArray();
            long sequenceBefore=state.TaskEventSequence;
            Profile?[]? routes = null;
            foreach (var job in staged)
            {
                if (selected is not null)
                {
                    ReserveFreeAttempt(selected, job.Host);
                    ApplyAccountChoice(job, new(selected, [], "manual-account"));
                }
                else if (requiredRoute is not null) ApplyAccountChoice(job, new(null, [], "manual-route", GuestRoute: requiredRoute));
                else if (job.AutoAccountEligible) ApplyAccountChoice(job, EvaluateAccount(job.Host, job.Url.StartsWith("https:", StringComparison.OrdinalIgnoreCase),
                    routes ??= DownloadCandidates().ToArray(), reserve: true));
                if (job.SelectionCode is string code)
                    RecordDecision(job, code, ChoiceText(code), job.RequiredRoute);
                state.Jobs.Add(job);
                TaskEvent(job, "created");
            }
            if(continuationParent==null)Storage.Save(state);
            else
            {
                var before=(continuationParent.Status,continuationParent.Error,continuationParent.BroadcastContinuationId);
                continuationParent.Status="Error";
                continuationParent.Error="Interrupted recording. Reception is continued in a further part.";
                continuationParent.BroadcastContinuationId=staged[0].Id;
                TaskEvent(continuationParent,"recording-continued");
                try{Storage.Save(state);}
                catch
                {
                    (continuationParent.Status,continuationParent.Error,continuationParent.BroadcastContinuationId)=before;
                    foreach(var created in staged)state.Jobs.Remove(created);
                    state.TaskEvents.Clear();state.TaskEvents.AddRange(eventsBefore!);state.TaskEventSequence=sequenceBefore;
                    throw;
                }
            }
            var added = staged.Select(job => job.Id).ToArray();
            return filtered == 0 ? new { added, duplicates } : (object)new { added, duplicates, filtered };
        }
    }

    private static (string Url, string Host, string Kind, string Key) ParseDownloadLink(string raw)
    {
        var link = raw.Trim();
        if (FastTrackSource.IsLink(link) || FastTrackLink.IsPreviewLink(link))
        {
            var file = FastTrackSource.Parse(link);
            return (Url: file.Link, Host: "fasttrack", Kind: "fasttrack", Key: file.Key);
        }
        if (link.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
            return Torrent.IsI2pMagnet(link)
                ? (link, "bittorrent.i2p", I2pTorrentKind, "magnet-i2p:" + Torrent.I2pMagnetId(link))
                : (link, "bittorrent", "torrent", "magnet:" + Torrent.MagnetId(link));
        if (link.StartsWith("ed2k://", StringComparison.OrdinalIgnoreCase))
        {
            var file = Ed2kTransfer.ReadSources(link).File;
            return (Url: link, Host: "ed2k", Kind: "ed2k", Key: Ed2kTransfer.Key(file));
        }
        if (link.StartsWith("gnutella://", StringComparison.OrdinalIgnoreCase))
        {
            var file = Gnutella.Parse(link);
            return (Url: file.Link, Host: "gnutella", Kind: "gnutella", Key: file.Key);
        }
        if (AresLink.IsLink(link))
        {
            var file = AresDownload.Describe(link);
            return (Url: link, Host: "ares", Kind: "ares", Key: AresKey(file));
        }
        if (Uri.TryCreate(link, UriKind.Absolute, out var candidate) && Ftp.Protocol(candidate.Scheme))
        {
            var ftp = Ftp.Parse(link);
            var address = new UriBuilder(ftp) { Fragment = "" }.Uri.AbsoluteUri;
            return (Url: address, Host: ftp.IdnHost, Kind: "ftp", Key: address);
        }
        var uri = WebUrl(link);
        if (CaptureLinks.Classify(link)?.Kind == "YouTube")
        {
            var source = YouTubeMedia.Normalize(link);
            return (Url: source, Host: "www.youtube.com", Kind: "youtube", Key: source);
        }
        var extension = Path.GetExtension(uri.AbsolutePath).ToLowerInvariant();
        var url = new UriBuilder(uri) { Fragment = "" }.Uri.AbsoluteUri;
        return (Url: url, Host: uri.IdnHost, Kind: extension == ".torrent" ? "torrent" : extension == ".m3u8" ? "hls" :
            extension == ".mpd" ? "dash" : Usenet.IsNzbName(uri.AbsolutePath) ? "nzb" : "http", Key: url);
    }

    public async Task<object> AddTorrentFiles(string[] files)
    {
        List<DownloadItem> parsed = [];
        foreach (var path in files)
        {
            using var file = File.OpenRead(path);
            var bytes = await Torrent.ReadBounded(file, Torrent.MaxMetadata, lifetime.Token);
            var job = PrepareMetadata(bytes, Path.GetFileName(path), torrent: true).Job;
            parsed.Add(job with { BatchDistinctExit = false, Status = job.Kind == I2pTorrentKind ? "Paused" : job.Status });
        }
        lock (gate)
        {
            var stored = state.Jobs.Select(job => (job.Kind, job.TorrentData)).ToHashSet();
            var added = parsed.Where(job => stored.Add((job.Kind, job.TorrentData))).ToArray();
            SaveTorrentAwareIntake(added, parsed);
            return new { added = added.Select(job => job.Id).ToArray(), duplicates = parsed.Count - added.Length };
        }
    }

    public ImportResult Import(IEnumerable<(string Data, string Name)> inputs, List<string>? errors = null, bool enabled = true,
        string? sourceName = null, ProfileImportGrouping? layout = null, string? sourceRegion = null, string? npvPassword = null) =>
        ImportProfiles(inputs, errors, enabled, sourceName, layout, sourceRegion, npvPassword);

    private ImportResult ImportProfiles(IEnumerable<(string Data, string Name)> inputs, List<string>? errors, bool enabled,
        string? sourceName, ProfileImportGrouping? layout, string? sourceRegion, string? npvPassword = null,
        Action<ImportResult>? saveWithSource = null)
    {
        errors ??= [];
        var parsed = ParseProfileInputs(inputs, errors, sourceName, layout, sourceRegion, npvPassword);
        lock (gate) return CommitProfileImport(parsed, NewProfileEntries(state.Profiles, parsed), errors, enabled, sourceName, saveWithSource);
    }

    private ImportResult CommitProfileImport(IReadOnlyList<Profile> parsed, Profile[] added, List<string> errors, bool enabled,
        string? sourceName, Action<ImportResult>? saveWithSource)
    {
        if (sourceName is not null)
            foreach (var profile in added) profile.SourceName = sourceName;
        foreach (var profile in added)
        {
            profile.Enabled = enabled && RegionAllows(profile);
            profile.DisabledByRegion = enabled && !profile.Enabled;
            profile.PublicSource = sourceName is not null;
            state.Profiles.Add(profile);
        }
        var result = new ImportResult(added.Length, parsed.Count - added.Length, errors)
        { AddedProfileIds = added.Select(profile => profile.Id).ToArray() };
        try
        {
            if (saveWithSource is not null) saveWithSource(result);
            else if (added.Length > 0) Storage.Save(state);
        }
        catch
        {
            if (added.Length > 0) state.Profiles.RemoveRange(state.Profiles.Count - added.Length, added.Length);
            throw;
        }
        return result;
    }

    private static Profile[] NewProfileEntries(IEnumerable<Profile> existing, IEnumerable<Profile> parsed)
    {
        var ids = existing.Select(profile => profile.Id).ToHashSet();
        var configurations = existing.Select(profile => (profile.Type, profile.Data)).ToHashSet();
        return parsed.Where(profile => ids.Add(profile.Id) && configurations.Add((profile.Type, profile.Data))).ToArray();
    }

    private static List<Profile> ParseProfileInputs(IEnumerable<(string Data, string Name)> inputs, List<string> errors,
        string? sourceName = null, ProfileImportGrouping? layout = null, string? sourceRegion = null, string? npvPassword = null)
    {
        List<Profile> parsed = [];
        foreach (var (data, name) in inputs)
        {
            try
            {
                var entries = Profiles.Parse(data, name, errors, npvPassword);
                foreach (var entry in entries)
                {
                    entry.ImportGroup = layout?.Group is { Length: > 0 } group ? group :
                        layout?.Individual != true && sourceName is null && entries.Count > 1 ? Path.GetFileName(name) : null;
                    entry.ImportIndividually = layout?.Individual == true;
                    entry.FreeTier = layout is not null && layout.FreeByFile.TryGetValue(name, out bool markedFree)
                        ? markedFree : sourceName is null ? null : true;
                    entry.SourceRegion = sourceRegion;
                }
                parsed.AddRange(entries);
            }
            catch (Exception error) when (error is FormatException or JsonException or InvalidOperationException or ArgumentException)
            { errors.Add($"{Path.GetFileName(name)}: {(error is FormatException ? error.Message : "Invalid profile file.")}"); }
        }
        return parsed;
    }

    public ProfileExport Export(string id, bool share)
    {
        lock (gate)
        {
            var profile = state.Profiles.Find(item => item.Id == id) ?? throw new FormatException(I18n.Diagnostic("Unknown profile ID.", "471c1dabc00e"));
            if (profile.Type == Transport.ChainProfileType)
                throw new FormatException(I18n.Diagnostic("Export your individual profiles for a tunnel chain.", "b08a268d6116"));
            if (share && profile.Share is not null) return new(profile.Name, profile.ShareExtension, profile.Share);
            if (!profile.Type.Contains('/')) return new(profile.Name, ".txt", profile.Data);
            var json = System.Text.Json.Nodes.JsonNode.Parse(profile.Data)!.AsObject();
            if (profile.Type == "upstream/juicity" && profile.JuicityUnderlayOverride is bool underlay)
                json["underlay"] = underlay;
            json["tag"] = profile.Name;
            var key = Transport.IsEndpoint(profile) ? "endpoints" : "outbounds";
            var wrapper = new System.Text.Json.Nodes.JsonObject { [key] = new System.Text.Json.Nodes.JsonArray(json) };
            return new(profile.Name, ".json", wrapper.ToJsonString(new JsonSerializerOptions(JsonSerializerOptions.Default)
                { WriteIndented = true }));
        }
    }

    public async Task<ImportResult> ImportFiles(string[] files, ProfileImportGrouping? layout = null, string? npvPassword = null)
    {
        List<(string, string)> contents = [];
        List<string> errors = [];
        List<ImportResult> bundles = [];
        foreach (var path in files)
        {
            try
            {
                using var stream = File.OpenRead(path);
                var text = Path.GetExtension(path).ToLowerInvariant() is ".npvt" or ".npvs" or ".npvo" or ".npv4"
                    ? await Npvt.ReadFile(stream, npvPassword, lifetime.Token)
                    : await Profiles.ReadAsync(stream, lifetime.Token);
                if (Path.GetExtension(path).Equals(".mtbundle", StringComparison.OrdinalIgnoreCase))
                    bundles.Add(ImportProfileBundle(text, layout?.Individual == true ? layout :
                        new(layout?.Group ?? Path.GetFileNameWithoutExtension(path), false, [])));
                else contents.Add((text, path));
            }
            catch (FormatException error) { errors.Add($"{Path.GetFileName(path)}: {error.Message}"); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or System.Text.DecoderFallbackException)
            { errors.Add($"{Path.GetFileName(path)} It could not be read. UTF-8 to 2 MiB is expected."); }
        }
        var imported = Import(contents, errors, layout: layout, npvPassword: npvPassword);
        foreach (var bundle in bundles) errors.AddRange(bundle.Errors);
        return new(imported.Added + bundles.Sum(bundle => bundle.Added),
            imported.Duplicates + bundles.Sum(bundle => bundle.Duplicates), errors)
        { AddedProfileIds = [.. imported.AddedProfileIds, .. bundles.SelectMany(bundle => bundle.AddedProfileIds)] };
    }

    public async Task<ImportResult> ImportSource(string url)
    {
        var preset = Sources.TryGetValue(url, out var resolved);
        if (preset) url = resolved!;
        var uri = WebUrl(url);
        if (uri.Scheme != "https" || uri.IdnHost != "raw.githubusercontent.com" || !uri.IsDefaultPort)
            throw new FormatException(I18n.Diagnostic("Specify an HTTPS-Raw URL from raw.githubusercontent.com.", "714dbff1dc9b"));
        var sourceName = Sources.FirstOrDefault(source => source.Value == uri.GetLeftPart(UriPartial.Path)).Key;
        if (sourceName?.StartsWith("Hiddify · ", StringComparison.Ordinal) == true)
            return await ImportHiddifySource(sourceName, uri);
        Lease lease;
        string key;
        CancellationTokenSource timeout;
        lock (gate)
        {
            var routes = Candidates().Where(profile => profile?.Type != "tor").ToArray();
            if (routes.Length == 0) throw new IOException(I18n.Diagnostic("Source import is waiting for an active connection. Profile files can be imported locally.", "3e6db0e15f19"));
            var profile = routes.FirstOrDefault(route => route is not null);
            var core = CoreFor(profile);
            key = TransportKey(profile, core);
            lease = Borrow(key, profile, core);
            timeout = profile is null ? CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, directPermission.Token)
                : CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        }
        try
        {
            using (timeout)
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(25));
                var transport = await lease.Transport.WaitAsync(timeout.Token);
                using var response = await transport.Client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                response.EnsureSuccessStatusCode();
                if (response.RequestMessage?.RequestUri?.IdnHost != "raw.githubusercontent.com")
                    throw new IOException(I18n.Diagnostic("GitHub source has redirected to another host.", "f38bd869826e"));
                await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
                var name = Path.GetFileName(uri.AbsolutePath);
                if (!preset) return Import([(await Profiles.ReadAsync(stream, timeout.Token), name)], enabled: false);

                byte[] prefix = new byte[65536];
                var count = await stream.ReadAtLeastAsync(prefix, prefix.Length, false, timeout.Token);
                var text = System.Text.Encoding.UTF8.GetString(prefix, 0, count);
                var rows = text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                var sample = rows.Take(count == prefix.Length ? Math.Max(0, rows.Length - 1) : rows.Length)
                    .Where(row => !row.StartsWith('#') && !row.StartsWith(';')).Distinct().Take(60);
                return Import([(string.Join('\n', sample), name)], enabled: false, sourceName: sourceName);
            }
        }
        finally { Return(key, lease, immediate: true); }
    }

    private Task<ImportResult> ImportHiddifySource(string name, Uri uri, bool activate = false, CancellationToken cancellation = default)
    {
        if (name is "Hiddify · WARP & Psiphon" or "Hiddify · Anonymous Serverless")
        {
            var message = name.EndsWith("Serverless", StringComparison.Ordinal)
                ? "Direct Serverless rules are not imported as a protected route."
                : "This combined WARP/psiphon source cannot be imported as a single output.";
            return Task.FromResult(new ImportResult(0, 0, [message]));
        }
        return ThroughService(uri, async (http, _, token) =>
        {
            async Task<string> Read(Uri link)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, link);
                request.Options.Set(Transport.NoRedirect, true);
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
                if (!response.IsSuccessStatusCode)
                    throw new IOException($"{I18n.Diagnostic("GitHub replies for profile source with HTTP", "fe292d7720bd")} {(int)response.StatusCode}.");
                await using var stream = await response.Content.ReadAsStreamAsync(token);
                return await Profiles.ReadAsync(stream, token);
            }
            var text = await Read(uri);
            if (name != "Hiddify · Mahsa") return Import([(text, name)], enabled: false, sourceName: name);
            var sources = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(line => Uri.TryCreate(line, UriKind.Absolute, out var link) ? link : null)
                .OfType<Uri>().Where(link => link.Scheme == "https" && link.IsDefaultPort &&
                    link.IdnHost == "raw.githubusercontent.com" && link.UserInfo.Length == 0 &&
                    link.Query.Length == 0 && link.AbsolutePath != uri.AbsolutePath).DistinctBy(link => link.AbsolutePath).Take(8).ToArray();
            List<(string Text, string Name)> inputs = [];
            List<string> errors = [];
            foreach (var link in sources)
            {
                try { inputs.Add((await Read(link), name)); }
                catch (Exception error) when (error is IOException or HttpRequestException or FormatException)
                { errors.Add(error is IOException ? error.Message : "Mahsa partial source could not be loaded."); }
            }
            var result = Import(inputs, enabled: activate, sourceName: name, sourceRegion: "ir");
            if (sources.Length == 0) errors.Add("No supported GitHub subsources found in the Mahsa profile.");
            result.Errors.AddRange(errors);
            return result;
        }, cancellation, timeLimit: TimeSpan.FromSeconds(75));
    }

    public object ProfileAction(string id, string action)
    {
        lock (gate)
        {
            var profile = state.Profiles.Find(profile => profile.Id == id) ?? throw new FormatException(I18n.Diagnostic("Unknown profile ID.", "471c1dabc00e"));
            switch (action)
            {
                case "enable": profile.Enabled = true; profile.DisabledByRegion = false; profile.Health = "Unchecked"; profile.Latency = null; break;
                case "disable":
                    profile.Enabled = false;
                    profile.TorrentOnly = false;
                    profile.DisabledByRegion = false;
                    StopProfileTraffic(profile);
                    break;
                case "remove":
                    if (id == state.Settings.LauncherVpnProfile)
                        throw new FormatException(I18n.Diagnostic("First, choose another launcher VPN.", "125279a8baf0"));
                    if (state.AppRoutes.Any(app => app.ProfileId == id))
                        throw new FormatException(I18n.Diagnostic("The profile is still assigned to a Windows app.", "8aa1eeb06e84"));
                    if (running.Values.Any(transfer => transfer.UsesRoute(id)))
                        throw new FormatException(I18n.Diagnostic("The profile has active downloads.", "a8245bebaa38"));
                    state.Profiles.Remove(profile);
                    eligibility.Remove(id);
                    break;
            }
            if (id == state.Settings.LauncherVpnProfile && action is "enable" or "disable") ResetLauncher();
            Storage.Save(state);
            return new { id, action };
        }
    }

    private void StopProfileTraffic(Profile profile)
    {
        foreach (var assignment in state.AppRoutes.Where(entry => entry.ProfileId == profile.Id))
        {
            if (gateways.TryGetValue(assignment.Id, out var gateway)) gateway.CloseConnections();
            CancelAppWfpRelay(assignment.Id);
        }
        foreach (var transfer in running.Values.Where(transfer => transfer.UsesRoute(profile.Id)))
            transfer.Cancellation.Cancel();
        if (state.Tor.UpstreamRoute == profile.Id) StopPortableTor();
    }

    public object ProfileCountry(string id, string country)
    {
        var code = RouteRegions.ValidateCountry(country);
        lock (gate)
        {
            var profile = state.Profiles.Find(item => item.Id == id) ?? throw new FormatException(I18n.Diagnostic("Unknown profile ID.", "471c1dabc00e"));
            profile.Country = code.Length == 0 ? null : code;
            Storage.Save(state);
            return new { id, country = CountryOf(profile) };
        }
    }

    public RouteServiceChoice RenameProfile(string id, string name)
    {
        name = name.Trim();
        if (name.Length is < 1 or > 120 || name.Any(char.IsControl))
            throw new FormatException(I18n.Diagnostic("The profile name needs 1 to 120 characters without control signs.", "08d87f0ffb5d"));
        lock (gate)
        {
            var profile = state.Profiles.Find(item => item.Id == id) ?? throw new FormatException(I18n.Diagnostic("Unknown profile ID.", "471c1dabc00e"));
            var previous = (profile.Name, profile.Country);
            if (profile.Country is null && RouteRegions.Infer(profile.Name) is { Length: > 0 } country)
                profile.Country = country;
            profile.Name = name;
            try { Storage.Save(state); }
            catch { (profile.Name, profile.Country) = previous; throw; }
            return new(id, profile.Name);
        }
    }

    private static string CountryOf(Profile profile) => profile.Country ?? RouteRegions.Infer(profile.Name);

    private IEnumerable<Profile?> OrderForDestination(Profile?[] routes, string host)
    {
        var local = state.Settings.RoutingRegion;
        var preference = local != "other" && host.EndsWith("." + local, StringComparison.OrdinalIgnoreCase)
            ? local : state.Settings.PreferredCountry;
        if (preference.Length == 0 && state.Settings.RouteGoal is not ("spread" or "stable" or "streaming")) return routes;
        var ordered = routes.OrderBy(profile => profile is null ? 0 : preference.Length != 0 && CountryOf(profile) == preference ? 1 : 2);
        return state.Settings.RouteGoal == "spread"
            ? ordered.ThenBy(profile => profile is not null && routes.Where(item => item is not null).Take(3).Contains(profile)
                ? RouteHash(host, profile.Id) : uint.MaxValue)
            : state.Settings.RouteGoal is "stable" or "streaming"
                ? ordered.ThenBy(profile => profile?.Id == lastSuccessfulRoutes.GetValueOrDefault(host) ? 0 : 1) : ordered;
    }

    public object EnableHealthy()
    {
        lock (gate)
        {
            var enable = state.Profiles.Where(profile => !profile.Enabled && profile.Health == "Reachable").ToArray();
            foreach (var profile in enable) profile.Enabled = true;
            if (enable.Length > 0) Storage.Save(state);
            return new { enabled = enable.Length };
        }
    }

    public Task<object> Probe(string? id, bool exitAddress = false, bool activeOnly = false) =>
        ProbeProfiles(id is null ? null : [id], exitAddress: exitAddress, activeOnly: activeOnly);

    public Task<object> ProbeProfiles(string[]? ids, bool speed = false, bool exitAddress = false, bool activeOnly = false,
        CancellationToken cancellation = default) => ProbeProfilesCore(ids, speed, exitAddress, activeOnly, cancellation, null);

    private async Task<object> ProbeProfilesCore(string[]? ids, bool speed, bool exitAddress, bool activeOnly,
        CancellationToken cancellation, System.Collections.Concurrent.ConcurrentDictionary<string, bool>? exitResults)
    {
        bool checkWindows;
        lock (gate) checkWindows = !activeOnly && LauncherEnabled && !launcherReady;
        if (checkWindows) await CheckLauncherVpn(cancellation);
        Profile[] profiles;
        string url, core, xray, toolsFolder;
        int bytes;
        bool measureJitter;
        lock (gate)
        {
            HashSet<string>? selected = ids?.ToHashSet();
            IEnumerable<Profile> available = state.Profiles;
            if (state.Settings.LauncherVpnProfile == LauncherWindowsVpn && launcherReady)
                available = available.Append(windowsLauncher);
            profiles = available.Where(profile => (selected is null || selected.Contains(profile.Id)) &&
                (LauncherAllows(profile) || IsLauncherDownloadRoute(profile)) &&
                (!activeOnly || profile.Enabled && AllowsProtocol(profile) && ManagedTorReady(profile))).ToArray();
            if (selected is not null && profiles.Length == 0) throw new FormatException(I18n.Diagnostic("The selected profiles cannot be checked at this time.", "4dbcf76657aa"));
            url = exitAddress ? IpFour.AbsoluteUri : state.Settings.ProbeUrl;
            core = state.Settings.CorePath;
            xray = state.Settings.XrayPath;
            toolsFolder = state.Settings.ProtocolToolsPath;
            measureJitter = !exitAddress && state.Settings.RouteGoal is "gaming" or "streaming";
            bytes = state.Settings.SpeedProbeMiB * 1024 * 1024;
        }
        using var run = CancellationTokenSource.CreateLinkedTokenSource(cancellation, lifetime.Token);
        var speedErrors = new System.Collections.Concurrent.ConcurrentDictionary<string, string>();
        await Parallel.ForEachAsync(profiles, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = run.Token },
            async (profile, token) =>
            {
                await probes.WaitAsync(token);
                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(profile.Type == Transport.ChainProfileType ? 80 : 30));
                    var timer = Stopwatch.StartNew();
                    int? latency = null;
                    int? jitter = null;
                    string? ip = null;
                    double? download = null;
                    string health;
                    Lease? lease = null;
                    var executable = profile.Type.Split('/', 2)[0] switch { "xray" => xray, "upstream" => toolsFolder, _ => core };
                    var key = TransportKey(profile, executable);
                    try
                    {
                        lock (gate) lease = Borrow(key, profile, executable);
                        var transport = await lease.Transport.WaitAsync(timeout.Token);
                        using var response = await transport.Client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                        health = response.IsSuccessStatusCode ? "Reachable" : $"HTTP {(int)response.StatusCode}";
                        if (response.IsSuccessStatusCode) latency = (int)timer.ElapsedMilliseconds;
                        if (measureJitter && response.IsSuccessStatusCode)
                        {
                            int[] samples = new int[3];
                            for (var i = 0; i < samples.Length; i++)
                            {
                                timer.Restart();
                                using var sample = await transport.Client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                                if (!sample.IsSuccessStatusCode) throw new IOException(I18n.Diagnostic("Jitter measurement incomplete.", "2d1b653efcda"));
                                samples[i] = (int)timer.ElapsedMilliseconds;
                            }
                            jitter = (Math.Abs(samples[2] - samples[1]) + Math.Abs(samples[1] - samples[0])) / 2;
                            latency = samples.Order().ElementAt(1);
                        }
                        if (exitAddress && response.IsSuccessStatusCode)
                        {
                            await using var body = await response.Content.ReadAsStreamAsync(timeout.Token);
                            var bytes = await Torrent.ReadBounded(body, 128, timeout.Token);
                            if (!IPAddress.TryParse(System.Text.Encoding.ASCII.GetString(bytes).Trim(), out var address))
                                throw new IOException(I18n.Diagnostic("IP verification service did not provide an IP address.", "b7c50b8fba99"));
                            ip = address.IsIPv4MappedToIPv6 ? address.MapToIPv4().ToString() : address.ToString();
                        }
                        if (speed && response.IsSuccessStatusCode)
                        {
                            response.Dispose();
                            try
                            {
                                await speedProbes.WaitAsync(token);
                                try
                                {
                                    using var speedTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                                    speedTimeout.CancelAfter(TimeSpan.FromSeconds(25));
                                    download = await SpeedRequest(transport.Client, false, bytes, speedTimeout.Token);
                                }
                                finally { speedProbes.Release(); }
                            }
                            catch (Exception error) when (error is IOException or HttpRequestException ||
                                error is OperationCanceledException && !token.IsCancellationRequested)
                            { speedErrors[profile.Id] = "Speed not measured."; }
                        }
                    }
                    catch (Exception error) when (error is IOException or HttpRequestException or OperationCanceledException or System.ComponentModel.Win32Exception)
                    { health = error is IOException ? error.Message : "Not available"; }
                    finally { if (lease is not null) Return(key, lease, immediate: true); }
                    token.ThrowIfCancellationRequested();
                    lock (gate)
                    {
                        if (!exitAddress) { profile.Latency = latency; profile.Health = health; }
                        if (speed) profile.MeasuredDownload = download;
                        if (measureJitter) profile.JitterMs = jitter;
                        if (exitAddress)
                        {
                            profile.ExitAddress = ip;
                            profile.ExitCheckedAt = ip is null ? null : DateTimeOffset.UtcNow;
                            if (exitResults is not null) exitResults[profile.Id] = ip is not null;
                        }
                    }
                }
                finally { probes.Release(); }
            });
        lock (gate)
        {
            Storage.Save(state);
            return profiles.Select(profile => new { profile.Id, profile.Name, profile.Health, profile.Latency, profile.JitterMs,
                profile.ExitAddress, profile.MeasuredDownload, SpeedError = speedErrors.GetValueOrDefault(profile.Id) }).ToArray();
        }
    }

    public object Configure(Settings settings)
    {
        lock (gate)
        {
            var current = state.Settings;
            ValidateSettings(settings, current);
            bool changeAppVpnFallback = current.AppVpnFallback != settings.AppVpnFallback;
            bool changeLauncherTransport = LauncherEnabled && (current.CorePath != settings.CorePath ||
                current.XrayPath != settings.XrayPath || current.ProtocolToolsPath != settings.ProtocolToolsPath ||
                current.TunnelDnsAddress != settings.TunnelDnsAddress || current.TunnelDnsName != settings.TunnelDnsName ||
                !current.EndpointAddresses.OrderBy(pair => pair.Key).SequenceEqual(settings.EndpointAddresses.OrderBy(pair => pair.Key)));
            current.Folder = Path.GetFullPath(settings.Folder);
            current.Parallel = settings.Parallel;
            current.PerHost = settings.PerHost;
            if (current.Direct && !settings.Direct)
            {
                directPermission.Cancel();
                directPermission.Dispose();
                directPermission = new();
                foreach (var (id, active) in running.Where(entry => entry.Value.ProfileId == DirectRoute))
                    if (state.Jobs.Find(job => job.Id == id)?.RequiredRoute != DirectRoute)
                        active.Cancellation.Cancel();
            }
            current.Direct = settings.Direct;
            current.ProbeUrl = settings.ProbeUrl;
            current.CorePath = settings.CorePath;
            current.XrayPath = settings.XrayPath;
            current.ProtocolToolsPath = settings.ProtocolToolsPath;
            if (current.RelayProfile != settings.RelayProfile ||
                !current.EndpointAddresses.OrderBy(pair => pair.Key).SequenceEqual(settings.EndpointAddresses.OrderBy(pair => pair.Key)))
                foreach (var profile in state.Profiles) { profile.ExitAddress = null; profile.ExitCheckedAt = null; }
            current.RelayProfile = settings.RelayProfile;
            current.SlowKiB = settings.SlowKiB;
            current.DownloadLimitKiB = settings.DownloadLimitKiB;
            current.WeeklyPauseTransfers = settings.WeeklyPauseTransfers;
            current.FileCollision = settings.FileCollision;
            current.HlsMaximumHeight = settings.HlsMaximumHeight;
            current.HlsSegmentRetries = settings.HlsSegmentRetries;
            current.HlsConnections = settings.HlsConnections;
            current.HttpConnections = settings.HttpConnections;
            current.HlsLiveMinutes = settings.HlsLiveMinutes;
            current.HlsFfmpegPath = settings.HlsFfmpegPath?.Trim() ?? "";
            current.HttpDownloadUserAgent = settings.HttpDownloadUserAgent.Trim();
            current.HttpDownloadHeaders = settings.HttpDownloadHeaders?.Trim() ?? "";
            current.HttpCertificateExceptionOrigins = HttpCertificateExceptions.Normalize(settings.HttpCertificateExceptionOrigins);
            current.HttpUseServerFileTime = settings.HttpUseServerFileTime;
            ApplyScheduledDownloadLimit(DateTimeOffset.Now);
            current.TunnelDnsAddress = settings.TunnelDnsAddress;
            current.TunnelDnsName = settings.TunnelDnsName;
            current.HttpResume = settings.HttpResume;
            current.AutoAccounts = settings.AutoAccounts;
            current.ClipboardSuggestions = settings.ClipboardSuggestions;
            current.TorrentPeers = settings.TorrentPeers;
            current.TorrentDhtMaintenance = settings.TorrentDhtMaintenance;
            current.TorrentRequestWindow = settings.TorrentRequestWindow;
            current.TorrentAutoSeedMinutes = settings.TorrentAutoSeedMinutes;
            current.TorrentAutoSeedUploadKiB = settings.TorrentAutoSeedUploadKiB;
            current.TorrentAutoSeedRatioPercent = settings.TorrentAutoSeedRatioPercent;
            if (current.TorrentIncomingPeers && (!settings.TorrentIncomingPeers ||
                current.TorrentIncomingRoute != settings.TorrentIncomingRoute))
                foreach (var seed in torrentSeeds.Values)
                    if (seed.I2p is null) seed.Cancellation.Cancel();
            current.TorrentIncomingPeers = settings.TorrentIncomingPeers;
            current.TorrentIncomingRoute = settings.TorrentIncomingRoute ?? "";
            current.TorrentDht = settings.TorrentDht;
            current.TorrentUdpTrackers = settings.TorrentUdpTrackers;
            current.TorrentPeerExchange = settings.TorrentPeerExchange;
            current.TorrentUtp = settings.TorrentUtp;
            if(current.Ed2kAccess!=settings.Ed2kAccess || current.Ed2kDownloads!=settings.Ed2kDownloads ||
               current.Ed2kUseHostVpn!=settings.Ed2kUseHostVpn || current.Ed2kServers!=settings.Ed2kServers ||
               current.Ed2kKadNodes!=settings.Ed2kKadNodes)CancelEd2kSearches();
            if (current.Ed2kUseHostVpn != settings.Ed2kUseHostVpn || current.Ed2kDownloads && !settings.Ed2kDownloads ||
                Ed2kAccess.CanDownload(current) && (!Ed2kAccess.CanDownload(settings) ||
                    Ed2kAccess.Read(current).ResolveServers!=Ed2kAccess.Read(settings).ResolveServers ||
                    Ed2kAccess.Read(current).ResolveKad!=Ed2kAccess.Read(settings).ResolveKad))
                foreach (var job in state.Jobs.Where(item => item.Kind == "ed2k"))
                    if (running.TryGetValue(job.Id, out var ed2kTransfer))
                    {
                        ed2kTransfer.Reassign = true;
                        ed2kTransfer.Cancellation.Cancel();
                    }
            current.Ed2kDownloads = settings.Ed2kDownloads;
            current.Ed2kAccess=Ed2kAccess.Read(settings);
            current.Ed2kUseHostVpn = settings.Ed2kUseHostVpn;
            current.Ed2kServers = settings.Ed2kServers ?? "";
            current.Ed2kKadNodes = settings.Ed2kKadNodes ?? "";
            current.MediaSearchSources = (settings.MediaSearchSources ?? []).ToArray();
            current.FtpResume = settings.FtpResume;
            current.TorrentExtraTrackers = Torrent.ValidateAdditionalTrackers(settings.TorrentExtraTrackers ?? [])
                .Select(uri => uri.AbsoluteUri).ToArray();
            torrentPolicyCache = null;
            bool changeTorrentLayers = current.TorrentAllowWarp != settings.TorrentAllowWarp ||
                current.TorrentAllowPsiphon != settings.TorrentAllowPsiphon;
            current.TorrentAllowWarp = settings.TorrentAllowWarp;
            current.TorrentAllowPsiphon = settings.TorrentAllowPsiphon;
            if (changeTorrentLayers)
            {
                foreach (var job in state.Jobs.Where(job => job.Kind == "torrent"))
                {
                    if (!running.TryGetValue(job.Id, out var active)) continue;
                    if (state.Profiles.Any(profile => (profile.Id == active.ProfileId || profile.Id == active.SecondaryProfileId) &&
                        !TorrentLayersAllowed(current, profile))) active.Cancellation.Cancel();
                }
            }
            current.TorrentFavorites = [.. settings.TorrentFavorites.Distinct()];
            current.NzbFavorites = [.. settings.NzbFavorites.Distinct()];
            current.FileSharingFavorites = [.. settings.FileSharingFavorites.Distinct()];
            current.DefaultNzbClient = settings.DefaultNzbClient;
            current.UsenetPar2Repair = settings.UsenetPar2Repair;
            current.UsenetConnections = settings.UsenetConnections;
            NotifyNewsSlots();
            bool changedRegion = current.RoutingRegionConfirmed != settings.RoutingRegionConfirmed ||
                current.RoutingRegion != settings.RoutingRegion;
            current.RoutingRegion = settings.RoutingRegion;
            current.RoutingRegionConfirmed = settings.RoutingRegionConfirmed;
            if (changedRegion)
                foreach (var profile in state.Profiles.Where(profile => profile.SourceRegion is not null))
                {
                    if (!RegionAllows(profile) && (profile.Enabled || profile.TorrentOnly))
                    {
                        profile.Enabled = false;
                        profile.DisabledByRegion = true;
                        profile.TorrentOnly = false;
                        StopProfileTraffic(profile);
                        if (profile.Id == current.LauncherVpnProfile) ResetLauncher();
                    }
                    else if (RegionAllows(profile) && profile.DisabledByRegion)
                    {
                        profile.DisabledByRegion = false;
                        profile.Enabled = true;
                        if (profile.Id == current.LauncherVpnProfile) ResetLauncher();
                    }
                }
            current.PreferredCountry = RouteRegions.ValidateCountry(settings.PreferredCountry);
            current.RouteGoal = settings.RouteGoal;
            current.RouteRetryMode = settings.RouteRetryMode;
            current.RouteRetryCountries = ParseRetryCountries(string.Join(",", settings.RouteRetryCountries));
            current.RouteRetryLimit = settings.RouteRetryLimit;
            bool changeSchedule = current.ProbeIntervalMinutes != settings.ProbeIntervalMinutes ||
                current.SpeedProbeIntervalMinutes != settings.SpeedProbeIntervalMinutes || current.SpeedProbeMiB != settings.SpeedProbeMiB;
            current.ProbeIntervalMinutes = settings.ProbeIntervalMinutes;
            current.SpeedProbeIntervalMinutes = settings.SpeedProbeIntervalMinutes;
            current.SpeedProbeMiB = settings.SpeedProbeMiB;
            if (changeSchedule) ResetProbeSchedule();
            current.ProtocolFilter = settings.ProtocolFilter.Trim();
            current.SubscriptionUserAgent = settings.SubscriptionUserAgent.Trim();
            current.SubscriptionDeviceId = settings.SubscriptionDeviceId;
            current.RouteLogging = settings.RouteLogging;
            PruneRouteLog(DateTimeOffset.UtcNow);
            current.HostLimits = new(settings.HostLimits, StringComparer.OrdinalIgnoreCase);
            current.EndpointAddresses = new(settings.EndpointAddresses, StringComparer.OrdinalIgnoreCase);
            current.AppVpnFallback = settings.AppVpnFallback;
            eligibility.Clear();
            InvalidateRouteServices();
            if (changeAppVpnFallback) CancelAllRouteTraffic();
            if (changeLauncherTransport || changeAppVpnFallback) ResetLauncher();
            foreach (var profile in state.Profiles.Where(profile => profile.Health.Contains("Endpoint IP", StringComparison.Ordinal) ||
                profile.Health.Contains("Relay", StringComparison.Ordinal)))
                profile.Health = "Unchecked";
            Storage.Save(state);
            return new { saved = true };
        }
    }

    public Settings GetSettings()
    {
        lock (gate) return CopySettings();
    }

    private Settings CopySettings() => state.Settings with
    {
        Bandwidth = state.Settings.Bandwidth with { Rules = [.. state.Settings.Bandwidth.Rules ?? []] },
        DisabledNetworkActions = [.. state.Settings.DisabledNetworkActions],
        DirectServices = [.. state.Settings.DirectServices],
        TorrentFavorites = [.. state.Settings.TorrentFavorites],
        TorrentExtraTrackers = [.. (state.Settings.TorrentExtraTrackers ?? [])],
        NzbFavorites = [.. state.Settings.NzbFavorites],
        FileSharingFavorites = [.. state.Settings.FileSharingFavorites],
        HostLimits = new(state.Settings.HostLimits, StringComparer.OrdinalIgnoreCase),
        RouteRetryCountries = [.. state.Settings.RouteRetryCountries],
        EndpointAddresses = new(state.Settings.EndpointAddresses, StringComparer.OrdinalIgnoreCase)
    };

    private static void ValidateSettings(Settings settings, Settings previous)
    {
        _ = Ed2kDiscovery.Endpoints(settings.Ed2kServers, "eD2k-Server");
        _ = Ed2kDiscovery.Endpoints(settings.Ed2kKadNodes, "Kad-Startknoten");
        if (settings.MediaSearchSources is { } sources &&
            (sources.Length > 32 || sources.Any(source => source is null || source.Length > 2048 ||
                !Uri.TryCreate(source.Replace("{title}", "title"), UriKind.Absolute, out var uri) ||
                uri.Scheme != Uri.UriSchemeHttps || uri.UserInfo.Length != 0)))
            throw new FormatException(I18n.Diagnostic("Media search sources need HTTPS and must not contain access data.", "9493893ae9c0"));
        if (settings.RouteLogging is not ("off" or "counts" or "links"))
            throw new FormatException(I18n.Diagnostic("Unknown setting for the connection protocol.", "0024881a4992"));
        if (!RouteGoals.Contains(settings.RouteGoal) || settings.ProbeIntervalMinutes is < 0 or > 1440 ||
            settings.SpeedProbeIntervalMinutes is < 0 or > 1440 || settings.SpeedProbeMiB is < 1 or > 50 ||
            settings.ProtocolFilter.Length > 512 || settings.ProtocolFilter.Any(char.IsControl) ||
            settings.SubscriptionUserAgent.Length > 200 || settings.SubscriptionUserAgent.Any(ch => ch is < ' ' or > '~'))
            throw new FormatException(I18n.Diagnostic("Automatic profile, test interval, protocol filter or user agent invalid.", "33882d0aabd9"));
        if (!RouteRegions.LocalRegions.Any(region => region.Code == settings.RoutingRegion))
            throw new FormatException(I18n.Diagnostic("Unknown routing region.", "38fab3221aa6"));
        _ = RouteRegions.ValidateCountry(settings.PreferredCountry);
        if (!RouteRetryModes.Contains(settings.RouteRetryMode) || settings.RouteRetryLimit is < 0 or > 20 ||
            ParseRetryCountries(string.Join(",", settings.RouteRetryCountries)).Length > 32)
            throw new FormatException(I18n.Diagnostic("Choose up to 32 countries and 0 to 20 reps.", "b098c192b3f3"));
        if (settings.SlowKiB is < 0 or > 100000) throw new FormatException(I18n.Diagnostic("Minimum speed must be between 0 and 100,000 KiB/s.", "328fa91e4418"));
        ValidateDownloadLimit(settings.DownloadLimitKiB);
        ValidateDestinationPolicy(settings.FileCollision);
        if (settings.HlsMaximumHeight is < 0 or > 8640) throw new FormatException(I18n.Diagnostic("The HLS resolution limit shall be between 0 and 8640 pixels.", "6eb0327d42d8"));
        if (settings.HlsSegmentRetries is < 0 or > 10) throw new FormatException(I18n.Diagnostic("For HLS, 0 to 10 segment repeats are possible.", "dfa10a93bc34"));
        if (settings.HlsConnections is < 1 or > 8) throw new FormatException(I18n.Diagnostic("For HLS, 1 to 8 compounds are possible.", "7a2b5e77a095"));
        if (settings.HttpConnections is < 1 or > 8) throw new FormatException(I18n.Diagnostic("For HTTP, 1 to 8 connections are possible.", "81ff473c2382"));
        if (settings.UsenetConnections is < 1 or > 8) throw new FormatException(I18n.Diagnostic("For Usenet, 1 to 8 connections are possible.", "3583d055772d"));
        if (settings.HlsLiveMinutes is < 0 or > 1440) throw new FormatException(I18n.Diagnostic("The HLS live duration must be between 0 and 1440 minutes.", "7571b415daeb"));
        if (!string.Equals(settings.HlsFfmpegPath?.Trim(), previous.HlsFfmpegPath, StringComparison.Ordinal))
            _ = MediaMuxer.LocalExecutable(settings.HlsFfmpegPath);
        if (settings.HttpDownloadUserAgent.Length > 300 || settings.HttpDownloadUserAgent.Any(ch => ch is < ' ' or > '~'))
            throw new FormatException(I18n.Diagnostic("The HTTP user agent must consist of a maximum of 300 printable ASCII characters.", "9d26d3796405"));
        if (settings.HttpDownloadUserAgent.Trim() is { Length: > 0 } userAgent)
        {
            using var request = new HttpRequestMessage();
            if (!request.Headers.UserAgent.TryParseAdd(userAgent))
                throw new FormatException(I18n.Diagnostic("The HTTP user agent is invalid.", "3bb1a0b1c010"));
        }
        _ = DownloadHttpHeaders.Parse(settings.HttpDownloadHeaders);
        _ = HttpCertificateExceptions.Normalize(settings.HttpCertificateExceptionOrigins);
        if (settings.TorrentPeers is < 1 or > 80) throw new FormatException(I18n.Diagnostic("The peer limit must be between 1 and 80.", "671762506bf6"));
        if (settings.TorrentRequestWindow is < 1 or > 32) throw new FormatException(I18n.Diagnostic("The BitTorrent block window must be between 1 and 32.", "af156330d1e6"));
        if (settings.TorrentAutoSeedMinutes is < 0 or > 1440 || settings.TorrentAutoSeedUploadKiB is < 1 or > 100000)
            throw new FormatException(I18n.Diagnostic("Automatic seeding takes 0–1440 minutes and 1–100000 KiB/s.", "ca44bf31c1b5"));
        if (settings.TorrentAutoSeedRatioPercent is < 0 or > 10000)
            throw new FormatException(I18n.Diagnostic("The automatic seeding target must be between 0 and 10000 percent.", "d5d61d0ac4df"));
        _ = Torrent.ValidateAdditionalTrackers(settings.TorrentExtraTrackers ?? []);
        if (!IPAddress.TryParse(settings.TunnelDnsAddress, out _) ||
            settings.TunnelDnsName.Length > 0 && Uri.CheckHostName(settings.TunnelDnsName) != UriHostNameType.Dns)
            throw new FormatException(I18n.Diagnostic("Tunnel DNS requires an IP address and optionally a valid TLS server name.", "525dc85dd972"));
        if (settings.Parallel is < 1 or > 32 || settings.PerHost is < 1 or > 32)
            throw new FormatException(I18n.Diagnostic("Download limits must be between 1 and 32.", "74beaadf1a89"));
        foreach (var (domain, limit) in settings.HostLimits)
            if (Uri.CheckHostName(domain) == UriHostNameType.Unknown || limit is < 1 or > 32)
                throw new FormatException(I18n.Diagnostic("Host Limit expects a domain name or IP and a number from 1 to 32.", "cd6ecd268cad"));
        foreach (var (domain, address) in settings.EndpointAddresses)
            if (Uri.CheckHostName(domain) != UriHostNameType.Dns || !IPAddress.TryParse(address, out _))
                throw new FormatException(I18n.Diagnostic("Specify endpoints in the format server.example=IP address.", "b01e1e79dffb"));
        WebUrl(settings.ProbeUrl);
        if (!Path.IsPathFullyQualified(settings.Folder)) throw new FormatException("Specify the absolute destination folder.");
        if (settings.CorePath != previous.CorePath && settings.CorePath.Length > 0 &&
            (!Path.IsPathFullyQualified(settings.CorePath) || !File.Exists(settings.CorePath)))
            throw new FormatException(I18n.Diagnostic("Select existing sing-box.exe over an absolute path.", "d55c8f051a6c"));
        if (settings.XrayPath != previous.XrayPath && settings.XrayPath.Length > 0 &&
            (!Path.IsPathFullyQualified(settings.XrayPath) || !File.Exists(settings.XrayPath)))
            throw new FormatException(I18n.Diagnostic("Select existing xray.exe over an absolute path.", "a542fc6f9928"));
        if (settings.ProtocolToolsPath != previous.ProtocolToolsPath && settings.ProtocolToolsPath.Length > 0 &&
            (!Path.IsPathFullyQualified(settings.ProtocolToolsPath) || !Directory.Exists(settings.ProtocolToolsPath)))
            throw new FormatException(I18n.Diagnostic("Select existing protocol tool folders over an absolute path.", "15cc02c58b9a"));
    }

    public object Queue(bool start)
    {
        lock (gate)
        {
            if (start && state.QueueHeld)
            {
                state.QueueHeld = false;
                try { Storage.Save(state); }
                catch { state.QueueHeld = true; throw; }
            }
            started = start;
            if (!start) individualStarts.Clear();
            return new { started };
        }
    }

    public object JobAction(string id, string action)
    {
        lock (gate)
        {
            var job = state.Jobs.Find(job => job.Id == id) ?? throw new FormatException(I18n.Diagnostic("Unknown download ID.", "0299654def61"));
            ApplyJobAction(job, action);
            if (job.Plugin is not null && action == "remove") SaveAfterPluginJobChange();
            else Storage.Save(state);
            return new { id, action };
        }
    }

    private void ApplyJobAction(DownloadItem job, string action)
    {
        if(job.Recording!=null && action=="pause" && job.Status is ("Waiting" or "Downloading"))job.BroadcastManualStop=true;
        if (running.TryGetValue(job.Id, out var transfer))
        {
            if (action != "pause") throw new FormatException(I18n.Diagnostic("Stop the active download first.", "036790979c9a"));
            transfer.Reassign = false;
            transfer.Restart = false;
            transfer.StoppedBySchedule = false;
            transfer.AdaptiveSignal = null;
            individualStarts.Remove(job.Id);
            transfer.Cancellation.Cancel();
            return;
        }
            switch (action)
            {
                case "pause" when job.Status == "Waiting":
                    job.Status = "Paused";
                    individualStarts.Remove(job.Id);
                    RecordDecision(job, "paused", "The waiting order was stopped.");
                    TaskEvent(job, "paused");
                    break;
                case "resume" when job.Status == "Waiting":
                    individualStarts.Add(job.Id);
                    break;
                case "retry" or "resume" when job.Status is "Error" or "Paused" or "Skipped":
                    if(job.Recording!=null && job.BroadcastContinuationId!=null)
                        throw new FormatException(I18n.Diagnostic("The recording is already continued in a further part.", "af2a739c6a76"));
                    job.Status = "Waiting";
                    job.Error = "";
                    job.Failure = null;
                    job.BroadcastPartialSaved=false;
                    job.BroadcastManualStop=false;job.BroadcastInterruption=null;job.BroadcastInterruptedAt=null;
                    job.TriedRoutes = [];
                    job.AdaptiveTriedExits = [];
                    job.AdaptiveRateLimitRetries = 0;
                    if (action == "retry" && job.Kind == "fasttrack") job.FastTrackQueueRetries = 0;
                    if (action == "retry" && job.Kind is ("hls" or "dash")) job.MediaQueueRetries = 0;
                    job.AdaptiveEvidence = null;
                    job.CountryRetryActive = false;
                    job.CountryRetriesTaken = 0;
                    job.CountryRetryCursor = 0;
                    if (!CanResume(job, job.File))
                    {
                        job.Bytes = 0;
                        job.Total = null;
                        job.File = "";
                        job.ResumeTag = null;
                    }
                    job.Route = "";
                    if (action == "resume") individualStarts.Add(job.Id);
                    RecordDecision(job, "retry", "A new attempt was requested.");
                    TaskEvent(job, "queued");
                    break;
                case "remove":
                    if (activeArchives.ContainsKey(job.Id)) throw new FormatException(I18n.Diagnostic("Wait for the unpacking or break it off first.", "ac12d5232e85"));
                    if (torrentSeeds.TryGetValue(job.Id, out var seed)) seed.Stop("task-removed");
                    waitingTorrentSeeds.Remove(job.Id);
                    if (job.Status != "Finished")
                    {
                        DeletePartial(job.File);
                        if (job.Kind == "usenet" && MatchesStagingName(job, job.File)) Usenet.ClearCompletion(job.File);
                    }
                    state.Jobs.Remove(job);
                    if (state.QueueStopAfter == job.Id) state.QueueStopAfter = null;
                    TaskEvent(job, "removed");
                    individualStarts.Remove(job.Id);
                    break;
                default: throw new FormatException(I18n.Diagnostic("Action is not available for this download status.", "a43091aa9b12"));
            }
    }

    private IEnumerable<Profile?> Candidates()
    {
        if (LauncherEnabled)
        {
            if (!launcherReady) yield break;
            Profile? basis;
            try { basis = LauncherProfile(); }
            catch (IOException) { basis = null; }
            if (basis is null) yield break;
            yield return basis;
            foreach (var torProfile in state.Profiles.Where(profile => profile.Enabled && IsLauncherManagedTor(profile)))
                yield return torProfile;
            yield break;
        }
        if (!state.Settings.UnsafeRouting || state.Settings.RequireApplicationVpn)
        {
            if (allowLocalTestProxy)
                foreach (var route in RouteProfiles()) yield return route;
            yield break;
        }
        if (DirectAllowed("app") && WindowsDownloadAdapter() is not null) yield return null;
    }

    private IEnumerable<Profile> RouteProfiles()
    {
        var core = File.Exists(Transport.CorePath(state.Settings.CorePath));
        var xray = File.Exists(Transport.XrayPath(state.Settings.XrayPath));
        foreach (var profile in RankedProfiles().Where(profile => profile.Enabled &&
            profile.Health is "Reachable" or "Unchecked" &&
            profile.Type != "socks4" &&
            AllowsProtocol(profile) &&
            (core || !profile.Type.StartsWith("sing-box/", StringComparison.Ordinal)) &&
            (xray || !profile.Type.StartsWith("xray/", StringComparison.Ordinal))))
        {
            if (!ManagedTorReady(profile)) continue;
            if (Reason(profile) is not null) continue;
            if (profile.Type.Contains('/')) { yield return profile; continue; }
            bool allowed;
            try
            {
                allowed = !Transport.NeedsRelay(profile, state.Settings.EndpointAddresses) ||
                    state.Profiles.Any(parent => parent.Id == state.Settings.RelayProfile && parent.Id != profile.Id && parent.Enabled &&
                        parent.Type is not ("socks4" or "socks4a" or "tor") && !Transport.NeedsRelay(parent, state.Settings.EndpointAddresses));
            }
            catch (IOException) { allowed = false; }
            if (allowed) yield return profile;
        }
    }

    private IOrderedEnumerable<Profile> RankedProfiles()
    {
        var healthy = state.Profiles.OrderBy(profile => profile.Health switch
        {
            "Reachable" => 0, "Unchecked" => 1, _ => 2
        });
        return state.Settings.RouteGoal switch
        {
            "first" => healthy,
            "gaming" => healthy.ThenBy(profile => profile.JitterMs.HasValue && profile.Latency.HasValue
                ? (long)profile.Latency.Value + profile.JitterMs.Value * 2L : long.MaxValue).ThenBy(profile => profile.Latency ?? int.MaxValue),
            "streaming" => healthy.ThenByDescending(profile => profile.MeasuredDownload ?? profile.BytesPerSecond)
                .ThenBy(profile => profile.JitterMs ?? int.MaxValue).ThenBy(profile => profile.Latency ?? int.MaxValue),
            _ => healthy.ThenByDescending(RouteQuality).ThenBy(profile => profile.Latency ?? int.MaxValue)
        };
    }

    private bool RegionAllows(Profile profile) =>
        profile.SourceRegion is null || !state.Settings.RoutingRegionConfirmed ||
        profile.SourceRegion.Equals(state.Settings.RoutingRegion, StringComparison.OrdinalIgnoreCase);

    internal static double RouteQuality(Profile profile)
    {
        var tier = profile.FreeTier == false ? 8 : IsWarpLayer(profile) || profile.Type == "upstream/psiphon" ? 5 :
            profile.FreeTier == true ? 0 : 3;
        double bandwidth = profile.MeasuredDownload ?? profile.BytesPerSecond ?? 0;
        double speed = Math.Log2(1 + Math.Max(0, bandwidth) / 125000) * 7;
        double latency = profile.Latency is int ping ? 28 / (1 + Math.Max(0, ping) / 80d) : 0;
        return tier + speed + latency;
    }

    private bool CanSwitch(DownloadItem job, Transfer active, Profile? alternative)
    {
        if(job.Recording!=null)return false;
        if (alternative is null || alternative.Id == active.ProfileId || !Suitable(job, alternative)) return false;
        var original = state.Profiles.Find(profile => profile.Id == active.ProfileId);
        var exit = RecentExit(original);
        return exit is null || exit != RecentExit(alternative);
    }

    private void ObserveRates(Profile?[] candidates)
    {
        var now = Stopwatch.GetTimestamp();
        foreach (var job in state.Jobs)
        {
            if (!running.TryGetValue(job.Id, out var transfer) || transfer.Cancellation.IsCancellationRequested) continue;
            bool adaptive = AdaptiveTask(job);
            var seconds = Stopwatch.GetElapsedTime(transfer.NextSample, now).TotalSeconds;
            if (seconds < 10) continue;
            var bytes = Math.Max(0, job.Bytes - transfer.LastBytes);
            if (transfer.AdaptiveRequestStarted is not null)
            {
                var payload = Interlocked.Read(ref transfer.AdaptivePayloadBytes);
                bytes = payload - transfer.AdaptiveBytesAtSample;
                transfer.AdaptiveBytesAtSample = payload;
            }
            job.BytesPerSecond = bytes / seconds;
            transfer.AdaptiveSampleRate = job.BytesPerSecond;
            AddTaskSample(job, job.Bytes, job.BytesPerSecond);
            transfer.LastBytes = job.Bytes;
            transfer.NextSample = now;
            var profile = state.Profiles.Find(item => item.Id == transfer.ProfileId);
            if (adaptive)
            {
                ObserveAdaptiveRate(job, transfer, job.BytesPerSecond, now);
                continue;
            }
            if (profile is not null && (bytes > 0 || job.Bytes > 0))
                profile.BytesPerSecond = profile.BytesPerSecond is double history
                    ? history * .7 + job.BytesPerSecond * .3 : job.BytesPerSecond;
            bool slow = state.Settings.AutomaticIpSwitches && state.Settings.RouteRetryMode == "legacy" && job.Kind == "http" && !transfer.Pacer.Active &&
                state.Settings.RouteGoal is not ("stable" or "streaming" or "first") && state.Settings.SlowKiB > 0 &&
                job.BytesPerSecond < state.Settings.SlowKiB * 1024d;
            transfer.SlowSamples = slow ? transfer.SlowSamples + 1 : 0;
            if (transfer.SlowSamples < 3 || !candidates.Any(route => CanSwitch(job, transfer, route))) continue;
            RecordDecision(job, "slow-route", "Another tunnel is requested because of the minimum speed set.", transfer.ProfileId);
            transfer.Reassign = true;
            transfer.AutomaticReassign = true;
            transfer.Cancellation.Cancel();
        }
    }

    private string? Reason(Profile profile)
    {
        if (profile.Type == Transport.ChainProfileType)
        {
            try
            {
                foreach (var stage in Transport.ReadChain(profile))
                {
                    if (stage.Type.StartsWith("sing-box/", StringComparison.Ordinal) && !File.Exists(Transport.CorePath(state.Settings.CorePath)))
                        return "sing-box for the tunnel chain is missing.";
                    var stageProblem = Reason(stage);
                    if (stageProblem is not null) return $"{stage.Name} · {stageProblem}";
                }
                return null;
            }
            catch (Exception error) when (error is FormatException or JsonException) { return "Invalid tunnel chain."; }
        }
        if (profile.Type.StartsWith("upstream/", StringComparison.Ordinal) &&
            !File.Exists(Transport.UpstreamPath(profile, state.Settings.ProtocolToolsPath, state.Settings.TunnelDnsName)))
            return "The protocol tool is missing. Install-Cores.ps1 -Core protocols installs it.";
        if (!eligibility.TryGetValue(profile.Id, out var reason))
        {
            reason = Transport.CheckConfiguration(profile, state.Settings.EndpointAddresses,
                state.Settings.TunnelDnsAddress, state.Settings.TunnelDnsName);
            eligibility[profile.Id] = reason;
        }
        return reason;
    }

    private (string Host, int Limit) Rule(string host, int? accountLimit = null)
    {
        foreach (var rule in state.Settings.HostLimits.OrderByDescending(item => item.Key.Length))
            if (host.Equals(rule.Key, StringComparison.OrdinalIgnoreCase) ||
                host.EndsWith("." + rule.Key, StringComparison.OrdinalIgnoreCase))
                return (rule.Key, accountLimit is int cap ? Math.Min(cap, rule.Value) : rule.Value);
        return (host, accountLimit ?? state.Settings.PerHost);
    }

    private async Task ScheduleAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(250));
        try
        {
            while (await timer.WaitForNextTickAsync(lifetime.Token))
            {
                lock (gate)
                {
                    foreach (var key in hostBackoff.Where(pair => pair.Value <= DateTimeOffset.UtcNow).Select(pair => pair.Key).ToArray())
                        hostBackoff.Remove(key);
                    foreach (var (key, lease) in transports.ToArray())
                    {
                        if (lease.Users == 0 && (DateTime.UtcNow - lease.Idle).TotalSeconds > 15 &&
                            !key.StartsWith("launcher:", StringComparison.Ordinal))
                            RemoveLease(key, lease);
                    }
                    if (BackgroundNetworkEnabled)
                    {
                        ReadHostNetwork();
                        MonitorTorrentSeeds();
                        MonitorEd2kSharing();
                        MonitorGnutellaSharing();
                        MonitorLegacyRooms();
                    }
                    MaintainRouteLog();
                    if (BackgroundNetworkEnabled)
                    {
                        ScheduleLauncherCheck();
                        ScheduleIdleServiceProbe();
                        CheckTunnelsInBackground();
                        ScheduleTelegramWorksReview();
                        ScheduleTrackerRefresh();
                        ScheduleTorrentRss();
                        SchedulePodcastFeeds();
                        ScheduleNzbFeeds();
                        ScheduleBroadcastWork();
                    }
                    var routes = DownloadCandidates(includeI2p: true).ToArray();
                    if (BackgroundNetworkEnabled)
                    {
                        ScheduleDhtMaintenance(routes);
                        ScheduleAutomaticProbe();
                    }
                    var now = DateTimeOffset.Now;
                    ApplyScheduledDownloadLimit(now);
                    SuspendOutsideWeeklyWindow(now);
                    var missed=state.Jobs.Where(job=>job.Status=="Waiting" && job.Recording is {} rec && rec.End<=now &&
                        !running.ContainsKey(job.Id)).ToArray();
                    foreach(var job in missed)
                    {
                        job.Status="Error";
                        job.Error="Missed recording time. The program can be rescheduled.";
                        job.Failure=new("recording-window-missed",job.Error);
                        individualStarts.Remove(job.Id);
                        TaskEvent(job,"failed");
                    }
                    if(missed.Length>0)Storage.Save(state);
                    if (running.Count > 0) ObserveRates(routes);
                    if ((!started && individualStarts.Count == 0) || running.Count >= state.Settings.Parallel) continue;
                    foreach (var job in DispatchQueue().ToArray())
                    {
                        if (running.Count >= state.Settings.Parallel) break;
                        if (PendingChoice(job, routes, reserve: false) is { } choice)
                        {
                            if (choice.Account is { } selected) ReserveFreeAttempt(selected, job.Host);
                            if (choice.Account is not null || job.SelectionCode != choice.Code || job.RequiredRoute != choice.GuestRoute ||
                                job.AppliedHosterRule != choice.Rule || !job.AvoidRoutes.SequenceEqual(choice.Avoid))
                            {
                                ApplyAccountChoice(job, choice);
                                RecordDecision(job, choice.Code, ChoiceText(choice.Code), job.RequiredRoute);
                                Storage.Save(state);
                            }
                        }
                        var account = FindAccount(job.AccountName);
                        var accountLimit = account is null ? job.AccountLimit : EffectiveAccountLimit(account);
                        var (host, limit) = DispatchLimit(job, accountLimit);
                        var dispatch = DecideDispatch(job, routes, host, limit, account, accountLimit);
                        if (!dispatch.Ready) continue;
                        var profile = dispatch.Profile;
                        bool localUsenet = dispatch.LocalUsenet;
                        bool localTuner=dispatch.LocalTuner;
                        if (!localUsenet && !localTuner) CountCountryRetry(job, profile);
                        var profileId = localUsenet ? "usenet-local" : localTuner?TunerConfig.Route:profile?.Id ?? "direct";
                        var folder = localUsenet || CanResume(job, job.File)
                            ? Path.GetDirectoryName(job.File)! : job.OutputFolder ?? state.Settings.Folder;
                        var core = CoreFor(profile);
                        job.Status = "Downloading";
                        job.UsenetPhase = null;
                        if (job.Kind == "torrent")
                        {
                            job.TorrentPrimaryPieceBytes = 0;
                            job.TorrentSecondaryPieceBytes = 0;
                        }
                        job.NotBefore = null;
                        TaskEvent(job, "started");
                        if (!localUsenet)
                        {
                            job.Route = localTuner?"Home tuner":profile?.Name ?? DirectName;
                            job.LastRouteId = profileId;
                        }
                        job.File = Path.Combine(folder, $".dna-{job.Id}.part");
                        RecordDecision(job, "started", dispatch.Detail, localUsenet ? null : profileId);
                        var transfer = new Transfer(host, profileId, CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token))
                        {
                            Pacer = new(downloadPacer),
                            ManuallyStarted = individualStarts.Contains(job.Id),
                            LastBytes = job.Bytes, AccountName = job.AccountName, RouteLimit = limit, AccountLimit = accountLimit,
                            LogProfileId = UsageProfile(profileId),
                            SelectedRouteLabel = localUsenet ? "Local Usenet processing step" : localTuner?"Home tuner":profile?.Name ?? DirectName,
                            ConfiguredPath = localUsenet || localTuner ? [] : ConfiguredDownloadPath(profile),
                            ExitAddress = localUsenet || localTuner || profile is null && LocalHttp(job) ? null : UsageExit(profile)
                        };
                        if (job.Kind == "usenet") BeginUsenetAttempt(state, job, profileId, transfer.StartedAt, transfer.TransportRunId);
                        BindJobBudget(transfer.Pacer, job, transfer);
                        transfer.Pacer.Set(Math.Clamp(job.DownloadLimitKiB, 0, 1000000));
                        running.Add(job.Id, transfer);
                        bool reachedStop = state.QueueStopAfter == job.Id;
                        if (reachedStop)
                        {
                            state.QueueStopAfter = null;
                            state.QueueHeld = true;
                            started = false;
                            individualStarts.Clear();
                        }
                        Storage.Save(state);
                        transfer.Task = Task.Run(() => DownloadAsync(job, transfer, profile, folder, core, localUsenet));
                        if (reachedStop) break;
                    }
                }
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
    }

    private string CoreFor(Profile? profile) => profile?.Type.Split('/', 2)[0] switch
    {
        "xray" => state.Settings.XrayPath,
        "upstream" => state.Settings.ProtocolToolsPath,
        _ => state.Settings.CorePath
    };

    private string TransportKey(Profile? profile, string core)
    {
        if (profile?.Id == I2pRoute) return I2pRoute + "|" + state.I2p.Port;
        if (profile?.Id == I2pTorrentRoute) return I2pTorrentRoute + "|" + state.I2p.SamPort;
        if (profile?.Id == NativeWindowsRoute) return NativeWindowsRoute + "|" + state.Settings.NativeWindowsDownloadAdapter;
        if (profile?.Id == LauncherWindowsVpn && !IsApplicationProfile(profile))
        {
            lock (gate) return "ed2k-windows-vpn|" + ReadHostNetwork()?.AdapterId;
        }
        lock (gate) return IsApplicationProfile(profile) ? $"launcher:{launcherGeneration}|{profile!.Id}" :
            profile is null ? WindowsDownloadAdapter() is { } adapter ? "windows:" + adapter : "local-http" :
            (IsAppVpnRelayRoute(profile) ? $"app-relay:{launcherGeneration}|" : "") + profile.Id + "|" + core + "|" +
            profile.JuicityUnderlayOverride + "|" +
            (profile.LocalProxyPassword is null ? "unset" : Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(profile.LocalProxyPassword)))) + "|" +
            state.Settings.RelayProfile + "|" + state.Settings.TunnelDnsAddress + "|" + state.Settings.TunnelDnsName +
            "|" + string.Join(',', state.Settings.EndpointAddresses);
    }

    private Lease Borrow(string key, Profile? profile, string core, bool torParent = false)
    {
        lock (gate)
        {
            if (adaptiveRoutingFixture is not null && (profile?.Type != "http" || IsApplicationProfile(profile)))
                throw new InvalidOperationException(I18n.Diagnostic("Only HTTP test profiles are allowed in the adaptive offline check.", "db239bcf6f0f"));
            if (profile?.Id == I2pRoute) return BorrowI2p(key);
            if (profile?.Id == I2pTorrentRoute) return BorrowI2pTorrent(key);
            string? ed2kHostAdapter = null;
            if (profile?.Id == LauncherWindowsVpn && !IsApplicationProfile(profile))
            {
                var host = ReadHostNetwork();
                if (!AppTunnelHostReady(host) || key != "ed2k-windows-vpn|" + host!.AdapterId)
                    throw new IOException(I18n.Diagnostic("The protected Windows VPN adapter has been changed.", "34bdf0421712"));
                ed2kHostAdapter = host.AdapterId;
            }
            bool launcherTransport = false;
            int generation = launcherGeneration;
            bool hostRequired = false;
            string? recoveryAdapter = null;
            bool recoveryByeDpi = false;
            bool automaticBootstrap = false;
            if (IsApplicationProfile(profile))
            {
                if (torParent || !key.StartsWith($"launcher:{generation}|", StringComparison.Ordinal))
                    throw new IOException(I18n.Diagnostic("The app VPN is reserved for the internal app connection.", "8321a33d2009"));
                launcherTransport = true;
                profile = LauncherProfile();
                core = CoreFor(profile);
                hostRequired = LauncherHostRequired;
                recoveryAdapter = RecoveredAdapter();
                recoveryByeDpi = recoveryAdapter is not null && recoveredRoute is { ByeDpi: true };
                if (hostRequired && recoveryAdapter is null && state.Settings.AppVpnFallback && Transport.CanBootstrapAppVpn(profile))
                {
                    recoveryAdapter = SelectAppBootstrapAdapter(ReadHostNetwork())?.Id;
                    automaticBootstrap = recoveryAdapter is not null;
                }
            }
            else if (key.StartsWith("launcher:", StringComparison.Ordinal))
                throw new IOException(I18n.Diagnostic("The launcher VPN has been changed.", "ea7e8eec1dd8"));
            string? windowsAdapter = profile is null ? WindowsDownloadAdapter() : null;
            if (profile is null && key != (windowsAdapter is null ? "local-http" : "windows:" + windowsAdapter))
                throw new IOException(I18n.Diagnostic("The shared Windows adapter has been changed.", "465b524877d1"));
            if (profile is not null && !ManagedTorReady(profile))
                throw new IOException(I18n.Diagnostic("The portable Tor is not yet connected to the Tor network.", "9aad30200a91"));
            if (transports.TryGetValue(key, out var existing))
            {
                existing.Users++;
                return existing;
            }
            var endpoints = new Dictionary<string, string>(state.Settings.EndpointAddresses, StringComparer.OrdinalIgnoreCase);
            var dnsAddress = state.Settings.TunnelDnsAddress;
            var dnsName = state.Settings.TunnelDnsName;
            var toolsPath = state.Settings.ProtocolToolsPath;
            var nativeAdapter = profile?.Id == NativeWindowsRoute ? state.Settings.NativeWindowsDownloadAdapter : null;
            Lease? appRelay = null;
            string? appRelayKey = null;
            Profile? appRelayProfile = null;
            if (key.StartsWith("app-relay:", StringComparison.Ordinal))
            {
                if (profile is null || !key.StartsWith($"app-relay:{launcherGeneration}|", StringComparison.Ordinal) ||
                    !IsAppVpnRelayRoute(profile)) throw new IOException(I18n.Diagnostic("The app VPN replacement is no longer ready.", "35f67173b39d"));
                appRelayProfile = LauncherProfile();
                var launcherCore = CoreFor(appRelayProfile);
                appRelayKey = TransportKey(appRelayProfile, launcherCore);
                appRelay = Borrow(appRelayKey, appRelayProfile, launcherCore);
            }
            var relayProfile = ConfiguredProxyRelay(profile);
            var relayCore = CoreFor(relayProfile);
            var relayKey = TransportKey(relayProfile, relayCore);
            var lease = new Lease(Task.Run(async () =>
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(profile?.Type == Transport.ChainProfileType ? 75 : profile?.Type == "upstream/psiphon" ? 30 : 10));
                if (adaptiveRoutingFixture is { } fixture)
                    return Transport.FromAdaptiveFixture(fixture.Open(profile!)).WithOpenedPath("download", profile);
                if (appRelay is not null)
                {
                    try
                    {
                        var appTransport = await appRelay.Transport.WaitAsync(timeout.Token);
                        var throughApp = await Transport.OpenThroughAppVpn(profile!, appRelayProfile!, core, appTransport, endpoints, dnsAddress, dnsName,
                            timeout.Token, () => Return(appRelayKey!, appRelay));
                        return throughApp.WithOpenedPath("vpn-over-app-vpn", profile, parent: appTransport);
                    }
                    catch { Return(appRelayKey!, appRelay); throw; }
                }
                if (profile is not null && profile.Id != LauncherWindowsVpn && recoveryAdapter is null) RequireAppTunnelUnderlay(profile);
                if (nativeAdapter is not null) return OpenNativeDownload(nativeAdapter).WithOpenedPath("windows-download", profile);
                if (ed2kHostAdapter is not null) return Transport.OpenWindowsLauncher(ed2kHostAdapter).WithOpenedPath("windows-vpn", profile);
                if (launcherTransport)
                {
                    if (!automaticBootstrap) CheckLauncherHost(hostRequired);
                    var transport = recoveryAdapter is not null
                        ? await Transport.OpenRecoveryWorker(profile!, core, recoveryAdapter, endpoints, timeout.Token,
                            recoveryByeDpi, automaticBootstrap, dnsAddress, dnsName)
                        : profile?.Id == LauncherWindowsVpn ? Transport.OpenWindowsLauncher() :
                        await OpenChosenProfile();
                    try
                    {
                        if ((profile?.Type == Transport.ChainProfileType || recoveryAdapter is not null) &&
                            !await ProbeLauncherConnection(transport, timeout.Token))
                            throw new IOException(I18n.Diagnostic("The launcher chain does not reach the test goal.", "7599301ad365"));
                        ValidateLauncherRoute(transport, generation);
                        return transport.WithOpenedPath("app-vpn", profile, underlayAdapter: recoveryAdapter, recoveryByeDpi: recoveryByeDpi);
                    }
                    catch { transport.Dispose(); throw; }
                }
                if (profile is null)
                    return windowsAdapter is null ? Transport.OpenLocalHttp().WithOpenedPath("loopback") :
                        Transport.OpenWindowsAdapter(windowsAdapter, allowLoopback: true, useAdapterDns: true).WithOpenedPath("windows-vpn");
                if (!Transport.NeedsRelay(profile, endpoints))
                    return (await OpenChosenProfile()).WithOpenedPath("download", profile);
                if (relayProfile is null || Transport.NeedsRelay(relayProfile, endpoints))
                    throw new IOException(I18n.Diagnostic("Select an encrypted relay for this proxy in the settings.", "eada423cae0c"));
                var parent = Borrow(relayKey, relayProfile, relayCore);
                try
                {
                    var relay = await parent.Transport.WaitAsync(timeout.Token);
                    var throughRelay = await Transport.Open(profile, core, endpoints, timeout.Token, relay, () => Return(relayKey, parent),
                        dnsAddress, dnsName);
                    return throughRelay.WithOpenedPath("proxy-over-relay", profile, parent: relay);
                }
                catch
                {
                    Return(relayKey, parent);
                    throw;
                }

                Task<Transport> OpenChosenProfile()
                {
                    if (profile?.Type == Transport.ChainProfileType)
                        return Transport.OpenChain(profile, core, toolsPath, endpoints, dnsAddress, dnsName, timeout.Token,
                            TunnelStartApproval.Check(this, profile));
                    var approval = profile is not null && profile.Type.Contains('/')
                        ? TunnelStartApproval.Check(this, profile) : null;
                    return Transport.Open(profile, core, endpoints, timeout.Token, tunnelDnsAddress: dnsAddress,
                        tunnelDnsName: dnsName, approval: approval);
                }
            }));
            transports.Add(key, lease);
            return lease;
        }
    }

    private void Return(string key, Lease lease, bool immediate = false)
    {
        lock (gate)
        {
            if (--lease.Users != 0) return;
            lease.Idle = DateTime.UtcNow;
            if ((immediate && !key.StartsWith("launcher:", StringComparison.Ordinal)) || lease.Transport.IsFaulted || lease.Transport.IsCanceled)
                RemoveLease(key, lease);
        }
    }

    private void RemoveLease(string key, Lease lease)
    {
        if (!transports.TryGetValue(key, out var current) || current != lease) return;
        RevokeNzbBridges(lease);
        transports.Remove(key);
        _ = lease.Transport.ContinueWith(task =>
        {
            if (task.IsCompletedSuccessfully) task.Result.Dispose();
            else _ = task.Exception;
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private async Task DownloadAsync(DownloadItem job, Transfer transfer, Profile? profile, string folder, string core, bool localUsenet)
    {
        var filterUse = job.Kind switch
        {
            "torrent" or I2pTorrentKind or "ed2k" or "gnutella" or "ares" => DomainFilterUse.Torrent,
            "fasttrack" => DomainFilterUse.None,
            "nzb" or "usenet" => DomainFilterUse.News,
            _ => DomainFilterUse.Web
        };
        var staging = job.File;
        var token = transfer.Cancellation.Token;
        bool localTuner=TunerConfig.IsKind(job.Kind) && transfer.ProfileId==TunerConfig.Route;
        var key = localUsenet || localTuner ? "" : TransportKey(profile, core);
        Lease? lease = null;
        Lease? secondaryTorrentLease = null;
        string? secondaryTorrentKey = null;
        Transport? activeTransport = null;
        byte[]? loadedTorrent = null;
        DashMediaInfo? dashMedia = null;
        DashTransferAttempt? dashAttempt = null;
        HlsMediaInfo? hlsMedia = null;
        DashTrackInfo? dashRecordingAudio=null;
        HlsTransferAttempt? hlsAttempt = null;
        bool canAutoSeed = false;
        bool recoveredUsenet = false;
        string status = "Error", error = "", result = "";
        DownloadFailure? failure = null;
        Account? account = null;
        HttpDownloadSession? downloadSession = null;
        bool workingOnAccountApi = false, usedHostHeader = false;
        var attemptAt = DateTimeOffset.UtcNow;
        bool networkFailure = false;
        CancellationTokenSource? startupWatch = null;
        Task? startupWorker = null;
        bool canResume, useServerTime, ftpResume;
        int peerLimit, hlsHeight, hlsRetries, hlsLive, hlsConnections, torrentWindow, httpConnections;
        string userAgent, ffmpeg;
        string? headerRules;
        TorrentDiscoveryPolicy torrentPolicy;
        Uri[]? torrentTrackers;
        string collisionPolicy;
        string? conflictName = null;
        lock (gate)
        {
            canResume = state.Settings.HttpResume;
            ftpResume = state.Settings.FtpResume;
            useServerTime = state.Settings.HttpUseServerFileTime;
            userAgent = state.Settings.HttpDownloadUserAgent;
            headerRules = profile?.Id == I2pRoute || job.Builtin != null || job.Recording!=null || job.PublicMovie ? null : state.Settings.HttpDownloadHeaders;
            hlsRetries = state.Settings.HlsSegmentRetries;
            hlsConnections = state.Settings.HlsConnections;
            httpConnections = job.HttpConnections ?? state.Settings.HttpConnections;
            hlsLive = state.Settings.HlsLiveMinutes;
            ffmpeg = state.Settings.HlsFfmpegPath;
            peerLimit = state.Settings.TorrentPeers;
            torrentWindow = state.Settings.TorrentRequestWindow;
            torrentPolicy = job.Kind == "torrent" ? CurrentTorrentPolicy().Restrict(job.TorrentPeerSources) : new();
            if(job.Kind=="torrent" && job.Donor!=null)
                torrentPolicy=torrentPolicy with {Donor=ResolveDonor(job)};
            if(job.Kind=="torrent" && profile!=null && job.HttpsMirror!=null)
                torrentPolicy=torrentPolicy with {Direct=ResolveDirect(job)};
            if (torrentPolicy.Dht && job.Kind == "torrent" && profile is not null && IsDhtAppRoute(profile))
                torrentPolicy = torrentPolicy with
                {
                    ObserveDht = node => ObserveDht(profile, key, node),
                    DhtContacts = WithMainlineSeeds(RecentDhtContacts(profile, key), state.Settings.LocalMainlineSeeds)
                };
            torrentTrackers = job.TrackerOverride?.Select(address => new Uri(address)).ToArray();
            hlsHeight = job.HlsMaximumHeight ?? state.Settings.HlsMaximumHeight;
            collisionPolicy = job.DestinationPolicy ?? state.Settings.FileCollision;
        }
        try
        {
            var downloadHeaders = job.Kind is "http" or "hls" or "dash" ? DownloadHttpHeaders.Parse(headerRules) : null;
            if(job.MediaRouteCountry is {Length:>0} movieMarket && (profile==null || MovieCountry(profile)!=movieMarket))
                throw new FormatException(I18n.Diagnostic("The film order is waiting for the confirmed tunnel in the selected country of origin.", "d01270a79a0b"));
            if (job.Plugin is { } plugin && (profile is null || profile.Id != plugin.RouteId || !IsGopeedRoute(profile)))
                throw new FormatException(I18n.Diagnostic("For this plugin job, the originally selected app route is required.", "76139a7c6189"));
            if (job.Plugin?.ApprovedFolder is not null) _ = LocalShareFiles.ValidateLocalOutputDirectory(folder);
            Directory.CreateDirectory(folder);
            if(job.Recording!=null)
            {
                if(new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder))!).AvailableFreeSpace<=0)
                    throw new IOException(I18n.Diagnostic("The recording data carrier does not have a free memory.", "a838dca9fba0"));
                EnsureRecordingBudget(job,1);
            }
            if(HasRecordingPartial(job,staging))
                throw new IOException(I18n.Diagnostic("A partial recording is available. Keep file or start again expressly.", "6f5e86ac1ba7"));
            if(job.Recording!=null)
                lock(gate)
                {
                    job.BroadcastVerification=null;job.BroadcastCaptureStarted=null;job.BroadcastCaptureEnded=null;job.BroadcastCaptureClock=null;
                    job.BroadcastPacketGaps=0;job.RadioTitles=null;
                }
            if(localTuner)
            {
                var tunerName=await RecordLocalTuner(job,staging,transfer.Pacer,(bytes,total)=>
                {
                    lock(gate){EnsureRecordingBudget(job,bytes);job.Bytes=bytes;job.Total=total;}
                },token);
                token.ThrowIfCancellationRequested();
                RecordingMediaVerification checkedMedia;
                if(job.Recording!.Track!=null||job.Recording.StreamSelection!=null||job.Recording.ExpectAudioDescription)
                {
                    checkedMedia=await MediaMuxer.SelectRecordingStreams(staging,ffmpeg,job.Recording,job.BroadcastCaptureStarted,
                        job.BroadcastCaptureEnded,token,bytes=>EnsureRecordingBudget(job,bytes));
                    lock(gate)job.Bytes=new FileInfo(staging).Length;
                }
                else checkedMedia=await MediaMuxer.VerifyRecording(staging,Path.GetExtension(tunerName),ffmpeg,job.Recording!,
                    job.BroadcastCaptureStarted,job.BroadcastCaptureEnded,token);
                tunerName=Path.ChangeExtension(tunerName,checkedMedia.Format);
                lock(gate)job.BroadcastVerification=checkedMedia;
                await VerifyOutput();
                result=FinishDownload(staging,folder,ApplyNamePattern(tunerName,job),collisionPolicy);
                status="Finished";
                return;
            }
            if (job.Kind == "usenet" && Usenet.HasCompletedOutput(staging))
            {
                lock (gate)
                {
                    job.UsenetPhase = "nzb-verify-output";
                    TaskEvent(job, "nzb-verify-output");
                }
            }
            if (job.Kind == "usenet" && await Usenet.VerifyCompletedOutput(staging, token) is { } prepared)
            {
                recoveredUsenet = true;
                lock (gate)
                {
                    transfer.CompletedLocally = true;
                    (job.Bytes, job.Total) = (prepared.Bytes, prepared.Bytes);
                    job.UsenetPhase = "nzb-finalizing";
                    RecordDecision(job, "usenet-verified-resume", "Checked Usenet output is taken over from the intermediate status.", null);
                }
                await VerifyOutput(prepared.PublishedPath);
                token.ThrowIfCancellationRequested();
                result = prepared.PublishedPath ?? FinishDownload(staging, folder, ApplyNamePattern(prepared.Name, job),
                    collisionPolicy, Usenet.PlanPublication(staging));
                status = "Finished";
                return;
            }
            if (localUsenet) throw Usenet.InvalidCompletedOutput();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            lock (gate)
            {
                token.ThrowIfCancellationRequested();
                bool routeAllowed = job.Kind switch
                {
                    "ed2k" => IsEd2kVpn(profile),
                    "gnutella" => IsGnutellaVpn(profile),
                    "ares" => IsAresVpn(profile),
                    "fasttrack" => IsFastTrackVpn(profile),
                    I2pTorrentKind => IsI2pTorrentRoute(profile),
                    _ => profile is not null ? IsDownloadRouteFor(job, profile) : MayUseDirect(job, FindAccount(job.AccountName))
                };
                if (job.Builtin is { } builtin && (profile == null || profile.Id != builtin.RouteId ||
                    profile.Id is DirectRoute or NativeWindowsRoute or LauncherWindowsVpn || !profile.Enabled ||
                    job.AccountName != null || LinkRouteRevision(profile, key) != builtin.RouteRevision))
                    throw new FormatException(I18n.Diagnostic("The route you chose has changed. Please reload the file list.", "79033ea2c167"));
                bool linuxHttp = profile is null && DesktopPlatform.Wine && !LocalHttp(job);
                if (linuxHttp)
                {
                    routeAllowed &= job.RequiredRoute == DirectRoute && transfer.ProfileId == DirectRoute &&
                        LinuxHttpOption(job, FindAccount(job.AccountName));
                    key = "linux-http:direct";
                }
                transfer.ConfiguredPath = CaptureDownloadPath(profile, key);
                if (!routeAllowed)
                    throw new IOException(I18n.Diagnostic("The order route is not currently cleared.", "0dff05a7087b"));
                if (linuxHttp)
                {
                    if (transports.TryGetValue(key, out lease)) lease.Users++;
                    else
                    {
                        lease = new Lease(Task.FromResult(Transport.OpenLinuxHttp()));
                        transports.Add(key, lease);
                    }
                }
                else lease = Borrow(key, profile, core);
            }
            var transport = activeTransport = await lease.Transport.WaitAsync(timeout.Token);
            if(job.PublicMovie && (!transport.HasProtectedPeerTransport || profile==null || !EligibleExternalProfile(profile) ||
                job.AccountName!=null || !TvLibrary.Public(job.Url,out _)))
                throw new IOException(I18n.Diagnostic("The free media version requires its protected HTTPS connection.", "2de9e74a9d73"));
            lock (gate)
            {
                transfer.TransportReadyAt = DateTimeOffset.UtcNow;
                transfer.OpenedPath = transport.OpenedPath;
            }
            if (job.Kind == "gnutella")
            {
                lock (gate)
                    if (!IsGnutellaVpn(profile) || !transport.SupportsPeerTcp)
                        throw new IOException(I18n.Diagnostic("The protected Gnutella route is no longer available.", "0f1f49b53b06"));
            }
            if (job.Kind == "ares")
            {
                lock (gate)
                    if (!IsAresVpn(profile) || !transport.SupportsPeerTcp)
                        throw new IOException(I18n.Diagnostic("The protected Ares route is no longer available.", "e24dd7ef8de6"));
            }
            if (job.Kind == "fasttrack")
            {
                lock (gate)
                    if (!IsFastTrackVpn(profile) || !transport.SupportsPeerTcp)
                        throw new IOException(I18n.Diagnostic("The protected FastTrack route is no longer available.", "ff9bf90eef02"));
            }
            if (job.Kind == "ed2k")
            {
                lock (gate)
                {
                    if (!Ed2kAccess.CanDownload(state.Settings) || !IsEd2kVpn(profile) ||
                        Ed2kAccess.UsesKad(state.Settings) && !transport.SupportsProtectedPeerUdp)
                        throw new IOException(I18n.Diagnostic("The protected eD2k/Kad route is no longer available.", "bf45cbde55bc"));
                }
            }
            if (profile is not null && AdaptiveTask(job))
            {
                var admission = await ConfirmAdaptiveExit(job, transfer, profile, lease, transport, token);
                if (!admission.Ready)
                {
                    status = admission.RetryAt is null ? "Error" : "Waiting";
                    error = admission.Detail;
                    failure = new(admission.Code, admission.Detail);
                    lock (gate)
                    {
                        job.NotBefore = admission.RetryAt;
                        if (admission.RetryAt is not null)
                            RecordDecision(job, admission.Code, admission.Detail, profile.Id);
                    }
                    return;
                }
            }
            else if (profile is not null && ShouldVerifyDownloadExit(job) &&
                !await ConfirmDownloadExit(job, transfer, profile, transport, token))
            {
                status = "Waiting";
                return;
            }
            using var domainFilter = UseDomainFilter(profile?.Type == "tor" ? filterUse | DomainFilterUse.Tor : filterUse);
            await RunPluginEvent(job, transfer, transport, "onStart", "", null, timeout.Token);
            lock (gate) transfer.ContentTransferStartedAt = DateTimeOffset.UtcNow;
            if (job.Kind is "torrent" or I2pTorrentKind or "hls" or "dash" or "ftp" or "nzb" or "usenet" or "ed2k" or "gnutella" or "ares" or "fasttrack")
            {
                void Update(long bytes, long? total)
                {
                    lock (gate)
                    {
                        EnsureRecordingBudget(job,bytes);
                        if(job.Recording!=null && bytes>job.Bytes && job.BroadcastCaptureClock!="programme-date-time")
                        {
                            job.BroadcastCaptureStarted??=DateTimeOffset.UtcNow;
                            job.BroadcastCaptureEnded=DateTimeOffset.UtcNow;
                        }
                        job.Bytes = bytes; job.Total = total;
                    }
                }
                using var torrentUploadBudget = job.Kind == "torrent"
                    ? BindJobBudget(new DownloadPacer(scheduledUploadPacer), job, transfer) : null;
                using var reception=job.Recording is {} activeRecording?
                    await ReceptionCapacity.AcquireProvider(activeRecording.Source,true,token).ConfigureAwait(false):null;
                using var capture=RecordingClient(job,transport,transfer.ProfileId);
                using var movieHttp=job.PublicMovie?new StationClient(transport.Client,DateTimeOffset.UtcNow.AddHours(24)):null;
                using var rawRecording=capture==null?null:await capture.Prepare(new Uri(job.Url),token,job.Recording?.Radio==true);
                bool embeddedRecording=job.Recording?.StreamSelection!=null||rawRecording!=null&&job.Recording?.Track!=null;
                if(rawRecording!=null&&job.Recording?.AudioName!=null)
                    throw new IOException(I18n.Diagnostic("The selected manifest audio track is not available in the direct transmitter stream.", "94067c992cd2"));
                if(embeddedRecording&&capture?.IsDash==true)
                    throw new IOException(I18n.Diagnostic("The embedded program selection requires a direct media or HLS transport stream.", "79123d7075da"));
                var contentName = job.Kind switch
                {
                    "torrent" => await Torrent.Save(transport, job.Url,
                        job.TorrentData is null ? null : Convert.FromBase64String(job.TorrentData), staging,
                        (bytes, total) => Update(bytes, total), token, peerLimit, job.TorrentSelection, transfer.Pacer, torrentPolicy, torrentWindow,
                        RememberTorrentTrackers, transfer.TorrentTrackers, torrentTrackers, observed =>
                        {
                            lock (gate) job.ObservedTrackers = observed.Select(uri => uri.AbsoluteUri).ToArray();
                        }, job.TorrentSecondaryRoute is null ? null : OpenSecondaryTorrentRoute, CountTorrentPiece,
                        TorrentUploadLimit,
                        list => { lock (gate) job.KnownTorrentFiles = list; },
                        (file, bytes, primary, peer) => RecordTorrentFile(transfer, file, bytes, primary, peer),
                        (bytes, seedable) =>
                        {
                            loadedTorrent = bytes;
                            canAutoSeed = seedable && job.TorrentSelection is null;
                            lock (gate)
                            {
                                if (job.TorrentData is not null) return;
                                job.TorrentData = Convert.ToBase64String(bytes);
                                Storage.Save(state);
                            }
                        }, (address, primary, info) =>
                        {
                            lock (gate) RecordTorrentPeer(transfer, address, TorrentPeerRoute(transfer, primary), 0, info);
                        }, uploadPacer: torrentUploadBudget, observations: ObserveTorrent(transfer), preferV2: job.TorrentPreferV2),
                    I2pTorrentKind => await DownloadI2pTorrent(job, transfer, staging,
                        (bytes, total) => Update(bytes, total), peerLimit, torrentWindow,
                        async ct => await transport.I2pTorrentSession(ct),
                        transport.I2pTorrentPeerExchange, transport.I2pTorrentDhtEnabled, token),
                    "ftp" => await Ftp.Save(transport, job.Url, staging, Update, token,
                        FtpCredentials(job.Url, transfer.ProfileId), transfer.Pacer, job.ResumeTag, ftpResume ? SaveResumeTag : null),
                    "nzb" => await SaveNzb(transport.Client, job.Url, staging, Update, token, transfer.Pacer),
                    "usenet" => await DownloadUsenet(transport, job, transfer, staging, Update, token),
                    "ed2k" => await Ed2kTransfer.Save(transport.OpenPeer, job.Url, staging, Update, transfer.Pacer, token,
                        transport.Client, observations: transfer.Ed2kObservations ??= new(),
                        discoverWithOrigin: (file, ct) => DiscoverEd2k(transport, file, ct),
                        storedHashset: job.ResumeTag, recordHashset: SaveResumeTag, donor: ResolveDonor(job)),
                    "gnutella" => await DownloadGnutella(transport, job, transfer, staging, Update, token),
                    "ares" => await DownloadAres(transport, job, transfer, staging, Update, token),
                    "fasttrack" => await DownloadFastTrack(transport, job, transfer, staging, Update, SaveResumeTag, token),
                    "dash" => await Dash.Save(movieHttp??transport.Client, job.Url, staging, Update, token, transfer.Pacer,
                        hlsHeight, hlsRetries, downloadHeaders, ffmpeg, job.DashOutput, info => dashMedia = info, language: job.DashLanguage,
                        period: job.DashPeriod, allPeriods: job.DashAllPeriods, expectedRevision: job.DashExpectedRevision,
                        observed: attempt => dashAttempt = attempt,audioSelection:job.DashAudioSelection),
                    "hls" when rawRecording!=null => await RecordDirectMedia(rawRecording,job,staging,transfer.Pacer,Update,token,
                        capture!.EnsureCurrent),
                    "hls" when capture?.IsDash==true && job.Recording is {} dashRecording =>
                        await Dash.RecordBroadcast(capture,new Uri(job.Url),hlsHeight,job.HlsAudioLanguage,staging,ffmpeg,
                            dashRecording.End,transfer.Pacer,Update,token,job.HlsAudioName,dashRecording.ExpectAudioDescription,
                            info=>dashRecordingAudio=info,
                            captureSubtitles:dashRecording.ExpectSubtitles || dashRecording.ExpectHearingImpaired ||
                                !string.IsNullOrWhiteSpace(dashRecording.ExpectedSubtitleLanguage),
                            subtitleLanguage:dashRecording.ExpectedSubtitleLanguage,preferredSubtitles:TvLibrary.PreferredCaptionLanguages(),
                            requireHearingImpaired:dashRecording.ExpectHearingImpaired,
                            captionOutputCheck:bytes=>{lock(gate)EnsureRecordingBudget(job,bytes);},
                            completed:info=>dashMedia=info,recordingStart:dashRecording.Start,
                            programmeTime:(from,until)=>{lock(gate){job.BroadcastCaptureStarted=from;job.BroadcastCaptureEnded=until;
                                job.BroadcastCaptureClock="programme-date-time";}}),
                    _ => await Hls.Save(capture??movieHttp??transport.Client, job.Url, staging, Update, token, transfer.Pacer, hlsHeight,
                        hlsRetries, job.Recording is { } recording?TimeSpan.FromSeconds(Math.Max(1,(recording.End-DateTimeOffset.UtcNow).TotalSeconds)):
                            TimeSpan.FromMinutes(hlsLive), hlsConnections, downloadHeaders, ffmpeg, info => hlsMedia = info,
                        embeddedRecording?null:job.HlsAudioLanguage, job.HlsExpectedRevision, job.HlsAudioName, attempt => hlsAttempt = attempt,
                        snapshot =>
                        {
                            lock (gate) transfer.HlsProgress = snapshot with { RunId = transfer.TransportRunId, RouteId = transfer.ProfileId };
                        },preserveRecording:job.Recording!=null,subtitleLanguage:job.HlsSubtitleLanguage,subtitleName:job.HlsSubtitleName,
                        captureLiveSubtitles:!embeddedRecording&&(job.Recording?.ExpectSubtitles==true || job.Recording?.ExpectHearingImpaired==true ||
                            !string.IsNullOrWhiteSpace(job.Recording?.ExpectedSubtitleLanguage)),
                        liveSubtitleLanguage:job.Recording?.ExpectedSubtitleLanguage,
                        preferredSubtitles:job.Recording!=null?TvLibrary.PreferredCaptionLanguages():null,
                        captionOutputCheck:bytes=>{lock(gate)EnsureRecordingBudget(job,bytes);},
                        recordingStart:job.Recording?.Start,recordingEnd:job.Recording?.End,
                        requireAudioDescription:!embeddedRecording&&job.Recording?.ExpectAudioDescription==true,
                        requireHearingImpaired:!embeddedRecording&&job.Recording?.ExpectHearingImpaired==true,
                        preserveEmbeddedStream:embeddedRecording)
                };
                token.ThrowIfCancellationRequested();
                capture?.EnsureCurrent();
                if(job.Recording!=null && hlsMedia is {CaptureClock:"programme-date-time",CapturedFrom:{} captureFrom,CapturedUntil:{} captureUntil})
                    lock(gate){job.BroadcastCaptureStarted=captureFrom;job.BroadcastCaptureEnded=captureUntil;job.BroadcastCaptureClock="programme-date-time";}
                if(job.Recording is {} scheduled && DateTimeOffset.UtcNow<scheduled.End.AddSeconds(-3))
                    throw new BroadcastSignalEndedException();
                if(job.Recording is {} recorded)
                {
                    var checkedMedia=embeddedRecording||hlsMedia?.EmbeddedAudioVerificationRequired==true||
                        recorded.ExpectAudioDescription&&Path.GetExtension(contentName).Equals(".ts",StringComparison.OrdinalIgnoreCase)?
                        await MediaMuxer.SelectRecordingStreams(staging,ffmpeg,recorded,
                        job.BroadcastCaptureStarted,job.BroadcastCaptureEnded,token,bytes=>EnsureRecordingBudget(job,bytes)):
                        await MediaMuxer.VerifyRecording(staging,Path.GetExtension(contentName),ffmpeg,recorded,
                        job.BroadcastCaptureStarted,job.BroadcastCaptureEnded,token,
                        MediaMuxer.ForAudio(hlsMedia)??MediaMuxer.ForAudio(dashRecordingAudio),
                        hlsMedia?.SubtitleHearingImpaired==true && hlsMedia.LiveSubtitleStatus is ("embedded" or "embedded-partial") ||
                        dashMedia?.Subtitle?.HearingImpaired==true && dashMedia.LiveSubtitleStatus is ("embedded" or "embedded-partial"));
                    lock(gate){job.BroadcastVerification=checkedMedia;job.Bytes=checkedMedia.Bytes;job.Total=checkedMedia.Bytes;}
                    contentName=Path.ChangeExtension(contentName,checkedMedia.Format);
                }
                await VerifyOutput();
                if(job.Recording is { } broadcast)contentName=broadcast.Label+Path.GetExtension(contentName);
                result = FinishDownload(staging, folder, ApplyNamePattern(contentName, job), collisionPolicy,
                    job.Kind == "usenet" ? Usenet.PlanPublication(staging) : null);
                if (dashMedia is not null) RecordDashMedia(job, dashMedia);
                if (hlsMedia is not null) RecordHlsMedia(job, hlsMedia);
                status = "Finished";
                return;
            }
            var existing = canResume && CanResumeHttp(job, staging) ? (job.HttpCommitted ?? new FileInfo(staging).Length) : 0;
            if (job.AccountName is not null)
            {
                lock (gate) account = FindAccount(job.AccountName) ?? throw new IOException(I18n.Diagnostic("The assigned account has been removed.", "f042b15fcf33"));
                if (!BoundToRoute(job, account, transfer.ProfileId) || (job.SelectedProvider is not null && job.SelectedProvider != account.Provider) ||
                    !MayUseForLink(account, job.Host, job.Url.StartsWith("https:", StringComparison.OrdinalIgnoreCase)))
                    throw new ProviderFailureException(new("account-binding-changed", I18n.Diagnostic("The assigned account commitment has been changed.", "fb49dc52bc28")));
                usedHostHeader = AccountProviders.UsesHostHeader(account.Provider);
            }
            var media = job.Kind == "youtube" ? await ResolveYouTubeMedia(job.Url, transport, timeout.Token) : null;
            if (media?.Audio is not null)
            {
                var muxedName = await media.SaveSeparate(transport.Client, staging, bytes =>
                {
                    lock (gate) job.Bytes = bytes;
                }, transfer.Pacer, token);
                token.ThrowIfCancellationRequested();
                await VerifyOutput();
                result = FinishDownload(staging, folder, ApplyNamePattern(muxedName, job), collisionPolicy);
                status = "Finished";
                return;
            }
            var pluginAddress = job.Plugin is { } plug
                ? plug.TransferUrl is { } rewritten ? GopeedFetch.Target(WebUrl(job.Url), rewritten) : WebUrl(job.Url)
                : null;
            var download = media?.Address ?? pluginAddress ?? WebUrl(job.Url);
            if (account is not null && !usedHostHeader)
            {
                if (account.Provider != "1fichier" && job.ResolvedAccountAt >= DateTimeOffset.UtcNow.AddMinutes(-10) &&
                    job.ResolvedAccountLink is string cached)
                    download = WebUrl(cached);
                else
                {
                    workingOnAccountApi = true;
                    download = await AccountProviders.Resolve(account, transport.Client, job.Url, timeout.Token);
                    workingOnAccountApi = false;
                    lock (gate)
                    {
                        if (ReferenceEquals(FindAccount(account.Name), account))
                        {
                            job.ResolvedAccountLink = download.AbsoluteUri;
                            job.ResolvedAccountAt = DateTimeOffset.UtcNow;
                            Storage.Save(state);
                        }
                    }
                }
            }
            using var request = new HttpRequestMessage(HttpMethod.Get, download);
            if (job.Builtin != null || job.PublicMovie) request.Options.Set(Transport.BuiltinDownload, true);
            if (profile is not null && profile.Id != NativeWindowsRoute && account is null && job.Kind == "http" && job.Plugin is null && job.Builtin is null && !job.PublicMovie)
            {
                lock (gate) downloadSession = profile?.Id == I2pRoute ? null : DownloadSessionFor(download);
                downloadSession?.Apply(request);
            }
            if (media is not null)
            {
                request.Options.Set(Transport.NoRedirect, true);
                if (media.UserAgent is { } mediaAgent) request.Headers.TryAddWithoutValidation("User-Agent", mediaAgent);
            }
            if (job.Plugin?.Headers is { Count: > 0 } pluginHeaders && download == pluginAddress)
                foreach (var (header, value) in pluginHeaders)
                    if (header.Equals("Range", StringComparison.OrdinalIgnoreCase) ||
                        header.Equals("If-Range", StringComparison.OrdinalIgnoreCase) ||
                        !request.Headers.TryAddWithoutValidation(header, value))
                        throw new FormatException(I18n.Diagnostic("A header of the extension is not allowed when retrieving a file.", "335c18d59981"));
            if (account is not null) AccountProviders.AddHostCredential(account, request, download);
            bool hasTlsException;
            lock (gate)
            {
                hasTlsException = !job.PublicMovie && HttpCertificateExceptions.Applies(state.Settings.HttpCertificateExceptionOrigins, job, download,
                    account != null || downloadSession != null || profile?.Id == I2pRoute);
                if (hasTlsException)
                {
                    job.HttpCertificateExceptionUsed = true;
                    job.ResumeTag = null;
                    TaskEvent(job, "http-tls-exception");
                }
            }
            using var exceptionClient = hasTlsException ? HttpCertificateExceptions.Client(download,
                (host, port, ct) => transport.OpenTarget(host, port, ct)) : null;
            if (hasTlsException)
            {
                existing = 0;
                canResume = false;
                httpConnections = 1;
                request.Headers.UserAgent.ParseAdd("MultiTunnelDL/0.8.35");
            }
            else
            {
                if (userAgent.Length > 0 && !request.Headers.Contains("User-Agent")) request.Headers.UserAgent.ParseAdd(userAgent);
                downloadHeaders?.Apply(request);
            }
            if (existing > 0)
            {
                request.Headers.Range = new RangeHeaderValue(existing, null);
                request.Headers.IfRange = new RangeConditionHeaderValue(EntityTagHeaderValue.Parse(job.ResumeTag!));
            }
            lock (gate)
                if (AdaptiveGuest(job))
                {
                    transfer.AdaptiveRequestStarted = Stopwatch.GetTimestamp();
                    if (AdaptiveTask(job))
                    {
                        transfer.AdaptiveConcurrentAtRequest = AdaptivePeers(transfer, DateTimeOffset.UtcNow).Count();
                        // The transfer has its own startup budget after transport setup and exit verification.
                        timeout.CancelAfter(TimeSpan.FromSeconds(60));
                        startupWatch = CancellationTokenSource.CreateLinkedTokenSource(token);
                        startupWorker = WatchAdaptiveStartup(job, transfer, startupWatch.Token);
                    }
                }
            using var group = exceptionClient is null
                ? transport.DownloadClient(request, account?.Name, job.Plugin is not null ? job.Id : null)
                : null;
            var http = exceptionClient ?? group!.Client;
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                startupWatch?.Cancel();
                if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && existing > 0)
                {
                    job.ResumeTag = null;
                    transfer.Restart = true;
                }
                if (account is not null && (int)response.StatusCode is 401 or 403 or 404 or 410)
                {
                    lock (gate)
                    {
                        job.ResolvedAccountAt = null;
                        job.ResolvedAccountLink = null;
                    }
                }
                throw new ProviderFailureException(ProviderFailureException.Http(response, accountApi: usedHostHeader,
                    signedLink: account is not null && !usedHostHeader));
            }
            if (response.Content.Headers.ContentType?.MediaType is "text/html" or "application/xhtml+xml" &&
                response.Content.Headers.ContentDisposition?.DispositionType != "attachment")
                throw new ProviderFailureException(new("not-a-file", I18n.Diagnostic("The link provides a website. Use direct download link.", "6e2272a9c3ff")));
            var name = media is not null ? SanitizeFileName(media.Title + "." + media.Extension) :
                job.Builtin?.FileName ?? job.Plugin?.FileName ?? FileName(response);
            bool append = existing > 0 && response.StatusCode == HttpStatusCode.PartialContent;
            var tag = response.Headers.ETag;
            var range = response.Content.Headers.ContentRange;
            if (response.StatusCode == HttpStatusCode.PartialContent &&
                (!append || range?.Unit != "bytes" || range.From != existing || range.Length is null ||
                    range.To != range.Length - 1 || range.Length <= existing ||
                    (job.Total is long prior && range.Length != prior) ||
                    (response.Content.Headers.ContentLength is long span && span != range.Length - existing) ||
                    response.Content.Headers.ContentEncoding.Count != 0 || tag is not { IsWeak: false } ||
                    tag.ToString() != job.ResumeTag))
            {
                job.ResumeTag = null;
                transfer.Restart = existing > 0;
                throw new IOException(I18n.Diagnostic("The server could not clearly confirm the existing partial download.", "af4d491c33df"));
            }
            var total = append ? range!.Length : response.Content.Headers.ContentLength;
            if (job.Builtin?.Size is long listedSize)
            {
                if (total != null && total != listedSize)
                    throw new IOException(I18n.Diagnostic("The file size is different from the preview.", "4e3ac8ae6cfe"));
                total = listedSize;
            }
            if (!append)
            {
                if (response.StatusCode != HttpStatusCode.OK || range is not null)
                    throw new IOException("Unexpected full HTTP response.");
                DeletePartial(staging);
                existing = 0;
            }
            bool segmented = false;
            if (httpConnections > 1 && total is >= 4 * 1024 * 1024 && tag is { IsWeak: false } &&
                response.StatusCode == HttpStatusCode.OK && response.Content.Headers.ContentEncoding.Count == 0 &&
                response.Headers.AcceptRanges.Contains("bytes", StringComparer.OrdinalIgnoreCase) &&
                job.Kind == "http" && account is null && job.Plugin is null && job.Builtin is null && !AdaptiveTask(job))
            {
                lock (gate)
                {
                    job.ResumeTag = null;
                    job.Total = total;
                    job.Bytes = 0;
                    Storage.Save(state);
                }
                segmented = await HttpRanges.TrySave(http, response.RequestMessage?.RequestUri ?? download, staging,
                    total.Value, tag, httpConnections, userAgent, transfer.Pacer, bytes =>
                    {
                        lock (gate)
                        {
                            job.Bytes = Math.Max(bytes, job.Bytes);
                            Interlocked.Exchange(ref transfer.AdaptivePayloadBytes, job.Bytes);
                        }
                    }, token, downloadHeaders, downloadSession,publicOnly:job.PublicMovie);
                if (!segmented) Interlocked.Exchange(ref transfer.AdaptivePayloadBytes, 0);
            }
            if (!segmented)
            {
                lock (gate)
                {
                    job.Total = total;
                    job.Bytes = existing;
                    transfer.AdaptiveBaseBytes = existing;
                    job.HttpCommitted = existing;
                    job.ResumeTag = canResume && response.Content.Headers.ContentEncoding.Count == 0 &&
                        tag is { IsWeak: false } &&
                        (append || !response.Headers.AcceptRanges.Contains("none", StringComparer.OrdinalIgnoreCase))
                        ? tag.ToString() : null;
                    Storage.Save(state);
                }
                await using var input = await response.Content.ReadAsStreamAsync(timeout.Token);
                await using (var output = new FileStream(staging, append ? FileMode.Open : FileMode.CreateNew,
                    FileAccess.Write, FileShare.None, 1, FileOptions.Asynchronous))
                {
                    if (append)
                    {
                        if (output.Length < existing) throw new IOException("Partial file shortened.");
                        if (output.Length > existing) output.SetLength(existing);
                        output.Position = existing;
                    }
                    long bytes = existing, committed = existing;
                    void CommitPrefix()
                    {
                        if (bytes == committed || job.ResumeTag is null) return;
                        output.Flush(flushToDisk: true);
                        lock (gate)
                        {
                            job.HttpCommitted = bytes;
                            try { Storage.Save(state); }
                            catch { job.HttpCommitted = committed; throw; }
                            committed = bytes;
                        }
                    }
                    var buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(65536);
                    using var readTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    try
                    {
                        var tick = Stopwatch.StartNew();
                        int read;
                        while (true)
                        {
                            readTimeout.CancelAfter(TimeSpan.FromSeconds(45));
                            read = await input.ReadAsync(buffer.AsMemory(0, transfer.Pacer.ReadSize(65536)), readTimeout.Token);
                            readTimeout.CancelAfter(Timeout.InfiniteTimeSpan);
                            if (startupWatch is { IsCancellationRequested: false }) startupWatch.Cancel();
                            if (read == 0) break;
                            if (transfer.AdaptiveRequestStarted is not null && transfer.AdaptiveFirstPayloadPending)
                                lock (gate) ObserveAdaptivePayload(job, transfer);
                            if (job.Builtin?.Size is long limit && read > limit - bytes)
                                throw new IOException(I18n.Diagnostic("The file is larger than the preview. Please reload the file list.", "5d25f4b6a1f2"));
                            await transfer.Pacer.Pace(read, token);
                            if (total is long bound && read > bound - bytes)
                                throw new IOException("HTTP body exceeds the promised length.");
                            await output.WriteAsync(buffer.AsMemory(0, read), token);
                            bytes += read;
                            if (bytes - committed >= 8L * 1024 * 1024 && bytes != total) CommitPrefix();
                            if (transfer.AdaptiveRequestStarted is not null) Interlocked.Add(ref transfer.AdaptivePayloadBytes, read);
                            if (tick.ElapsedMilliseconds < 200 &&
                                (transfer.AdaptiveRequestStarted is null || transfer.AdaptiveLastPayload is not null)) continue;
                            lock (gate)
                            {
                                job.Bytes = bytes;
                                if (transfer.AdaptiveRequestStarted is not null) ObserveAdaptivePayload(job, transfer);
                            }
                            tick.Restart();
                        }
                        lock (gate) job.Bytes = bytes;
                        if (total is long expected && bytes != expected)
                            throw new IOException(I18n.Diagnostic("Download was terminated prematurely.", "36609125ea68"));
                        await output.FlushAsync(token);
                        output.Flush(flushToDisk: true);
                    }
                    catch
                    {
                        // Include only writes that completed. Never resume an overlong or full body at EOF.
                        if (total is null || bytes < total) CommitPrefix();
                        throw;
                    }
                    finally { System.Buffers.ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
                }
            }
            token.ThrowIfCancellationRequested();
            await VerifyOutput();
            if (useServerTime && response.Content.Headers.LastModified is { Year: >= 1601 } modified)
            {
                try
                {
                    File.SetCreationTimeUtc(staging, modified.UtcDateTime);
                    File.SetLastWriteTimeUtc(staging, modified.UtcDateTime);
                }
                catch (Exception timestampError) when (timestampError is IOException or UnauthorizedAccessException)
                { Debug.WriteLine(timestampError.Message); }
            }
            result = FinishDownload(staging, folder, ApplyNamePattern(name, job), collisionPolicy);
            status = "Finished";
        }
        catch (DestinationConflictException conflict)
        {
            status = conflict.Skip ? "Skipped" : "Conflict";
            conflictName = conflict.Skip ? null : conflict.OutputName;
            error = conflict.Skip ? "The target file already exists." : $"Conflict of objectives in the case of: {conflict.OutputName}.";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { status = "Paused"; }
        catch (OperationCanceledException)
        {
            error = "network time limit is exceeded.";
            failure = new("timeout", error);
            networkFailure = !workingOnAccountApi;
        }
        catch (ProviderFailureException ex) { failure = ex.Failure; error = failure.Message; }
        catch (FtpChannelException ex)
        { error = ex.Message; failure = new(ex.Issue.Code, error) { Ftp = ex.Issue }; }
        catch (AresDownload.NoSourcesException ex) { error=ex.Message;failure=new("ares-sources-unavailable",error); }
        catch (FastTrackPeersUnavailable ex)
        {
            if (ex.RetryAt is { } retry)
            {
                var earliest = DateTimeOffset.UtcNow.AddSeconds(1);
                if (retry < earliest) retry = earliest;
                error = $"{ex.Message} Next possible call {retry.ToLocalTime():G}.";
                failure = new("fasttrack-peer-busy", error, 503, retry);
            }
            else { error = ex.Message; failure = new("fasttrack-sources-unavailable", error); }
        }
        catch (DashPreviewChangedException ex) { error = ex.Message; failure = new("dash-preview-changed", error); }
        catch (HlsPreviewChangedException ex) { error = ex.Message; failure = new("hls-preview-changed", error); }
        catch (DomainBlockedException ex) { error = ex.Message; failure = new("domain-filter", error); }
        catch (HttpIOException ex) { error = ex.Message; }
        catch (IOException ex) when (ex is Usenet.NewsLoginException or Usenet.NewsTlsException or Usenet.NewsResponseException)
        {
            var (code, _) = Usenet.ServerFailure(ex);
            error = ex.Message;
            failure = new(code, error);
        }
        catch (Usenet.CompletedOutputException ex)
        {
            error = ex.Message;
            failure = new(ex.Changed ? "usenet-receipt-mismatch" : "usenet-receipt-unavailable", error);
        }
        catch (DashPeriodChangedException ex) { error=ex.Message;failure=new("recording-period-changed",error); }
        catch (BroadcastSignalEndedException ex) { error=ex.Message;failure=new("recording-signal-ended",error); }
        catch (IOException ex) { error = ex.Message; networkFailure = !localUsenet && lease?.Transport.IsCompletedSuccessfully != true; }
        catch (FormatException ex) { error = ex.Message; }
        catch (JsonException) when (workingOnAccountApi)
        {
            error = "The account API provided an invalid response.";
            failure = new("provider-response", error);
        }
        catch (UnauthorizedAccessException) { error = "No write access to the destination folder."; }
        catch (HttpRequestException ex) when (ex.InnerException is DomainBlockedException blocked)
        { error = blocked.Message; failure = new("domain-filter", error); }
        catch (HttpRequestException ex)
        {
            error = $"Netzwerkfehler ({ex.HttpRequestError})";
            failure = new("connection", error, ex.StatusCode is HttpStatusCode statusCode ? (int)statusCode : null);
            networkFailure = ex.StatusCode is null && !workingOnAccountApi;
        }
        catch (Exception ex) { error = $"Download failed (){ex.GetType().Name})."; }
        finally
        {
            if (startupWatch is not null)
            {
                startupWatch.Cancel();
                await startupWorker!;
                startupWatch.Dispose();
            }
            bool pluginRetry = false;
            if (job.Plugin is not null && !token.IsCancellationRequested && status is ("Finished" or "Error"))
            {
                try
                {
                    pluginRetry = (await RunPluginEvent(job, transfer, activeTransport,
                        status == "Finished" ? "onDone" : "onError", result, status == "Error" ? error : null, token))?.Retry == true;
                }
                catch (Exception hookError) when (hookError is IOException or FormatException or JsonException or
                    UnauthorizedAccessException or HttpRequestException or OperationCanceledException or System.ComponentModel.Win32Exception)
                {
                    lock (gate) TaskEvent(job, "extension-hook-error");
                }
            }
            bool vpnProcessLost=lease?.Transport.IsCompletedSuccessfully==true && lease.Transport.Result.ExitedUnexpectedly;
            if (secondaryTorrentLease is not null) Return(secondaryTorrentKey!, secondaryTorrentLease);
            if (lease is not null) Return(key, lease);
            bool keep = conflictName is not null ||
                status is ("Paused" or "Error" or "Waiting") &&
                (CanResumeTorrent(job, staging) || CanResumeEd2k(job, staging) || CanResumeUsenet(job, staging) ||
                    HasRecordingPartial(job,staging) ||
                    ftpResume && CanResumeFtp(job, staging) ||
                    canResume && CanResumeHttp(job, staging) ||
                    failure?.Code != "checksum-mismatch" && CanResumeHashedPeerFile(job, staging));
            if (!keep) DeletePartial(staging);
            lock (gate)
            {
                if (dashAttempt is not null)
                {
                    var previous = job.DashAttempts ?? (job.DashLastAttempt is { } prior ? [prior] : []);
                    var finishedAttempt = dashAttempt with { RouteId = transfer.ProfileId };
                    job.DashAttempts = [.. previous.TakeLast(5), finishedAttempt];
                    job.DashLastAttempt = finishedAttempt;
                }
                if (transfer.StoppedBySchedule && !lifetime.IsCancellationRequested && status is ("Paused" or "Error"))
                {
                    status = "Waiting";
                    error = "";
                    failure = null;
                    RecordDecision(job, "weekly-schedule", "The order is waiting for the next window of time.", transfer.ProfileId);
                }
                if (transfer.AdaptiveSignal is string signal && (status is "Paused" or "Error") &&
                    failure?.Code != "domain-filter" && !lifetime.IsCancellationRequested)
                {
                    status = "Error";
                    error = signal;
                    failure = new(transfer.AdaptiveSignalKind == HosterSignal.Startup ? "adaptive-startup-timeout" : "adaptive-stall", error);
                }
                if (hlsAttempt is not null)
                {
                    string taskOutcome = status switch
                    {
                        "Finished" => "finished", "Paused" => "paused", "Waiting" => "waiting", "Conflict" => "conflict",
                        "Skipped" => "skipped", _ => "failed"
                    };
                    job.HlsAttempts = [.. (job.HlsAttempts ?? []).TakeLast(5), hlsAttempt with
                    { RunId = transfer.TransportRunId, RouteId = transfer.ProfileId, TaskOutcome = taskOutcome }];
                }
                if (failure?.RetryAt is DateTimeOffset retry && failure.Code != "fasttrack-peer-busy" &&
                    !(workingOnAccountApi && account is not null))
                {
                    if (!hostBackoff.TryGetValue(transfer.Host, out var previous) || previous < retry)
                        hostBackoff[transfer.Host] = retry;
                }
                if (status == "Error")
                {
                    failure ??= new(workingOnAccountApi ? "provider-error" : "transfer-error", error);
                    job.Failure = failure;
                    RecordDecision(job, failure.Code, failure.Message, transfer.ProfileId);
                    if (failure is { Code: "fasttrack-peer-busy", RetryAt: { } peerRetry } && job.FastTrackQueueRetries < 3 &&
                        !lifetime.IsCancellationRequested && !token.IsCancellationRequested)
                    {
                        job.FastTrackQueueRetries++;
                        job.NotBefore = peerRetry;
                        status = "Waiting";
                    }
                    if (job.Kind is ("hls" or "dash") && failure is { RetryAt: { } mediaRetry } &&
                        job.MediaQueueRetries < 3 && !lifetime.IsCancellationRequested && !token.IsCancellationRequested)
                    {
                        job.MediaQueueRetries++;
                        job.NotBefore = job.NotBefore > mediaRetry ? job.NotBefore : mediaRetry;
                        status = "Waiting";
                        RecordDecision(job, "media-provider-cooldown", failure.Message, transfer.ProfileId);
                    }
                }
                else if (status == "Finished")
                {
                    job.Failure = null;
                    if (!recoveredUsenet) LogCompletion(job, transfer);
                    if (!recoveredUsenet) AdaptiveCompletion(job, transfer);
                    RecordDecision(job, "finished", recoveredUsenet ? "The locally audited Usenet edition was adopted." :
                        "The file has been saved.", recoveredUsenet ? null : transfer.ProfileId);
                }
                if (account is not null && ReferenceEquals(FindAccount(account.Name), account))
                {
                    if (workingOnAccountApi || usedHostHeader) StoreProviderCooldown(account, failure);
                    if (status == "Error" && (workingOnAccountApi || usedHostHeader && failure?.Code == "authentication"))
                        SaveAccountOutcome(account, failure);
                    else if (status == "Finished" && (account.LastAttemptAt is null || account.LastAttemptAt <= attemptAt))
                    {
                        if (usedHostHeader) account.CheckedAt = DateTimeOffset.UtcNow;
                        SaveAccountOutcome(account, null);
                    }
                }
                if (status == "Paused" && !localUsenet && transfer.Reassign && !lifetime.IsCancellationRequested &&
                    (!transfer.AutomaticReassign || state.Settings.AutomaticIpSwitches))
                {
                    job.TriedRoutes = [.. job.TriedRoutes, transfer.ProfileId];
                    status = "Waiting";
                    RecordDecision(job, "switch-waiting", "Order awaits another approved exit.", transfer.ProfileId);
                }
                if (status == "Error" && transfer.Restart && !lifetime.IsCancellationRequested)
                {
                    status = "Waiting";
                    error = "";
                }
                else if (status is "Conflict" or "Skipped")
                {
                    if (!recoveredUsenet) LogCompletion(job, transfer);
                    RecordDecision(job, status == "Conflict" ? "destination-conflict" : "skipped", error, transfer.ProfileId);
                }
                if (status == "Error" && failure?.Code != "domain-filter" && pluginRetry && job.PluginRetries < 3 && !token.IsCancellationRequested &&
                    !lifetime.IsCancellationRequested && !networkFailure)
                {
                    job.PluginRetries++;
                    status = "Waiting";
                    error = "";
                    RecordDecision(job, "extension-retry", "The extension requested a repeat on the same app route.", transfer.ProfileId);
                }
                if (status == "Error" && AdaptiveTask(job) && failure is { HttpStatus: 429, RetryAt: { } hostRetry } &&
                    job.AdaptiveRateLimitRetries < 3 && !lifetime.IsCancellationRequested)
                {
                    job.AdaptiveRateLimitRetries++;
                    job.NotBefore = hostRetry;
                    status = "Waiting";
                    error = "";
                    RecordDecision(job, "adaptive-host-cooldown", "The order is tried again after the hoster's waiting time.", transfer.ProfileId);
                }
                else if (status == "Error" && failure?.Code != "domain-filter" && (transfer.AdaptiveSignal is not null ||
                    !token.IsCancellationRequested && failure?.RetryAt is null &&
                    (networkFailure || failure?.Code is "timeout" or "connection" || failure?.HttpStatus == 408)) &&
                    QueueAdaptiveRetry(job, transfer, transfer.AdaptiveSignal ?? "Connection time limit"))
                {
                    status = "Waiting";
                    error = "";
                }
                else if (status == "Error" && failure?.Code != "domain-filter" && !AdaptiveTask(job) && !token.IsCancellationRequested &&
                    QueueCountryRetry(job, transfer, networkFailure, failure))
                {
                    status = "Waiting";
                    error = "";
                }
                else if (status == "Error" && state.Settings.AutomaticIpSwitches && !AdaptiveTask(job) && networkFailure && !token.IsCancellationRequested &&
                    state.Settings.RouteRetryMode == "legacy" && DownloadCandidates().Any(route => CanSwitch(job, transfer, route)))
                {
                    job.TriedRoutes = [.. job.TriedRoutes, transfer.ProfileId];
                    status = "Waiting";
                    error = "";
                    RecordDecision(job, "switch-waiting", "After the connection error, another permitted output is checked.", transfer.ProfileId);
                }
                job.Status = status;
                if(job.Recording!=null && job.BroadcastContinuationId==null && !job.BroadcastManualStop &&
                    status is ("Paused" or "Error" or "Waiting"))
                {
                    string? interrupted=lifetime.IsCancellationRequested?"app-ended":
                        transfer.StoppedBySchedule?"schedule":vpnProcessLost?"vpn-lost":
                        failure?.Code is "recording-period-changed"?"period-change":
                        failure?.RetryAt>DateTimeOffset.UtcNow?"provider-cooldown":
                        networkFailure || failure?.Code is ("connection" or "recording-signal-ended")?"signal-lost":null;
                    if(interrupted!=null)
                    {
                        job.BroadcastInterruption=interrupted;job.BroadcastInterruptedAt=DateTimeOffset.UtcNow;
                        if(status=="Waiting" && HasRecordingPartial(job,staging))job.Status=status="Paused";
                        nextContinuationCheck=DateTimeOffset.UtcNow.AddSeconds(10);
                    }
                }
                if(job.Recording!=null && status=="Waiting" && HasRecordingPartial(job,staging))
                {
                    job.Status=status="Paused";
                    if(string.IsNullOrEmpty(error))error="Reception can be continued as a further receiving part.";
                }
                if(status is "Error" or "Waiting" && (failure?.Code is "fasttrack-sources-unavailable" or "ares-sources-unavailable" ||
                    failure?.HttpStatus is 404 or 410))
                    TaskEvent(job,"missing-source");
                if(status is "Error" or "Waiting" && !lifetime.IsCancellationRequested &&
                    vpnProcessLost)
                    TaskEvent(job,"vpn-lost");
                TaskEvent(job, TaskStatus(job) switch { "waiting" => "queued", var current => current });
                if (status != "Waiting") individualStarts.Remove(job.Id);
                job.TransferTime += DateTimeOffset.UtcNow - attemptAt;
                if (status == "Finished" && !recoveredUsenet && profile is not null && lastSuccessfulRoutes.Count < 4096)
                    lastSuccessfulRoutes[job.Host] = profile.Id;
                job.Error = error;
                job.PendingOutputName = conflictName;
                var sinceSample = Stopwatch.GetElapsedTime(transfer.NextSample).TotalSeconds;
                if (sinceSample > 0 && job.Bytes > transfer.LastBytes)
                    AddTaskSample(job, job.Bytes, (job.Bytes - transfer.LastBytes) / sinceSample);
                job.File = keep ? staging : result;
                if (keep)
                {
                    if(HasRecordingPartial(job,staging))job.Bytes=RecordingPartialBytes(staging);
                    if (conflictName is null && job.Kind is ("http" or "youtube" or "ftp" or "ed2k" or "gnutella" or "ares" or "fasttrack"))
                        job.Bytes = job.Kind is "http" or "youtube" && job.HttpCommitted is long saved
                            ? saved : new FileInfo(staging).Length;
                }
                else
                {
                    job.ResumeTag = null;
                    job.HttpCommitted = null;
                    if (status == "Waiting") { job.Bytes = 0; job.Total = null; }
                }
                job.BytesPerSecond = 0;
                if (status == "Finished")
                {
                    if (loadedTorrent is not null)
                    {
                        job.TorrentData ??= Convert.ToBase64String(loadedTorrent);
                        if (canAutoSeed && !job.TorrentSeedingConfigured && job.TorrentSeedMinutes == 0)
                        {
                            job.TorrentSeedMinutes = state.Settings.TorrentAutoSeedMinutes;
                            job.TorrentUploadLimitKiB = state.Settings.TorrentAutoSeedUploadKiB;
                            job.TorrentSeedRatioPercent = state.Settings.TorrentAutoSeedRatioPercent;
                        }
                    }
                    job.ResolvedAccountLink = null;
                    job.ResolvedAccountAt = null;
                    job.CompletedAt = DateTimeOffset.UtcNow;
                    job.ContentProof = null;
                    job.OwnedOutput = result.Length > 0;
                }
                if (job.Kind == "usenet") EndUsenetAttempt(job, TaskStatus(job), DateTimeOffset.UtcNow, failure?.Code);
                if (job.Kind is "torrent" or I2pTorrentKind) RetainTorrentDiagnostics(job, transfer);
                if (job.Kind == I2pTorrentKind) RetainI2pDownload(job, transfer, status);
                if (job.Kind == "ed2k") RetainEd2kDiagnostics(job, transfer);
                RetainDownloadTransport(job, transfer, failure?.Code);
                running.Remove(job.Id);
                transfer.Pacer.Dispose();
                transfer.Cancellation.Dispose();
                var archivePlan = status == "Finished" ? PrepareAutomaticArchive(job) : null;
                try
                {
                    if (job.Plugin is not null && status == "Finished") SaveAfterPluginJobChange();
                    else Storage.Save(state);
                }
                catch
                {
                    if (archivePlan is not null && job.Archive is { } pendingArchive)
                        job.Archive = pendingArchive with { Status = "failed", Error = "The unpacking order could not be stored." };
                    throw;
                }
                if (job.Kind == "usenet" && !keep) Usenet.ClearCompletion(staging);
                if(status=="Error" && job.Recording is {TryAlternativeOnFailure:true} failedRecording &&
                    failedRecording.End>DateTimeOffset.UtcNow.AddMinutes(1))
                    nextBroadcastCheck=default;
                if (archivePlan is not null) LaunchArchiveWork(archivePlan);
                if (status == "Finished" && job.TorrentSeedMinutes > 0) StartTorrentSeed(job);
                if (status == "Finished" && archivePlan == null) ScheduleContentIndex(job);
            }
        }

        void SaveResumeTag(string? stamp)
        {
            lock (gate)
            {
                if (job.ResumeTag == stamp) return;
                var previous = job.ResumeTag;
                job.ResumeTag = stamp;
                try { Storage.Save(state); }
                catch { job.ResumeTag = previous; throw; }
            }
        }

        void CountTorrentPiece(bool first, int bytes)
        {
            lock (gate)
            {
                if (first) job.TorrentPrimaryPieceBytes += bytes;
                else job.TorrentSecondaryPieceBytes += bytes;
            }
        }

        int TorrentUploadLimit()
        {
            lock (gate)
            {
                if (job.TorrentSeedMinutes > 0) return job.TorrentUploadLimitKiB;
                return canAutoSeed && !job.TorrentSeedingConfigured && state.Settings.TorrentAutoSeedMinutes > 0
                    ? state.Settings.TorrentAutoSeedUploadKiB : 0;
            }
        }

        async Task<(Transport Transport, TorrentDiscoveryPolicy Policy)?> OpenSecondaryTorrentRoute(CancellationToken ct)
        {
            TorrentDiscoveryPolicy policy;
            Profile secondProfile;
            string secondTransportKey;
            lock (gate)
            {
                if (job.TorrentSecondaryRoute is not { } requested) return null;
                transfer.SecondaryTransport = new(requested, "requested", DateTimeOffset.UtcNow, null, null, []);
                if (profile is null || !IsGopeedRoute(profile) || !TunnelRouteReady(profile) || requested == profile.Id)
                    return SecondaryOutcome("ineligible");
                var second = DownloadCandidates().OfType<Profile>().FirstOrDefault(item => item.Id == requested &&
                    IsGopeedRoute(item) && TorrentLayersAllowed(state.Settings, item));
                if (second is null || !TunnelRouteReady(second) || !IntakeOptions(job, [second], null).Any(option => option.Id == second.Id))
                    return SecondaryOutcome("ineligible");
                var secondCore = CoreFor(second);
                var secondKey = TransportKey(second, secondCore);
                transfer.SecondaryTransport = transfer.SecondaryTransport with
                { SelectedRouteLabel = second.Name, ConfiguredPath = CaptureDownloadPath(second, secondKey) };
                if (secondKey == key) return SecondaryOutcome("same-transport");
                secondProfile = second;
                secondTransportKey = secondKey;
                secondaryTorrentLease = Borrow(secondKey, second, secondCore);
                secondaryTorrentKey = secondKey;
                transfer.SecondaryProfileId = second.Id;
                policy = (CurrentTorrentPolicy() with
                {
                    ObserveDht = node => ObserveDht(second, secondKey, node),
                    DhtContacts = WithMainlineSeeds(RecentDhtContacts(second, secondKey),
                        IsDhtAppRoute(second) ? state.Settings.LocalMainlineSeeds : null)
                }).Restrict(job.TorrentPeerSources);
            }
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(30));
            try
            {
                var second = await secondaryTorrentLease.Transport.WaitAsync(deadline.Token);
                lock (gate)
                    transfer.SecondaryTransport = transfer.SecondaryTransport! with
                    { Outcome = "transport-open", ReadyAt = DateTimeOffset.UtcNow, OpenedPath = second.OpenedPath };
                if (!second.SupportsPeerTcp || activeTransport is null) return SecondaryOutcome("peer-tcp-unavailable");
                var firstExit = ReadIntakeExit(activeTransport, deadline.Token);
                var secondExit = ReadIntakeExit(second, deadline.Token);
                try { await Task.WhenAll(firstExit, secondExit); }
                finally
                {
                    lock (gate)
                    {
                        var checkedAt = DateTimeOffset.UtcNow;
                        if (firstExit.IsCompletedSuccessfully && firstExit.Result is { } primaryAddress)
                            transfer.ExitObservation = new(primaryAddress, checkedAt);
                        if (secondExit.IsCompletedSuccessfully && secondExit.Result is { } secondaryAddress)
                            transfer.SecondaryTransport = transfer.SecondaryTransport! with { Exit = new(secondaryAddress, checkedAt) };
                    }
                }
                if (firstExit.Result is null || secondExit.Result is null) return SecondaryOutcome("exit-unconfirmed");
                if (firstExit.Result == secondExit.Result) return SecondaryOutcome("shared-exit");
                lock (gate)
                {
                    var current = DownloadCandidates().OfType<Profile>().FirstOrDefault(item => item.Id == secondProfile.Id);
                    if (!TunnelUnderlayReady() || !TunnelRouteReady(profile!) || job.TorrentSecondaryRoute != secondProfile.Id ||
                        current is null || !IsGopeedRoute(current) || !TorrentLayersAllowed(state.Settings, current) ||
                        !TunnelRouteReady(current) || TransportKey(current, CoreFor(current)) != secondTransportKey ||
                        !IntakeOptions(job, [current], null).Any(option => option.Id == current.Id))
                        return SecondaryOutcome("route-changed");
                    SecondaryOutcome("usable");
                    TaskEvent(job, "torrent-second-route");
                }
                return (second, policy);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            { SecondaryOutcome("cancelled"); throw; }
            catch (OperationCanceledException)
            { return SecondaryOutcome("timeout"); }
            catch (Exception error) when (ProbeError(error))
            { return SecondaryOutcome("failed"); }

            (Transport Transport, TorrentDiscoveryPolicy Policy)? SecondaryOutcome(string outcome)
            {
                lock (gate) transfer.SecondaryTransport = transfer.SecondaryTransport! with { Outcome = outcome, DecidedAt = DateTimeOffset.UtcNow };
                return null;
            }
        }

        async Task VerifyOutput(string? path = null)
        {
            if (ExpectedHash.Parse(job.ExpectedChecksum) is not { } expected) return;
            var checksum = await ReadChecksum(path ?? staging, expected, token);
            lock (gate)
            {
                job.Checksum = checksum;
                if (checksum.Matches == false) job.ResumeTag = null;
            }
            if (checksum.Matches == false)
            {
                failure = new("checksum-mismatch", $"The {checksum.Algorithm}-The checksum is not correct.");
                throw new IOException(failure.Message);
            }
        }
    }

    private static void DeletePartial(string path)
    {
        if (!Path.GetFileName(path).StartsWith(".dna-", StringComparison.Ordinal) || !path.EndsWith(".part", StringComparison.Ordinal)) return;
        try
        {
            if (Directory.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0)
                Directory.Delete(path, recursive: true);
            else File.Delete(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private static bool CanResume(DownloadItem job, string path) =>
        CanResumeHttp(job, path) || CanResumeTorrent(job, path) || CanResumeEd2k(job, path) ||
        CanResumeFtp(job, path) || CanResumeUsenet(job, path) || CanResumeHashedPeerFile(job, path) || HasRecordingPartial(job,path);

    private static bool HasRecordingPartial(DownloadItem job,string path) =>
        job.Recording!=null && MatchesStagingName(job,path) && RecordingPartialBytes(path)>0;

    private static void RecoverRecordingStaging(string path)
    {
        try
        {
            _=LocalShareFiles.ValidateLocalOutputDirectory(Path.GetDirectoryName(path)!);
            string tracks=path+".tracks",ready=path+".ready";
            if(!File.Exists(path) && !Directory.Exists(path) && Directory.Exists(tracks) &&
                (File.GetAttributes(tracks)&FileAttributes.ReparsePoint)==0)
                Directory.Move(tracks,path);
            if(File.Exists(ready) && (File.GetAttributes(ready)&FileAttributes.ReparsePoint)==0)
            {
                if(Directory.Exists(path) && (File.GetAttributes(path)&FileAttributes.ReparsePoint)==0 &&
                    !File.Exists(Path.Combine(path,"combined.mkv.partial")))
                    File.Move(ready,Path.Combine(path,"combined.mkv.partial"));
                else if(!File.Exists(path) && !Directory.Exists(path))File.Move(ready,path);
            }
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or FormatException or ArgumentException){}
    }

    private static long RecordingPartialBytes(string path)
    {
        if(File.Exists(path) && (File.GetAttributes(path)&FileAttributes.ReparsePoint)==0)return new FileInfo(path).Length;
        if(!Directory.Exists(path) || (File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)return 0;
        long Size(string name)
        {
            string file=Path.Combine(path,name);
            return File.Exists(file) && (File.GetAttributes(file)&FileAttributes.ReparsePoint)==0?new FileInfo(file).Length:0;
        }
        return Size("video.track")+Size("audio.track");
    }

    private static bool CanResumeHashedPeerFile(DownloadItem job, string path) =>
        (job.Kind is "gnutella" or "ares" || job.Kind == "fasttrack" && FastTrackDownload.HasResumeMarker(job.ResumeTag)) &&
        MatchesStagingName(job, path) && File.Exists(path) && new FileInfo(path).Length > 0;

    private static bool CanResumeUsenet(DownloadItem job, string path) =>
        job.Kind == "usenet" && MatchesStagingName(job, path) && Usenet.HasCheckpoint(path);

    private static bool CanResumeHttp(DownloadItem job, string path) =>
        job.Kind is "http" or "youtube" && job.ResumeTag is not null && MatchesStagingName(job, path) &&
        File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0 &&
        new FileInfo(path).Length is long length && length > 0 &&
        (job.HttpCommitted is null || job.HttpCommitted > 0 && job.HttpCommitted <= length);

    private static bool CanResumeTorrent(DownloadItem job, string path) =>
        job.Kind is ("torrent" or I2pTorrentKind) && job.TorrentData is not null && MatchesStagingName(job, path) &&
        (File.Exists(path) || Directory.Exists(path));

    private static bool CanResumeEd2k(DownloadItem job, string path) =>
        job.Kind == "ed2k" && MatchesStagingName(job, path) && Ed2kTransfer.CanResume(job.Url, path, job.ResumeTag);

    private static bool CanResumeFtp(DownloadItem job, string path) => job.Kind == "ftp" && MatchesStagingName(job, path) &&
        File.Exists(path) && Ftp.CanResume(job.ResumeTag, new FileInfo(path).Length);

    private static bool MatchesStagingName(DownloadItem job, string path) =>
        Path.GetFileName(path).Equals($".dna-{job.Id}.part", StringComparison.Ordinal);

    private static string FileName(HttpResponseMessage response)
    {
        var disposition = response.Content.Headers.ContentDisposition;
        var name = disposition?.FileNameStar ?? disposition?.FileName?.Trim('"') ??
            Uri.UnescapeDataString(response.RequestMessage?.RequestUri?.Segments.LastOrDefault() ?? "");
        return SanitizeFileName(name);
    }

    internal static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var safe = new string(name.Select(character => invalid.Contains(character) ? '_' : character).Take(140).ToArray()).Trim().TrimEnd('.');
        if (safe.Length == 0) return "download";
        var stem = safe.Split('.')[0].TrimEnd();
        if (System.Text.RegularExpressions.Regex.IsMatch(stem, @"^(CON|PRN|AUX|NUL|COM[0-9¹²³]|LPT[0-9¹²³])$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase)) return "_" + safe;
        return safe;
    }

    private static string Finish(string staging, string folder, string name, Action<string>? beforeMove = null)
    {
        for (var index = 0; index < 10000; index++)
        {
            var candidate = index == 0 ? name : $"{Path.GetFileNameWithoutExtension(name)} ({index}){Path.GetExtension(name)}";
            var path = Path.Combine(folder, candidate);
            if (beforeMove is not null && (File.Exists(path) || Directory.Exists(path))) continue;
            beforeMove?.Invoke(path);
            try
            {
                if (Directory.Exists(staging)) Directory.Move(staging, path);
                else File.Move(staging, path);
                return path;
            }
            catch (IOException) when (File.Exists(path) || Directory.Exists(path)) { }
        }
        throw new IOException(I18n.Diagnostic("No free filename.", "4a8a9e6f46dc"));
    }

    public static Uri WebUrl(string input)
    {
        if (!Uri.TryCreate(input.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
            uri.Host.Length == 0 || uri.UserInfo.Length != 0)
            throw new FormatException(I18n.Diagnostic("An HTTP or HTTPS link is expected without access data in the address.", "d88618cefd8e"));
        if (IsOnion(uri.IdnHost) && !System.Text.RegularExpressions.Regex.IsMatch(uri.IdnHost,
            @"^[a-z2-7]{56}\.onion$", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            throw new FormatException(I18n.Diagnostic("Invalid Tor v3 onion address.", "9e9eac5b85a7"));
        return uri;
    }

    internal static bool IsOnion(string host) => host.TrimEnd('.').EndsWith(".onion", StringComparison.OrdinalIgnoreCase);

    private bool Suitable(DownloadItem job, Profile? profile)
    {
        if(job.PublicMovie && (profile==null || !EligibleExternalProfile(profile)))return false;
        if(job.MediaRouteCountry is {Length:>0} country && (profile==null || MovieCountry(profile)!=country))return false;
        if (profile is { Enabled: false, TorrentOnly: true } && job.Kind != "torrent") return false;
        var id = profile?.Id ?? "direct";
        if (job.TriedRoutes.Contains(id) || job.AvoidRoutes.Contains(id) ||
            (job.RequiredRoute is not null && job.RequiredRoute != id && !(job.CountryRetryActive && CanUseCountryRetry(job))))
            return false;
        if (job.Kind == "ed2k")
            return Ed2kAccess.CanDownload(state.Settings) && profile is not null && IsEd2kVpn(profile) &&
                (!Ed2kAccess.UsesKad(state.Settings) || Ed2kSupportsKad(profile));
        if (job.Kind == "gnutella") return IsGnutellaVpn(profile);
        if (job.Kind == "ares") return IsAresVpn(profile);
        if (job.Kind == "fasttrack") return IsFastTrackVpn(profile);
        if (job.Kind == I2pTorrentKind) return IsI2pTorrentRoute(profile);
        if (profile?.Id == I2pTorrentRoute) return false;
        if (profile is not null && !IsDownloadRouteFor(job, profile)) return false;
        if (id == I2pRoute || IsI2p(job.Host))
            return state.I2p.Enabled && id == I2pRoute && IsI2p(job.Host) && job.Kind is ("http" or "hls" or "dash");
        if (job.Kind == "youtube")
            return profile is not null && profile.Id != NativeWindowsRoute && profile.Type is not ("tor" or "socks4" or "socks4a");
        if (id == NativeWindowsRoute)
            return job.RequiredRoute == NativeWindowsRoute && (job.Kind is "http" or "hls" or "dash") &&
                !IsOnion(job.Host) && NativeDownloadAllowed() &&
                (job.Kind != "http" || DownloadSessionFor(WebUrl(job.Url)) is null);
        if (profile is null && DesktopPlatform.Wine && !LocalHttp(job) && job.RequiredRoute != DirectRoute) return false;
        if (profile is null) return (job.RequiredRoute == DirectRoute || CanUseDefaultDirectNews(job) || !job.BatchDistinctExit) &&
            MayUseDirect(job, FindAccount(job.AccountName));
        if (job.Kind == "usenet") return profile is not null && state.NewsServer is { } server &&
            (job.RequiredRoute is not null || job.BatchDistinctExit || server.RouteId == profile.Id) && SupportsNews(profile);
        if (IsOnion(job.Host)) return profile?.Type == "tor" && job.Kind is "http" or "hls" or "dash" or "nzb";
        if (profile?.Type == "tor" && job.RequiredRoute is null) return false;
        if (job.Kind == "torrent" && profile is not null && !TorrentLayersAllowed(state.Settings, profile)) return false;
        if (job.Kind == "torrent")
        {
            var methods = TorrentDiscoveryMethods(job);
            if (methods == TorrentDiscoveryRoute.None) return false;
            if (Torrent.RequiresUdp(methods))
                return profile?.Id == LauncherWindowsVpn || profile is not null && Transport.ProfileSupportsTrackerUdp(profile);
        }
        return job.Kind is not ("torrent" or "ftp") || profile is not null && profile.Type is not ("socks4" or "socks4a" or "tor");
    }

    private static string? RecentExit(Profile? profile) =>
        profile?.ExitCheckedAt >= DateTimeOffset.UtcNow.AddMinutes(-30) ? profile.ExitAddress : null;

    public async Task<object> RunUntilIdle(CancellationToken token)
    {
        Queue(true);
        // Let the next scheduler cycle claim available work before observing idle.
        await Task.Delay(350, token);
        while (true)
        {
            lock (gate)
            {
                if (running.Count == 0 && activeArchives.Count == 0)
                {
                    var routes = DownloadCandidates(includeI2p: true).ToArray();
                    var now = DateTimeOffset.UtcNow;
                    var retryLimit = now.AddSeconds(30);
                    bool dueSoon = DispatchQueue(includeDelayed: true).Any(job => AdaptiveTask(job) &&
                        job.NotBefore > now && job.NotBefore <= retryLimit);
                    if (!dueSoon && !DispatchQueue().Any(job =>
                    {
                        var decision = WaitingDispatch(job, routes);
                        return decision.Ready || AdaptiveTask(job) && decision.Code is ("host-cooldown" or "adaptive-exit-wait") &&
                            decision.RetryAt > now && decision.RetryAt <= retryLimit;
                    }))
                        return Snapshot();
                }
            }
            await Task.Delay(250, token);
        }
    }

    public async ValueTask DisposeAsync()
    {
        StopPortableTor();
        await lifetime.CancelAsync().ConfigureAwait(false);
        FinishAirPlayPairings();
        await FinishTheaterRelays().ConfigureAwait(false);
        await FinishDlnaLibrary().ConfigureAwait(false);
        await FinishDaapLibrary().ConfigureAwait(false);
        await FinishNearbySend().ConfigureAwait(false);
        await FinishNearbyReceive().ConfigureAwait(false);
        await FinishQuickShare().ConfigureAwait(false);
        await FinishHuaweiShare().ConfigureAwait(false);
        await FinishHuaweiReceive().ConfigureAwait(false);
        await FinishXiaomiQr().ConfigureAwait(false);
        await FinishXiaomiQrSend().ConfigureAwait(false);
        await FinishXiaomiLyra().ConfigureAwait(false);
        await FinishXiaomiMirror().ConfigureAwait(false);
        await FinishXiaomiClipboard().ConfigureAwait(false);
        await FinishXiaomiCamera().ConfigureAwait(false);
        await FinishXiaomiLogin().ConfigureAwait(false);
        await FinishMtaShare().ConfigureAwait(false);
        await FinishMtaPairing().ConfigureAwait(false);
        await FinishQuickReceive().ConfigureAwait(false);
        await FinishAirDrop().ConfigureAwait(false);
        await FinishNativeAwdl().ConfigureAwait(false);
        await FinishMiracastSend().ConfigureAwait(false);
        await FinishAirPlayRelay().ConfigureAwait(false);
        await FinishAirPlayReceive().ConfigureAwait(false);
        await FinishCdp().ConfigureAwait(false);
        await FinishDlnaReceive().ConfigureAwait(false);
        await FinishObex().ConfigureAwait(false);
        await FinishObexFtp().ConfigureAwait(false);
        await FinishObexFtpShare().ConfigureAwait(false);
        await FinishKde().ConfigureAwait(false);
        await FinishWebDav().ConfigureAwait(false);
        await FinishSmb().ConfigureAwait(false);
        await FinishSmbShare().ConfigureAwait(false);
        await FinishSshFiles().ConfigureAwait(false);
        await FinishFtpShare().ConfigureAwait(false);
        await FinishPrivateFtp().ConfigureAwait(false);
        await FinishNfs().ConfigureAwait(false);
        await FinishNfsShare().ConfigureAwait(false);
        await FinishSshShare().ConfigureAwait(false);
        await FinishSyncthing().ConfigureAwait(false);
        await FinishWebRtcSignal().ConfigureAwait(false);
        await FinishWebRtc().ConfigureAwait(false);
        await FinishWebRtcMedia().ConfigureAwait(false);
        await FinishPrivateMedia().ConfigureAwait(false);
        await FinishSubsonic().ConfigureAwait(false);
        await FinishDlnaClient().ConfigureAwait(false);
        await FinishAppleUsb().ConfigureAwait(false);
        await FinishCarlink().ConfigureAwait(false);
        await FinishAndroidAuto().ConfigureAwait(false);
        await FinishSnapcastListen().ConfigureAwait(false);
        await FinishSlimProto().ConfigureAwait(false);
        await FinishSnapcastBroadcast().ConfigureAwait(false);
        await FinishDacpPair().ConfigureAwait(false);
        await FinishNzbBridges().ConfigureAwait(false);
        await FinishTorShare().ConfigureAwait(false);
        await FinishSearchRuns().ConfigureAwait(false);
        Task[] indexing;
        lock (gate) indexing = pendingContent.ToArray();
        await Task.WhenAll(indexing).ConfigureAwait(false);
        if (deliveryWorker is not null) await deliveryWorker.ConfigureAwait(false);
        await OpenNapStop().ConfigureAwait(false);
        await StopEd2kSharing().ConfigureAwait(false);
        await StopGnutellaSharing().ConfigureAwait(false);
        Task[] roomWork;
        lock (gate) roomWork = legacyRooms.Values.Select(room => room.Worker).ToArray();
        await Task.WhenAll(roomWork).ConfigureAwait(false);
        await scheduler.ConfigureAwait(false);
        if (rssTick is not null) await rssTick.ConfigureAwait(false);
        if (podcastTick is not null) await podcastTick.ConfigureAwait(false);
        if (feedWork is not null) await feedWork.ConfigureAwait(false);
        if (broadcastWork is not null) await broadcastWork.ConfigureAwait(false);
        if (telegramBackgroundRefresh is not null) await telegramBackgroundRefresh.ConfigureAwait(false);
        if (telegramWorksReview is not null) await telegramWorksReview.ConfigureAwait(false);
        if (launcherMonitor is not null) await launcherMonitor.ConfigureAwait(false);
        if (autoProbe is not null) await autoProbe.ConfigureAwait(false);
        if (idleServiceProbe is not null) await idleServiceProbe.ConfigureAwait(false);
        if (tunnelChecksRunning is not null) await tunnelChecksRunning.ConfigureAwait(false);
        if (trackerRefresh is not null) await trackerRefresh.ConfigureAwait(false);
        automaticChecks?.Dispose();
        Task[] downloads;
        lock (gate) downloads = running.Values.Select(transfer => transfer.Task).ToArray();
        await Task.WhenAll(downloads).ConfigureAwait(false);
        Task[] seedWork;
        lock (gate) seedWork = torrentSeeds.Values.Select(seed => seed.Work).ToArray();
        await Task.WhenAll(seedWork).ConfigureAwait(false);
        downloadPacer.Dispose();
        scheduledUploadPacer.Dispose();
        Task[] archiveWork, manualWork;
        lock (gate)
        {
            archiveWork = activeArchives.Values.Select(archive => archive.Work).ToArray();
            manualWork = manualArchiveWork.ToArray();
        }
        await Task.WhenAll(archiveWork).ConfigureAwait(false);
        await Task.WhenAll(manualWork).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        archiveSlot.Dispose();
        Task[] appShutdown;
        lock (gate)
        {
            foreach (var id in gateways.Keys.ToArray()) CloseAppGateway(id);
            appShutdown = closedGateways.ToArray();
        }
        await Task.WhenAll(appShutdown).ConfigureAwait(false);
        lock (gate)
        {
            foreach (var pair in transports.ToArray()) RemoveLease(pair.Key, pair.Value);
            directPermission.Dispose();
        }
        lifetime.Dispose();
    }
}
