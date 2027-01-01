using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using System.Xml;

namespace MultiTunnelDL.Core;

public sealed record SearchSourceOption(string Id, string Name, string Network)
{
    public string QueryMode { get; init; } = "text";
    public string? Revision { get; init; }
}
public sealed record SearchQuery(string Query, string[]? Sources = null, string? Category = null, string? Kind = null,
    SearchMediaFilter? Media = null, int MinimumSeeders = 0, string Order = "automatic", int Limit = 1000)
{
    public string? Network { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? FileType { get; init; }
}
public sealed record TorrentPluginSelection(string Service, string Plugin, string Category, string Label,
    string? Route = null, string? Website = null);

public sealed partial class Engine
{
    private const string Ed2kSearchId = "network:ed2k";
    private const string OpenNapSearchId = "network:opennap";
    private const string WinMxWpnSearchId = "network:winmx-wpn";
    private const string AresSearchId = "network:ares";
    private const string FastTrackSearchId = "network:fasttrack";
    public const string SelectedWikiSearchId = "plugin:wiki";
    internal sealed record SearchOperation(string Source, Func<CancellationToken, Task<SearchResults>> Search, string? Id = null)
    {
        internal string Key => Id ?? Source;
    }

    public SearchSourceOption[] SearchSources(TorrentPluginSelection? selection = null)
    {
        lock (gate) return SearchSources(ConfiguredSearchProviders(null), selection);
    }

    internal static SearchSourceOption[] GetSavedSearchSources()
    {
        var saved = Storage.Read();
        return SearchSources(ConfiguredSearchProviders(saved, null), null, saved.Settings, ownOpenNap: null);
    }

    private SearchSourceOption[] SearchSources(Service[] providers, TorrentPluginSelection? selection) =>
        SearchSources(providers, selection, state.Settings, OwnOpenNapListener()?.Id);

    private static SearchSourceOption[] SearchSources(Service[] providers, TorrentPluginSelection? selection, Settings settings, string? ownOpenNap)
    {
        var options = providers.Select(service =>
        {
            var network = service.Kind switch
            {
                "newznab" or PublicNzb.Kind => "Usenet",
                "torznab" or "torrent-rss" or "torrent-directory" or "torrent-wiki" or "qbittorrent" or "biglybt-json" or "btsearch" => "BitTorrent",
                _ => "Media services"
            };
            var label = selection?.Website is null && selection?.Service.Equals(service.Name, StringComparison.OrdinalIgnoreCase) == true &&
                service.Kind == "qbittorrent" ? $"{service.Name} · {selection.Label}" : service.Name;
            return new SearchSourceOption(ServiceSearchId(service), label, network)
            {
                Revision = SearchSourceRevision(new { service.Kind, service.Url,
                    Plugin = selection?.Service.Equals(service.Name, StringComparison.OrdinalIgnoreCase) == true ? selection : null }),
                QueryMode = service.Kind switch
                {
                    "radarr" or "sonarr" or "lidarr" or "readarr" or "ombi" or "couchpotato" => "metadata",
                    "stremio" => "imdb",
                    _ => "text"
                }
            };
        }).ToList();
        if (Ed2kAccess.CanSearch(settings))
            options.Add(new(Ed2kSearchId, "Active eD2k and Kad search sources", "eD2k / Kad")
            { Revision = SearchSourceRevision(new { settings.Ed2kServers, settings.Ed2kKadNodes, settings.Ed2kUseHostVpn,settings.Ed2kAccess }) });
        if (ownOpenNap is not null)
            options.Add(new(OpenNapSearchId, "Own OpenNap server", "OpenNap") { Revision = ownOpenNap });
        if (settings.WinMxWpn is { Enabled: true, Primary.Length: > 0 } winMx)
            options.Add(new(WinMxWpnSearchId, "Gespeicherter WinMX-Primary", "WinMX WPN")
            { Revision = SearchSourceRevision(winMx) });
        if (settings.Ares is { Enabled: true, Supernode.Length: > 0 } ares)
            options.Add(new(AresSearchId, "Ares supernode stored", "Ares Galaxy")
            { Revision = SearchSourceRevision(ares) });
        if (settings.FastTrack is { Enabled: true, Supernode.Length: > 0 } fastTrack && FastTrackCodec.Available)
            options.Add(new(FastTrackSearchId, "Saved KaZaA supernode", "FastTrack")
            { Revision = SearchSourceRevision(fastTrack) });
        if (settings.GnutellaEnabled && !string.IsNullOrWhiteSpace(settings.GnutellaPeers))
            options.Add(new(GnutellaSearchId, "Saved Gnutella Ultrarapeers", "Gnutella Classic")
            { Revision = SearchSourceRevision(new { settings.GnutellaPeers, settings.GnutellaUseHostVpn, settings.GnutellaOob }) });
        if (selection is { Website: not null, Route: not null })
            options.Add(new(SelectedWikiSearchId, selection.Label, "BitTorrent") { Revision = SearchSourceRevision(selection) });
        return options.Where(o=>NetworkPermits(settings,ContentNetwork(o.Network),"search")).OrderBy(source => source.Network, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(source => source.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    private static string SearchSourceRevision<T>(T configuration) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(configuration, Storage.Json)));

    private static string ServiceSearchId(Service service) => "service:" + service.Name;

    public Task<SearchResults> SearchSelectedSources(string query, IEnumerable<string> sources,
        CancellationToken token, TorrentPluginSelection? selection = null, IProgress<SearchSourceUpdate>? progress = null,
        IReadOnlyDictionary<string, MediaLookupSourceQuery>? sourceQueries = null, int limit = 1000) =>
        SearchSourcesCore(query, sources, token, selection, progress, limit: limit, sourceQueries: sourceQueries);

    private sealed record PreparedSearch(string Query, string[] Sources, Func<SearchHit, bool> Matches, int Limit, SearchHitOrder Order)
    { public IReadOnlyDictionary<string, MediaLookupSourceQuery>? SourceQueries { get; init; } }

    public async Task<SearchResults> SearchFiltered(SearchQuery request, CancellationToken token)
    {
        var search = PrepareFilteredSearch(request);
        return AutomationSearchLinks.Protect(await SearchSourcesCore(search.Query, search.Sources, token,
            filter: search.Matches, limit: search.Limit, order: search.Order));
    }

    private static SearchQuery NormalizeSearchQuery(SearchQuery request, bool allowBlankTerm = false)
    {
        var term = allowBlankTerm && string.IsNullOrWhiteSpace(request.Query) ? "" : NormalizeSearchTerm(request.Query ?? "");
        if (request.Limit is < 1 or > 1000 || request.MinimumSeeders < 0)
            throw new FormatException(I18n.Diagnostic("Enter a hit limit of 1 to 1000 and a valid Seeder filter.", "3e860caad6f0"));
        string? order = request.Order?.Trim().ToLowerInvariant();
        _ = ParseSearchOrder(order);
        var kind = request.Kind?.Trim().ToLowerInvariant();
        if (kind is not (null or "torrent" or "nzb" or "ed2k" or "opennap" or "gnutella" or "winmx-wpn" or "ares" or "fasttrack" or "http" or "metadata"))
            throw new FormatException(I18n.Diagnostic("Unknown hit type.", "4d903fb7bba8"));
        var network = request.Network?.Trim();
        if (network is { Length: 0 or > 40 } || network?.Any(char.IsControl) == true)
            throw new FormatException(I18n.Diagnostic("Invalid search network.", "77231b686a2b"));
        var media = request.Media?.Normalize();
        return request with
        {
            Query = term, Sources = request.Sources is null ? null : NormalizeSearchSources(request.Sources),
            Category = request.Category is null ? null : ContentCategories.NormalizeCategory(request.Category),
            Kind = kind, Network = network, Order = order!, Media = media is { Count: > 0 } ? media : null,
            FileType = ContentFileTypes.Normalize(request.FileType)
        };
    }

    private static SearchHitOrder ParseSearchOrder(string? order) => order switch
    {
        "automatic" => SearchHitOrder.Automatic, "seeders" => SearchHitOrder.Seeders, "title" => SearchHitOrder.Title,
        "size" => SearchHitOrder.Size, "source" => SearchHitOrder.Source, "quality" => SearchHitOrder.Quality,
        _ => throw new FormatException(I18n.Diagnostic("Unknown sorting for the search.", "b43a9ccab66f"))
    };

    private PreparedSearch PrepareFilteredSearch(SearchQuery request)
    {
        var query = NormalizeSearchQuery(request);
        var available = query.Sources is null || query.Network is not null ? SearchSources() : [];
        var sources = query.Sources ?? NormalizeSearchSources(available.Select(source => source.Id));
        if (query.Network is { } network)
        {
            var selected = available.Where(source => source.Network.Equals(network, StringComparison.OrdinalIgnoreCase))
                .Select(source => source.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            sources = sources.Where(selected.Contains).ToArray();
            if (sources.Length == 0) throw new FormatException($"{I18n.Diagnostic("No selected search source for", "c9e685b2eec9")} {network} {I18n.Diagnostic("Available.", "a7a9ced1931f")}");
        }
        return new(query.Query, sources, Matches, query.Limit, ParseSearchOrder(query.Order));

        bool Matches(SearchHit hit)
        {
            if ((query.Kind is not null && hit.Kind != query.Kind) || !ContentCategories.Matches(hit,query.Category) ||
                !SearchHitOrdering.MeetsMinimumSeeders(hit, query.MinimumSeeders)) return false;
            if (query.FileType is null && query.Media is null) return true;
            var media = hit.MediaDetails();
            return ContentFileTypes.Matches(media.Extension, query.FileType) && (query.Media is null || query.Media.Matches(media));
        }
    }

    private async Task<SearchResults> SearchSourcesCore(string query, IEnumerable<string> sources, CancellationToken token,
        TorrentPluginSelection? selection = null, IProgress<SearchSourceUpdate>? progress = null,
        Func<SearchHit, bool>? filter = null, int limit = 1000, SearchHitOrder order = SearchHitOrder.Automatic,
        IReadOnlyDictionary<string, MediaLookupSourceQuery>? sourceQueries = null)
    {
        query = NormalizeSearchTerm(query);
        var ids = NormalizeSearchSources(sources);
        List<SearchOperation> operations = [];
        List<SearchSourceStatus> unavailable = [];
        lock (gate)
        {
            var providers = ConfiguredSearchProviders(null);
            var services = providers.ToDictionary(ServiceSearchId, StringComparer.OrdinalIgnoreCase);
            var options = SearchSources(providers, selection).ToDictionary(option => option.Id, StringComparer.OrdinalIgnoreCase);
            var java = state.Settings.BiglyBtJavaPath;
            foreach (var id in ids)
            {
                if (!options.TryGetValue(id, out var option))
                {
                    var name = id.StartsWith("service:", StringComparison.OrdinalIgnoreCase) ? id["service:".Length..] : id;
                    unavailable.Add(new(id, name, SearchSourcePhase.Unavailable, 0, Errors: ["The selected search source is now not available."]));
                    continue;
                }
                var term = sourceQueries?.GetValueOrDefault(id);
                if (sourceQueries is not null && (term is null || term.Mode != option.QueryMode || term.SourceRevision != option.Revision))
                {
                    unavailable.Add(new(id, option.Name, SearchSourcePhase.Unavailable, 0,
                        Errors: ["The source verified for this media query has changed."]));
                    continue;
                }
                string sourceTerm = term?.Query ?? query;
                if (services.TryGetValue(id, out var service))
                {
                    var plugin = selection is { Website: null } &&
                        service.Kind == "qbittorrent" && service.Name.Equals(selection.Service, StringComparison.OrdinalIgnoreCase)
                            ? selection : null;
                    operations.Add(new(option.Name, ct => SearchProvider(service, sourceTerm, plugin?.Plugin, plugin?.Category, java, ct), option.Id));
                }
                else if (option.Id == Ed2kSearchId) operations.Add(new(option.Network, ct => SearchEd2k(sourceTerm, ct), option.Id));
                else if (option.Id == OpenNapSearchId) operations.Add(new(option.Name, ct => SearchOwnOpenNap(sourceTerm, option.Revision!, ct), option.Id));
                else if (option.Id == GnutellaSearchId) operations.Add(new(option.Network, ct => SearchGnutella(sourceTerm, ct), option.Id));
                else if (option.Id == WinMxWpnSearchId) operations.Add(new(option.Network, ct => SearchWinMxSources(sourceTerm, ct), option.Id));
                else if (option.Id == AresSearchId) operations.Add(new(option.Network, ct => SearchAresSources(sourceTerm, ct), option.Id));
                else if (option.Id == FastTrackSearchId) operations.Add(new(option.Network, ct => SearchFastTrackSources(sourceTerm, ct), option.Id));
                else if (option.Id == SelectedWikiSearchId && selection is { Route: { } route, Website: { } website })
                    operations.Add(new(option.Name, async ct =>
                    {
                        var result = await SearchQbitWiki(route, website, sourceTerm, ct);
                        return result with { Hits = result.Hits.Select(hit => hit with { DirectIntake = true }).ToArray() };
                    }, option.Id));
            }
        }
        foreach (var source in unavailable) progress?.Report(new(source));
        var result = await RunSearchSources(operations, limit, token, progress, filter, order);
        return unavailable.Count == 0 ? result : result with
        {
            Errors = [.. result.Errors, .. unavailable.SelectMany(SourceErrors)],
            Sources = [.. (result.Sources ?? []), .. unavailable]
        };
    }

    private static string NormalizeSearchTerm(string query)
    {
        var term = query.Trim();
        return term.Length is > 0 and <= 200 && !term.Any(char.IsControl) ? term :
            throw new FormatException(I18n.Diagnostic("Search term must be 1 to 200 characters long.", "a95c4b1150ce"));
    }

    private static string[] NormalizeSearchSources(IEnumerable<string> sources)
    {
        var ids = sources.Take(501).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (ids.Length is < 1 or > 500 || ids.Any(id => string.IsNullOrWhiteSpace(id) || id.Length > 128 || id.Any(char.IsControl)))
            throw new FormatException(I18n.Diagnostic("Choose one to 500 valid search sources.", "b889253e0666"));
        return ids;
    }

    internal static async Task<SearchResults> RunSearchSources(IEnumerable<SearchOperation> operations, int limit, CancellationToken token,
        IProgress<SearchSourceUpdate>? progress = null, Func<SearchHit, bool>? filter = null, SearchHitOrder order = SearchHitOrder.Automatic)
    {
        var sources = operations.ToArray();
        var hits = new ConcurrentBag<SearchHit>();
        var reports = new ConcurrentBag<SearchSourceStatus>();
        token.ThrowIfCancellationRequested();
        if (progress is not null)
            foreach (var source in sources) progress.Report(new(new(source.Key, source.Source, SearchSourcePhase.Waiting, 0)));
        await Parallel.ForEachAsync(sources, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = token },
            async (operation, cancellation) =>
            {
                long started = Stopwatch.GetTimestamp();
                var running = new SearchSourceStatus(operation.Key, operation.Source, SearchSourcePhase.Running, 0, DateTimeOffset.UtcNow);
                progress?.Report(new(running));
                SearchResults result;
                SearchSourcePhase phase;
                try
                {
                    result = await operation.Search(cancellation);
                    // A source that returned its result before dispatch stopped still contributes to the run receipt.
                    phase = result.Errors.Length > 0
                        ? result.Hits.Length > 0 ? SearchSourcePhase.Partial : SearchSourcePhase.Failed
                        : SearchSourcePhase.Completed;
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
                {
                    progress?.Report(new(running with { Phase = SearchSourcePhase.Cancelled, Duration = Stopwatch.GetElapsedTime(started) }));
                    throw;
                }
                catch (Exception error) when (error is IOException or HttpRequestException or SocketException or OperationCanceledException or
                    FormatException or XmlException or JsonException or InvalidOperationException or KeyNotFoundException or UnauthorizedAccessException)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (error is NzbIndexerException indexer) running = running with { IndexerFailure = indexer.Failure };
                    var detail = error switch
                    {
                        IOException or FormatException => error.Message,
                        OperationCanceledException => "Time limit for search.",
                        _ => "Service did not provide a supported search result."
                    };
                    result = new([], [detail]);
                    phase = SearchSourcePhase.Failed;
                }
                foreach (var hit in result.Hits) hits.Add(hit);
                var report = running with
                {
                    Phase = phase, Duration = Stopwatch.GetElapsedTime(started), Count = result.Hits.Length,
                    Errors = result.Errors, Connection = result.Connection, Matches = filter is null ? null : result.Hits.Count(hit => hit.Sources().Any(filter))
                };
                reports.Add(report);
                progress?.Report(new(report, result.Hits));
            });
        var ordered = reports.OrderBy(report => report.Name, StringComparer.OrdinalIgnoreCase).ThenBy(report => report.Id).ToArray();
        return new(MergeSearchHits(hits, limit, order, filter), ordered.SelectMany(SourceErrors).Order().ToArray()) { Sources = ordered };
    }

    private static IEnumerable<string> SourceErrors(SearchSourceStatus source) =>
        (source.Errors ?? []).Select(error => $"{source.Name} · {error}");

    public static SearchHit[] MergeSearchHits(IEnumerable<SearchHit> hits, int limit = 1000, SearchHitOrder order = SearchHitOrder.Automatic) =>
        MergeOrderedSearchHits(hits.SelectMany(hit => hit.Sources()), limit, order);

    public static SearchHit[] MergeSearchHits(IEnumerable<SearchHit> hits, int limit, SearchHitOrder order, Func<SearchHit, bool>? filter) =>
        filter is null ? MergeSearchHits(hits, limit, order) :
            MergeOrderedSearchHits(hits.SelectMany(IndividualSearchSources).Where(filter), limit, order);

    private static SearchHit[] MergeOrderedSearchHits(IEnumerable<SearchHit> hits, int limit, SearchHitOrder order)
    {
        var candidates = order == SearchHitOrder.Quality ? hits.Select(DescribeSearchHit) : hits;
        return SearchHitOrdering.Order(candidates, order).GroupBy(hit => SearchIdentity(hit).Key)
            .Take(limit).Select(CombineSearchSources).ToArray();
    }

    private static SearchHit DescribeSearchHit(SearchHit hit)
    {
        var described = hit with { Media = hit.MediaDetails(), MatchHash = SearchIdentity(hit).Hash };
        return described with { Quality = SearchQuality.Describe(described) };
    }

    internal static SearchHit CombineSearchSources(IEnumerable<SearchHit> entries)
    {
        var candidates = entries.DistinctBy(hit => hit.SourceKey)
            .Select(hit => (hit.Quality is null ? DescribeSearchHit(hit) : hit) with { OtherSources = null }).ToArray();
        var first = candidates[0];
        if (first.Kind == "ares" && candidates.Length > 1)
            first = first with { OriginalSourceLink = first.OriginalSourceLink ?? first.Link, Link = MergeAresLinks(first.Link, candidates) };
        if (first.Kind == "fasttrack" && candidates.Length > 1)
            first = first with { OriginalSourceLink = first.OriginalSourceLink ?? first.Link, Link = MergeFastTrackLinks(first.Link, candidates) };
        return first with
        {
            OtherSources = candidates.Length > 1 ? candidates[1..] : null,
            MatchHash = SearchIdentity(first).Hash
        };
    }

    public static SearchHit SearchSourceAt(SearchHit hit, int index)
    {
        if (index < 0) throw new FormatException(I18n.Diagnostic("The source index must be at least 0.", "e2e707df42ee"));
        return IndividualSearchSources(hit).ElementAtOrDefault(index) ?? throw new FileNotFoundException(I18n.Diagnostic("This source is not part of the hit.", "9b5d3b30337c"));
    }

    public static IEnumerable<SearchHit> IndividualSearchSources(SearchHit hit) => hit.Sources().Select(source =>
        source with { Link = source.OriginalSourceLink ?? source.Link, OtherSources = null, OriginalSourceLink = null });

    private (OpenNapListenerPlan Plan, string Id)? OwnOpenNapListener() =>
        openNapServer is { } server && server.StartupPlan() is { } listener && IPAddress.TryParse(listener.Address, out var address) &&
        IPAddress.IsLoopback(address) ? (listener, server.InstanceId) : null;

    private (OpenNapListenerPlan Plan, string Id) RequireOwnOpenNapListener(string? expectedId)
    {
        lock (gate)
        {
            var listener = OwnOpenNapListener() ?? throw new IOException(I18n.Diagnostic("Your own OpenNap server is not accessible.", "6fcc1930b442"));
            if (expectedId is not null && expectedId != listener.Id)
                throw new IOException(I18n.Diagnostic("Your OpenNap server has been restarted.", "95a000582551"));
            return listener;
        }
    }

    private async Task<SearchResults> SearchOwnOpenNap(string query, string expectedId, CancellationToken token)
    {
        var (listener, id) = RequireOwnOpenNapListener(expectedId);
        var endpoint = $"{listener.Address}:{listener.IndexPort}";
        var results = await SearchOpenNap(endpoint, NewOpenNapSearchNick(), listener.Secret, query, token);
        RequireOwnOpenNapListener(id);
        return new(results.Select(hit => new SearchHit(hit.File, "OpenNap", "opennap", hit.File, hit.Size,
            InfoHash: hit.Hash) { OpenNapPeer = hit with { ListenerId = id }, Media = hit.MediaDetails() }).ToArray(), []);
    }

    private async Task<SearchResults> SearchWinMxSources(string query, CancellationToken token)
    {
        var hits = await SearchWinMxWpn(query, token);
        return new(hits.Select(peer => new SearchHit(peer.Name, "WinMX WPN", "winmx-wpn", peer.RemotePath, peer.Size,
            InfoHash: peer.Hash) { WinMxPeer = peer }).ToArray(), []);
    }

    public Task<OpenNapDownload> DownloadOwnOpenNap(OpenNapHit hit, string destination, CancellationToken token,
        bool requireFullHash = false, string? expectedSha256 = null) =>
        DownloadOwnOpenNapCore(hit, destination, token, requireFullHash, expectedSha256, null);

    private Task<OpenNapDownload> DownloadOwnOpenNapCore(OpenNapHit hit, string destination, CancellationToken token,
        bool requireFullHash, string? expectedSha256, string? reviewedRevision, SearchRunOrigin? searchOrigin = null)
    {
        var (listener, _) = RequireOwnOpenNapListener(hit.ListenerId);
        var endpoint = $"{listener.Address}:{listener.IndexPort}";
        if (endpoint != hit.Server) throw new IOException(I18n.Diagnostic("The OpenNap server has changed. Start the search again.", "470f944bc05b"));
        return RunOpenNapDownload(endpoint, NewOpenNapSearchNick(), listener.Secret, hit, destination, token,
            requireFullHash, expectedSha256, reviewedRevision, searchOrigin);
    }

    private static string NewOpenNapSearchNick() => $"mtdl-{Guid.NewGuid():N}"[..13];
}
