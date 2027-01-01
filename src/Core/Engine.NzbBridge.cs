namespace MultiTunnelDL.Core;

public sealed record NzbBridgeSource(string Host, int Port, int Articles);
public sealed record NzbBridgeEvidence(string RouteId, string RouteName, int ProcessId, NzbBridgeSource[] Servers)
{
    public NzbConnectionDiagnosis? Diagnosis { get; init; }
    public int Articles => Servers.Sum(s => s.Articles);
}

public sealed partial class Engine
{
    public const string VpnNzbGet = "@vpn-nzbget";
    public const string VpnSabnzbd = "@vpn-sabnzbd";
    private readonly Dictionary<string, (Lease Route, CancellationTokenSource Stop, Task Done,
        NzbConnectionTracker Diagnostic, string? Request)> nzbBridges = new();

    public NzbConnectionDiagnosis? ActiveNzbConnection(string requestId)
    {
        lock (gate)
            return nzbBridges.Values.FirstOrDefault(x => x.Request != null && x.Request == requestId).Diagnostic?.Snapshot();
    }

    private ExternalNzbJob WithLiveConnection(ExternalNzbJob job)
    {
        if (job.Bridge is not { } bridge || !nzbBridges.TryGetValue(job.TrackingId, out var active)) return job;
        var live = active.Diagnostic.Snapshot();
        var servers = bridge.Servers.ToArray();
        foreach (var row in live.Steps)
            if (row.ServerIndex is int index) servers[index] = servers[index] with { Articles = row.Articles };
        return job with { Bridge = bridge with { Diagnosis = live, Servers = servers } };
    }

    private static Service? BridgeTarget(string name) => name switch
    {
        VpnNzbGet => new(name, "nzbget", "bridge:nzbget", "", ""),
        VpnSabnzbd => new(name, "sabnzbd", "bridge:sabnzbd", "", ""),
        _ => null
    };

    public static string NzbClientLabel(string name) => name switch
    {
        VpnNzbGet => "NCBGet · VPN bridge",
        VpnSabnzbd => "SABnzbd · VPN bridge",
        _ => name
    };

    private bool UseNzbBridge(Service service)
    {
        lock (gate)
            return BridgeTarget(service.Name) == service ||
                (LauncherEnabled || state.NewsServer is { RouteId: not DirectRoute })
                && Services.Local(Services.Url(service.Url));
    }

    public bool StopNzbBridge(string trackingId)
    {
        lock (gate)
        {
            if (!nzbBridges.TryGetValue(trackingId, out var runningBridge)) return false;
            runningBridge.Diagnostic.End("stopped", "Bridge manually stopped");
            runningBridge.Stop.Cancel();
            return true;
        }
    }

    private void RevokeNzbBridges(Lease? route = null)
    {
        lock (gate)
            foreach (var bridge in nzbBridges.Values)
                if (route is null || bridge.Route == route)
                {
                    bridge.Diagnostic.Fail("vpn");
                    bridge.Stop.Cancel();
                }
    }

    private async Task FinishNzbBridges()
    {
        Task[] jobs;
        lock (gate) jobs = nzbBridges.Values.Select(x => x.Done).ToArray();
        await Task.WhenAll(jobs).ConfigureAwait(false);
    }

