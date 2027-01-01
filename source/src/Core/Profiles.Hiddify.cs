using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace MultiTunnelDL.Core;

public static partial class Profiles
{
    private const int AmneziaPayloadLimit = 1024 * 1024;
    private const string GooseDefault = "216.239.38.120:443";
    private static readonly HashSet<string> HiddifyProtocols =
        ["awg", "juicity", "shadowquic", "gooserelay", "snell", "naive", "mieru"];
    private static readonly HashSet<string> AwgNumbers = ["jc", "jmin", "jmax", "s1", "s2", "s3", "s4"];
    private static readonly HashSet<string> AwgStrings =
        ["h1", "h2", "h3", "h4", "i1", "i2", "i3", "i4", "i5", "ip", "id", "ib",
         "header_protection_key", "content_padding_addition", "rekey_after_time", "rekey_timeout",
         "reject_after_time", "keepalive_timeout", "max_handshake_attempts"];
    private static readonly HashSet<string> AwgBooleans = ["random_trailers", "disable_cookies"];

    private static Profile HiddifyLink(string value, string scheme, string name, int index, List<string> errors)
    {
        if (scheme == "gooserelay") value = Regex.Replace(value, @"@(?=[?#]|$)", "@" + GooseDefault, RegexOptions.None);
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.AbsolutePath is not ("" or "/"))
            throw new FormatException(I18n.Diagnostic("Invalid Hiddify profile link.", "0fac4b4c86d5"));
        var query = ParseQuery(uri.Query);
        string Option(params string[] names) => names.Select(key => query.GetValueOrDefault(key)).FirstOrDefault(
            option => !string.IsNullOrWhiteSpace(option)) ?? "";
        var host = uri.IdnHost;
        var port = uri.IsDefaultPort ? 443 : uri.Port;
        if (port is < 1 or > 65535 || (scheme != "gooserelay" && Uri.CheckHostName(host) == UriHostNameType.Unknown))
            throw new FormatException(I18n.Diagnostic("Invalid Hiddify server or port.", "dd9c7c96b64f"));

        var credentials = uri.UserInfo.Split(':', 2);
        var user = Uri.UnescapeDataString(credentials[0]);
        var password = credentials.Length == 2 ? Uri.UnescapeDataString(credentials[1]) : "";
        var label = uri.Fragment.Length > 1 ? Uri.UnescapeDataString(uri.Fragment[1..]) : scheme;
        var entry = new JsonObject { ["type"] = scheme == "sq" ? "shadowquic" : scheme, ["tag"] = label };
        if (scheme == "gooserelay")
        {
            var key = Option("tunnel_key", "key");
            if (key.Length == 0) key = user;
            if (!Regex.IsMatch(key, @"\A[0-9a-fA-F]{64}\z"))
                throw new FormatException(I18n.Diagnostic("GooseRelay expects a 64-digit hexadecimal key.", "c439d45c40a2"));
            var scripts = Option("script", "scripts", "script_keys", "script_key")
                .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Select(GooseScript).Distinct(StringComparer.Ordinal).ToArray();
            if (scripts.Length is 0 or > 32) throw new FormatException(I18n.Diagnostic("GooseRelay expects up to 32 script IDs.", "24fe4ac1ab01"));
            entry["script_keys"] = new JsonArray(scripts.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray());
            entry["tunnel_key"] = key;
            var front = Option("google_host");
            entry["google_host"] = front.Length > 0 ? front : host.Length == 0 ? GooseDefault : HostPort(host, port);
            PutList(entry, "sni", Option("sni"));
            return Outbound(entry, name);
        }

