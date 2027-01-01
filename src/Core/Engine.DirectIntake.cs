namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    private HostVpnView? hostNetwork;
    private DateTimeOffset hostNetworkChecked;
    public bool MonitorAutomaticHostVpn { get; init; }
    public const string DirectRoute = "direct";
    public static string DirectName => DesktopPlatform.Wine ? "Linux · Direct" : "Windows connection without order VPN";
    public static IReadOnlyList<(string Id, string Name)> DirectServiceOptions { get; } =
        [("http", "HTTP(S), HLS, DASH and FTP"), ("torrent", "BitTorrent"), ("nzb", "NZB and Usenet"),
         ("premium", "Premium-Hoster"), ("multihoster", "Multihoster"), ("tor", "Portables Tor"), ("app", "Internal App Services")];

    private HostVpnView? ReadHostNetwork()
    {
        if (!BackgroundNetworkEnabled) return null;
        if (hostNetworkChecked > DateTimeOffset.UtcNow) return hostNetwork;
        var previous = hostNetwork;
        try
        {
            hostNetwork = DesktopPlatform.NativeWindows ? HostVpn.Status() : null;
            if (MonitorAutomaticHostVpn && hostNetwork is not null)
                hostNetwork = HostVpn.RefreshAutomaticBinding(hostNetwork);
        }
        catch (Exception error) when (error is IOException or System.ComponentModel.Win32Exception) { hostNetwork = null; }
        hostNetworkChecked = DateTimeOffset.UtcNow.AddSeconds(1);
        bool allowPhysical = state.Settings.UnsafeRouting && state.Settings.AllowPhysicalUnderlay;
        var previousAdapter = UnderlayAdapter(previous, allowPhysical);
        if (previous is not null &&
            (previousAdapter != UnderlayAdapter(hostNetwork, allowPhysical) ||
             state.Settings.AppVpnFallback && SelectAppBootstrapAdapter(previous)?.Id != SelectAppBootstrapAdapter(hostNetwork)?.Id ||
             previous.ProtectionInstalled != hostNetwork?.ProtectionInstalled || previous.AllowUnprotected != hostNetwork?.AllowUnprotected))
        {
            CancelAllRouteTraffic();
            StopPortableTor();
            ResetLauncher();
        }
        return hostNetwork;
    }

    public void RefreshHostNetwork()
    {
        lock (gate)
        {
            hostNetworkChecked = default;
            ReadHostNetwork();
        }
    }

    private string? WindowsDownloadAdapter() => UnderlayAdapter(ReadHostNetwork(),
        state.Settings.UnsafeRouting && state.Settings.AllowPhysicalUnderlay);

    public string HostVpnSummary()
    {
        lock (gate)
        {
            if (DesktopPlatform.Wine) return I18n.Get("Windows network filters and VPN drivers are unavailable on Linux. No Windows VPN protection is active.", "5e71cb9bcdf3");
            var host = ReadHostNetwork();
            var active = host is null ? null : HostVpn.SelectAdapter(host, "auto", "", host.ExcludedAdapters, false);
            if (active is null) return "Windows does not currently report an active VPN as an Internet route.";
            if (!AppTunnelHostReady(host))
                return $"Windows uses {active.Name}The MultiTunnelDL program filter for this route is missing or still tied to another adapter.";
            return $"{host!.InterfaceName} · MultiTunnelDL program filter active.";
        }
    }

    internal static bool AppTunnelHostReady(HostVpnView? host) =>
        host is { ProtectionInstalled: true, RoutesThroughSelection: true, AllowUnprotected: false, AdapterId: { Length: > 0 } id } &&
        !host.ExcludedAdapters.Contains(id, StringComparer.OrdinalIgnoreCase) &&
        host.Adapters.Any(adapter => adapter.Up && adapter.VpnHint is not null &&
            adapter.Id.Equals(id, StringComparison.OrdinalIgnoreCase) &&
            (adapter.Name.Equals(host.DefaultIpv4, StringComparison.OrdinalIgnoreCase) ||
             !host.Ipv6DisabledOutsideLoopback && adapter.Name.Equals(host.DefaultIpv6, StringComparison.OrdinalIgnoreCase)));

    private void RequireAppTunnelUnderlay(Profile profile)
    {
        if (allowLocalTestProxy && (profile.Type is "http" or "socks5" or "tor") &&
            Uri.TryCreate(profile.Data, UriKind.Absolute, out var proxy) && Services.Local(proxy))
            return;
        lock (gate)
            if (!TunnelUnderlayReady())
                throw new IOException(I18n.Diagnostic("The tunnel is waiting for the shared Windows adapter with active program filter.", "08ff792e31de"));
    }

    private static bool LocalHttp(DownloadItem job) => job.Kind is "http" or "hls" or "dash" &&
        System.Net.IPAddress.TryParse(job.Host.Trim('[', ']'), out var ip) && System.Net.IPAddress.IsLoopback(ip);

    public bool DirectAllowed(string scope)
    {
        lock (gate) return state.Settings.UnsafeRouting && state.Settings.DirectServices.Contains(scope);
    }

    public void SetDirectService(string scope, bool allowed)
    {
        if (!DirectServiceOptions.Any(option => option.Id == scope)) throw new FormatException(I18n.Diagnostic("Unknown download service.", "d33ec7506cdc"));
        lock (gate)
        {
            if (allowed && !state.Settings.UnsafeRouting)
                throw new IOException(I18n.Diagnostic("Direct shares are available under Network Routing Protection in Unsafe mode.", "c43b81d88556"));
            var rules = state.Settings.DirectServices.Where(option => option != scope);
            state.Settings.DirectServices = allowed ? [.. rules, scope] : [.. rules];
            if (!allowed)
            {
                foreach (var job in state.Jobs.Where(job => scope == DirectScope(job, FindAccount(job.AccountName))))
                    if (running.TryGetValue(job.Id, out var active) && active.ProfileId == DirectRoute)
                    {
                        active.Reassign = false;
                        active.Cancellation.Cancel();
                    }
            }
            if (!allowed && scope == "tor" && state.Tor.UpstreamRoute.Length == 0) StopPortableTor();
            if (!allowed && scope == "app")
            {
                directPermission.Cancel();
                directPermission.Dispose();
                directPermission = new();
            }
            Storage.Save(state);
        }
    }

    public void SetAdminStartup(bool required)
    {
        lock (gate)
        {
            state.Settings.StartAsAdministrator = required;
            Storage.Save(state);
        }
    }

    private static string? DirectScope(DownloadItem job, Account? account) =>
        IsOverlayHost(job.Host) ? null : job.Kind switch
        {
            "torrent" => "torrent",
            "usenet" or "nzb" => "nzb",
            "http" when account is not null => AccountProviders.Category(account.Provider) == "Multihoster" ? "multihoster" : "premium",
            "http" or "hls" or "dash" or "ftp" => "http",
            _ => null
        };

    // The Linux system route has no WFP protection. Never use it for a failed tunnel,
    // automatic route selection, accounts, plugins, trackers or application traffic.
    private bool LinuxHttpOption(DownloadItem job, Account? account) =>
        DesktopPlatform.Wine && BackgroundNetworkEnabled && !OfflineTestGuard.IsSealed &&
        state.Settings.UnsafeRouting && state.Settings.AllowPhysicalUnderlay &&
        !state.Settings.RequireApplicationVpn && DirectAllowed("http") &&
        job.Kind == "http" && account is null && job.AccountName is null &&
        job.Plugin is null && job.Builtin is null && !job.PublicMovie && !job.AdaptiveRouting &&
        !IsOverlayHost(job.Host) && job.RequiredRoute is null or DirectRoute;

    private bool MayUseDirect(DownloadItem job, Account? account)
    {
        if(job.PublicMovie)return false;
        if (job.Kind == "http" && account is null && job.Plugin is null &&
            Uri.TryCreate(job.Url, UriKind.Absolute, out var origin) && DownloadSessionFor(origin) is not null) return false;
        var scope = DirectScope(job, account);
        if (scope is null) return false;
        if (!DirectAllowed(scope)) return false;
        if (WindowsDownloadAdapter() is null && !LocalHttp(job) && !LinuxHttpOption(job, account)) return false;
        if (job.Kind == "torrent" && TorrentDiscoveryMethods(job) == TorrentDiscoveryRoute.None) return false;
        if (job.Kind == "usenet" && state.NewsServer is null) return false;
        if (job.Kind != "http") return true;
        if (account is not null) return CurrentPlan(account) == "premium" && VerifiedAccount(account);
        var guest = IntakeAccount(job, []);
        return HosterRuleFor(job.Host)?.AllowGuest != false &&
            (guest.GuestRoute is null or DirectRoute) && !guest.Avoid.Contains(DirectRoute);
    }

    private Account? DirectIntakeAccount(DownloadItem job)
    {
        if (job.Kind != "http" || job.PublicMovie || IsOnion(job.Host)) return null;
        return state.Accounts.FirstOrDefault(account => MayUseDirect(job, account) &&
            IntakeAccount(job, state.Profiles.Cast<Profile?>().ToArray(), account.Name).Account is not null);
    }

    private bool CanUseDefaultDirectNews(DownloadItem job) =>
        !job.BatchDistinctExit && job.Kind == "usenet" && job.RequiredRoute is null && state.NewsServer?.RouteId == DirectRoute;

    private bool BoundToRoute(DownloadItem job, Account account, string? route)
    {
        lock (gate) return account.RouteId == route ||
            route == DirectRoute && job.RequiredRoute == DirectRoute && MayUseDirect(job, account);
    }

    private IntakeRoute DescribeRoute(Profile profile, Account? account, string host)
    {
        var speed = profile.MeasuredDownload ?? profile.BytesPerSecond;
        bool slow = speed is > 0 && speed < Math.Max(1, state.Settings.SlowKiB) * 1024d || profile.Latency >= 1500;
        var usage = DescribeUsage(profile.Id, UsageExit(profile), host);
        var name = RouteDisplayName(profile.Type, profile.Name, profile.SourceName, CountryOf(profile));
        if (host == "bittorrent" && profile.TorrentVerifiedAt >= DateTimeOffset.UtcNow.AddDays(-1)) name += " · DHT + UDP tested";
        if (host == "bittorrent" && state.Settings.TorrentDht &&
            dhtObservations.TryGetValue(profile.Id, out var observed) && observed.Key == TransportKey(profile, CoreFor(profile)))
        {
            var minimum = DateTimeOffset.UtcNow - DhtFreshness;
            int count = observed.Nodes.Count(node => node.Value.Seen >= minimum);
            if (count > 0) name += $" · DHT {count}";
        }
        return new(profile.Id, name, usage.Exit, account?.Name,
            Slow: slow, InUse: usage.Active > 0, Usage: usage, AccountProvider: account?.Provider);
    }

    public static string RouteDisplayName(string type, string name, string? sourceName, string countryCode)
    {
        bool npvt = sourceName is not null && new[] { ".npvt", ".npvs", ".npv4", ".npvo" }
            .Any(extension => sourceName.EndsWith(extension, StringComparison.OrdinalIgnoreCase));
        var family = npvt ? "NPVT" : type switch
        {
            "tor" => "Tor",
            "chain/ordered" => "Chain",
            "launcher/windows" or "windows/ras" or "upstream/awg" or "upstream/psiphon" or "sing-box/wireguard" or "sing-box/openvpn-client" or
            "xray/wireguard" or "xray/masque" => "VPN",
            _ => "Proxy"
        };
        var country = countryCode.ToUpperInvariant();
        var flag = country.Length == 2 && country.All(char.IsAsciiLetterUpper)
            ? string.Concat(country.Select(letter => char.ConvertFromUtf32(0x1F1E6 + letter - 'A'))) + " " : "";
        return $"{family} · {flag}{name}";
    }

    private IntakeRoute[] IntakeOptionsWithStatus(DownloadItem job, Profile[] routes, Account? common)
    {
        var live = IntakeOptions(job, routes, common);
        var active = routes.Select(route => route.Id).ToHashSet();
        var unavailable = IntakeOptions(job, state.Profiles.Where(profile => !active.Contains(profile.Id)).ToArray(), common)
            .Where(option => option.Id != DirectRoute).Select(option => option with { Offline = true });
        return [.. live.Where(option => option.Id != DirectRoute), .. unavailable, .. live.Where(option => option.Id == DirectRoute)];
    }

    public IntakeRoute[] DownloadRouteOptions(string id)
    {
        lock (gate)
        {
            var job = state.Jobs.Find(item => item.Id == id) ?? throw new FormatException(I18n.Diagnostic("Unknown download ID.", "0299654def61"));
            var routes = IntakeRoutes([job]);
            return IntakeOptionsWithStatus(job, routes, null);
        }
    }

    public async Task ChangeDownloadRoute(string id, string? routeId)
    {
        Task? stopped = null;
        lock (gate)
        {
            var job = state.Jobs.Find(item => item.Id == id) ?? throw new FormatException(I18n.Diagnostic("Unknown download ID.", "0299654def61"));
            if (job.Status == "Finished") throw new FormatException(I18n.Diagnostic("The route of a finished download is in progress.", "90645c16e41e"));
            ValidateChoice(job, IntakeRoutes([job]));
            if (running.TryGetValue(id, out var transfer))
            {
                stopped = transfer.Task;
                transfer.Reassign = false;
                transfer.Cancellation.Cancel();
            }
        }
        if (stopped is not null) await stopped;
        lock (gate)
        {
            int index = state.Jobs.FindIndex(item => item.Id == id);
            if (index < 0 || state.Jobs[index].Status == "Finished" || running.ContainsKey(id))
                throw new IOException(I18n.Diagnostic("The job has changed its status. Please select the route again.", "c2869aedba88"));
            StoreDownloadRoute(index, routeId, stopped is not null);
        }

        IntakeRoute? ValidateChoice(DownloadItem job, Profile[] routes) => routeId is null ? null :
            IntakeOptions(job, routes, null).FirstOrDefault(route => route.Id == routeId)
                ?? throw new IOException(I18n.Diagnostic("This connection is not available or locked to the service.", "3fd5b18d2966"));
    }

    // Caller holds gate and has already stopped any running transfer.
    private void StoreDownloadRoute(int index,string? routeId,bool restart)
    {
        var job = state.Jobs[index] with
        {
            BatchDistinctExit = true, CheckedPremiumRequired = false, AutoAccountEligible = false,
            AdaptiveRouting = routeId is null && state.Jobs[index].AdaptiveRouting, AdaptiveInitialRoute = null,
            AdaptiveTriedExits = [], AdaptiveRateLimitRetries = 0, AdaptiveEvidence = null,
            ResolvedAccountLink = null, ResolvedAccountAt = null, TriedRoutes = [], Error = "", Failure = null
        };
        var routes = IntakeRoutes([job]);
        var selected = routeId is null ? null :
            IntakeOptions(job, routes, null).FirstOrDefault(route => route.Id == routeId)
            ?? throw new IOException(I18n.Diagnostic("This connection is not available or locked to the service.", "3fd5b18d2966"));
        ApplyIntakeSelection(job, selected, routes);
        if (restart || job.Status == "Error") job.Status = "Waiting";
        RecordDecision(job, "manual-route", "The download route has been changed.", routeId);
        var previous=state.Jobs[index];
        state.Jobs[index]=job;
        try{Storage.Save(state);}
        catch{state.Jobs[index]=previous;throw;}
    }
}
