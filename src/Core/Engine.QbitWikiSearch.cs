using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    public static bool QbitWikiSearchAvailable(QbitWikiPlugin entry) => entry.Public &&
        Uri.TryCreate(entry.Website, UriKind.Absolute, out var website) &&
        website.IdnHost is "archive.org" or "academictorrents.com";

    public async Task<SearchResults> SearchQbitWiki(string route, string site, string term, CancellationToken token)
    {
        var uri = WikiPublicUri(site);
        if (uri?.IdnHost is not ("archive.org" or "academictorrents.com"))
            throw new FormatException(I18n.Diagnostic("For this wiki provider, an app route search has not yet been set up.", "0b3864a6d19d"));
        term = term.Trim().Trim('"').Trim();
        if (term.Length is < 1 or > 200 || term.Any(char.IsControl))
            throw new FormatException(I18n.Diagnostic("Search term must be 1 to 200 characters long.", "a95c4b1150ce"));
        var hits = uri.IdnHost == "archive.org" ?
            await SearchArchiveWiki(route, term, token) : await SearchAcademicWiki(route, term, token);
        return new(hits, []);
    }

    private async Task<SearchHit[]> SearchArchiveWiki(string route, string term, CancellationToken token)
    {
        var phrase = Regex.Replace(term, @"[^\p{L}\p{N}\s.-]+", " ").Trim();
        if (phrase.Length == 0) return [];
        var query = Uri.EscapeDataString($"title:\"{phrase}\" AND format:\"Archive BitTorrent\"");
        var endpoint = new Uri("https://archive.org/advancedsearch.php?q=" + query +
            "&fl%5B%5D=identifier&fl%5B%5D=title&fl%5B%5D=item_size&fl[]=mediatype&fl[]=description&fl[]=creator&fl[]=year&fl[]=subject&sort%5B%5D=downloads+desc&rows=40&output=json");
        using var json = JsonDocument.Parse(await ReadQbitSearch(endpoint, route, 4 * 1024 * 1024, token));
        if (!json.RootElement.TryGetProperty("response", out var response) || !response.TryGetProperty("docs", out var docs) ||
            docs.ValueKind != JsonValueKind.Array)
            throw new IOException(I18n.Diagnostic("Internet Archive did not provide a readable hit list.", "1ba546d0aaaa"));
        var hits = new List<SearchHit>();
        foreach (var item in docs.EnumerateArray().Take(40))
        {
            if (!item.TryGetProperty("identifier", out var field) || field.ValueKind != JsonValueKind.String ||
                field.GetString() is not { } identifier || !Regex.IsMatch(identifier, @"\A[A-Za-z0-9_.-]{1,150}\z") ||
                identifier is "." or "..")
                continue;
            var title = item.TryGetProperty("title", out var name) && name.ValueKind == JsonValueKind.String
                ? name.GetString() ?? identifier : identifier;
            var size = item.TryGetProperty("item_size", out var bytes) ? ParseWikiSearchSize(bytes.ToString()) : null;
            var detail=TheaterCatalog.Archive(item,identifier);
            hits.Add(new(title, "Internet Archive", "torrent", $"https://archive.org/download/{identifier}/{identifier}_archive.torrent",size,
                ContentCategory:detail.Section){CatalogDetails=detail});
        }
        return [.. hits];
    }

    private async Task<SearchHit[]> SearchAcademicWiki(string route, string term, CancellationToken token)
    {
        var data = await ReadQbitSearch(new("https://academictorrents.com/database.xml"), route, 16 * 1024 * 1024, token);
        using var input = new MemoryStream(data, writable: false);
        using var reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        var xml = XDocument.Load(reader);
        return xml.Descendants("item").Where(item => (item.Element("title")?.Value ?? "").Contains(term, StringComparison.OrdinalIgnoreCase) ||
                (item.Element("description")?.Value ?? "").Contains(term, StringComparison.OrdinalIgnoreCase))
            .Select(item => (Info:TheaterCatalog.FromFeed(item,"Academic Torrents"),Hash: item.Element("infohash")?.Value, Title: item.Element("title")?.Value, Size: item.Element("size")?.Value))
            .Where(item => item.Hash is { Length: 40 } && item.Hash.All(char.IsAsciiHexDigit) && !string.IsNullOrWhiteSpace(item.Title))
            .Take(40).Select(item => new SearchHit(item.Title!, "Academic Torrents", "torrent",
                $"https://academictorrents.com/download/{item.Hash}.torrent", ParseWikiSearchSize(item.Size), InfoHash: item.Hash){CatalogDetails=item.Info}).ToArray();
    }

    private static long? ParseWikiSearchSize(string? value) =>
        long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long size) && size > 0 ? size : null;

    private Task<byte[]> ReadQbitSearch(Uri endpoint, string route, int limit, CancellationToken token) =>
        ThroughService(endpoint, async (http, _, ct) =>
        {
            using var request = WikiRequest(endpoint);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode)
                throw new IOException($"{endpoint.IdnHost} {I18n.Diagnostic("Replies with HTTP", "bf9b913e618f")} {(int)response.StatusCode}.");
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            return await Torrent.ReadBounded(stream, limit, ct);
        }, token, requiredRoute: route == DirectRoute ? DirectRoute : RequireQbitWikiRoute(route).Id, timeLimit: TimeSpan.FromSeconds(22));
}
