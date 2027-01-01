using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace MultiTunnelDL.Core;

public sealed record QbitWikiPlugin(string Id, string Name, string Website, string Author, string Version,
    string Updated, string? Script, string Notes, bool Public);
public sealed record QbitWikiProbe(string Id, string Name, string Endpoint, int? HttpStatus, string Outcome,
    double ElapsedMs, string? RedirectHost = null);
public sealed record QbitWikiRouteReport(string Route, string Name, string Protocol, string? Country,
    string GeoStatus, QbitWikiProbe[] Results);

public sealed partial class Engine
{
    public const string QbitWikiPage = "https://github.com/qbittorrent/search-plugins/wiki/Unofficial-search-plugins";
    private Uri QbitWikiSource => new(GetPluginCatalogOptions().QbitUrl);
    private static readonly Uri QbitWikiGeo = new("https://www.cloudflare.com/cdn-cgi/trace");
    private static readonly Regex WikiLink = new(@"(?<!\[)\[(https?://[^\s\]]+)(?:\s+([^\[\]]+))?", RegexOptions.CultureInvariant);
    private static readonly Regex WikiIcon = new(@"\[\[[^\]]*\]\]", RegexOptions.CultureInvariant);

    public static QbitWikiPlugin[] OfficialQbitPlugins() =>
        new (string Id, string Name, string Site)[]
        {
            ("eztv", "EZTV", "https://eztvx.to/"), ("jackett", "Jackett", "https://github.com/Jackett/Jackett"),
            ("limetorrents", "LimeTorrents", "https://limetorrents.lol/"), ("piratebay", "The Pirate Bay", "https://thepiratebay.org/"),
            ("solidtorrents", "SolidTorrents", "https://solidtorrents.to/"), ("torlock", "Torlock", "https://www.torlock.com/"),
            ("torrentproject", "TorrentProject", "https://torrentproject2.com/"), ("torrentscsv", "Torrents CSV", "https://torrents-csv.com/")
        }.Select(entry => new QbitWikiPlugin("official-" + entry.Id, entry.Name, entry.Site, "qBittorrent", "", "",
            $"https://raw.githubusercontent.com/qbittorrent/search-plugins/master/nova3/engines/{entry.Id}.py",
            "Official plugin in the qBittorrent repository.", true)).ToArray();

    public static QbitWikiPlugin[] BundledQbitCatalog()
    {
        using var stream = typeof(Engine).Assembly.GetManifestResourceStream("QbitCommunityCatalog.json")
            ?? throw new IOException(I18n.Diagnostic("The supplied search plugin catalogue is missing.", "92270910859c"));
        return System.Text.Json.JsonSerializer.Deserialize<QbitWikiPlugin[]>(stream, Storage.Json) ?? [];
    }

    public static QbitWikiPlugin[] DefaultQbitPluginCatalog() =>
        OfficialQbitPlugins().Concat(BundledQbitCatalog()).DistinctBy(entry => entry.Id, StringComparer.OrdinalIgnoreCase).ToArray();

    public QbitWikiPlugin[] LocalQbitPluginCatalog() => ApplyQbitPluginSources(DefaultQbitPluginCatalog());

    public QbitWikiPlugin[] ApplyQbitPluginSources(IEnumerable<QbitWikiPlugin> entries)
    {
        Dictionary<string, string> sources;
        lock (gate) sources = state.BundledQbitPluginSources;
        return entries.Select(entry => sources.TryGetValue(entry.Id, out var script) ? entry with { Script = script } : entry).ToArray();
    }

    public void SetBundledQbitPluginSource(string id, string? address)
    {
        var entry = DefaultQbitPluginCatalog().FirstOrDefault(plugin => plugin.Id == id)
            ?? throw new FormatException(I18n.Diagnostic("This search plugin is not part of the supplied qBittorrent catalogue.", "1eed77b134f2"));
        string? script = address is null ? null : (WikiPluginScript(address.Trim())?.AbsoluteUri ??
            throw new FormatException(I18n.Diagnostic("Specify a supported GitHub or Gist address of a Python file.", "66efd0f35c3d")));
        if (script == WikiPluginScript(entry.Script)?.AbsoluteUri) script = null;
        lock (gate)
        {
            var previous = state.BundledQbitPluginSources;
            state.BundledQbitPluginSources = new(previous, StringComparer.OrdinalIgnoreCase);
            if (script is null) state.BundledQbitPluginSources.Remove(id);
            else state.BundledQbitPluginSources[id] = script;
            try { Storage.Save(state); }
            catch { state.BundledQbitPluginSources = previous; throw; }
        }
    }

