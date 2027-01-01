using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;

namespace MultiTunnelDL.Core;

public sealed record TelegramProxySource(string Name, string Website, string Feed, bool Json = false,
    string Region = "International", bool FlaggedHtml = false);
public sealed record TelegramProxyEntry(string Protocol, string Host, int Port, string Location, string? Secret,
    string? User, string? Password, string Url, string? CountryCode = null, double? PingMilliseconds = null);
public sealed record TelegramProxySnapshot(DateTimeOffset CheckedAt, TelegramProxyEntry[] Entries);

public sealed partial class Engine
{
    public static IReadOnlyList<TelegramProxySource> TelegramProxySources { get; } = Array.AsReadOnly<TelegramProxySource>(
    [
        new("Vanced.to · MTProto", "https://vanced.to/telegram", "https://vanced.to/telegram", FlaggedHtml: true),
        new("ECHO Proxy · Telegram list", "https://telegramvpn.org/telegram-proxy-list/",
            "https://telegramvpn.org/telegram-proxy-list/"),
        new("0xRadical · Server countries", "https://github.com/0xRadikal/Free-Telegram-Proxy",
            "https://raw.githubusercontent.com/0xRadikal/Free-Telegram-Proxy/main/resilient/proxies.json", Json: true),
        new("iRo Proxy · Telegram channel", "https://t.me/s/iRoProxy", "https://t.me/s/iRoProxy", Region: "Iran"),
        new("MTPProxyIrani · Telegram channel", "https://t.me/s/mtpproxyirani", "https://t.me/s/mtpproxyirani", Region: "Iran"),
        new("ProxyMTProtoIR · Telegram channel", "https://t.me/s/proxymtprotoir", "https://t.me/s/proxymtprotoir", Region: "Iran"),
        new("PinkProxy · Telegram channel", "https://t.me/s/PinkProxy", "https://t.me/s/PinkProxy", Region: "Iran"),
        TelegramSource("iMTProto", "Iran"),
        TelegramSource("Myporoxy", "Iran"),
        TelegramSource("MTProxyStar", "Iran"),
        TelegramSource("iran_proxi", "Iran"),
        TelegramSource("ProxyFree_Ru", "Russia"),
        new("Freedom Checker · Checked in Russia", "https://freedomchecker.ateo.digital/en/proxy/",
            "https://freedomchecker.ateo.digital/en/proxy/", Region: "Russia"),
        new("shablin · MTProto", "https://github.com/shablin/mtproto-proxy",
            "https://raw.githubusercontent.com/shablin/mtproto-proxy/main/data/valid_proxy.json", Json: true, Region: "Russia"),
        new("TProxyRU · Telegram channel", "https://t.me/s/TProxyRU", "https://t.me/s/TProxyRU", Region: "Russia"),
        TelegramSource("ProxyMTProto"),
        TelegramSource("TelMTProto"),
        TelegramSource("mtpro_xyz"),
        TelegramSource("NPROXY"),
        TelegramSource("mt_proxi"),
        TelegramSource("proxyy"),
        TelegramSource("proxy4"),
        TelegramSource("ProxySnipe"),
        TelegramSource("VpnPlusProxy"),
        new("tgmtproxy · MTProto", "https://github.com/tgmtproxy/telegram-mtproto-proxy-list",
            "https://raw.githubusercontent.com/tgmtproxy/telegram-mtproto-proxy-list/main/proxies.txt"),
        new("suryadev-sm · MTProto", "https://github.com/suryadev-sm/free-mtproto-proxy-list",
            "https://raw.githubusercontent.com/suryadev-sm/free-mtproto-proxy-list/HEAD/proxies.txt"),
        new("tgproxypink · MTProto / SOCKS5", "https://github.com/tgproxypink/telegram-proxy-list",
            "https://raw.githubusercontent.com/tgproxypink/telegram-proxy-list/HEAD/proxies.json", Json: true),
        new("dubblebyte · MTProto", "https://github.com/dubblebyte/free-mtproto-proxies",
            "https://raw.githubusercontent.com/dubblebyte/free-mtproto-proxies/HEAD/proxies.json", Json: true),
        new("0xRadikal · MTProto Top 100", "https://github.com/0xRadikal/Free-Telegram-Proxy",
            "https://raw.githubusercontent.com/0xRadikal/Free-Telegram-Proxy/main/top100.txt"),
        new("Abc Configs · MTProto", "https://github.com/freeVpnMan/abc-configs-free-vpn-proxy",
            "https://raw.githubusercontent.com/freeVpnMan/abc-configs-free-vpn-proxy/HEAD/README.md")
    ]);

