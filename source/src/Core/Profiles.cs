using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace MultiTunnelDL.Core;

public sealed record ImportResult(int Added, int Duplicates, List<string> Errors)
{
    [System.Text.Json.Serialization.JsonIgnore]
    internal string[] AddedProfileIds { get; init; } = [];
}

public static partial class Profiles
{
    public const int MaxBytes = 2 * 1024 * 1024;
    private static readonly HashSet<string> Protocols =
        ["vless", "vmess", "trojan", "shadowsocks", "hysteria", "hysteria2", "tuic", "ssh", "anytls", "socks", "http", "wireguard", "openvpn-client"];
    private static readonly HashSet<string> DisallowedFields =
        ["detour", "routing_mark", "bind_interface", "inet4_bind_address", "inet6_bind_address",
            "network_namespace", "protect_path", "domain_resolver", "on_demand", "udp_mapping",
            "certificate_provider", "ech",
            "server_fingerprint_sha256"];
    public static async Task<string> ReadAsync(Stream stream, CancellationToken cancellationToken = default)
    {
        using var output = new MemoryStream();
        var buffer = new byte[8192];
        int count;
        while ((count = await stream.ReadAsync(buffer, cancellationToken)) != 0)
        {
            if (output.Length + count > MaxBytes) throw new FormatException(I18n.Diagnostic("File or source is larger than 2 MiB.", "bb2c66966cd4"));
            output.Write(buffer, 0, count);
        }
        return new UTF8Encoding(false, true).GetString(output.ToArray()).TrimStart('\uFEFF').Trim();
    }

