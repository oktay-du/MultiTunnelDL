namespace MultiTunnelDL.Core;

public sealed record ConnectionSource(string Network, string Role, string Address, string Port, string Transport,
    string Origin, string Status, string? Route = null)
{
    public DateTimeOffset? RecordedAt {get;init;}
    public DateTimeOffset? ConfirmedAt {get;init;}
    public string? Problem {get;init;}
    public bool Reference {get;init;}
    public string Direction {get;init;}="Output";
    public string PortScope {get;init;}="Peer";
    public string Protocol=>Transport.ToUpperInvariant() switch
    {
        "HTTP" or "HTTPS" or "FTPS" or "FTP" or "NNTP/TLS" or "SAM/TCP" or "HTTP/TCP" or "HTTP over TCP" or "SOCKS5" or "SOCKS5 BIND"=>"TCP",
        "SAM/UDP"=>"UDP",
        _=>Transport
    };
}

public sealed record ConnectionRoute(string Name, string Type, string Stages, string Tcp, string Udp,
    string Evidence, DateTimeOffset? CheckedAt = null);

public sealed record ConnectionTaskSources(string Name, string Network, string Route, string Status,
    int? TrackerCount, int? ConnectedPeers, string? SecondaryRoute, int? I2pDhtPeers = null, int? I2pPexPeers = null);

public sealed partial class Engine
{
    private static readonly Lazy<ConnectionSource[]> connectionReference = new(() =>
    {
        using var stream = typeof(Engine).Assembly.GetManifestResourceStream("ConnectionReference.tsv")
            ?? throw new IOException(I18n.Diagnostic("The reference inventory was not included.", "4afed1555c6f"));
        using var reader = new StreamReader(stream);
        _ = reader.ReadLine();
        List<ConnectionSource> rows = [];
        while (reader.ReadLine() is { } line)
        {
            if (line.Split('\t') is not [var net, var role, var host, var port, var transport, var origin, var status])
                throw new InvalidDataException(I18n.Diagnostic("Invalid line in the reference inventory.", "1ef4b5726179"));
            rows.Add(new(net, role, host, port, transport, origin, status){Reference=true,Direction="Inactive",PortScope="Reference"});
        }
        return [.. rows];
    });

