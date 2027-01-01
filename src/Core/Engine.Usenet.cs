using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

public sealed record UsenetDownloadSource(string Host, int Port, string RouteId, string? RouteName,
    bool Fill, string ClientProcess, DateTimeOffset ReceivedAt);

public sealed record UsenetPlannedServer(string Host, int Port, string ConfiguredRouteId, string? JobRouteId, string? RouteName,
    int Limit, int Order, bool Fill, string Selection);
public sealed record UsenetRoutePlan(string Mode, string? JobRouteId, UsenetPlannedServer? Primary, UsenetPlannedServer[] Fills);

public sealed record UsenetQueueReceipt(string[] Added, int Duplicates);

public sealed class NzbRevisionChangedException : IOException
{
    internal NzbRevisionChangedException() : base(I18n.Diagnostic("The content of the NZB has changed since the preview.", "4c3cd393b633")) { }
}

public sealed record UsenetSourceContribution(UsenetDownloadSource Source, int Articles, long DecodedBytes);
public sealed record UsenetTransferAttempt(string Id, DateTimeOffset StartedAt, DateTimeOffset? FinishedAt, string Mode,
    string Outcome, string? LastPhase, string? FailureCode, UsenetRoutePlan? Plan, UsenetTransferMetrics? Metrics)
{
    public string? TransportRunId { get; init; }
    public string? NzbContentSha256 { get; init; }
    public NzbMetadataAcquisition? Metadata { get; init; }
}

public sealed record UsenetReplyCount(int Code, int Count);
public sealed record UsenetFailureCount(string Code, int Count);
public sealed record UsenetServerActivity(string Host, int Port, string RouteId, string RouteName, bool Fill,
    int SessionRequests, int SessionsOpened, int BodyRequests, int MissingReplies, int Failures, int? LastReply,
    string? LastFailure, DateTimeOffset LastEventAt, DownloadTransportHop[] OpenedPath)
{
    public int BodyReplies { get; init; }
    public UsenetReplyCount[] BodyReplyCodes { get; init; } = [];
    public UsenetFailureCount[] FailureCodes { get; init; } = [];
    public long DiscardedPayloadBytes { get; init; }
    public int ValidatedArticles { get; init; }
    public int RejectedArticles { get; init; }
}

public sealed record UsenetResumeOrigin(string Host, int Port, bool Fill, string RouteId, string TransportRunId);
public sealed record UsenetResumedContribution(UsenetResumeOrigin Origin, int Articles, long Bytes);
public sealed record UsenetSegmentEvent(long Sequence, int FileNumber, int SegmentNumber, int SegmentCount, string Outcome,
    string? FileName, string? Server, string? RouteId, bool? Fill, int? ReplyCode, long Bytes, DateTimeOffset At)
{
    public UsenetResumeOrigin? ResumedFrom { get; init; }
}

public sealed record UsenetTransferMetrics(DateTimeOffset StartedAt, int Files, int ExpectedArticles,
    int ResumedArticles, long ResumedBytes, int MissingOnPrimary, int UnavailableArticles, int RejectedArticles,
    int RepairedFiles, UsenetSourceContribution[] Sources)
{
    public UsenetServerActivity[] ServerActivity { get; init; } = [];
    public UsenetResumedContribution[] ResumedSources { get; init; } = [];
    public UsenetPar2Report? Par2 { get; init; }
    public long SegmentEventCount { get; init; }
    private UsenetSegmentEvent[] savedSegments = [];
    [System.Text.Json.Serialization.JsonIgnore]
    internal Queue<UsenetSegmentEvent>? SegmentBuffer { get; init; }
    public UsenetSegmentEvent[] RecentSegments
    {
        get => SegmentBuffer?.ToArray() ?? savedSegments;
        init => savedSegments = value ?? [];
    }
}

public sealed partial class Engine
{
    private const int UsenetRecentSegmentLimit = 64;

    public NewsServerView UsenetStatus()
    {
        lock (gate) return DescribeNewsServer(state.NewsServer);
    }

    internal static NewsServerView SavedUsenetStatus() => DescribeNewsServer(Storage.Read().NewsServer);

    private static NewsServerView DescribeNewsServer(NewsServer? server) => server is not null
        ? new(server.Host, server.Port, server.User, server.RouteId, true) : new("", 563, "", "", false);

