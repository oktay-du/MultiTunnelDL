using System.Net;

namespace MultiTunnelDL.Core;

public sealed record TorrentSeedingView(int Minutes, int UploadKiB, bool Running, string Detail, int? IncomingPort, long Uploaded,
    int RatioPercent = 0, string? I2pDestination = null, I2pSeedPublicationStatus? I2pDht = null,
    string? I2pTrackerStatus = null)
{
    public I2pSeedTrackerReceipt[]? I2pTrackers { get; init; }
    public I2pPexStatus? I2pPeerExchange { get; init; }
    public I2pSeedRunReceipt? I2pLastRun { get; init; }
    public bool? I2pLastRunSaved { get; init; }
}
public sealed record TorrentIngressStatus(string Route, int? ListeningPort, int Handshakes, int? LastConfirmedPort,
    DateTimeOffset? LastConfirmedAt, string? I2pDestination = null, bool I2pListening = false);
public sealed record LocalTorrentSeed(string Id, string Name, TorrentSeedingView Status, string Network = "torrent");

public sealed partial class Engine
{
    private sealed record SeedRoute(Profile Profile, string Key, Lease Lease, TorrentDiscoveryPolicy Policy);

    private sealed class SeedRun(CancellationTokenSource cancellation, SeedRoute[] routes, I2pSettings? i2p = null)
    {
        public CancellationTokenSource Cancellation { get; } = cancellation;
        public SeedRoute[] Routes { get; } = routes;
        public I2pSettings? I2p { get; } = i2p;
        public Task Work { get; set; } = Task.CompletedTask;
        public long Uploaded;
        public bool BytesVerified { get; set; }
        public string? StopReason { get; private set; }
        public void Stop(string reason)
        {
            if (StopReason is null || reason == "route-changed") StopReason = reason;
            Cancellation.Cancel();
        }
        public Dictionary<string, TorrentIngressStatus> Ingress { get; } = [];
    }

    private readonly Dictionary<string, SeedRun> torrentSeeds = [];
    private readonly Dictionary<string, TorrentSeedingView> torrentSeedResults = [];
    private readonly Dictionary<string, TorrentIngressStatus[]> torrentIngressResults = [];

    public TorrentIngressStatus[] TorrentIncomingStatus(string id)
    {
        lock (gate)
        {
            _ = localTorrentSeeds.GetValueOrDefault(id) ?? TorrentInspectionTask(id);
            return torrentSeeds.TryGetValue(id, out var run) ? run.Ingress.Values.ToArray() :
                (torrentIngressResults.GetValueOrDefault(id) ?? []).ToArray();
        }
    }
    private readonly HashSet<string> waitingTorrentSeeds = [];
    private readonly Dictionary<string, DownloadItem> localTorrentSeeds = [];

    public Task<string> SeedLocalTorrent(string metadata, string source, string route, int minutes, int uploadKiB,
        CancellationToken token,string? accepted=null) => SeedLocalSharing(metadata, source, route, minutes, uploadKiB, i2p: false, token,accepted:accepted);

    public Task<string> SeedLocalI2pTorrent(string metadata, string source, int minutes, int uploadKiB,
        CancellationToken token,string? accepted=null) => SeedLocalSharing(metadata, source, I2pTorrentRoute, minutes, uploadKiB, i2p: true, token,accepted:accepted);