    public static List<Profile> Parse(string text, string name, List<string> errors, string? npvPassword = null)
    {
        text = text.Trim();
        bool openNpv = text.StartsWith("NPVO1\n", StringComparison.Ordinal) || text.StartsWith("NPVO1\r\n", StringComparison.Ordinal);
        if (openNpv || text.StartsWith("NPVT1", StringComparison.Ordinal))
        {
            return ParseEntries(openNpv ? Npvt.ReadOpenExport(text) : Npvt.Read(text, npvPassword), (entry, index) =>
            {
                var item = entry!.AsObject();
                if (openNpv) Npvt.CheckOpenProfile(item);
                var result = XrayProfiles.FromNpv(item, out var label, out var hardened, openNpv ? null : npvPassword);
                RecordTls(hardened, index, errors);
                return Xray(result, label) with { SourceName = Path.GetFileName(name) };
            }, errors);
        }
        if (text.StartsWith("NPVT", StringComparison.Ordinal) || text.StartsWith("NPVS", StringComparison.Ordinal) ||
            text.StartsWith("NPVO", StringComparison.Ordinal) ||
            (new[] { ".npvt", ".npvs", ".npvo", ".npv4" }.Contains(Path.GetExtension(name).ToLowerInvariant()) &&
             !text.StartsWith('{') && !text.Contains("://", StringComparison.Ordinal)))
            throw new FormatException(I18n.Diagnostic("NPV container: Please use an authorized export as a proxy link or sing-box outbound.", "e391bcf9416d"));
        if (HasWireGuardHeader(text))
            return [WireGuard(text, Path.GetFileNameWithoutExtension(name))];
        if (Path.GetExtension(name).Equals(".ovpn", StringComparison.OrdinalIgnoreCase) ||
            text.StartsWith("client\n", StringComparison.OrdinalIgnoreCase) ||
            text.StartsWith("client\r\n", StringComparison.OrdinalIgnoreCase))
            return [Outbound(OpenVpn.Parse(text, Path.GetFileNameWithoutExtension(name)), name) with
                { Share = text, ShareExtension = ".ovpn" }];
        if (text.StartsWith('{') || text.StartsWith('['))
        {
            var data = JsonNode.Parse(text, documentOptions: new JsonDocumentOptions
                { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            if (data is JsonObject psiphon && psiphon["PropagationChannelId"] is not null && psiphon["SponsorId"] is not null)
                return [PsiphonProfile(new JsonObject { ["config"] = psiphon.DeepClone() }, name)];
            if (data is JsonObject xray && (xray["protocol"] is not null || xray["outbounds"] is JsonArray xrays &&
                xrays.OfType<JsonObject>().Any(item => item["protocol"] is not null)))
            {
                var result = XrayProfiles.Native(xray, out var hardened);
                RecordTls(hardened, 1, errors);
                return [Xray(result, xray["tag"]?.ToString() ?? Path.GetFileNameWithoutExtension(name))];
            }
            var entries = data is JsonArray array ? array.AsEnumerable() : data is JsonObject obj &&
                (obj["outbounds"] is JsonArray || obj["endpoints"] is JsonArray)
                ? (obj["outbounds"] as JsonArray ?? []).Concat(obj["endpoints"] as JsonArray ?? [])
                : [data];
            return ParseEntries(entries, (entry, index) =>
            {
                var obj = entry!.AsObject();
                return obj["protocol"] is not null
                    ? Xray(XrayProfiles.Native(obj, out _), obj["tag"]?.ToString() ?? Path.GetFileNameWithoutExtension(name))
                    : Outbound(obj, name);
            }, errors);
        }
        if (!text.Contains("://", StringComparison.Ordinal))
        {
            try
            {
                var decoded = new UTF8Encoding(false, true).GetString(Base64(text));
                if (decoded.Contains("://", StringComparison.Ordinal)) text = decoded;
            }
            catch (Exception e) when (e is FormatException or DecoderFallbackException) { }
        }
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(line => !line.StartsWith('#') && !line.StartsWith(';'))
            .SelectMany(line => Regex.Split(line, @"\s+(?=[a-zA-Z][a-zA-Z0-9+.-]*\\?://)")
                .Select(item => item.Trim().TrimEnd('\\').Replace("\\://", "://", StringComparison.Ordinal)));
        return ParseEntries(lines, (line, index) => Proxy(line, name, index, errors), errors);
    }

    private static List<Profile> ParseEntries<T>(IEnumerable<T> entries, Func<T, int, Profile> parse, List<string> errors)
    {
        List<Profile> result = [];
        int index = 0;
        foreach (var entry in entries)
        {
            index++;
            if (index > 4000) { errors.Add("A maximum of 4,000 entries per source."); break; }
            try { result.Add(parse(entry, index)); }
            catch (Exception e) when (e is FormatException or JsonException or InvalidOperationException or ArgumentException or NullReferenceException)
            {
                if (errors.Count < 30) errors.Add($"Entry {index}: { (e is FormatException ? e.Message : "Invalid profile.") }");
            }
        }
        if (index == 0) errors.Add("No profiles found.");
        return result;
    }

    private static Profile Proxy(string value, string name, int index, List<string> errors)
    {
        var separator = value.IndexOf("://", StringComparison.Ordinal);
        var scheme = separator > 0 ? value[..separator].ToLowerInvariant() : "";
        if (scheme == "vpn") return AmneziaLink(value[(separator + 3)..], name);
        if (scheme is "juicity" or "sq" or "shadowquic" or "gooserelay")
            return HiddifyLink(value, scheme, name, index, errors);
        if (scheme == "snell") return SnellLink(value, name);
        if (scheme is "naive" or "naive+https" or "naive+quic" or "mieru" or "mierus")
            return AdditionalHiddifyLink(value, scheme, name, index, errors);
        if (scheme is "tuic" or "anytls" or "hysteria")
            return OlderTlsLink(value, scheme, name, index, errors);
        if (Regex.IsMatch(value, @"^(ss|vless|vmess|trojan)://", RegexOptions.IgnoreCase))
        {
            var result = XrayProfiles.FromLink(value, out var nameFromLink, out var hardened);
            RecordTls(hardened, index, errors);
            return Xray(result, nameFromLink, hardened ? null : value);
        }
        if (Regex.IsMatch(value, @"^(?:\[[0-9a-fA-F:]+\]|[\w.-]+):\d{1,5}$", RegexOptions.CultureInvariant))
        {
            var stem = Path.GetFileNameWithoutExtension(name).ToLowerInvariant();
            if (stem is "http" or "https" or "socks4" or "socks4a" or "socks5") value = stem + "://" + value;
        }
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Host))
            throw new FormatException(I18n.Diagnostic("A proxy address with protocol and port is expected.", "8d45070ca3e9"));
        if ((uri.Host is "t.me" or "telegram.me" && uri.AbsolutePath is "/proxy" or "/webproxy") || uri.Scheme == "tg")
            throw new FormatException(I18n.Diagnostic("Telegram-MTProto/Webproxy will only forward Telegram traffic.", "ac8a5ea70986"));
        string kind = uri.Scheme;
        if (uri.Port <= 0 || uri.AbsolutePath is not ("" or "/"))
            throw new FormatException(I18n.Diagnostic("Invalid proxy address or port is missing.", "be019f17845e"));
        string label = uri.Fragment.Length > 1 ? Uri.UnescapeDataString(uri.Fragment[1..]) : $"{uri.Host}:{uri.Port}";

        if (kind is "http" or "https" or "socks5" or "socks4" or "socks4a")
        {
            if (uri.Query.Length != 0) throw new FormatException(I18n.Diagnostic("HTTP/SOCKS proxy addresses do not support parameters.", "d2ae349efced"));
            if (kind.StartsWith("socks") && !uri.Authority[(uri.Authority.LastIndexOf(']') + 1)..].Contains(':'))
                throw new FormatException(I18n.Diagnostic("SOCKS port is missing.", "b5908c27ecbc"));
            var proxy = new UriBuilder(uri) { Fragment = "", Path = "" }.Uri.AbsoluteUri;
            return Make(label, kind, proxy);
        }

        if (kind is not ("hysteria2" or "hy2"))
            throw new FormatException(I18n.Diagnostic("Unsupported link. Use sing-box-JSON for this protocol.", "976cad1de472"));

        var query = ParseQuery(uri.Query);
        if (query.Keys.Any(key => key is not ("sni" or "obfs" or "obfs-password" or "insecure" or "allowInsecure")))
            throw new FormatException(I18n.Diagnostic("Further transport options please import as sing-box-JSON.", "b7138eff118b"));
        if (uri.UserInfo.Length == 0) throw new FormatException(I18n.Diagnostic("Key or user identification is missing.", "60e26ff2a864"));
        var entry = new JsonObject
        {
            ["type"] = "hysteria2", ["tag"] = label, ["server"] = uri.IdnHost, ["server_port"] = uri.Port,
            ["password"] = Uri.UnescapeDataString(uri.UserInfo),
            ["tls"] = new JsonObject { ["enabled"] = true, ["server_name"] = query.GetValueOrDefault("sni", uri.IdnHost) }
        };
        if (query.GetValueOrDefault("obfs") == "salamander" && query.TryGetValue("obfs-password", out var secret))
            entry["obfs"] = new JsonObject { ["type"] = "salamander", ["password"] = secret };
        RecordTls(query.GetValueOrDefault("insecure") == "1" || query.GetValueOrDefault("allowInsecure") == "1", index, errors);
        return Outbound(entry, name);
    }

