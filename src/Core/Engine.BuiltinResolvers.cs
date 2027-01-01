using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MultiTunnelDL.Core;

public sealed record BuiltinPlugin(string Id, string Title, string Example, string Description, string Version = "1.0.0");

public sealed partial class Engine
{
    // Compiled resolvers. They neither load third-party code nor evaluate the returned page.
    public static BuiltinPlugin[] BuiltinPlugins() =>
    [
        new("web-folder", "Web folders", "https://example.org/files/",
            "Files from a public folder page. Subfolders are not searched."),
        new("github-release", "GitHub · Releases", "https://github.com/owner/project/releases/latest",
            "Published files of the latest or a specific version."),
        new("github-folder", "GitHub · Directory", "https://github.com/owner/project/tree/main/docs",
            "Files in the selected repository folder or root directory."),
        new("github-file", "GitHub · File on Commit", "https://github.com/owner/project/blob/0123456789abcdef0123456789abcdef01234567/docs/info.txt",
            "Permalink with full commit ID. The preview derives the raw file locally. Availability only when downloaded."),
        new("arxiv", "arXiv · Publication", "https://arxiv.org/abs/2301.01234v2",
            "Previewing the preview will retain version numbers and will not contact any server."),
        new("wrapped-link", "Packaged links", "thunder://…",
            "Read Thunder, FlashGet and QQDL locally. Only individual public HTTPS files without parameters. Check destination host before selecting."),
        new("huggingface", "Hugging Face", "https://huggingface.co/owner/model/tree/main",
            "Public models and records. Select a folder or individual file."),
        new("mediafire", "MediaFire", "https://www.mediafire.com/file/ID/name.zip/file",
            "Public individual releases with visible download link."),
        new("pixeldrain", "Pixeldrain", "https://pixeldrain.com/u/ID",
            "File name and size of a public single release.")
    ];

    private sealed record BuiltinFile(Uri Url, string Name, long? Size = null);
    private sealed record BuiltinQuery(BuiltinPlugin Plugin, Uri Page, Uri Metadata, string[] Parts, string? DirectFile = null);
    private const int BuiltinFileLimit = 100;

    internal static bool PublicPluginUrl(Uri uri) => uri.IsAbsoluteUri && IsPublicHttpsAddress(uri) && uri.IsDefaultPort &&
        uri.HostNameType == UriHostNameType.Dns && !Services.Local(uri) && uri.AbsoluteUri.Length <= 8192 &&
        !uri.IdnHost.EndsWith('.') && !uri.IdnHost.EndsWith(".internal", StringComparison.OrdinalIgnoreCase) &&
        !uri.IdnHost.EndsWith(".home.arpa", StringComparison.OrdinalIgnoreCase);