    private async Task<string> SeedLocalSharing(string metadata, string source, string route, int minutes, int uploadKiB,
        bool i2p, CancellationToken token, byte[]? verified = null, bool preferV2 = false, DownloadItem? reviewedJob = null,string? accepted=null)
    {
        RequireNetworkAction(i2p?I2pTorrentKind:"torrent","offer");
        if (minutes is < 1 or > 1440 || uploadKiB is < 1 or > 100000)
            throw new FormatException(I18n.Diagnostic("Duration 1–1440 minutes and upload limit 1–100000 KiB/s.", "d0ed11b4541d"));
        source = Path.GetFullPath(source);
        if (i2p) source = LocalShareFiles.ValidatePath(source);
        if (!File.Exists(source) && !Directory.Exists(source))
            throw new IOException(I18n.Diagnostic("Select the original file or torrent’s original folder.", "64491fcc0f97"));
        var data = verified;
        if (data == null)
        {
            await using var stream = i2p ? LocalShareFiles.Open(Path.GetFullPath(metadata)) : File.OpenRead(metadata);
            data = await Torrent.ReadBounded(stream, Torrent.MaxMetadata, token);
        }
        var seed = new Torrent.SeedSource(data, preferV2);
        if (!i2p && !seed.Public)
            throw new IOException(I18n.Diagnostic("Public BitTorrent metadata is required for the selected route.", "9dd98f021b62"));
        using var release=await BeforeSeed(seed,source,accepted,token).ConfigureAwait(false);
        lock (gate)
        {
            token.ThrowIfCancellationRequested();
            if(release!=null)EnforceRelease(release,accepted);
            RequireNetworkAction(i2p?I2pTorrentKind:"torrent","offer");
            RequireSharingPath(source);
            if (reviewedJob != null) RequireShareTarget(CurrentContentJob(reviewedJob),"torrent");
            if (i2p) seed.RequireI2pSeed(state.I2p);
            else if (!SeedProfiles().Any(profile => profile.Id == route) || !TunnelUnderlayReady())
                throw new IOException(I18n.Diagnostic("Seeding requires an active protected torrent route.", "333f2617cf6e"));
            var id = "local-seed-" + Guid.NewGuid().ToString("N");
            var spec = new DownloadItem(id, Path.GetFileName(metadata), "") { Kind = i2p ? I2pTorrentKind : "torrent", File = source,
                TorrentData = Convert.ToBase64String(data), TorrentPreferV2 = preferV2, LastRouteId = route, TorrentSeedMinutes = minutes,
                TorrentUploadLimitKiB = uploadKiB, TorrentSeedingConfigured = i2p, Status = "Finished" };
            spec.SeedReviewRevision=accepted;
            localTorrentSeeds.Add(id, spec);
            StartTorrentSeed(spec);
            return id;
        }
    }

    public LocalTorrentSeed[] LocalTorrentSeeds()
    {
        lock (gate) return localTorrentSeeds.Values.Select(job =>
            new LocalTorrentSeed(job.Id, job.Url, SeedStatus(job), job.Kind)).ToArray();
    }

    public LocalTorrentSeed[] CompletedTorrentSeeds()
    {
        lock (gate) return state.Jobs.Where(job => job.Status == "Finished" && job.Kind is ("torrent" or I2pTorrentKind))
            .Select(job => new LocalTorrentSeed(job.Id, TaskName(job), SeedStatus(job), job.Kind)).ToArray();
    }

    public RouteServiceChoice[] PublicationRoutes()
    {
        lock (gate) return SeedProfiles().DistinctBy(profile => profile.Id)
            .Select(profile => new RouteServiceChoice(profile.Id, profile.Name)).ToArray();
    }

    private IEnumerable<Profile> SeedProfiles() => DownloadCandidates().OfType<Profile>()
        .Where(candidate => IsGopeedRoute(candidate) && TorrentLayersAllowed(state.Settings, candidate));

    public void StopLocalTorrentSeed(string id)
    {
        lock (gate)
        {
            if (!localTorrentSeeds.ContainsKey(id)) return;
            waitingTorrentSeeds.Remove(id);
            if (torrentSeeds.TryGetValue(id, out var run)) run.Stop("manual-stop");
            else torrentSeedResults.Remove(id);
            localTorrentSeeds.Remove(id);
        }
    }

    public TorrentSeedingView TorrentSeeding(string id)
    {
        lock (gate)
        {
            return SeedStatus(localTorrentSeeds.GetValueOrDefault(id) ?? TorrentInspectionTask(id));
        }
    }

