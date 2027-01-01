namespace MultiTunnelDL.Core;

public sealed record I2pSettings(bool Enabled = false, int Port = 4444, bool TorrentEnabled = false, int SamPort = 7656,
    bool DhtEnabled = false, int SamUdpPort = 7655, string DhtBootstrap = "", bool PeerExchange = false, bool PublishDht = false);
public sealed record I2pTorrentSettingsUpdate(bool? Enabled = null, int? SamPort = null, bool? DhtEnabled = null,
    int? SamUdpPort = null, string? DhtBootstrap = null, bool? PeerExchange = null, bool? PublishDht = null);
public sealed record I2pTorrentCheck(string Route, int SamPort, string Version, string Detail, string DhtState = "disabled");
public sealed record I2pTorrentStatus(bool Enabled, string Route, int SamPort, string Code, string? Version, string Detail,
    bool DhtEnabled = false, int SamUdpPort = 7655, int BootstrapCount = 0, string DhtState = "disabled", bool PeerExchange = false, bool PublishDht = false)
{
    public int ActiveSeeds { get; init; }
    public int ListeningSeeds { get; init; }
}

public sealed partial class Engine
{
    private const string I2pRoute = "local-i2p-http";
    private const string I2pTorrentRoute = "local-i2p-sam";
    internal const string I2pTorrentKind = "torrent-i2p";
    private readonly Profile i2pTorrentProfile = new(I2pTorrentRoute, "I2P · local SAM", I2pTorrentRoute, "");

    internal Task<string> DownloadI2pTorrent(DownloadItem job, Transfer transfer, string staging,
        Action<long, long> progress, int peerLimit, int requestWindow,
        Func<CancellationToken, Task<II2pDownloadSession>> openSession, bool peerExchange, bool dhtEnabled,
        CancellationToken token) =>
        Torrent.SaveI2p(openSession, peerExchange, dhtEnabled, job.Url,
            job.TorrentData is { } data ? Convert.FromBase64String(data) : null,
            staging, progress, token, job.TorrentSelection, transfer.Pacer, peerLimit, requestWindow,
            list => { lock (gate) job.KnownTorrentFiles = list; }, ObserveTorrent(transfer),
            (bytes, _) =>
            {
                lock (gate)
                {
                    if (job.TorrentData is not null) return;
                    job.TorrentData = Convert.ToBase64String(bytes);
                    try { Storage.Save(state); }
                    catch { job.TorrentData = null; throw; }
                }
            }, (file, bytes, peer) => RecordTorrentFile(transfer, file, bytes, true, peer), (address, info) =>
            {
                lock (gate) RecordTorrentPeer(transfer, address, TorrentPeerRoute(transfer, true), 0, info, sam: true);
            }, preferV2: job.TorrentPreferV2, sources: job.TorrentPeerSources);

    public I2pSettings GetI2pSettings()
    {
        lock (gate) return state.I2p;
    }

    public void SaveI2pSettings(I2pSettings settings)
    {
        if (settings.Port is < 1024 or > 65535)
            throw new FormatException(I18n.Diagnostic("The local I2P proxy requires a port between 1024 and 65535.", "f7391410c9d4"));
        if (settings.SamPort is < 1024 or > 65535)
            throw new FormatException(I18n.Diagnostic("The local I2P SAM port requires a port between 1024 and 65535.", "be6483b46d9a"));
        if (settings.SamUdpPort is < 1024 or > 65535)
            throw new FormatException(I18n.Diagnostic("The local I2P datagram port requires a port between 1024 and 65535.", "b8c4bb59dff5"));
        var bootstrap = I2pDhtWire.Bootstrap(settings.DhtBootstrap);
        settings = settings with { DhtBootstrap = string.Join(", ", bootstrap.Select(contact =>
            FormattableString.Invariant($"{contact.Destination}:{contact.Port}"))) };
        lock (gate)
        {
            var previous = state.I2p;
            bool torrentChanged = !SameI2pTorrentRoute(previous, settings);
            if (previous == settings) return;
            state.I2p = settings;
            try { Storage.Save(state); }
            catch { state.I2p = previous; throw; }
            foreach (var transfer in running.Values)
                if (transfer.ProfileId == I2pRoute && (previous.Enabled != settings.Enabled || previous.Port != settings.Port) ||
                    transfer.ProfileId == I2pTorrentRoute && torrentChanged)
                    transfer.Cancellation.Cancel();
            if (torrentChanged || previous.PublishDht != settings.PublishDht)
                foreach (var seed in torrentSeeds.Values)
                    if (seed.I2p is not null) seed.Stop("route-changed");
            if (torrentChanged)
                foreach (var (key, lease) in transports.Where(item => item.Key.StartsWith(I2pTorrentRoute + "|", StringComparison.Ordinal)).ToArray())
                    RemoveLease(key, lease);
        }
    }

