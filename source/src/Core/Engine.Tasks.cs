namespace MultiTunnelDL.Core;

public sealed record TaskOverview(string Id, string Name, string Host, string Protocol, string Status,
    long Bytes, long? Total, double BytesPerSecond, string? Route, string? Account, string? Package = null,
    int Priority = 0, DateTimeOffset? CompletedAt = null, DateTimeOffset? NotBefore = null, string? Phase = null,
    string? Category = null, string[]? Tags = null, SearchMedia? Media = null)
{
    public string? SearchSource { get; init; }
    public SearchRunOrigin? SearchRunOrigin { get; init; }
    public BrowserDownloadOrigin? BrowserOrigin { get; init; }
    public FastTrackImportOrigin? FastTrackImport { get; init; }
    public string? CategoryBasis { get; init; }
}
public sealed record TaskActionFailure(string Id, string Reason);
public sealed record TaskBatchResult(int Changed, TaskActionFailure[] Skipped);
public sealed record AudioMetadataUpdate(string? Artist = null, string? Album = null, int? BitrateKbps = null);
public sealed record TaskClassification(string? Category = null, string[]? Tags = null, AudioMetadataUpdate? Audio = null);
public sealed record TaskMediaSidecars(string Id, string? Subtitle, string? Lyrics,bool AutomaticSubtitle=false,string? SubtitleSourceId=null);
public sealed record TaskMediaSidecarUpdate(string? Kind, string? Path = null, string? SourceId = null, bool Clear = false,bool Automatic=false);
public sealed record TaskProperties(string? Package, string? Folder, string? NamePattern, string? Comment, int Priority, bool CanChangeOutput,
    int DownloadLimitKiB = 0, DateTimeOffset? NotBefore = null, string? Category = null, string[]? Tags = null)
{
    public AudioMetadataUpdate? Audio { get; init; }
}
public sealed record DownloadTaskDetails(TaskOverview Task, DownloadDecision Decision, string Source, string? Output,
    string? Destination, string? Comment, TimeSpan TransferTime, double? AverageRate, TimeSpan? Remaining, bool CanDeleteOutput,
    string? ExpectedChecksum = null, FileChecksumResult? Checksum = null, ArchiveTaskStatus? Archive = null, int DownloadLimitKiB = 0,
    string? PendingOutputName = null, bool CanRetryArchive = false)
{
    public BuiltinPluginEvidence? Builtin { get; init; }
    public bool HttpCertificateExceptionUsed { get; init; }
    public string? RequiredRouteId { get; init; }
    public DownloadTransportRun[] TransportRuns { get; init; } = [];
    public UsenetDownloadSource[]? UsenetSources { get; init; }
    public UsenetRoutePlan? UsenetPlan { get; init; }
    public UsenetTransferMetrics? UsenetMetrics { get; init; }
    public UsenetTransferAttempt[]? UsenetAttempts { get; init; }
    public ArchiveTaskStatus[] PreviousArchiveAttempts { get; init; } = [];
    public I2pDownloadRun[]? I2pDownloadRuns { get; init; }
    public TorrentPeerSources? TorrentPeerSources { get; init; }
    public BiglyBtSwarmOrigin? BiglyBtSwarm { get; init; }
    public BiglyBtProfileOrigin? BiglyBtProfile { get; init; }
    public LinkIntakeReceipt? LinkIntake { get; init; }
    public UsenetNzbManifest? NzbManifest { get; init; }
    public NzbMetadataAcquisition? NzbMetadata { get; init; }
    public GnutellaCandidate[]? GnutellaCandidates { get; init; }
    public AresDownloadEvidence? AresDownload { get; init; }
    public bool? AresSourceDiscoveryAllowed { get; init; }
    public GnutellaPeerAttempt[]? GnutellaPeers { get; init; }
    public GnutellaMojitoReceipt[]? GnutellaMojitoLookups { get; init; }
    public FastTrackTransferReceipt? FastTrackTransfer { get; init; }
    public FastTrackPeerAttempt[]? FastTrackAttempts { get; init; }
    public FastTrackPeerWait[]? FastTrackPeerWaits { get; init; }
    public FastTrackLookupReceipt[]? FastTrackLookups { get; init; }
    public string[]? FastTrackRunIds { get; init; }
    public bool? UsenetPar2Repair { get; init; }
    public ArchiveTaskPolicy? ArchivePolicy { get; init; }
    public string[] MatchedPackageRules { get; init; } = [];
    public ExtensionTaskVersion? Extension { get; init; }
    public string? DashOutput { get; init; }
    public string? DashLanguage { get; init; }
    public string? DashAudioSelection{get;init;}
    public int? DashPeriod { get; init; }
    public bool DashAllPeriods { get; init; }
    public string? DashExpectedRevision { get; init; }
    public DashMediaInfo? DashMedia { get; init; }
    public DashTransferAttempt? DashLastAttempt { get; init; }
    public DashTransferAttempt[]? DashAttempts { get; init; }
    public string? HlsAudioLanguage { get; init; }
    public string? HlsAudioName { get; init; }
    public string? HlsSubtitleLanguage { get; init; }
    public string? HlsSubtitleName { get; init; }
    public string? HlsExpectedRevision { get; init; }
    public HlsMediaInfo? HlsMedia { get; init; }
    public HlsTransferAttempt[]? HlsAttempts { get; init; }
    public HlsTransferProgress? HlsProgress { get; init; }
}

