using System.Net;
using System.Net.Sockets;
using System.Diagnostics;

namespace MultiTunnelDL.Core;

public sealed record GnutellaSettings(bool Enabled, string[] Peers, GnutellaPushOptions? Push = null,
    GnutellaMojitoOptions? Mojito = null, bool UseHostVpn = false, GnutellaOobOptions? Oob = null);
public sealed record GnutellaStatus(bool Enabled, string? RouteId, string? Route, bool RouteReady,
    string RouteStatus, string PushStatus, string MojitoStatus, string RouteMode, string RouteCode,
    string PushCode, string MojitoCode, GnutellaOobStatus? Oob = null);
public sealed record GnutellaPeerCheck(string Endpoint, string Route, bool Accepted, bool? Ultrapeer, double Milliseconds, string Status);
public sealed record GnutellaSearchReceipt(string RouteId, string Route, string[] Ultrapeers, bool UdpObserved, DateTimeOffset At);
public sealed record GnutellaCandidate(string Identity, string Mode, bool Selected, bool TigerRootPresent)
{
    public GnutellaSearchReceipt? Discovery { get; init; }
}
public sealed record GnutellaPeerAttempt(string Endpoint, string RouteId, string RouteName, long? Offset, long BytesWritten,
    bool FileHashVerified, string Status, DateTimeOffset CheckedAt, GnutellaPushEvent[]? Push = null, string? FoundVia = null,
    bool Active = false, GnutellaThexStatus? Thex = null)
{
    public string? RunId { get; init; }
    public string? OutcomeCode { get; init; }
    public int? HttpStatus { get; init; }
    public bool UsedCachedThex { get; init; }
    public long VerifiedPrefixSkippedBytes { get; init; }
}

public sealed record GnutellaTransferReceipt(string RunId, GnutellaPeerAttempt[] Peers, GnutellaMojitoReceipt[] Mojito);

public sealed partial class Engine
{
    private const string GnutellaSearchId = "network:gnutella";
    private readonly HashSet<CancellationTokenSource> gnutellaRequests = [];

    public GnutellaTransferReceipt GnutellaRunReceipt(string taskId, string runId)
    {
        lock (gate) return FindGnutellaRun(state, taskId, runId, running.GetValueOrDefault(taskId));
    }

    internal static GnutellaTransferReceipt SavedGnutellaRunReceipt(string taskId, string runId) =>
        FindGnutellaRun(Storage.Read(), taskId, runId, null);

    private static GnutellaTransferReceipt FindGnutellaRun(State saved, string taskId, string runId, Transfer? active)
    {
        if (!Guid.TryParseExact(runId, "N", out var key)) throw new FormatException(I18n.Diagnostic("Enter the Gnutella transfer identifier.", "979ad4553369"));
        var job = saved.Jobs.Find(item => item.Id == taskId && item.Kind == "gnutella")
            ?? throw new FileNotFoundException(I18n.Diagnostic("The Gnutella order was not found.", "f45e44d56f8d"));
        string id = key.ToString("N");
        var peers = (GnutellaAttemptDetails(job, active) ?? []).Where(attempt => attempt.RunId == id).ToArray();
        var mojito = (job.GnutellaMojitoLookups ?? []).Where(receipt => receipt.RunId == id)
            .Select(receipt => receipt with { Requests = [.. receipt.Requests] }).ToArray();
        if (peers.Length == 0 && mojito.Length == 0)
            throw new FileNotFoundException(I18n.Diagnostic("No source documents are stored for this Gnutella transfer.", "198a90597efe"));
        return new(id, peers, mojito);
    }

    public GnutellaSettings GetGnutellaSettings()
    {
        lock (gate) return DescribeGnutellaSettings(state.Settings);
    }

    public static GnutellaSettings GetSavedGnutellaSettings() => DescribeGnutellaSettings(Storage.Read().Settings);

    private static GnutellaSettings DescribeGnutellaSettings(Settings settings) =>
        new(settings.GnutellaEnabled, GnutellaEndpoints(settings.GnutellaPeers).Select(peer => peer.ToString()).ToArray(),
            settings.GnutellaPush, settings.GnutellaMojito is { } mojito ? mojito with { Nodes = [.. mojito.Nodes ?? []] } : null,
            settings.GnutellaUseHostVpn, settings.GnutellaOob);