    private TorrentSeedingView SeedStatus(DownloadItem job)
    {
        var result = torrentSeedResults.GetValueOrDefault(job.Id, new(0, 256, false, "Ready", null, 0));
        return result with { Minutes = job.TorrentSeedMinutes, UploadKiB = job.TorrentUploadLimitKiB,
            RatioPercent = job.TorrentSeedRatioPercent, I2pTrackers = result.I2pTrackers?.ToArray(),
            I2pLastRun = CopyI2pSeedReceipt(result.I2pLastRun ?? job.I2pLastSeedRun),
            I2pLastRunSaved = result.I2pLastRunSaved ?? (job.I2pLastSeedRun is null ? null : true),
            Uploaded = torrentSeeds.TryGetValue(job.Id, out var active) ? Interlocked.Read(ref active.Uploaded) : result.Uploaded };
    }

    public async Task<TorrentSeedingView> ConfigureReviewedSeed(string id,int minutes,int uploadKiB,int ratioPercent,string? accepted,CancellationToken token)
    {
        DownloadItem copy;
        lock(gate)copy=TorrentInspectionTask(id) with {};
        if(minutes==0 || copy.Status!="Finished")return ConfigureTorrentSeeding(id,minutes,uploadKiB,ratioPercent);
        var source=new Torrent.SeedSource(TorrentBytes(copy)??throw new IOException(I18n.Diagnostic("Torrent is missing.", "e671c063e5dc")),copy.TorrentPreferV2);
        using var batch=await BeforeSeed(source,copy.File,accepted,token).ConfigureAwait(false);
        lock(gate)
        {
            token.ThrowIfCancellationRequested();
            var current=CurrentContentJob(copy);
            if(batch!=null)EnforceRelease(batch,accepted);
            return ConfigureTorrentSeeding(id,minutes,uploadKiB,ratioPercent,accepted);
        }
    }

    public TorrentSeedingView ConfigureTorrentSeeding(string id, int minutes, int uploadKiB, int? ratioPercent = null,string? accepted=null)
    {
        if (minutes is < 0 or > 1440 || uploadKiB is < 1 or > 100000)
            throw new FormatException(I18n.Diagnostic("Select the duration of seeding 0–1440 minutes and the upload limit 1–100000 KiB/s.", "1fcfe29d721e"));
        if (ratioPercent is < 0 or > 10000)
            throw new FormatException(I18n.Diagnostic("The seeding target must be between 0 and 10000 percent.", "4a68f8b761cf"));
        lock (gate)
        {
            var job = TorrentInspectionTask(id);
            if (minutes > 0 && torrentSeeds.ContainsKey(id))
                throw new IOException(I18n.Diagnostic("Ending ongoing seeding first to change duration or upload limit.", "78091d188657"));
            if (minutes > 0)
            {
                if (job.Kind == I2pTorrentKind && job.Status != "Finished")
                    throw new IOException(I18n.Diagnostic("I2P seeding can be started after the download is complete.", "5c50e67b0c73"));
                RequireSeedContent(job);
            }
            var previous = (job.TorrentSeedMinutes, job.TorrentUploadLimitKiB, job.TorrentSeedingConfigured, job.TorrentSeedRatioPercent);
            job.TorrentSeedMinutes = minutes;
            job.TorrentUploadLimitKiB = uploadKiB;
            job.TorrentSeedingConfigured = true;
            if (ratioPercent is int ratio) job.TorrentSeedRatioPercent = ratio;
            try { Storage.Save(state); }
            catch { (job.TorrentSeedMinutes, job.TorrentUploadLimitKiB, job.TorrentSeedingConfigured, job.TorrentSeedRatioPercent) = previous; throw; }
            job.SeedReviewRevision=minutes>0?accepted:null;
            if (minutes == 0)
            {
                waitingTorrentSeeds.Remove(id);
                if (torrentSeeds.TryGetValue(id, out var active)) active.Stop("manual-stop");
                else torrentSeedResults.Remove(id);
            }
            else if (minutes > 0 && job.Status == "Finished" && !torrentSeeds.ContainsKey(id)) StartTorrentSeed(job);
            return TorrentSeeding(id);
        }
    }

