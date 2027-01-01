namespace MultiTunnelDL.Core;

public sealed record ContentFinding(string Network, string Provider, string Name, string Evidence, string? NetworkId,
    string? Reference, DateTimeOffset At, string? JobId = null, string? ReviewId = null);

public sealed record ContentSlot(string Id, string Name, bool Original, string Status, string Detail,
    string Search, ContentFinding[] Findings, string? Action)
{
    public SharingActivity? Publication {get;init;}
    public SlotCapability[] Capabilities { get; init; } = [];
    public ContentSourceGroup[] Sources => Findings.Where(f => f.NetworkId != null &&
            f.Evidence is not ("stale" or "different")).GroupBy(f => f.NetworkId!)
        .Select(g => new ContentSourceGroup(g.Key, g.Select(f => f.Provider).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            g.Any(f => f.Evidence is "pieces" or "verified" or "original"), g.Count())).ToArray();
}
public sealed record ContentSourceGroup(string NetworkId, string[] Providers, bool Verified, int References);
public sealed record ContentView(string JobId, string Name, string Category, string[] Tags, string Protection,
    ContentIdentity Identity, DateTimeOffset CheckedAt, string Query, ContentSlot[] Slots, string[] Warnings)
{
    public string? SearchRevision {get;init;}
}
public sealed record ContentRequest(string Id, string? ExpectedKey = null, bool Search = false);
internal sealed record ContentDiscovery(DateTimeOffset At, string Query, Dictionary<string, string> Status, ContentFinding[] Hits,
    ContentRemote[]? Remote = null);
internal sealed record ContentRemote(string Id, string Link);

public sealed partial class Engine
{
    private static readonly (string Id, string Title)[] ContentNetworks =
    [
        ("https", "HTTPS"), ("torrent", "BitTorrent"), ("ed2k", "eMule / Kad"), ("gnutella", "Gnutella"),
        ("opennap", "OpenNap"), ("winmx", "WinMX"), ("ares", "Ares"), ("usenet", "Usenet"),
        ("fasttrack", "KaZaA / FastTrack"), ("torrent-i2p", "BitTorrent / I2P"), ("ftp", "FTP / FTPS")
    ];

