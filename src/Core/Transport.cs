using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Nodes;

namespace MultiTunnelDL.Core;

internal sealed partial class Transport : IDisposable
{
    internal static readonly HttpRequestOptionsKey<bool> BuiltinDownload = new("MultiTunnelDL.BuiltinDownload");
    internal static readonly HttpRequestOptionsKey<bool> BroadcastMedia = new("MultiTunnelDL.BroadcastMedia");
    internal static readonly HttpRequestOptionsKey<bool> NoRedirect = new("MultiTunnelDL.NoRedirect");
    private readonly Process? process;
    private readonly Uri? proxy;
    private readonly IPAddress? proxyIp;
    private readonly NetworkCredential? credential;
    private readonly Transport? relay;
    private readonly Action? releaseRelay;
    private readonly bool tor;
    private readonly bool direct;
    private readonly WindowsVpnNetwork? windowsVpn;
    public HttpClient Client { get; }
    internal string? AppBootstrapAdapter { get; private init; }
    private int closing;
    internal bool HasProtectedPeerTransport => SupportsPeerTcp && (!direct || windowsVpn!=null);
    internal bool ExitedUnexpectedly
    {
        get
        {
            try{return Volatile.Read(ref closing)==0 && process is {HasExited:true};}
            catch(InvalidOperationException){return false;}
        }
    }
    internal bool LauncherTransportAvailable
    {
        get
        {
            if (Volatile.Read(ref closing) != 0) return false;
            try { return windowsVpn is not null || proxy is not null && process is { HasExited: false }; }
            catch (InvalidOperationException) { return false; }
        }
    }

    private Transport(HttpClient client, Process? process = null, Uri? proxy = null, IPAddress? proxyIp = null,
        NetworkCredential? credential = null, Transport? relay = null, Action? releaseRelay = null, bool tor = false, bool direct = false,
        WindowsVpnNetwork? windowsVpn = null)
    {
        Client = client;
        this.process = process;
        this.proxy = proxy;
        this.proxyIp = proxyIp;
        this.credential = credential;
        this.relay = relay;
        this.releaseRelay = releaseRelay;
        this.tor = tor;
        this.direct = direct;
        this.windowsVpn = windowsVpn;
    }

    private Func<IPEndPoint, CancellationToken, Task<Stream>>? TorrentFixturePeer { get; init; }
    internal TimeSpan? TorrentFixtureIdle { get; private init; }

    public bool SupportsPeerTcp => TorrentFixturePeer is not null || direct || !tor && proxy is not null && proxy.Scheme is "http" or "https" or "socks5";

    public static SslClientAuthenticationOptions TlsOptions(string? host = null)
    {
        var options = new SslClientAuthenticationOptions
        {
            CertificateChainPolicy = new X509ChainPolicy
            {
                DisableCertificateDownloads = true,
                RevocationMode = X509RevocationMode.NoCheck
            }
        };
        if (host is not null) options.TargetHost = host;
        return options;
    }

    public Task<Stream> OpenPeer(IPEndPoint peer, CancellationToken token) =>
        TorrentFixturePeer is { } fixture ? fixture(peer, token) : OpenTarget(peer.Address.ToString(), peer.Port, token);

    internal Task<Stream> OpenFtpTarget(string host, int port, CancellationToken token) =>
        OpenTarget(host, port, token, redirect: null, ftpSocket: true);

    internal IPAddress? FtpControlAddress(Stream stream)
    {
        if (!direct) return null;
        return stream is NetworkStream tcp && tcp.Socket.RemoteEndPoint is IPEndPoint endpoint ? endpoint.Address :
            throw new IOException(I18n.Diagnostic("The opposite location of the FTP control channel could not be determined.", "ff75f91bf6d8"));
    }

    public Task<Stream> OpenTarget(string host, int port, CancellationToken token, WfpRedirect? redirect = null) =>
        OpenTarget(host, port, token, redirect, ftpSocket: false);