    public ConnectionSource[] ConnectionSources(bool includeReference = true)
    {
        lock (gate)
        {
            List<ConnectionSource> rows = [];
            string? ed2kRoute = state.Settings.Ed2kUseHostVpn ? hostNetwork?.InterfaceName ?? "Windows-VPN" :
                ConnectionRouteName(state.Settings.LauncherVpnProfile);
            string ed2kStatus = state.Settings.Ed2kDownloads ? "Configured" : "Deactivated";
            var (servers, nodes) = Ed2kEndpoints();
            rows.AddRange(servers.Select(server => new ConnectionSource("eD2k", "Server", server.Address.ToString(),
                server.Port.ToString(), "TCP", "MultiTunnelDL · Server List", ed2kStatus, ed2kRoute)));
            rows.AddRange(nodes.Select(node => new ConnectionSource("Kad2", "Bootstrap nodes", node.Address.ToString(),
                node.Port.ToString(), "UDP", "MultiTunnelDL · Node List", ed2kStatus, ed2kRoute)));
            var gnutella = GetGnutellaStatus();
            string gnutellaStatus = gnutella.Enabled ? "Configured" : "Deactivated";
            string? gnutellaRoute = gnutella.Route;
            rows.AddRange(GnutellaEndpoints(state.Settings.GnutellaPeers).Select(peer => new ConnectionSource(
                "Gnutella Classic", "Ultrapeer", peer.Address.ToString(), peer.Port.ToString(), "TCP",
                "MultiTunnelDL · Gnutella settings", gnutellaStatus, gnutellaRoute)));
            if (state.Settings.GnutellaPush is { Enabled: true } push)
                rows.Add(new("Gnutella Classic", "Push return channel", push.UseSocksBind ? "App-VPN" : "VPN input",
                    push.UseSocksBind ? "" : push.Port.ToString(), push.UseSocksBind ? "SOCKS5 BIND" : "TCP",
                    "MultiTunnelDL · Gnutella settings", gnutella.PushStatus, gnutellaRoute));
            if (state.Settings.GnutellaOob is { Enabled: true } oob)
                rows.Add(new("Gnutella Classic", "Out-of-Band-Suchtreffer", "VPN input", oob.Port.ToString(), "UDP",
                    "MultiTunnelDL · Gnutella settings", gnutella.Oob?.Status ?? gnutellaStatus, gnutellaRoute));
            if (gnutellaSharingStatus.Endpoint is string shareEndpoint &&
                System.Net.IPEndPoint.TryParse(shareEndpoint, out var gnutellaIngress))
                rows.Add(new("Gnutella Classic", "Dateifreigabe", gnutellaIngress.Address.ToString(), gnutellaIngress.Port.ToString(), "HTTP/TCP",
                    "MultiTunnelDL · Gnutella releases", gnutellaSharingStatus.Detail, gnutellaSharingStatus.Route));
            if (state.Settings.GnutellaMojito is { } mojito)
                rows.AddRange(MojitoEndpoints(mojito.Nodes).Select(node => new ConnectionSource("Mojito DHT", "Startknoten",
                    node.Address.ToString(), node.Port.ToString(), "UDP", "MultiTunnelDL · Gnutella settings",
                    gnutella.MojitoStatus, gnutellaRoute)));
            foreach (var server in state.OpenNapServers)
                if (OpenNapEndpoint.TryParse(server.Endpoint, 0, out var openNap))
                    rows.Add(new("OpenNap", server.Meta ? "WinMX-META" : "Server", openNap.Host, openNap.Port.ToString(),
                        "TCP", $"WinMX server list · {server.Group}", "Saved"));
            if (state.Settings.WinMxWpn is { Primary.Length: > 0 } wpn &&
                System.Net.IPEndPoint.TryParse(wpn.Primary, out var wpnPrimary))
                rows.Add(new("WinMX WPN", "Primary for secondary connection", wpnPrimary.Address.ToString(),
                    wpnPrimary.Port.ToString(), "TCP", "MultiTunnelDL · WinMX settings", wpn.Enabled ? "Configured" : "Deactivated"));
            if (state.Settings.Ares is { Supernode.Length: > 0 } ares &&
                System.Net.IPEndPoint.TryParse(ares.Supernode, out var aresNode))
                rows.Add(new("Ares Galaxy", "Supernode", aresNode.Address.ToString(), aresNode.Port.ToString(), "TCP",
                    "MultiTunnelDL · Ares settings", ares.Enabled ? "Configured" : "Deactivated"));
            if (state.Settings.FastTrack is { Supernode.Length: > 0 } fastTrack &&
                System.Net.IPEndPoint.TryParse(fastTrack.Supernode, out var fastTrackNode))
            {
                var status = GetFastTrackStatus();
                rows.Add(new("FastTrack", "Supernode", fastTrackNode.Address.ToString(), fastTrackNode.Port.ToString(),
                    "TCP", "MultiTunnelDL · FastTrack settings", status.Detail, status.LastConnection?.Route ?? status.Route));
            }
            foreach (var node in lastFastTrackConnection?.ReportedNodes ?? [])
                if (System.Net.IPEndPoint.TryParse(node.Endpoint, out var endpoint))
                    rows.Add(new("FastTrack", "Reported supernode", endpoint.Address.ToString(), endpoint.Port.ToString(),
                        "TCP", node.ReportedBy, $"Reported by the supernode · {node.MinutesAgo} Min. · {node.LoadPercent} % Last"));

            foreach (var source in state.TorrentTrackerSources)
                rows.Add(FromUrl("BitTorrent", "Trackerlisten-Abo", source.Address, "MultiTunnelDL · Tracker Subscriptions",
                    source.Problem is not null ? "Abruffehler" : source.UpdatedAt is null ? "Configured" :
                    $"{source.Trackers.Length} enthalten", ConnectionRouteName(source.RouteId)) with
                    {RecordedAt=source.CheckedAt,ConfirmedAt=source.UpdatedAt,Problem=source.Problem==null?null:"Last update failed"});
            foreach (var tracker in state.TorrentTrackerLibrary)
                rows.Add(FromUrl("BitTorrent", "Tracker", tracker.Address, "MultiTunnelDL · Trackerbibliothek",
                    UnverifiedTrackerCandidate(tracker) || SwarmSpecificTracker(tracker) ? "Candidate" : "Saved") with {RecordedAt=tracker.LastSeen});
            foreach (var group in dhtObservations.Values)
            {
                if (group.Updated < DateTimeOffset.UtcNow - DhtFreshness) continue;
                foreach (var contact in group.Nodes.Values)
                {
                    if (contact.Seen < DateTimeOffset.UtcNow - DhtFreshness) continue;
                    rows.Add(new("BitTorrent Mainline DHT", "Respondent contact", contact.Node.Host,
                        contact.Node.Port.ToString(), "UDP", "MultiTunnelDL · Duration", "Recently seen", group.Profile.Name){RecordedAt=contact.Seen,ConfirmedAt=contact.Seen});
                }
            }
            if (state.NewsServer is { } news)
                rows.Add(new("NNTP", "News server for NCB payload data", news.Host, news.Port.ToString(),
                    "NNTP/TLS", "MultiTunnelDL · NZB", "Configured", ConnectionRouteName(news.RouteId)));
            foreach (var fill in state.NewsFills)
                rows.Add(new("NNTP", "Fill servers for missing articles", fill.Server.Host, fill.Server.Port.ToString(),
                    "NNTP/TLS", "MultiTunnelDL · NZB", fill.Enabled ? "Configured" : "Deactivated", ConnectionRouteName(fill.Server.RouteId)));
            foreach (var service in state.Services)
                rows.Add(FromUrl(service.Kind, "Search / Client API", service.Url, "MultiTunnelDL · Services", "Configured"));
            foreach (var login in state.FtpLogins)
                rows.Add(new("FTP / FTPS", "Dateiserver", login.Host, login.Port.ToString(),
                    login.Mode, "MultiTunnelDL · FTP", "Configured", ConnectionRouteName(login.Route)));
            if (state.I2p.Enabled)
                rows.Add(new("I2P", "HTTP-Proxy", "127.0.0.1", state.I2p.Port.ToString(),
                    "HTTP", "MultiTunnelDL · I2P", "Configured", "Local I2P router"));
            if (state.I2p.TorrentEnabled)
            {
                var sam = GetI2pTorrentStatus();
                rows.Add(new("I2P BitTorrent", "SAM-Router", "127.0.0.1", sam.SamPort.ToString(),
                    "SAM/TCP", "MultiTunnelDL · I2P settings", sam.Detail, i2pTorrentProfile.Name));
                if (sam.DhtEnabled)
                    rows.Add(new("I2P BitTorrent", "SAM datagrams for DHT", "127.0.0.1", sam.SamUdpPort.ToString(),
                        "SAM/UDP", "MultiTunnelDL · I2P settings", sam.DhtState, i2pTorrentProfile.Name));
            }
            foreach (var transfer in state.Jobs.Where(item => item.Status == "Finished")
                .Select(item => item.FastTrackTransfer).OfType<FastTrackTransferReceipt>()
                .DistinctBy(item => (item.Peer, item.Hash, item.Route)))
                if (System.Net.IPEndPoint.TryParse(transfer.Peer, out var source))
                    rows.Add(new("FastTrack", "File source on order", source.Address.ToString(), source.Port.ToString(),
                        "HTTP/TCP", transfer.Supernode ?? "MultiTunnelDL · FastTrack job",
                        transfer.Md5TreeMatched ? "File size and MD5 tree checked" : "File size and sample identifier checked",
                        transfer.Route));
            foreach (var job in state.Jobs.Where(item => item.Kind is "http" or "hls" or "dash"))
                rows.Add(FromUrl(job.Kind, "File or media source", job.Url, "MultiTunnelDL · Orders", job.Status,
                    ConnectionRouteName(job.LastRouteId ?? job.RequiredRoute)) with
                    {RecordedAt=job.CompletedAt,Problem=string.IsNullOrWhiteSpace(job.Error)?null:"Error in the order"});
            foreach (var peer in state.Jobs.SelectMany(item => item.GnutellaPeers ?? [])
                .Where(item => item.BytesWritten > 0).GroupBy(item => (item.Endpoint, item.RouteId))
                .Select(group => group.MaxBy(item => item.CheckedAt)!))
                if (System.Net.IPEndPoint.TryParse(peer.Push?.LastOrDefault(step => step.Stage == "giv-confirmed")?.Endpoint ??
                    peer.Endpoint, out var address))
                    rows.Add(new("Gnutella Classic", peer.Push is null ? "File source on order" : "Push file source on the job",
                        address.Address.ToString(), address.Port.ToString(),
                        "HTTP over TCP", peer.FoundVia ?? "MultiTunnelDL · Gnutella order",
                        $"{peer.BytesWritten:N0} Bytes written", peer.RouteName){RecordedAt=peer.CheckedAt,ConfirmedAt=peer.CheckedAt});
            foreach (var job in state.Jobs.Where(item => item.Kind == "torrent"))
            {
                running.TryGetValue(job.Id, out var active);
                var route = ConnectionRouteName(active?.ProfileId ?? job.LastRouteId ?? job.RequiredRoute);
                foreach (var tracker in job.TrackerOverride ?? job.ObservedTrackers ?? [])
                    rows.Add(FromUrl("BitTorrent", "Tracker on order", tracker,
                        "MultiTunnelDL · Torrent job", "Contract assigned", route));
            }
            AddTransportSources(rows);
            AddConnectionEvidence(rows);
            if (includeReference) rows.AddRange(connectionReference.Value);
            return rows.Select(ClassifyPort).Distinct().ToArray();
        }
    }

