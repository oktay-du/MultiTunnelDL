using System.Text;
using System.Text.Json;

namespace MultiTunnelDL.Core;

internal sealed record GopeedFetchReply(int Status, string Url, string? ContentType, string Body,
    Dictionary<string, string>? Headers = null, byte[]? Binary = null);

internal static class GopeedFetch
{
    private static readonly HashSet<string> BlockedHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Host", "Cookie", "Cookie2", "Authorization", "Connection", "Keep-Alive", "Content-Length",
        "Transfer-Encoding", "TE", "Trailer", "Upgrade", "Expect", "Forwarded", "X-Real-IP",
        "X-API-Key", "X-Auth-Token", "X-HTTP-Method", "X-HTTP-Method-Override", "X-Method-Override"
    };

    internal static Dictionary<string, string> RequestHeaders(string json)
    {
        if (json.Length > 8192) throw new FormatException(I18n.Diagnostic("The plugin headers are too big.", "e2346d0838ba"));
        var values = JsonSerializer.Deserialize<Dictionary<string, string>>(json)
            ?? throw new FormatException(I18n.Diagnostic("The plugin headers are invalid.", "fce47bda6107"));
        if (values.Count > 24) throw new FormatException(I18n.Diagnostic("The plugin can set up to 24 request headers.", "4f06d313668b"));
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in values)
        {
            if (name.Length is < 1 or > 64 || !name.All(ch => char.IsAsciiLetterOrDigit(ch) || ch == '-') ||
                value is null || value.Length > 2048 || value.Any(char.IsControl) ||
                BlockedHeaders.Contains(name) || name.StartsWith("Proxy-", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("Sec-", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("X-Forwarded-", StringComparison.OrdinalIgnoreCase))
                throw new FormatException(I18n.Diagnostic("A plugin request header is invalid or locked for preview.", "c25ae1ba4561"));
            if (!headers.TryAdd(name, value)) throw new FormatException(I18n.Diagnostic("Dual plugin request header.", "716e7c0892eb"));
        }
        return headers;
    }

    internal static Dictionary<string, string> DownloadHeaders(string json)
    {
        var headers = RequestHeaders(json);
        if (headers.ContainsKey("Range") || headers.ContainsKey("If-Range"))
            throw new FormatException(I18n.Diagnostic("Partial transfers are controlled by the downloader.", "384f35f60901"));
        return headers;
    }

    internal static Uri Target(Uri origin, string reference)
    {
        if (reference.Length > 16384 || !Uri.TryCreate(origin, reference, out var target) ||
            target.AbsoluteUri.Length > 16384 || origin.Scheme != "https" || target.Scheme != origin.Scheme ||
            target.UserInfo.Length != 0 || target.Port != origin.Port || target.HostNameType != UriHostNameType.Dns ||
            !target.IdnHost.Equals(origin.IdnHost, StringComparison.OrdinalIgnoreCase) ||
            !target.IdnHost.TrimEnd('.').Contains('.') || target.IdnHost.TrimEnd('.').EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) ||
            target.IdnHost.TrimEnd('.').EndsWith(".local", StringComparison.OrdinalIgnoreCase))
            throw new FormatException(I18n.Diagnostic("The plugin may only retrieve HTTPS addresses on the entered host and port.", "3fa91c7ecffe"));
        return target;
    }

    internal static async Task<GopeedFetchReply> Read(HttpClient client, Uri target, HttpMethod method,
        IReadOnlyDictionary<string, string> headers, CancellationToken token)
    {
        const int maxRedirects = 4;
        var current = target;
        HashSet<Uri> visited = [target];
        for (int hop = 0; ; hop++)
        {
            using var request = new HttpRequestMessage(method, current);
            request.Options.Set(Transport.NoRedirect, true);
            foreach (var (name, value) in headers)
                if (!request.Headers.TryAddWithoutValidation(name, value))
                    throw new FormatException(I18n.Diagnostic("The plugin request header is not usable for GET and HEAD.", "3677f56c61a8"));
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308) ||
                response.Headers.Location is not { } location)
                return await ReadResponse(response, current, token);
            if (hop == maxRedirects) throw new IOException(I18n.Diagnostic("Too many redirects when calling up the plugin.", "8ad3a8e3654f"));
            var destination = new Uri(current, location);
            current = Target(target, destination.AbsoluteUri);
            if (!visited.Add(current)) throw new IOException(I18n.Diagnostic("A plugin forwarding leads in a circle.", "fe6d0528eff6"));
        }
    }

    private static async Task<GopeedFetchReply> ReadResponse(HttpResponseMessage response, Uri target, CancellationToken token)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(token);
        var bytes = await Torrent.ReadBounded(stream, 512 * 1024, token);
        var responseHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, values) in response.Headers.Concat(response.Content.Headers))
        {
            if (name.Equals("Set-Cookie", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("Set-Cookie2", StringComparison.OrdinalIgnoreCase)) continue;
            responseHeaders[name.ToLowerInvariant()] = string.Join(", ", values);
        }
        return new((int)response.StatusCode, target.AbsoluteUri, response.Content.Headers.ContentType?.ToString(),
            Encoding.UTF8.GetString(bytes), responseHeaders, bytes);
    }
}

public sealed partial class Engine
{
    public RouteServiceChoice[] GopeedPreviewRoutes()
    {
        lock (gate) return Candidates().OfType<Profile>().Where(IsGopeedRoute)
            .Select(profile => new RouteServiceChoice(profile.Id, profile.Name)).ToArray();
    }

    private static bool IsGopeedRoute(Profile profile) =>
        profile.Id != LauncherWindowsVpn && profile.Type != "tor";

    public async Task<GopeedResolvedFile[]> PreviewGopeed(string archive, string url, string? routeId, CancellationToken token) =>
        WithPluginSelectionIds(await ResolvePlugin(archive, url, routeId, false, token)).Files;

    private Task<PluginScriptResult> ResolvePlugin(string archive, string url, string? routeId, bool requireInstalled,
        CancellationToken token, Func<GopeedManifest, Dictionary<string, JsonElement>>? settings = null)
    {
        settings ??= PluginSettings;
        var expectedPackage = ManagedPluginArchiveSha256(archive, PluginPackageDirectory);
        if (routeId is null)
            return GopeedResolver.Execute(archive, url, null, token, settings, OpenPluginStorage,
                requireInstalled: requireInstalled, expectedArchiveSha256: expectedPackage);
        lock (gate)
        {
            if (!AppTunnelHostReady(ReadHostNetwork()) ||
                !Candidates().OfType<Profile>().Any(item => item.Id == routeId && IsGopeedRoute(item)))
                throw new IOException(I18n.Diagnostic("The extension requires the selected app route behind the running Windows VPN.", "481d5ea22a2a"));
        }
        return GopeedResolver.Execute(archive, url, (target, method, headers, ct) =>
        {
            lock (gate)
                if (!AppTunnelHostReady(ReadHostNetwork()))
                    throw new IOException(I18n.Diagnostic("The protected Windows VPN path is not available.", "85fabfde70b5"));
            return ThroughService(target, (http, _, inner) => GopeedFetch.Read(http, target, method, headers, inner), ct,
                requiredRoute: routeId, timeLimit: TimeSpan.FromSeconds(6));
        }, token, settings, OpenPluginStorage, requireInstalled: requireInstalled, expectedArchiveSha256: expectedPackage);
    }

    private Dictionary<string, JsonElement> PluginSettings(GopeedManifest manifest)
    {
        lock (gate) return SavedGopeedSettings(manifest);
    }
}
