using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace MultiTunnelDL.Core;

public enum ProfileSourceAccess { Manual, Account, WebProxy, Reference, Template }
public enum PublicSourceFormat { Feed, FineProxy, IPRoyal, Readme, GitHubOpenVpn, VpnBook }

public sealed record PublicProfileSource(string Name, string Kind, string Url, bool Importable,
    string? Website = null, ProfileSourceAccess Access = ProfileSourceAccess.Manual, string? Note = null,
    string? PublishedCountry = null, PublicSourceFormat Format = PublicSourceFormat.Feed)
{
    public string BrowserUrl
    {
        get
        {
            if (Website is not null) return Website;
            var address = new Uri(Url);
            if (address.IdnHost != "raw.githubusercontent.com") return Url;
            var parts = address.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            return parts is ["wiki", var owner, var repo, ..] ? $"https://github.com/{owner}/{repo}/wiki" :
                parts is [var user, var project, ..] ? $"https://github.com/{user}/{project}" : Url;
        }
    }

    public string AccessLabel => Access switch
    {
        ProfileSourceAccess.Account => "Account / Subscription Link",
        ProfileSourceAccess.WebProxy => "Web-Proxy",
        ProfileSourceAccess.Reference => "Project / Reference",
        ProfileSourceAccess.Template => "Submission/establishment",
        _ => Importable ? "Directly accessible" : "Manual download"
    };
}

public sealed partial class Engine
{
    private static readonly Lazy<PublicProfileSource[]> publicProfileSources = new(BuildPublicSources);
    public static IReadOnlyList<PublicProfileSource> PublicProfileSources => publicProfileSources.Value;