        if (user.Length == 0 || password.Length == 0 || (scheme == "juicity" && !Guid.TryParse(user, out _)))
            throw new FormatException(I18n.Diagnostic("User ID and password for the Hiddify output are missing or invalid.", "661e0a9bd201"));
        if (Option("ech", "nosni").Length > 0)
            throw new FormatException(I18n.Diagnostic("This import does not support an ECH or no-SNI option for Hiddify links.", "7b2e0d9f5a5c"));
        entry["server"] = host;
        entry["server_port"] = port;
        entry[scheme == "juicity" ? "uuid" : "username"] = user;
        entry["password"] = password;
        PutText(entry, "congestion_control", Option("congestion_control", "cc").ToLowerInvariant());
        var sni = Option("sni", "server_name", "peer");
        if (scheme == "juicity")
        {
            var tls = new JsonObject { ["enabled"] = true, ["server_name"] = sni.Length == 0 ? host : sni };
            PutList(tls, "alpn", Option("alpn"));
            entry["tls"] = tls;
            PutText(entry, "pinned_certchain_sha256", Option("pinned_certchain_sha256", "pinnedcertchainsha256"));
            var underlay = Option("underlay");
            if (underlay.Length > 0)
                entry["underlay"] = underlay.ToLowerInvariant() switch
                {
                    "1" or "true" => true,
                    "0" or "false" => false,
                    _ => throw new FormatException(I18n.Diagnostic("Juicity expects underlay=1 or underlay=0.", "61a86ed4bc1d"))
                };
        }
        else
        {
            entry["server_name"] = sni.Length == 0 ? host : sni;
            PutList(entry, "alpn", Option("alpn"));
            var mode = Option("udp_mode");
            if (mode is not ("" or "stream" or "datagram"))
                throw new FormatException(I18n.Diagnostic("ShadowQUIC expects udp_mode=stream or datagram.", "21164c4712cf"));
            if (mode != "datagram") entry["udp_over_stream"] = true;
            if (query.TryGetValue("zero_rtt", out var zeroRtt) && (zeroRtt.Length == 0 || True(zeroRtt)))
                entry["zero_rtt_handshake"] = true;
        }
        RecordTls(True(Option("allow_insecure", "insecure")), index, errors);
        return Outbound(entry, name);
    }

    private static bool True(string value) => value == "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase);

    private static Profile SnellLink(string value, string name)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || Uri.CheckHostName(uri.IdnHost) == UriHostNameType.Unknown ||
            uri.AbsolutePath is not ("" or "/") || (!uri.IsDefaultPort && (uri.Port is < 1 or > 65535)))
            throw new FormatException(I18n.Diagnostic("Invalid Snell Link.", "6443de3f6b2b"));
        var query = ParseQuery(uri.Query);
        var login = Uri.UnescapeDataString(uri.UserInfo);
        var psk = query.GetValueOrDefault("psk", "");
        var userKey = query.GetValueOrDefault("userkey", psk.Length == 0 ? "" : login);
        if (psk.Length == 0) psk = login;
        if (psk.Length == 0) throw new FormatException(I18n.Diagnostic("Snell needs a pre-shared key.", "5a239a4053ef"));
        var version = query.GetValueOrDefault("version", "4");
        var entry = new JsonObject
        {
            ["type"] = "snell", ["tag"] = uri.Fragment.Length > 1 ? Uri.UnescapeDataString(uri.Fragment[1..]) : "Snell",
            ["server"] = uri.IdnHost, ["server_port"] = uri.IsDefaultPort ? 443 : uri.Port, ["psk"] = psk
        };
        entry["version"] = version switch
        {
            "4" or "5" => 4, "6" => 6, _ => throw new FormatException(I18n.Diagnostic("The Snell link requires version 4, 5 or 6.", "0c5f54e3ffc9"))
        };
        PutText(entry, "userkey", userKey);
        if (True(query.GetValueOrDefault("reuse", ""))) entry["reuse"] = true;
        if (version == "6")
        {
            var mode = query.GetValueOrDefault("mode", "");
            if (mode is not ("" or "default" or "unshaped"))
                throw new FormatException(I18n.Diagnostic("This Snell 6 mode is not supported.", "99adde74f207"));
            PutText(entry, "mode", mode);
        }
        else
        {
            var obfs = query.GetValueOrDefault("obfs", query.GetValueOrDefault("obfsmode", ""));
            if (obfs is not ("" or "none" or "http" or "tls"))
                throw new FormatException(I18n.Diagnostic("Unknown Snell-Obfs mode.", "f23c158e18a9"));
            PutText(entry, "obfs_mode", obfs);
            PutText(entry, "obfs_host", query.GetValueOrDefault("obfs-host", query.GetValueOrDefault("obfshost", "")));
        }
        return Outbound(entry, name);
    }

    private static Profile AdditionalHiddifyLink(string value, string scheme, string name, int index, List<string> errors)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || Uri.CheckHostName(uri.IdnHost) == UriHostNameType.Unknown ||
            uri.AbsolutePath is not ("" or "/") || (!uri.IsDefaultPort && (uri.Port is < 1 or > 65535)))
            throw new FormatException(I18n.Diagnostic("Invalid Hiddify link.", "def7d4fc8e61"));
        var auth = uri.UserInfo.Split(':', 2);
        if (auth.Length != 2 || auth.Any(part => part.Length == 0))
            throw new FormatException(I18n.Diagnostic("Username and password missing.", "f8c23f04f5a8"));
        var mieru = scheme is "mieru" or "mierus";
        var entry = new JsonObject
        {
            ["type"] = mieru ? "mieru" : "naive", ["server"] = uri.IdnHost,
            ["tag"] = uri.Fragment.Length > 1 ? Uri.UnescapeDataString(uri.Fragment[1..]) : scheme,
            ["username"] = Uri.UnescapeDataString(auth[0]), ["password"] = Uri.UnescapeDataString(auth[1])
        };
        var query = ParseQuery(uri.Query);
        if (mieru)
        {
            var options = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
                .Select(pair => pair.Split('=', 2)).Where(pair => pair.Length == 2)
                .ToLookup(pair => Uri.UnescapeDataString(pair[0]), pair => Uri.UnescapeDataString(pair[1]),
                    StringComparer.OrdinalIgnoreCase);
            var protocols = options["protocol"].SelectMany(option => option.Split(',', StringSplitOptions.TrimEntries)).ToArray();
            var ports = options["port"].SelectMany(option => option.Split(',', StringSplitOptions.TrimEntries)).ToList();
            if (!uri.IsDefaultPort && protocols.Length == ports.Count + 1) ports.Insert(0, uri.Port.ToString());
            if (protocols.Length is 0 or > 64 || protocols.Length != ports.Count)
                throw new FormatException(I18n.Diagnostic("Mieru requires a port or port area for each transport.", "ad59ba25c9b6"));
            var bindings = new JsonArray();
            for (var i = 0; i < ports.Count; i++)
            {
                var protocol = protocols[i].ToUpperInvariant();
                var bounds = ports[i].Split('-');
                if (protocol is not ("TCP" or "UDP") || bounds.Length > 2 ||
                    !bounds.All(bound => ushort.TryParse(bound, out var number) && number != 0))
                    throw new FormatException(I18n.Diagnostic("Invalid Mieru port or transport.", "d4412910b998"));
                var lower = ushort.Parse(bounds[0]);
                var binding = new JsonObject { ["protocol"] = protocol };
                if (bounds.Length == 1) binding["port"] = lower;
                else if (lower <= ushort.Parse(bounds[1])) binding["portRange"] = ports[i];
                else throw new FormatException(I18n.Diagnostic("Invalid order in the Mieru port area.", "62685f25bf0e"));
                bindings.Add(binding);
            }
            entry["portBindings"] = bindings;
            PutText(entry, "multiplexing", query.GetValueOrDefault("multiplexing", ""));
            PutText(entry, "handshake_mode", query.GetValueOrDefault("handshake-mode", query.GetValueOrDefault("handshake_mode", "")));
        }
        else
        {
            if (query.GetValueOrDefault("security", "tls") != "tls" ||
                query.Keys.Any(key => key is "header" or "extraheaders" or "insecure_concurrency" or "ech" or "nosni"))
                throw new FormatException(I18n.Diagnostic("This Naive transport option is not supported when link importing.", "de41794a917e"));
            entry["server_port"] = uri.IsDefaultPort ? 443 : uri.Port;
            var tls = new JsonObject { ["enabled"] = true, ["server_name"] = query.GetValueOrDefault("sni", uri.IdnHost) };
            PutList(tls, "alpn", query.GetValueOrDefault("alpn", ""));
            entry["tls"] = tls;
            if (scheme == "naive+quic" || True(query.GetValueOrDefault("quic", ""))) entry["quic"] = true;
            PutText(entry, "quic_congestion_control", query.GetValueOrDefault("quic_congestion_control", ""));
            if (query.GetValueOrDefault("uot", "true") is not ("false" or "0"))
                entry["udp_over_tcp"] = new JsonObject { ["enabled"] = true };
            RecordTls(True(query.GetValueOrDefault("insecure", "")) || True(query.GetValueOrDefault("allowInsecure", "")), index, errors);
        }
        return Outbound(entry, name);
    }

    private static Profile OlderTlsLink(string value, string kind, string name, int index, List<string> errors)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || Uri.CheckHostName(uri.IdnHost) == UriHostNameType.Unknown ||
            uri.AbsolutePath is not ("" or "/"))
            throw new FormatException(I18n.Diagnostic("Invalid tunnel link.", "9be43e6832fb"));
        var query = ParseQuery(uri.Query).ToDictionary(pair => pair.Key.Replace("_", "", StringComparison.Ordinal),
            pair => pair.Value, StringComparer.OrdinalIgnoreCase);
        string Get(string key) => query.GetValueOrDefault(key, "");
        var sni = Get("sni");
        if (sni.Length == 0) sni = Get("peer");
        var tls = new JsonObject { ["enabled"] = true, ["server_name"] = sni.Length == 0 ? uri.IdnHost : sni };
        PutList(tls, "alpn", Get("alpn"));
        var entry = new JsonObject
        {
            ["type"] = kind, ["tag"] = uri.Fragment.Length > 1 ? Uri.UnescapeDataString(uri.Fragment[1..]) : kind,
            ["server"] = uri.IdnHost, ["server_port"] = uri.IsDefaultPort ? 443 : uri.Port, ["tls"] = tls
        };
        if (kind == "tuic")
        {
            var auth = uri.UserInfo.Split(':', 2);
            if (auth.Length != 2 || !Guid.TryParse(Uri.UnescapeDataString(auth[0]), out var uuid) || auth[1].Length == 0)
                throw new FormatException(I18n.Diagnostic("TUIC requires UUID and password.", "b8f857c753a1"));
            entry["uuid"] = uuid.ToString();
            entry["password"] = Uri.UnescapeDataString(auth[1]);
            PutText(entry, "congestion_control", Get("congestioncontrol"));
            PutText(entry, "udp_relay_mode", Get("udprelaymode"));
        }
        else if (kind == "anytls")
        {
            if (uri.UserInfo.Length == 0) throw new FormatException(I18n.Diagnostic("AnyTLS requires a password.", "e02953613966"));
            entry["password"] = Uri.UnescapeDataString(uri.UserInfo);
            if (Get("fp") is { Length: > 0 } fingerprint)
                tls["utls"] = new JsonObject { ["enabled"] = true, ["fingerprint"] = fingerprint };
        }
        else
        {
            PutText(entry, "auth_str", Get("auth"));
            var obfs = Get("obfsparam");
            if (obfs.Length == 0) obfs = Get("obfspassword");
            if (obfs.Length == 0 && Get("obfs") is not ("xplus" or "none" or "plain")) obfs = Get("obfs");
            PutText(entry, "obfs", obfs);
            foreach (var (parameter, field) in new[] { ("upmbps", "up_mbps"), ("downmbps", "down_mbps") })
                if (int.TryParse(Get(parameter), out var speed) && speed > 0) entry[field] = speed;
        }
        RecordTls(True(Get("allowinsecure")) || True(Get("insecure")), index, errors);
        return Outbound(entry, name);
    }

    internal static string HostPort(string host, int port) => host.Trim('[', ']').Contains(':')
        ? $"[{host.Trim('[', ']')}]:{port}" : $"{host}:{port}";

    private static void PutText(JsonObject entry, string key, string value)
    {
        if (value.Length > 0) entry[key] = value;
    }

    private static void PutList(JsonObject entry, string key, string value)
    {
        if (value.Length > 0) entry[key] = SplitList(value);
    }

    private static string GooseScript(string value)
    {
        if (Uri.TryCreate(value, UriKind.Absolute, out var link) &&
            link.Scheme == "https" && link.IdnHost == "script.google.com")
        {
            var segments = link.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments is ["macros", "s", var id, "exec"]) value = id;
        }
        return Regex.IsMatch(value, @"\A[A-Za-z0-9_-]{1,256}\z")
            ? value : throw new FormatException(I18n.Diagnostic("Invalid GooseRelay script ID.", "fec70f34fbfa"));
    }

    private static Profile AmneziaLink(string link, string name)
    {
        var parts = link.Split('#', 2);
        if (parts[0].Length > 2 * AmneziaPayloadLimit)
            throw new FormatException(I18n.Diagnostic("AmneziaVPN link is too big.", "4d2c7d4b24ac"));
        var bytes = Base64(Uri.UnescapeDataString(parts[0]));
        if (bytes.Length is 0 or > AmneziaPayloadLimit) throw new FormatException(I18n.Diagnostic("Invalid AmneziaVPN data.", "4212f902f2cd"));
        string text;
        try
        {
            // AmneziaVPN publishes Qt qCompress: four bytes of length, then a zlib stream.
            if (bytes.Length >= 6 && bytes[4] == 0x78 && ((bytes[4] * 256 + bytes[5]) % 31 == 0))
            {
                var length = BinaryPrimitives.ReadUInt32BigEndian(bytes);
                if (length is 0 or > AmneziaPayloadLimit) throw new FormatException(I18n.Diagnostic("AmneziaVPN data is too big.", "f2901a27e303"));
                using var input = new MemoryStream(bytes, 4, bytes.Length - 4);
                using var zip = new ZLibStream(input, CompressionMode.Decompress);
                bytes = new byte[length];
                if (zip.ReadAtLeast(bytes, bytes.Length, false) != bytes.Length || zip.ReadByte() != -1)
                    throw new FormatException(I18n.Diagnostic("AmneziaVPN length field does not match the content.", "32f58c3e0a23"));
            }
            text = new UTF8Encoding(false, true).GetString(bytes).TrimStart('﻿').Trim();
        }
        catch (Exception error) when (error is IOException or DecoderFallbackException)
        { throw new FormatException(I18n.Diagnostic("AmneziaVPN compression or text is invalid.", "f45657ece2f1")); }

        var textLabel = parts.Length == 2 ? Uri.UnescapeDataString(parts[1]) : "";
        if (text.StartsWith('{') && JsonNode.Parse(text) is JsonObject bundle)
        {
            var preferred = bundle["defaultContainer"]?.GetValue<string>();
            if (bundle["containers"] is not JsonArray containers)
                throw new FormatException(I18n.Diagnostic("AmneziaVPN export does not include client configuration.", "b944b13ac2cc"));
            text = containers.OfType<JsonObject>().OrderByDescending(container =>
                container["container"]?.GetValue<string>() == preferred).SelectMany(container => container)
                .Select(pair => (pair.Value as JsonObject)?["last_config"]?.GetValue<string>())
                .Where(config => !string.IsNullOrWhiteSpace(config))
                .Select(config => (JsonNode.Parse(config!) as JsonObject)?["config"]?.GetValue<string>())
                .FirstOrDefault(config => config?.TrimStart().StartsWith("[Interface]", StringComparison.OrdinalIgnoreCase) == true) ?? "";
            if (textLabel.Length == 0) textLabel = bundle["description"]?.GetValue<string>() ?? "";
        }
        if (!text.TrimStart().StartsWith("[Interface]", StringComparison.OrdinalIgnoreCase))
            throw new FormatException(I18n.Diagnostic("The VPN link does not contain a WireGuard or AmneziaWG client profile.", "4a773dc538ae"));
        var profile = WireGuard(text, textLabel.Length == 0 ? Path.GetFileNameWithoutExtension(name) : textLabel);
        return profile with { Share = "vpn://" + link, ShareExtension = ".txt" };
    }

    private static string AwgKey(string name)
    {
        var compact = name.Replace("_", "", StringComparison.Ordinal).ToLowerInvariant();
        return AwgStrings.Concat(AwgBooleans).FirstOrDefault(key => key.Replace("_", "", StringComparison.Ordinal) == compact) ?? compact;
    }

    private static JsonObject AwgOptions(Dictionary<string, string> source)
    {
        var result = new JsonObject();
        foreach (var (name, value) in source)
        {
            var key = AwgKey(name);
            if (AwgNumbers.Contains(key))
            {
                if (!int.TryParse(value, out var number) || number < 0)
                    throw new FormatException(I18n.Diagnostic("AmneziaWG expects a non-negative integer.", "471417637c24"));
                result[key] = number;
            }
            else if (AwgStrings.Contains(key)) result[key] = value;
            else if (AwgBooleans.Contains(key))
            {
                if (value is not ("0" or "1") && !bool.TryParse(value, out _))
                    throw new FormatException(I18n.Diagnostic("Invalid AmneziaWG switch.", "a3bf1678da1c"));
                result[key] = True(value);
            }
        }
        return result;
    }

    private static void CheckHiddifyFields(JsonObject entry, string kind)
    {
        string[] permitted = kind switch
        {
            "juicity" => ["server", "server_port", "uuid", "password", "congestion_control", "underlay", "pinned_certchain_sha256", "tls"],
            "shadowquic" => ["server", "server_port", "username", "password", "server_name", "congestion_control", "alpn", "udp_over_stream", "zero_rtt_handshake"],
            "gooserelay" => ["script_keys", "tunnel_key", "google_host", "sni", "handshake_timeout"],
            "snell" => ["server", "server_port", "version", "psk", "userkey", "reuse", "network", "obfs_mode", "obfs_host", "mode"],
            "naive" => ["server", "server_port", "username", "password", "tls", "quic", "quic_congestion_control", "udp_over_tcp"],
            "mieru" => ["server", "username", "password", "network", "portBindings", "multiplexing", "handshake_mode"],
            _ => ["address", "private_key", "mtu", "awg", "peers", "useIntegratedTun", "listen_port", "mtu_discovery"]
        };
        RejectFields(entry, permitted.Concat(["type", "tag"]));
        if (entry["tls"] is JsonObject tls) RejectFields(tls, ["enabled", "server_name", "alpn"]);
        if (entry["udp_over_tcp"] is JsonObject udpOverTcp) RejectFields(udpOverTcp, ["enabled", "version"]);
        if (entry["portBindings"] is JsonArray bindings)
            foreach (var binding in bindings.OfType<JsonObject>())
                RejectFields(binding, ["protocol", "port", "portRange"]);
        if (entry["awg"] is JsonObject awg) RejectFields(awg, AwgNumbers.Concat(AwgStrings).Concat(AwgBooleans));
        if (entry["peers"] is JsonArray peers)
            foreach (var peer in peers.OfType<JsonObject>())
                RejectFields(peer, ["address", "port", "public_key", "preshared_key", "allowed_ips", "persistent_keepalive_interval", "reserved"]);
    }

    private static void RejectFields(JsonObject entry, IEnumerable<string> permitted)
    {
        if (entry.Any(pair => !permitted.Contains(pair.Key)))
            throw new FormatException(I18n.Diagnostic("The Hiddify output contains unsupported fields.", "beedfac8dc6f"));
    }
}