    public GnutellaStatus GetGnutellaStatus()
    {
        lock (gate)
        {
            var settings = state.Settings;
            bool host = GnutellaUsesHostVpn;
            string? id = GnutellaRouteId.Length == 0 ? null : GnutellaRouteId;
            string? name = host ? hostNetwork?.InterfaceName ?? windowsLauncher.Name :
                state.Profiles.Find(profile => profile.Id == id)?.Name;
            bool ready = host ? GnutellaHostReady(hostNetwork) : GnutellaVpnCandidate() is not null;
            Transport? cached = !host && ready && transports.TryGetValue($"launcher:{launcherGeneration}|{id}", out var lease) &&
                lease.Transport.IsCompletedSuccessfully ? lease.Transport.Result : null;
            ready = ready && cached?.LauncherTransportAvailable != false;
            var status = DescribeGnutellaStatus(settings, id, name, ready, ready && GnutellaPushUsable(id!),
                ready && GnutellaPushDiscoveryConfigured(cached), cached, id is not null && gnutellaBindRejectedRoute == id);
            return status.Oob is { Code: "pending" } && lastGnutellaOob is { } last ? status with { Oob = last } : status;
        }
    }

    public static GnutellaStatus GetSavedGnutellaStatus()
    {
        var saved = Storage.Read();
        string? id = SelectedGnutellaRoute(saved.Settings);
        if (id.Length == 0) id = null;
        string? name = id == LauncherWindowsVpn ? "Windows-VPN (Host)" : saved.Profiles.Find(profile => profile.Id == id)?.Name;
        var status = DescribeGnutellaStatus(saved.Settings, id, name, ready: false, pushUsable: false,
            discoveryConfigured: false, cached: null, bindRejected: false);
        return id is null ? status : status with
        {
            RouteCode = "saved-only",
            RouteStatus = "Saved VPN route. No running app instance for connection status."
        };
    }

    private static GnutellaStatus DescribeGnutellaStatus(Settings settings, string? id, string? name,
        bool ready, bool pushUsable, bool discoveryConfigured, Transport? cached, bool bindRejected)
    {
        bool host = id == LauncherWindowsVpn;
        var (routeCode, routeStatus) = ready ? ("ready", "Protected route ready according to app") :
            id is null ? ("missing-route", "Select Launcher VPN") : ("waiting-route", GnutellaVpnWaitingMessage(host));
        var (pushCode, pushStatus) = settings.GnutellaPush switch
        {
            not { Enabled: true } => ("disabled", "Push deactivated"),
            _ when !settings.GnutellaEnabled => ("gnutella-disabled", "Push waiting for Gnutella"),
            _ when !ready => ("waiting-route", "Push waiting for the VPN reception path"),
            _ when !pushUsable => ("ingress-required", "The selected push reception path does not currently fit the VPN route"),
            _ when !discoveryConfigured => ("missing-discovery", "Push needs saved Ultrapeers or Mojito for downloads"),
            { UseSocksBind: true } when bindRejected => ("bind-rejected", "The app VPN endpoint does not support SOCKS5 BIND"),
            { UseSocksBind: true } when cached?.SupportsManagedPeerBind == false =>
                ("bind-unavailable", "The VPN endpoint does not offer a local SOCKS5 service"),
            { UseSocksBind: true } => ("bind-on-demand", "BIND reservation is made at the push order"),
            _ => ("port-forward-on-demand", "The forwarded TCP connection is confirmed at the push job")
        };
        var (mojitoCode, mojitoStatus) = settings.GnutellaMojito switch
        {
            not { Enabled: true } => ("disabled", "Mojito deactivated"),
            _ when !settings.GnutellaEnabled => ("gnutella-disabled", "Mojito is waiting for Gnutella"),
            not { Nodes.Length: > 0 } => ("missing-bootstrap", "Mojito needs a starting node"),
            _ when !ready => ("waiting-route", "Mojito is waiting for a protected VPN route"),
            _ when !host && cached is null => ("pending-transport", "The UDP path is checked when the route is opened"),
            _ when !host && cached?.SupportsProtectedPeerUdp != true => ("udp-unavailable", "The app VPN route does not offer a protected UDP"),
            _ => ("udp-available", "Protected UDP path available for Mojito")
        };
        return new(settings.GnutellaEnabled, id, name, ready, routeStatus, pushStatus, mojitoStatus,
            host ? "windows-vpn" : "app-vpn", routeCode, pushCode, mojitoCode, DescribeGnutellaOob(settings, ready));
    }

