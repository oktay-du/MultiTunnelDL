using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace MultiTunnelDL.Core;

public sealed record BtSearchPreview(string Name, string Origin, string Sha256, int Bytes, bool? ExpectedHashMatched);
public sealed record BtSearchBinding(string RouteId, string Sha256, DateTimeOffset ReviewedAt);
public sealed record BtSearchInstall(string? Path, string? RouteId, string? Sha256, string? ReplacesSha256 = null);
public sealed record BtSearchTemplateStatus(string Name, string Origin, BtSearchBinding? Binding);

internal static partial class Services
{
    private const string SearchTerm = "{searchTerms}";

    internal static (string Name, string Template, Uri Endpoint) ReadBtSearch(byte[] data)
    {
        var root = ReadXml(data).Root;
        if (root?.Name.LocalName != "OpenSearchDescription")
            throw new FormatException(I18n.Diagnostic("The BTSearch file does not contain an OpenSearch description.", "0f618535db48"));
        var name = root.Elements().FirstOrDefault(element => element.Name.LocalName == "ShortName")?.Value.Trim();
        if (name is not { Length: > 0 and <= 80 } || name.Any(char.IsControl))
            throw new FormatException(I18n.Diagnostic("The BTSearch file needs a valid name.", "eff94d4d8174"));
        foreach (var entry in root.Elements().Where(element => element.Name.LocalName == "Url"))
        {
            if ((string?)entry.Attribute("template") is not { Length: > 0 and <= 4096 } template) continue;
            if (template.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) template = "https://" + template[7..];
            if (!template.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) continue;
            var expanded = template.Replace(SearchTerm, "multitunnel", StringComparison.Ordinal);
            if (expanded == template || expanded.IndexOfAny(['{', '}']) >= 0 || template.Any(char.IsControl)) continue;
            var authorityEnd = template.IndexOfAny(['/', '?', '#'], 8);
            if (authorityEnd < 0 || template.IndexOf(SearchTerm, StringComparison.Ordinal) < authorityEnd) continue;
            try
            {
                var endpoint = Url(expanded);
                if (IsPublicBtOrigin(endpoint) && endpoint.Fragment.Length == 0)
                    return (name, template, new Uri(endpoint.GetLeftPart(UriPartial.Authority)));
            }
            catch (FormatException) { }
        }
        throw new FormatException("BTSearch requires a public HTTPS search template containing {searchTerms}.");
    }

    internal static async Task<SearchHit[]> SearchBt(Service service, HttpClient http, string query, CancellationToken token)
    {
        var target = Url(service.User.Replace(SearchTerm, Uri.EscapeDataString(query.Trim()), StringComparison.Ordinal));
        if (!IsPublicBtOrigin(target) || target.Fragment.Length != 0 ||
            !target.GetLeftPart(UriPartial.Authority).Equals(new Uri(service.Url).GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase))
            throw new FormatException(I18n.Diagnostic("The BTSearch template points to another server.", "876766ce803f"));
        using var request = new HttpRequestMessage(HttpMethod.Get, target);
        request.Options.Set(Transport.NoRedirect, true);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        var data = await Body(response, token);
        var media = response.Content.Headers.ContentType?.MediaType;
        if (media?.EndsWith("xml", StringComparison.OrdinalIgnoreCase) == true)
            return ParseFeed(data, service with { Kind = "torrent-rss" }, target).Where(hit =>
                Uri.TryCreate(hit.Link, UriKind.Absolute, out var link) && IsBtResult(link)).ToArray();
        return BtSearchLinks(service, target, data);
    }

