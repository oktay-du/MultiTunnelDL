using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace MultiTunnelDL.Core;

public sealed record PublicNzbIndexer(string Id, string Name, string Url, bool Enabled);

// The two public sites have different result formats. Neither needs a user service,
// a cookie from a browser, or the API key of a configured Newznab indexer.
internal static class PublicNzb
{
    internal const string Kind = "public-nzb";
    internal static readonly (string Id, Service Service)[] Sites =
    [
        ("nzbindex", new("NZBIndex", Kind, "https://nzbindex.nl/rss", "", "")),
        ("binsearch", new("Binsearch", Kind, "https://binsearch.info/search", "", ""))
    ];

    internal static bool Visible(State state, Service site) => !state.Services.Any(s =>
        s.Name.Equals(site.Name, StringComparison.OrdinalIgnoreCase));

    internal static IEnumerable<Service> Active(State state) => Sites.Where(p =>
        !state.DisabledPublicNzbIndexers.Contains(p.Id) && Visible(state, p.Service)).Select(p => p.Service);

    internal static async Task<SearchHit[]> Search(Service service, HttpClient http, string term, CancellationToken token)
    {
        var site = Sites.Single(p => p.Service == service);
        var url = Services.Query(new Uri(service.Url), ("q", term));
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Options.Set(Transport.NoRedirect, true);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        var data = await Services.NewznabBody(response, token);
        return site.Id == "nzbindex" ? ParseRss(service, data) : ParseBinsearch(service, data, term);
    }

    private static NzbIndexerException Invalid() => new(new("indexer_invalid_feed"),
        "The public search page did not provide a readable hit list.");

    private static SearchHit Hit(Service site, string title, string link, long? size)
    {
        var media = SearchMedia.FromRelease(title);
        return new(title, site.Name, "nzb", link, size) { Media = media.HasDetails ? media : null };
    }

    private static SearchHit[] ParseRss(Service site, byte[] data)
    {
        XElement? channel;
        try { channel = Services.ReadXml(data).Root?.Element("channel"); }
        catch (XmlException) { throw Invalid(); }
        if (channel?.Parent?.Name != "rss") throw Invalid();
        var results = new List<SearchHit>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in channel.Elements("item").Take(80))
        {
            string? title = item.Element("title")?.Value.Trim();
            var enclosure = item.Element("enclosure");
            string? link = (string?)enclosure?.Attribute("url") ?? item.Element("link")?.Value;
            // RSS also advertises http links. Rebuild only the provider's own
            // single-file download URL from the ID and always request HTTPS.
            if (title is not { Length: > 0 and <= 2048 } || !Uri.TryCreate(link, UriKind.Absolute, out var uri) ||
                uri.Scheme is not ("https" or "http") || !uri.IsDefaultPort || uri.IdnHost != "nzbindex.nl" ||
                uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0 ||
                !RssDownload.IsMatch(uri.AbsolutePath) || !seen.Add(uri.AbsolutePath)) continue;
            long? size = long.TryParse((string?)enclosure?.Attribute("length"), NumberStyles.None,
                CultureInfo.InvariantCulture, out var bytes) ? bytes : null;
            results.Add(Hit(site, title, "https://nzbindex.nl" + uri.AbsolutePath, size));
        }
        if (results.Count == 0 && channel.Element("item") is not null) throw Invalid();
        return [.. results];
    }

    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
    private static readonly Regex RssDownload = new(@"^/download/(?:[0-9]+|[a-f0-9]{8}-(?:[a-f0-9]{4}-){3}[a-f0-9]{12})\.nzb\z", Options);
    private static readonly Regex Details = new("""<a\b[^>]*\bhref=["']/details/([A-Za-z0-9_-]+={0,2})["'][^>]*>([^<]+)</a>""", Options);
    private static readonly Regex CheckBox = new("""<input\b[^>]*\bname=["']([A-Za-z0-9_-]+={0,2})["'][^>]*>""", Options);
    private static readonly Regex Size = new(@"<span\b[^>]*>\s*([0-9]+(?:\.[0-9]+)?)\s*([KMGT]?)B\s*</span>", Options);
    private static readonly Regex NzbForm = new("""<form\b[^>]*\baction=["']/nzb["']""", Options);

    private static SearchHit[] ParseBinsearch(Service site, byte[] data, string term)
    {
        var html = Encoding.UTF8.GetString(data);
        var form = NzbForm.Match(html);
        if (!form.Success) throw Invalid();
        int end = html.IndexOf("</form>", form.Index, StringComparison.OrdinalIgnoreCase);
        if (end < 0) throw Invalid();
        var results = new List<SearchHit>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        bool hadRows = false;
        foreach (var row in html[form.Index..end].Split("</tr>", 82, StringSplitOptions.None).Take(81))
        {
            if (!row.Contains("/details/", StringComparison.Ordinal)) continue;
            hadRows = true;
            if (row.Length > 65536) continue;
            var match = Details.Match(row);
            if (!match.Success) continue;
            var id = match.Groups[1].Value;
            var title = WebUtility.HtmlDecode(match.Groups[2].Value).Trim();
            if (id.Length is < 8 or > 128 || title.Length is 0 or > 2048 ||
                !CheckBox.Matches(row).Any(m => m.Groups[1].Value == id &&
                    m.Value.Contains("checkbox", StringComparison.OrdinalIgnoreCase)) || !seen.Add(id)) continue;
            var size = Size.Match(row);
            long? bytes = null;
            if (size.Success && decimal.TryParse(size.Groups[1].Value, NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out var count))
            {
                int power = "KMGT".IndexOf(size.Groups[2].Value.ToUpperInvariant().FirstOrDefault()) + 1;
                long scale = 1L << (power * 10);
                if (count <= long.MaxValue / scale) bytes = (long)decimal.Round(count * scale);
            }
            var link = Services.Query(new Uri("https://binsearch.info/nzb"), ("q", term), (id, "on"));
            results.Add(Hit(site, title, link.AbsoluteUri, bytes));
        }
        if (results.Count == 0 && hadRows) throw Invalid();
        return [.. results];
    }
}

public sealed partial class Engine
{
    public PublicNzbIndexer[] PublicNzbIndexers()
    {
        lock (gate) return PublicNzb.Sites.Where(p => PublicNzb.Visible(state, p.Service))
            .Select(p => new PublicNzbIndexer(p.Id, p.Service.Name, p.Service.Url, !state.DisabledPublicNzbIndexers.Contains(p.Id))).ToArray();
    }

    public PublicNzbIndexer SetPublicNzbIndexer(string id, bool enabled)
    {
        lock (gate)
        {
            SetPublicNzbIndexers(new Dictionary<string, bool> { [id] = enabled });
            return PublicNzbIndexers().Single(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        }
    }

    public void SetPublicNzbIndexers(IReadOnlyDictionary<string, bool> changes)
    {
        lock (gate)
        {
            var previous = state.DisabledPublicNzbIndexers;
            var next = previous.ToList();
            var sites = PublicNzbIndexers();
            foreach (var (id, enabled) in changes)
            {
                var site = sites.FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
                    ?? throw new FormatException(I18n.Diagnostic("Unknown NZB public indexer.", "843b1a898c53"));
                if (enabled) next.RemoveAll(entry => entry == site.Id);
                else if (!next.Contains(site.Id)) next.Add(site.Id);
            }
            if (previous.SequenceEqual(next)) return;
            state.DisabledPublicNzbIndexers = next;
            try { Storage.Save(state); }
            catch { state.DisabledPublicNzbIndexers = previous; throw; }
        }
    }
}