    public GnutellaSettings SetGnutellaSettings(bool enabled, string[] peers, GnutellaPushOptions? push = null,
        GnutellaMojitoOptions? mojito = null, bool? useHostVpn = null, GnutellaOobOptions? oob = null)
    {
        if (peers.Length > 4 || peers.Any(peer => string.IsNullOrWhiteSpace(peer) || peer.Any(char.IsControl)))
            throw new FormatException(I18n.Diagnostic("Specify up to four Gnutella Ultrapeers as a public IPv4 address with port.", "09f8e4affcb9"));
        var addresses = GnutellaEndpoints(string.Join('\n', peers));
        lock (gate)
        {
            var settings = state.Settings;
            var previous = (settings.GnutellaEnabled, settings.GnutellaPeers, settings.GnutellaPush, settings.GnutellaMojito,
                settings.GnutellaUseHostVpn, settings.GnutellaOob);
            if (push is not null) ValidateGnutellaPushSettings(push);
            if (oob is not null) ValidateGnutellaOobSettings(oob);
            var normalizedMojito = mojito is null ? settings.GnutellaMojito : NormalizeMojitoOptions(mojito, settings.GnutellaMojito);
            settings.GnutellaEnabled = enabled;
            settings.GnutellaPeers = string.Join('\n', addresses.Select(peer => peer.ToString()));
            settings.GnutellaPush = push ?? settings.GnutellaPush;
            settings.GnutellaMojito = normalizedMojito;
            settings.GnutellaUseHostVpn = useHostVpn ?? settings.GnutellaUseHostVpn;
            settings.GnutellaOob = oob ?? settings.GnutellaOob;
            try { Storage.Save(state); }
            catch
            {
                (settings.GnutellaEnabled, settings.GnutellaPeers, settings.GnutellaPush, settings.GnutellaMojito,
                    settings.GnutellaUseHostVpn, settings.GnutellaOob) = previous;
                throw;
            }
            if (!enabled || settings.GnutellaPush != previous.GnutellaPush || settings.GnutellaMojito != previous.GnutellaMojito ||
                settings.GnutellaPeers != previous.GnutellaPeers || settings.GnutellaUseHostVpn != previous.GnutellaUseHostVpn ||
                settings.GnutellaOob != previous.GnutellaOob)
                InterruptGnutellaWork();
            return GetGnutellaSettings();
        }
    }

    private void InterruptGnutellaWork()
    {
        _ = StopGnutellaSharing();
        lastGnutellaOob = null;
        gnutellaBindRejectedRoute = null;
        gnutellaRecentProxies.Clear();
        foreach (var request in gnutellaRequests.ToArray()) request.Cancel();
        foreach (var job in state.Jobs.Where(job => job.Kind == "gnutella"))
        {
            if (!running.TryGetValue(job.Id, out var transfer) || transfer.Cancellation.IsCancellationRequested) continue;
            transfer.Reassign = true;
            transfer.Cancellation.Cancel();
        }
    }

    private static IPEndPoint[] GnutellaEndpoints(string? value)
    {
        var endpoints = Ed2kDiscovery.Endpoints(value, "Gnutella-Ultrapeers");
        if (endpoints.Length > 4 || endpoints.Any(peer => peer.Port == 53))
            throw new FormatException(I18n.Diagnostic("Specify up to four Gnutella Ultrapeers with one Gnutella port.", "9a983051f5ad"));
        return endpoints;
    }

    private static string SelectedGnutellaRoute(Settings settings) => settings.GnutellaUseHostVpn
        ? LauncherWindowsVpn : settings.LauncherVpnProfile;

    private string GnutellaRouteId => SelectedGnutellaRoute(state.Settings);

    private bool GnutellaUsesHostVpn => GnutellaRouteId == LauncherWindowsVpn;

    private string GnutellaVpnWaiting => GnutellaVpnWaitingMessage(GnutellaUsesHostVpn);

