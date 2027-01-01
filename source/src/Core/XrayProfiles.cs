using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MultiTunnelDL.Core;

internal static class XrayProfiles
{
    public static JsonObject FromLink(string value, out string label, out bool hardened)
    {
        var kind = value[..value.IndexOf(':')].ToLowerInvariant();
        var input = value[(kind.Length + 3)..].Split('#', 2);
        label = input.Length == 2 ? Uri.UnescapeDataString(input[1]) : "";
        hardened = false;
        if (kind == "ss") return Shadowsocks(input[0]);
        if (kind == "vmess" && !input[0].Contains('@'))
        {
            var fields = JsonNode.Parse(Encoding.UTF8.GetString(Profiles.Base64(input[0])))!.AsObject();
            label = Text(fields, "ps");
            var mapped = new Dictionary<string, string>
            {
                ["type"] = Text(fields, "net"), ["host"] = Text(fields, "host"), ["path"] = Text(fields, "path"),
                ["security"] = Text(fields, "tls"), ["sni"] = Text(fields, "sni"), ["fp"] = Text(fields, "fp"),
                ["alpn"] = Text(fields, "alpn"), ["headerType"] = Text(fields, "type")
            };
            return Make("vmess", Text(fields, "add"), Text(fields, "port"), Text(fields, "id"),
                Text(fields, "scy"), mapped, Text(fields, "aid"));
        }
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Host.Length == 0 || uri.UserInfo.Length == 0)
            throw new FormatException(I18n.Diagnostic("Proxy link does not contain a full server address or access data.", "23c99abcd381"));
        var query = Profiles.ParseQuery(uri.Query);
        hardened = IsTrue(query.GetValueOrDefault("allowInsecure")) || IsTrue(query.GetValueOrDefault("insecure"));
        return Make(kind, uri.IdnHost, uri.Port.ToString(CultureInfo.InvariantCulture),
            Uri.UnescapeDataString(uri.UserInfo), "", query);
    }

    public static JsonObject FromNpv(JsonObject item, out string label, out bool hardened, string? password = null)
    {
        hardened = false;
        label = Text(item, "name");
        if (item["lockConfig"] is JsonObject lockConfig) Npvt.VerifyLegacyRestrictions(lockConfig, password);
        var fields = item["v2rayProfile"] as JsonObject ?? throw new FormatException(I18n.Diagnostic("No V2Ray profile in the NPVT entry.", "6b8f47ddeefa"));
        var embedded = Text(fields, "v2rayJson");
        if (embedded.Length > 0)
            return Native(JsonNode.Parse(embedded)!.AsObject(), out hardened);

        var kind = Text(fields, "configType") switch
        {
            "3" => "shadowsocks",
            "5" => "vless",
            "6" or "2" => "trojan",
            "1" => "vmess",
            _ => throw new FormatException(I18n.Diagnostic("Unknown NPV profile type.", "4be4996ae2b5"))
        };
        var query = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["type"] = Text(fields, "network"), ["path"] = Text(fields, "path"), ["host"] = Text(fields, "host"),
            ["security"] = Text(fields, "security"), ["sni"] = Text(fields, "sni"), ["fp"] = Text(fields, "fingerPrint"),
            ["alpn"] = Text(fields, "alpn"), ["flow"] = Text(fields, "flow"), ["pbk"] = Text(fields, "publicKey"),
            ["sid"] = Text(fields, "shortId"), ["spx"] = Text(fields, "spiderX"), ["mode"] = Text(fields, "xhttpMode"),
            ["serviceName"] = Text(fields, "serviceName"), ["authority"] = Text(fields, "authority"),
            ["headerType"] = Text(fields, "headerType")
        };
        hardened = query["security"] == "tls" && IsTrue(Text(fields, "insecure"));
        return Make(kind, Text(fields, "server"), Text(fields, "serverPort"), Text(fields, "password"),
            Text(fields, "method"), query, Text(fields, "alterId"));
    }

    public static JsonObject Native(JsonObject input, out bool hardened)
    {
        var nodes = input["outbounds"] is JsonArray items ? items.AsEnumerable() : [input];
        var candidates = nodes.OfType<JsonObject>().Where(item => Text(item, "protocol") is
            "vless" or "vmess" or "trojan" or "shadowsocks" or "http" or "socks" or "masque").ToArray();
        if (candidates.Length != 1) throw new FormatException(I18n.Diagnostic("Exactly one standalone Xray proxy output is required.", "341e12adf122"));
        var source = candidates[0];
        var result = new JsonObject
        {
            ["protocol"] = source["protocol"]!.DeepClone(),
            ["settings"] = source["settings"]?.DeepClone(),
            ["streamSettings"] = source["streamSettings"]?.DeepClone()
        };
        if (source["proxySettings"] is not null || source["sendThrough"] is not null || source["mux"] is JsonObject mux &&
            mux["enabled"]?.GetValue<bool>() == true)
            throw new FormatException(I18n.Diagnostic("Chained Xray outputs and special socket options are not imported.", "5cd8596c4ff1"));
        if (Text(source, "protocol") == "masque")
        {
            var stream = result["streamSettings"] as JsonObject;
            if (stream is null || Text(stream, "security") != "tls" || stream["tlsSettings"] is not JsonObject ||
                (stream["network"] ?? stream["method"])?.GetValue<string>() != "masque" ||
                result["settings"] is not JsonObject settings || Text(settings, "address").Length == 0 ||
                settings["port"] is not JsonValue port || !port.TryGetValue<int>(out var number) || number is < 1 or > 65535)
                throw new FormatException(I18n.Diagnostic("MASQUE requires a TLS output with a valid server address and port.", "11ad39220e82"));
        }
        hardened = false;
        Check(result, ref hardened);
        return result;
    }

    public static string? TryShare(JsonObject entry, string label)
    {
        var protocol = Text(entry, "protocol");
        if (protocol is not ("vless" or "trojan" or "shadowsocks")) return null;
        var settings = entry["settings"] as JsonObject;
        var stream = entry["streamSettings"] as JsonObject;
        var servers = settings?[protocol == "vless" ? "vnext" : "servers"] as JsonArray;
        if (stream is null || servers?.Count != 1 || servers[0] is not JsonObject server) return null;
        var host = Text(server, "address");
        var port = Text(server, "port");
        var authority = (host.Contains(':', StringComparison.Ordinal) ? $"[{host.Trim('[', ']')}]" : host) + ":" + port;
        string uri;
        if (protocol == "shadowsocks")
        {
            var login = Convert.ToBase64String(Encoding.UTF8.GetBytes(Text(server, "method") + ":" + Text(server, "password")))
                .TrimEnd('=').Replace('+', '-').Replace('/', '_');
            uri = $"ss://{login}@{authority}";
        }
        else
        {
            string network = Text(stream, "network");
            string security = Text(stream, "security");
            Dictionary<string, string> parameters = new() { ["type"] = network, ["security"] = security };
            string login = Text(server, "password");
            if (protocol == "vless")
            {
                if (server["users"] is not JsonArray { Count: 1 } users || users[0] is not JsonObject user) return null;
                login = Text(user, "id");
                parameters["encryption"] = Text(user, "encryption");
                parameters["flow"] = Text(user, "flow");
            }
            if (stream["tlsSettings"] is JsonObject tls)
            {
                parameters["sni"] = Text(tls, "serverName");
                parameters["fp"] = Text(tls, "fingerprint");
                if (tls["alpn"] is JsonArray alpn) parameters["alpn"] = string.Join(',', alpn.Select(value => value?.ToString()));
            }
            if (stream["realitySettings"] is JsonObject reality)
            {
                parameters["sni"] = Text(reality, "serverName");
                parameters["fp"] = Text(reality, "fingerprint");
                parameters["pbk"] = Text(reality, "publicKey");
                parameters["sid"] = Text(reality, "shortId");
                parameters["spx"] = Text(reality, "spiderX");
            }
            if (stream["wsSettings"] is JsonObject ws)
            {
                parameters["path"] = Text(ws, "path");
                parameters["host"] = Text(ws, "host");
            }
            if (stream["grpcSettings"] is JsonObject grpc)
            {
                parameters["serviceName"] = Text(grpc, "serviceName");
                parameters["authority"] = Text(grpc, "authority");
                if (grpc["multiMode"]?.GetValue<bool>() == true) parameters["mode"] = "multi";
            }
            if (stream["xhttpSettings"] is JsonObject xhttp)
            {
                parameters["path"] = Text(xhttp, "path");
                parameters["host"] = Text(xhttp, "host");
                parameters["mode"] = Text(xhttp, "mode");
                if (xhttp["extra"] is JsonNode extra) parameters["extra"] = extra.ToJsonString();
            }
            var query = string.Join('&', parameters.Where(pair => pair.Value.Length > 0)
                .Select(pair => pair.Key + "=" + Uri.EscapeDataString(pair.Value)));
            uri = $"{protocol}://{Uri.EscapeDataString(login)}@{authority}?{query}";
        }
        uri += "#" + Uri.EscapeDataString(label);
        try { return JsonNode.DeepEquals(entry, FromLink(uri, out _, out _)) ? uri : null; }
        catch (Exception error) when (error is FormatException or InvalidOperationException or JsonException) { return null; }
    }

    private static void Check(JsonNode? node, ref bool hardened)
    {
        if (node is JsonArray array)
            foreach (var item in array) Check(item, ref hardened);
        if (node is not JsonObject obj) return;
        foreach (var (key, value) in obj.ToArray())
        {
            if (key.Equals("allowInsecure", StringComparison.OrdinalIgnoreCase))
            {
                hardened |= value is not null && IsTrue(value.ToString());
                obj.Remove(key);
                continue;
            }
            if (key == "sockopt" && value is JsonObject socket && socket.Count == 1 && socket["domainStrategy"] is JsonValue)
                continue;
            if (key is "sockopt" or "finalmask" or "browserDialer" or "dialerProxy" or "certificateFile" or "keyFile" or
                "certificate" or "certificates" or "keyLog" or "echConfigList" or "downloadSettings" ||
                key.EndsWith("File", StringComparison.OrdinalIgnoreCase) || key.EndsWith("Path", StringComparison.Ordinal) && key != "spiderX")
                throw new FormatException($"Xray-Option „{key}{I18n.Diagnostic("“ is not supported for profile import.", "68beafdf7744")}");
            Check(value, ref hardened);
        }
    }

    private static JsonObject Shadowsocks(string data)
    {
        string clean = data.Split('?', 2)[0].TrimEnd('/');
        if (data.Contains('?', StringComparison.Ordinal))
            throw new FormatException(I18n.Diagnostic("Shadowsocks plugins require a separate local client.", "debbd1a772c7"));
        if (!clean.Contains('@')) clean = Encoding.UTF8.GetString(Profiles.Base64(clean));
        var separator = clean.LastIndexOf('@');
        if (separator < 0) throw new FormatException(I18n.Diagnostic("Shadowsocks address is incomplete.", "5be4e24f98f4"));
        var credentials = Uri.UnescapeDataString(clean[..separator]);
        if (!credentials.Contains(':')) credentials = Encoding.UTF8.GetString(Profiles.Base64(credentials));
        var methodAndPassword = credentials.Split(':', 2);
        if (methodAndPassword.Length != 2 ||
            !Uri.TryCreate("http://" + clean[(separator + 1)..], UriKind.Absolute, out var address))
            throw new FormatException(I18n.Diagnostic("Invalid Shadowsocks link.", "321faf05b21b"));
        return Make("shadowsocks", address.IdnHost, address.Port.ToString(CultureInfo.InvariantCulture),
            methodAndPassword[1], methodAndPassword[0], new Dictionary<string, string>());
    }

    private static JsonObject Make(string kind, string host, string port, string credential, string method,
        Dictionary<string, string> query, string alterId = "")
    {
        if (Uri.CheckHostName(host) == UriHostNameType.Unknown || !int.TryParse(port, out var number) ||
            number is < 1 or > 65535 || credential.Length == 0)
            throw new FormatException(I18n.Diagnostic("Invalid proxy server, port or access.", "ce23836eabc1"));
        var entry = new JsonObject { ["address"] = host.Trim('[', ']'), ["port"] = number };
        JsonObject settings;
        if (kind is "vless" or "vmess")
        {
            if (!Guid.TryParse(credential, out _) && credential.Length > 30) throw new FormatException(I18n.Diagnostic("Invalid V2Ray user identifier.", "2932e13049b3"));
            var user = new JsonObject { ["id"] = credential };
            if (kind == "vless")
            {
                user["encryption"] = Get(query, "encryption", "none");
                if (Get(query, "flow") is { Length: > 0 } flow) user["flow"] = flow;
            }
            else
            {
                user["security"] = method.Length == 0 ? "auto" : method;
                user["alterId"] = int.TryParse(alterId, out var alter) ? alter : 0;
            }
            entry["users"] = new JsonArray(user);
            settings = new JsonObject { ["vnext"] = new JsonArray(entry) };
        }
        else
        {
            entry["password"] = credential;
            if (kind == "shadowsocks")
            {
                if (method.Length == 0) throw new FormatException(I18n.Diagnostic("The Shadowsocks method is missing.", "40225283941c"));
                entry["method"] = method;
            }
            settings = new JsonObject { ["servers"] = new JsonArray(entry) };
        }

        var network = Get(query, "type", "tcp") switch { "raw" => "tcp", "splithttp" => "xhttp", var item => item };
        var security = Get(query, "security", "none");
        if (security is not ("none" or "tls" or "reality")) throw new FormatException(I18n.Diagnostic("Unknown V2Ray transport security.", "9317cb060572"));
        var stream = new JsonObject { ["network"] = network, ["security"] = security };
        var serverName = Get(query, "sni", host);
        var fingerprint = Get(query, "fp");
        if (security == "tls")
        {
            var tls = new JsonObject { ["serverName"] = serverName };
            if (fingerprint.Length > 0) tls["fingerprint"] = fingerprint;
            var alpn = Get(query, "alpn").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (alpn.Length > 0) tls["alpn"] = new JsonArray(alpn.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray());
            stream["tlsSettings"] = tls;
        }
        if (security == "reality")
        {
            if (Get(query, "pbk").Length == 0) throw new FormatException(I18n.Diagnostic("REALITY needs a public key.", "82ae74fabc32"));
            stream["realitySettings"] = new JsonObject
            {
                ["serverName"] = serverName, ["fingerprint"] = Get(query, "fp", "chrome"),
                ["publicKey"] = Get(query, "pbk"), ["shortId"] = Get(query, "sid"), ["spiderX"] = Get(query, "spx")
            };
        }
        var path = Get(query, "path", "/");
        var httpHost = Get(query, "host");
        switch (network)
        {
            case "ws":
                var websocket = new JsonObject { ["path"] = path };
                if (httpHost.Length > 0) websocket["host"] = httpHost;
                stream["wsSettings"] = websocket;
                break;
            case "grpc":
                stream["grpcSettings"] = new JsonObject { ["serviceName"] = Get(query, "serviceName"),
                    ["authority"] = Get(query, "authority"), ["multiMode"] = Get(query, "mode") == "multi" };
                break;
            case "xhttp":
                var xhttp = new JsonObject { ["path"] = path, ["host"] = httpHost, ["mode"] = Get(query, "mode", "auto") };
                if (Get(query, "extra") is { Length: > 0 } extra)
                {
                    var decoded = JsonNode.Parse(extra);
                    if (decoded is JsonValue wrapped && wrapped.TryGetValue<string>(out var json))
                        decoded = JsonNode.Parse(json);
                    xhttp["extra"] = decoded?.AsObject();
                }
                stream["xhttpSettings"] = xhttp;
                break;
            case "tcp":
                var headerType = Get(query, "headerType", "none");
                if (headerType == "http")
                {
                    var headers = new JsonObject();
                    if (httpHost.Length > 0) headers["Host"] = new JsonArray((JsonNode?)JsonValue.Create(httpHost));
                    stream["tcpSettings"] = new JsonObject { ["header"] = new JsonObject { ["type"] = "http",
                        ["request"] = new JsonObject { ["path"] = new JsonArray((JsonNode?)JsonValue.Create(path)), ["headers"] = headers } } };
                }
                else if (headerType != "none") throw new FormatException(I18n.Diagnostic("Unknown type of TCP header.", "195a0a4df59b"));
                break;
            default: throw new FormatException(I18n.Diagnostic("This transport requires a supported native Xray configuration output.", "eee0155dadd5"));
        }
        var result = new JsonObject { ["protocol"] = kind, ["settings"] = settings, ["streamSettings"] = stream };
        bool unused = false;
        Check(result, ref unused);
        return result;
    }

    internal static string Text(JsonObject item, string key) => item[key]?.ToString() ?? "";

    private static string Get(Dictionary<string, string> values, string key, string fallback = "") =>
        values.TryGetValue(key, out var value) && value.Length > 0 ? value : fallback;

    private static bool IsTrue(string? value) => value?.ToLowerInvariant() is "true" or "1" or "yes" or "on";
}