    private static string[] PluginPath(Uri uri) => uri.AbsolutePath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries)
        .Select(Uri.UnescapeDataString).ToArray();

    private static bool ValidPart(string part) => part is not ("" or "." or "..") && part.Length <= 255 &&
        !part.Any(c => c is '/' or '\\' || char.IsControl(c));

    private static string PathText(IEnumerable<string> parts) => string.Join("/", parts.Select(Uri.EscapeDataString));

    // arXiv uses a different counter width before January 2015 and archive prefixes before April 2007.
    private static bool IsArxivIdentifier(string value)
    {
        var match = Regex.Match(value,
            @"\A(?:(?<archive>[a-z][a-z.-]{0,30})/)?(?<yy>[0-9]{2})(?:0[1-9]|1[0-2])(?<serial>\.?[0-9]{3,5})(?:v[1-9][0-9]{0,6})?\z",
            RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
        if (!match.Success) return false;
        var serial = match.Groups["serial"].Value;
        if (!serial.Any(c => c is >= '1' and <= '9')) return false;
        int date = int.Parse(value.AsSpan(match.Groups["yy"].Index, 4), System.Globalization.CultureInfo.InvariantCulture);
        if (match.Groups["archive"].Success)
            return (date >= 9107 || date <= 703) && !serial.StartsWith('.') && serial.Length == 3;
        return date >= 704 && serial.StartsWith('.') && serial.Length == (date < 1501 ? 5 : 6);
    }

    private static BuiltinQuery UnwrapBuiltinFile(string scheme, string encoded)
    {
        var invalid = new FormatException(I18n.Diagnostic("Packaged link invalid. Select a public HTTPS file in UTF-8 without login details or parameters.", "8be86db319c8"));
        if (encoded.Length == 0 || encoded.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('+' or '/' or '=')))
            throw invalid;
        var padded = encoded.PadRight((encoded.Length + 3) / 4 * 4, '=');
        string text;
        try
        {
            var bytes = Convert.FromBase64String(padded);
            if (Convert.ToBase64String(bytes) != padded) throw invalid;
            text = new UTF8Encoding(false, true).GetString(bytes);
        }
        catch (Exception e) when (e is DecoderFallbackException or FormatException) { throw invalid; }
        text = scheme switch
        {
            "thunder" when text.Length > 4 && text.StartsWith("AA", StringComparison.Ordinal) &&
                text.EndsWith("ZZ", StringComparison.Ordinal) => text[2..^2],
            "flashget" when text.Length > 20 && text.StartsWith("[FLASHGET]", StringComparison.Ordinal) &&
                text.EndsWith("[FLASHGET]", StringComparison.Ordinal) => text[10..^10],
            "flashget" when text.Length > 21 && text.StartsWith("[FLASHGET]", StringComparison.Ordinal) &&
                text.EndsWith("[/FLASHGET]", StringComparison.Ordinal) => text[10..^11],
            "qqdl" => text,
            _ => throw invalid
        };
        if (!text.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            text.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is '\\' or '#' or '?') ||
            !Uri.TryCreate(text, UriKind.Absolute, out var target) || !PublicPluginUrl(target) ||
            target.AbsolutePath.EndsWith('/')) throw invalid;
        var parts = PluginPath(target);
        if (parts.Length == 0 || parts.Any(p => !ValidPart(p) || p.Any(c =>
                char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format))) throw invalid;
        var name = SanitizeFileName(parts[^1]);
        if (!ValidPart(name)) throw invalid;
        return new(BuiltinPlugins().Single(p => p.Id == "wrapped-link"), target, target, parts, name);
    }

    private static BuiltinQuery ResolveBuiltinQuery(string plugin, string link)
    {
        if (plugin is "auto" or "wrapped-link" && link is { Length: <= 8192 })
        {
            var raw = link.Trim();
            var split = raw.IndexOf("://", StringComparison.Ordinal);
            if (split is > 0 and < 10 && raw[..split].ToLowerInvariant() is "thunder" or "flashget" or "qqdl")
                return UnwrapBuiltinFile(raw[..split].ToLowerInvariant(), raw[(split + 3)..]);
        }
        if (string.IsNullOrWhiteSpace(link) || link.Length > 8192 || !Uri.TryCreate(link.Trim(), UriKind.Absolute, out var input) ||
            !PublicPluginUrl(input) || link.Contains('\\'))
            throw new FormatException(I18n.Diagnostic("Enter a public HTTPS address without login data.", "70ef0ab4198f"));
        var uri = new UriBuilder(input) { Fragment = "" }.Uri;
        var parts = PluginPath(uri);
        if (parts.Any(p => !ValidPart(p))) throw new FormatException(I18n.Diagnostic("The address contains invalid path parts.", "4fe9884a56c3"));
        var host = uri.IdnHost.ToLowerInvariant();
        if (plugin == "auto")
            plugin = host switch
            {
                "github.com" when parts.Length > 2 && parts[2] == "releases" => "github-release",
                "github.com" when parts.Length > 2 && parts[2] == "blob" => "github-file",
                "github.com" => "github-folder",
                "arxiv.org" or "www.arxiv.org" => "arxiv",
                "huggingface.co" => "huggingface",
                "mediafire.com" or "www.mediafire.com" => "mediafire",
                "pixeldrain.com" => "pixeldrain",
                _ => "web-folder"
            };
        var info = BuiltinPlugins().SingleOrDefault(p => p.Id == plugin) ??
            throw new FormatException(I18n.Diagnostic("Unknown integrated extension.", "a8236b507f79"));
        var invalid = new FormatException((I18n.Diagnostic("Address for", "ce054ca37180") + " ") + info.Title + (" " + I18n.Diagnostic("Example", "5764ff14b68e") + " ") + info.Example);
        string endpoint;
        string? directFile = null;
        switch (plugin)
        {
            case "github-file" when host == "github.com" && parts is [_, _, "blob", var revision, _, ..]
                && revision.Length == 40 && revision.All(char.IsAsciiHexDigit) && uri.Query.Length == 0
                && !uri.AbsolutePath.EndsWith('/') && !uri.AbsolutePath.Contains("//"):
                endpoint = "https://raw.githubusercontent.com/" + PathText(parts.Take(2).Concat(parts.Skip(3)));
                directFile = SanitizeFileName(parts[^1]);
                break;
            case "arxiv" when host is "arxiv.org" or "www.arxiv.org" && parts.Length is 2 or 3
                && parts[0] is "abs" or "html" or "pdf" && uri.Query.Length == 0 && !uri.AbsolutePath.Contains("//"):
                var paper = string.Join("/", parts.Skip(1));
                if (parts[0] == "pdf" && paper.EndsWith(".pdf", StringComparison.Ordinal)) paper = paper[..^4];
                if (!IsArxivIdentifier(paper)) throw invalid;
                endpoint = "https://arxiv.org/pdf/" + paper;
                directFile = "arXiv-" + paper.Replace('/', '-') + ".pdf";
                break;
            case "github-release" or "github-folder" when host == "github.com" && parts.Length >= 2:
                var repo = "https://api.github.com/repos/" + PathText(parts.Take(2));
                if (plugin == "github-release")
                    endpoint = parts switch
                    {
                        [_, _] or [_, _, "releases"] or [_, _, "releases", "latest"] => repo + "/releases/latest",
                        [_, _, "releases", "tag", _, ..] => repo + "/releases/tags/" + Uri.EscapeDataString(string.Join("/", parts.Skip(4))),
                        _ => throw invalid
                    };
                else
                    endpoint = parts switch
                    {
                        [_, _] => repo + "/contents",
                        [_, _, "tree", var branch, ..] => repo + "/contents/" + PathText(parts.Skip(4)) + "?ref=" + Uri.EscapeDataString(branch),
                        _ => throw invalid
                    };
                break;
            case "huggingface" when host == "huggingface.co":
                bool dataset = parts.FirstOrDefault() == "datasets";
                var p = dataset ? parts[1..] : parts;
                if (p.Length < 2 || p[0] is "spaces" or "api" || p.Length > 2 && p is not [_, _, "tree", _, ..]
                    and not [_, _, "blob" or "resolve", _, _, ..]) throw invalid;
                endpoint = "https://huggingface.co/api/" + (dataset ? "datasets/" : "models/") + PathText(p.Take(2))
                    + "/tree/" + (p.Length == 2 ? "main" : PathText(p.Skip(3).Take(p.Length - (p[2] == "tree" ? 3 : 4))));
                break;
            case "pixeldrain" when host == "pixeldrain.com" && parts is ["u", var id] &&
                id.Length <= 64 && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'):
                endpoint = "https://pixeldrain.com/api/file/" + id + "/info";
                break;
            case "mediafire" when host is "www.mediafire.com" or "mediafire.com" && parts is ["file", _, ..]:
            case "web-folder" when uri.AbsolutePath.EndsWith('/'):
                endpoint = uri.AbsoluteUri;
                break;
            default: throw invalid;
        }
        var target = new Uri(endpoint);
        if (directFile != null && (!ValidPart(directFile) || !PublicPluginUrl(target))) throw invalid;
        return new(info, uri, target, parts, directFile);
    }

    private static async Task<(BuiltinFile[] Files, bool Limited)> ResolveBuiltinFiles(HttpClient client, BuiltinQuery query,
        CancellationToken token)
    {
        const int maxBytes = 2 * 1024 * 1024;
        bool html = query.Plugin.Id is "web-folder" or "mediafire";
        using var request = new HttpRequestMessage(HttpMethod.Get, query.Metadata);
        request.Options.Set(Transport.NoRedirect, true);
        request.Headers.Accept.ParseAdd(html ? "text/html, application/xhtml+xml" : "application/json");
        if (!client.DefaultRequestHeaders.UserAgent.Any()) request.Headers.UserAgent.ParseAdd("MultiTunnelDL/0.8.35");
        using var reply = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if (!reply.IsSuccessStatusCode)
            throw new IOException((int)reply.StatusCode switch
            {
                401 or 403 => "This extension only processes public releases.",
                429 => "Request limit reached. Please try again later.",
                >= 300 and < 400 => "The address forwards. Enter the final public address.",
                _ => $"Failure of retrieval (HTTP) {(int)reply.StatusCode})."
            });
        if (reply.RequestMessage?.RequestUri is { } final && final != query.Metadata)
            throw new IOException(I18n.Diagnostic("Unexpected forwarding at file preview.", "337b2729596e"));
        if (reply.Content.Headers.ContentLength > maxBytes) throw new IOException(I18n.Diagnostic("The file list exceeds 2 MiB.", "e9237f610ab4"));
        await using var stream = await reply.Content.ReadAsStreamAsync(token);
        var buffer = new byte[maxBytes + 1];
        int bytes = await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, token);
        if (bytes > maxBytes) throw new IOException(I18n.Diagnostic("The file list exceeds 2 MiB.", "e9237f610ab4"));
        bool limited = reply.Headers.Contains("Link") && reply.Headers.GetValues("Link").Any(s => s.Contains("rel=\"next\""));
        List<BuiltinFile> results = [];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void Add(Uri url, string name, long? size)
        {
            if (size < 0 || !ValidPart(name) || !PublicPluginUrl(url) || !seen.Add(url.AbsoluteUri)) return;
            if (results.Count == BuiltinFileLimit) { limited = true; return; }
            results.Add(new(url, SanitizeFileName(name), size));
        }
        if (html)
        {
            var media = query.Plugin.Id == "mediafire";
            string? skip = null;
            foreach (Match tag in PageTags().Matches(Encoding.UTF8.GetString(buffer, 0, bytes)))
            {
                token.ThrowIfCancellationRequested();
                var element = tag.Groups["tag"].Value.ToLowerInvariant();
                var close = tag.Groups["close"].Success;
                if (skip != null) { if (close && element == skip) skip = null; continue; }
                if (close) continue;
                if (element is "script" or "style" or "textarea" or "template" or "iframe" or "title") { skip = element; continue; }
                if (element != "a") continue;
                string? href = null, id = null;
                foreach (Match attr in PageAttributes().Matches(tag.Groups["attributes"].Value))
                {
                    var value = WebUtility.HtmlDecode(attr.Groups["value"].Value).Trim();
                    switch (attr.Groups["key"].Value.ToLowerInvariant())
                    {
                        case "id": id ??= value; break;
                        case "href": href ??= value; break;
                    }
                }
                if (string.IsNullOrWhiteSpace(href) || href[0] is '#' or '?' || href.Any(char.IsControl) ||
                    !Uri.TryCreate(query.Page, href, out var url) || !PublicPluginUrl(url) || url.AbsolutePath.EndsWith('/')) continue;
                if (media)
                {
                    if (id != "downloadButton" || !url.IdnHost.StartsWith("download", StringComparison.OrdinalIgnoreCase) ||
                        !url.IdnHost.EndsWith(".mediafire.com", StringComparison.OrdinalIgnoreCase)) continue;
                }
                else if (url.IdnHost != query.Page.IdnHost || !url.AbsolutePath.StartsWith(query.Page.AbsolutePath, StringComparison.Ordinal) ||
                    url.AbsolutePath[query.Page.AbsolutePath.Length..].Contains('/')) continue;
                Add(new UriBuilder(url) { Fragment = "" }.Uri, Uri.UnescapeDataString(url.Segments[^1]), null);
                if (media && results.Count > 0 || limited && results.Count == BuiltinFileLimit) break;
            }
        }
        else
        {
            try
            {
                using var doc = JsonDocument.Parse(buffer.AsMemory(0, bytes), new JsonDocumentOptions { MaxDepth = 32 });
                var root = doc.RootElement;
                static string? Text(JsonElement item, string key) => item.ValueKind == JsonValueKind.Object &&
                    item.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                static long? Size(JsonElement item) => item.TryGetProperty("size", out var size) &&
                    size.ValueKind == JsonValueKind.Number && size.TryGetInt64(out var n) ? n : null;
                var parts = query.Parts;
                if (query.Plugin.Id == "pixeldrain")
                {
                    if (Text(root, "id") == parts[1] && Text(root, "name") is { } name)
                        Add(new Uri($"https://pixeldrain.com/api/file/{parts[1]}?download"), name, Size(root));
                }
                else
                {
                    bool release = query.Plugin.Id == "github-release";
                    if (release && (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array))
                        throw new IOException(I18n.Diagnostic("No release files found.", "8a59011c7480"));
                    var entries = release ? root.GetProperty("assets") : root;
                    if (entries.ValueKind != JsonValueKind.Array) throw new IOException(I18n.Diagnostic("Not receiving a valid file list.", "a10afdb350d5"));
                    foreach (var item in entries.EnumerateArray())
                    {
                        token.ThrowIfCancellationRequested();
                        if (item.ValueKind != JsonValueKind.Object) continue;
                        if (query.Plugin.Id == "huggingface")
                        {
                            if (Text(item, "type") != "file" || Text(item, "path") is not { } path) continue;
                            int n = parts[0] == "datasets" ? 3 : 2;
                            var sub = path.Split('/');
                            var requested = parts.Skip(n + 2).ToArray();
                            if (sub.Any(p => !ValidPart(p)) || sub.Length == 0 ||
                                !(parts.Length > n && parts[n] != "tree" ? sub.SequenceEqual(requested) : sub.SkipLast(1).SequenceEqual(requested))) continue;
                            var revision = parts.Length > n ? parts[n + 1] : "main";
                            Add(new Uri("https://huggingface.co/" + PathText(parts.Take(n)) + "/resolve/" +
                                Uri.EscapeDataString(revision) + "/" + PathText(sub)), sub[^1], Size(item));
                            continue;
                        }
                        if (!release && Text(item, "type") != "file" || Text(item, "name") is not { } name ||
                            !Uri.TryCreate(Text(item, release ? "browser_download_url" : "download_url"), UriKind.Absolute, out var url) ||
                            !PublicPluginUrl(url) || url.IdnHost != (release ? "github.com" : "raw.githubusercontent.com")) continue;
                        var target = PluginPath(url);
                        if (target.Length < 4 || !target.Take(2).SequenceEqual(parts.Take(2), StringComparer.OrdinalIgnoreCase) ||
                            target[^1] != name || release && target is not [_, _, "releases", "download", _, _, ..]) continue;
                        if (release)
                        {
                            var tag = string.Join("/", target.Skip(4).SkipLast(1));
                            if (parts.Length > 4 && tag != string.Join("/", parts.Skip(4)) ||
                                Text(root, "tag_name") is { } expectedTag && tag != expectedTag) continue;
                        }
                        else if (!target.Skip(3).SkipLast(1).SequenceEqual(parts.Skip(4)) ||
                            parts.Length >= 4 && target[2] != parts[3]) continue;
                        Add(url, name, Size(item));
                    }
                }
            }
            catch (JsonException e) { throw new IOException(I18n.Diagnostic("Invalid provider's file list.", "f987176a1058"), e); }
        }
        if (results.Count == 0) throw new IOException(I18n.Diagnostic("No suitable public files found. Check address and release.", "a0de3d270f2f"));
        return (results.ToArray(), limited);
    }
}