    private static PublicProfileSource[] BuildPublicSources()
    {
        const string raw = "https://raw.githubusercontent.com/";
        PublicProfileSource[] sources =
        [
            new("ProxyScrape", "HTTP · SOCKS", raw + "ProxyScrape/free-proxy-list/main/proxies/all/data.txt", true),
            new("Fresh Proxy List", "HTTP · SOCKS", raw + "vakhov/fresh-proxy-list/master/proxylist.csv", true),
            new("Proxifly", "HTTP · HTTPS · SOCKS", raw + "proxifly/free-proxy-list/main/proxies/all/data.txt", true),
            new("gfpcom · TUIC", "TUIC", raw + "wiki/gfpcom/free-proxy-list/lists/tuic.txt", true),
            new("gfpcom · Hysteria2", "Hysteria2", raw + "wiki/gfpcom/free-proxy-list/lists/hy2.txt", true),
            new("gfpcom · WireGuard-Links", "WireGuard · Share-Link", raw + "wiki/gfpcom/free-proxy-list/lists/wireguard.txt",
                false, raw + "wiki/gfpcom/free-proxy-list/lists/wireguard.txt",
                Note: "Use a compatible client for this feed. MultiTunnelDL imports WireGuard as .conf."),
            new("Geonode", "HTTP · SOCKS", "https://proxylist.geonode.com/api/proxy-list?page=1&limit=500&sort_by=responseTime&sort_type=asc",
                true, "https://geonode.com/de/free-proxy-list"),
            new("ProxyFreeOnly", "HTTP · SOCKS", "https://proxyfreeonly.com/api/free-proxy-list?limit=500&page=1",
                true, "https://proxyfreeonly.com/de/free-proxy-list"),
            new("Free Xray GCP", "Xray", raw + "noahclanman/free-xray-gcp/main/output/top100.txt", true),
            new("Free V2Ray Configs Iran", "V2Ray", raw + "RaMiNZer0/free-v2ray-configs-iran/main/sub.txt", true),
            new("IRV2ray · VLESS", "VLESS", raw + "Mohammadgb0078/IRV2ray/main/vless.txt", true),
            new("IRV2ray · VMess", "VMess", raw + "Mohammadgb0078/IRV2ray/main/vmess.txt", true),
            new("igareck · Russia", "VLESS", raw + "igareck/vpn-configs-for-russia/main/BLACK_VLESS_RUS.txt", true),
            new("Pawdroid · China", "V2Ray", raw + "Pawdroid/Free-servers/main/sub", true),
            new("pog7x · GitHub Mirror", "V2Ray", raw + "pog7x/vpn-configs/master/githubmirror/1.txt", true),
            new("VPN Gate", "OpenVPN · CSV-Feed", "https://www.vpngate.net/api/iphone/", true, "https://www.vpngate.net/en/",
                Note: "Imports a sample from the OpenVPN public list."),
            new("V2Cross · ShadowSharing mirror", "V2Ray · public subscription", "https://sub.shadowsharing.com/static/sub_de", true,
                "https://v2cross.com/5045.html", Note: "Alternative address for the German subscription."),
            new("V2Cross · NetScope", "IP · DNS · VPN-Diagnose", "https://v2cross.com/netscope/zh/", false, Access: ProfileSourceAccess.Reference),
            new("VPNBook · OpenVPN", "OpenVPN · .ovpn", "https://www.vpnbook.com/de/freevpn/openvpn", true,
                Note: "Imports TCP 443 for the published servers with the currently published login.",
                Format: PublicSourceFormat.VpnBook),
            new("VPNBook · WireGuard", "WireGuard · .conf", "https://www.vpnbook.com/de/freevpn/wireguard-vpn", false,
                Note: "Create per device in the browser and confirm the conditions. The file is valid for seven days."),
            new("auto-ovpn", "OpenVPN · .ovpn", "https://api.github.com/repos/9xN/auto-ovpn/contents/configs", true,
                "https://github.com/9xN/auto-ovpn/tree/main/configs",
                Note: "Imports up to 12 current files, distributed by country.", Format: PublicSourceFormat.GitHubOpenVpn),
            new("IPSpeed · OpenVPN", "OpenVPN · .ovpn", "https://ipspeed.info/free-openvpn.php", false,
                Note: "Select individual file in the browser. The page limits downloads."),
            new("IPSpeed · VLESS + Reality", "VLESS + Reality · Link", "https://ipspeed.info/free-vless-reality.php", false),
            new("IPSpeed · L2TP/IPsec", "L2TP/IPsec · Windows-VPN", "https://ipspeed.info/free-l2tpipsec.php", false,
                Note: "Connection data for an external VPN client or Windows. No direct MultiTunnelDL profile."),
            new("IPSpeed · SSTP", "SSTP · Windows-VPN", "https://ipspeed.info/free-sstp.php", false,
                Note: "Connection data for Windows or an external SSTP client."),
            new("IPSpeed · Proxies", "HTTP · SOCKS", "https://ipspeed.info/free-proxy.php", false),
            new("abc-configs-free-vpn-proxy", "V2Ray · GitHub table", raw + "freeVpnMan/abc-configs-free-vpn-proxy/HEAD/README.md", true,
                Format: PublicSourceFormat.Readme),
            new("FineProxy", "HTTP · SOCKS", "https://fineproxy.org/de/free-proxy/", true, Format: PublicSourceFormat.FineProxy),
            new("IPRoyal", "HTTP · SOCKS", "https://iproyal.com/free-proxy-list/", true, Format: PublicSourceFormat.IPRoyal),
            new("free_server_v2ray", "Sources · Telegram", "https://github.com/chaishpish/free_server_v2ray", false,
                Access: ProfileSourceAccess.Reference),
            new("MatinGhanbari · V2Ray Configs", "V2Ray", raw + "MatinGhanbari/v2ray-configs/main/subscriptions/base64/all_sub.txt", true),
            new("V2ray Config Pool", "External application", "https://sourceforge.net/projects/v2ray-config-pool/", false,
                Access: ProfileSourceAccess.Reference),
            new("Cloudflare DoH Proxy", "DNS · Project page", "https://github.com/4n0nymou3/cloudflare-doh-proxy", false,
                Access: ProfileSourceAccess.Reference),
            new("PlainProxies", "Provider website", "https://plainproxies.com/", false,
                Access: ProfileSourceAccess.Reference, Note: "The former free web proxy link redirects to another domain.")
        ];
        (string Name, string Host)[] webProxies =
        [
            ("Hide.me", "hide.me/en/proxy"), ("CroxyProxy", "www.croxyproxy.net/_de/"), ("ProxySite", "www.proxysite.com"),
            ("VPNBook Web Proxy", "www.vpnbook.com/webproxy"), ("Whoer", "whoer.net/webproxy"), ("4everproxy", "www.4everproxy.com"),
            ("ProxFree", "www.proxfree.com"), ("FilterBypass", "www.filterbypass.me"), ("BlockAway", "www.blockaway.net"),
            ("Proxyium", "proxyium.com"), ("Shifter", "shifter.io/de/web-proxy")
        ];
        (string Name, string Host)[] providers =
        [
            ("Webshare", "www.webshare.io/features/free-proxy"), ("Oxylabs", "oxylabs.io/products/free-proxies")
        ];
        return [.. sources,
            .. new[] { "ar", "bn", "de", "en", "es", "fr", "hi", "id", "ja", "ko-KR", "pl", "pt-BR", "ru", "ur-PK", "vi" }
                .Select(language => new PublicProfileSource($"V2Cross / Pawdroid · {language}", "V2Ray · public subscription",
                    raw + "Pawdroid/Free-servers/main/static/sub_" + language, true,
                    language == "de" ? "https://v2cross.com/5045.html" : "https://github.com/Pawdroid/Free-servers/tree/main/static",
                    Note: "The language identifier indicates the published list, and the servers included may be located worldwide.")),
            .. Sources.Select(source => new PublicProfileSource(source.Key,
                source.Key.Contains("WARP", StringComparison.Ordinal) ? "WARP · Psiphon" : "Proxy or VPN subscription", source.Value,
                !source.Key.EndsWith("Serverless", StringComparison.Ordinal), Access:
                    source.Key.Contains("WARP", StringComparison.Ordinal) ||
                    source.Key.EndsWith("Serverless", StringComparison.Ordinal) ? ProfileSourceAccess.Template : ProfileSourceAccess.Manual,
                Note: source.Key.Contains("WARP", StringComparison.Ordinal) ? "WARP requires local registration." :
                    source.Key.EndsWith("Serverless", StringComparison.Ordinal) ? "Direct serverless rules serve as a reference." : null)),
            .. new[] { "mci", "mtn" }.SelectMany(carrier => Enumerable.Range(1, 4).Select(index =>
                new PublicProfileSource($"MahsaNet · {carrier.ToUpperInvariant()} {index}", "V2Ray",
                    raw + $"mahsanet/MahsaFreeConfig/main/{carrier}/sub_{index}.txt", true))),
            .. new[] { "all", "ca", "us", "de", "ch", "ae", "ru", "hk", "jp" }.Select(country =>
                new PublicProfileSource("V2Nodes · " + (country == "all" ? "All countries" : country.ToUpperInvariant()),
                    "V2Ray · public subscription", "https://www.v2nodes.com/subscriptions/country/" + country + "/", true,
                    country == "all" ? "https://www.v2nodes.com/" : "https://www.v2nodes.com/country/" + country + "/",
                    Note: "The app reads the currently published key on the V2Nodes homepage.",
                    PublishedCountry: country)),
            .. webProxies.Select(site => new PublicProfileSource(site.Name, "Web-Proxy", "https://" + site.Host, false,
                Access: ProfileSourceAccess.WebProxy, Note: site.Name is "Whoer" or "ProxySite" ?
                    "When automated matching came HTTP 403. open if necessary in the browser." :
                    "Browser service for accessing web pages.")),
            .. providers.Select(site => new PublicProfileSource(site.Name, "Proxy Offer", "https://" + site.Host, false,
                Access: ProfileSourceAccess.Account))];
    }