    private void RequireSeedContent(DownloadItem job)
    {
        RequireNetworkAction(job.Kind,"offer");
        if(PrivateTarget(job,job.Kind) || Confidential(job,originalSwarm:true))throw new IOException(I18n.Diagnostic("Release for this order blocked.", "74e42d7cde01"));
        if ((job.Kind != I2pTorrentKind && job.TorrentSelection is not null) || TorrentBytes(job) is not { } raw)
            throw new IOException(I18n.Diagnostic("Seeding requires a full torrent with verified .torrent metadata.", "7591dfd1ef2d"));
        var source = new Torrent.SeedSource(raw, job.TorrentPreferV2 || Torrent.PrefersV2(job.Url));
        if (job.Kind == I2pTorrentKind) source.RequireI2pSeed(state.I2p, job.TorrentSelection, job.TorrentPeerSources);
        else if (!source.Public || source.Length == 0)
            throw new IOException(I18n.Diagnostic("Seeding requires a full public torrent with verified .torrent metadata.", "057bc76d2f60"));
    }

    private void StartTorrentSeed(DownloadItem job)
    {
        if (job.Kind is not ("torrent" or I2pTorrentKind) || job.TorrentSeedMinutes <= 0 || job.TorrentData is null ||
            (job.Kind != I2pTorrentKind && job.TorrentSelection is not null) || lifetime.IsCancellationRequested || torrentSeeds.ContainsKey(job.Id)) return;
        waitingTorrentSeeds.Remove(job.Id);
        if (!NetworkPermits(state.Settings,job.Kind,"offer") || PrivateTarget(job,job.Kind) || Confidential(job,originalSwarm:true)) return;
        if (job.Kind == I2pTorrentKind)
        {
            if (job.TorrentSeedingConfigured) StartI2pTorrentSeed(job);
            return;
        }
        var profiles = SeedProfiles().Where(candidate => candidate.Id == job.LastRouteId || candidate.Id == job.TorrentSecondaryRoute)
            .DistinctBy(candidate => candidate.Id).OrderByDescending(candidate => candidate.Id == job.LastRouteId).ToArray();
        if (profiles.Length == 0 || !TunnelUnderlayReady())
        {
            torrentSeedResults[job.Id] = new(job.TorrentSeedMinutes, job.TorrentUploadLimitKiB, false,
                "Protected app route not available. Start again from the menu.", null, 0);
            return;
        }
        if (torrentSeeds.Count >= 2)
        {
            waitingTorrentSeeds.Add(job.Id);
            torrentSeedResults[job.Id] = new(job.TorrentSeedMinutes, job.TorrentUploadLimitKiB, false,
                "Wait for a free seeding place", null, 0);
            return;
        }
        List<SeedRoute> routes = [];
        foreach (var profile in profiles)
        {
            var core = CoreFor(profile);
            var key = TransportKey(profile, core);
            try
            {
                var policy = (CurrentTorrentPolicy() with
                {
                    IncomingPeers = NetworkPermits(state.Settings,"torrent","receive") && state.Settings.TorrentIncomingPeers &&
                        (string.IsNullOrEmpty(state.Settings.TorrentIncomingRoute) || state.Settings.TorrentIncomingRoute == profile.Id),
                    ObserveDht = node => ObserveDht(profile, key, node),
                    DhtContacts = WithMainlineSeeds(RecentDhtContacts(profile, key),
                        IsDhtAppRoute(profile) ? state.Settings.LocalMainlineSeeds : null)
                }).Restrict(job.TorrentPeerSources);
                routes.Add(new(profile, key, Borrow(key, profile, core), policy));
            }
            catch (Exception error) when (ProbeError(error) || error is UnauthorizedAccessException)
            {
                torrentSeedResults[job.Id] = new(job.TorrentSeedMinutes, job.TorrentUploadLimitKiB, false, Outcome(error), null, 0);
            }
        }
        if (routes.Count == 0) return;
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        var seed = new SeedRun(cancellation, [.. routes]);
        torrentSeeds.Add(job.Id, seed);
        torrentIngressResults.Remove(job.Id);
        var path = job.File;
        int limit = job.TorrentUploadLimitKiB;
        int minutes = job.TorrentSeedMinutes;
        int ratioPercent = job.TorrentSeedRatioPercent;
        Update("Files and order routes are checked", null);
        string? accepted=job.SeedReviewRevision;
        job.SeedReviewRevision=null;
        seed.Work = Task.Run(async () =>
        {
            var token = cancellation.Token;
            string end = "Seeds are ending";
            using var targetReached = new CancellationTokenSource();
            try
            {
                var source = new Torrent.SeedSource(TorrentBytes(job)!, job.TorrentPreferV2 || Torrent.PrefersV2(job.Url));
                using var release=await BeforeSeed(source,path,accepted,token).ConfigureAwait(false);
                var active = (await Task.WhenAll(seed.Routes.Select(Confirm))).OfType<ConfirmedSeedRoute>()
                    .DistinctBy(route => route.Exit).ToArray();
                if (active.Length == 0)
                    throw new IOException(I18n.Diagnostic("The app route does not provide a confirmed torrent output IP.", "d52885d47e08"));
                await source.Verify(path, token);
                lock (gate)
                {
                    if(release!=null)EnforceRelease(release,accepted);
                    seed.BytesVerified = true;
                }
                long? target = UploadTargetBytes(source.PayloadLength, ratioPercent);
                using var pacer = new DownloadPacer(scheduledUploadPacer);
                pacer.Set(limit);
                var outcomes = await Task.WhenAll(active.Select(route => Serve(route, source, pacer, active.Length, target)));
                var problems = outcomes.OfType<string>().ToArray();
                if (targetReached.IsCancellationRequested) end = $"Upload target of {ratioPercent}% reached";
                else if (problems.Length > 0) end = string.Join(" · ", problems);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error) when (ProbeError(error) || error is UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
            { end = error is IOException or FormatException ? error.Message : "The seeding attempt failed."; }
            finally
            {
                foreach (var route in seed.Routes) Return(route.Key, route.Lease);
                lock (gate)
                {
                    torrentSeeds.Remove(job.Id);
                    cancellation.Dispose();
                    if (!job.Id.StartsWith("local-seed-", StringComparison.Ordinal) && seed.Ingress.Count > 0)
                    {
                        if (torrentIngressResults.Count >= RetainedTorrentJobs)
                            torrentIngressResults.Remove(torrentIngressResults.First().Key);
                        torrentIngressResults[job.Id] = seed.Ingress.Values.Select(entry => entry with { ListeningPort = null }).ToArray();
                    }
                    if (!job.Id.StartsWith("local-seed-", StringComparison.Ordinal) || localTorrentSeeds.ContainsKey(job.Id))
                        torrentSeedResults[job.Id] = new(job.TorrentSeedMinutes, limit, false, end, null, Interlocked.Read(ref seed.Uploaded));
                    else torrentSeedResults.Remove(job.Id);
                }
            }

            async Task<ConfirmedSeedRoute?> Confirm(SeedRoute route)
            {
                try
                {
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                    deadline.CancelAfter(TimeSpan.FromSeconds(80));
                    var transport = await route.Lease.Transport.WaitAsync(deadline.Token);
                    if (transport.SupportsPeerTcp && IPAddress.TryParse(await ReadIntakeExit(transport, deadline.Token), out var exit))
                        return new(route, transport, exit);
                }
                catch (Exception error) when (!token.IsCancellationRequested && ProbeError(error)) { }
                return null;
            }

            async Task<string?> Serve(ConfirmedSeedRoute route, Torrent.SeedSource source, DownloadPacer pacer, int count, long? target)
            {
                try
                {
                    using var output = ServiceBudget(pacer, "torrent", route.Route.Profile.Id, job.Id, job, route.Exit.ToString());
                    await source.Run(route.Transport, route.Exit, path, route.Route.Policy, minutes, output,
                        (message, port) =>
                        {
                            if (route.Route.Policy.IncomingPeers) Incoming(route.Route.Profile, port, confirmed: false);
                            Update($"{count} Seeding outputs · {route.Route.Profile.Name} · {message}", port);
                        },
                        size =>
                        {
                            if (Interlocked.Add(ref seed.Uploaded, size) >= target) targetReached.Cancel();
                        }, token, targetReached.Token, port =>
                        {
                            Incoming(route.Route.Profile, port, confirmed: true);
                            Update($"{count} Seeding outputs · {route.Route.Profile.Name} · Incoming handshake confirmed", null);
                        });
                    return null;
                }
                catch (OperationCanceledException) when (targetReached.IsCancellationRequested) { return null; }
                catch (Exception error) when (!token.IsCancellationRequested && ProbeError(error))
                {
                    var message = $"{route.Route.Profile.Name}: {Outcome(error)}";
                    Update(message, null);
                    return message;
                }
                finally
                {
                    if (route.Route.Policy.IncomingPeers) Incoming(route.Route.Profile, null, confirmed: false);
                }
            }
        });

        void Incoming(Profile profile, int? port, bool confirmed)
        {
            lock (gate)
            {
                var current = seed.Ingress.GetValueOrDefault(profile.Id) ?? new(profile.Name, null, 0, null, null);
                seed.Ingress[profile.Id] = confirmed
                    ? current with { ListeningPort = null, Handshakes = current.Handshakes + 1, LastConfirmedPort = port,
                        LastConfirmedAt = DateTimeOffset.UtcNow }
                    : current with { ListeningPort = port };
            }
        }

        void Update(string message, int? port)
        {
            lock (gate)
                torrentSeedResults[job.Id] = new(job.TorrentSeedMinutes, limit, true, message, port, Interlocked.Read(ref seed.Uploaded));
        }
    }

    internal static long? UploadTargetBytes(long size, int ratioPercent) => ratioPercent == 0 ? null :
        (long)Math.Min(long.MaxValue, Math.Ceiling(size * (decimal)ratioPercent / 100));

    private sealed record ConfirmedSeedRoute(SeedRoute Route, Transport Transport, IPAddress Exit);

    private void MonitorTorrentSeeds()
    {
        if (torrentSeeds.Count == 0 && waitingTorrentSeeds.Count == 0) return;
        bool? protectedHost = null;
        bool HostReady() => protectedHost ??= TunnelUnderlayReady();
        foreach (var (id, seed) in torrentSeeds)
        {
            bool removed = !localTorrentSeeds.ContainsKey(id) && !state.Jobs.Any(job => job.Id == id && job.Status == "Finished");
            bool invalidRoute = seed.I2p is { } i2p ? !SameI2pSeedRoute(i2p) :
                !HostReady() || seed.Routes.Any(route => !state.Profiles.Contains(route.Profile) || !IsLauncherDownloadRoute(route.Profile) ||
                    !TorrentLayersAllowed(state.Settings, route.Profile) || route.Key != TransportKey(route.Profile, CoreFor(route.Profile)));
            if (removed || invalidRoute) seed.Stop(invalidRoute ? "route-changed" : "task-removed");
        }
        if (torrentSeeds.Count >= 2 || waitingTorrentSeeds.Count == 0) return;
        foreach (var id in waitingTorrentSeeds.ToArray())
        {
            if (torrentSeeds.Count >= 2) break;
            var job = localTorrentSeeds.GetValueOrDefault(id) ?? state.Jobs.FirstOrDefault(job => job.Id == id && job.Status == "Finished");
            if (job is not null && job.Kind != I2pTorrentKind && !HostReady()) continue;
            waitingTorrentSeeds.Remove(id);
            if (job is not null) StartTorrentSeed(job);
        }
    }
}
