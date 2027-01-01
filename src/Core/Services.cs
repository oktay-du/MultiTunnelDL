using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace MultiTunnelDL.Core;

public sealed record Service(string Name, string Kind, string Url, string Secret, string User)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public BtSearchBinding? BtSearch { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    internal string? BoundPlugin { get; init; }
    public bool LocalTheater { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalTheaterBinding? TheaterBinding { get; init; }
    public ProwlarrIndexerBinding? Prowlarr { get; init; }
    public DlnaCapabilitySource? DlnaInfo { get; init; }
    [System.Text.Json.Serialization.JsonInclude]
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    internal AirPlayPairing? AirPlayPairing { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public AirPlaySapBinding? AirPlaySap { get; init; }
}
public sealed record ProwlarrIndexerBinding(string Parent,int Indexer);
public sealed record TorrentHandoffReceipt(string Client, bool Queued, bool Paused, string? TorrentId = null, bool Pending = false);

internal sealed class TorrentClientException(string code, string message) : IOException(message)
{
    internal string Code { get; } = code;
}

public sealed record ServiceView(string Name, string Kind, string Url, bool HasCredential,bool LocalTheater=false,string? ParentService=null,
    DlnaCapabilitySource? DlnaInfo=null,bool AirPlayPaired=false,LocalTheaterBinding? TheaterBinding=null,bool AirPlaySapEnabled=false,bool AirPlaySapWrapping=false);
public sealed record SearchMetadataSummary(string Title,string Year,string Genre,string Description,string Cast,string Director,
    string Studio,string Publisher,string Collection,string Version,string Identifier);
public sealed record SearchHit(string Title, string Source, string Kind, string Link, long? Bytes = null,
    int? Seeders = null, string? InfoHash = null, int? Leechers = null, string? ContentCategory = null)
{
    public string Category => ContentCategories.Classify(Title, ContentCategory);
    public OpenNapHit? OpenNapPeer { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public WinMxWpnHit? WinMxPeer { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public GnutellaSearchReceipt? GnutellaDiscovery { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public SearchMedia? Media { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public MediaIdentity? MediaIdentity { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public SearchHit[]? OtherSources { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? MatchHash { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public SearchQuality? Quality { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? LinkHost { get; init; }
    public SearchMedia MediaDetails() => Media ?? SearchMedia.FromRelease(Title);
    public IEnumerable<SearchHit> Sources() => (OtherSources ?? []).Prepend(this);
    internal FilmCard? CatalogDetails { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public SearchMetadataSummary? Metadata=>CatalogDetails is {} card?new(card.Title,card.Year,card.Genre,card.Plot,card.Cast,
        card.Director,card.Studio,card.Publisher,card.Collection,card.ProductVersion,card.Identifier):null;
    internal bool DirectIntake { get; init; }
    internal string? OriginalSourceLink { get; init; }
    internal (string Source, string Link, string? OpenNapNick, string? WinMxUser, string? WinMxNick, bool Direct) SourceKey =>
        (Source, OriginalSourceLink ?? Link, OpenNapPeer?.Nick, WinMxPeer?.UserId, WinMxPeer?.Nickname, DirectIntake);
}
public sealed record SearchResults(SearchHit[] Hits, string[] Errors)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public SearchSourceStatus[]? Sources { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    internal SearchConnection? Connection { get; init; }
}

internal static partial class Services
{
    internal static readonly string[] Kinds =
        ["torznab", "newznab", "torrent-rss", "qbittorrent", "biglybt-json", "deluge", "radarr", "sonarr", "ombi", "couchpotato", "stremio", "sabnzbd", "nzbget", "real-debrid", "alldebrid",
         "kodi", "home-assistant", "jellyfin", "emby", "plex", "dlna", "cast", "airplay", "raop", "lidarr", "readarr", "prowlarr", "owntone", "subsonic"];

    internal static readonly string[] SearchKinds =
        [PublicNzb.Kind, "torznab", "newznab", "torrent-rss", "qbittorrent", "biglybt-json", "btsearch", "radarr", "sonarr", "lidarr", "readarr", "ombi", "couchpotato", "stremio"];

    internal static bool Local(Uri uri) =>
        IPAddress.TryParse(uri.IdnHost.Trim('[', ']'), out var address) && IPAddress.IsLoopback(address);

    internal static Uri Url(string value)
    {
        var uri = Engine.WebUrl(value);
        if (!Local(uri) && uri.Scheme != "https" && !Engine.IsOnion(uri.IdnHost))
            throw new FormatException(I18n.Diagnostic("Remote services need HTTPS or an onion address. HTTP is available locally on a loopback IP.", "8febf8a580e8"));
        return uri;
    }

    internal static Uri Query(Uri uri, params (string Key, string Value)[] values)
    {
        var suffix = string.Join('&', values.Where(pair => pair.Value.Length > 0)
            .Select(pair => Uri.EscapeDataString(pair.Key) + "=" + Uri.EscapeDataString(pair.Value)));
        var builder = new UriBuilder(uri) { Fragment = "" };
        if (suffix.Length > 0)
            builder.Query = uri.Query.Length <= 1 ? suffix : uri.Query[1..] + "&" + suffix;
        return builder.Uri;
    }

    internal static Uri Child(Uri uri, string child) => new(uri.AbsoluteUri.TrimEnd('/') + "/" + child);

    internal static async Task<SearchHit[]> Search(Service service, HttpClient http, string query, CancellationToken token,
        string? plugin = null, string? category = null, string? biglyBtJava = null)
    {
        var uri=service.LocalTheater && Engine.AutomationKind(service.Kind) &&
            LocalTheaterTransport.Address(service.Url,out var local)?local:Url(service.Url);
        switch (service.Kind)
        {
            case PublicNzb.Kind:
                return await PublicNzb.Search(service, http, query, token);
            case "torznab":
            case "newznab":
                using (var response = await RequestNewznabSearch(service, http, uri, query, "80", token, extended: true))
                {
                    var data = await NewznabBody(response, token);
                    return ParseFeed(data, service, uri);
                }
            case "torrent-rss":
                using (var request = new HttpRequestMessage(HttpMethod.Get, uri))
                {
                    request.Options.Set(Transport.NoRedirect, true);
                    if (service.Secret.Length > 0) request.Headers.Authorization = new("Bearer", service.Secret);
                    using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
                    var terms = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    return ParseFeed(await Body(response, token), service, uri).Where(hit =>
                        terms.All(term => hit.Title.Contains(term, StringComparison.OrdinalIgnoreCase))).ToArray();
                }
            case "radarr":
                return await Radarr(service, http, uri, query, token);
            case "sonarr":
                return await Sonarr(service, http, uri, query, token);
            case "lidarr":
            case "readarr":
                return await ArrLookup(service,http,uri,query,token);
            case "ombi":
                return await Ombi(service, http, uri, query, token);
            case "couchpotato":
                return await CouchPotato(service, http, uri, query, token);
            case "qbittorrent":
                return await Qbit(service, uri, query, token, plugin, category);
            case "biglybt-json":
                return await BiglyBtTemplate.Search(service, http, query, token, biglyBtJava);
            case "stremio":
                return await Stremio(service, http, uri, query, token);
            default: return [];
        }
    }

    private static async Task<HttpResponseMessage> RequestNewznabSearch(Service service, HttpClient http, Uri uri, string query, string limit,
        CancellationToken token, bool extended = false)
    {
        bool addExtended = extended && !uri.Query.TrimStart('?').Split('&')
            .Any(value => value.StartsWith("extended=", StringComparison.OrdinalIgnoreCase));
        var endpoint = Query(uri, ("t", "search"), ("q", query), ("limit", limit), ("apikey", service.Secret),
            ("extended", addExtended ? "1" : ""));
        using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
        request.Options.Set(Transport.NoRedirect, true);
        return await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
    }

    internal static async Task CheckNewznab(Service service, HttpClient http, Uri uri, CancellationToken token)
    {
        using var response = await RequestNewznabSearch(service, http, uri, "MultiTunnelDL-Test", "1", token);
        _ = ReadNewznabFeed(await NewznabBody(response, token));
    }

    internal static Task<byte[]> NewznabBody(HttpResponseMessage response, CancellationToken token)
    {
        int status = (int)response.StatusCode;
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new NzbIndexerException(new("indexer_access_denied", status),
                $"The indexer denied access (HTTP {status}). Check the API key and search permissions.");
        if (response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
        {
            bool quota = status == 429;
            var now = DateTimeOffset.UtcNow;
            var header = response.Headers.RetryAfter;
            var retry = header?.Delta is { } delay ? now + delay : header?.Date;
            throw new NzbIndexerException(new(quota ? "indexer_rate_limited" : "indexer_unavailable", status,
                RetryAt: retry > now ? retry : null), quota ? "The indexer reports a reached request limit (HTTP 429)." :
                "The indexer is temporarily unavailable (HTTP 503).");
        }
        return Body(response, token);
    }

    private static XDocument ReadNewznabFeed(byte[] data)
    {
        XDocument document;
        try
        {
            document = ReadXml(data);
        }
        catch (XmlException)
        {
            throw new NzbIndexerException(new("indexer_invalid_feed"), I18n.Diagnostic("The indexer did not provide a valid Newznab-XML. Check the API address.", "5d37e9bca0e9"));
        }

        var root = document.Root;
        if (root?.Name.LocalName == "error")
        {
            int? code = int.TryParse((string?)root.Attribute("code"), NumberStyles.None, CultureInfo.InvariantCulture,
                out int parsed) ? parsed : null;
            var (reason, message) = code switch
            {
                100 => ("indexer_key_rejected", "The indexer rejected the API key."),
                101 or 102 or 910 => ("indexer_access_denied", "API search is blocked or not unlocked for this access."),
                104 when root.Attribute("description")?.Value.Contains("expired", StringComparison.OrdinalIgnoreCase) == true =>
                    ("indexer_access_expired", "The indexer reports an expired access. Check the term in your account."),
                500 or 501 => ("indexer_account_limit", "The indexer reports an account limit reached."),
                _ => ("indexer_search_rejected", code.HasValue ? $"The indexer rejected the search (Newznab {code})." :
                    "The indexer has rejected the search.")
            };
            throw new NzbIndexerException(new(reason, NewznabCode: code), message);
        }
        if (root?.Name.LocalName != "rss" || !root.Elements().Any(element => element.Name.LocalName == "channel"))
            throw new NzbIndexerException(new("indexer_invalid_feed"), I18n.Diagnostic("The answer does not contain a Newznab search feed. Check the API address.", "609071de1850"));
        return document;
    }

    private static async Task<SearchHit[]> Radarr(Service service, HttpClient http, Uri uri, string query, CancellationToken token)
    {
        var endpoint = Query(Child(uri, "api/v3/movie/lookup"), ("term", query));
        using var json = await JsonGet(http, endpoint, service.Secret, token);
        if(json.RootElement.ValueKind!=JsonValueKind.Array)throw new IOException(I18n.Diagnostic("Radarr did not provide a movie list.", "cc7f4b21aa23"));
        return json.RootElement.EnumerateArray().Take(40).Select(row =>
        {
            var hit=MovieMetadata(service, String(row, "title"), Number(row, "year"), String(row, "imdbId"), Number(row, "tmdbId"));
            return hit==null?null:hit with{CatalogDetails=ArrCard(service,row,hit.MediaIdentity!.Title,hit.MediaDetails().Year,hit.Category,
                hit.MediaIdentity.Imdb??hit.MediaIdentity.Tmdb?.ToString(CultureInfo.InvariantCulture)??"")};
        }).OfType<SearchHit>().ToArray();
    }

    private static async Task<SearchHit[]> Sonarr(Service service, HttpClient http, Uri uri, string query, CancellationToken token)
    {
        const string lookup = "/api/v3/series/lookup";
        var path = uri.AbsolutePath.TrimEnd('/');
        var endpoint = new UriBuilder(uri)
        {
            Path = path.EndsWith(lookup, StringComparison.OrdinalIgnoreCase) ? path : path + lookup, Query = "", Fragment = ""
        }.Uri;
        using var json = await JsonGet(http, Query(endpoint, ("term", query)), service.Secret, token);
        if (json.RootElement.ValueKind != JsonValueKind.Array) throw new IOException(I18n.Diagnostic("Sonarr has not provided a series list.", "56c10e6b8443"));
        return json.RootElement.EnumerateArray().Where(row => row.ValueKind == JsonValueKind.Object).Take(40)
            .Select(row => SeriesMetadata(service, row)).OfType<SearchHit>().ToArray();
    }

    internal static SearchHit? SeriesMetadata(Service service, JsonElement row)
    {
        var title = String(row, "title").Trim();
        if (title.Length is 0 or > 200 || title.Any(char.IsControl)) return null;
        long? year = Number(row, "year"), tmdb = Number(row, "tmdbId"), tvdb = Number(row, "tvdbId");
        int? releaseYear = year is >= 1800 and <= 2200 ? (int)year.Value : null;
        var imdb = Engine.MediaImdbId(String(row, "imdbId"), "movie");
        var category = String(row, "seriesType").Equals("anime", StringComparison.OrdinalIgnoreCase)
            ? ContentCategories.Anime : ContentCategories.Television;
        var identity = new MediaIdentity(title, "series", releaseYear, imdb, tmdb > 0 ? tmdb : null,
            Tvdb: tvdb > 0 ? tvdb : null);
        var link = imdb ?? (identity.Tvdb is long id ? FormattableString.Invariant($"tvdb:{id}") :
            "metadata:"+TvLibrary.Hash(service.Name+"\n"+title+"\n"+releaseYear));
        return new SearchHit(releaseYear is int knownYear ? $"{title} ({knownYear})" : title, service.Name,
            "metadata", link, ContentCategory: category)
        {
            MediaIdentity = identity,
            Media = new SearchMedia(Year: releaseYear),
            CatalogDetails=ArrCard(service,row,title,releaseYear,category,link.StartsWith("metadata:",StringComparison.Ordinal)?"":link)
        };
    }

    private static async Task<SearchHit[]> Ombi(Service service, HttpClient http, Uri uri, string query, CancellationToken token)
    {
        var endpoint = Child(uri, "api/v1/Search/movie/" + Uri.EscapeDataString(query));
        using var json = await JsonGet(http, endpoint, service.Secret, token, "ApiKey");
        return json.RootElement.EnumerateArray().Take(40).Select(row =>
            MovieMetadata(service, String(row, "title"), Number(row, "year"), String(row, "imdbId"), Number(row, "theMovieDbId")))
            .OfType<SearchHit>().ToArray();
    }

    private static async Task<SearchHit[]> CouchPotato(Service service, HttpClient http, Uri uri, string query, CancellationToken token)
    {
        if (service.Secret.Length == 0) throw new FormatException(I18n.Diagnostic("CouchPotato requires an API key.", "36f83e567e59"));
        var endpoint = Child(uri, "api/" + Uri.EscapeDataString(service.Secret) + "/movie.list");
        using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
        request.Options.Set(Transport.NoRedirect, true);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        using var json = JsonDocument.Parse(await Body(response, token));
        if (!json.RootElement.TryGetProperty("movies", out var movies)) throw new IOException(I18n.Diagnostic("CouchPotato has not provided a movie list.", "033f7f99bc48"));
        return movies.EnumerateArray().Where(movie => String(movie, "title").Contains(query, StringComparison.OrdinalIgnoreCase))
            .Take(40).Select(movie =>
            {
                movie.TryGetProperty("info", out var info);
                return MovieMetadata(service, String(movie, "title"), Number(info, "year"), String(info, "imdb"), null);
            }).OfType<SearchHit>().ToArray();
    }

    internal static SearchHit? MovieMetadata(Service service, string title, long? year, string? imdb, long? tmdb)
    {
        title = title.Trim();
        if (title.Length is 0 or > 200 || title.Any(char.IsControl)) return null;
        int? releaseYear = year is >= 1800 and <= 2200 ? (int)year.Value : null;
        var imdbId = Engine.MediaImdbId(imdb, "movie");
        var identity = new MediaIdentity(title, "movie", releaseYear, imdbId, tmdb > 0 ? tmdb : null);
        string reference=imdbId??(identity.Tmdb is long id?FormattableString.Invariant($"tmdb:{id}"):
            "metadata:"+TvLibrary.Hash(service.Name+"\n"+title+"\n"+releaseYear));
        return new SearchHit(releaseYear is int knownYear ? $"{title} ({knownYear})" : title, service.Name,
            "metadata", reference, ContentCategory: ContentCategories.Movies)
        {
            MediaIdentity = identity,
            Media = new SearchMedia(Year: releaseYear),
            CatalogDetails=new(Title:title,Year:releaseYear?.ToString(CultureInfo.InvariantCulture)??"",Credit:service.Name,
                Section:ContentCategories.Movies,Identifier:reference.StartsWith("metadata:",StringComparison.Ordinal)?"":reference)
        };
    }

    private static async Task<SearchHit[]> Stremio(Service service, HttpClient http, Uri uri, string query, CancellationToken token)
    {
        var kind = query.Contains(':') ? "series" : "movie";
        if (Engine.MediaImdbId(query, kind) is not { } id) return [];
        var baseAddress = uri.AbsoluteUri.EndsWith("/manifest.json", StringComparison.OrdinalIgnoreCase)
            ? new Uri(uri, ".") : uri;
        using var request = new HttpRequestMessage(HttpMethod.Get, Child(baseAddress, $"stream/{kind}/{id}.json"));
        request.Options.Set(Transport.NoRedirect, true);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        using var json = JsonDocument.Parse(await Body(response, token));
        if (!json.RootElement.TryGetProperty("streams", out var streams)) return [];
        return streams.EnumerateArray().Take(80).Select(row =>
        {
            var hash = String(row, "infoHash");
            var link = String(row, "url");
            if (link.Length == 0 && ValidHash(hash))
            {
                link = "magnet:?xt=urn:btih:" + hash;
                if (row.TryGetProperty("sources", out var trackers) && trackers.ValueKind == JsonValueKind.Array)
                    foreach (var item in trackers.EnumerateArray().Take(16))
                        if (item.GetString() is string source && source.StartsWith("tracker:", StringComparison.Ordinal))
                            link += "&tr=" + Uri.EscapeDataString(source[8..]);
            }
            var name = String(row, "title");
            if (name.Length == 0) name = String(row, "name");
            return new SearchHit(name.Length == 0 ? query : name, service.Name,
                link.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase) ? "torrent" : "http", link, InfoHash: hash);
        }).Where(hit => DownloadLink(hit.Link, hit.Kind)).ToArray();
    }

    private static async Task<SearchHit[]> Qbit(Service service, Uri uri, string query, CancellationToken token,
        string? plugin, string? category)
    {
        // Plugin code runs only inside the already configured qBittorrent client.
        using var http = await QbitClient(service, uri, token);
        return await SearchQbit(service, http, uri, query, token, plugin, category);
    }

    internal static async Task<SearchHit[]> SearchQbit(Service service, HttpClient http, Uri uri, string query,
        CancellationToken token, string? plugin, string? category)
    {
        if (plugin is not null)
        {
            var entry = (await QbitPlugins(http, uri, token)).SingleOrDefault(item => item.Id == plugin && item.Enabled)
                ?? throw new IOException(I18n.Diagnostic("The qBittorrent search plugin is not activated or has been removed.", "7b520d2784dd"));
            if (category is not (null or "all") && !entry.Categories.Any(option => option.Id == category))
                throw new FormatException(I18n.Diagnostic("The search plugin does not offer this category.", "1af5867e3cfd"));
        }
        else if (category is not (null or "all")) throw new FormatException(I18n.Diagnostic("For a category, select a search plugin first.", "5d5b41e6d642"));
        using var start = await PostForm(http, Child(uri, "api/v2/search/start"), token,
            ("pattern", query), ("plugins", plugin ?? "enabled"), ("category", category ?? "all"));
        using var marker = JsonDocument.Parse(await Body(start, token));
        var id = marker.RootElement.GetProperty("id").GetInt32().ToString(CultureInfo.InvariantCulture);
        try
        {
            for (int i = 0; i < 20; i++)
            {
                using var status = JsonDocument.Parse(await Get(http, Query(Child(uri, "api/v2/search/status"), ("id", id)), token));
                if (status.RootElement.ValueKind != JsonValueKind.Array || !status.RootElement.EnumerateArray()
                    .Any(row => String(row, "status").Equals("Running", StringComparison.OrdinalIgnoreCase))) break;
                await Task.Delay(500, token);
            }
            using var result = JsonDocument.Parse(await Get(http, Query(Child(uri, "api/v2/search/results"),
                ("id", id), ("limit", "80"), ("offset", "0")), token));
            return result.RootElement.GetProperty("results").EnumerateArray().Take(80).Select(row =>
                new SearchHit(String(row, "fileName"), service.Name, "torrent", String(row, "fileUrl"),
                    Number(row, "fileSize"), SearchCount(Number(row, "nbSeeders")), Leechers: SearchCount(Number(row, "nbLeechers"))))
                .Where(hit => DownloadLink(hit.Link, hit.Kind)).ToArray();
        }
        finally
        {
            await Cleanup("stop");
            await Cleanup("delete");

            async Task Cleanup(string action)
            {
                try
                {
                    using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    using var response = await PostForm(http, Child(uri, $"api/v2/search/{action}"), cleanup.Token, ("id", id));
                    response.EnsureSuccessStatusCode();
                }
                catch (Exception e) when (e is IOException or HttpRequestException or OperationCanceledException) { }
            }
        }
    }

    internal static async Task<object> SubmitTorrent(Service service, string link, CancellationToken token, bool paused = false)
    {
        if (!DownloadLink(link, "torrent")) throw new FormatException(I18n.Diagnostic("Invalid magnetic or torrent link.", "76829b3e1536"));
        var uri = Url(service.Url);
        using var http = await QbitClient(service, uri, token);
        return await SubmitQbitTorrent(service, http, uri, link, token, paused);
    }

    internal static async Task<object> SubmitQbitTorrent(Service service, HttpClient http, Uri uri, string link,
        CancellationToken token, bool paused)
    {
        (string, string)[] parameters = paused ? [("urls", link), ("paused", "true"), ("stopped", "true")] : [("urls", link)];
        using var result = await PostForm(http, Child(uri, "api/v2/torrents/add"), token, parameters);
        if (result.StatusCode == HttpStatusCode.Conflict)
            throw new TorrentClientException("torrent_handoff_conflict",
                "qBittorrent reports a conflict (HTTP 409).");
        if (result.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new TorrentClientException("torrent_client_access_denied", I18n.Diagnostic("qBittorrent has refused access to the queue.", "91d2221d7041"));

        byte[] data = await Body(result, token);
        if (Encoding.UTF8.GetString(data).Trim() == "Ok.") return new TorrentHandoffReceipt(service.Name, true, paused);
        try
        {
            // The current WebUI reports per-link counters. A pending URL is not a confirmed torrent.
            using var json = JsonDocument.Parse(data);
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw InvalidReceipt();
            int Count(string key) => root.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number &&
                value.TryGetInt32(out int count) && count is 0 or 1 ? count : throw InvalidReceipt();
            var success = Count("success_count");
            var pending = Count("pending_count");
            var failed = Count("failure_count");
            if (success + pending + failed != 1) throw InvalidReceipt();
            if (failed == 1)
                throw new TorrentClientException("torrent_handoff_rejected", I18n.Diagnostic("qBittorrent has rejected the torrent.", "f18e1d935693"));
            if (!root.TryGetProperty("added_torrent_ids", out var ids) || ids.ValueKind != JsonValueKind.Array ||
                ids.GetArrayLength() != success) throw InvalidReceipt();
            if (pending == 1) return new TorrentHandoffReceipt(service.Name, false, paused, Pending: true);

            if (ids[0].ValueKind != JsonValueKind.String || ids[0].GetString() is not { Length: 40 or 64 } id ||
                !id.All(char.IsAsciiHexDigit)) throw InvalidReceipt();
            if (link.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase) &&
                !Torrent.PrefersV2(link) && !id.Equals(Torrent.MagnetId(link), StringComparison.OrdinalIgnoreCase))
                throw InvalidReceipt();
            return new TorrentHandoffReceipt(service.Name, true, paused, id.ToLowerInvariant());
        }
        catch (JsonException) { throw InvalidReceipt(); }

        static TorrentClientException InvalidReceipt() => new("torrent_handoff_unconfirmed",
            "qBittorrent did not clearly confirm the handover. Check the queue before trying again.");
    }

    private static async Task<HttpClient> QbitClient(Service service, Uri uri, CancellationToken token)
    {
        if (!Local(uri)) throw new FormatException(I18n.Diagnostic("The qBittorrent WebUI must run locally.", "87e5b642af10"));
        OfflineTestGuard.RequireLive();
        var cookies = new CookieContainer();
        var http = new HttpClient(new SocketsHttpHandler
            { UseProxy = false, AllowAutoRedirect = false, UseCookies = true, CookieContainer = cookies });
        try
        {
            http.DefaultRequestHeaders.Referrer = uri;
            if (service.User.Length == 0) return http;
            using var login = await PostForm(http, Child(uri, "api/v2/auth/login"), token,
                ("username", service.User), ("password", service.Secret));
            var accepted = login.StatusCode switch
            {
                HttpStatusCode.NoContent => cookies.GetCookies(Child(uri, "api/v2/")).Cast<Cookie>()
                    .Any(cookie => !cookie.Expired && cookie.Value.Length > 0 &&
                        (cookie.Name == "SID" || cookie.Name.StartsWith("QBT_SID_", StringComparison.Ordinal))),
                HttpStatusCode.OK => Encoding.UTF8.GetString(await Body(login, token)).Trim() == "Ok.",
                _ => false
            };
            if (!accepted)
                throw new TorrentClientException("torrent_client_auth_rejected",
                    $"qBittorrent did not confirm the application (HTTP) {(int)login.StatusCode}).");
            return http;
        }
        catch { http.Dispose(); throw; }
    }

    internal static SearchHit[] ParseFeed(byte[] data, Service service, Uri source)
    {
        var document = service.Kind == "newznab" ? ReadNewznabFeed(data) : ReadXml(data);
        if (document.Root?.Name.LocalName == "error")
            throw new IOException(I18n.Diagnostic("The indexer has rejected the request. Check API keys and search access.", "7ba11ca6dded"));
        var kind = service.Kind == "newznab" ? "nzb" : "torrent";
        string Attr(XElement item, string name) => item.Elements().FirstOrDefault(element =>
            element.Name.LocalName == "attr" && (string?)element.Attribute("name") == name)?.Attribute("value")?.Value ?? "";
        var rss = service.Kind == "torrent-rss";
        return document.Descendants().Where(element => element.Name.LocalName == "item" || rss && element.Name.LocalName == "entry")
            .Take(rss ? 500 : 80)
            .Select(item =>
            {
                var enclosure = item.Elements().FirstOrDefault(element => element.Name.LocalName == "enclosure");
                enclosure ??= rss ? item.Elements().FirstOrDefault(element =>
                    element.Name.LocalName == "link" && (string?)element.Attribute("rel") == "enclosure") : null;
                var link = (string?)enclosure?.Attribute("url") ?? (string?)enclosure?.Attribute("href") ?? item.Elements().FirstOrDefault(element =>
                    element.Name.LocalName == "link")?.Value ?? "";
                if (kind == "torrent" && Attr(item, "magneturl") is { Length: > 0 } magnet)
                    link = magnet;
                // A root-relative feed enclosure is an HTTP reference even on Unix,
                // where UriKind.Absolute would otherwise treat it as a local file.
                if (link.Length > 0 && (link.StartsWith('/') || !Uri.TryCreate(link, UriKind.Absolute, out _)))
                    link = new Uri(source, link).AbsoluteUri;
                if (rss && !link.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase) &&
                    !(Uri.TryCreate(link, UriKind.Absolute, out var torrent) && torrent.AbsolutePath.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase)) &&
                    !string.Equals((string?)enclosure?.Attribute("type"), "application/x-bittorrent", StringComparison.OrdinalIgnoreCase))
                    link = "";
                var title = item.Elements().FirstOrDefault(element => element.Name.LocalName == "title")?.Value?.Trim() ?? "";
                var size = (string?)enclosure?.Attribute("length") ?? Attr(item, "size");
                var category = rss ? null : ContentCategories.FromIndexerCodes(item.Elements()
                    .Where(element => element.Name.LocalName == "category" ||
                        element.Name.LocalName == "attr" && (string?)element.Attribute("name") == "category")
                    .Select(element => (element.Name.LocalName == "attr" ? (string?)element.Attribute("value") : element.Value)?.Trim())
                    .Select(value => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int code) ? code : 0));
                var media = SearchMedia.FromRelease(title, name => name is "language" or "subs"
                    ? string.Join(',', item.Elements().Where(element => element.Name.LocalName == "attr" &&
                        (string?)element.Attribute("name") == name).Select(element => (string?)element.Attribute("value")).Take(16))
                    : Attr(item, name));
                return new SearchHit(title, service.Name, kind, link,
                    long.TryParse(size, out var length) && length >= 0 ? length : null,
                    int.TryParse(Attr(item, "seeders"), out var seeders) && seeders >= 0 ? seeders : null,
                    Attr(item, "infohash"), int.TryParse(Attr(item, "peers"), out var leechers) && leechers >= 0
                        ? leechers : null, category) { Media = media.HasDetails ? media : null,
                        CatalogDetails=TheaterCatalog.FromFeed(item,service.Name) };
            })
            .Where(hit => hit.Title.Length > 0 && DownloadLink(hit.Link, hit.Kind)).ToArray();
    }

    private static int? SearchCount(long? value) => value is >= 0 and <= int.MaxValue ? (int)value.Value : null;

    internal static bool ValidHash(string value) => value.Length == 40 && value.All(Uri.IsHexDigit);

    internal static bool DownloadLink(string link, string kind)
    {
        try
        {
            if (kind == "torrent" && link.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
            {
                _ = Torrent.MagnetId(link);
                return true;
            }
            _ = Engine.WebUrl(link);
            return true;
        }
        catch (FormatException) { return false; }
    }

    internal static XDocument ReadXml(byte[] bytes)
    {
        using var input = new MemoryStream(bytes);
        using var xml = XmlReader.Create(input, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, MaxCharactersInDocument = 8 * 1024 * 1024,
            MaxCharactersFromEntities = 1024
        });
        return XDocument.Load(xml);
    }

    internal static void CheckNzb(byte[] bytes)
    {
        var doc = ReadXml(bytes);
        if (doc.Root?.Name.LocalName != "nzb" || !doc.Root.Elements().Any(element => element.Name.LocalName == "file"))
            throw new FormatException(I18n.Diagnostic("The hit does not contain a valid NZB file.", "b72a4de79414"));
    }

    internal static string NzbFileName(string name)
    {
        var file = Engine.SanitizeFileName(name);
        return file.EndsWith(".nzb", StringComparison.OrdinalIgnoreCase) ? file : file + ".nzb";
    }

    internal static async Task<string> Unrestrict(Service service, HttpClient http, string link, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, service.Kind == "real-debrid"
            ? "https://api.real-debrid.com/rest/1.0/unrestrict/link" : "https://api.alldebrid.com/v4/link/unlock");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", service.Secret);
        request.Content = new FormUrlEncodedContent([new("link", link)]);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        using var json = JsonDocument.Parse(await Body(response, token));
        var result = service.Kind == "real-debrid" ? String(json.RootElement, "download") :
            json.RootElement.TryGetProperty("data", out var data) ? String(data, "link") : "";
        if (!DownloadLink(result, "http")) throw new IOException(I18n.Diagnostic("The Debrid service did not provide a direct download link.", "3e9a35c2831d"));
        return result;
    }

    internal static async Task<byte[]> Get(HttpClient http, Uri uri, CancellationToken token)
    {
        using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token);
        return await Body(response, token);
    }

    private static async Task<JsonDocument> JsonGet(HttpClient http, Uri uri, string key, CancellationToken token, string name = "X-Api-Key")
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        if (key.Length > 0)
        {
            request.Headers.TryAddWithoutValidation(name, key);
            request.Options.Set(Transport.NoRedirect, true);
        }
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        return JsonDocument.Parse(await Body(response, token));
    }

    private static async Task<byte[]> Body(HttpResponseMessage response, CancellationToken token)
    {
        if (!response.IsSuccessStatusCode) throw new IOException($"{I18n.Diagnostic("Service reports HTTP", "dc332340ac35")} {(int)response.StatusCode}.");
        await using var stream = await response.Content.ReadAsStreamAsync(token);
        return await Torrent.ReadBounded(stream, 4 * 1024 * 1024, token);
    }

    private static Task<HttpResponseMessage> PostForm(HttpClient http, Uri uri, CancellationToken token,
        params (string Key, string Value)[] pairs) =>
        http.PostAsync(uri, new FormUrlEncodedContent(pairs.Select(pair => new KeyValuePair<string, string>(pair.Key, pair.Value))), token);

    private static string String(JsonElement element, string key) => element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";

    private static long? Number(JsonElement element, string key) => element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number)
        ? number : null;
}