    public static bool QbitPluginCanInstall(QbitWikiPlugin entry) => WikiPluginScript(entry.Script) is not null;

    public static string? QbitCatalogPluginId(QbitWikiPlugin entry) => WikiPluginScript(entry.Script) is { } source
        ? Path.GetFileNameWithoutExtension(source.AbsolutePath) : null;

    private static Uri? WikiPluginScript(string? link)
    {
        if (!Uri.TryCreate(link, UriKind.Absolute, out var uri) || uri.Scheme != "https" || !uri.IsDefaultPort ||
            uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
            !uri.AbsolutePath.EndsWith(".py", StringComparison.OrdinalIgnoreCase)) return null;
        if (uri.IdnHost == "github.com" && uri.Segments.Length >= 6 && uri.Segments[3] is "raw/" or "blob/")
            return new Uri("https://raw.githubusercontent.com/" + uri.Segments[1] + uri.Segments[2] +
                string.Concat(uri.Segments.Skip(4)));
        return uri.IdnHost is "raw.githubusercontent.com" or "gist.githubusercontent.com" ? uri : null;
    }

    public async Task<TorrentClientPlugin> InstallQbitCatalogPlugin(string serviceName, QbitWikiPlugin entry, CancellationToken token)
    {
        var source = WikiPluginScript(entry.Script) ?? throw new FormatException(I18n.Diagnostic("No supported direct Python source link.", "15f3d14144b5"));
        return await InstallQbitSourcePlugin(serviceName, source.AbsoluteUri, token);
    }

    public async Task<TorrentClientPlugin> InstallQbitSourcePlugin(string serviceName, string address, CancellationToken token)
    {
        var source = Services.Url(address.Trim());
        if (source.Scheme != "https" || source.HostNameType != UriHostNameType.Dns || !source.IdnHost.Contains('.') ||
            source.IdnHost.EndsWith(".local", StringComparison.OrdinalIgnoreCase) || source.UserInfo.Length != 0 ||
            source.Query.Length != 0 || source.Fragment.Length != 0 || IsOnion(source.IdnHost) ||
            !source.AbsolutePath.EndsWith(".py", StringComparison.OrdinalIgnoreCase))
            throw new FormatException(I18n.Diagnostic("Provide a public HTTPS address of a Python file without access data.", "c81418b3cdb8"));
        using var permission = UnmanagedNetworkOperation("The external client needs its own secure connection.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(40));
        return await Services.InstallQbitPlugin(GetService(serviceName), source, timeout.Token);
    }

    public Task<QbitWikiPlugin[]> QbitWikiCatalog(string route, CancellationToken token)
    {
        var source = QbitWikiSource;
        return ThroughService(source, async (http, _, ct) =>
        {
            using var request = WikiRequest(source);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            var entries = ParseQbitWiki(Encoding.UTF8.GetString(await Torrent.ReadBounded(stream, 256 * 1024, ct)));
            if (entries.Length == 0) throw new IOException(I18n.Diagnostic("The wiki did not provide any readable plugin entries.", "13d4275f3e37"));
            return entries;
        }, token, requiredRoute: RequireQbitWikiRoute(route).Id, timeLimit: TimeSpan.FromSeconds(15));
    }

    public async Task<QbitWikiRouteReport> ProbeQbitWiki(string route, string? pluginId, CancellationToken token)
    {
        var entries = await QbitWikiCatalog(route, token);
        return await ProbeQbitWiki(entries, route, pluginId, token);
    }

    private Task<QbitWikiRouteReport> ProbeQbitWiki(QbitWikiPlugin[] catalog, string route, string? pluginId, CancellationToken token)
    {
        var selection = catalog.Where(item => item.Public && (pluginId is null || item.Id == pluginId)).ToArray();
        if (selection.Length == 0) throw new FormatException(I18n.Diagnostic("Select a public wiki plugin.", "7619964ed098"));
        var profile = RequireQbitWikiRoute(route);
        return ThroughService(QbitWikiSource, async (http, _, ct) =>
        {
            string? country = null;
            string geoStatus;
            using (var geotime = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                geotime.CancelAfter(TimeSpan.FromSeconds(7));
                try
                {
                    using var request = WikiRequest(QbitWikiGeo);
                    using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, geotime.Token);
                    response.EnsureSuccessStatusCode();
                    await using var stream = await response.Content.ReadAsStreamAsync(geotime.Token);
                    var trace = Encoding.UTF8.GetString(await Torrent.ReadBounded(stream, 8192, geotime.Token));
                    var location = Regex.Match(trace, @"(?m)^loc=([A-Z]{2})\r?$");
                    if (location.Success) country = location.Groups[1].Value;
                    geoStatus = country is null ? "No country code" : "Cloudflare output measured";
                }
                catch (Exception error) when (!ct.IsCancellationRequested &&
                    error is IOException or HttpRequestException or OperationCanceledException)
                { geoStatus = "The country of origin could not be measured"; }
            }
            var results = new QbitWikiProbe[selection.Length];
            await Parallel.ForEachAsync(Enumerable.Range(0, selection.Length),
                new ParallelOptions { MaxDegreeOfParallelism = 5, CancellationToken = ct }, async (index, inner) =>
            {
                results[index] = await ProbeWikiWebsite(http, selection[index], inner);
            });
            return new QbitWikiRouteReport(profile.Id, profile.Name, profile.Type, country, geoStatus, results);
        }, token, requiredRoute: profile.Id, timeLimit: TimeSpan.FromMinutes(4));
    }

