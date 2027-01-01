namespace MultiTunnelDL.Core;

public sealed record TorrentDhtView(string? RouteId, string? Route, int? Nodes, string Status, string Detail);

public sealed partial class Engine
{
    private sealed class DhtObservations(Profile profile, string key)
    {
        public Profile Profile { get; } = profile;
        public string Key { get; } = key;
        public Dictionary<string, (Torrent.DhtNode Node, DateTimeOffset Seen)> Nodes { get; } = [];
        public DateTimeOffset Updated { get; set; }
    }

    private readonly Dictionary<string, DhtObservations> dhtObservations = [];
    private static readonly TimeSpan DhtFreshness = TimeSpan.FromMinutes(10);
    private DateTimeOffset nextDhtMaintenance = DateTimeOffset.UtcNow.AddSeconds(30);
    private Task? dhtMaintenance;

    private void ScheduleDhtMaintenance(Profile?[] candidates)
    {
        var now = DateTimeOffset.UtcNow;
        if (!AcceptBrowserIntake || !state.Settings.TorrentDht || !state.Settings.TorrentDhtMaintenance ||
            dhtMaintenance?.IsCompleted == false || nextDhtMaintenance > now || !TunnelUnderlayReady())
            return;
        var route = candidates.OfType<Profile>().FirstOrDefault(IsDhtAppRoute);
        nextDhtMaintenance = now.AddMinutes(route is null ? 1 : 7);
        if (route is null) return;
        dhtMaintenance = Task.Run(async () =>
        {
            try { await CheckTorrentDht(route.Id, lifetime.Token); }
            catch (Exception error) when (ProbeError(error) || error is UnauthorizedAccessException) { }
        });
    }

    private bool IsDhtAppRoute(Profile profile) => profile.Id != LauncherWindowsVpn && profile.Type != "tor" &&
        TorrentLayersAllowed(state.Settings, profile) && Transport.ProfileSupportsTrackerUdp(profile);

    public RouteServiceChoice[] TorrentDhtRoutes()
    {
        lock (gate) return DownloadCandidates().OfType<Profile>().Where(IsDhtAppRoute)
            .DistinctBy(profile => profile.Id).Select(profile =>
            {
                var status = TorrentDhtStatus(profile.Id);
                return new RouteServiceChoice(profile.Id, $"{profile.Name} · {profile.ExitAddress ?? "IP open"} · DHT {status.Nodes?.ToString() ?? "—"}");
            }).ToArray();
    }

    public TorrentDhtView TorrentDhtStatus(string? id = null)
    {
        lock (gate)
        {
            if (!state.Settings.TorrentDht)
                return new(id, null, null, "disabled", "DHT is turned off in torrent settings.");
            if (!TunnelUnderlayReady())
            {
                dhtObservations.Clear();
                return new(id, null, null, "blocked", "DHT is waiting for the protected Windows VPN path.");
            }
            var minimum = DateTimeOffset.UtcNow - DhtFreshness;
            foreach (var stale in dhtObservations.Where(entry => entry.Value.Updated < minimum).Select(entry => entry.Key).ToArray())
                dhtObservations.Remove(stale);
            var last = id is null ? dhtObservations.OrderByDescending(entry => entry.Value.Updated).FirstOrDefault().Value
                : dhtObservations.GetValueOrDefault(id);
            if (last is null || !state.Profiles.Contains(last.Profile) || last.Key != TransportKey(last.Profile, CoreFor(last.Profile)))
                return new(id, null, null, "idle", "No current DHT measurement yet. Click on flame to check an app route.");
            id ??= last.Profile.Id;
            var count = last.Nodes.Count(entry => entry.Value.Seen >= minimum);
            return count > 0
                ? new(id, last.Profile.Name, count, "outbound", "DHT responds. MultiTunnelDL does not accept incoming peer connections.")
                : new(id, last.Profile.Name, 0, "no-replies", "On this route, no DHT node answered.");
        }
    }

