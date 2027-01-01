using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record RoutedWebPage(Uri Address, string MediaType, string Text);
public sealed record BrowserRoutingRules(bool BlockAds = false, bool RegionalOnHostVpn = false, bool MicrosoftOnHostVpn = false);

public sealed partial class Engine
{
    private const string ByeDpiBrowserRoute = "byedpi-browser";
    public string BrowserDataPath => Path.Combine(Storage.Root, "browser-profile");

    public BrowserRoutingRules BrowserRules() { lock (gate) return state.BrowserRouting; }

    public void SaveBrowserRules(BrowserRoutingRules settings)
    {
        lock (gate)
        {
            var previous = state.BrowserRouting;
            state.BrowserRouting = settings;
            try { Storage.Save(state); }
            catch { state.BrowserRouting = previous; throw; }
        }
    }

    public IAsyncDisposable OpenBrowserRelay(string route, out int port)=>OpenBrowserRelay(route,out port,null);

    private IAsyncDisposable OpenBrowserRelay(string route,out int port,string? movieCountry)
    {
        lock (gate)
        {
            if (!BrowserRoutes().Any(choice => choice.Id == route))
                throw new IOException(I18n.Diagnostic("Select an active browser tunnel.", "6e13c88d0384"));
            var relay = new AppGateway(0, (host, targetPort, token) =>
            {
                var destination = BrowserRelayDestination(host, route.StartsWith("tor-managed-", StringComparison.Ordinal));
                if(movieCountry!=null)
                {
                    // This session is pinned, including redirects, regional hosts and subresources.
                    lock(gate)RequireMovieRoute(state.Profiles.Find(p=>p.Id==route),route,movieCountry);
                    return OpenAssignedTarget(route,destination,targetPort,token,use:BrowserFilterUse(route));
                }
                return OpenBrowserTarget(route, destination, targetPort, token);
            }, (_, _, _) => throw new IOException(I18n.Diagnostic("The browser uses TCP.", "aba8104de379")), () => false, lifetime.Token);
            port = relay.Port;
            return relay;
        }
    }

    internal (IAsyncDisposable Relay,int Port) StartMovieRelay(MovieRoute route)
    {
        lock(gate)
        {
            if(!CanOpenMovie(route.Id,route.Country))throw new IOException(I18n.Diagnostic("Film tunnel is no longer available.", "3c1571351632"));
            var relay=OpenBrowserRelay(route.Id,out int port,route.Country);
            return (relay,port);
        }
    }

    public RouteServiceChoice[] ProxyBrowserRoutes() => !OperatingSystem.IsWindows() ? BrowserRoutes() :
        [.. BrowserRoutes(), new(ByeDpiBrowserRoute, "ByeDPI over host VPN · IPv4")];

    public async Task<(IAsyncDisposable Relay, int Port)> StartBrowserRelay(string route,
        Func<string, Task>? requestByeDpiProtection = null)
    {
        if (route != ByeDpiBrowserRoute)
        {
            var relay = OpenBrowserRelay(route, out int port);
            return (relay, port);
        }
        var executable = Transport.ByeDpiBinary;
        if (!OperatingSystem.IsWindows() || !File.Exists(executable))
            throw new IOException(I18n.Diagnostic("ByeDPI is missing. Install the ByeDPI core for Windows.", "79cfbc2ea0eb"));

        var host = ByeDpiHost();
        var adapterId = host.AdapterId!;
        if (!HostVpn.ByeDpiProtected(host))
        {
            await Transport.VerifyByeDpiBinary(executable, lifetime.Token);
            if (requestByeDpiProtection is null)
                throw new IOException(I18n.Diagnostic("The host VPN filter for ciadpi.exe is missing.", "72dd74ab0928"));
            await requestByeDpiProtection(adapterId);
            VerifyByeDpiHost(adapterId);
        }
        OfflineTestGuard.RequireLive();
        var source = NetworkInterface.GetAllNetworkInterfaces()
            .FirstOrDefault(item => item.OperationalStatus == OperationalStatus.Up && Guid.TryParse(item.Id, out var id)
                && id == Guid.Parse(adapterId))?.GetIPProperties().UnicastAddresses
            .Select(item => item.Address)
            .FirstOrDefault(ip => ip.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ip)
                && !ip.Equals(IPAddress.Any) && ip.GetAddressBytes() is not [169, 254, _, _]);
        if (source is null) throw new IOException(I18n.Diagnostic("The host VPN adapter does not have an IPv4 address for ByeDPI.", "753cb6de47d0"));