    private static string GnutellaVpnWaitingMessage(bool host) => host
        ? "Gnutella is waiting for an active Windows VPN adapter with IPv4 route and MultiTunnelDL program filters."
        : "Gnutella is waiting for the protected launcher VPN.";

    internal static bool GnutellaHostReady(HostVpnView? host) => AppTunnelHostReady(host) &&
        host!.Adapters.Any(adapter => adapter.Id == host.AdapterId && adapter.Up && adapter.VpnHint is not null &&
            adapter.Name.Equals(host.DefaultIpv4, StringComparison.OrdinalIgnoreCase));

    private Profile? GnutellaVpnCandidate()
    {
        if (!GnutellaUsesHostVpn) return Ed2kVpnCandidate(useHostVpn: false);
        return GnutellaHostReady(ReadHostNetwork()) ? windowsLauncher : null;
    }

    private bool IsGnutellaVpn(Profile? profile) => state.Settings.GnutellaEnabled &&
        profile is not null && GnutellaVpnCandidate()?.Id == profile.Id;

    private Task<SearchResults> SearchGnutella(string query, CancellationToken token) =>
        UseGnutellaRoute((route, peers, choice, ct) => SearchGnutellaWithOob(route, peers, choice, query, ct), token);

    private sealed record GnutellaPeerSearch(IPEndPoint Peer, Gnutella.FileLink[] Files, string? Error);

    private SearchResults AssembleGnutellaSearch(Transport route, RouteServiceChoice choice, GnutellaPeerSearch[] peers,
        Gnutella.FileLink[] udpFiles, CancellationToken token, GnutellaOobStatus oob)
    {
        bool includePush;
        lock (gate)
        {
            token.ThrowIfCancellationRequested();
            includePush = GnutellaPushUsable(GnutellaRouteId) && gnutellaBindRejectedRoute != GnutellaRouteId &&
                (state.Settings.GnutellaPush?.UseSocksBind != true || route.SupportsManagedPeerBind);
            if (includePush) RememberGnutellaPushProxies(udpFiles.Concat(peers.SelectMany(result => result.Files)));
        }
        var candidates = udpFiles.Select(file => (File: file, Ultrapeer: (string?)null))
            .Concat(peers.SelectMany(peer => peer.Files.Select(file => (File: file, Ultrapeer: (string?)peer.Peer.ToString()))));
        var hits = BuildGnutellaHits(candidates, choice, includePush, DateTimeOffset.UtcNow);
        if (oob.ForwardingConfirmed)
            oob = oob with { UsableUdpResults = hits.Count(hit => hit.GnutellaDiscovery?.UdpObserved == true) };
        return new(hits, peers.Where(result => result.Error is not null).Select(result => result.Error!).ToArray())
        {
            Connection = new(oob.ForwardingConfirmed && oob.QuerySent ? "protected-peer-tcp-udp" : "protected-peer-tcp", choice.Id,
                string.Join(", ", peers.Select(peer => peer.Peer))) { GnutellaOob = oob }
        };
    }

    internal static SearchHit[] BuildGnutellaHits(IEnumerable<(Gnutella.FileLink File, string? Ultrapeer)> candidates,
        RouteServiceChoice route, bool includePush, DateTimeOffset at) => candidates.Where(hit => includePush || hit.File.PushId is null)
        .GroupBy(hit => (hit.File.Key, hit.File.Identity)).Select(matches =>
        {
            var file = matches.OrderByDescending(hit => hit.File.TigerRoot is not null).First().File;
            var compatible = matches.Where(hit => Gnutella.SameContent(file, hit.File)).ToArray();
            bool udp = compatible.Any(hit => hit.Ultrapeer is null);
            string source = Gnutella.Source;
            if (udp) source += " · UDP";
            if (file.PushId is not null) source += " · Push";
            var ultrapeers = compatible.Select(hit => hit.Ultrapeer).OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
            return new SearchHit(file.Name, source, "gnutella", file.Link, file.Size, InfoHash: file.Digest)
            { GnutellaDiscovery = new(route.Id, route.Name, ultrapeers, udp, at) };
        }).ToArray();