public sealed partial class Engine
{
    public void SetMediaSidecar(string id, string format, string path) => ChangeMediaSidecar(id, format, path);

    public TaskMediaSidecars MediaSidecars(string id)
    {
        lock (gate) return ReadMediaSidecars(CompletedMediaJob(id));
    }

    public TaskMediaSidecars UpdateMediaSidecar(string id, TaskMediaSidecarUpdate update)
    {
        if ((update.Path is not null ? 1 : 0) + (update.SourceId is not null ? 1 : 0) + (update.Clear ? 1 : 0)+(update.Automatic?1:0) != 1)
            throw new FormatException(I18n.Diagnostic("Select a file path, a finished source job or remove it.", "44df75ba1699"));
        string format = update.Kind ?? throw new FormatException(I18n.Diagnostic("Select subtitles or lyrics as type.", "ccb78427ae2e"));
        if(update.Automatic && format!="subtitle")throw new FormatException(I18n.Diagnostic("Automatic assignment applies to matching HLS subtitles.", "0b444ab716c3"));
        string? selected = update.Path;
        if (update.SourceId is { } source)
        {
            if (id == source) throw new FormatException(I18n.Diagnostic("Select another finished order as an additional file.", "d62efdea7cd1"));
            lock (gate) selected = CompletedMediaJob(source).File;
        }
        if (selected is not null) selected = LocalShareFiles.ValidatePath(selected);
        return ChangeMediaSidecar(id, format, selected,update.Automatic);
    }

    private DownloadItem CompletedMediaJob(string id) => state.Jobs.Find(item => item.Id == id && item.Status == "Finished")
        ?? throw new FormatException(I18n.Diagnostic("The finished download is no longer in the list.", "59c0b86c45f3"));

    private TaskMediaSidecars ReadMediaSidecars(DownloadItem job)
    {
        if(job.MediaSubtitle!=null || job.DisableAutomaticMediaSubtitle ||
            MediaType(job) is not ("movie" or "episode") || job.HlsMedia is not {VideoRevision:{Length:>0} revision,Live:false})
            return new(job.Id,job.MediaSubtitle,job.MediaLyrics);
        var policy=TvLibrary.Preferences();
        if(policy.SubtitleLanguages is {Length:0})return new(job.Id,null,job.MediaLyrics);
        var candidates=state.Jobs.Where(candidate=>candidate.Id!=job.Id && candidate.Status=="Finished" &&
            candidate.HlsMedia is {SubtitleName:not null,SubtitleAlignment:"playlist-start" or "program-date-time"} subtitle &&
            subtitle.VideoRevision==revision &&
            MediaType(candidate)=="subtitle").OrderBy(candidate=>policy.SubtitleRank(TvLibrary.Code(candidate.HlsMedia!.SubtitleLanguage)))
            .ThenBy(candidate=>candidate.HlsMedia!.SubtitleForced)
            .ThenByDescending(candidate=>candidate.HlsMedia!.SubtitleAlignment=="program-date-time").ThenBy(candidate=>candidate.Id,StringComparer.Ordinal);
        var preferred=policy.SubtitleLanguages??policy.Languages;
        foreach(var candidate in candidates)
        {
            if(!preferred.Contains(TvLibrary.Code(candidate.HlsMedia!.SubtitleLanguage),StringComparer.Ordinal))continue;
            try
            {
                using var input=LocalShareFiles.Open(candidate.File,true);
                if(input.Length>16*1024*1024)continue;
                return new(job.Id,input.Name,job.MediaLyrics,true,candidate.Id);
            }
            catch(Exception error) when(error is FormatException or IOException or UnauthorizedAccessException){}
        }
        return new(job.Id,null,job.MediaLyrics);
    }