    public NewsServerView ConfigureUsenet(string host, int port, string user, string password, string route, int? connections = null)
    {
        lock (gate)
        {
            if (route == DirectRoute ? !DirectAllowed("nzb") : !state.Profiles.Any(profile => profile.Id == route && SupportsNews(profile)))
                throw new FormatException(I18n.Diagnostic("Select a saved VPN or proxy profile with TCP tunnel.", "0480c3795e42"));
            var server = NewNewsServer(host, port, user, password, route, state.NewsServer);
            if (state.NewsFills.Any(fill => fill.Enabled && SameNewsHost(fill.Server, server.Host)))
                throw new FormatException(I18n.Diagnostic("Main server and fill server must have different host names.", "c28c1b876b34"));
            if (connections is < 1 or > 8) throw new FormatException(I18n.Diagnostic("For Usenet, 1 to 8 connections are possible.", "3583d055772d"));
            if (server != state.NewsServer) RequireIdleUsenet();
            var previous = state.NewsServer;
            var previousLimit = state.Settings.UsenetConnections;
            var upgraded = new List<(int Index, DownloadItem Previous)>();
            state.NewsServer = server;
            if (connections is int limit) state.Settings.UsenetConnections = limit;
            for (var index = 0; index < state.Jobs.Count; index++)
            {
                var job = state.Jobs[index];
                if (job.Kind != "nzb" || job.RequiredRoute is not null || job.Status != "Waiting" || IsOnion(job.Host)) continue;
                upgraded.Add((index, job));
                state.Jobs[index] = job with { Kind = "usenet" };
            }
            try { Storage.Save(state); }
            catch
            {
                state.NewsServer = previous;
                state.Settings.UsenetConnections = previousLimit;
                foreach (var (index, job) in upgraded) state.Jobs[index] = job;
                throw;
            }
            NotifyNewsSlots();
            InvalidateRouteServices();
            return UsenetStatus();
        }
    }

    public Task<object> CheckUsenet(CancellationToken token) => CheckNewsServer(false, null, token);
    public Task<object> CheckUsenetFill(CancellationToken token) => CheckNewsServer(true, null, token);
    public Task<object> CheckUsenetFill(string id, CancellationToken token) => CheckNewsServer(true, id, token);