    public async Task<ImportResult> ImportPublicProfileSource(PublicProfileSource source, CancellationToken token)
    {
        if (!source.Importable || !PublicProfileSources.Contains(source))
            throw new FormatException(I18n.Diagnostic("This source refers to a provider website.", "7c2f509ff988"));
        if (source.Name == "Hiddify · Mahsa")
            return await ImportHiddifySource(source.Name, WebUrl(source.Url), activate: true, cancellation: token);
        var uri = await ResolvePublicFeedUrl(source, token);
        return await ThroughService(uri, async (client, _, ct) =>
        {
            if (source.Format is PublicSourceFormat.VpnBook or PublicSourceFormat.GitHubOpenVpn)
                return await ImportPublishedOpenVpn(client, uri, source, ct);
            var protocolFile = Path.GetFileName(uri.AbsolutePath);
            var audience = source.Name.StartsWith("MahsaNet", StringComparison.Ordinal) ||
                source.Name.StartsWith("IRV2ray", StringComparison.Ordinal) || source.Name.EndsWith(" Iran", StringComparison.Ordinal) ? "ir" :
                source.Name.EndsWith("Russia", StringComparison.Ordinal) ? "ru" :
                source.Name.EndsWith("China", StringComparison.Ordinal) ? "cn" : null;
            var data = await ReadPublicSource(client, uri, source, ct);
            data = ExtractPublicSource(data, source.Format);
            return ImportRememberedList(data, source.Name, protocolFile, sourceRegion: audience, activate: true);
        }, token, timeLimit: TimeSpan.FromSeconds(35));
    }