    public ConnectionRoute[] ConnectionRoutes()
    {
        lock (gate)
        {
            List<ConnectionRoute> rows = [];
            var host = hostNetwork;
            var underlay = AppTunnelHostReady(host) ? host!.InterfaceName ?? "Windows-VPN" :
                host is null ? "No Windows VPN status recorded" : "Windows program filters not active";
            if (routeServiceResults.TryGetValue(HostDiagnosticRoute, out var hostCheck))
                rows.Add(Measured(underlay, "Windows-VPN", underlay, hostCheck));
            else
                rows.Add(new(underlay, "Windows-VPN", underlay, "—", "—", "Recently detected filter status"));

            foreach (var profile in state.Profiles.Where(item => item.Enabled))
            {
                var stages = profile.Type == Transport.ChainProfileType ? ConnectionStages(profile) : profile.Name;
                var path = $"{underlay} → {stages}";
                rows.Add(routeServiceResults.TryGetValue(profile.Id, out var check)
                    ? Measured(profile.Name, profile.Type, path, check)
                    : new(profile.Name, profile.Type, path, "Unchecked",
                        profile.Type == "tor" ? "No UDP" : SupportsConfiguredUdp(profile) ? "Configurable" : "Unchecked",
                        profile.Id == state.Settings.LauncherVpnProfile ? launcherStatus : "Profilkonfiguration"));
            }
            if (state.I2p.TorrentEnabled)
            {
                var sam = GetI2pTorrentStatus();
                rows.Add(new(i2pTorrentProfile.Name, "I2P/SAM", $"I2P router over 127.0.0.1:{sam.SamPort}",
                    sam.Version is { } version ? $"SAM {version} verbunden" : sam.ListeningSeeds > 0 ? "SAM-Seed input ready" : "Configured",
                    sam.DhtEnabled ? $"I2P-DHT · {sam.DhtState}" : "—", sam.Detail));
            }
            return [.. rows];
        }

        static ConnectionRoute Measured(string name, string type, string stages, RouteServiceAssessment check) =>
            new(name, type, stages,
                $"HTTPS {check.Https.Status} · Tracker {check.TcpTracker.Status} · NNTP {check.Nntp.Status}",
                $"DHT {check.Dht.Status} · Tracker {check.UdpTracker.Status}",
                check.Fresh ? "Measurement" : "Older measurements", check.CheckedAt);
    }

