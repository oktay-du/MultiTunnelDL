using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MultiTunnelDL.Core;

internal sealed partial class Transport
{
    internal static string UpstreamPath(Profile profile, string path, string dnsName = "")
    {
        var file = profile.Type switch
        {
            "upstream/juicity" => string.IsNullOrEmpty(profile.LocalProxyPassword) ? "juicity-rs.exe" : "juicity-client.exe",
            "upstream/gooserelay" => "goose-client.exe",
            "upstream/shadowquic" => "shadowquic.exe",
            "upstream/mieru" => "mieru.exe",
            "upstream/psiphon" => "psiphon.exe",
            "upstream/awg" when UseAmneziaLx(profile, JsonNode.Parse(profile.Data)!.AsObject(), dnsName)
                => Path.Combine("Amnezia", "sing-box.exe"),
            _ => "mihomo.exe"
        };
        return Path.Combine(path.Length == 0 ? Path.Combine(AppContext.BaseDirectory, "Protocols") : path, file);
    }

    private static bool UseAmneziaLx(Profile profile, JsonObject entry, string dnsName) =>
        profile.Type == "upstream/awg" && (dnsName.Length > 0 ||
            entry["awg"] is JsonObject awg && awg.Any(pair => pair.Key is "ip" or "id" or "ib") ||
            entry["peers"] is JsonArray peers && peers.OfType<JsonObject>()
                .Select(peer => peer["persistent_keepalive_interval"]?.ToString() ?? "0")
                .Distinct().Take(2).Count() > 1 ||
            entry["peers"] is JsonArray ranges && ranges.OfType<JsonObject>()
                .Any(peer => peer["persistent_keepalive_interval"]?.ToString().Contains('-') == true));

    private static bool UpstreamSocksDatagrams(Profile profile) => profile.Type is "upstream/awg" or "upstream/shadowquic";

    private static JsonObject PrepareAmneziaLx(JsonObject outbound)
    {
        outbound["type"] = "wireguard";
        outbound["system"] = false;
        outbound.Remove("useIntegratedTun");
        outbound.Remove("mtu_discovery");
        if (outbound["awg"] is JsonObject options)
        {
            foreach (var (name, value) in options)
                outbound[name] = value?.DeepClone();
            outbound.Remove("awg");
        }
        foreach (var peer in outbound["peers"]!.AsArray().OfType<JsonObject>())
        {
            if (!peer.TryGetPropertyValue("preshared_key", out var key)) continue;
            peer["pre_shared_key"] = key?.DeepClone();
            peer.Remove("preshared_key");
        }
        return outbound;
    }