        var resolver = Transport.OpenWindowsAdapter(adapterId, allowLoopback: false, useAdapterDns: true);
        Transport? helper = null;
        try
        {
            helper = await Transport.OpenByeDpi(executable, source, lifetime.Token).ConfigureAwait(false);
            var relay = new AppGateway(0, Open, (_, _, _) => throw new IOException(I18n.Diagnostic("ByeDPI uses TCP.", "81f55a5a666e")),
                () => false, lifetime.Token);
            return (new ByeDpiRelay(relay, helper, resolver), relay.Port);
        }
        catch
        {
            helper?.Dispose();
            resolver.Dispose();
            throw;
        }

        async Task<Stream> Open(string host, int port, CancellationToken token)
        {
            using var domainFilter = UseDomainFilter(DomainFilterUse.Browser);
            var destination = BrowserRelayDestination(host, allowOnion: false);
            CheckFilteredDomain(destination);
            VerifyByeDpiHost(adapterId);
            if (!helper!.LauncherTransportAvailable)
                throw new IOException(I18n.Diagnostic("The protected ByeDPI route is no longer available.", "c718b4c4c929"));
            var addresses = await resolver.ResolveOnWindowsAdapter(destination, token);
            foreach (var ip in addresses.Where(ip => ip.AddressFamily == AddressFamily.InterNetwork && IsPublicTrackerAddress(ip)))
            {
                try { return await helper.OpenTarget(ip.ToString(), port, token); }
                catch (IOException) { token.ThrowIfCancellationRequested(); }
            }
            throw new IOException(I18n.Diagnostic("No public IPv4 address for this destination can be reached via ByeDPI.", "a86bdea74f0f"));
        }
    }

    private static HostVpnView ByeDpiHost()
    {
        var host = HostVpn.Status();
        if (!AppTunnelHostReady(host) || host.AdapterId is null)
            throw new IOException(I18n.Diagnostic("ByeDPI requires a connected host VPN with active protection.", "9e5f98e262d3"));
        return host;
    }

    private static void VerifyByeDpiHost(string expectedAdapter)
    {
        try
        {
            var host = ByeDpiHost();
            if (!expectedAdapter.Equals(host.AdapterId, StringComparison.OrdinalIgnoreCase) || !HostVpn.ByeDpiProtected(host))
                throw new IOException(I18n.Diagnostic("The protected ByeDPI route is no longer available.", "c718b4c4c929"));
        }
        catch (System.ComponentModel.Win32Exception error)
        {
            throw new IOException(I18n.Diagnostic("The host VPN filter for ByeDPI could not be read.", "1e01e09cc960"), error);
        }
    }

    private sealed class ByeDpiRelay(AppGateway relay, Transport helper, Transport resolver) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            try { await relay.DisposeAsync(); }
            finally
            {
                try { helper.Dispose(); }
                finally { resolver.Dispose(); }
            }
        }
    }

    private static string BrowserRelayDestination(string host, bool allowOnion)
    {
        var destination = host.TrimEnd('.');
        if ((!destination.Contains('.') && !IPAddress.TryParse(destination, out _)) ||
            destination.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            destination.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) ||
            destination.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
            IPAddress.TryParse(destination, out var address) && !IsPublicTrackerAddress(address) ||
            IsOnion(destination) && !allowOnion)
            throw new IOException(I18n.Diagnostic("For this browser destination, the selected tunnel is unsuitable.", "d1683b57a8ab"));
        return destination;
    }

    private static bool BrowserDomainMatches(string host, string suffix) =>
        host.Equals(suffix, StringComparison.OrdinalIgnoreCase) ||
        host.EndsWith("." + suffix, StringComparison.OrdinalIgnoreCase);

    private async Task<Stream> OpenBrowserTarget(string route, string host, int port, CancellationToken token)
    {
        var use = BrowserFilterUse(route);
        bool hostRoute;
        lock (gate)
        {
            var rules = state.BrowserRouting;
            hostRoute = !route.StartsWith("tor-managed-", StringComparison.Ordinal) &&
                AppTunnelHostReady(ReadHostNetwork()) &&
                (rules.RegionalOnHostVpn && state.Settings.RoutingRegionConfirmed && state.Settings.RoutingRegion != "other" &&
                    host.EndsWith("." + state.Settings.RoutingRegion, StringComparison.OrdinalIgnoreCase) ||
                 rules.MicrosoftOnHostVpn && new[] { "microsoft.com", "office.com", "windowsupdate.com", "live.com" }
                    .Any(suffix => BrowserDomainMatches(host, suffix)));
        }
        if (!hostRoute) return await OpenAssignedTarget(route, host, port, token, use: use);
        using var domainFilter = UseDomainFilter(use);
        lock (gate)
            if (!BrowserRoutes().Any(choice => choice.Id == route))
                throw new IOException(I18n.Diagnostic("The selected browser tunnel is no longer active.", "eff986ff39af"));
        var adapter = Transport.OpenWindowsLauncher();
        try { return new LeasedAppStream(await adapter.OpenTarget(host, port, token), adapter.Dispose); }
        catch { adapter.Dispose(); throw; }
    }

    public RouteServiceChoice[] BrowserRoutes()
    {
        lock (gate)
            return DownloadCandidates().OfType<Profile>().Where(profile => profile.Enabled && profile.Id != NativeWindowsRoute &&
                (profile.Type != "tor" || profile.Id.StartsWith("tor-managed-", StringComparison.Ordinal) && ManagedTorReady(profile)))
                .Select(profile => new RouteServiceChoice(profile.Id, RouteDisplayName(profile.Type, profile.Name,
                    profile.SourceName, CountryOf(profile)))).DistinctBy(route => route.Id).ToArray();
    }

    public async Task<RoutedWebPage> ReadRoutedPage(string route, string address, CancellationToken token)
    {
        using var domainFilter = UseDomainFilter(BrowserFilterUse(route));
        var uri = BrowserAddress(address);
        lock (gate)
        {
            if (!BrowserRoutes().Any(choice => choice.Id == route))
                throw new IOException(I18n.Diagnostic("Select an active tunnel or start the managed gate.", "15cc2cc9ae7d"));
            if (IsOnion(uri.IdnHost) && !route.StartsWith("tor-managed-", StringComparison.Ordinal))
                throw new IOException(I18n.Diagnostic("Onion addresses need the managed Tor connection.", "8274fbff58d6"));
        }
        var (key, lease) = BorrowAssignedRoute(route);
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, token);
            deadline.CancelAfter(TimeSpan.FromSeconds(35));
            var transport = await lease.Transport.WaitAsync(deadline.Token);
            for (int redirects = 0; redirects < 7; redirects++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                request.Options.Set(Transport.NoRedirect, true);
                request.Headers.UserAgent.ParseAdd("MultiTunnelDL");
                using var response = await transport.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
                if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is { } location)
                {
                    uri = BrowserAddress(new Uri(uri, location).AbsoluteUri);
                    if (IsOnion(uri.IdnHost) && !route.StartsWith("tor-managed-", StringComparison.Ordinal))
                        throw new IOException(I18n.Diagnostic("The forwarding destination needs Tor.", "cd36963ba4d9"));
                    continue;
                }
                response.EnsureSuccessStatusCode();
                var kind = response.Content.Headers.ContentType?.MediaType ?? "";
                if (!kind.StartsWith("text/", StringComparison.OrdinalIgnoreCase) &&
                    kind is not ("application/json" or "application/xhtml+xml"))
                    throw new IOException(I18n.Diagnostic("This page does not provide a supported document.", "5d4cd6511faf"));
                await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token);
                return new(uri, kind, Encoding.UTF8.GetString(await Torrent.ReadBounded(stream, 2 * 1024 * 1024, deadline.Token)));
            }
            throw new IOException(I18n.Diagnostic("Too many redirects.", "2b336a3b4c74"));
        }
        finally { Return(key, lease); }
    }

    private static DomainFilterUse BrowserFilterUse(string route) =>
        route.StartsWith("tor-managed-", StringComparison.Ordinal) ?
            DomainFilterUse.Browser | DomainFilterUse.Tor : DomainFilterUse.Browser;

    private static Uri BrowserAddress(string address)
    {
        var uri = WebUrl(address);
        var host = uri.IdnHost.TrimEnd('.');
        if (!uri.IsDefaultPort || host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) ||
            (IPAddress.TryParse(host.Trim('[', ']'), out var ip) ? !IsPublicTrackerAddress(ip) : !host.Contains('.')) ||
            (uri.Scheme != "https" && !IsOnion(uri.IdnHost)))
            throw new FormatException(I18n.Diagnostic("Enter a public HTTPS address or a .onion address.", "30825a176952"));
        return uri;
    }

    public async Task<bool> CheckBrowserTor(string id, CancellationToken token)
    {
        var page = await ReadRoutedPage(id, "https://check.torproject.org/api/ip", token);
        using var result = JsonDocument.Parse(page.Text);
        return result.RootElement.TryGetProperty("IsTor", out var value) && value.ValueKind == JsonValueKind.True;
    }
}
