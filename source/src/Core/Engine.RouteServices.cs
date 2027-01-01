using System.Security.Authentication;

namespace MultiTunnelDL.Core;

public sealed record RouteServiceProbe(string Status, string Detail)
{
    public bool Confirmed => Status == "ok";
}

public sealed record RouteServiceChoice(string Id, string Name);

public sealed record RouteServiceAssessment(string Id, string Name, string Type, DateTimeOffset CheckedAt,
    RouteServiceProbe Https, RouteServiceProbe TcpTracker, RouteServiceProbe Dht, RouteServiceProbe UdpTracker,
    RouteServiceProbe Nntp, string? NewsEndpoint)
{
    public bool Fresh => CheckedAt >= DateTimeOffset.UtcNow.AddMinutes(-30);
}

public sealed partial class Engine
{
    public const string HostDiagnosticRoute = "windows-adapter";
    private readonly Dictionary<string, RouteServiceAssessment> routeServiceResults = new(StringComparer.Ordinal);
    private int routeServiceGeneration;
    private DateTimeOffset nextIdleServiceProbe;
    private Task? idleServiceProbe;

    private void InvalidateRouteServices()
    {
        routeServiceGeneration++;
        routeServiceResults.Clear();
        dhtObservations.Clear();
        nextIdleServiceProbe = default;
    }

    public int IdleServiceProbeMinutes()
    {
        lock (gate) return state.Settings.IdleServiceProbeMinutes;
    }

    public int SetIdleServiceProbeMinutes(int minutes)
    {
        if (minutes != 0 && minutes is < 5 or > 1440)
            throw new FormatException(I18n.Diagnostic("The interval takes 5 to 1440 minutes. 0 turns off the automatic service check.", "4fe7d87a75f9"));
        lock (gate)
        {
            var previous = state.Settings.IdleServiceProbeMinutes;
            state.Settings.IdleServiceProbeMinutes = minutes;
            try { Storage.Save(state); }
            catch { state.Settings.IdleServiceProbeMinutes = previous; throw; }
            nextIdleServiceProbe = default;
            return minutes;
        }
    }

    private void ScheduleIdleServiceProbe()
    {
        var minutes = state.Settings.IdleServiceProbeMinutes;
        var now = DateTimeOffset.UtcNow;
        if (minutes is < 5 or > 1440 || idleServiceProbe?.IsCompleted == false ||
            running.Count > 0 || nextIdleServiceProbe > now) return;
        var id = LauncherEnabled ? launcherReady ? state.Settings.LauncherVpnProfile : null :
            AppTunnelHostReady(ReadHostNetwork()) ? HostDiagnosticRoute : null;
        if (id is null) return;
        nextIdleServiceProbe = now.AddMinutes(minutes);
        idleServiceProbe = Task.Run(async () =>
        {
            try { await CheckRouteServices([id], lifetime.Token); }
            catch (Exception error) when (ProbeError(error) || error is UnauthorizedAccessException) { }
        });
    }

    private TorrentDiscoveryPolicy? torrentPolicyCache;

    private TorrentDiscoveryPolicy CurrentTorrentPolicy() => torrentPolicyCache ??= new(state.Settings.TorrentDht, state.Settings.TorrentUdpTrackers,
        Torrent.ValidateAdditionalTrackers(state.Settings.TorrentExtraTrackers ?? [])
            .Concat(state.TorrentTrackerLibrary.Where(tracker => !UnverifiedTrackerCandidate(tracker) && !SwarmSpecificTracker(tracker))
                .Select(tracker => new Uri(tracker.Address)))
            .Distinct().ToArray(),
        state.TorrentTrackerLibrary.Where(UnverifiedTrackerCandidate).Select(tracker => new Uri(tracker.Address)).ToArray(),
        PeerExchange: state.Settings.TorrentPeerExchange, Utp: state.Settings.TorrentUtp);