    private static async Task<Transport> OpenUpstream(Profile profile, string path, IReadOnlyDictionary<string, string> endpoints,
        string dnsAddress, string dnsName, CancellationToken token, Action checkStart, Uri? upstreamProxy = null, Action? cleanup = null)
    {
        token.ThrowIfCancellationRequested();
        checkStart();
        var executable = UpstreamPath(profile, path);
        if (!File.Exists(executable)) throw new IOException($"{Path.GetFileName(executable)} is missing.");
        var entry = PrepareCore(profile, endpoints);
        var underlayPath = JuicityUnderlayPath;
        var datagrams = JuicityUnderlayRequested(profile) && File.Exists(underlayPath)
            ? new JuicityDatagramRoute(underlayPath,
                Profiles.HostPort(entry["server"]!.GetValue<string>(), entry["server_port"]!.GetValue<int>()),
                entry["tls"]!["server_name"]!.GetValue<string>(), entry["uuid"]!.GetValue<string>(),
                entry["password"]!.GetValue<string>(), entry["pinned_certchain_sha256"]?.GetValue<string>())
            : null;
        OfflineTestGuard.RequireLive();
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var password = profile.Type switch
        {
            "upstream/juicity" => profile.LocalProxyPassword ?? "",
            "upstream/psiphon" => "",
            _ => Convert.ToHexString(RandomNumberGenerator.GetBytes(24))
        };
        var options = UpstreamConfig(entry, port, password, dnsAddress, dnsName);
        if (upstreamProxy is not null)
        {
            if (profile.Type != "upstream/psiphon") throw new IOException(I18n.Diagnostic("This protocol does not support a preliminary stage.", "639dfe544542"));
            options["UpstreamProxyURL"] = upstreamProxy.AbsoluteUri;
        }
        var runtime = CreatePrivateProtocolDirectory();
        var configPath = Path.Combine(runtime, "route.json");
        var info = new ProcessStartInfo(executable)
        {
            WorkingDirectory = runtime, RedirectStandardError = true, RedirectStandardOutput = true,
            UseShellExecute = false, CreateNoWindow = true
        };
        var args = profile.Type switch
        {
            "upstream/juicity" => new[] { "run", "-c", configPath },
            "upstream/gooserelay" => ["-config", configPath],
            "upstream/shadowquic" => ["-c", configPath],
            "upstream/mieru" => ["run"],
            "upstream/psiphon" => ["-config", configPath, "-dataRootDirectory", runtime],
            _ => ["-d", runtime, "-f", configPath]
        };
        if (profile.Type == "upstream/mieru")
        {
            info.Environment.Remove("MIERU_CONFIG_FILE");
            info.Environment["MIERU_CONFIG_JSON_FILE"] = configPath;
        }
        foreach (var arg in args) info.ArgumentList.Add(arg);
        var psiphon = profile.Type == "upstream/psiphon";
        var psiphonReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Process? process = null;
        try
        {
            await File.WriteAllTextAsync(configPath, options.ToJsonString(), token);
            listener.Stop();
            token.ThrowIfCancellationRequested();
            checkStart();
            process = ManagedHelperProcess.Start(info, "The protocol tool could not be started.");
            process.ErrorDataReceived += (_, notice) => ReadNotice(notice.Data);
            process.OutputDataReceived += (_, notice) => ReadNotice(notice.Data);
            process.BeginErrorReadLine();
            process.BeginOutputReadLine();
            using var ready = CancellationTokenSource.CreateLinkedTokenSource(token);
            ready.CancelAfter(TimeSpan.FromSeconds(profile.Type is "upstream/gooserelay" or "upstream/psiphon" ? 25 : 12));
            var credential = password.Length == 0 ? null : new NetworkCredential("dna", password);
            var proxy = new Uri($"socks5://127.0.0.1:{port}");
            while (!process.HasExited)
            {
                if (psiphon && !psiphonReady.Task.IsCompleted)
                {
                    await Task.Delay(100, ready.Token);
                    continue;
                }
                OfflineTestGuard.RequireLive();
                using var socket = new TcpClient();
                using var attempt = CancellationTokenSource.CreateLinkedTokenSource(ready.Token);
                attempt.CancelAfter(TimeSpan.FromMilliseconds(750));
                try
                {
                    await socket.ConnectAsync(IPAddress.Loopback, port, attempt.Token);
                    await AuthenticateSocks(socket.GetStream(), new byte[4], credential, attempt.Token);
                    File.Delete(configPath);
                    return new Transport(Http(proxy, credential, IPAddress.Loopback), process, proxy, IPAddress.Loopback,
                        credential, releaseRelay: () => { try { Clean(); } finally { cleanup?.Invoke(); } })
                    {
                        juicityDatagramRoute = datagrams,
                        localSocksDatagrams = UpstreamSocksDatagrams(profile)
                    };
                }
                catch (SocketException) { await Task.Delay(50, ready.Token); }
                catch (OperationCanceledException) when (!ready.IsCancellationRequested) { await Task.Delay(50, ready.Token); }
            }
            throw new IOException($"{Path.GetFileName(executable)} Could not start the route.");
        }
        catch
        {
            if (process is not null) Stop(process);
            Clean();
            throw;
        }

        void ReadNotice(string? line)
        {
            if (!psiphon || psiphonReady.Task.IsCompleted || line is not { Length: > 0 }) return;
            try
            {
                using var message = JsonDocument.Parse(line);
                if (message.RootElement.TryGetProperty("noticeType", out var type) && type.GetString() == "Tunnels" &&
                    message.RootElement.TryGetProperty("data", out var data) &&
                    data.TryGetProperty("count", out var count) && count.TryGetInt32(out var tunnels) && tunnels > 0)
                    psiphonReady.TrySetResult();
            }
            catch (Exception error) when (error is JsonException or InvalidOperationException) { }
        }

        void Clean()
        {
            try
            {
                File.Delete(configPath);
                File.Delete(Path.Combine(runtime, "cache.db"));
                Directory.Delete(runtime, recursive: profile.Type == "upstream/psiphon");
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
        }
    }

    internal static string CreatePrivateProtocolDirectory()
    {
        var directory = Path.Combine(Storage.Root, "protocol-" + Guid.NewGuid().ToString("N"));
        if (!OperatingSystem.IsWindows())
        {
            const UnixFileMode ownerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
            Directory.CreateDirectory(directory, ownerOnly);
            return directory;
        }
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(true, false);
        using var identity = WindowsIdentity.GetCurrent();
        security.AddAccessRule(new FileSystemAccessRule(identity.User!, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        FileSystemAclExtensions.Create(new DirectoryInfo(directory), security);
        return directory;
    }

    private static JsonObject UpstreamConfig(JsonObject entry, int port, string password, string dnsAddress, string dnsName)
    {
        var kind = entry["type"]!.GetValue<string>();
        var host = entry["server"]?.GetValue<string>();
        var serverPort = entry["server_port"]?.GetValue<int>();
        if (kind == "juicity")
        {
            if (entry["tls"]?["alpn"] is JsonArray { Count: > 0 } protocols &&
                !protocols.Any(protocol => protocol?.GetValue<string>() == "h3"))
                throw new IOException(I18n.Diagnostic("Juicity requires h3 in the ALPN list.", "4d538e37a1f0"));
            var config = new JsonObject
            {
                ["listen"] = password.Length == 0 ? $"127.0.0.1:{port}" : $"dna:{password}@127.0.0.1:{port}",
                ["server"] = Profiles.HostPort(host!, serverPort!.Value),
                ["sni"] = entry["tls"]?["server_name"]?.DeepClone(), ["allow_insecure"] = false, ["log_level"] = "error"
            };
            CopyFields(entry, config, ("uuid", "uuid"), ("password", "password"), ("congestion_control", "congestion_control"),
                ("pinned_certchain_sha256", "pinned_certchain_sha256"));
            return config;
        }
        if (kind == "gooserelay")
        {
            var front = new Uri("tcp://" + entry["google_host"]!.GetValue<string>());
            if (front.Port != 443 || entry["handshake_timeout"] is not null)
                throw new IOException(I18n.Diagnostic("GooseRelay expects port 443 and uses the time limit of the original client.", "2f1e54fd0bc3"));
            if (entry["script_keys"] is not JsonArray { Count: > 0 } scriptIds || scriptIds.Any(id =>
                id is not JsonValue value || !value.TryGetValue<string>(out var script) ||
                script.Length < 50 || !script.StartsWith("AKfycb", StringComparison.Ordinal)))
                throw new IOException(I18n.Diagnostic("GooseRelay requires complete app script delivery IDs.", "00e33f0749e4"));
            var config = new JsonObject
            {
                ["socks_host"] = "127.0.0.1", ["socks_port"] = port, ["socks_user"] = "dna",
                ["socks_pass"] = password, ["google_host"] = front.IdnHost.Trim('[', ']')
            };
            CopyFields(entry, config, ("sni", "sni"), ("script_keys", "script_keys"), ("tunnel_key", "tunnel_key"));
            return config;
        }
        if (kind == "shadowquic")
        {
            var shadow = new JsonObject
            {
                ["tag"] = "download-tunnel", ["type"] = kind, ["addr"] = Profiles.HostPort(host!, serverPort!.Value)
            };
            CopyFields(entry, shadow, ("username", "username"), ("password", "password"), ("server_name", "server-name"),
                ("alpn", "alpn"), ("udp_over_stream", "over-stream"), ("zero_rtt_handshake", "zero-rtt"),
                ("congestion_control", "congestion-control"));
            return new JsonObject
            {
                ["log-level"] = "error", ["outbounds"] = new JsonArray(shadow),
                ["inbounds"] = new JsonArray(new JsonObject
                {
                    ["type"] = "socks", ["tag"] = "local", ["bind-addr"] = $"127.0.0.1:{port}",
                    ["default-outbound"] = "download-tunnel",
                    ["users"] = new JsonArray(new JsonObject { ["username"] = "dna", ["password"] = password })
                })
            };
        }
        if (kind == "mieru") return MieruConfig(entry, port, password);
        if (kind == "psiphon")
        {
            var options = entry["config"]!.DeepClone().AsObject();
            options["LocalSocksProxyPort"] = port;
            options["DisableLocalHTTPProxy"] = true;
            options["ListenInterface"] = "";
            return options;
        }
        if (kind != "awg") throw new IOException(I18n.Diagnostic("Unknown output for the protocol tool.", "ed9009500121"));

        var configMihomo = new JsonObject
        {
            ["mixed-port"] = port, ["bind-address"] = "127.0.0.1", ["allow-lan"] = false,
            ["mode"] = "rule", ["log-level"] = "error", ["ipv6"] = true,
            ["authentication"] = new JsonArray("dna:" + password),
            ["profile"] = new JsonObject { ["store-selected"] = false, ["store-fake-ip"] = false },
            ["rules"] = new JsonArray("MATCH,download-tunnel")
        };
        var outbound = new JsonObject { ["name"] = "download-tunnel", ["type"] = "wireguard" };
        configMihomo["proxies"] = new JsonArray(outbound);
        ConfigureAmnezia(entry, outbound, dnsAddress, dnsName);
        return configMihomo;
    }

    private static void CopyFields(JsonObject source, JsonObject target, params (string From, string To)[] fields)
    {
        foreach (var (from, to) in fields)
            if (source[from] is JsonNode value) target[to] = value.DeepClone();
    }

    private static JsonObject MieruConfig(JsonObject entry, int port, string password)
    {
        if (entry["portBindings"] is not JsonArray { Count: > 0 } bindings)
            throw new IOException(I18n.Diagnostic("Mieru requires at least one transport with port.", "70c9a85d216e"));
        var user = new JsonObject();
        CopyFields(entry, user, ("username", "name"), ("password", "password"));
        var profile = new JsonObject
        {
            ["profileName"] = "download-tunnel", ["user"] = user,
            ["servers"] = new JsonArray(new JsonObject
            {
                ["ipAddress"] = entry["server"]?.DeepClone(), ["portBindings"] = bindings.DeepClone()
            })
        };
        CopyFields(entry, profile, ("handshake_mode", "handshakeMode"));
        if (entry["multiplexing"] is JsonNode level)
            profile["multiplexing"] = new JsonObject { ["level"] = level.DeepClone() };
        return new JsonObject
        {
            ["profiles"] = new JsonArray(profile), ["activeProfile"] = "download-tunnel",
            ["rpcPort"] = 0, ["socks5Port"] = port, ["loggingLevel"] = "ERROR", ["socks5ListenLAN"] = false,
            ["socks5Authentication"] = new JsonArray(new JsonObject { ["user"] = "dna", ["password"] = password })
        };
    }

    private static void ConfigureAmnezia(JsonObject entry, JsonObject outbound, string dnsAddress, string dnsName)
    {
        var addresses = (entry["address"] as JsonArray ?? []).Select(item => item!.GetValue<string>().Split('/')[0]).ToArray();
        var ipv4 = addresses.Where(address => !address.Contains(':')).ToArray();
        var ipv6 = addresses.Where(address => address.Contains(':')).ToArray();
        if (ipv4.Length > 1 || ipv6.Length > 1 || addresses.Length == 0)
            throw new IOException(I18n.Diagnostic("The AmneziaWG adapter expects at most one local address per IP version.", "980d02dbeb0c"));
        if (ipv4.Length > 0) outbound["ip"] = ipv4[0];
        if (ipv6.Length > 0) outbound["ipv6"] = ipv6[0];
        CopyFields(entry, outbound, ("private_key", "private-key"), ("mtu", "mtu"));
        if (entry["peers"] is not JsonArray { Count: > 0 } sourcePeers)
            throw new IOException(I18n.Diagnostic("AmneziaWG requires at least one peer.", "64337bbecc5b"));
        var peers = new JsonArray();
        int[] intervals = sourcePeers.OfType<JsonObject>().Select(peer => peer["persistent_keepalive_interval"]?.GetValue<int>() ?? 0)
            .Distinct().ToArray();
        if (intervals.Length > 1) throw new IOException(I18n.Diagnostic("AmneziaWG requires a common keepalive for each profile in the Mihomo adapter.", "efdb8e1159af"));
        outbound["persistent-keepalive"] = intervals.FirstOrDefault();
        foreach (var source in sourcePeers.Cast<JsonObject>())
        {
            var peer = new JsonObject();
            CopyFields(source, peer, ("address", "server"), ("port", "port"), ("public_key", "public-key"),
                ("preshared_key", "pre-shared-key"), ("reserved", "reserved"), ("allowed_ips", "allowed-ips"));
            peers.Add(peer);
        }
        outbound["peers"] = peers;
        if (dnsName.Length > 0 && !dnsName.Equals(dnsAddress, StringComparison.OrdinalIgnoreCase))
            throw new IOException(I18n.Diagnostic("For AmneziaWG, a DoH-IP is required whose certificate is valid for this IP.", "49572149b03a"));
        var dnsHost = dnsAddress.Contains(':') ? $"[{dnsAddress}]" : dnsAddress;
        outbound["remote-dns-resolve"] = true;
        outbound["dns"] = new JsonArray($"https://{dnsHost}/dns-query");
        outbound["udp"] = true;

        var awg = entry["awg"]?.AsObject() ?? throw new IOException(I18n.Diagnostic("AmneziaWG settings are missing.", "386c25ca2790"));
        if (awg.Any(pair => pair.Key is "ip" or "id" or "ib"))
            throw new IOException(I18n.Diagnostic("The AmneziaWG adapter cannot map IP, ID and IB options.", "424ede4b8bfb"));
        var extensions = new JsonObject();
        foreach (var (key, value) in awg)
            extensions[key.Replace('_', '-')] = value?.DeepClone();
        if (awg.Any(pair => pair.Key is "header_protection_key" or "content_padding_addition" or "rekey_after_time" or
                "rekey_timeout" or "reject_after_time" or "keepalive_timeout" or "max_handshake_attempts" or
                "random_trailers" or "disable_cookies"))
            extensions["version"] = 3;
        outbound["amnezia-wg-option"] = extensions;
    }
}