    public ConnectionTaskSources[] ConnectionTaskSourceRows()
    {
        lock (gate) return state.Jobs.Select(job =>
        {
            running.TryGetValue(job.Id, out var active);
            int? trackers = job.Kind == "torrent" ? (job.TrackerOverride ?? job.ObservedTrackers)?.Length :
                job.Kind == I2pTorrentKind ? active?.TorrentDiagnostics.Trackers.Count ??
                    (torrentDiagnostics.TryGetValue(job.Id, out var retained) ? retained.Status.Trackers.Length : null) : null;
            int? peers = job.Kind is ("torrent" or I2pTorrentKind) && active is not null ?
                active.TorrentPeers.Values.Count(peer => peer.Connected) : null;
            var history = torrentDiagnostics.GetValueOrDefault(job.Id).Status;
            return new ConnectionTaskSources(TaskName(job), job.Kind,
                ConnectionRouteName(active?.ProfileId ?? job.LastRouteId ?? job.RequiredRoute) ?? "—",
                job.Status, trackers, peers, ConnectionRouteName(job.TorrentSecondaryRoute),
                active?.TorrentDiagnostics.I2pDht?.Peers ?? history?.I2pDht?.Peers,
                active?.TorrentDiagnostics.I2pPex?.DiscoveredPeers ?? history?.I2pPex?.DiscoveredPeers);
        }).ToArray();
    }

    private string? ConnectionRouteName(string? id) => id switch
    {
        null or "" => null,
        DirectRoute => DirectName,
        LauncherWindowsVpn => "Windows-VPN",
        I2pTorrentRoute => i2pTorrentProfile.Name,
        _ => state.Profiles.Find(item => item.Id == id)?.Name ?? id
    };

    private static ConnectionSource FromUrl(string network, string role, string address, string origin, string status,
        string? route = null)
    {
        // Only the authority belongs in the shared inventory. Tracker paths and query strings may contain passkeys.
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Host.Length == 0)
            return new(network, role, "—", "", "", origin, status, route);
        return new(network, role, uri.IdnHost, uri.Port is > 0 ? uri.Port.ToString() : "",
            uri.Scheme.ToUpperInvariant(), origin, status, route);
    }

    private static bool SupportsConfiguredUdp(Profile profile)
    {
        try { return Transport.ProfileSupportsTrackerUdp(profile); }
        catch (Exception error) when (error is FormatException or System.Text.Json.JsonException) { return false; }
    }

    private static string ConnectionStages(Profile profile)
    {
        try { return string.Join(" → ", Transport.ReadChain(profile).Select(hop => $"{hop.Name} [{hop.Type}]")); }
        catch (Exception error) when (error is FormatException or System.Text.Json.JsonException)
        { return "Chain could not be read"; }
    }
}