    private async Task<Stream> OpenTarget(string host, int port, CancellationToken token, WfpRedirect? redirect, bool ftpSocket)
    {
        Engine.CheckFilteredDomain(host);
        if (Engine.IsI2p(host)) throw new IOException(I18n.Diagnostic("I2P web addresses require the local I2P HTTP proxy.", "d6412f7a3036"));
        if (Engine.IsOnion(host) && !tor) throw new IOException(I18n.Diagnostic("Onion addresses need a Tor route.", "0540fc6970a4"));
        if (direct)
        {
            if (redirect is not null) throw new IOException(I18n.Diagnostic("The WFP app route requires a tunnel with local or remote proxy.", "d4d14d4e76e2"));
            if (windowsVpn is not null) return await windowsVpn.Dial(host, port, token, noDelay: ftpSocket);
            string target = host.Trim('[', ']');
            if (ftpSocket && IPAddress.TryParse(target, out var literal))
            {
                var address = literal.IsIPv4MappedToIPv6 ? literal.MapToIPv4() : literal;
                return await Dial(address, port, token, noDelay: true);
            }
            OfflineTestGuard.RequireLive();
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
            try
            {
                if (ftpSocket) socket.NoDelay = true;
                await socket.ConnectAsync(target, port, token);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch { socket.Dispose(); throw; }
        }
        if ((!SupportsPeerTcp && !tor) || proxy is null || proxyIp is null)
            throw new IOException(I18n.Diagnostic("The TCP connection requires an HTTP-CONNECT or SOCKS5 tunnel.", "99286f29dc24"));
        Stream stream = relay is null ? await Dial(proxyIp, proxy.Port, token, redirect)
            : await relay.OpenTarget(proxyIp.ToString(), proxy.Port, token, redirect);
        try
        {
            if (proxy.Scheme == "https")
            {
                var tls = new SslStream(stream, leaveInnerStreamOpen: false);
                stream = tls;
                await tls.AuthenticateAsClientAsync(TlsOptions(proxy.IdnHost), token);
            }
            if (proxy.Scheme == "socks5") await SocksPeer(stream, host, port, token);
            else await HttpPeer(stream, host, port, token);
            return stream;
        }
        catch
        {
            await stream.DisposeAsync();
            throw;
        }
    }

    private async Task HttpPeer(Stream stream, string host, int port, CancellationToken token)
    {
        var address = host.Contains(':', StringComparison.Ordinal) ? $"[{host.Trim('[', ']')}]:{port}" : $"{host}:{port}";
        var request = $"CONNECT {address} HTTP/1.1\r\nHost: {address}\r\n";
        if (credential is not null)
            request += "Proxy-Authorization: Basic " +
                Convert.ToBase64String(Encoding.UTF8.GetBytes(credential.UserName + ":" + credential.Password)) + "\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(request + "\r\n"), token);
        var header = new byte[8192];
        int length = 0;
        do
        {
            if (length == header.Length) throw new IOException(I18n.Diagnostic("Proxy answer head is too long.", "dc288660b1dc"));
            await stream.ReadExactlyAsync(header.AsMemory(length++, 1), token);
        }
        while (length < 4 || !header.AsSpan(length - 4, 4).SequenceEqual("\r\n\r\n"u8));
        var status = Encoding.ASCII.GetString(header, 0, length).Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        if (status.Length < 2 || status[1] != "200") throw new IOException(I18n.Diagnostic("The selected proxy has rejected CONNECT.", "c5ed6e7e7309"));
    }

    private async Task SocksPeer(Stream stream, string host, int port, CancellationToken token)
    {
        var response = new byte[4];
        await AuthenticateSocks(stream, response, credential, token);
        var address = EncodeSocksAddress(host);
        byte[] connect = [5, 1, 0, .. address, (byte)(port >> 8), (byte)(port & 255)];
        await stream.WriteAsync(connect, token);
        await stream.ReadExactlyAsync(response, token);
        if (response[0] != 5 || response[1] != 0) throw new IOException(I18n.Diagnostic("The SOCKS5 proxy has rejected the peer.", "2f1a75eb1ac9"));
        int skip = response[3] switch { 1 => 4, 4 => 16, 3 => 0, _ => throw new IOException(I18n.Diagnostic("Invalid SOCKS5 response.", "3e472c7166d6")) };
        if (response[3] == 3)
        {
            await stream.ReadExactlyAsync(response.AsMemory(0, 1), token);
            skip = response[0];
        }
        await stream.ReadExactlyAsync(new byte[skip + 2], token);
    }

    private static async Task AuthenticateSocks(Stream stream, byte[] response, NetworkCredential? credential, CancellationToken token)
    {
        await stream.WriteAsync(new byte[] { 5, 1, (byte)(credential is null ? 0 : 2) }, token);
        await stream.ReadExactlyAsync(response.AsMemory(0, 2), token);
        if (response[0] != 5 || response[1] != (credential is null ? 0 : 2))
            throw new IOException(I18n.Diagnostic("The SOCKS5 proxy has refused authentication.", "f759a664ff3b"));
        if (credential is not null)
        {
            var user = Encoding.UTF8.GetBytes(credential.UserName);
            var password = Encoding.UTF8.GetBytes(credential.Password);
            if (user.Length is 0 or > 255 || password.Length is 0 or > 255) throw new IOException(I18n.Diagnostic("Invalid SOCKS5 access data.", "927753664827"));
            byte[] login = [1, (byte)user.Length, .. user, (byte)password.Length, .. password];
            await stream.WriteAsync(login, token);
            await stream.ReadExactlyAsync(response.AsMemory(0, 2), token);
            if (response[1] != 0) throw new IOException(I18n.Diagnostic("The SOCKS5 proxy has refused the application.", "1b6306ac8137"));
        }
    }

    private static async Task<Stream> Dial(IPAddress address, int port, CancellationToken token, WfpRedirect? redirect = null,
        bool noDelay = false)
    {
        OfflineTestGuard.RequireLive();
        var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            if (noDelay) socket.NoDelay = true;
            redirect?.Apply(socket);
            await socket.ConnectAsync(address, port, token);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch { socket.Dispose(); throw; }
    }

    internal static Transport FromAdaptiveFixture(HttpMessageHandler handler) =>
        new(new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan });

    internal static Transport FromTorrentFixture(HttpMessageHandler tracker, Func<IPEndPoint, CancellationToken, Task<Stream>> openPeer,
        TimeSpan? peerIdle = null) =>
        new(new HttpClient(tracker) { Timeout = Timeout.InfiniteTimeSpan }) { TorrentFixturePeer = openPeer, TorrentFixtureIdle = peerIdle };

    internal static Transport OpenI2p(int port)
    {
        var endpoint = new Uri($"http://127.0.0.1:{port}");
        return new Transport(Http(endpoint, numericProxy: IPAddress.Loopback, i2p: true));
    }

    public static HttpClient Http(Uri? address = null, NetworkCredential? credentials = null, IPAddress? numericProxy = null,
        Transport? relay = null, bool tor = false,
        Func<SocketsHttpConnectionContext, CancellationToken, ValueTask<Stream>>? connect = null, bool i2p = false)
    {
        if (connect is null && numericProxy is null) OfflineTestGuard.RequireLive("HTTP");
        var handler = new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(15),
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(30),
            // The scheduler permits up to 32 open responses. Keep space for
            // ranges while retaining the original body for a safe fallback.
            MaxConnectionsPerServer = 40,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            UseCookies = false,
            UseProxy = address is not null,
            SslOptions = TlsOptions(),
            AllowAutoRedirect = false,
            ConnectCallback = connect
        };
        if (address is not null)
            handler.Proxy = new WebProxy(address, false) { Credentials = credentials };
        if (numericProxy is not null)
            handler.ConnectCallback = async (context, token) =>
            {
                if (address is null || !context.DnsEndPoint.Host.Equals(address.IdnHost, StringComparison.OrdinalIgnoreCase) ||
                    context.DnsEndPoint.Port != address.Port)
                    throw new IOException(I18n.Diagnostic("The connection does not correspond to the established proxy.", "2794558a5b47"));
                return relay is null ? await Dial(numericProxy, address.Port, token)
                    : await relay.OpenPeer(new IPEndPoint(numericProxy, address.Port), token);
            };
        var client = new RoutedHttpClient(new ProtectedRedirects(handler, tor, i2p),
            () => Http(address, credentials, numericProxy, relay, tor, connect, i2p)) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("MultiTunnelDL/0.8.29");
        return client;
    }

    internal sealed class ProtectedRedirects(HttpMessageHandler inner, bool tor, bool i2p = false) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var current = request;
            try
            {
                for (int redirects = 0; ; redirects++)
                {
                    var address = current.RequestUri ?? throw new IOException(I18n.Diagnostic("The destination address is missing.", "d3f2a993ceb8"));
                    if (request.Options.TryGetValue(BuiltinDownload, out var builtin) && builtin && !Engine.PublicPluginUrl(address))
                        throw new IOException(I18n.Diagnostic("The extension requires a public HTTPS address for each call.", "e97462da0553"));
                    if(request.Options.TryGetValue(BroadcastMedia,out var media) && media &&
                        !TvLibrary.PublicMedia(address.AbsoluteUri,out _))
                        throw new IOException(I18n.Diagnostic("The transmitter refers to an inadmissible network address.", "9a7efe556aad"));
                    Engine.CheckFilteredDomain(address.IdnHost);
                    if (Engine.IsOnion(address.IdnHost) && !tor)
                        throw new IOException(I18n.Diagnostic("Onion addresses need a Tor route.", "0540fc6970a4"));
                    if (Engine.IsI2p(address.IdnHost) != i2p)
                        throw new IOException(i2p ? I18n.Diagnostic("The I2P proxy is limited to .i2p addresses.", "8b69f4aa2a7d")
                            : "I2P web addresses require the local I2P HTTP proxy.");
                    if (Engine.IsOnion(request.RequestUri!.IdnHost) && !Engine.IsOnion(address.IdnHost))
                        throw new IOException(I18n.Diagnostic("The forwarding would leave the Onion service.", "e5ceebd89ebb"));
                    var response = await base.SendAsync(current, token);
                    if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308) ||
                        response.Headers.Location is not Uri location || current.Method != HttpMethod.Get &&
                        current.Method != HttpMethod.Head ||
                        request.Headers.Authorization is not null || request.Headers.Contains("X-Api-Key") ||
                        request.Options.TryGetValue(NoRedirect, out var blocked) && blocked)
                        return response;
                    response.Dispose();
                    if (redirects >= 9) throw new IOException(I18n.Diagnostic("Too many redirects.", "2b336a3b4c74"));
                    var next = Engine.WebUrl(new Uri(address, location).AbsoluteUri);
                    if (address.Scheme == "https" && next.Scheme == "http" && !Engine.IsOnion(next.IdnHost))
                        throw new IOException(I18n.Diagnostic("Forwarding would turn off HTTPS.", "f081489b2224"));
                    if (!ReferenceEquals(current, request)) current.Dispose();
                    current = new HttpRequestMessage(request.Method, next);
                    current.Headers.Range = request.Headers.Range;
                    current.Headers.IfRange = request.Headers.IfRange;
                    if (request.Options.TryGetValue(DownloadHttpHeaders.Option, out var downloadHeaders))
                        downloadHeaders.Apply(current);
                    if (request.Options.TryGetValue(HttpDownloadSession.Option, out var downloadSession))
                        downloadSession.Apply(current);
                }
            }
            finally { if (!ReferenceEquals(current, request)) current.Dispose(); }
        }
    }

    public static string CorePath(string path)
    {
        var bundled = Path.Combine(AppContext.BaseDirectory, "sing-box.exe");
        return path.Length == 0 || !File.Exists(path) &&
            Path.GetFileName(path).Equals("sing-box.exe", StringComparison.OrdinalIgnoreCase) && File.Exists(bundled)
            ? bundled : path;
    }

    public static string XrayPath(string path) => path.Length == 0
        ? Path.Combine(AppContext.BaseDirectory, "xray.exe") : path;

    internal static bool IsEndpoint(Profile profile) => profile.Type is "sing-box/wireguard" or "sing-box/openvpn-client" or "upstream/awg";

    public static async Task<Transport> Open(Profile? profile, string path, IReadOnlyDictionary<string, string> endpoints,
        CancellationToken token, Transport? relay = null, Action? releaseRelay = null,
        string tunnelDnsAddress = "1.1.1.1", string tunnelDnsName = "", Engine.TunnelStartApproval? approval = null)
    {
        if (profile is null) return new(Http(), direct: true);
        if (profile.Type == "tor")
        {
            var socket = new Uri(profile.Data);
            if (socket.Scheme != "socks5" || socket.Host != "127.0.0.1")
                throw new IOException(I18n.Diagnostic("Tor must be a local SOCKS5 service.", "018a7dd77e5d"));
            return new(Http(socket, numericProxy: IPAddress.Loopback, tor: true),
                proxy: socket, proxyIp: IPAddress.Loopback, tor: true);
        }
        if (!profile.Type.Contains('/'))
        {
            var uri = new UriBuilder(profile.Data);
            var parts = (uri.Uri.UserInfo.Length == 0 ? "" : uri.Uri.UserInfo).Split(':', 2);
            var auth = parts[0].Length == 0 ? null : new NetworkCredential(Uri.UnescapeDataString(parts[0]),
                parts.Length > 1 ? Uri.UnescapeDataString(parts[1]) : "");
            uri.UserName = uri.Password = "";
            var host = uri.Uri.IdnHost;
            var address = Endpoint(host, endpoints);
            if (uri.Scheme == "socks4") throw new IOException(I18n.Diagnostic("SOCKS4 can resolve DNS locally. use SOCKS4a or SOCKS5.", "459468814af9"));
            if (uri.Scheme != "https" && !IPAddress.IsLoopback(address) && relay?.SupportsPeerTcp != true)
                throw new IOException(I18n.Diagnostic("This unencrypted proxy requires an encrypted proxy relay.", "06cdf77b434a"));
            return new(Http(uri.Uri, auth, address, relay), proxy: uri.Uri, proxyIp: address, credential: auth,
                relay: relay, releaseRelay: releaseRelay);
        }

        return await OpenProfileProcess(profile, path, endpoints, token, tunnelDnsAddress, tunnelDnsName,
            RequireTunnelStartApproval(profile, approval));
    }

    // Protocol fixtures use local peer servers. They cannot supply an external first hop or start a chain.
    internal static Task<Transport> OpenLoopbackFixture(Profile profile, string path, CancellationToken token,
        string tunnelDnsName = "")
    {
        CheckLoopbackFixture(profile);
        return OpenProfileProcess(profile, path, new Dictionary<string, string>(), token, "127.0.0.1", tunnelDnsName,
            () => CheckLoopbackFixture(profile));
    }

    internal static void CheckLoopbackFixture(Profile profile)
    {
        var entry = JsonNode.Parse(profile.Data) as JsonObject;
        string? address = (profile.Type, entry?["type"]?.ToString()) switch
        {
            ("sing-box/hysteria2", "hysteria2") or ("sing-box/tuic", "tuic") or ("sing-box/anytls", "anytls") or
            ("upstream/shadowquic", "shadowquic") => entry["server"]?.ToString(),
            ("xray/masque", null) when entry?["protocol"]?.ToString() == "masque" => entry["settings"]?["address"]?.ToString(),
            ("upstream/awg", "awg") when entry["system"]?.GetValue<bool>() != true &&
                entry["peers"] is JsonArray { Count: 1 } peers => peers[0]?["address"]?.ToString(),
            _ => null
        };
        if (!IPAddress.TryParse(address, out var peer) || !IPAddress.IsLoopback(peer))
            throw new IOException(I18n.Diagnostic("A protocol test server must have a numeric loopback address.", "1e7a84130cbe"));
    }

    private static Action RequireTunnelStartApproval(Profile profile, Engine.TunnelStartApproval? approval)
    {
        if (approval is null)
            throw new IOException(I18n.Diagnostic("Before starting a tunnel core, the engine must check the Windows adapter.", "abc16e91ddb3"));
        return () => approval.Recheck(profile);
    }

    private static async Task<Transport> OpenProfileProcess(Profile profile, string path, IReadOnlyDictionary<string, string> endpoints,
        CancellationToken token, string tunnelDnsAddress, string tunnelDnsName, Action checkStart)
    {
        var useLx = profile.Type == "upstream/awg" &&
            UseAmneziaLx(profile, JsonNode.Parse(profile.Data)!.AsObject(), tunnelDnsName);
        if (!useLx && profile.Type.StartsWith("upstream/", StringComparison.Ordinal))
            return await OpenUpstream(profile, path, endpoints, tunnelDnsAddress, tunnelDnsName, token, checkStart);
        var xray = profile.Type.StartsWith("xray/", StringComparison.Ordinal);
        path = useLx ? UpstreamPath(profile, path, tunnelDnsName) : xray ? XrayPath(path) : CorePath(path);
        var coreName = xray ? "Xray" : "sing-box";
        if (!File.Exists(path)) throw new IOException($"{coreName} is missing.");
        var outbound = PrepareCore(profile, endpoints);
        if (useLx) outbound = PrepareAmneziaLx(outbound);
        return await OpenCore(path, xray, (port, password) => xray ? BuildXrayConfig(outbound, port, password) :
            BuildConfig(profile, outbound, port, password, tunnelDnsAddress, tunnelDnsName), token, checkStart,
            nativeDatagrams: useLx || !xray && NativeDatagramsAllowed(profile));
    }

    private static async Task<Transport> OpenCore(string path, bool xray, Func<int, string, string> configure,
        CancellationToken token, Action checkStart, Action? cleanup = null, bool nativeDatagrams = false)
    {
        token.ThrowIfCancellationRequested();
        checkStart();
        var coreName = xray ? "Xray" : "sing-box";
        if (!File.Exists(path)) throw new IOException($"{coreName} is missing.");
        OfflineTestGuard.RequireLive();
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        var configuration = configure(port, password);
        var info = new ProcessStartInfo(path)
        {
            RedirectStandardInput = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var arg in xray ? new[] { "run", "-format", "json", "-c", "stdin:" } : ["run", "-c", "stdin"])
            info.ArgumentList.Add(arg);
        listener.Stop();
        token.ThrowIfCancellationRequested();
        checkStart();
        var process = ManagedHelperProcess.Start(info, "Tunnel-Core could not be launched.");
        try
        {
            process.ErrorDataReceived += (_, _) => { };
            process.OutputDataReceived += (_, _) => { };
            process.BeginErrorReadLine();
            process.BeginOutputReadLine();
            await process.StandardInput.WriteAsync(configuration.AsMemory(), token);
            process.StandardInput.Close();
            using var ready = CancellationTokenSource.CreateLinkedTokenSource(token);
            ready.CancelAfter(TimeSpan.FromSeconds(6));
            while (!process.HasExited)
            {
                OfflineTestGuard.RequireLive();
                using var socket = new TcpClient();
                try
                {
                    await socket.ConnectAsync(IPAddress.Loopback, port, ready.Token);
                    var proxy = new Uri($"http://127.0.0.1:{port}");
                    var credential = new NetworkCredential("dna", password);
                    return new(Http(proxy, credential, IPAddress.Loopback), process, proxy, IPAddress.Loopback,
                        credential, releaseRelay: cleanup) { nativeDatagramStream = nativeDatagrams };
                }
                catch (SocketException) { await Task.Delay(40, ready.Token); }
            }
            throw new IOException($"{coreName} {I18n.Diagnostic("Could not start the profile.", "4c3eaf6aa6c7")}");
        }
        catch
        {
            Stop(process);
            throw;
        }
    }

    public static IPAddress Endpoint(string host, IReadOnlyDictionary<string, string> endpoints)
    {
        if (IPAddress.TryParse(host.Trim('[', ']'), out var address)) return address;
        if (endpoints.TryGetValue(host, out var mapped) && IPAddress.TryParse(mapped, out address)) return address;
        throw new IOException(I18n.Diagnostic("The server name is missing an endpoint IP. Under Settings.", "27b734f2df48"));
    }

    public static bool NeedsRelay(Profile profile, IReadOnlyDictionary<string, string> endpoints)
    {
        if (profile.Type.Contains('/') || profile.Type == "https") return false;
        return !IPAddress.IsLoopback(Endpoint(new Uri(profile.Data).IdnHost, endpoints));
    }

    public static string? CheckConfiguration(Profile profile, IReadOnlyDictionary<string, string> endpoints,
        string dnsAddress = "1.1.1.1", string dnsName = "")
    {
        try
        {
            if (profile.Type.Contains('/'))
            {
                var entry = PrepareCore(profile, endpoints);
                if (profile.Type.StartsWith("upstream/", StringComparison.Ordinal) && !UseAmneziaLx(profile, entry, dnsName))
                    _ = UpstreamConfig(entry, 1, "fixture", dnsAddress, dnsName);
            }
            else _ = Endpoint(new Uri(profile.Data).IdnHost, endpoints);
            return null;
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or FormatException or System.Text.Json.JsonException)
        {
            return error is IOException ? error.Message : "Profile configuration is invalid.";
        }
    }

    private static JsonObject PrepareCore(Profile profile, IReadOnlyDictionary<string, string> endpoints)
    {
        var entry = JsonNode.Parse(profile.Data)!.AsObject();
        if (profile.Type.StartsWith("xray/", StringComparison.Ordinal))
        {
            var stream = entry["streamSettings"] as JsonObject;
            var security = stream?["security"]?.ToString();
            var protocol = entry["protocol"]!.ToString();
            if (protocol == "masque")
            {
                var settings = entry["settings"]!.AsObject();
                var host = settings["address"]!.GetValue<string>();
                var tls = stream!["tlsSettings"]!.AsObject();
                if (string.IsNullOrEmpty(tls["serverName"]?.ToString())) tls["serverName"] = host;
                tls["useSystemCA"] = false;
                settings["address"] = Endpoint(host, endpoints).ToString();
                return entry;
            }
            var servers = entry["settings"]?[protocol is "vless" or "vmess" ? "vnext" : "servers"] as JsonArray
                ?? throw new IOException(I18n.Diagnostic("Xray profile does not have a supported server list.", "1217e9e9c477"));
            if (stream is not null) stream.Remove("sockopt");
            foreach (var server in servers.OfType<JsonObject>())
            {
                var host = server["address"]?.ToString() ?? "";
                var tls = stream?["tlsSettings"] as JsonObject;
                if (tls is not null) tls["useSystemCA"] = false;
                if (security == "tls" && tls is not null && string.IsNullOrEmpty(tls["serverName"]?.ToString()))
                    tls["serverName"] = host;
                var ip = Endpoint(host, endpoints);
                if (security is not ("tls" or "reality") &&
                    !(IPAddress.IsLoopback(ip) && protocol is "http" or "socks") &&
                    (protocol != "shadowsocks" || server["method"]?.ToString() is not string cipher || cipher is "none" or "plain"))
                    throw new IOException(I18n.Diagnostic("The Xray profile does not have encrypted transport.", "344fae1f4acc"));
                server["address"] = ip.ToString();
                if (security == "tls" && tls is not null && servers.Count > 1)
                    throw new IOException(I18n.Diagnostic("Please import TLS profile with several servers as individual profiles.", "2c4b85d985bb"));
            }
            return entry;
        }
        var kind = entry["type"]!.ToString();
        if (kind == "psiphon") return entry;
        if (kind is "wireguard" or "awg")
        {
            Map(entry["peers"] as JsonArray, "address");
        }
        else if (kind == "gooserelay")
        {
            if (!Uri.TryCreate("tcp://" + (entry["google_host"]?.ToString() ?? "216.239.38.120:443"), UriKind.Absolute,
                out var front) || front.Port < 1 || front.UserInfo.Length != 0 || front.Query.Length != 0 ||
                front.Fragment.Length != 0 || front.AbsolutePath is not ("" or "/"))
                throw new IOException(I18n.Diagnostic("Invalid GooseRelay server address.", "32cdddfd3523"));
            entry["google_host"] = Profiles.HostPort(Endpoint(front.IdnHost, endpoints).ToString(), front.Port);
        }
        else if (kind == "openvpn-client")
        {
            // In TLS mode, the legacy .ovpn cipher is the fallback for peers that do not negotiate data ciphers.
            if (entry["tls"] is JsonObject && entry["cipher"] is JsonNode legacyCipher)
            {
                entry["data_ciphers_fallback"] ??= legacyCipher.DeepClone();
                entry.Remove("cipher");
            }
            if (entry["servers"] is JsonArray servers) Map(servers, "server");
            if (entry["server"] is not null) Map(new JsonArray(entry.DeepClone()), "server", entry);
        }
        else
        {
            var host = entry["server"]?.ToString() ?? "";
            var tls = entry["tls"] as JsonObject;
            if (tls?["enabled"]?.GetValue<bool>() == true && string.IsNullOrEmpty(tls["server_name"]?.ToString()))
                tls["server_name"] = host;
            if (kind == "shadowquic" && string.IsNullOrWhiteSpace(entry["server_name"]?.ToString()))
                entry["server_name"] = host;
            var encrypted = tls?["enabled"]?.GetValue<bool>() == true || kind is "ssh" or "shadowquic" or "snell" or "mieru" ||
                kind == "shadowsocks" && entry["method"]?.ToString() is string method && method is not ("none" or "plain");
            var ip = Endpoint(host, endpoints);
            if (!encrypted && !IPAddress.IsLoopback(ip))
                throw new IOException(I18n.Diagnostic("The sing-box profile does not have an encrypted transport.", "c0d969de2802"));
            entry["server"] = ip.ToString();
        }
        return entry;

        void Map(JsonArray? nodes, string field, JsonObject? target = null)
        {
            if (nodes is null) throw new IOException(I18n.Diagnostic("The tunnel's server list is missing.", "40120c7cd229"));
            foreach (var server in nodes.OfType<JsonObject>())
            {
                var host = server[field]?.ToString() ?? "";
                (target ?? server)[field] = Endpoint(host, endpoints).ToString();
            }
        }
    }

    private static string BuildXrayConfig(JsonObject entry, int port, string password)
    {
        return new JsonObject
        {
            ["log"] = new JsonObject { ["loglevel"] = "error" },
            ["inbounds"] = new JsonArray(new JsonObject
            {
                ["listen"] = "127.0.0.1", ["port"] = port, ["protocol"] = "http",
                ["settings"] = new JsonObject { ["accounts"] = new JsonArray(new JsonObject { ["user"] = "dna", ["pass"] = password }) }
            }),
            ["outbounds"] = new JsonArray(entry)
        }.ToJsonString();
    }

    private static string BuildConfig(Profile profile, JsonObject entry, int port, string password,
        string tunnelDnsAddress, string tunnelDnsName, JsonArray? earlierOutbounds = null, JsonArray? earlierEndpoints = null)
    {
        var endpoint = IsEndpoint(profile);
        JsonArray servers = [];
        var route = new JsonObject { ["final"] = "tunnel" };
        if (endpoint)
        {
            var dns = new JsonObject
            {
                ["type"] = "https", ["tag"] = "tunnel-dns", ["server"] = tunnelDnsAddress, ["detour"] = "tunnel"
            };
            if (tunnelDnsName.Length > 0)
                dns["tls"] = new JsonObject { ["enabled"] = true, ["server_name"] = tunnelDnsName };
            servers.Add(dns);
            route["rules"] = new JsonArray(new JsonObject { ["action"] = "resolve", ["server"] = "tunnel-dns" });
        }
        var config = new JsonObject
        {
            ["log"] = new JsonObject { ["level"] = "error" },
            ["certificate"] = new JsonObject { ["store"] = "mozilla" },
            ["inbounds"] = new JsonArray(new JsonObject
            {
                ["type"] = "mixed", ["listen"] = "127.0.0.1", ["listen_port"] = port,
                ["users"] = new JsonArray(new JsonObject { ["username"] = "dna", ["password"] = password })
            }),
            ["route"] = route,
        };
        var outbounds = earlierOutbounds ?? new JsonArray();
        var endpoints = earlierEndpoints ?? new JsonArray();
        (endpoint ? endpoints : outbounds).Add(entry);
        if (outbounds.Count > 0) config["outbounds"] = outbounds;
        if (endpoints.Count > 0) config["endpoints"] = endpoints;
        if (endpoint) config["dns"] = new JsonObject { ["servers"] = servers, ["final"] = "tunnel-dns" };
        return config.ToJsonString();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref closing, 1) != 0) return;
        CloseDownloadClients();
        Client.Dispose();
        i2pTorrent?.Dispose();
        windowsVpn?.Dispose();
        if (process is not null) Stop(process);
        releaseRelay?.Invoke();
    }

    private static void Stop(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill();
                process.WaitForExit(1000);
            }
        }
        catch (InvalidOperationException) { }
        finally { process.Dispose(); }
    }
}