    internal static Dictionary<string, string> ParseQuery(string query)
    {
        Dictionary<string, string> result = new(StringComparer.OrdinalIgnoreCase);
        foreach (var item in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = item.Split('=', 2);
            result[Uri.UnescapeDataString(pair[0])] = pair.Length == 2 ? Uri.UnescapeDataString(pair[1]) : "";
        }
        return result;
    }

    private static Profile Outbound(JsonObject entry, string name)
    {
        var kind = entry["type"]?.GetValue<string>() ?? "";
        if (kind == "psiphon") return PsiphonProfile(entry, name);
        if (!Protocols.Contains(kind) && !HiddifyProtocols.Contains(kind))
            throw new FormatException(I18n.Diagnostic("No supported single tunnel exit.", "5502ef66fd32"));
        CheckFields(entry);
        if (HiddifyProtocols.Contains(kind)) CheckHiddifyFields(entry, kind);
        var label = entry["tag"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(label))
            label = entry["server"]?.GetValue<string>() ?? Path.GetFileNameWithoutExtension(name);
        entry["tag"] = "tunnel";
        if (kind is "wireguard" or "openvpn-client") entry["system"] = false;
        if (kind == "awg") entry["useIntegratedTun"] = false;
        return Make(label, RuntimeType(kind), entry.ToJsonString(),
            identityType: HiddifyProtocols.Contains(kind) ? "hiddify/" + kind : null);
    }