    public async Task<object> AuditQbitWiki(string path, string catalogRoute, string[] routes, CancellationToken token)
    {
        if (routes.Length is < 1 or > 16 || routes.Distinct(StringComparer.Ordinal).Count() != routes.Length)
            throw new FormatException(I18n.Diagnostic("Select one to 16 different app routes.", "f1e2ee3fa4cb"));
        var catalog = await QbitWikiCatalog(catalogRoute, token);
        await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        await using var writer = new StreamWriter(file);
        foreach (var route in routes)
        {
            object result;
            try { result = await ProbeQbitWiki(catalog, route, null, token); }
            catch (Exception error) when (!token.IsCancellationRequested &&
                error is IOException or HttpRequestException or OperationCanceledException)
            { result = new { Route = route, Error = error.Message }; }
            await writer.WriteLineAsync(System.Text.Json.JsonSerializer.Serialize(result, Storage.Json).AsMemory(), token);
            await writer.FlushAsync(token);
        }
        return new { path, catalogCount = catalog.Length, publicCount = catalog.Count(item => item.Public), routes = routes.Length };
    }

    private Profile RequireQbitWikiRoute(string route)
    {
        lock (gate)
        {
            if (AppServiceUnderlayReady() &&
                Candidates().OfType<Profile>().FirstOrDefault(item => item.Id == route && IsGopeedRoute(item)) is { } profile)
                return profile;
        }
        throw new IOException(I18n.Diagnostic("The Wiki catalogue requires an active app VPN route.", "ff445c7912bf"));
    }