    public RouteServiceAssessment[] RouteServiceResults()
    {
        lock (gate) return routeServiceResults.Values.OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    public RouteServiceChoice[] ServiceProbeRoutes()
    {
        lock (gate)
        {
            var adapters = DownloadCandidates().OfType<Profile>().Where(profile => profile.Type != "tor")
                .Select(profile => new RouteServiceChoice(profile.Id, profile.Name));
            if (LauncherEnabled)
            {
                var current = state.Settings.LauncherVpnProfile;
                var name = state.Profiles.Find(profile => profile.Id == current)?.Name ?? "Launcher-VPN";
                adapters = adapters.Prepend(new(current, name));
            }
            return adapters.Prepend(new(HostDiagnosticRoute, ReadHostNetwork()?.InterfaceName ?? "Windows-Adapter"))
                .DistinctBy(item => item.Id).ToArray();
        }
    }

    public async Task<RouteServiceAssessment[]> CheckRouteServices(string[] ids, CancellationToken token,
        string? newsHost = null, int newsPort = 563)
    {
        NewsServer? testNews = null;
        if (!string.IsNullOrWhiteSpace(newsHost))
        {
            var host = newsHost.Trim().TrimEnd('.');
            if (Uri.CheckHostName(host) != UriHostNameType.Dns || !host.Contains('.') || IsOnion(host) || newsPort is < 1 or > 65535)
                throw new FormatException(I18n.Diagnostic("For the NNTP diagnosis, enter a hostname and valid TLS port.", "58d73a9d6ab5"));
            testNews = new(host, newsPort, "", "", "");
        }
        bool verifyLauncher;
        int generation;
        lock (gate)
        {
            verifyLauncher = LauncherEnabled && !launcherReady && ids.Contains(state.Settings.LauncherVpnProfile);
            generation = routeServiceGeneration;
        }
        if (verifyLauncher) await CheckLauncherVpn(token);
        string[] requested;
        lock (gate)
        {
            requested = ids.Length != 0 ? ids.Distinct(StringComparer.Ordinal).ToArray() :
                DownloadCandidates().OfType<Profile>().Where(profile => profile.Type != "tor").Select(profile => profile.Id)
                    .Append(HostDiagnosticRoute).Distinct(StringComparer.Ordinal).ToArray();
        }
        var results = new RouteServiceAssessment[requested.Length];
        await Parallel.ForEachAsync(Enumerable.Range(0, requested.Length),
            new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = token }, async (index, ct) =>
            {
                var measured = await CheckRouteServices(requested[index], testNews, ct);
                results[index] = measured;
                lock (gate)
                    if (generation == routeServiceGeneration &&
                        (testNews is null || NewsEndpoint(testNews) == NewsEndpoint(state.NewsServer)))
                        routeServiceResults[measured.Id] = measured;
            });
        return results;
    }

    private async Task<RouteServiceAssessment> CheckRouteServices(string id, NewsServer? testNews, CancellationToken token)
    {
        Profile? profile;
        NewsServer? news;
        Lease? lease = null;
        Transport? adapterTransport = null;
        string key = "";
        string name;
        string type;
        lock (gate)
        {
            news = testNews ?? state.NewsServer;
            profile = DownloadCandidates().FirstOrDefault(route => route?.Id == id);
            if (LauncherEnabled && launcherReady && state.Settings.LauncherVpnProfile == id)
                profile = LauncherProfile();
            name = profile?.Name ?? state.Profiles.Find(item => item.Id == id)?.Name ?? id;
            type = profile?.Type ?? "unavailable";
            if (id == HostDiagnosticRoute)
            {
                var host = ReadHostNetwork();
                name = host?.InterfaceName ?? "Selected Windows adapter";
                type = "windows";
                if (LauncherEnabled)
                    return Unavailable("An app tunnel is active, and it's profile checking.");
                if (!AppTunnelHostReady(host) || host?.AdapterId is not { Length: > 0 } adapter)
                    return Unavailable("The selected Windows adapter is not released or its program filter is inactive.");
                try { adapterTransport = Transport.OpenWindowsLauncher(expectedAdapter: adapter); }
                catch (Exception error) when (ProbeError(error)) { return Unavailable(Outcome(error)); }
            }
            else
            {
                if (profile is null || profile.Type == "tor")
                    return Unavailable("Route is currently not available to the app as a download connection.");
                var core = CoreFor(profile);
                key = TransportKey(profile, core);
                lease = Borrow(key, profile, core);
            }
        }
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
            deadline.CancelAfter(TimeSpan.FromSeconds(type == Transport.ChainProfileType ? 85 : type == "upstream/psiphon" ? 42 : 18));
            var transport = adapterTransport ?? await lease!.Transport.WaitAsync(deadline.Token);
            var https = ServiceProbe(async ct =>
            {
                using var request = new HttpRequestMessage(HttpMethod.Head, "https://example.com/");
                request.Options.Set(Transport.NoRedirect, true);
                using var response = await transport.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
                return new(response.IsSuccessStatusCode ? "ok" : "failed", $"HTTP {(int)response.StatusCode}");
            }, deadline.Token);
            var torrent = MeasureTorrentServices(transport, deadline.Token);
            var nntp = news is null
                ? Task.FromResult(new RouteServiceProbe("unknown", "No NNTP server set up."))
                : !transport.SupportsPeerTcp
                    ? Task.FromResult(new RouteServiceProbe("unsupported", "The adapter cannot open a TCP tunnel to the news server."))
                    : ServiceProbe(async ct =>
                    {
                        await Usenet.CheckGreeting(transport, news, ct);
                        return new("ok", "TLS and NNTP welcome are available.");
                    }, deadline.Token);
            await Task.WhenAll(https, torrent, nntp);
            var (tcp, dht, udp) = torrent.Result;
            return new(id, name, type, DateTimeOffset.UtcNow, https.Result, tcp, dht, udp, nntp.Result, NewsEndpoint(news));
        }
        catch (Exception error) when (!token.IsCancellationRequested && !lifetime.IsCancellationRequested &&
            (ProbeError(error) || error is AuthenticationException))
        { return Unavailable(Outcome(error)); }
        finally
        {
            adapterTransport?.Dispose();
            if (lease is not null) Return(key, lease, immediate: true);
        }

