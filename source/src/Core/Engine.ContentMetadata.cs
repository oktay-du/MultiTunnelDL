using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record ContentMetadataRequest(string Id, string ExpectedKey, string Route, string[] ReviewIds);

public sealed partial class Engine
{
    // Message IDs are case-sensitive. NZB subjects, byte estimates and file order
    // can differ between indexers. Preserve file boundaries and segment order.
    internal static string ArticleIdentity(byte[] nzb)
    {
        var files = Usenet.Parse(nzb).Select(file =>
            Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(string.Join('\n', file.Articles)))))
            .Order(StringComparer.Ordinal);
        return "nzb-sha256:" + Convert.ToHexStringLower(SHA256.HashData(
            Encoding.ASCII.GetBytes("MultiTunnelDL/articles/1\n" + string.Join('\n', files))));
    }

    private static bool CanReviewRemote(string network, string link)
    {
        if (network == "torrent" && link.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase))
            return Torrent.ContentMagnetAllowed(link);
        return Uri.TryCreate(link, UriKind.Absolute, out var url) && url.Scheme == "https" && url.UserInfo.Length == 0 &&
            url.Fragment.Length == 0 && !Services.Local(url) && !IsOverlayHost(url.IdnHost) && !url.IsLoopback;
    }

    public Task<ContentView> ReviewContentMetadata(ContentMetadataRequest request, CancellationToken token) =>
        ReviewContent(new(request.Id, request.ExpectedKey), null, token, request);

    internal Task<ContentView> ReviewContentFixture(ContentMetadataRequest request,
        Func<ContentFinding, string, CancellationToken, Task<byte[]>> read, CancellationToken token)
    {
        if (!offlineFixture || !OfflineTestGuard.Active) throw new InvalidOperationException(I18n.Diagnostic("Offline testing only.", "3105fee586f8"));
        return ReviewContent(new(request.Id, request.ExpectedKey), null, token, request, read);
    }

    private async Task<byte[]> AcquireContentMetadata(ContentFinding hit, string link, string route, CancellationToken token)
    {
        RequireNetworkAction(hit.Network,"sources");
        RequireNetworkAction(hit.Network,"identity");
        OfflineTestGuard.RequireLive();
        bool torrent = hit.Network == "torrent";
        var provider = GetService(hit.Provider);
        if (!Services.SearchKinds.Contains(provider.Kind)) throw new IOException("Search providers not available.");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(35));
        using var filter = UseDomainFilter(torrent ? DomainFilterUse.Torrent : DomainFilterUse.News);
        string revision;
        lock (gate) revision = BuiltinRevision(route);
        if (!torrent)
        {
            var uri = WebUrl(link);
            var data = await WithIndexerLimit(provider, Services.Url(provider.Url), () => ThroughService(uri,
                (http, _, ct) => ReadNzb(http, uri, ct), limit.Token, requiredRoute: route, jobRoute: true,
                captureConfiguration: (profile, key) =>
                {
                    if (profile == null || LinkRouteRevision(profile, key) != revision || profile.TorrentOnly)
                        throw new IOException(I18n.Diagnostic("The selected route is not available for NZB metadata.", "0866ff4c974a"));
                }), limit.Token).ConfigureAwait(false);
            lock (gate) if (BuiltinRevision(route) != revision) throw new IOException(I18n.Diagnostic("Route changed.", "736936f1560d"));
            return data;
        }
        Lease lease;
        string key;
        TorrentDiscoveryPolicy policy;
        lock (gate)
        {
            var profile = SeedProfiles().FirstOrDefault(p => p.Id == route);
            if (profile == null || !TunnelUnderlayReady()) throw new IOException(I18n.Diagnostic("Protected torrent route is missing.", "ab7834591a3f"));
            var core = CoreFor(profile);
            key = TransportKey(profile, core);
            if (LinkRouteRevision(profile, key) != revision) throw new IOException(I18n.Diagnostic("Route changed.", "736936f1560d"));
            policy = CurrentTorrentPolicy();
            lease = Borrow(key, profile, core);
        }
        try
        {
            var transport = await lease.Transport.WaitAsync(limit.Token).ConfigureAwait(false);
            var data = await Torrent.ContentMetainfo(transport, link, policy, hit.NetworkId?.Length == 64, limit.Token)
                .ConfigureAwait(false);
            lock (gate) if (BuiltinRevision(route) != revision) throw new IOException(I18n.Diagnostic("Route changed.", "736936f1560d"));
            return data;
        }
        finally { Return(key, lease); }
    }

    private async Task<(ContentDiscovery Discovery, ContentTorrent? Torrent)> ReviewFindings(
        ContentMetadataRequest request, DownloadItem job, ContentIdentity identity, ContentDiscovery? discovery,
        ContentTorrent? linked, Func<ContentFinding, string, CancellationToken, Task<byte[]>>? fixture,
        List<string> warnings, CancellationToken token)
    {
        if (discovery?.Remote == null || request.ReviewIds is not { Length: > 0 and <= 8 } ids ||
            ids.Any(x => !Guid.TryParseExact(x, "N", out _)) || ids.Distinct().Count() != ids.Length ||
            string.IsNullOrWhiteSpace(request.Route) || request.Route is DirectRoute or NativeWindowsRoute or LauncherWindowsVpn or I2pRoute or I2pTorrentRoute)
            throw new FormatException(I18n.Diagnostic("Select a torrent or up to eight NCBs from the last search and a protected route.", "deaf7e9ada86"));
        void Fresh()
        {
            token.ThrowIfCancellationRequested();
            if (discovery.At > DateTimeOffset.UtcNow || discovery.At.AddMinutes(10) <= DateTimeOffset.UtcNow)
                throw new IOException(I18n.Diagnostic("Results expired. Search again.", "65df1ef0ca34"));
            lock (gate) CurrentContentJob(job);
        }
        Fresh();
        var hits = discovery.Hits.ToArray();
        var picks = ids.Select(id =>
        {
            int index = Array.FindIndex(hits, f => f.ReviewId == id && f.Evidence == "candidate");
            var stored = discovery.Remote.FirstOrDefault(r => r.Id == id);
            if (index < 0 || stored == null) throw new IOException(I18n.Diagnostic("Hits no longer available.", "79789fdedf92"));
            var hit = hits[index];
            if (hit.Network != "usenet" && (hit.Network != "torrent" || ids.Length != 1))
                throw new FormatException(I18n.Diagnostic("The unit test applies to exactly one torrent.", "7d889fe4feb0"));
            if(PrivateTarget(job,hit.Network))throw new IOException(I18n.Diagnostic("Target blocked for this order.", "7ff6fdbd150e"));
            var link = AutomationSearchLinks.Resolve(stored.Link, hit.Provider, hit.Network);
            if (!CanReviewRemote(hit.Network, link)) throw new IOException(I18n.Diagnostic("Invalid metadata objective.", "a0e34e853eb7"));
            return (index, hit, link);
        }).ToArray();
        foreach (var (index, hit, link) in picks)
        {
            Fresh();
            try
            {
                var data = fixture != null ? await fixture(hit, link, token).ConfigureAwait(false) :
                    await AcquireContentMetadata(hit, link, request.Route, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (hit.Network == "usenet")
                    hits[index] = hit with { Evidence = "articles", NetworkId = ArticleIdentity(data), ReviewId = null };
                else
                {
                    if (data.Length > Torrent.MaxMetadata) throw new IOException(I18n.Diagnostic("Metadata too big.", "2c3e509540d8"));
                    string hash = await VerifyContentPieces(job.File, identity, data, hit.NetworkId?.Length == 64, token)
                        .ConfigureAwait(false);
                    if (hit.NetworkId != null && hit.NetworkId != hash) throw new IOException(I18n.Diagnostic("Infohash is deviating.", "54e6940f17da"));
                    linked = new(hash + ".torrent", hash, data);
                    hits[index] = hit with { NetworkId = hash, Reference = MagnetFor(hash), ReviewId = null };
                }
            }
            catch (Exception e) when (!token.IsCancellationRequested && (ContentError(e) ||
                e is OperationCanceledException or HttpRequestException or System.Net.Sockets.SocketException or System.Security.Authentication.AuthenticationException))
            {
                // A failed fetch must not authorize the creation of a competing swarm or reveal the source URL.
                warnings.Add(hit.Network == "torrent" ? "Torrent not confirmed. Check route, metadata and pieces." :
                    $"NCB of {hit.Provider} Unconfirmed. Hits remain open.");
            }
        }
        Fresh();
        return (discovery with { Hits = hits }, linked);
    }
}
