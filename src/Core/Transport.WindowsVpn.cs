using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;

namespace MultiTunnelDL.Core;

internal sealed partial class Transport
{
    internal string? WindowsVpnAdapterId => windowsVpn?.AdapterId;

    internal static Transport OpenWindowsLauncher(string? expectedAdapter = null)
    {
        var rule = HostVpn.Status();
        var adapter = rule.Adapters.FirstOrDefault(item => item.Up && item.Id == rule.AdapterId);
        if (!Engine.AppTunnelHostReady(rule) || adapter is null ||
            expectedAdapter is not null && adapter.Id != expectedAdapter)
            throw new IOException(I18n.Diagnostic("The Windows VPN connection requires an active VPN adapter with host VPN filter.", "a03ee32ee4aa"));
        return OpenWindowsAdapter(adapter.Id, allowLoopback: false, useAdapterDns: true);
    }

    internal static Transport OpenWindowsAdapter(string id, bool allowLoopback, bool useAdapterDns = false)
    {
        var network = new WindowsVpnNetwork(id, allowLoopback, useAdapterDns);
        try
        {
            return new(Http(connect: (context, token) => new(network.Dial(context.DnsEndPoint.Host, context.DnsEndPoint.Port, token))),
                direct: true, windowsVpn: network);
        }
        catch { network.Dispose(); throw; }
    }

    internal static Transport OpenLinuxHttp()
    {
        if (!DesktopPlatform.Wine) throw new PlatformNotSupportedException();
        return new Transport(Http(), direct: true).WithOpenedPath("linux-http");
    }

    internal static Transport OpenLocalHttp() => new(Http(connect: (context, token) =>
        IPAddress.TryParse(context.DnsEndPoint.Host, out var address) && IPAddress.IsLoopback(address) ?
            new(Dial(address, context.DnsEndPoint.Port, token)) :
            ValueTask.FromException<Stream>(new IOException(I18n.Diagnostic("Without shared Windows adapters, only local test addresses are reachable.", "e4075e5bf938")))));