    internal static string RuntimeType(string kind) => (kind is "awg" or "juicity" or "shadowquic" or "gooserelay" or "mieru" or "psiphon"
        ? "upstream/" : "sing-box/") + kind;

    private static void CheckFields(JsonNode? node)
    {
        if (node is JsonArray array)
            foreach (var item in array) CheckFields(item);
        if (node is not JsonObject obj) return;
        foreach (var (key, value) in obj)
        {
            if (key.EndsWith("_path", StringComparison.Ordinal) || DisallowedFields.Contains(key) ||
                key is "plugin" or "plugin_opts" or "insecure")
                throw new FormatException($"{I18n.Diagnostic("The sing-box option", "cec92354bf8d")}{key}{I18n.Diagnostic("“ is not supported for imported profiles.”", "a861715f2965")}");
            CheckFields(value);
        }
    }

    internal static byte[] Base64(string text)
    {
        var encoded = new string(text.Where(character => !char.IsWhiteSpace(character)).ToArray()).Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(encoded.PadRight((encoded.Length + 3) / 4 * 4, '='));
    }

    private static void RecordTls(bool hardened, int index, List<string> errors)
    {
        if (hardened && errors.Count < 30) errors.Add($"Entry {index}: TLS certificate check remains activated.");
    }

    private static Profile Xray(JsonObject entry, string label, string? share = null) =>
        Make(label, "xray/" + entry["protocol"]!.GetValue<string>(), entry.ToJsonString(),
            share ?? XrayProfiles.TryShare(entry, label));