    private async Task<object> CheckNewsServer(bool fill, string? fillId, CancellationToken token)
    {
        NewsServer server;
        Lease lease;
        string key;
        CancellationToken permitted = default;
        lock (gate)
        {
            server = (fill ? state.NewsFills.FirstOrDefault(entry => fillId is null || fillId == entry.Id)?.Server : state.NewsServer) ??
                throw new IOException(fill ? I18n.Diagnostic("First set up the fill server.", "d1e80b621e0a") : I18n.Diagnostic("First set up the news server.", "40d045732341"));
            var route = !fill && server.RouteId == DirectRoute && DirectAllowed("nzb") ? null :
                (fill ? FillRoute(server) : RouteProfiles().FirstOrDefault(profile => profile.Id == server.RouteId && SupportsNews(profile)))
                    ?? throw new IOException(I18n.Diagnostic("The selected news server profile is not available.", "289de5ebd544"));
            if (route is null) permitted = directPermission.Token;
            var core = CoreFor(route);
            key = TransportKey(route, core);
            lease = Borrow(key, route, core);
        }
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token, permitted);
            deadline.CancelAfter(TimeSpan.FromSeconds(35));
            var transport = await lease.Transport.WaitAsync(deadline.Token);
            await using var session = await OpenNewsSession(transport, server, deadline.Token);
            return new { authenticated = true, server.Host, server.Port, server.RouteId };
        }
        finally { Return(key, lease); }
    }

    public static async Task<UsenetNzbManifest> PreviewLocalNzb(string path, CancellationToken token)
    {
        if (!Usenet.IsNzbName(path)) throw new FormatException(I18n.Diagnostic("Select a local NZB file or NZB.GZ file.", "911dece1a29f"));
        await using var source = LocalShareFiles.Open(path);
        return Usenet.Inspect(await Usenet.ReadNzbPayload(source, token));
    }

    public async Task<UsenetQueueReceipt> AddLocalNzb(string file, CancellationToken token, string? expectedSha256 = null, bool paused = false)
    {
        var data = await ReadReviewedNzb(file, expectedSha256, token);
        token.ThrowIfCancellationRequested();
        return QueueNativeNzb(data, Usenet.UncompressedName(Path.GetFileName(file)), paused: paused);
    }

    private static async Task<byte[]> ReadReviewedNzb(string file, string? expectedSha256, CancellationToken token)
    {
        ValidateNzbDigest(expectedSha256);
        await using var stream = LocalShareFiles.Open(file);
        var data = await Usenet.ReadNzbPayload(stream, token);
        RequireNzbDigest(data, expectedSha256);
        return data;
    }

    private static void RequireNzbDigest(byte[] data, string? expectedSha256)
    {
        if (expectedSha256 is not null &&
            !expectedSha256.Equals(Convert.ToHexStringLower(SHA256.HashData(data)), StringComparison.OrdinalIgnoreCase))
            throw new NzbRevisionChangedException();
    }

    private static void ValidateNzbDigest(string? expectedSha256)
    {
        if (expectedSha256 is not null && (expectedSha256.Length != 64 || !expectedSha256.All(char.IsAsciiHexDigit)))
            throw new FormatException(I18n.Diagnostic("The SHA-256 of the NZB preview requires 64 witch characters.", "daeb0770fdb2"));
    }

    public async Task<UsenetArticleCheck> CheckLocalNzbArticles(string file, CancellationToken token, string? expectedSha256 = null)
    {
        var data = await ReadReviewedNzb(file, expectedSha256, token);
        NewsServer primary;
        CancellationToken permitted = default;
        lock (gate)
        {
            primary = state.NewsServer ?? throw new IOException(I18n.Diagnostic("First, set up the main server for Usenet.", "4d0d914035c1"));
            if (primary.RouteId == DirectRoute)
            {
                if (!DirectAllowed("nzb")) throw new IOException(I18n.Diagnostic("No direct connection is released for the item check.", "622660f0518f"));
                permitted = directPermission.Token;
            }
        }
        using var time = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token, permitted);
        time.CancelAfter(TimeSpan.FromSeconds(35));
        using var filter = UseDomainFilter(DomainFilterUse.News);
        return await CheckNzbArticles(data, primary, primary.RouteId, async ct =>
        {
            await AwaitLauncherReadiness(ct);
            return await OpenArticleCheckSession(primary, false, ct);
        }, null, time.Token);
    }

    private Task<UsenetArticleCheck> CheckNzbArticles(byte[] data, NewsServer primary, string routeId,
        Func<CancellationToken, Task<Usenet.Session>> openPrimary, DownloadItem? job, CancellationToken token)
    {
        Usenet.ArticleSource[] fills;
        lock (gate)
            fills = state.NewsFills.Where(fill => fill.Enabled &&
                (job is null || FillMatchesJob(job, routeId, fill.Server.RouteId)))
                .Select(fill => new Usenet.ArticleSource(fill.Server.Host, fill.Server.RouteId,
                    ct => OpenArticleCheckSession(fill.Server, true, ct))).ToArray();
        return Usenet.CheckArticleBodies(data, new(primary.Host, routeId, openPrimary), fills, token);
    }

    private async Task<Usenet.Session> OpenArticleCheckSession(NewsServer server, bool fill, CancellationToken token)
    {
        Lease lease;
        string key;
        lock (gate)
        {
            var route = !fill && server.RouteId == DirectRoute && DirectAllowed("nzb") ? null :
                (fill ? FillRoute(server) : DownloadCandidates(includeNewsLauncher: true).OfType<Profile>()
                    .FirstOrDefault(profile => profile.Id == server.RouteId && SupportsNews(profile) && TunnelRouteReady(profile)))
                ?? throw new IOException(I18n.Diagnostic("For article review, the selected news server tunnel is not available.", "f7e58d30637f"));
            var core = CoreFor(route);
            key = TransportKey(route, core);
            lease = Borrow(key, route, core);
        }
        try
        {
            var transport = await lease.Transport.WaitAsync(token);
            return await OpenNewsSession(transport, server, token, releaseTransport: () => Return(key, lease));
        }
        catch
        {
            Return(key, lease);
            throw;
        }
    }

    internal static UsenetRoutePlan? DescribeUsenetPlan(State saved, DownloadItem job, string? activeRoute)
    {
        if (job.Kind != "usenet") return null;
        if (activeRoute == "usenet-local") return new("local-verification", null, null, []);
        if (job.Status is "Finished" or "Skipped") return null;
        string? required = job.RequiredRoute;
        string? configured = saved.NewsServer?.RouteId;
        string? intended = activeRoute ?? required ?? (job.BatchDistinctExit ? null : configured);
        string mode = activeRoute is not null ? "active-job" : required is not null ? "fixed-job" :
            job.BatchDistinctExit ? "per-download" : "server-default";
        var primary = saved.NewsServer is { } server
            ? Describe(server, Math.Clamp(saved.Settings.UsenetConnections, 1, 8), 1, fill: false,
                intended is null ? "wait-for-job-route" : "configured", intended)
            : null;
        var fills = saved.NewsFills.Select((fill, index) =>
        {
            var route = fill.Server.RouteId;
            var selection = !fill.Enabled ? "disabled" : job.AvoidRoutes.Contains(route) ? "excluded-by-job" :
                intended is null && job.BatchDistinctExit ? "wait-for-job-route" :
                intended is not null && !FillMatchesJob(job, intended, route) ? "different-job-route" : "configured";
            return Describe(fill.Server, Math.Clamp(fill.Connections, 1, 8), index + 2, fill: true, selection, route);
        }).ToArray();
        return new(mode, intended, primary, fills);

        UsenetPlannedServer Describe(NewsServer server, int limit, int order, bool fill, string selection, string? route)
        {
            var profile = route is null ? null : saved.Profiles.FirstOrDefault(profile => profile.Id == route);
            if (selection == "configured" && route != DirectRoute)
            {
                if (profile is null) selection = "stored-profile-unresolved";
                else if (!profile.Enabled || !SupportsNews(profile)) selection = "stored-profile-ineligible";
            }
            return new(server.Host, server.Port, server.RouteId, route, route == DirectRoute ? DirectName : profile?.Name,
                limit, order, fill, selection);
        }
    }

    private UsenetQueueReceipt QueueNativeNzb(byte[] data, string name, string? searchSource = null, bool paused = false,
        NzbMetadataAcquisition? metadata = null)
    {
        var prepared = PrepareMetadata(data, name, torrent: false);
        var jobForQueue = prepared.Job with { BatchDistinctExit = false, SearchSource = searchSource };
        jobForQueue.NzbMetadata = metadata;
        var draft = new DownloadDraft(jobForQueue, prepared.Key);
        lock (gate)
        {
            if (state.Jobs.Any(job => job.Id == draft.Job.Id)) return new([], 1);
            var match = ResolvePackageRule(draft, new(StartPaused: paused), null);
            var job = ApplyBatchOptions(draft, match, 1, captureArchiveDefault: false);
            SaveTorrentAwareIntake([job], []);
            return new([job.Id], 0);
        }
    }

    private static bool SupportsNews(Profile profile) => profile.Type is not ("tor" or "socks4" or "socks4a");

    private Profile? ConfiguredNewsLauncher() =>
        LauncherEnabled && state.NewsServer?.RouteId == state.Settings.LauncherVpnProfile
            ? RouteProfiles().FirstOrDefault(IsApplicationProfile) : null;

    private bool UsesLauncherForNews(DownloadItem job, Profile profile) =>
        job.Kind == "usenet" && state.NewsServer?.RouteId == profile.Id && IsApplicationProfile(profile);

    private async Task<string> DownloadUsenet(Transport transport, DownloadItem job, Transfer transfer, string staging,
        Action<long, long?> update, CancellationToken token)
    {
        NewsServer server;
        NewsFillSettings[] fills;
        bool repair;
        int connections;
        lock (gate)
        {
            server = state.NewsServer is { } configured &&
                (job.RequiredRoute == transfer.ProfileId || job.BatchDistinctExit || configured.RouteId == transfer.ProfileId)
                ? configured : throw new IOException(I18n.Diagnostic("The news server is waiting for the selected VPN or proxy profile.", "3e0ecd14ce9a"));
            fills = state.NewsFills.Where(entry => entry.Enabled && FillMatchesJob(job, transfer.ProfileId, entry.Server.RouteId)).ToArray();
            repair = job.UsenetPar2Repair ?? state.Settings.UsenetPar2Repair;
            connections = Math.Clamp(state.Settings.UsenetConnections, 1, 8);
        }
        Stage("nzb-metadata");
        string title;
        byte[] metadata;
        NzbMetadataAcquisition? acquisition;
        if (job.NzbData is string stored)
        {
            metadata = Convert.FromBase64String(stored);
            title = job.Url;
            acquisition = job.NzbMetadata;
        }
        else
        {
            var uri = WebUrl(job.Url);
            string? responseHost = null;
            metadata = await ReadNzb(transport.Client, uri, token, pacer: transfer.Pacer,
                responseAddress: address => responseHost = address.IdnHost);
            acquisition = new(job.SearchSource ?? "NZB-URL", uri.IdnHost, transfer.ProfileId, transfer.SelectedRouteLabel, DateTimeOffset.UtcNow)
            {
                OpenedPath = [.. transport.OpenedPath],
                ResponseHost = string.Equals(responseHost, uri.IdnHost, StringComparison.OrdinalIgnoreCase) ? null : responseHost
            };
            title = Usenet.UncompressedName(Path.GetFileName(uri.AbsolutePath));
        }
        var serverActivity = new UsenetServerActivity?[fills.Length + 1];
        var sources = fills.Select((entry, index) => CreateFillSource(job, transfer, entry.Server, index, ObserveServer)).ToArray();
        var contributors = new UsenetSourceContribution?[fills.Length + 1];
        var reusedSources = new Dictionary<UsenetResumeOrigin, UsenetResumedContribution>();
        UsenetResumeOrigin[] checkpointOrigins = [new(server.Host, server.Port, false, transfer.ProfileId, transfer.TransportRunId),
            .. fills.Select(fill => new UsenetResumeOrigin(fill.Server.Host, fill.Server.Port, true, fill.Server.RouteId,
                transfer.TransportRunId))];
        var started = transfer.StartedAt;
        var process = Path.GetFileName(Environment.ProcessPath) ?? "MultiTunnelDL";
        int primaryReported = 0;
        var received = await Usenet.Save(metadata, staging, title, update, token, connections,
            OpenPrimary, repair, report =>
            {
                lock (gate)
                {
                    if (job.UsenetMetrics is { } current)
                        job.UsenetMetrics = current with { RepairedFiles = report.ReconstructedFiles, Par2 = report };
                    if (report.Outcome == "finished")
                        RecordDecision(job, "usenet-par2", $"PAR2 shall have: {report.ReconstructedFiles} reconstructed file(s), and {report.VerifiedExistingFiles} Confirmed.",
                            transfer.ProfileId);
                }
            }, sources, Stage, () =>
            {
                if (Interlocked.Exchange(ref primaryReported, 1) == 0)
                    lock (gate) RecordUsenetSource(job, server, transfer.ProfileId, fill: false);
            }, manifest =>
            {
                lock (gate)
                {
                    job.NzbManifest = manifest;
                    job.NzbMetadata = acquisition;
                    if (job.UsenetAttempts is [.. var previous, { Outcome: "running" } active] && active.TransportRunId == transfer.TransportRunId)
                        job.UsenetAttempts = [.. previous, active with { NzbContentSha256 = manifest.ContentSha256, Metadata = acquisition?.Copy() }];
                    if (job.ContentCategory is null && manifest.Category is { } category)
                        (job.ContentCategory, job.ContentCategoryBasis) = (category, "nzb-manifest");
                    job.UsenetMetrics = new(started, manifest.Files, manifest.Articles, 0, 0, 0, 0, 0, 0, [])
                    { SegmentBuffer = new(UsenetRecentSegmentLimit) };
                }
            }, Observe, keepCompletion: true, observeServer: ObserveServer, checkpointOrigin: index => checkpointOrigins[index + 1]);
        Stage("nzb-finalizing");
        return received;

        async Task<Usenet.Session> OpenPrimary(CancellationToken ct)
        {
            ObserveServer(new(-1, Usenet.ServerEvent.Connecting));
            try
            {
                var session = await OpenNewsSession(transport, server, ct, transfer.Pacer);
                ObserveServer(new(-1, Usenet.ServerEvent.Connected, OpenedPath: transport.OpenedPath));
                return session;
            }
            catch (Exception error) when (!ct.IsCancellationRequested && ProbeError(error))
            {
                var (code, reply) = Usenet.ServerFailure(error);
                ObserveServer(new(-1, Usenet.ServerEvent.Failure, reply, code));
                throw;
            }
        }

        void ObserveServer(Usenet.ServerObservation observation)
        {
            lock (gate)
            {
                if (job.UsenetMetrics is not { } metrics) return;
                int index = observation.FillIndex + 1;
                bool fill = index > 0;
                var provider = fill ? fills[index - 1].Server : server;
                var route = fill ? provider.RouteId : transfer.ProfileId;
                var at = DateTimeOffset.UtcNow;
                var current = serverActivity[index] ?? new(provider.Host, provider.Port, route, ConnectionRouteName(route) ?? route,
                    fill, 0, 0, 0, 0, 0, null, null, at, []);
                serverActivity[index] = observation.Event switch
                {
                    Usenet.ServerEvent.Connecting => current with { SessionRequests = current.SessionRequests + 1, LastEventAt = at },
                    Usenet.ServerEvent.Connected => current with
                    {
                        SessionsOpened = current.SessionsOpened + 1, LastEventAt = at,
                        OpenedPath = observation.OpenedPath ?? current.OpenedPath
                    },
                    Usenet.ServerEvent.BodyRequest => current with { BodyRequests = current.BodyRequests + 1, LastEventAt = at },
                    Usenet.ServerEvent.BodyReply => current with
                    {
                        BodyReplies = current.BodyReplies + 1,
                        MissingReplies = current.MissingReplies + (observation.ReplyCode is 423 or 430 ? 1 : 0),
                        LastReply = observation.ReplyCode, LastEventAt = at,
                        BodyReplyCodes = CountUsenetReply(current.BodyReplyCodes, observation.ReplyCode)
                    },
                    Usenet.ServerEvent.PayloadDiscarded => current with
                    { DiscardedPayloadBytes = current.DiscardedPayloadBytes + observation.Bytes, LastEventAt = at },
                    _ => current with
                    {
                        Failures = current.Failures + 1, LastFailure = observation.FailureCode,
                        LastReply = observation.ReplyCode ?? current.LastReply, LastEventAt = at,
                        FailureCodes = CountUsenetFailure(current.FailureCodes, observation.FailureCode)
                    }
                };
                job.UsenetMetrics = metrics with { ServerActivity = serverActivity.OfType<UsenetServerActivity>().ToArray() };
            }
        }

        void Observe(Usenet.ArticleObservation observation)
        {
            lock (gate)
            {
                if (job.UsenetMetrics is not { } current) return;
                int providerIndex = observation.FillIndex + 1;
                if (observation.ResumedFrom is { } origin) AddResumedContribution(observation, origin);
                if (serverActivity[providerIndex] is { } provider && observation.Outcome is Usenet.ArticleOutcome.Accepted or Usenet.ArticleOutcome.Rejected)
                {
                    serverActivity[providerIndex] = observation.Outcome == Usenet.ArticleOutcome.Accepted
                        ? provider with { ValidatedArticles = provider.ValidatedArticles + 1, LastEventAt = DateTimeOffset.UtcNow }
                        : provider with { RejectedArticles = provider.RejectedArticles + 1, LastEventAt = DateTimeOffset.UtcNow };
                    current = current with { ServerActivity = serverActivity.OfType<UsenetServerActivity>().ToArray() };
                }
                if (observation is { FileNumber: > 0, SegmentNumber: > 0, Count: > 0 } && current.SegmentBuffer is { } recent)
                {
                    var activity = serverActivity[providerIndex];
                    bool hasServer = observation.Outcome is not (Usenet.ArticleOutcome.Resumed or Usenet.ArticleOutcome.Unavailable);
                    var nextEvent = current.SegmentEventCount + 1;
                    if (recent.Count == UsenetRecentSegmentLimit) recent.Dequeue();
                    recent.Enqueue(new(nextEvent, observation.FileNumber, observation.SegmentNumber, observation.Count,
                        observation.Outcome switch
                        {
                            Usenet.ArticleOutcome.Accepted => "accepted", Usenet.ArticleOutcome.Resumed => "resumed",
                            Usenet.ArticleOutcome.MissingOnPrimary or Usenet.ArticleOutcome.MissingOnFill => "missing",
                            Usenet.ArticleOutcome.Rejected => "rejected", _ => "unavailable"
                        }, observation.FileName, hasServer ? activity?.Host : null, hasServer ? activity?.RouteId : null,
                        hasServer ? providerIndex != 0 : null, observation.ReplyCode, observation.Bytes, DateTimeOffset.UtcNow)
                    { ResumedFrom = observation.ResumedFrom });
                    current = current with { SegmentEventCount = nextEvent };
                }
                job.UsenetMetrics = observation.Outcome switch
                {
                    Usenet.ArticleOutcome.Resumed => current with
                    {
                        ResumedArticles = current.ResumedArticles + observation.Count,
                        ResumedBytes = current.ResumedBytes + observation.Bytes,
                        ResumedSources = reusedSources.Values.ToArray()
                    },
                    Usenet.ArticleOutcome.MissingOnPrimary => current with { MissingOnPrimary = current.MissingOnPrimary + 1 },
                    Usenet.ArticleOutcome.Unavailable => current with { UnavailableArticles = current.UnavailableArticles + 1 },
                    Usenet.ArticleOutcome.Rejected => current with { RejectedArticles = current.RejectedArticles + 1 },
                    Usenet.ArticleOutcome.Accepted => current with { Sources = AddContribution(observation) },
                    _ => current
                };
            }
        }

        void AddResumedContribution(Usenet.ArticleObservation observation, UsenetResumeOrigin origin)
        {
            if (!reusedSources.TryGetValue(origin, out var contribution))
            {
                if (reusedSources.Count == 32) return;
                contribution = new(origin, 0, 0);
            }
            reusedSources[origin] = contribution with
            { Articles = contribution.Articles + observation.Count, Bytes = contribution.Bytes + observation.Bytes };
        }

        UsenetSourceContribution[] AddContribution(Usenet.ArticleObservation observation)
        {
            int index = observation.FillIndex + 1;
            if (contributors[index] is not { } contribution)
            {
                bool fill = index != 0;
                var provider = fill ? fills[index - 1].Server : server;
                var route = fill ? provider.RouteId : transfer.ProfileId;
                contribution = new(new(provider.Host, provider.Port, route, ConnectionRouteName(route),
                    fill, process, DateTimeOffset.UtcNow), 0, 0);
            }
            contributors[index] = contribution with
            {
                Articles = contribution.Articles + 1, DecodedBytes = contribution.DecodedBytes + observation.Bytes
            };
            return contributors.OfType<UsenetSourceContribution>().ToArray();
        }

        void Stage(string phase)
        {
            lock (gate)
            {
                job.UsenetPhase = phase;
                RecordDecision(job, "usenet-" + phase, UsenetPhaseLabel(phase)!, transfer.ProfileId);
            }
        }
    }

    internal static void BeginUsenetAttempt(State saved, DownloadItem job, string route, DateTimeOffset started, string? transportRunId = null)
    {
        bool local = route == "usenet-local";
        bool alreadyStored = local || job.NzbData is not null;
        var plan = DescribeUsenetPlan(saved, job, route);
        job.UsenetAttempts = [.. (job.UsenetAttempts ?? []).TakeLast(5),
            new(Guid.NewGuid().ToString("N"), started, null, local ? "local-verification" : "nntp", "running",
                null, null, plan, null)
            {
                TransportRunId = transportRunId, NzbContentSha256 = alreadyStored ? job.NzbManifest?.ContentSha256 : null,
                Metadata = alreadyStored ? job.NzbMetadata?.Copy() : null
            }];
        if (!local) job.UsenetMetrics = null;
    }

    internal static void EndUsenetAttempt(DownloadItem job, string outcome, DateTimeOffset? finished, string? failureCode = null)
    {
        if (job.UsenetAttempts is not [.. var earlier, { Outcome: "running" } active]) return;
        job.UsenetAttempts = [.. earlier, active with
        {
            Outcome = outcome, FinishedAt = finished, LastPhase = job.UsenetPhase, FailureCode = failureCode,
            Metrics = active.Mode == "nntp" ? CopyUsenetMetrics(job.UsenetMetrics) : null
        }];
    }

    private static UsenetReplyCount[] CountUsenetReply(UsenetReplyCount[] counts, int? reply)
    {
        if (reply is not int code) return counts;
        int index = Array.FindIndex(counts, count => count.Code == code);
        if (index < 0) return [.. counts, new(code, 1)];
        var updated = counts.ToArray();
        updated[index] = updated[index] with { Count = updated[index].Count + 1 };
        return updated;
    }

    private static UsenetFailureCount[] CountUsenetFailure(UsenetFailureCount[] counts, string? code)
    {
        if (code is null) return counts;
        int index = Array.FindIndex(counts, count => count.Code == code);
        if (index < 0) return [.. counts, new(code, 1)];
        var updated = counts.ToArray();
        updated[index] = updated[index] with { Count = updated[index].Count + 1 };
        return updated;
    }

    private static UsenetTransferMetrics? CopyUsenetMetrics(UsenetTransferMetrics? metrics) =>
        metrics is { } saved ? saved with
        {
            Sources = [.. saved.Sources], ResumedSources = [.. saved.ResumedSources], SegmentBuffer = null, RecentSegments = [.. saved.RecentSegments],
            Par2 = saved.Par2 is { } report ? report with { Files = [.. report.Files] } : null,
            ServerActivity = saved.ServerActivity.Select(server => server with
            { OpenedPath = [.. server.OpenedPath], BodyReplyCodes = [.. server.BodyReplyCodes], FailureCodes = [.. server.FailureCodes] }).ToArray()
        } : null;

    public UsenetTransferAttempt UsenetAttemptReceipt(string taskId, string attemptId)
    {
        lock (gate) return FindUsenetAttemptReceipt(state, taskId, attemptId, offline: false);
    }

    internal static UsenetTransferAttempt SavedUsenetAttemptReceipt(string taskId, string attemptId) =>
        FindUsenetAttemptReceipt(Storage.Read(), taskId, attemptId, offline: true);

    private static UsenetTransferAttempt FindUsenetAttemptReceipt(State snapshot, string taskId, string attemptId, bool offline)
    {
        if (!Guid.TryParseExact(attemptId, "N", out var key)) throw new FormatException(I18n.Diagnostic("Enter the NZB attempt identifier.", "f8d0c8f01168"));
        var job = snapshot.Jobs.Find(item => item.Id == taskId && item.Kind == "usenet")
            ?? throw new FileNotFoundException(I18n.Diagnostic("The Usenet order was not found.", "5552ed3c9d1e"));
        if (offline) job = DescribeSavedJob(job);
        string id = key.ToString("N");
        var attempt = job.UsenetAttempts?.FirstOrDefault(item => item.Id == id)
            ?? throw new FileNotFoundException(I18n.Diagnostic("The NZB attempt is not stored for this order.", "fbe3087755a8"));
        return CopyUsenetAttempt(job, attempt);
    }

    private static UsenetTransferAttempt[]? DescribeUsenetAttempts(DownloadItem job) =>
        job.UsenetAttempts?.Select(attempt => CopyUsenetAttempt(job, attempt)).ToArray();

    private static UsenetTransferAttempt CopyUsenetAttempt(DownloadItem job, UsenetTransferAttempt attempt) => attempt with
    {
        LastPhase = attempt.Outcome == "running" ? job.UsenetPhase : attempt.LastPhase,
        Metadata = attempt.Metadata?.Copy(),
        Plan = attempt.Plan is { } plan ? plan with { Fills = [.. plan.Fills] } : null,
        Metrics = CopyUsenetMetrics(attempt is { Outcome: "running", Mode: "nntp" } ? job.UsenetMetrics : attempt.Metrics)
    };

    private void RecordUsenetSource(DownloadItem job, NewsServer server, string routeId, bool fill)
    {
        var previous = job.UsenetSources;
        var source = new UsenetDownloadSource(server.Host, server.Port, routeId, ConnectionRouteName(routeId),
            fill, Path.GetFileName(Environment.ProcessPath) ?? "MultiTunnelDL", DateTimeOffset.UtcNow);
        job.UsenetSources = [.. (previous ?? []).Where(item => !item.Host.Equals(source.Host, StringComparison.OrdinalIgnoreCase) ||
            item.Port != source.Port || item.RouteId != source.RouteId || item.Fill != source.Fill).TakeLast(15), source];
        try { Storage.Save(state); }
        catch { job.UsenetSources = previous; throw; }
    }
}