    internal static SearchHit[] BtSearchLinks(Service service, Uri target, byte[] data) =>
        TorrentAnchors().Matches(Encoding.UTF8.GetString(data)).Select(match =>
        {
            var candidate = WebUtility.HtmlDecode(match.Groups[1].Success ? match.Groups[1].Value :
                match.Groups[2].Success ? match.Groups[2].Value : match.Groups[3].Value).Trim();
            if (!Uri.TryCreate(target, candidate, out var uri) || uri.UserInfo.Length != 0) return null;
            var link = uri.AbsoluteUri;
            if (!IsBtResult(uri) ||
                !(uri.Scheme == "magnet" || uri.Scheme == "https" && uri.AbsolutePath.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase)) ||
                !DownloadLink(link, "torrent")) return null;
            var title = uri.Scheme == "magnet" ? Torrent.DisplayName(link) : Uri.UnescapeDataString(Path.GetFileName(uri.AbsolutePath));
            return new SearchHit(title.Length > 0 ? title : "Torrent", service.Name, "torrent", link);
        }).OfType<SearchHit>().DistinctBy(hit => hit.Link).Take(80).ToArray();

    private static bool IsBtResult(Uri uri) => uri.AbsoluteUri.Length <= 16384 && uri.UserInfo.Length == 0 &&
        (uri.Scheme == "magnet" || IsPublicBtOrigin(uri));

    private static bool IsPublicBtOrigin(Uri uri)
    {
        if (uri.Scheme != "https" || uri.UserInfo.Length != 0 || Local(uri) || Engine.IsOnion(uri.IdnHost) || Engine.IsI2p(uri.IdnHost))
            return false;
        var host = uri.IdnHost.Trim('[', ']').TrimEnd('.');
        if (IPAddress.TryParse(host, out var ip)) return Engine.IsPublicTrackerAddress(ip);
        return uri.HostNameType == UriHostNameType.Dns && host.Contains('.') &&
            !host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) && !host.EndsWith(".local", StringComparison.OrdinalIgnoreCase);
    }

    [GeneratedRegex("""<a\s[^>]*?\bhref\s*=\s*(?:"([^"]*)"|'([^']*)'|([^\s>]+))""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex TorrentAnchors();
}

public sealed partial class Engine
{
    private sealed record ReviewedBtSearch(BtSearchPreview Preview, string Template, Uri Endpoint);

    public static async Task<BtSearchPreview> PreviewBtSearch(string path, string? expectedSha256, CancellationToken token) =>
        (await ReadReviewedBtSearch(path, expectedSha256, token)).Preview;

    public async Task<ServiceView> ImportBtSearch(string path, CancellationToken token, string? expectedSha256 = null)
    {
        var package = await ReadReviewedBtSearch(path, expectedSha256, token);
        return StoreBtSearch(package.Preview.Name, package.Template, package.Endpoint);
    }

    public async Task<BtSearchTemplateStatus> InstallReviewedBtSearch(BtSearchInstall request, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(request.RouteId) || request.RouteId == DirectRoute || request.RouteId == LauncherWindowsVpn)
            throw new FormatException(I18n.Diagnostic("Choose a fixed app VPN route for this search template.", "207bdce23b14"));
        if (request.Path is null) throw new FormatException(I18n.Diagnostic("Select a local search template.", "ef588fffdf98"));
        if (request.Sha256 is null) throw new FormatException("Enter the expected SHA-256 checksum of the search template.");
        var package = await ReadReviewedBtSearch(request.Path, request.Sha256, token);
        var binding = new BtSearchBinding(request.RouteId, package.Preview.Sha256, DateTimeOffset.UtcNow);
        var previousSha256 = request.ReplacesSha256 is null ? null : BtSearchDigest(request.ReplacesSha256);
        lock (gate)
        {
            token.ThrowIfCancellationRequested();
            if (!BtSearchRoutes().Any(choice => choice.Id == request.RouteId))
                throw new FormatException(I18n.Diagnostic("The selected app VPN route is not available for this search template.", "249b7f256d16"));
            int index = state.Services.FindIndex(service => service.Name.Equals(package.Preview.Name, StringComparison.OrdinalIgnoreCase));
            var previous = index >= 0 ? state.Services[index] : null;
            if (previous is not null &&
                (previous.Kind != "btsearch" || previous.Url != package.Endpoint.AbsoluteUri ||
                 previous.BtSearch is { } reviewed && reviewed.RouteId != binding.RouteId))
                throw new FormatException(I18n.Diagnostic("Another service, destination server or route uses this name.", "bd4f76788ea9"));
            if (previous?.BtSearch is { } current && current.Sha256 == binding.Sha256)
                return new(previous.Name, previous.Url, current);
            if (previous?.BtSearch?.Sha256 != previousSha256 ||
                previous is { BtSearch: null } && previous.User != package.Template)
                throw new FormatException(I18n.Diagnostic("The current stored SHA-256 value is required for the update.", "2abcbdb04f88"));

            var service = new Service(previous?.Name ?? package.Preview.Name, "btsearch", package.Endpoint.AbsoluteUri, "", package.Template)
            {
                BtSearch = binding
            };
            if (index >= 0) state.Services[index] = service;
            else state.Services.Add(service);
            try { Storage.Save(state); }
            catch
            {
                if (index >= 0) state.Services[index] = previous!;
                else state.Services.Remove(service);
                throw;
            }
            return new(service.Name, service.Url, binding);
        }
    }

    public RouteServiceChoice[] BtSearchRoutes()
    {
        lock (gate) return BtSearchRoutes(state);
    }

    internal static RouteServiceChoice[] SavedBtSearchRoutes() => BtSearchRoutes(Storage.Read());

    private static RouteServiceChoice[] BtSearchRoutes(State state) => state.Profiles
        .Where(profile => profile.Enabled && (profile.Type.Contains('/') || profile.Type == Transport.ChainProfileType) &&
            profile.Id != DirectRoute && IsGopeedRoute(profile) && IsLauncherProtocol(profile))
        .Select(profile => new RouteServiceChoice(profile.Id, profile.Name)).ToArray();

    public BtSearchTemplateStatus[] BtSearchTemplates()
    {
        lock (gate) return BtSearchTemplates(state);
    }

    internal static BtSearchTemplateStatus[] SavedBtSearchTemplates() => BtSearchTemplates(Storage.Read());

    private static BtSearchTemplateStatus[] BtSearchTemplates(State state) => state.Services
        .Where(service => service.Kind == "btsearch")
        .Select(service => new BtSearchTemplateStatus(service.Name, service.Url, service.BtSearch)).ToArray();

    private static async Task<ReviewedBtSearch> ReadReviewedBtSearch(string path, string? expectedSha256, CancellationToken token)
    {
        var expected = expectedSha256 is null ? null : BtSearchDigest(expectedSha256);
        await using var file = LocalShareFiles.Open(path);
        var bytes = await Torrent.ReadBounded(file, 64 * 1024, token, "The search template may contain up to 64 KiB.");
        string digest = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        if (expected is not null && digest != expected)
            throw new FormatException(I18n.Diagnostic("The search template has a different SHA-256 checksum than expected.", "f6135bd83962"));
        var (name, template, endpoint) = Services.ReadBtSearch(bytes);
        return new(new(name, endpoint.AbsoluteUri, digest, bytes.Length, expected is null ? null : true), template, endpoint);
    }

    private static string BtSearchDigest(string value)
    {
        var clean = value.Trim();
        if (clean.Length != 64 || !clean.All(char.IsAsciiHexDigit))
            throw new FormatException(I18n.Diagnostic("Enter a 64 hexadecimal SHA-256 checksum.", "c1dbaac1ce9d"));
        return clean.ToLowerInvariant();
    }

    public ServiceView ImportClassicSearchEngine(string entry)
    {
        var fields = entry.Split('|', 2, StringSplitOptions.TrimEntries);
        if (fields is not [var label, var url] || label.Length == 0 || url.Length == 0 || entry.Length > 4200)
            throw new FormatException("Suchanbieter im Format Name|URL eingeben.");
        url = url.Replace("%s", "{searchTerms}", StringComparison.Ordinal);
        if (!url.Contains("{searchTerms}", StringComparison.Ordinal)) url += "{searchTerms}";
        var xml = new System.Xml.Linq.XElement("OpenSearchDescription",
            new System.Xml.Linq.XElement("ShortName", label),
            new System.Xml.Linq.XElement("Url", new System.Xml.Linq.XAttribute("template", url)));
        var (name, template, endpoint) = Services.ReadBtSearch(Encoding.UTF8.GetBytes(xml.ToString()));
        return StoreBtSearch(name, template, endpoint);
    }

    private ServiceView StoreBtSearch(string name, string template, Uri endpoint)
    {
        lock (gate)
        {
            var existing = state.Services.FirstOrDefault(item => item.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (existing is not null && (existing.Kind != "btsearch" || existing.User != template))
                throw new FormatException(I18n.Diagnostic("Another search service already uses this name.", "1118222575f3"));
            if (existing is null)
            {
                var service = new Service(name, "btsearch", endpoint.AbsoluteUri, "", template);
                state.Services.Add(service);
                try { Storage.Save(state); }
                catch { state.Services.Remove(service); throw; }
            }
        }
        return new(name, "btsearch", endpoint.AbsoluteUri, false);
    }

    private async Task<SearchResults> SearchBt(Service service, Uri endpoint, string query, CancellationToken token)
    {
        await EnsureContainerAppRoute(token);
        string route;
        lock (gate) route = service.BtSearch?.RouteId ?? AppWebRoute();
        return await ThroughService(endpoint, async (http, used, ct) =>
        {
            var hits = await Services.SearchBt(service, http, query, ct);
            return new SearchResults(hits, []) { Connection = new("native-template", used, endpoint.IdnHost, service.BtSearch?.Sha256) };
        }, token, requiredRoute: route);
    }

    private async Task EnsureContainerAppRoute(CancellationToken token)
    {
        lock (gate)
        {
            if (!AppServiceUnderlayReady())
                throw new IOException(I18n.Diagnostic("Access requires the app VPN via the protected Windows VPN path or the connection fixer.", "3cec6013b793"));
        }
        await AwaitLauncherReadiness(token);
    }
}