    private TaskMediaSidecars ChangeMediaSidecar(string id, string format, string? path,bool automatic=false)
    {
        var allowed = format switch
        {
            "subtitle" => new[] { ".srt", ".vtt", ".sup", ".ass", ".ssa", ".sub", ".idx" },
            "lyrics" => new[] { ".lrc", ".txt" },
            _ => throw new FormatException(I18n.Diagnostic("Unknown media addition.", "3fd44a8acd42"))
        };
        if(path is not null) path=LocalShareFiles.ValidatePath(path);
        if (path is not null && (!Path.IsPathFullyQualified(path) || !allowed.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase) ||
            !File.Exists(path)))
            throw new IOException(I18n.Diagnostic("Select an existing subtitle or lyrics file.", "a9198c0cfc8c"));
        lock (gate)
        {
            var job = CompletedMediaJob(id);
            bool disableAuto=format=="subtitle" && path==null && !automatic;
            if ((format == "subtitle" ? job.MediaSubtitle : job.MediaLyrics) == path &&
                (format!="subtitle" || job.DisableAutomaticMediaSubtitle==disableAuto))return ReadMediaSidecars(job);
            var previous = (job.MediaSubtitle, job.MediaLyrics,job.DisableAutomaticMediaSubtitle);
            if (format == "subtitle"){job.MediaSubtitle = path;job.DisableAutomaticMediaSubtitle=disableAuto;}
            else job.MediaLyrics = path;
            try { Storage.Save(state); }
            catch { (job.MediaSubtitle, job.MediaLyrics,job.DisableAutomaticMediaSubtitle) = previous; throw; }
            return ReadMediaSidecars(job);
        }
    }

    public TaskOverview[] ListTasks(string status = "all")
    {
        lock (gate) return ListTasks(state.Jobs, status);
    }

    public static TaskOverview[] ListSavedTasks(string status = "all") => ListTasks(Storage.Read().Jobs.Select(DescribeSavedJob), status);

    private static TaskOverview[] ListTasks(IEnumerable<DownloadItem> jobs, string status)
    {
        if (status is not ("all" or "waiting" or "running" or "paused" or "finished" or "failed" or "skipped" or "conflict"))
            throw new FormatException(I18n.Diagnostic("Unknown order status.", "b7a4caaa91fb"));
        return jobs.Where(job => status == "all" || TaskStatus(job) == status).Select(TaskSummary).ToArray();
    }

    public TaskOverview SetTaskClassification(string id, TaskClassification classification)
    {
        var category = classification.Category is null ? null : ContentCategories.NormalizeCategory(classification.Category);
        var tags = classification.Tags is null ? null : ContentCategories.NormalizeTags(classification.Tags);
        if (category is null && tags is null && classification.Audio is null)
            throw new FormatException(I18n.Diagnostic("Enter a category, tags or audio for the job.", "6463b17f1b0d"));
        lock (gate)
        {
            var job = state.Jobs.Find(item => item.Id == id) ?? throw new FormatException(I18n.Diagnostic("Unknown download ID.", "0299654def61"));
            var previous = (job.ContentCategory, job.ContentCategoryBasis, job.ContentTags, job.SearchDetails);
            var media = classification.Audio is { } audio ? ApplyAudioMetadata(TaskMedia(job), audio) : job.SearchDetails;
            job.SearchDetails = media;
            if (category is not null) (job.ContentCategory, job.ContentCategoryBasis) = (category, "manual");
            if (tags is not null) job.ContentTags = tags;
            try { Storage.Save(state); }
            catch { (job.ContentCategory, job.ContentCategoryBasis, job.ContentTags, job.SearchDetails) = previous; throw; }
            return TaskSummary(job);
        }
    }

    public DownloadTaskDetails TaskDetails(string id)
    {
        lock (gate)
        {
            var job = state.Jobs.Find(item => item.Id == id) ?? throw new FormatException(I18n.Diagnostic("Unknown download ID.", "0299654def61"));
            return DescribeTaskDetails(state, job, JobDecision(id), running.GetValueOrDefault(id), activeArchives.ContainsKey(id));
        }
    }

    public static DownloadTaskDetails SavedTaskDetails(string id)
    {
        var saved = Storage.Read();
        var job = DescribeSavedJob(saved.Jobs.Find(item => item.Id == id) ?? throw new FormatException(I18n.Diagnostic("Unknown download ID.", "0299654def61")));
        string? routeId = job.LastRouteId ?? job.RequiredRoute;
        var route = saved.Profiles.Find(item => item.Id == routeId)?.Name ??
            (routeId == DirectRoute ? DirectName : string.IsNullOrEmpty(job.Route) ? null : job.Route);
        var decision = new DownloadDecision(job.Id, job.Host, job.Status, "engine-offline", "Stored order status.", job.AccountName,
            job.SelectedProvider, job.SelectedTariff, job.AppliedHosterRule, routeId, route, null, job.Host, 0, null, job.AccountLimit,
            0, saved.Settings.Parallel, 0, job.Failure?.RetryAt, job.Failure, [.. job.RouteHistory]);
        return DescribeTaskDetails(saved, job, decision, active: null, archiveActive: false);
    }

    private static DownloadItem DescribeSavedJob(DownloadItem job)
    {
        if (job.Status == "Downloading")
        {
            job = job with { Status = "Paused", BytesPerSecond = 0, Error = "Previous run was finished." };
            if (job.Kind == "usenet") EndUsenetAttempt(job, "interrupted", null);
        }
        if (job.Archive?.Status is "waiting" or "running") job = job with { Archive = InterruptedArchive(job.Archive) };
        return job;
    }

    private static DownloadTaskDetails DescribeTaskDetails(State state, DownloadItem job, DownloadDecision decision,
        Transfer? active, bool archiveActive)
    {
        var duration = job.TransferTime + (active is not null ? DateTimeOffset.UtcNow - active.StartedAt : TimeSpan.Zero);
        double seconds = job.Total is long total && job.BytesPerSecond > 0 && job.Bytes < total
            ? (total - job.Bytes) / job.BytesPerSecond : double.PositiveInfinity;
        return new(TaskSummary(job), decision, AutomationSearchLinks.Display(job.Url, job.Kind), job.Status == "Finished" ? job.File : null,
            string.IsNullOrEmpty(job.File) ? job.OutputFolder ?? state.Settings.Folder : Path.GetDirectoryName(job.File), job.Comment,
            duration, duration.TotalSeconds > 0 ? job.Bytes / duration.TotalSeconds : null,
            seconds is >= 0 and < 31536000 ? TimeSpan.FromSeconds(seconds) : null,
            job.OwnedOutput && job.Status == "Finished" && !archiveActive, job.ExpectedChecksum, job.Checksum, job.Archive?.Copy(),
            job.DownloadLimitKiB, job.PendingOutputName, CanRetryArchive(job, archiveActive))
        {
            Builtin = job.Builtin, RequiredRouteId = job.RequiredRoute, TransportRuns = DescribeDownloadTransports(job, active),
            HttpCertificateExceptionUsed = job.HttpCertificateExceptionUsed,
            UsenetSources = job.UsenetSources?.ToArray(), NzbManifest = job.NzbManifest, NzbMetadata = job.NzbMetadata?.Copy(),
            UsenetPlan = DescribeUsenetPlan(state, job, active?.ProfileId),
            UsenetMetrics = CopyUsenetMetrics(job.UsenetMetrics), UsenetAttempts = DescribeUsenetAttempts(job),
            PreviousArchiveAttempts = CopyArchiveHistory(job),
            I2pDownloadRuns = job.I2pDownloadRuns is null ? null : CopyI2pDownloadRuns(job.I2pDownloadRuns),
            TorrentPeerSources = job.TorrentPeerSources, BiglyBtSwarm = job.BiglyBtSwarm, BiglyBtProfile = job.BiglyBtProfile, LinkIntake = job.LinkIntake,
            GnutellaCandidates = DescribeGnutellaCandidates(job),
            AresSourceDiscoveryAllowed = job.Kind == "ares" ? job.AresAllowDiscovery ?? true : null,
            AresDownload = job.AresDownloadEvidence is { } ares ? ares with
            {
                Rounds = CopyAresRounds(ares.Rounds),
                PreviousRuns = ares.PreviousRuns.Select(CopyAresRun).ToArray()
            } : null,
            GnutellaPeers = GnutellaAttemptDetails(job, active),
            GnutellaMojitoLookups = job.GnutellaMojitoLookups?.Select(receipt => receipt with { Requests = [.. receipt.Requests] }).ToArray(),
            FastTrackTransfer = job.FastTrackTransfer, FastTrackAttempts = job.FastTrackAttempts?.ToArray(),
            FastTrackPeerWaits = job.Kind == "fasttrack" ? CurrentFastTrackWaits(job).OrderBy(wait => wait.RetryAt).ToArray() : null,
            FastTrackLookups = job.FastTrackLookups?.ToArray(), FastTrackRunIds = job.FastTrackRuns?.Select(run => run.RunId).ToArray(),
            ArchivePolicy = ArchivePolicyFor(job, state), MatchedPackageRules = job.MatchedPackageRules?.ToArray() ?? [],
            UsenetPar2Repair = job.Kind == "usenet" ? job.UsenetPar2Repair ?? state.Settings.UsenetPar2Repair : null,
            DashOutput = job.Kind == "dash" ? job.DashOutput ?? "media" : null,
            DashLanguage = job.DashLanguage,
            DashAudioSelection=job.DashAudioSelection,
            DashPeriod = job.DashPeriod, DashAllPeriods = job.DashAllPeriods, DashExpectedRevision = job.DashExpectedRevision,
            DashLastAttempt = job.DashLastAttempt?.Copy(),
            DashAttempts = job.DashAttempts?.Select(attempt => attempt.Copy()).ToArray() ?? (job.DashLastAttempt is { } dash ? [dash.Copy()] : null),
            DashMedia = job.DashMedia,
            HlsAudioLanguage = job.HlsAudioLanguage, HlsAudioName = job.HlsAudioName, HlsExpectedRevision = job.HlsExpectedRevision, HlsMedia = job.HlsMedia?.Copy(),
            HlsSubtitleLanguage=job.HlsSubtitleLanguage,HlsSubtitleName=job.HlsSubtitleName,
            HlsAttempts = job.HlsAttempts?.Select(attempt => attempt.Copy()).ToArray(),
            HlsProgress = active?.HlsProgress is { } hls ? hls with { Tracks = [.. hls.Tracks] } : null,
            Extension = job.Plugin is { } plugin ? new ExtensionTaskVersion(plugin.PluginId, plugin.ManifestHash, plugin.PackageKey)
                { HookRuns = job.ExtensionHookRuns?.ToArray() ?? [] } : null
        };
    }

    private static GnutellaPeerAttempt[]? GnutellaAttemptDetails(DownloadItem job, Transfer? active)
    {
        if (job.GnutellaPeers is null && active?.ActiveGnutellaPeer is null) return null;
        var attempts = job.GnutellaPeers?.AsEnumerable() ?? [];
        if (active?.ActiveGnutellaPeer is { } current) attempts = attempts.Append(current);
        return attempts.Select(peer => peer with { Push = peer.Push?.ToArray() }).ToArray();
    }

    public static string TaskName(DownloadItem job)
    {
        if(job.Recording is { } rec && job.Status!="Finished")return rec.Label;
        if (job.Status == "Finished" && job.File.Length > 0) return Path.GetFileName(job.File);
        if (job.Builtin is { } builtin) return ApplyNamePattern(builtin.FileName, job);
        if (job.Kind == "ed2k") return ApplyNamePattern(SanitizeFileName(Ed2kFile.Parse(job.Url).Name), job);
        if (job.Kind == "gnutella") return ApplyNamePattern(SanitizeFileName(Gnutella.Parse(job.Url).Name), job);
        if (job.Kind == "ares") return ApplyNamePattern(SanitizeFileName(AresDownload.Describe(job.Url).Name), job);
        if (job.Kind == "fasttrack") return ApplyNamePattern(SanitizeFileName(FastTrackSource.Parse(job.Url).DisplayName), job);
        if (Uri.TryCreate(job.Url, UriKind.Absolute, out var link) && link.AbsolutePath.Length > 1)
        {
            var name = Path.GetFileName(link.AbsolutePath.TrimEnd('/'));
            if (name.Length > 0) return ApplyNamePattern(SanitizeFileName(Uri.UnescapeDataString(name)), job);
        }
        return ApplyNamePattern(job.Host, job);
    }

    private static TaskOverview TaskSummary(DownloadItem job)
    {
        string category = TaskCategory(job);
        return new(job.Id, TaskName(job), job.Host, job.Kind,
            TaskStatus(job), job.Bytes, job.Total, job.BytesPerSecond, job.LastRouteId ?? job.RequiredRoute, job.AccountName,
            job.Package, job.Priority, job.CompletedAt, job.NotBefore, UsenetTaskPhase(job), category,
            job.ContentTags?.ToArray() ?? [], job.SearchDetails?.Copy())
        {
            SearchSource = job.SearchSource, SearchRunOrigin = job.SearchRunOrigin, BrowserOrigin = job.BrowserOrigin,
            FastTrackImport = job.FastTrackImport, CategoryBasis = DescribeCategoryBasis(job, category)
        };
    }

    private static IEnumerable<FastTrackPeerWait> CurrentFastTrackWaits(DownloadItem job)
    {
        var now = DateTimeOffset.UtcNow;
        var recorded = job.FastTrackPeerWaits ?? (job.FastTrackAttempts ?? []).Reverse()
            .Where(attempt => attempt is { Code: "peer-busy", RetryAt: not null }).DistinctBy(attempt => attempt.Peer)
            .Select(attempt => FastTrackPeerWait.FromAttempt(attempt, attempt.RetryAt!.Value)).ToArray();
        return recorded.Where(wait => wait.RetryAt > now);
    }

    private static AresDownloadRound[] CopyAresRounds(AresDownloadRound[] rounds) =>
        rounds.Select(round => round with { Sources = [.. round.Sources], RecentRanges = [.. round.RecentRanges] }).ToArray();

    public static string TaskCategory(DownloadItem job) => job.ContentCategory ?? ContentCategories.FromFileName(
        job.Url.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase) && job.Status != "Finished" ? Torrent.DisplayName(job.Url) : TaskName(job));

    internal static string DescribeCategoryBasis(DownloadItem job, string category) => job.ContentCategory is not null
        ? job.ContentCategoryBasis ?? "stored" : category == ContentCategories.Unknown ? "unclassified" : "file-name";

    public static SearchMedia TaskMedia(DownloadItem job)
    {
        string name = TaskName(job);
        return job.SearchDetails is { } media
            ? media with { Extension = SearchMedia.FileExtension(name) ?? media.Extension }
            : SearchMedia.FromRelease(name);
    }

    public string[] KnownContentCategories()
    {
        lock (gate) return ContentCategoriesFor(state.Jobs);
    }

    public static string[] SavedContentCategories() => ContentCategoriesFor(Storage.Read().Jobs);

    private static string[] ContentCategoriesFor(IEnumerable<DownloadItem> jobs) =>
        ContentCategories.BuiltIn.Concat(jobs.Select(job => job.ContentCategory).OfType<string>()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    public static string? UsenetTaskPhase(DownloadItem job) => job.Kind == "usenet" ? job.Status switch
    {
        "Waiting" => "queued",
        "Paused" => "paused",
        "Conflict" => "destination-conflict",
        "Skipped" => "skipped",
        "Downloading" => job.UsenetPhase,
        "Error" => job.UsenetPhase ?? "failed",
        "Finished" => job.Archive?.Status switch
        {
            "waiting" => "extract-waiting",
            "running" => "extracting",
            "failed" => "extract-failed",
            "password" => "extract-password",
            "cancelled" => "extract-cancelled",
            _ => "finished"
        },
        _ => null
    } : null;

    public static string? UsenetPhaseLabel(string? phase) => phase switch
    {
        "queued" => "Waiting",
        "paused" => "Paused",
        "destination-conflict" => "Conflict of objectives",
        "skipped" => "Skipped",
        "failed" => "Error",
        "nzb-finalizing" => "File files",
        "nzb-verify-output" => "Check finished files",
        "nzb-metadata" => "NCBs check",
        "articles" => "Loading and checking articles",
        "par2-check" => "Checking for PAR2",
        "par2-repair" => "Repair with PAR2",
        "extract-waiting" => "Wait for unpacking",
        "extracting" => "Unpacked",
        "extract-failed" => "Unpacking failed",
        "extract-password" => "Archive password required",
        "extract-cancelled" => "Depacking discontinued",
        "finished" => "Finished",
        _ => null
    };

    public TaskBatchResult TaskBatchAction(IEnumerable<string> ids, string action)
    {
        if (action is not ("pause" or "resume" or "remove"))
            throw new FormatException(I18n.Diagnostic("Unknown action for download selection.", "bde7349b5498"));
        var requested = ids.Distinct(StringComparer.Ordinal).Take(501).ToArray();
        if (requested.Length is < 1 or > 500) throw new FormatException(I18n.Diagnostic("Choose 1 to 500 downloads.", "07a79b697d68"));
        lock (gate)
        {
            int changed = 0;
            List<TaskActionFailure> skipped = [];
            foreach (var id in requested)
            {
                var job = state.Jobs.Find(candidate => candidate.Id == id);
                if (job is null) { skipped.Add(new(id, "Order not found.")); continue; }
                try
                {
                    ApplyJobAction(job, action);
                    changed++;
                }
                catch (FormatException error) { skipped.Add(new(id, error.Message)); }
            }
            if (changed > 0) Storage.Save(state);
            return new(changed, [.. skipped]);
        }
    }

    public TaskProperties GetTaskProperties(string id)
    {
        lock (gate)
        {
            var job = state.Jobs.Find(item => item.Id == id) ?? throw new FormatException(I18n.Diagnostic("Unknown download ID.", "0299654def61"));
            return ReadProperties(job);
        }
    }

    public TaskProperties SaveTaskProperties(string id, TaskProperties entered)
    {
        var batch = ValidateBatchOptions(new(entered.Package, entered.Folder, NamePattern: entered.NamePattern,
            Comment: entered.Comment, Priority: entered.Priority, UseRules: false, DownloadLimitKiB: entered.DownloadLimitKiB,
            NotBefore: entered.NotBefore));
        var category = entered.Category is null ? null : ContentCategories.NormalizeCategory(entered.Category);
        var tags = entered.Tags is null ? null : ContentCategories.NormalizeTags(entered.Tags);
        lock (gate)
        {
            var job = state.Jobs.Find(item => item.Id == id) ?? throw new FormatException(I18n.Diagnostic("Unknown download ID.", "0299654def61"));
            var before = ReadProperties(job);
            if (!before.CanChangeOutput && (batch.Folder != before.Folder || batch.NamePattern != before.NamePattern))
                throw new IOException(I18n.Diagnostic("The output location is already defined for a started or finished order.", "855af615a266"));
            if (job.Status is "Finished" or "Downloading" or "Conflict" && batch.NotBefore != before.NotBefore)
                throw new IOException(I18n.Diagnostic("The start time can only be changed if the job is still waiting or stopped.", "15abc1aaf253"));
            var previousClassification = (job.ContentCategory, job.ContentCategoryBasis, job.ContentTags, job.SearchDetails);
            var media = entered.Audio is { } audio ? ApplyAudioMetadata(TaskMedia(job), audio) : job.SearchDetails;
            (job.Package, job.OutputFolder, job.OutputNamePattern, job.Comment, job.Priority, job.DownloadLimitKiB, job.NotBefore) =
                (batch.Package, batch.Folder, batch.NamePattern, batch.Comment, batch.Priority, entered.DownloadLimitKiB, batch.NotBefore);
            if (category is not null && category != before.Category)
                (job.ContentCategory, job.ContentCategoryBasis) = (category, "manual");
            if (tags is not null) job.ContentTags = tags;
            job.SearchDetails = media;
            try { Storage.Save(state); }
            catch
            {
                (job.Package, job.OutputFolder, job.OutputNamePattern, job.Comment, job.Priority, job.DownloadLimitKiB, job.NotBefore) =
                    (before.Package, before.Folder, before.NamePattern, before.Comment, before.Priority, before.DownloadLimitKiB, before.NotBefore);
                (job.ContentCategory, job.ContentCategoryBasis, job.ContentTags, job.SearchDetails) = previousClassification;
                throw;
            }
            if (running.TryGetValue(id, out var active)) active.Pacer.Set(job.DownloadLimitKiB);
            return ReadProperties(job);
        }
    }

    public int MoveTasks(IEnumerable<string> ids, string direction)
    {
        if (direction is not ("top" or "up" or "down" or "bottom")) throw new FormatException(I18n.Diagnostic("Unknown sorting direction.", "b55d9658a8ef"));
        var selected = ids.Take(501).ToHashSet(StringComparer.Ordinal);
        if (selected.Count is < 1 or > 500) throw new FormatException(I18n.Diagnostic("Choose from 1 to 500 orders.", "a506ecefbd37"));
        lock (gate)
        {
            bool Movable(DownloadItem job) => job.Status is "Waiting" or "Paused" or "Error";
            var reordered = state.Jobs.Where(Movable).ToList();
            int matched = reordered.Count(job => selected.Contains(job.Id));
            if (matched == 0) return 0;
            var before = state.Jobs.ToArray();
            if (direction is "top" or "bottom")
                reordered = reordered.OrderBy(job => selected.Contains(job.Id) == (direction == "bottom")).ToList();
            else if (direction == "up")
            {
                for (int index = 1; index < reordered.Count; index++)
                    if (selected.Contains(reordered[index].Id) && !selected.Contains(reordered[index - 1].Id))
                        (reordered[index], reordered[index - 1]) = (reordered[index - 1], reordered[index]);
            }
            else
            {
                for (int index = reordered.Count - 2; index >= 0; index--)
                    if (selected.Contains(reordered[index].Id) && !selected.Contains(reordered[index + 1].Id))
                        (reordered[index], reordered[index + 1]) = (reordered[index + 1], reordered[index]);
            }
            int next = 0;
            for (int index = 0; index < state.Jobs.Count; index++)
                if (Movable(state.Jobs[index])) state.Jobs[index] = reordered[next++];
            try { Storage.Save(state); }
            catch { state.Jobs = [.. before]; throw; }
            return matched;
        }
    }

    private static TaskProperties ReadProperties(DownloadItem job) => new(job.Package, job.OutputFolder, job.OutputNamePattern,
        job.Comment, job.Priority, job.Status is not ("Downloading" or "Finished" or "Conflict") && !CanResume(job, job.File), job.DownloadLimitKiB,
        job.NotBefore, TaskCategory(job), job.ContentTags?.ToArray() ?? [])
    {
        Audio = new(job.SearchDetails?.Artist, job.SearchDetails?.Album, TaskMedia(job).BitrateKbps)
    };

    private static SearchMedia ApplyAudioMetadata(SearchMedia current, AudioMetadataUpdate update)
    {
        if (update.BitrateKbps is < 0 or > 100000) throw new FormatException(I18n.Diagnostic("The bitrate shall be between 0 and 100000 kb/s.", "3a83becad7bf"));
        return current with
        {
            Artist = update.Artist is { } artist ? SearchMedia.NormalizeAudioFilterText(artist) : current.Artist,
            Album = update.Album is { } album ? SearchMedia.NormalizeAudioFilterText(album) : current.Album,
            BitrateKbps = update.BitrateKbps == 0 ? null : update.BitrateKbps ?? current.BitrateKbps
        };
    }

    public object DeleteOwnedTaskOutput(string id)
    {
        lock (gate)
        {
            var job = state.Jobs.Find(item => item.Id == id) ?? throw new FormatException(I18n.Diagnostic("Unknown download ID.", "0299654def61"));
            if (activeArchives.ContainsKey(id)) throw new IOException(I18n.Diagnostic("Wait for the unpacking or break it off first.", "ac12d5232e85"));
            if (torrentSeeds.ContainsKey(id)) throw new IOException(I18n.Diagnostic("Stop seeding before deletion.", "dcd04cc28ae5"));
            if (job.Status != "Finished" || !job.OwnedOutput || !Path.IsPathFullyQualified(job.File))
                throw new FormatException(I18n.Diagnostic("For this job, no output stored by MultiTunnelDL is listed.", "fc8f2db0f1c9"));
            var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(job.File));
            var parent = Directory.GetParent(path) ?? throw new IOException(I18n.Diagnostic("A drive trunk cannot be removed.", "1ee5928f56ca"));
            var prefix = path + Path.DirectorySeparatorChar;
            if (state.Jobs.Any(item => item.Id != id && Path.IsPathFullyQualified(item.File) && IsSharedOutput(item.File)))
                throw new IOException(I18n.Diagnostic("The output is used by another order.", "a446b119f7e4"));
            for (DirectoryInfo? directory = parent; directory is not null; directory = directory.Parent)
                RejectReparsePoint(directory.FullName);
            var attributes = RejectReparsePoint(path);
            bool isFolder = attributes.HasFlag(FileAttributes.Directory);
            if (isFolder) CheckOutputTree(path);
            string pending = Path.Combine(parent.FullName, ".dna-delete-" + Guid.NewGuid().ToString("N"));
            if (!string.Equals(Path.GetDirectoryName(Path.GetFullPath(pending)), parent.FullName, StringComparison.OrdinalIgnoreCase))
                throw new IOException(I18n.Diagnostic("The deletion target is outside the output folder.", "dbc51e91b3d7"));
            if (isFolder) Directory.Move(path, pending);
            else File.Move(path, pending);
            int index = state.Jobs.IndexOf(job);
            var previousEvents = state.TaskEvents.ToArray();
            long previousSequence = state.TaskEventSequence;
            state.Jobs.RemoveAt(index);
            TaskEvent(job, "removed");
            try { Storage.Save(state); }
            catch
            {
                state.Jobs.Insert(index, job);
                state.TaskEvents = [.. previousEvents];
                state.TaskEventSequence = previousSequence;
                if (isFolder) Directory.Move(pending, path);
                else File.Move(pending, path);
                throw;
            }
            try
            {
                if (isFolder)
                {
                    RejectReparsePoint(pending);
                    CheckOutputTree(pending);
                    Directory.Delete(pending, recursive: true);
                }
                else File.Delete(pending);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                throw new IOException($"{I18n.Diagnostic("The order has been removed. The output could not be deleted yet and is under", "b630629f5e8f")} {pending}.", error);
            }
            return new { id, deleted = true };

            bool IsSharedOutput(string other)
            {
                var candidate = Path.TrimEndingDirectorySeparator(Path.GetFullPath(other));
                return candidate.Equals(path, StringComparison.OrdinalIgnoreCase) ||
                    candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                    path.StartsWith(candidate + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    private static FileAttributes RejectReparsePoint(string path)
    {
        var attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException(I18n.Diagnostic("The output contains a link to another storage location.", "6727b9606ddb"));
        return attributes;
    }

    private static void CheckOutputTree(string path)
    {
        var pending = new Stack<string>();
        pending.Push(path);
        while (pending.TryPop(out var directory))
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
                if (RejectReparsePoint(entry).HasFlag(FileAttributes.Directory)) pending.Push(entry);
        }
    }

    private static string TaskStatus(DownloadItem job) => job.Status switch
    {
        "Downloading" => "running",
        "Waiting" => "waiting",
        "Paused" => "paused",
        "Finished" => "finished",
        "Skipped" => "skipped",
        "Conflict" => "conflict",
        _ => "failed"
    };
}