    private static TelegramProxySource TelegramSource(string handle, string region = "International")
    {
        string page = $"https://t.me/s/{handle}";
        return new(handle + " · Telegram", page, page, Region: region);
    }

    public TelegramProxySnapshot? CachedTelegramProxies(TelegramProxySource source)
    {
        if (!TelegramProxySources.Contains(source)) throw new FormatException("This Telegram source is unknown.");
        return Storage.ReadTelegramProxySnapshot(TelegramId(source.Feed));
    }

    public async Task<TelegramProxySnapshot> ReadTelegramProxies(TelegramProxySource source, CancellationToken token, bool force = false)
    {
        if (!TelegramProxySources.Contains(source)) throw new FormatException("This Telegram source is unknown.");
        var uri = WebUrl(source.Feed);
        TelegramProxySnapshot snapshot;
        if (TelegramChannels.FirstOrDefault(candidate => candidate.Page is null && candidate.Address.Equals(source.Feed, StringComparison.OrdinalIgnoreCase)) is { } channel)
        {
            var update = (await RefreshTelegramChannels(channel, force, token)).Single();
            if (update.Issue is { } issue) throw new IOException(issue);
            var cache = ReadTelegramCache(channel);
            var proxies = cache.Items.Where(item => item.Kind == "Telegram-Proxy").Select(item => ParseTelegramProxyLink(item.Data, ""))
                .OfType<TelegramProxyEntry>().DistinctBy(entry => entry.Url).ToArray();
            snapshot = new(cache.UpdatedAt ?? DateTimeOffset.UtcNow, proxies);
        }
        else
        {
            var entries = await ThroughService(uri, async (client, _, ct) =>
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                request.Options.Set(Transport.NoRedirect, true);
                request.Headers.CacheControl = new() { NoCache = true };
                if (source.FlaggedHtml) request.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) MultiTunnelDL");
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
                response.EnsureSuccessStatusCode();
                await using var body = await response.Content.ReadAsStreamAsync(ct);
                var text = await Profiles.ReadAsync(body, ct);
                return source.FlaggedHtml ? ParseFlaggedTelegramProxyPage(text) : ParseTelegramProxyFeed(text, source.Json);
            }, token);
            snapshot = new(DateTimeOffset.UtcNow, entries);
        }
        Storage.WriteTelegramProxySnapshot(TelegramId(source.Feed), snapshot);
        return snapshot;
    }

    private static TelegramProxyEntry[] ParseFlaggedTelegramProxyPage(string html)
    {
        var links = ReadSourceMatches(html, """<a\b[^>]*\bhref="(tg://(?:proxy|socks)\?[^"]+)"[^>]*>""").ToArray();
        List<TelegramProxyEntry> result = [];
        int start = 0;
        foreach (var link in links)
        {
            var card = html[start..link.Index];
            var flag = ReadSourceMatches(card,
                """flag-icons/[^/]+/flags/4x3/([a-z]{2})\.svg\b[^>]*\balt="([^"]+?) flag\x22""").LastOrDefault();
            var latency = ReadSourceMatches(card, """\b(\d{1,5}(?:\.\d+)?)\s+ms\s*</span>""").LastOrDefault();
            var entry = ParseTelegramProxyLink(WebUtility.HtmlDecode(link.Groups[1].Value),
                flag is null ? "" : WebUtility.HtmlDecode(flag.Groups[2].Value));
            if (entry is not null) result.Add(entry with { CountryCode = flag?.Groups[1].Value.ToUpperInvariant(),
                PingMilliseconds = ReadProxyPing(latency?.Groups[1].Value) });
            start = link.Index + link.Length;
        }
        return result.DistinctBy(entry => entry.Url).ToArray();
    }

    private static TelegramProxyEntry[] ParseTelegramProxyFeed(string text, bool json)
    {
        if (!json)
        {
            return ReadSourceMatches(WebUtility.HtmlDecode(text), """(?:https://(?:t\.me|telegram\.me)/(?:proxy|socks)|tg://(?:proxy|socks))\?[^<>"'\s\x60)\]]+""")
                .Select(match => ParseTelegramProxyLink(WebUtility.HtmlDecode(match.Value), "")).OfType<TelegramProxyEntry>()
                .DistinctBy(entry => entry.Url).Take(1500).ToArray();
        }

        var data = JsonNode.Parse(text);
        var records = data as JsonArray ?? (data as JsonObject)?["proxies"] as JsonArray;
        return (records ?? []).OfType<JsonObject>().Select(row =>
        {
            string? code = row["country"]?.ToString();
            if (code is not { Length: 2 } || !code.All(char.IsAsciiLetter)) code = null;
            string location = (row["city"], row["country"]) switch
            {
                (JsonValue city, JsonValue country) => $"{city}, {country}",
                (_, JsonValue country) => country.ToString(),
                (JsonValue city, _) => city.ToString(),
                _ => ""
            };
            string? link = (row["link"] ?? row["url"])?.ToString();
            if (link is null && row["server"] is JsonValue host && row["port"] is JsonValue port && row["secret"] is JsonValue secret)
                link = $"https://t.me/proxy?server={Uri.EscapeDataString(host.ToString())}&port={Uri.EscapeDataString(port.ToString())}&secret={Uri.EscapeDataString(secret.ToString())}";
            var entry = ParseTelegramProxyLink(link, location);
            return entry is null ? null : entry with { CountryCode = code?.ToUpperInvariant(),
                PingMilliseconds = ReadProxyPing((row["ping_ms"] ?? row["rtt_ms"] ?? row["latency_ms"] ?? row["ping"])?.ToString()) };
        }).OfType<TelegramProxyEntry>().DistinctBy(entry => entry.Url).Take(1500).ToArray();
    }

    private static double? ReadProxyPing(string? value) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var latency) &&
        latency is >= 0 and <= 120_000 ? latency : null;

    private static TelegramProxyEntry? ParseTelegramProxyLink(string? value, string location)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.UserInfo.Length != 0) return null;
        string kind;
        if (uri.Scheme == "tg" && uri.AbsolutePath is "" or "/") kind = uri.IdnHost;
        else if (uri.Scheme == "https" && uri.IsDefaultPort && uri.IdnHost is "t.me" or "telegram.me") kind = uri.AbsolutePath.Trim('/');
        else return null;
        if (kind is not ("proxy" or "socks")) return null;

        var query = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string part in uri.Query.TrimStart('?').Split('&'))
        {
            var pair = part.Split('=', 2);
            if (pair.Length == 2 && !query.TryAdd(pair[0], Uri.UnescapeDataString(pair[1]))) return null;
        }
        var host = query.GetValueOrDefault("server")?.Trim('[', ']').ToLowerInvariant();
        if (host is null || host.Length > 253 || Uri.CheckHostName(host) == UriHostNameType.Unknown ||
            !int.TryParse(query.GetValueOrDefault("port"), NumberStyles.None, CultureInfo.InvariantCulture, out var port) ||
            port is < 1 or > 65535 || IPAddress.TryParse(host, out var ip) && !IsPublicTrackerAddress(ip))
            return null;

        var secret = query.GetValueOrDefault("secret");
        var user = query.GetValueOrDefault("user");
        var password = query.GetValueOrDefault("pass");
        if (kind == "proxy" && string.IsNullOrWhiteSpace(secret)) return null;
        if (new[] { secret, user, password }.OfType<string>().Any(field => field.Length > 512 || field.Any(char.IsControl)))
            return null;

        string url = $"https://t.me/{kind}?server={Uri.EscapeDataString(host)}&port={port.ToString(CultureInfo.InvariantCulture)}";
        if (kind == "proxy") url += "&secret=" + Uri.EscapeDataString(secret!);
        else foreach (var (key, item) in new[] { ("user", user), ("pass", password) })
            if (!string.IsNullOrEmpty(item)) url += $"&{key}={Uri.EscapeDataString(item)}";
        location = new string(location.Where(character => !char.IsControl(character)).Take(100).ToArray());
        return new(kind == "proxy" ? "MTProto" : "SOCKS5", host, port, location,
            kind == "proxy" ? secret : null, kind == "socks" ? user : null, kind == "socks" ? password : null, url);
    }
}