        RouteServiceAssessment Unavailable(string reason)
        {
            var unavailable = new RouteServiceProbe("unknown", reason);
            return new(id, name, type, DateTimeOffset.UtcNow, unavailable, unavailable, unavailable, unavailable, unavailable, NewsEndpoint(news));
        }
    }

    private static string? NewsEndpoint(NewsServer? news) => news is null ? null : $"{news.Host}:{news.Port}";

    private RouteServiceProbe? DownloadServiceStatus(DownloadItem job, Profile? profile)
    {
        if (job.Kind == "torrent") return DiscoveryStatus(job, profile);
        if (job.Kind == I2pTorrentKind)
            return IsI2pTorrentRoute(profile) ? new("unknown", "The local SAM router is used for I2P download.")
                : new("unsupported", "For this torrent, the local SAM connection is required.");
        if (job.Kind == "ares")
            return IsAresVpn(profile) ? new("unknown", "Ares sources are requested when downloading via the protected route.")
                : new("unsupported", "Ares requires a protected legacy route.");
        if (job.Kind == "fasttrack")
            return IsFastTrackVpn(profile) ? new("unknown", "FastTrack uses this protected VPN route for search and download.")
                : new("unsupported", "FastTrack requires a protected VPN route.");
        if (job.Kind == "gnutella")
        {
            if (profile is null || !IsGnutellaVpn(profile))
                return new("unsupported", GnutellaVpnWaiting);
            if (Gnutella.Parse(job.Url).PushId is null)
                return new("unknown", "The Gnutella peer is requested when downloading via the selected VPN route.");
            if (!GnutellaPushUsable(profile.Id))
                return new("unsupported", "For the hit, select a suitable push reception path under Settings › Gnutella.");
            return new("unknown", "Push is waiting for downloading GIV and the subsequent SHA-1 exam.");
        }
        if (job.Kind != "usenet") return null;
        var report = CurrentRouteServices(profile);
        return report is not null && report.NewsEndpoint is not null && report.NewsEndpoint == NewsEndpoint(state.NewsServer)
            ? report.Nntp : new("unknown", "NNTP has not yet been checked on this route.");
    }

    private RouteServiceAssessment? CurrentRouteServices(Profile? profile)
    {
        var id = profile?.Id ?? (LauncherEnabled ? state.Settings.LauncherVpnProfile : HostDiagnosticRoute);
        return routeServiceResults.GetValueOrDefault(id) is { Fresh: true } report ? report : null;
    }

    private TorrentDiscoveryRoute TorrentDiscoveryMethods(DownloadItem job)
    {
        var required = job.TorrentDiscovery ?? (job.TorrentData is null ? Torrent.Discovery(job.Url) : job.TorrentNeedsUdp
            ? TorrentDiscoveryRoute.UdpTracker | TorrentDiscoveryRoute.Dht
            : TorrentDiscoveryRoute.HttpTracker | TorrentDiscoveryRoute.UdpTracker | TorrentDiscoveryRoute.Dht);
        if (job.TrackerOverride is { } overrides && required != TorrentDiscoveryRoute.Empty)
        {
            required &= ~(TorrentDiscoveryRoute.HttpTracker | TorrentDiscoveryRoute.UdpTracker);
            required |= Torrent.TrackerMethods(overrides.Select(address => new Uri(address)).ToArray());
        }
        else if (job.TorrentData is not null && job.TorrentDiscovery is { } metadata && (metadata & TorrentDiscoveryRoute.Dht) != 0)
        {
            required |= CurrentTorrentPolicy().Restrict(job.TorrentPeerSources).AdditionalMethods;
        }
        if (!state.Settings.TorrentDht || job.TorrentPeerSources?.Dht == false) required &= ~TorrentDiscoveryRoute.Dht;
        if (job.TorrentPeerSources?.Trackers == false) required &= ~(TorrentDiscoveryRoute.HttpTracker | TorrentDiscoveryRoute.UdpTracker);
        if (!state.Settings.TorrentUdpTrackers) required &= ~TorrentDiscoveryRoute.UdpTracker;
        return required;
    }

    private RouteServiceProbe DiscoveryStatus(DownloadItem job, Profile? profile)
    {
        var required = TorrentDiscoveryMethods(job);
        if (required == TorrentDiscoveryRoute.Empty) return new("ok", "No peer search is required.");
        if (required == TorrentDiscoveryRoute.None)
            return new("unsupported", "This torrent does not have an available search path under the selected settings.");
        var result = CurrentRouteServices(profile);
        if (result is not null)
        {
            var suitable = new List<RouteServiceProbe>(3);
            if ((required & TorrentDiscoveryRoute.HttpTracker) != 0) suitable.Add(result.TcpTracker);
            if ((required & TorrentDiscoveryRoute.Dht) != 0) suitable.Add(result.Dht);
            if ((required & TorrentDiscoveryRoute.UdpTracker) != 0) suitable.Add(result.UdpTracker);
            if ((required & TorrentDiscoveryRoute.WebSeed) != 0) suitable.Add(result.Https);
            if ((required & TorrentDiscoveryRoute.MetadataSource) != 0 && result.Https.Confirmed)
                suitable.AddRange([result.TcpTracker, result.Dht, result.UdpTracker]);
            if (suitable.Any(check => check.Confirmed)) return new("ok", TorrentServiceSummary(result.TcpTracker, result.Dht, result.UdpTracker));
            if (suitable.Count > 0 && suitable.All(check => check.Status == "unsupported"))
                return new("unsupported", "This adapter does not provide a suitable tracker or DHT path.");
            if (suitable.Any(check => check.Status == "failed"))
                return new("failed", TorrentServiceSummary(result.TcpTracker, result.Dht, result.UdpTracker));
        }
        if (profile?.TorrentVerifiedAt is { } measured && measured >= DateTimeOffset.UtcNow.AddDays(-1) &&
            (required & (TorrentDiscoveryRoute.Dht | TorrentDiscoveryRoute.UdpTracker)) != 0)
            return new("ok", "DHT and UDP trackers have been confirmed on this profile.");
        return new("unknown", "Search path not yet confirmed. The service checker does not use a torrent ID.");
    }

    private static string TorrentServiceSummary(RouteServiceProbe tcp, RouteServiceProbe dht, RouteServiceProbe udp) =>
        $"TCP-Tracker: {Status(tcp)} · DHT: {Status(dht)} · UDP-Tracker: {Status(udp)}";

    private static string Status(RouteServiceProbe result) => result.Status switch
    {
        "ok" => "erreichbar",
        "failed" => "No confirmation",
        "unsupported" => "Not supported",
        _ => "offen"
    };

    private static async Task<(RouteServiceProbe Tcp, RouteServiceProbe Dht, RouteServiceProbe Udp)> MeasureTorrentServices(
        Transport transport, CancellationToken token)
    {
        var unsupported = new RouteServiceProbe("unsupported", "This adapter does not provide a protected UDP path.");
        if (!transport.SupportsPeerTcp)
        {
            var noTcp = new RouteServiceProbe("unsupported", "This adapter does not provide a direct TCP connection to torrent peers.");
            return (noTcp, unsupported, unsupported);
        }
        var tracker = ServiceProbe(async ct =>
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "http://tracker.opentrackr.org:1337/announce");
            request.Options.Set(Transport.NoRedirect, true);
            using var response = await transport.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            return new((int)response.StatusCode is 200 or 400 ? "ok" : "failed", $"HTTP {(int)response.StatusCode}");
        }, token);
        if (!transport.SupportsTrackerUdp) return (await tracker, unsupported, unsupported);
        var dht = ServiceProbe(async ct =>
        {
            using var channel = await transport.OpenTrackerDatagrams("dht.transmissionbt.com", 6881, ct);
            return await Torrent.PingDht(channel, ct) ? new("ok", "DHT node answered the ping.") : new("failed", "Invalid DHT response.");
        }, token);
        var udp = ServiceProbe(async ct =>
        {
            using var channel = await transport.OpenTrackerDatagrams("tracker.opentrackr.org", 1337, ct);
            await Torrent.ConnectUdpTracker(channel, ct);
            return new("ok", "UDP-Tracker confirmed the connection setup.");
        }, token);
        await Task.WhenAll(tracker, dht, udp);
        return (tracker.Result, dht.Result, udp.Result);
    }

    private static async Task<RouteServiceProbe> ServiceProbe(Func<CancellationToken, Task<RouteServiceProbe>> probe, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        try { return await probe(timeout.Token); }
        catch (Exception error) when (!token.IsCancellationRequested && (ProbeError(error) || error is AuthenticationException))
        { return new("failed", Outcome(error)); }
    }
}