    private static Profile Make(string name, string type, string data, string? share = null, string? identityType = null)
    {
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes((identityType ?? type) + "\n" + data)))[..16].ToLowerInvariant();
        var cleanName = new string(name.Where(character => !char.IsControl(character)).Take(100).ToArray());
        return new(id, cleanName.Length == 0 ? type : cleanName, type, data) { Share = share };
    }

    private static bool HasWireGuardHeader(string text)
    {
        foreach (var line in text.AsSpan().EnumerateLines())
        {
            var trimmed = line.Trim();
            if (trimmed.IsEmpty || trimmed[0] is '#' or ';') continue;
            return trimmed.Equals("[Interface]", StringComparison.OrdinalIgnoreCase);
        }
        return false;
    }

    private static Profile WireGuard(string text, string name)
    {
        Dictionary<string, string> current = new(StringComparer.OrdinalIgnoreCase);
        var config = current;
        List<Dictionary<string, string>> peers = [];
        foreach (var line in text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.StartsWith('#') || line.StartsWith(';')) continue;
            if (line.Equals("[Interface]", StringComparison.OrdinalIgnoreCase)) { current = config; continue; }
            if (line.Equals("[Peer]", StringComparison.OrdinalIgnoreCase))
            {
                current = new(StringComparer.OrdinalIgnoreCase);
                peers.Add(current);
                continue;
            }
            var pair = line.Split('=', 2, StringSplitOptions.TrimEntries);
            if (pair.Length != 2) throw new FormatException(I18n.Diagnostic("Invalid row in the WireGuard configuration.", "8b4ecbcd1980"));
            current[pair[0]] = pair[1];
        }
        if (peers.Count == 0 || !config.ContainsKey("PrivateKey") || !config.ContainsKey("Address"))
            throw new FormatException(I18n.Diagnostic("WireGuard requires interface addresses, a key and at least one peer.", "fa2efe3e500a"));
        var awg = AwgOptions(config);
        if (config.Keys.Any(key => !new[] { "PrivateKey", "Address", "DNS", "MTU", "Table", "SaveConfig", "Name" }
            .Contains(key, StringComparer.OrdinalIgnoreCase) && !awg.ContainsKey(AwgKey(key))))
            throw new FormatException(I18n.Diagnostic("WireGuard interface contains unknown or system-wide options.", "20871926c2f5"));

        JsonArray peerList = [];
        foreach (var peer in peers)
        {
            if (!peer.TryGetValue("Endpoint", out var value) || !Uri.TryCreate("udp://" + value, UriKind.Absolute, out var endpoint)
                || endpoint.Port <= 0 || !peer.ContainsKey("PublicKey") || !peer.ContainsKey("AllowedIPs"))
                throw new FormatException(I18n.Diagnostic("WireGuard peers need endpoint, PublicKey and AllowedIPs.", "49bf0b54ed95"));
            var entry = new JsonObject
            {
                ["address"] = endpoint.IdnHost, ["port"] = endpoint.Port,
                ["public_key"] = peer["PublicKey"], ["allowed_ips"] = SplitList(peer["AllowedIPs"])
            };
            if (peer.TryGetValue("PresharedKey", out var key))
                entry[awg.Count > 0 ? "preshared_key" : "pre_shared_key"] = key;
            var keepalive = peer.GetValueOrDefault("PersistentKeepalive");
            if (ushort.TryParse(keepalive, out var seconds))
                entry["persistent_keepalive_interval"] = seconds;
            else if (!string.IsNullOrEmpty(keepalive))
            {
                var bounds = keepalive.Split('-', 2);
                if (awg.Count == 0 || bounds.Length != 2 || !ushort.TryParse(bounds[0], out var minimum) ||
                    !ushort.TryParse(bounds[1], out var maximum) || minimum > maximum)
                    throw new FormatException(I18n.Diagnostic("Invalid WireGuard or AmneziaWG Keeppalive.", "4b2966bfe18e"));
                entry["persistent_keepalive_interval"] = $"{minimum}-{maximum}";
            }
            if (peer.Keys.Any(field => !new[] { "PublicKey", "AllowedIPs", "Endpoint", "PresharedKey", "PersistentKeepalive" }
                .Contains(field, StringComparer.OrdinalIgnoreCase)))
                throw new FormatException(I18n.Diagnostic("WireGuard-Peer contains unknown options.", "5ab25409c988"));
            peerList.Add(entry);
        }
        var outbound = new JsonObject
        {
            ["type"] = awg.Count == 0 ? "wireguard" : "awg", ["tag"] = config.GetValueOrDefault("Name", name),
            ["address"] = SplitList(config["Address"]), ["private_key"] = config["PrivateKey"], ["peers"] = peerList
        };
        if (awg.Count == 0) outbound["workers"] = 1;
        else outbound["awg"] = awg;
        if (int.TryParse(config.GetValueOrDefault("MTU"), out var mtu)) outbound["mtu"] = mtu;
        return Outbound(outbound, name) with { Share = text, ShareExtension = ".conf" };
    }

    private static JsonArray SplitList(string text) => new(text
        .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
        .Select(value => (JsonNode?)JsonValue.Create(value)).ToArray());
}