    private static bool SameI2pTorrentRoute(I2pSettings left, I2pSettings right) =>
        left.TorrentEnabled == right.TorrentEnabled && left.SamPort == right.SamPort &&
        left.DhtEnabled == right.DhtEnabled && left.SamUdpPort == right.SamUdpPort &&
        left.DhtBootstrap == right.DhtBootstrap && left.PeerExchange == right.PeerExchange;

    internal static bool IsI2p(string host) => host.TrimEnd('.').EndsWith(".i2p", StringComparison.OrdinalIgnoreCase);
    internal static bool IsOverlayHost(string host) => IsOnion(host) || IsI2p(host);

    private IEnumerable<Profile?> I2pDownloadRoutes()
    {
        if (state.I2p.Enabled) yield return new Profile(I2pRoute, "Local I2P HTTP proxy", I2pRoute, "");
        if (state.I2p.TorrentEnabled) yield return i2pTorrentProfile;
    }

    private bool IsI2pTorrentRoute(Profile? profile) => state.I2p.TorrentEnabled && profile?.Id == I2pTorrentRoute;

    public I2pSettings UpdateI2pTorrentSettings(I2pTorrentSettingsUpdate update) => SetI2pTorrentSettings(
        update.Enabled, update.SamPort, update.DhtEnabled, update.SamUdpPort, update.DhtBootstrap, update.PeerExchange, update.PublishDht);

    public I2pSettings SetI2pTorrentSettings(bool? enabled = null, int? samPort = null, bool? dhtEnabled = null,
        int? samUdpPort = null, string? dhtBootstrap = null, bool? peerExchange = null, bool? publishDht = null)
    {
        lock (gate)
        {
            SaveI2pSettings(state.I2p with
            {
                TorrentEnabled = enabled ?? state.I2p.TorrentEnabled,
                SamPort = samPort ?? state.I2p.SamPort,
                DhtEnabled = dhtEnabled ?? state.I2p.DhtEnabled,
                SamUdpPort = samUdpPort ?? state.I2p.SamUdpPort,
                DhtBootstrap = dhtBootstrap ?? state.I2p.DhtBootstrap,
                PeerExchange = peerExchange ?? state.I2p.PeerExchange,
                PublishDht = publishDht ?? state.I2p.PublishDht
            });
            return state.I2p;
        }
    }

    public static I2pTorrentStatus GetSavedI2pTorrentStatus() => DescribeI2pTorrent(Storage.Read().I2p, null);
    public I2pTorrentStatus GetI2pTorrentStatus()
    {
        lock (gate)
        {
            var current = state.I2p;
            string key = I2pTorrentRoute + "|" + current.SamPort;
            var session = current.TorrentEnabled && transports.TryGetValue(key, out var lease) && lease.Transport.IsCompletedSuccessfully
                ? lease.Transport.Result.I2pTorrentSessionState : null;
            var status = DescribeI2pTorrent(current, session);
            var seeds = torrentSeeds.Values.Where(seed => seed.I2p is { } route && SameI2pSeedRoute(route)).ToArray();
            int listening = seeds.Count(seed => seed.Ingress.GetValueOrDefault(I2pTorrentRoute)?.I2pListening == true);
            return seeds.Length == 0 ? status : status with
            {
                ActiveSeeds = seeds.Length, ListeningSeeds = listening,
                Detail = status.Detail + $" I2P seeds active: {seeds.Length}, with confirmed SAM input: {listening}."
            };
        }
    }

    private static I2pTorrentStatus DescribeI2pTorrent(I2pSettings settings, (string Version, string DhtState)? session)
    {
        string dht = !settings.DhtEnabled ? "disabled" : session?.DhtState ?? "configured";
        string detail = !settings.TorrentEnabled ? "I2P torrent is turned off." :
            session is null ? "The local SAM port is configured for torrent retrieval." :
            $"SAM {session.Value.Version} confirms the local I2P session.";
        detail += DhtDetail(dht);
        return new(settings.TorrentEnabled, I2pTorrentRoute, settings.SamPort,
            !settings.TorrentEnabled ? "disabled" : session is null ? "configured" : "session-ready", session?.Version, detail,
            settings.DhtEnabled, settings.SamUdpPort, I2pDhtWire.Bootstrap(settings.DhtBootstrap).Length, dht, settings.PeerExchange, settings.PublishDht);
    }