    private Torrent.DhtNode[] RecentDhtContacts(Profile profile, string key)
    {
        var minimum = DateTimeOffset.UtcNow - DhtFreshness;
        return dhtObservations.TryGetValue(profile.Id, out var observations) && observations.Key == key
            ? observations.Nodes.Values.Where(item => item.Seen >= minimum && System.Net.IPAddress.TryParse(item.Node.Host, out _))
                .OrderByDescending(item => item.Seen).Take(24).Select(item => item.Node).ToArray()
            : [];
    }

    private void ObserveDht(Profile profile, string key, Torrent.DhtNode? node)
    {
        lock (gate)
        {
            if (!state.Settings.TorrentDht || !TunnelUnderlayReady() || key != TransportKey(profile, CoreFor(profile)))
                return;
            if (!dhtObservations.TryGetValue(profile.Id, out var observation) || observation.Key != key)
                dhtObservations[profile.Id] = observation = new(profile, key);
            var now = DateTimeOffset.UtcNow;
            if (node?.Id is { } nodeId)
            {
                var id = Convert.ToHexString(nodeId);
                if (observation.Nodes.Count >= 512 && !observation.Nodes.ContainsKey(id))
                    observation.Nodes.Remove(observation.Nodes.MinBy(entry => entry.Value.Seen).Key);
                observation.Nodes[id] = (node, now);
            }
            observation.Updated = now;
        }
    }

    public async Task<TorrentDhtView> CheckTorrentDht(string id, CancellationToken token)
    {
        Profile profile;
        Lease lease;
        string key;
        Torrent.DhtNode[] contacts;
        lock (gate)
        {
            if (!state.Settings.TorrentDht || !TunnelUnderlayReady()) return TorrentDhtStatus(id);
            profile = DownloadCandidates().OfType<Profile>().FirstOrDefault(item => item.Id == id && IsDhtAppRoute(item))
                ?? throw new IOException(I18n.Diagnostic("Choose a UDP-enabled app route for BitTorrent.", "4a4990699bf0"));
            var core = CoreFor(profile);
            key = TransportKey(profile, core);
            contacts = RecentDhtContacts(profile, key);
            lease = Borrow(key, profile, core);
        }
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, token);
            timeout.CancelAfter(TimeSpan.FromSeconds(110));
            var transport = await lease.Transport.WaitAsync(timeout.Token);
            if (!transport.SupportsTrackerUdp)
                throw new IOException(I18n.Diagnostic("The app route does not currently provide a UDP for DHT.", "22fa4cee4fb9"));
            List<Torrent.DhtNode> responders = [];
            await Torrent.ProbeDht(transport, responders.Add, contacts, timeout.Token);
            lock (gate)
            {
                ObserveDht(profile, key, null);
                foreach (var node in responders) ObserveDht(profile, key, node);
                var status = TorrentDhtStatus(id);
                return responders.Count == 0 && status.Status == "outbound"
                    ? status with { Detail = "The last test didn't get a response, and the number shows earlier responses within 10 minutes." }
                    : status;
            }
        }
        finally { Return(key, lease, immediate: true); }
    }

    public async Task<TorrentDhtView[]> CheckTorrentDhtRoutes(string[] ids, CancellationToken token)
    {
        var routes = ids.Distinct(StringComparer.Ordinal).Take(4).ToArray();
        if (routes.Length is 0 or > 3) throw new FormatException(I18n.Diagnostic("Choose one to three app routes.", "2edc195e2c29"));
        var results = new List<TorrentDhtView>(routes.Length);
        foreach (var id in routes)
        {
            token.ThrowIfCancellationRequested();
            try { results.Add(await CheckTorrentDht(id, token)); }
            catch (Exception error) when (!token.IsCancellationRequested && ProbeError(error))
            { results.Add(new(id, null, null, "failed", Outcome(error))); }
        }
        return results.OrderByDescending(result => result.Nodes ?? -1).ToArray();
    }
}