    private static string GnutellaDiscoveryLabel(GnutellaSearchReceipt discovery) => discovery.UdpObserved
        ? discovery.Ultrapeers.Length == 0 ? "UDP-Suchtreffer" : "UDP and TCP search hits" : "TCP-Suchtreffer";

    private static GnutellaSearchReceipt? CopyGnutellaDiscovery(GnutellaSearchReceipt? discovery) =>
        discovery is null ? null : discovery with { Ultrapeers = [.. discovery.Ultrapeers] };

    public Task<GnutellaPeerCheck[]> CheckGnutella(CancellationToken token) =>
        UseGnutellaRoute((route, peers, choice, ct) => Task.WhenAll(peers.Select(async peer =>
        {
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(12));
            try
            {
                await using var stream = await route.OpenPeer(peer, deadline.Token);
                bool? role = await Gnutella.ConnectLeaf(stream, deadline.Token);
                return Result(true, role, "Gnutella-0.6 compound confirmed");
            }
            catch (Exception error) when (!ct.IsCancellationRequested &&
                error is IOException or InvalidDataException or SocketException or OperationCanceledException)
            {
                return Result(false, null, error is IOException io && io.Message.StartsWith("The Gnutella-Peer", StringComparison.Ordinal)
                    ? error.Message : Outcome(error));
            }

            GnutellaPeerCheck Result(bool accepted, bool? role, string status) => new(peer.ToString(), choice.Name, accepted, role,
                System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds, status);
        })), token);

    private async Task<T> UseGnutellaRoute<T>(Func<Transport, IPEndPoint[], RouteServiceChoice, CancellationToken, Task<T>> action,
        CancellationToken token, bool requireUltrapeers = true)
    {
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
        operation.CancelAfter(TimeSpan.FromSeconds(45));
        Lease? lease = null;
        string? key = null;
        try
        {
            bool useHostVpn;
            lock (gate)
            {
                if (!state.Settings.GnutellaEnabled) throw new IOException(I18n.Diagnostic("Gnutella under Settings › Activate Gnutella.", "e2918ea2c8b8"));
                if (requireUltrapeers && string.IsNullOrWhiteSpace(state.Settings.GnutellaPeers))
                    throw new IOException(I18n.Diagnostic("Under Settings › Enter Gnutella an Ultrapeer.", "e231a46382fd"));
                useHostVpn = GnutellaUsesHostVpn;
                gnutellaRequests.Add(operation);
            }
            if (!useHostVpn) await AwaitLauncherReadiness(operation.Token);

            IPEndPoint[] peers;
            RouteServiceChoice choice;
            lock (gate)
            {
                operation.Token.ThrowIfCancellationRequested();
                var profile = GnutellaVpnCandidate() ?? throw new IOException(GnutellaVpnWaiting);
                operation.Token.ThrowIfCancellationRequested();
                var core = CoreFor(profile);
                key = TransportKey(profile, core);
                lease = Borrow(key, profile, core);
                peers = GnutellaEndpoints(state.Settings.GnutellaPeers);
                choice = new(profile.Id, useHostVpn ? hostNetwork?.InterfaceName ?? profile.Name : profile.Name);
            }
            using var filter = UseDomainFilter(DomainFilterUse.Torrent);
            var route = await lease.Transport.WaitAsync(operation.Token);
            operation.Token.ThrowIfCancellationRequested();
            var result = await action(route, peers, choice, operation.Token);
            operation.Token.ThrowIfCancellationRequested();
            return result;
        }
        finally
        {
            lock (gate) gnutellaRequests.Remove(operation);
            if (key is not null && lease is not null) Return(key, lease);
        }
    }

    private static Task<GnutellaPeerSearch[]> SearchGnutellaPeers(Transport route, IPEndPoint[] peers,
        Func<Stream, CancellationToken, Task<Gnutella.FileLink[]>> search, CancellationToken token)
    {
        return Task.WhenAll(peers.Select(SearchPeer));

        async Task<GnutellaPeerSearch> SearchPeer(IPEndPoint peer)
        {
            try
            {
                using var connection = CancellationTokenSource.CreateLinkedTokenSource(token);
                connection.CancelAfter(TimeSpan.FromSeconds(12));
                await using var stream = await route.OpenPeer(peer, connection.Token);
                return new(peer, await search(stream, token), null);
            }
            catch (Exception error) when (!token.IsCancellationRequested && error is IOException or SocketException or
                FormatException or InvalidDataException or OperationCanceledException)
            {
                return new(peer, [], $"{peer} · {Outcome(error)}");
            }
        }
    }

    private static GnutellaCandidate[]? DescribeGnutellaCandidates(DownloadItem job)
    {
        if (job.Kind != "gnutella") return null;
        var primary = Gnutella.Parse(job.Url);
        return [Describe(primary, true), .. Gnutella.FileAlternates(primary, job.GnutellaAlternates ?? [], requireMatch: false)
            .Select(file => Describe(file, false))];

        GnutellaCandidate Describe(Gnutella.FileLink file, bool selected) => new(file.Identity,
            file.PushId is null ? "direct" : "push", selected, file.TigerRoot is not null)
            { Discovery = CopyGnutellaDiscovery(job.GnutellaDiscoveries?.GetValueOrDefault(file.Link)) };
    }

    private async Task<string> DownloadGnutella(Transport route, DownloadItem job, Transfer transfer, string staging,
        Action<long, long?> progress, CancellationToken token)
    {
        var file = Gnutella.Parse(job.Url);
        var thexCache = new GnutellaThexCache(file.TigerRoot, file.Size);
        int pushCandidates = 0;
        string routeName;
        lock (gate) routeName = transfer.ProfileId == LauncherWindowsVpn
            ? hostNetwork?.InterfaceName ?? windowsLauncher.Name : TorrentRouteName(transfer.ProfileId);
        var tried = new HashSet<string>(StringComparer.Ordinal) { file.Identity };
        Exception? failure = await TryCandidate(file);
        if (failure is not null)
        {
            var saved = Gnutella.FileAlternates(file, job.GnutellaAlternates ?? [], requireMatch: false);
            await TryAlternates(saved, "Suchtreffer");
        }
        if (failure is not null && AllowsNetworkAction("gnutella","sources"))
        {
            IPEndPoint[] peers;
            lock (gate) peers = GnutellaEndpoints(state.Settings.GnutellaPeers);
            var attempts = await SearchGnutellaPeers(route, peers, (stream, ct) => Gnutella.SearchByHash(stream, file, ct), token);
            var discovered = attempts.SelectMany(result => result.Files).Where(candidate => !tried.Contains(candidate.Identity))
                .DistinctBy(candidate => candidate.Identity).OrderBy(candidate => candidate.PushId is not null).Take(6);
            await TryAlternates(discovered, "SHA-1 search");
        }
        if (failure is not null && AllowsNetworkAction("gnutella","sources") && MojitoDownloadNodes(route, transfer.ProfileId) is { Length: > 0 } nodes)
        {
            var sources = await FindMojitoFileSources(route, nodes, file, CanUsePush(), routeName, RecordMojito, token);
            await TryAlternates(sources, "Mojito ALOC");
        }
        if (failure is not null) throw failure;
        lock (gate) job.Checksum = new("SHA1", file.Digest.ToUpperInvariant(), true, DateTimeOffset.UtcNow);
        return SanitizeFileName(file.Name);

        bool CanUsePush()
        {
            lock (gate) return GnutellaPushUsable(transfer.ProfileId) && gnutellaBindRejectedRoute != transfer.ProfileId &&
                (state.Settings.GnutellaPush?.UseSocksBind != true || route.SupportsManagedPeerBind);
        }

        async Task TryAlternates(IEnumerable<Gnutella.FileLink> alternatives, string provenance)
        {
            foreach (var candidate in alternatives)
            {
                token.ThrowIfCancellationRequested();
                if (!Gnutella.SameContent(file, candidate) ||
                    candidate.PushId is not null && (pushCandidates >= 3 || !CanUsePush()) || !tried.Add(candidate.Identity)) continue;
                failure = await TryCandidate(candidate, provenance);
                if (failure is null) return;
            }
        }

        void RecordMojito(GnutellaMojitoReceipt receipt)
        {
            lock (gate) job.GnutellaMojitoLookups = [.. (job.GnutellaMojitoLookups ?? []).TakeLast(3), receipt with { RunId = transfer.TransportRunId }];
        }

        async Task<Exception?> TryCandidate(Gnutella.FileLink source, string? foundVia = null)
        {
            if (source.PushId is not null) pushCandidates++;
            if (job.GnutellaDiscoveries?.GetValueOrDefault(source.Link) is { } discovery) foundVia = GnutellaDiscoveryLabel(discovery);
            if (file.TigerRoot is string root) source = source with { TigerRoot = root };
            var error = await TryPeer(source, foundVia);
            return error is GnutellaDownload.PeerTransferException { CanRetryFromStart: true } ? await TryPeer(source, foundVia) : error;
        }

        async Task<Exception?> TryPeer(Gnutella.FileLink source, string? foundVia)
        {
            long? start = null;
            long bytes = 0;
            long skippedBytes = 0;
            bool fileVerified = false;
            string outcome = "Interrupted";
            string outcomeCode = "interrupted";
            int? httpStatus = null;
            List<GnutellaPushEvent> push = [];
            GnutellaThexStatus? thex = null;
            bool reusedTree = false;
            long sample = Stopwatch.GetTimestamp();
            try
            {
                Publish(source.PushId is null ? "Connects to the Gnutella-Peer" : "Prepares the Gnutella return channel");
                if (source.PushId is null)
                    await GnutellaDownload.Save(route.Client, source, staging, progress, transfer.Pacer, token, Payload,
                        reportThex: RecordThex, thexCache: thexCache, skipVerifiedPrefix: SkipPrefix, donor: ResolveDonor(job));
                else
                    await SaveGnutellaPush(route, transfer, source, staging, progress, RecordPush, Payload, routeName,
                        RecordMojito, RecordThex, thexCache, SkipPrefix, token, ResolveDonor(job));
                fileVerified = true;
                outcomeCode = "verified";
                outcome = source.Size == 0 || bytes > 0 ? "File fully checked" : "Local partial file fully checked";
                return null;

                void SkipPrefix(int count) => skippedBytes += count;

                void Payload(long offset, int length)
                {
                    start ??= offset;
                    bytes += length;
                    if (Stopwatch.GetElapsedTime(sample) >= TimeSpan.FromMilliseconds(500))
                    {
                        sample = Stopwatch.GetTimestamp();
                        Publish("Gnutella payload data is written");
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                outcome = "Canceled";
                outcomeCode = "cancelled";
                throw;
            }
            catch (Exception error) when (!token.IsCancellationRequested &&
                error is GnutellaDownload.PeerTransferException or HttpRequestException or SocketException or OperationCanceledException)
            {
                outcome = error is GnutellaDownload.PeerTransferException ? error.Message : Outcome(error);
                outcomeCode = error switch
                {
                    GnutellaDownload.PeerTransferException peer => peer.Code,
                    OperationCanceledException => "timeout", _ => "connection-failed"
                };
                httpStatus = (error as GnutellaDownload.PeerTransferException)?.HttpStatus;
                return error;
            }
            finally
            {
                lock (gate)
                {
                    var earlier = (job.GnutellaPeers ?? []).TakeLast(15);
                    job.GnutellaPeers = [.. earlier, Snapshot(false, outcome)];
                    transfer.ActiveGnutellaPeer = null;
                }
            }

            void RecordPush(GnutellaPushEvent step)
            {
                if (push.Count == 32) push.RemoveAt(0);
                push.Add(step);
                Publish(step.Status);
            }

            void RecordThex(GnutellaThexStatus evidence)
            {
                thex = evidence;
                reusedTree |= evidence.Phase == "tree-reused";
                Publish(evidence.Detail);
            }

            void Publish(string status)
            {
                lock (gate) transfer.ActiveGnutellaPeer = Snapshot(true, status);
            }

            GnutellaPeerAttempt Snapshot(bool active, string status) =>
                new(source.Identity, transfer.ProfileId, routeName, start, bytes, fileVerified, status, DateTimeOffset.UtcNow,
                    push.Count > 0 ? [.. push] : null, foundVia, active, thex)
                    { RunId = transfer.TransportRunId, OutcomeCode = active ? null : outcomeCode, HttpStatus = httpStatus,
                        UsedCachedThex = reusedTree, VerifiedPrefixSkippedBytes = skippedBytes };
        }
    }
}