    private async Task<object> SendBridgedNzb(Service service, byte[] data, string file, string? source,
        CancellationToken caller, NzbRequestIdentity? identity, HeldIndexerNzb? reviewed, NzbMetadataAcquisition? metadata, Action? recorded = null)
    {
        if (!BackgroundNetworkEnabled || !OperatingSystem.IsWindows())
            throw new IOException(I18n.Diagnostic("The VPN bridge requires Windows live operation.", "a6248237e578"));
        OfflineTestGuard.RequireLive("NCB VPN bridge");
        bool get = service.Kind == "nzbget";
        string exe = (get ? FindInstalledNzbClient("NZBGet", "nzbget.exe") :
            FindInstalledNzbClient("SABnzbd", "SABnzbd-console.exe")) ??
            throw new IOException((I18n.Diagnostic("The VPN bridge requires local installation of", "f2299f04c3ae") + " ") + (get ? "NZBGet." : I18n.Diagnostic("SABnzbd with console program.", "43c56e98be99")));
        var articles = Usenet.Parse(data).SelectMany(x => x.Articles).ToHashSet(StringComparer.Ordinal);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(caller, lifetime.Token);
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var token = stop.Token;
        string tracking = Guid.NewGuid().ToString("N");
        DateTimeOffset submitted = DateTimeOffset.UtcNow;
        Profile route;
        Lease lease;
        int generation;
        string key, folder;
        NewsServer[] servers;
        NzbConnectionTracker diagnostic;
        lock (gate)
        {
            token.ThrowIfCancellationRequested();
            if (BridgeTarget(service.Name) != service) RequireCurrentNzbService(service, token);
            var main = state.NewsServer ?? throw new IOException(I18n.Diagnostic("First, set up a Usenet main server with a VPN profile.", "7eb87ffb9bd0"));
            servers = [main, ..state.NewsFills.Where(x => x.Enabled).Select(x => x.Server)];
            if (servers.Any(s => s.RouteId != main.RouteId))
                throw new IOException(I18n.Diagnostic("For the VPN bridge, all active news servers must use the same VPN route.", "399e07029345"));
            if (LauncherEnabled && state.Settings.LauncherVpnProfile != main.RouteId)
                throw new IOException(I18n.Diagnostic("The app VPN and news servers must use the same VPN route.", "32be7a2b2d69"));
            route = (LauncherEnabled ? LauncherProfile() : RouteProfiles().FirstOrDefault(p => p.Id == main.RouteId))
                ?? throw new IOException(I18n.Diagnostic("For the VPN bridge, an active tunnel profile is missing.", "c90cfb4f074a"));
            if (route.Id is LauncherWindowsVpn or DirectRoute or NativeWindowsRoute || !IsLauncherProtocol(route) || !SupportsNews(route) || !TunnelRouteReady(route))
                throw new IOException(I18n.Diagnostic("The VPN bridge requires a shared app tunnel, and a direct connection is locked.", "965591101740"));
            if (reviewed is not null) RequireHeldIndexerNzb(reviewed);
            generation = launcherGeneration;
            folder = state.Settings.Folder;
            string core = CoreFor(route);
            key = TransportKey(route, core);
            lease = Borrow(key, route, core);
            diagnostic = new(get, servers);
            nzbBridges.Add(tracking, (lease, stop, done.Task, diagnostic, identity?.Id));
        }

        string? externalId = null;
        string? destination = null;
        NzbBridgeClient? client = null;
        ExternalNzbCheck[] checks = [];
        string? lastPhase = null;
        int? lastProgress = null;
        void Record(string phase, string? raw = null, int? progress = null)
        {
            if (phase == lastPhase && progress == lastProgress) return;
            var counts = client?.Counts ?? new int[servers.Length];
            var evidence = new NzbBridgeEvidence(route.Id, route.Name, client?.ClientPid ?? 0,
                servers.Select((s,i) => new NzbBridgeSource(s.Host, s.Port, counts[i])).ToArray())
                { Diagnosis = diagnostic.Snapshot() };
            var at = DateTimeOffset.UtcNow;
            var check = new ExternalNzbCheck("found", at, "local", "VPN Bridge · Local")
            {
                ObservedExternalId = externalId, ObservedPhase = phase, ObservedProgress = progress, ObservedDestination = destination
            };
            checks = [..checks.TakeLast(ExternalNzbCheckLimit - 1), check];
            var info = reviewed is null ? metadata : reviewed.Metadata with { ReusedReview = true };
            if (get)
            {
                var job = new NzbGetJob(tracking, service.Name, file, submitted, externalId is null ? null : int.Parse(externalId),
                    phase, raw, progress, destination, at)
                {
                    SearchSource = source, NzbMetadata = info, Bridge = evidence, Checks = checks, LastCheck = check,
                    HandoffRouteId = "local", HandoffRouteName = "VPN Bridge · Local"
                };
                SaveNzbHandoff(state.NzbGetHandoffs, new(service.Url, job, identity), r => r.Job.TrackingId);
            }
            else
            {
                var job = new SabNzbJob(tracking, service.Name, file, submitted, externalId, phase, raw, progress,
                    destination, at, "local", "VPN Bridge · Local")
                { SearchSource = source, NzbMetadata = info, Bridge = evidence, Checks = checks, LastCheck = check };
                SaveNzbHandoff(state.SabNzbHandoffs, new(service.Url, job, identity), r => r.Job.TrackingId);
            }
            lastProgress = progress;
            lastPhase = phase;
        }

        Task[] workers = [];
        string stage = "vpn";
        try
        {
            Record("connecting");
            recorded?.Invoke();
            // Keep the desktop responsive even if process creation waits for user approval.
            await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
            var transport = await lease.Transport.WaitAsync(token).ConfigureAwait(false);
            void Validate()
            {
                token.ThrowIfCancellationRequested();
                lock (gate)
                {
                    if (generation != launcherGeneration || !transports.TryGetValue(key, out var current) || current != lease ||
                        !route.Enabled || !transport.LauncherTransportAvailable || (LauncherEnabled && !launcherReady))
                    {
                        diagnostic.Fail("vpn");
                        throw new IOException(I18n.Diagnostic("The bound VPN tunnel is no longer ready.", "ffb79ba0af72"));
                    }
                }
            }
            Validate();
            diagnostic.Ready("vpn", route.Name);
            diagnostic.Begin(stage = "start");
            client = new NzbBridgeClient(service.Kind, exe, folder, servers.Length, articles);
            using var revoke = token.Register(client.Stop);
            async Task Protect(Func<Task> action, int? index = null)
            {
                try { await action(); }
                catch (Exception) when (token.IsCancellationRequested) { }
                catch (Exception ex)
                {
                    // A broken NNTP stream can beat the periodic lease check by one tick.
                    if (index == null || !transport.LauncherTransportAvailable) diagnostic.Fail("vpn");
                    else diagnostic.Fail("server", ex, index);
                    await stop.CancelAsync();
                }
            }
            async Task Monitor()
            {
                while (true)
                {
                    await Task.Delay(250, token);
                    Validate();
                }
            }
            workers = [Protect(Monitor), ..servers.Select((s,i) => Protect(() => client.Serve(i,
                ct => OpenNewsSession(transport, s, ct, downloadPacer, stage: part => diagnostic.Server(i, part)),
                Validate, token, diagnostic), i))];
            var (local, api) = await client.Start(token, () =>
            {
                diagnostic.Ready("start", "Process started");
                diagnostic.Begin(stage = "api");
            });
            diagnostic.Ready("api", "Local port ready");
            diagnostic.Begin(stage = "submit");
            using var http = api;
            Validate();
            lock (gate)
            {
                if (reviewed is not null) RequireHeldIndexerNzb(reviewed);
                if (BridgeTarget(service.Name) != service) RequireCurrentNzbService(service, token);
                Record("submitting");
            }
            externalId = get ? (await Services.AppendNzbGet(local, http, data, file, tracking, token)).ToString() :
                await Services.SubmitSabNzb(local, http, data, file, token);
            diagnostic.Ready("submit", "The client has accepted the order");
            diagnostic.Begin(stage = "transfer", "Client processes the order");
            Record("queued");
            int absent = 0;
            int observed = 0;
            var idle = System.Diagnostics.Stopwatch.StartNew();
            while (true)
            {
                await Task.Delay(500, token);
                Validate();
                int transferred = client.Counts.Sum();
                if (transferred != observed) { observed = transferred; idle.Restart(); }
                if (idle.Elapsed > TimeSpan.FromMinutes(3))
                {
                    diagnostic.End("idle", "3 minutes without new article · Check client status");
                    await stop.CancelAsync();
                    token.ThrowIfCancellationRequested();
                }
                string? phase, raw;
                int? progress;
                if (get)
                {
                    var item = await Services.ReadNzbGetState(local, http, tracking, token);
                    if (item != null && item.Id.ToString() != externalId) throw new IOException(I18n.Diagnostic("NCBGet reports another order.", "3af99fc4e5ab"));
                    (phase,raw,progress) = (item?.Phase,item?.RawStatus,item?.Progress);
                }
                else
                {
                    var item = await Services.ReadSabNzbState(local, http, externalId, token);
                    (phase,raw,progress) = (item?.Phase,item?.RawStatus,item?.Progress);
                }
                if (phase is null && ++absent <= 16) continue;
                if (phase is null or "failed" or "deleted" or "warning" or "paused" or "unknown")
                    throw new IOException(I18n.Diagnostic("The external client could not complete the download.", "c15cb8c10b31"));
                absent = 0;
                Validate();
                if (phase == "finished")
                {
                    if (client.Counts.Sum() == 0) throw new IOException(I18n.Diagnostic("No article about the VPN bridge confirmed.", "2158b75a03a2"));
                    lock (gate)
                    {
                        Validate();
                        destination = client.Commit(tracking, file);
                        diagnostic.Ready("transfer", "Files taken over");
                        diagnostic.End("finished", "Download completed");
                        Record(phase, raw, 100);
                    }
                    break;
                }
                diagnostic.ClientPhase(phase);
                Record(phase, raw, progress);
            }
            return get ? new NzbGetSubmission(service.Name, int.Parse(externalId), tracking)
                { HandoffRouteId = "local", HandoffRouteName = "VPN Bridge · Local" } :
                new SabNzbSubmission(service.Name, [externalId], tracking)
                { HandoffRouteId = "local", HandoffRouteName = "VPN Bridge · Local" };
        }
        catch (Exception e)
        {
            bool stopped = token.IsCancellationRequested;
            if (stopped) diagnostic.End("stopped", "Bridge stopped");
            else if (lease.Transport.IsCompletedSuccessfully && !lease.Transport.Result.LauncherTransportAvailable)
                diagnostic.Fail("vpn");
            else diagnostic.Fail(stage, e);
            var failure = diagnostic.Snapshot().Outcome switch
            {
                "auth" => "BRIDGE_AUTH", "tls" => "BRIDGE_TLS", "idle" => "BRIDGE_IDLE",
                "access-denied" => "BRIDGE_DENIED", "timeout" => "BRIDGE_TIMEOUT",
                _ => stopped ? "BRIDGE_STOP" : "BRIDGE_ERROR"
            };
            if (lastPhase is not null) Record(stopped ? "stopped" : "failed", failure, lastProgress);
            if (stopped && !caller.IsCancellationRequested)
                throw new IOException(I18n.Diagnostic("VPN bridge interrupted. Download stopped without direct connection.", "164f7b233bb9"), e);
            if (e is TimeoutException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
                throw new IOException(diagnostic.Snapshot().Summary, e);
            throw;
        }
        finally
        {
            try
            {
                await stop.CancelAsync();
                client?.Stop();
                await Task.WhenAll(workers);
                client?.Dispose();
            }
            finally
            {
                lock (gate) nzbBridges.Remove(tracking);
                try { Return(key, lease); }
                finally { done.TrySetResult(); }
            }
        }
    }
}