    private static string DhtDetail(string state) => state switch
    {
        "configured" => " I2P-DHT is configured.",
        "ready" => " Local SAM datagrams for I2P-DHT are set up.",
        "unsupported" => " The local router does not support SAM 3.3 for DHT.",
        "unavailable" => " The local router could not set up the DHT sub-sessions.",
        "datagrams-closed" => " The local DHT datagram connection was terminated.",
        _ => ""
    };

    public async Task<I2pTorrentCheck> CheckI2pTorrentRouter(CancellationToken token)
    {
        Lease lease;
        string key;
        I2pSettings settings;
        lock (gate)
        {
            if (!IsI2pTorrentRoute(i2pTorrentProfile)) throw new IOException(I18n.Diagnostic("Activate I2P torrents first in the settings.", "c3f47daf5d89"));
            settings = state.I2p;
            key = I2pTorrentRoute + "|" + settings.SamPort;
            lease = BorrowI2pTorrent(key);
        }
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
        try
        {
            var transport = await lease.Transport.WaitAsync(operation.Token);
            var session = await transport.I2pTorrentSession(operation.Token);
            lock (gate)
                if (!transports.TryGetValue(key, out var active) || !ReferenceEquals(active, lease))
                    throw new IOException(I18n.Diagnostic("The configured SAM port has been changed.", "97550236aa21"));
            return new(I2pTorrentRoute, settings.SamPort, session.Version,
                "The local SAM router has confirmed the I2P torrent session." + DhtDetail(session.DhtState), session.DhtState);
        }
        finally { Return(key, lease); }
    }

    public async Task<DownloadDraft> PrepareI2pTorrent(string reference, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string value = reference.Trim();
        if (value.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
            return await PrepareDownload(new(value, Kind: I2pTorrentKind), token);
        if (!Path.GetExtension(value).Equals(".torrent", StringComparison.OrdinalIgnoreCase))
            throw new FormatException(I18n.Diagnostic("Specify a local .torrent file or an I2P magnet link.", "c80b68b4143a"));
        using var stream = LocalShareFiles.Open(ParseShellInput(Path.GetFullPath(value)).Value);
        var data = await Torrent.ReadBounded(stream, Torrent.MaxMetadata, token);
        return PrepareMetadata(data, Path.GetFileName(value), torrent: true, forceI2p: true);
    }

    public async Task<object> QueueI2pTorrent(string reference, CancellationToken token)
    {
        var draft = await PrepareI2pTorrent(reference, token);
        token.ThrowIfCancellationRequested();
        return QueuePreparedDownloads([draft], [null], new(StartPaused: true, UseRules: false));
    }

    public Task<object> QueueI2pMagnet(string link, CancellationToken token)
    {
        if (!link.Trim().StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase))
            throw new FormatException(I18n.Diagnostic("Specify an I2P magnet link.", "e8b2564df846"));
        return QueueI2pTorrent(link, token);
    }

    private Lease BorrowI2pTorrent(string key)
    {
        if (!state.I2p.TorrentEnabled || key != I2pTorrentRoute + "|" + state.I2p.SamPort)
            throw new IOException(I18n.Diagnostic("The local I2P SAM port has been deactivated or changed.", "cddd1838dd09"));
        if (transports.TryGetValue(key, out var existing))
        {
            existing.Users++;
            return existing;
        }
        var lease = new Lease(Task.FromResult(Transport.OpenI2pTorrent(state.I2p).WithOpenedPath("i2p-sam",
            new(I2pTorrentRoute, "Local I2P SAM connection", "i2p/sam", ""))));
        transports.Add(key, lease);
        return lease;
    }

    private Lease BorrowI2p(string key)
    {
        if (!state.I2p.Enabled || key != I2pRoute + "|" + state.I2p.Port)
            throw new IOException(I18n.Diagnostic("The local I2P proxy has been deactivated or changed.", "3c241430e0db"));
        if (transports.TryGetValue(key, out var existing))
        {
            existing.Users++;
            return existing;
        }
        var lease = new Lease(Task.FromResult(Transport.OpenI2p(state.I2p.Port).WithOpenedPath("i2p-http",
            new(I2pRoute, "Local I2P HTTP proxy", "i2p/http", ""))));
        transports.Add(key, lease);
        return lease;
    }
}