    private static HttpRequestMessage WikiRequest(Uri target)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, target);
        request.Options.Set(Transport.NoRedirect, true);
        return request;
    }

    private static async Task<QbitWikiProbe> ProbeWikiWebsite(HttpClient client, QbitWikiPlugin plugin, CancellationToken token)
    {
        var time = Stopwatch.StartNew();
        var original = WikiPublicUri(plugin.Website);
        if (original is null)
            return new(plugin.Id, plugin.Name, plugin.Website, null, "No public HTTPS endpoint", 0);
        var target = new UriBuilder(original) { Scheme = "https", Port = -1, Fragment = "" }.Uri;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(7));
        try
        {
            using var request = WikiRequest(target);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            var status = (int)response.StatusCode;
            var location = response.Headers.Location is { } next ? new Uri(target, next).IdnHost : null;
            return new(plugin.Id, plugin.Name, target.AbsoluteUri, status,
                status switch { >= 200 and < 300 => "Starting page accessible", >= 300 and < 400 => "Forwarding",
                    401 or 403 => "Access denied", 429 => "Anfragelimit", _ => "HTTP errors" },
                time.Elapsed.TotalMilliseconds, status is >= 300 and < 400 && location?.Length > 0 ? location : null);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { return new(plugin.Id, plugin.Name, target.AbsoluteUri, null, "Timeout", time.Elapsed.TotalMilliseconds); }
        catch (HttpRequestException error)
        { return new(plugin.Id, plugin.Name, target.AbsoluteUri, null, error.HttpRequestError.ToString(), time.Elapsed.TotalMilliseconds); }
        catch (IOException)
        { return new(plugin.Id, plugin.Name, target.AbsoluteUri, null, "Transportfehler", time.Elapsed.TotalMilliseconds); }
    }

    internal static QbitWikiPlugin[] ParseQbitWiki(string text)
    {
        List<QbitWikiPlugin> results = [];
        var section = false;
        var publicSite = false;
        foreach (var block in Regex.Split(text, @"(?m)(?=^\|-|^== )"))
        {
            if (block.StartsWith("== ", StringComparison.Ordinal))
            {
                publicSite = block.StartsWith("== Plugins for Public Sites", StringComparison.Ordinal);
                section = publicSite || block.StartsWith("== Plugins for Private Sites", StringComparison.Ordinal);
            }
            if (!section || !block.StartsWith("|-", StringComparison.Ordinal)) continue;
            var cells = Regex.Matches(block, @"(?m)^\|(?![-}])[ \t]*([^\r\n]*)");
            if (cells.Count < 4) continue;
            string Cell(int index) => index < cells.Count ? cells[index].Groups[1].Value.Trim() : "";
            var site = WikiLink.Match(WikiIcon.Replace(Cell(0), ""));
            var provider = WikiPublicUri(site.Groups[1].Value);
            if (provider is null) continue;
            var name = WikiText(site.Groups[2].Value, 100);
            if (name.Length == 0) name = provider.IdnHost;
            var author = WikiLink.Match(Cell(1));
            var script = WikiLink.Matches(Cell(4)).Select(match => WikiPublicUri(match.Groups[1].Value))
                .FirstOrDefault(uri => uri is { Scheme: "https" } && uri.AbsolutePath.EndsWith(".py", StringComparison.OrdinalIgnoreCase));
            var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                name + "\n" + provider.AbsoluteUri + "\n" + script?.AbsoluteUri)))[..16].ToLowerInvariant();
            results.Add(new(id, name,
                provider.AbsoluteUri, WikiText(author.Success ? author.Groups[2].Value : Cell(1), 100), WikiText(Cell(2), 32),
                WikiText(Cell(3), 40), script?.AbsoluteUri, WikiText(Cell(5), 220), publicSite));
        }
        return results.DistinctBy(item => item.Id).ToArray();
    }

    private static string WikiText(string text, int limit)
    {
        text = WebUtility.HtmlDecode(Regex.Replace(text.Replace("<br>", " "), "<[^>]*>", "")).Trim();
        return string.Concat(text.Where(ch => !char.IsControl(ch)).Take(limit));
    }

    private static Uri? WikiPublicUri(string text) => Uri.TryCreate(text, UriKind.Absolute, out var uri) &&
        uri.Scheme is "http" or "https" && uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
        uri.HostNameType == UriHostNameType.Dns && uri.IdnHost.TrimEnd('.').Contains('.') &&
        !uri.IdnHost.TrimEnd('.').EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) &&
        !uri.IdnHost.TrimEnd('.').EndsWith(".local", StringComparison.OrdinalIgnoreCase) &&
        !IsOnion(uri.IdnHost) ? uri : null;
}