    public async Task<Uri> ResolvePublicFeedUrl(PublicProfileSource source, CancellationToken token)
    {
        if (!source.Importable || !PublicProfileSources.Contains(source))
            throw new FormatException(I18n.Diagnostic("This source does not have a set up feed.", "86aad71382c5"));
        if (source.PublishedCountry is not { } country) return WebUrl(source.Url);
        var home = new Uri("https://www.v2nodes.com/");
        return await ThroughService(home, async (client, _, ct) =>
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, home);
            request.Options.Set(Transport.NoRedirect, true);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();
            await using var body = await response.Content.ReadAsStreamAsync(ct);
            var html = await Profiles.ReadAsync(body, ct);
            return ReadPublishedV2NodesFeed(html, country);
        }, token, timeLimit: TimeSpan.FromSeconds(24));
    }

    private static Uri ReadPublishedV2NodesFeed(string html, string country)
    {
        var page = WebUtility.HtmlDecode(html).Replace("\\/", "/", StringComparison.Ordinal);
        var links = Regex.Matches(page,
            """(?:https://www\.v2nodes\.com)?/subscriptions/country/all/\?key=([A-Za-z0-9_-]{8,128})(?=[\s"'<>]|$)""",
            RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        var published = links.Select(link => link.Groups[1].Value).Distinct(StringComparer.Ordinal).ToArray();
        if (published.Length != 1)
            throw new IOException(I18n.Diagnostic("On the V2Nodes homepage, there is currently no clear public subscription linked.", "6d9e1713242a"));
        return new Uri($"https://www.v2nodes.com/subscriptions/country/{country}/?key={published[0]}");
    }

    private static async Task<string> ReadVpnGatePrefix(Stream stream, CancellationToken token)
    {
        var sample = new byte[512 * 1024];
        int used = await stream.ReadAtLeastAsync(sample, sample.Length, false, token);
        if (used == sample.Length) used = Array.LastIndexOf(sample, (byte)'\n') + 1;
        return Encoding.UTF8.GetString(sample, 0, used).TrimStart('\uFEFF');
    }

    public async Task<ImportResult> ImportPublicProfileFiles(string[] paths, CancellationToken token, ProfileImportGrouping? grouping = null)
    {
        ImportResult total = new(0, 0, []);
        foreach (var path in paths)
        {
            token.ThrowIfCancellationRequested();
            var name = Path.GetFileName(path);
            try
            {
                await using var input = File.OpenRead(path);
                var text = await Profiles.ReadAsync(input, token);
                var result = ImportRememberedList(PastedNodes(text, name), name, path, grouping);
                total = total with { Added = total.Added + result.Added, Duplicates = total.Duplicates + result.Duplicates };
                total.Errors.AddRange(result.Errors.Take(3).Select(error => $"{name} · {error}"));
            }
            catch (Exception error) when (error is IOException or FormatException or UnauthorizedAccessException)
            { total.Errors.Add($"{name} · File could not be imported."); }
        }
        return total;
    }

    public async Task<ImportResult> ImportOpenVpnWithLogin(string path, string user, string password, CancellationToken token)
    {
        if (!path.EndsWith(".ovpn", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(user) ||
            string.IsNullOrWhiteSpace(password) || user.Any(char.IsControl) || password.Any(char.IsControl) ||
            user.Contains('<') || password.Contains('<'))
            throw new FormatException(I18n.Diagnostic("Provide a .ovpn file, username and password without line break or pointed bracket.", "578e16fd04b6"));
        await using var input = File.OpenRead(path);
        var text = await Profiles.ReadAsync(input, token);
        if (text.Contains("<auth-user-pass>", StringComparison.OrdinalIgnoreCase))
            throw new FormatException(I18n.Diagnostic("The file contains already embedded access data.", "793440026bd8"));
        return Import([($"{text.TrimEnd()}\n<auth-user-pass>\n{user}\n{password}\n</auth-user-pass>\n", Path.GetFileName(path))],
            enabled: false, sourceName: Path.GetFileName(path));
    }

    private static string PastedNodes(string text, string name)
    {
        if (!name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)) return text;
        string[] schemes = ["ss", "vless", "vmess", "trojan", "hysteria2", "hy2", "tuic", "anytls", "juicity", "naive"];
        var lines = text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var nodes = lines.Where(line => Array.Exists(schemes, scheme =>
            line.StartsWith(scheme + "://", StringComparison.OrdinalIgnoreCase) ||
            line.StartsWith(scheme + "\\://", StringComparison.OrdinalIgnoreCase))).ToArray();
        return nodes.Length > 0 ? string.Join('\n', nodes) : text;
    }

    private static string? NormalizeProxyExport(string text)
    {
        List<string> links = [];
        if (text.TrimStart().StartsWith('[') || text.TrimStart().StartsWith('{'))
        {
            JsonNode? json;
            try { json = JsonNode.Parse(text); }
            catch (System.Text.Json.JsonException) { return null; }
            var records = json as JsonArray;
            if (json is JsonObject root)
                records = (root["data"] ?? root["proxies"]) as JsonArray;
            if (records is null || !records.OfType<JsonObject>().Any(row => row["ip"] is not null && row["port"] is not null))
                return null;
            foreach (var row in records.OfType<JsonObject>())
            {
                var kind = row["protocols"] ?? row["protos"] ?? row["protocol"] ?? row["type"];
                var kinds = kind is JsonArray multi ? multi.Select(value => value?.ToString()) : [kind?.ToString()];
                var country = (row["country_code"] ?? row["country"])?.ToString();
                foreach (var protocol in kinds) Add(row["ip"]?.ToString(), row["port"]?.ToString(), protocol, country);
            }
        }
        else
        {
            var rows = text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (rows.Length == 0) return null;
            var separator = rows[0].Contains(';') ? ';' : ',';
            var header = rows[0].Split(separator).Select(value => value.Trim(' ', '"').ToLowerInvariant()).ToArray();
            int ip = Array.IndexOf(header, "ip"), port = Array.IndexOf(header, "port");
            if (ip < 0 || port < 0) return null;
            int kind = Array.FindIndex(header, field => field is "type" or "protocol");
            int country = Array.FindIndex(header, field => field is "country_code" or "countrycode");
            foreach (var row in rows.Skip(1))
            {
                var fields = row.Split(separator).Select(value => value.Trim(' ', '"')).ToArray();
                if (fields.Length != header.Length) continue;
                var region = country < 0 ? null : fields[country];
                if (kind >= 0) Add(fields[ip], fields[port], fields[kind], region);
                else
                    foreach (var protocol in new[] { "http", "ssl", "socks4", "socks5" })
                    {
                        var column = Array.IndexOf(header, protocol);
                        if (column >= 0 && fields[column].ToLowerInvariant() is "true" or "1" or "yes")
                            Add(fields[ip], fields[port], protocol == "ssl" ? "http" : protocol, region);
                    }
            }
        }
        return string.Join('\n', links.Distinct(StringComparer.Ordinal).Take(4000));

        void Add(string? ip, string? port, string? protocol, string? country)
        {
            protocol = protocol?.Trim().ToLowerInvariant();
            if (protocol is not ("http" or "https" or "socks4" or "socks5") ||
                !IPAddress.TryParse(ip, out var address) || !IsPublicTrackerAddress(address) ||
                !int.TryParse(port, out int number) || number is < 1 or > 65535) return;
            // Public checker feeds use HTTPS for HTTP proxies that support HTTPS CONNECT.
            if (protocol == "https") protocol = "http";
            var uri = new UriBuilder(protocol, address.ToString(), number);
            if (country is { Length: 2 } && country.All(char.IsAsciiLetter))
            {
                string flag = string.Concat(country.ToUpperInvariant().Select(character => char.ConvertFromUtf32(0x1F1E6 + character - 'A')));
                uri.Fragment = $"{flag} {uri.Host}:{number}";
            }
            links.Add(uri.Uri.AbsoluteUri);
        }
    }
}
