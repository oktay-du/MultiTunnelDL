using System.Text.Json.Nodes;

namespace MultiTunnelDL.Core;

internal static class OpenVpn
{
    public static JsonObject Parse(string text, string name)
    {
        JsonObject tls = new() { ["remote_certificate_tls"] = "server" };
        JsonArray servers = [];
        JsonObject endpoint = new() { ["tag"] = name, ["type"] = "openvpn-client", ["tls"] = tls, ["servers"] = servers };
        List<string[]> remotes = [];
        string network = "udp";
        var lines = text.Split('\n', StringSplitOptions.TrimEntries);
        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index];
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith(';')) continue;
            if (line.StartsWith('<') && line.EndsWith('>'))
            {
                var block = line[1..^1];
                var body = new List<string>();
                while (++index < lines.Length && !lines[index].Equals($"</{block}>", StringComparison.OrdinalIgnoreCase))
                    body.Add(lines[index]);
                if (index == lines.Length) throw new FormatException($"OpenVPN-Block <{block}{I18n.Diagnostic("> was not closed.", "b9707926f10c")}");
                var value = string.Join('\n', body).Trim();
                switch (block.ToLowerInvariant())
                {
                    case "ca": tls["certificate"] = new JsonArray((JsonNode?)JsonValue.Create(value)); break;
                    case "cert": tls["client_certificate"] = new JsonArray((JsonNode?)JsonValue.Create(value)); break;
                    case "key": tls["client_key"] = new JsonArray((JsonNode?)JsonValue.Create(value)); break;
                    case "tls-auth":
                    case "tls-crypt":
                    case "tls-crypt-v2":
                        GetWrap(tls)["type"] = block.ToLowerInvariant();
                        GetWrap(tls)["key"] = new JsonArray((JsonNode?)JsonValue.Create(value));
                        break;
                    case "auth-user-pass":
                        if (body.Count != 2 || body.Any(string.IsNullOrWhiteSpace))
                            throw new FormatException(I18n.Diagnostic("OpenVPN login data needs exactly two lines.", "4f7c27f7a476"));
                        endpoint["username"] = body[0];
                        endpoint["password"] = body[1];
                        break;
                    default: throw new FormatException($"OpenVPN-Block <{block}{I18n.Diagnostic("> is not supported.", "b86791d23193")}");
                }
                continue;
            }
            var directive = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            string command = directive[0].ToLowerInvariant();
            string first = directive.Length > 1 ? directive[1].Trim('"') : "";
            switch (command)
            {
                case "remote" when directive.Length is >= 2 and <= 4: remotes.Add(directive); break;
                case "proto": network = Network(first); break;
                case "dev" when first.StartsWith("tun", StringComparison.Ordinal) && first[3..].All(char.IsAsciiDigit): break;
                case "client": case "nobind": case "persist-key": case "persist-tun":
                case "verb": case "mute": case "auth-nocache": case "resolv-retry":
                case "pull": case "fast-io": case "explicit-exit-notify": case "block-outside-dns":
                case "disable-dco": case "sndbuf": case "rcvbuf": case "inactive":
                    break;
                // These options configure the standalone OpenVPN program or its system routes.
                // Endpoints imported here run through the app's isolated transport.
                case "ignore-unknown-option": case "route-delay": case "redirect-gateway":
                    break;
                case "remote-cert-tls" when first == "server": break;
                case "remote-random": endpoint["remote_random"] = true; break;
                case "auth": endpoint["auth"] = first; break;
                case "cipher": endpoint["cipher"] = first; break;
                case "data-ciphers-fallback": endpoint["data_ciphers_fallback"] = first; break;
                case "data-ciphers":
                    endpoint["data_ciphers"] = new JsonArray(first.Split(':', StringSplitOptions.RemoveEmptyEntries)
                        .Select(cipher => (JsonNode?)JsonValue.Create(cipher)).ToArray());
                    break;
                case "key-direction": GetWrap(tls)["direction"] = first; break;
                case "tls-version-min": tls["version_min"] = first; break;
                case "verify-x509-name" when directive.Length is 2 or 3:
                    tls["server_name"] = first;
                    tls["server_name_type"] = directive.Length == 3 ? directive[2] : "subject";
                    break;
                case "auth-user-pass" when directive.Length == 1:
                    // A following inline block can provide credentials for unattended operation.
                    endpoint["auth_retry"] = "none";
                    break;
                default:
                    throw new FormatException($"OpenVPN-Option „{command}{I18n.Diagnostic("“is not supported. Use Embedded configuration or sing-box JSON.”", "bda7be7c5b96")}");
            }
        }
        if (endpoint["auth_retry"] is not null && endpoint["username"] is null)
            throw new FormatException(I18n.Diagnostic("OpenVPN profile requires login data. Use inline export or OpenVPN client JSON with credentials.", "701870950d1d"));
        if (tls["certificate"] is null || remotes.Count == 0)
            throw new FormatException(I18n.Diagnostic("OpenVPN requires at least one remote entry and an embedded CA certificate.", "afbf1cf8b524"));
        foreach (var remote in remotes)
        {
            var host = remote[1].Trim('"');
            int port = 1194;
            if (remote.Length >= 3 && (!int.TryParse(remote[2], out port) || port is < 1 or > 65535))
                throw new FormatException(I18n.Diagnostic("Invalid OpenVPN port.", "cac4ea1c5b56"));
            if (Uri.CheckHostName(host) == UriHostNameType.Unknown) throw new FormatException(I18n.Diagnostic("Invalid OpenVPN hostname.", "759afc411892"));
            servers.Add(new JsonObject
            {
                ["server"] = host, ["server_port"] = port, ["network"] = remote.Length == 4 ? Network(remote[3]) : network
            });
        }
        return endpoint;
    }

    private static string Network(string value) => value switch
    {
        "udp" or "udp4" or "udp6" => "udp",
        "tcp" or "tcp-client" or "tcp4-client" or "tcp6-client" => "tcp",
        _ => throw new FormatException(I18n.Diagnostic("OpenVPN network protocol is not supported.", "ddcff57b4094"))
    };

    private static JsonObject GetWrap(JsonObject tls)
    {
        if (tls["control_wrap"] is JsonObject existing) return existing;
        var wrap = new JsonObject();
        tls["control_wrap"] = wrap;
        return wrap;
    }
}