    internal static HttpClient OpenLoopbackService(Uri origin,
        Func<IPEndPoint, CancellationToken, ValueTask<Stream>>? fixtureConnect = null)
    {
        if (!IPAddress.TryParse(origin.IdnHost.Trim('[', ']'), out var address) || !IPAddress.IsLoopback(address))
            throw new FormatException(I18n.Diagnostic("A local service requires a numeric loopback address.", "6b5d4fc5639f"));
        if (fixtureConnect is null) OfflineTestGuard.RequireLive("local service");
        var dialAddress = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        var target = new IPEndPoint(dialAddress, origin.Port);
        return new HttpClient(new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            SslOptions = TlsOptions(),
            ConnectCallback = (context, token) =>
            {
                if (!IPAddress.TryParse(context.DnsEndPoint.Host.Trim('[', ']'), out var requested) ||
                    !requested.Equals(address) || context.DnsEndPoint.Port != target.Port)
                    throw new IOException(I18n.Diagnostic("The connection does not correspond to the configured local service.", "db1fd02b6cec"));
                return fixtureConnect is null
                    ? new(Dial(target.Address, target.Port, token, noDelay: true))
                    : fixtureConnect(target, token);
            }
        });
    }

    internal async Task<bool> ProbeAdapterDns(CancellationToken token) =>
        windowsVpn is not null && (await windowsVpn.ResolveWithAdapterDns("example.com", token)) is { Length: > 0 };

    internal static int WindowsAdapterIndex(Func<int> read)
    {
        try { return read(); }
        catch (NetworkInformationException error) when (error.ErrorCode is
            (int)SocketError.ProtocolNotSupported or (int)SocketError.ProtocolFamilyNotSupported or
            (int)SocketError.AddressFamilyNotSupported)
        { return 0; }
        catch (NetworkInformationException error)
        { throw new IOException(I18n.Diagnostic("The Windows adapter could not be queried.", "03a8e5b2c2b3"), error); }
    }

    internal static IPAddress[] AddressesForWindowsAdapter(IPAddress[] addresses, Func<AddressFamily, int> readIndex)
    {
        var families = addresses.Select(address => address.AddressFamily).Distinct()
            .Where(family => WindowsAdapterIndex(() => readIndex(family)) > 0).ToHashSet();
        return addresses.Where(address => families.Contains(address.AddressFamily)).ToArray();
    }

    internal static async Task<IPAddress[]?> WindowsAdapterDnsAnswers(IPAddress[] available,
        Func<ushort, CancellationToken, Task<IPAddress[]?>> query, CancellationToken token)
    {
        var families = available.Select(address => address.AddressFamily).Distinct();
        var replies = await Task.WhenAll(families.Select(Query));
        token.ThrowIfCancellationRequested();
        return replies.All(reply => reply is null) ? null :
            replies.OfType<IPAddress[]>().SelectMany(reply => reply).Distinct().ToArray();

        async Task<IPAddress[]?> Query(AddressFamily family)
        {
            ushort type = family == AddressFamily.InterNetwork ? (ushort)1 : (ushort)28;
            try
            {
                var reply = await query(type, token);
                return reply?.Where(address => address.AddressFamily == family && !address.IsIPv4MappedToIPv6).ToArray();
            }
            catch (Exception error) when (!token.IsCancellationRequested &&
                error is HttpRequestException or IOException or SocketException or JsonException or OperationCanceledException)
            { return null; }
        }
    }

    internal static string ValidateWindowsResolverHost(string host)
    {
        host = host.Trim().Trim('[', ']').TrimEnd('.');
        if (host.Length == 0 || Engine.IsOnion(host) || Engine.IsI2p(host) ||
            host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase))
            throw new IOException(I18n.Diagnostic("This goal is not allowed for the bound Windows VPN output.", "5c3760a104a5"));
        return host;
    }

    private sealed partial class WindowsVpnNetwork(string adapterId, bool allowLoopback, bool useAdapterDns) : IDisposable
    {
        internal string AdapterId => adapterId;

        private const SocketOptionName UnicastInterface = (SocketOptionName)31; // IP_UNICAST_IF and IPV6_UNICAST_IF
        private static readonly IPAddress DnsV4 = IPAddress.Parse("1.1.1.1");
        private static readonly IPAddress DnsV6 = IPAddress.Parse("2606:4700:4700::1111");
        private HttpClient? resolver;
        private readonly object gate = new();
        private bool disposed;

        private IPInterfaceProperties AdapterProperties()
        {
            try
            {
                OfflineTestGuard.RequireLive();
                return NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(item =>
                    item.Id.Trim('{', '}').Equals(adapterId, StringComparison.OrdinalIgnoreCase) && item.OperationalStatus == OperationalStatus.Up)
                    ?.GetIPProperties() ?? throw new IOException(I18n.Diagnostic("The saved Windows adapter is no longer connected.", "e72dfca5dc15"));
            }
            catch (NetworkInformationException error)
            { throw new IOException(I18n.Diagnostic("The saved Windows adapter could not be queried.", "a6b5e28d5a3f"), error); }
        }

        private static int InterfaceIndex(IPInterfaceProperties properties, bool v4) =>
            WindowsAdapterIndex(() => v4 ? properties.GetIPv4Properties()?.Index ?? 0 : properties.GetIPv6Properties()?.Index ?? 0);

        internal int InterfaceMtu(AddressFamily family)
        {
            var properties = AdapterProperties();
            try
            {
                return family == AddressFamily.InterNetwork
                    ? properties.GetIPv4Properties()?.Mtu ?? 0 : properties.GetIPv6Properties()?.Mtu ?? 0;
            }
            catch (NetworkInformationException) { return 0; }
        }

        internal IPAddress[] SupportedAddresses(IPAddress[] addresses)
        {
            var adapter = AdapterProperties();
            return AddressesForWindowsAdapter(addresses, family => family switch
            {
                AddressFamily.InterNetwork when Socket.OSSupportsIPv4 => adapter.GetIPv4Properties()?.Index ?? 0,
                AddressFamily.InterNetworkV6 when Socket.OSSupportsIPv6 => adapter.GetIPv6Properties()?.Index ?? 0,
                _ => 0
            });
        }

        internal void Bind(Socket socket, IPAddress destination)
        {
            if (allowLoopback && IPAddress.IsLoopback(destination)) return;
            var properties = AdapterProperties();
            bool v4 = socket.AddressFamily == AddressFamily.InterNetwork;
            int index = InterfaceIndex(properties, v4);
            if (index <= 0) throw new IOException(I18n.Diagnostic("The selected Windows adapter does not support this IP family.", "061b6ab93bbe"));
            socket.SetSocketOption(v4 ? SocketOptionLevel.IP : SocketOptionLevel.IPv6, UnicastInterface,
                v4 ? IPAddress.HostToNetworkOrder(index) : index);
        }

        internal async Task<Stream> Dial(string host, int port, CancellationToken token, bool noDelay = false)
        {
            var addresses = await Resolve(host, token);
            return await Connect(addresses, port, token, noDelay);
        }

        private async Task<Stream> Connect(IPAddress[] addresses, int port, CancellationToken token, bool noDelay = false)
        {
            foreach (var address in addresses)
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(TimeSpan.FromSeconds(4));
                Socket? socket = null;
                try
                {
                    OfflineTestGuard.RequireLive();
                    socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
                    if (noDelay) socket.NoDelay = true;
                    Bind(socket, address);
                    await socket.ConnectAsync(address, port, deadline.Token);
                    var stream = new NetworkStream(socket, ownsSocket: true);
                    socket = null;
                    return stream;
                }
                catch (Exception error) when (error is SocketException or IOException or OperationCanceledException)
                {
                    token.ThrowIfCancellationRequested();
                }
                finally { socket?.Dispose(); }
            }
            throw new IOException(I18n.Diagnostic("The address is not reachable via the selected Windows adapter.", "469250903722"));
        }

        internal async Task<IPAddress[]> Resolve(string host, CancellationToken token, bool useSelectedAdapterDns = false)
        {
            host = ValidateWindowsResolverHost(host);
            if (IPAddress.TryParse(host, out var literal))
            {
                if (literal.IsIPv4MappedToIPv6) literal = literal.MapToIPv4();
                if (!allowLoopback && IPAddress.IsLoopback(literal)) throw new IOException(I18n.Diagnostic("Local targets are locked in Launcher mode.", "3234133bf498"));
                return [literal];
            }
            var available = SupportedAddresses([DnsV4, DnsV6]);
            if (available.Length == 0) throw new IOException(I18n.Diagnostic("The selected Windows adapter does not provide IPv4 or IPv6.", "35af440256ef"));
            if (useAdapterDns || useSelectedAdapterDns)
            {
                var adapterAnswers = await ResolveWithAdapterDns(host, token, available);
                if (adapterAnswers is not null) return adapterAnswers;
            }
            HttpClient dns;
            lock (gate)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                dns = resolver ??= Http(connect: (context, ct) => new(Connect(SupportedAddresses([DnsV4, DnsV6]), 443, ct)));
            }
            var result = await WindowsAdapterDnsAnswers(available, Query, token);
            return result is { Length: > 0 } ? result :
                throw new IOException(I18n.Diagnostic("The encrypted DNS service did not provide an address usable for the Windows adapter.", "128643a83c84"));

            async Task<IPAddress[]?> Query(ushort kind, CancellationToken queryToken)
            {
                using var queryDeadline = CancellationTokenSource.CreateLinkedTokenSource(queryToken);
                queryDeadline.CancelAfter(TimeSpan.FromSeconds(5));
                using var request = new HttpRequestMessage(HttpMethod.Get,
                    $"https://cloudflare-dns.com/dns-query?name={Uri.EscapeDataString(host)}&type={kind}");
                request.Options.Set(NoRedirect, true);
                request.Headers.UserAgent.ParseAdd("MultiTunnelDL");
                request.Headers.Accept.ParseAdd("application/dns-json");
                using var response = await dns.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, queryDeadline.Token);
                response.EnsureSuccessStatusCode();
                await using var body = await response.Content.ReadAsStreamAsync(queryDeadline.Token);
                using var json = JsonDocument.Parse(await Torrent.ReadBounded(body, 65536, queryDeadline.Token));
                List<IPAddress> output = [];
                if (!json.RootElement.TryGetProperty("Answer", out var answers) || answers.ValueKind != JsonValueKind.Array) return [];
                foreach (var answer in answers.EnumerateArray())
                {
                    if (answer.TryGetProperty("type", out var type) && type.GetInt32() == kind &&
                        answer.TryGetProperty("data", out var data) && IPAddress.TryParse(data.GetString(), out var ip) &&
                        !IPAddress.IsLoopback(ip) && !ip.IsIPv4MappedToIPv6)
                        output.Add(ip);
                }
                return output.ToArray();
            }
        }

        public void Dispose()
        {
            lock (gate)
            {
                disposed = true;
                resolver?.Dispose();
            }
        }
    }
}
