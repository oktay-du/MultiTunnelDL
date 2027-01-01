using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace MultiTunnelDL.Core;

public sealed record PageLinks(string Page, CapturedLink[] Links, bool Truncated);

public sealed partial class Engine
{
    private const int MaxPageBytes = 512 * 1024;
    private const int MaxPageLinks = 50;

    public Task<PageLinks> DiscoverPageLinks(string input, CancellationToken token = default)
    {
        var page = WebUrl(input);
        if (!IsPublicHttpsAddress(page))
            throw new FormatException(I18n.Diagnostic("Enter a public HTTPS address for the page search.", "b99617054723"));
        return ThroughService(page, (http, _, ct) => ReadPageLinks(http, page, ct), token);
    }

    internal static async Task<PageLinks> ReadPageLinks(HttpClient http, Uri page, CancellationToken token)
    {
        var current = page;
        HashSet<string> visited = new(StringComparer.Ordinal);
        for (int hop = 0; hop < 6; hop++)
        {
            if (!visited.Add(current.AbsoluteUri))
                throw new IOException(I18n.Diagnostic("The page contains a forwarding loop.", "b6b62072e707"));
            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            request.Options.Set(Transport.NoRedirect, true);
            request.Headers.Accept.ParseAdd("text/html, application/xhtml+xml");
            using var reply = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            if ((int)reply.StatusCode is 301 or 302 or 303 or 307 or 308 && reply.Headers.Location is Uri location)
            {
                var next = new Uri(current, location);
                if (next.Scheme != "https" || next.UserInfo.Length != 0 ||
                    !next.IdnHost.Equals(page.IdnHost, StringComparison.OrdinalIgnoreCase) || next.Port != page.Port)
                    throw new IOException(I18n.Diagnostic("The page redirects to a different origin, and open the destination address separately for search.", "8f785cff3b2e"));
                current = next;
                continue;
            }
            reply.EnsureSuccessStatusCode();
            var contentType = reply.Content.Headers.ContentType;
            if (contentType?.MediaType is not ("text/html" or "application/xhtml+xml"))
                throw new IOException(I18n.Diagnostic("The address does not provide an HTML page.", "92b00efb9a28"));
            var encoding = Encoding.UTF8;
            if (contentType.CharSet is { Length: > 0 } charset)
                try { encoding = Encoding.GetEncoding(charset.Trim('"')); }
                catch (ArgumentException) { }
            await using var stream = await reply.Content.ReadAsStreamAsync(token);
            var bytes = new byte[MaxPageBytes + 1];
            int length = await stream.ReadAtLeastAsync(bytes, bytes.Length, false, token);
            string html = encoding.GetString(bytes, 0, Math.Min(length, MaxPageBytes));
            return ParsePageLinks(current, html, length > MaxPageBytes);
        }
        throw new IOException(I18n.Diagnostic("The page contains too many redirects.", "2fb709b977f1"));
    }

    private static PageLinks ParsePageLinks(Uri page, string html, bool truncated)
    {
        List<CapturedLink> links = [];
        HashSet<string> seen = new(StringComparer.Ordinal);
        string? textElement = null;
        foreach (Match tag in PageTags().Matches(html))
        {
            string name = tag.Groups["tag"].Value.ToLowerInvariant();
            bool closing = tag.Groups["close"].Success;
            if (textElement is not null)
            {
                if (closing && name == textElement) textElement = null;
                continue;
            }
            if (!closing && name is "script" or "style" or "textarea" or "title" or "iframe" or "xmp")
                textElement = name;
            if (closing || name is not ("a" or "audio" or "video" or "source")) continue;
            string attribute = name == "a" ? "href" : "src";
            string? address = null;
            bool download = false;
            foreach (Match item in PageAttributes().Matches(tag.Groups["attributes"].Value))
            {
                string key = item.Groups["key"].Value;
                if (key.Equals("download", StringComparison.OrdinalIgnoreCase)) download = true;
                if (address is null && key.Equals(attribute, StringComparison.OrdinalIgnoreCase))
                    address = WebUtility.HtmlDecode(item.Groups["value"].Value).Trim();
            }
            if (string.IsNullOrEmpty(address) || address.Length > 16384 || address.StartsWith('#') || address.Any(char.IsControl))
                continue;
            CapturedLink? link;
            if (address.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase))
                link = CaptureLinks.Classify(address);
            else
            {
                if (!Uri.TryCreate(page, address, out var resolved) || !IsPublicHttpsAddress(resolved)) continue;
                var clean = new UriBuilder(resolved) { Fragment = "" }.Uri.AbsoluteUri;
                link = CaptureLinks.Classify(clean);
                if (link is null && (download || name is "audio" or "video" or "source"))
                    link = new(clean, download ? "File" : "Media");
            }
            if (link is null || !seen.Add(link.Url)) continue;
            if (links.Count == MaxPageLinks) return new(page.AbsoluteUri, links.ToArray(), Truncated: true);
            links.Add(link);
        }
        return new(page.AbsoluteUri, links.ToArray(), truncated);
    }

    internal static bool IsPublicHttpsAddress(Uri uri)
    {
        if (uri.Scheme != "https" || uri.UserInfo.Length != 0 || uri.OriginalString.Any(char.IsControl) ||
            IsOverlayHost(uri.IdnHost)) return false;
        if (IPAddress.TryParse(uri.IdnHost.Trim('[', ']'), out var ip)) return IsPublicTrackerAddress(ip);
        var host = uri.IdnHost.TrimEnd('.');
        return uri.HostNameType == UriHostNameType.Dns && host.Contains('.') &&
            !host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) &&
            !host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase);
    }

    [GeneratedRegex("""<!--[\s\S]*?(?:-->|\z)|<(?<close>/)?(?<tag>[a-z][a-z0-9:-]*)(?<attributes>(?:(?:\s|/)(?:[^"'<>]|"[^"]*"|'[^']*')*)?)>""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, 1500)]
    private static partial Regex PageTags();

    [GeneratedRegex("""(?<key>[^\s"'=<>/`]+)(?:\s*=\s*(?:"(?<value>[^"]*)"|'(?<value>[^']*)'|(?<value>[^\s"'<>=`]+)))?""",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, 1500)]
    private static partial Regex PageAttributes();
}