    internal static string ContentNetwork(string kind, string url = "") => kind.ToLowerInvariant() switch
    {
        "http" => url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ? "http" : "https",
        "nzb" => "usenet", "rtsp" or "multicast" or "tuner-http" => "hls", "winmx-wpn" => "winmx", "ftps" => "ftp", "ed2k / kad" => "ed2k",
        "gnutella classic" => "gnutella", "ares galaxy" => "ares", "winmx wpn" => "winmx",
        "bittorrent" => "torrent", "kazaa / fasttrack" or "fasttrack / kazaa" => "fasttrack",
        "torrent" when url.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase) && Torrent.IsI2pMagnet(url) => "torrent-i2p",
        var value => value
    };

    private static string QueryFor(DownloadItem job) =>
        Path.GetFileName(Path.TrimEndingDirectorySeparator(job.File)).Trim();

    private SearchSourceOption[] ContentProviders() => SearchSources()
        .Where(s => s.QueryMode == "text" && ContentNetwork(s.Network) is
            "torrent" or "ed2k" or "gnutella" or "opennap" or "winmx" or "ares" or "usenet" or "fasttrack")
        .ToArray();

    private async Task<ContentDiscovery> DiscoverContent(DownloadItem job, ContentIdentity identity, CancellationToken token)
    {
        string query = QueryFor(job);
        if (query.Length is < 2 or > 200 || query.Any(char.IsControl))
            throw new FormatException(I18n.Diagnostic("The name is not suitable for network search.", "dc882d2aa14c"));
        return await RequestCandidates(job,identity,query,null,token).ConfigureAwait(false);
    }

    internal static ContentDiscovery AssessContentSearch(ContentIdentity identity, string query, SearchSourceOption[] sources,
        SearchResults result)
    {
        DateTimeOffset at = DateTimeOffset.UtcNow;
        var status = sources.GroupBy(s => ContentNetwork(s.Network)).ToDictionary(g => g.Key,
            g => g.All(s => result.Sources?.Any(r => r.Id == s.Id && r.Phase == SearchSourcePhase.Completed &&
                r.Errors is not { Length: > 0 }) == true) && result.Hits.Length < 400 ? "complete" : "incomplete");
        var hits = new List<ContentFinding>();
        var remote = new List<ContentRemote>();
        foreach (var hit in result.Hits.SelectMany(IndividualSearchSources))
        {
            string network;
            try { network = ContentNetwork(hit.Kind, hit.Link); }
            catch (FormatException) { status["torrent"] = "incomplete"; continue; }
            if (!status.ContainsKey(network)) continue;
            string? hash = hit.InfoHash ?? hit.MatchHash;
            if (hash is not { Length: >= 16 and <= 128 } || !hash.All(char.IsAsciiHexDigit)) hash = null;
            hash = hash?.ToLowerInvariant();
            if (network == "usenet") hash = null; // Indexer GUIDs cannot establish article identity.
            if (network == "torrent" && hit.Link.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    var magnetHash = Torrent.MagnetId(hit.Link);
                    if (hash != null && hash != magnetHash) { status[network] = "incomplete"; continue; }
                    hash = magnetHash;
                }
                catch (FormatException) { status[network] = "incomplete"; continue; }
            }
            // Match TorrentFileList.InfoHash and existing library records regardless of provider casing.
            if (network == "torrent") hash = hash?.Length is 40 or 64 ? hash.ToUpperInvariant() : null;
            var file = identity.Package || identity.Files.Length==0 ? null : identity.Files[0];
            bool comparable = file is not null && hash is not null && (network, hash.Length) is
                ("ed2k" or "opennap", 32) or ("gnutella" or "ares", 40);
            bool same = comparable && network switch
            {
                "ed2k" => hash == file!.Ed2k || hash == file.LegacyEd2k,
                "opennap" => hash == file!.Md5,
                _ => hash == file!.Sha1
            };
            // NZB lengths include encoding/repair overhead. A torrent info hash identifies metadata, not file bytes.
            string evidence = network != "usenet" && (identity.Files.Length>0 || identity.Length>0) && hit.Bytes is long size && size != identity.Length
                || comparable && !same ? "different" : same && hit.Bytes == identity.Length ? "identifier" : "candidate";
            if (hits.Count(f => f.Network == network) >= 80) { status[network] = "incomplete"; continue; }
            string? reference = null;
            if (hit.Link.Length is > 0 and <= 8192 && !hit.Link.Any(char.IsControl))
            {
                if (network == "torrent" && hash?.Length is 40 or 64)
                    reference = hash.Length == 40 ? "magnet:?xt=urn:btih:" + hash : "magnet:?xt=urn:btmh:1220" + hash;
                else if (network == "ed2k" && hash?.Length == 32 && hit.Bytes is long bytes && bytes > 0)
                    reference = new Ed2kFileHash(SanitizeFileName(hit.Title), bytes, hash, null, null).Link;
                else if (network is "gnutella" or "ares" && hash?.Length == 40)
                    reference = "urn:sha1:" + Gnutella.EncodeSha1(Convert.FromHexString(hash));
                else if (network is "usenet" or "torrent" && Uri.TryCreate(hit.Link, UriKind.Absolute, out var uri) &&
                         uri.Scheme == "https" && uri.UserInfo.Length == 0)
                    reference = AutomationSearchLinks.ProtectHit(hit with { OtherSources = null }, force: true).Link;
            }
            // Never persist credentials, tracker passkeys or remote peer paths in unprotected search references.
            if (reference?.Length > 12000) reference = null;
            string title = new(hit.Title.Where(c => !char.IsControl(c)).Take(240).ToArray());
            string? reviewId = null;
            if (network is "torrent" or "usenet" && evidence != "different" && hit.Link.Length is > 0 and <= 8192 &&
                !hit.Link.Any(char.IsControl) && CanReviewRemote(network, hit.Link))
            {
                reviewId = Guid.NewGuid().ToString("N");
                remote.Add(new(reviewId, AutomationSearchLinks.ProtectHit(hit with { Kind = network, OtherSources = null }, force: true).Link));
            }
            hits.Add(new(network, hit.Source, title, evidence, hash, reference, at, ReviewId: reviewId));
        }
        return new(at, query, status, hits.DistinctBy(h => (h.Network, h.Provider, h.NetworkId, h.Reference, h.Name)).ToArray(), remote.ToArray());
    }
}
