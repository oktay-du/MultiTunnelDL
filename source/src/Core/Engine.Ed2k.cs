using System.Net;

namespace MultiTunnelDL.Core;

public sealed record Ed2kBootstrapLists(string[] Servers, string[] Nodes)
{
    public Ed2kContactMerge? TcpReview { get; init; }
    public Ed2kContactMerge? KadReview { get; init; }
}
public sealed record Ed2kNetworkCheck(int Tcp, int Udp, int TcpAttempted, int UdpAttempted, bool KadAvailable = true);

public sealed partial class Engine
{
    private bool IsEd2kVpn(Profile? profile) => profile is not null && Ed2kVpnCandidate()?.Id == profile.Id;

    private Profile? Ed2kVpnCandidate(bool? useHostVpn = null)
    {
        if (useHostVpn ?? state.Settings.Ed2kUseHostVpn)
            return AppTunnelHostReady(ReadHostNetwork()) ? windowsLauncher : null;
        if (!LauncherEnabled || !launcherReady || state.Settings.LauncherVpnProfile != LauncherWindowsVpn &&
            (state.Settings.UnsafeRouting || state.Settings.AllowPhysicalUnderlay))
            return null;
        var profile = state.Settings.LauncherVpnProfile == LauncherWindowsVpn ? windowsLauncher :
            state.Profiles.Find(item => item.Id == state.Settings.LauncherVpnProfile);
        return profile is { Enabled: true } ? profile : null;
    }

    private static bool Ed2kSupportsKad(Profile profile) =>
        profile.Id == LauncherWindowsVpn || Transport.ProfileSupportsTrackerUdp(profile);

    private Profile RequireEd2kVpn(bool kad, bool? useHostVpn = null)
    {
        var profile = Ed2kVpnCandidate(useHostVpn) ??
            throw new IOException((useHostVpn ?? state.Settings.Ed2kUseHostVpn)
                ? "eD2k requires an active Windows VPN adapter with multitunnelDL program filters."
                : "eD2k requires the active launcher VPN with blocked direct output.");
        if (kad && !Ed2kSupportsKad(profile))
            throw new IOException(I18n.Diagnostic("Kad needs a VPN route with protected UDP.", "ab78d2fbdad5"));
        return profile;
    }

    public async Task<object> ApplyEd2kBootstrapLists(CancellationToken token, bool? useHostVpn = null,
        bool withServers = true, bool withKad = true)
    {
        var host = useHostVpn ?? GetSettings().Ed2kUseHostVpn;
        var lists = await FetchEd2kBootstrapLists(token, host, withServers, withKad);
        lock (gate)
        {
            token.ThrowIfCancellationRequested();
            var route = RequireEd2kVpn(withKad, host);
            var settings = CopySettings();
            var tcp = Ed2kContactMerge.Create(settings.Ed2kServers, lists.Servers, false);
            var udp = Ed2kContactMerge.Create(settings.Ed2kKadNodes, lists.Nodes, true);
            if (tcp.Added > 0) settings.Ed2kServers = string.Join('\n', tcp.Addresses);
            if (udp.Added > 0) settings.Ed2kKadNodes = string.Join('\n', udp.Addresses);
            if (tcp.Added + udp.Added > 0) Configure(settings);
            return new { servers = tcp.Addresses.Length, nodes = udp.Addresses.Length, route = route.Name,
                added = tcp.Added + udp.Added, duplicates = tcp.Duplicates + udp.Duplicates +
                    (lists.TcpReview?.Duplicates ?? 0) + (lists.KadReview?.Duplicates ?? 0),
                skipped = tcp.Excess + udp.Excess + (lists.TcpReview?.Excess ?? 0) + (lists.KadReview?.Excess ?? 0),
                invalid = (lists.TcpReview?.Invalid ?? 0) + (lists.KadReview?.Invalid ?? 0),
                capacity = Ed2kContactMerge.Capacity, enabled = settings.Ed2kDownloads };
        }
    }

    public async Task<Ed2kBootstrapLists> FetchEd2kBootstrapLists(CancellationToken token, bool? useHostVpn = null,
        bool withServers = true, bool withKad = true)
    {
        if (!withServers && !withKad) throw new ArgumentException(I18n.Diagnostic("Select at least one list.", "0da7323324e0"));
        OfflineTestGuard.RequireLive();
        var host = useHostVpn ?? GetSettings().Ed2kUseHostVpn;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, token);
        timeout.CancelAfter(TimeSpan.FromSeconds(40));
        if (!host) await AwaitLauncherReadiness(timeout.Token);
        Lease lease;
        string key;
        lock (gate)
        {
            var profile = RequireEd2kVpn(withKad, host);
            var core = CoreFor(profile);
            key = TransportKey(profile, core);
            lease = Borrow(key, profile, core);
        }
        try
        {
            var transport = await lease.Transport.WaitAsync(timeout.Token);
            if (withKad && !transport.SupportsProtectedPeerUdp)
                throw new IOException(I18n.Diagnostic("No protected Kad UDP path was opened on the VPN route.", "a9d9607b1368"));
            return await Ed2kContactMerge.Load(withServers, withKad, Fetch);

            async Task<byte[]> Fetch(string name)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, $"https://upd.emule-security.org/{name}");
                request.Options.Set(Transport.NoRedirect, true);
                using var response = await transport.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                response.EnsureSuccessStatusCode();
                await using var body = await response.Content.ReadAsStreamAsync(timeout.Token);
                return await Torrent.ReadBounded(body, 1024 * 1024, timeout.Token);
            }
        }
        finally { Return(key, lease); }
    }

    public async Task<SearchResults> SearchEd2k(string query, CancellationToken token)
    {
        RequireNetworkAction("ed2k","search");
        query = query.Trim();
        if (query.Length is < 1 or > 200 || query.Any(char.IsControl))
            throw new FormatException(I18n.Diagnostic("Enter an eD2k search term with 1 to 200 characters.", "3d504a9dce19"));

        OfflineTestGuard.RequireLive();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, token);
        timeout.CancelAfter(TimeSpan.FromSeconds(40));
        bool host;
        IPEndPoint[] servers,nodes;
        lock(gate)
        {
            if(!Ed2kAccess.CanSearch(state.Settings))
                throw new IOException(I18n.Diagnostic("Under Settings › eD2k, activate at least one search source with contacts.", "0416a4e8d317"));
            host=Ed2kAccess.SearchViaHost(state.Settings);
            (servers,nodes)=SelectedEd2kEndpoints(state.Settings,true);
            if(servers.Length==0 && nodes.Length==0)throw new IOException(I18n.Diagnostic("No active search contacts available.", "0a36b18ccbdb"));
            ed2kSearchScopes.Add(timeout);
        }
        try
        {
            if(!host)await AwaitLauncherReadiness(timeout.Token);
            Lease lease;
            string key;
            lock(gate)
            {
                timeout.Token.ThrowIfCancellationRequested();
                var profile=RequireEd2kVpn(nodes.Length>0,host);
                var core=CoreFor(profile);
                key=TransportKey(profile,core);
                lease=Borrow(key,profile,core);
            }
            try
            {
                using var filter=UseDomainFilter(DomainFilterUse.Torrent);
                var transport=await lease.Transport.WaitAsync(timeout.Token);
                timeout.Token.ThrowIfCancellationRequested();
                if(nodes.Length>0 && !transport.SupportsProtectedPeerUdp)
                    throw new IOException(I18n.Diagnostic("No protected UDP is available for the selected Kad search.", "987bd0553869"));
                var result=await Ed2kDiscovery.Search(query,servers,nodes,transport.OpenPeer,
                    nodes.Length>0?transport.OpenProtectedPeerDatagrams:null,timeout.Token);
                timeout.Token.ThrowIfCancellationRequested();
                return result;
            }
            finally{Return(key,lease);}
        }
        finally{lock(gate)ed2kSearchScopes.Remove(timeout);}
    }

    internal static (IPEndPoint[] Servers,IPEndPoint[] Nodes) SelectedEd2kEndpoints(Settings settings,bool search)
    {
        if(!NetworkPermits(settings,"ed2k",search?"search":"sources"))return ([],[]);
        var rules=Ed2kAccess.Read(settings);
        if(!settings.Ed2kDownloads || !search && !rules.Download)return ([],[]);
        return ((search?rules.SearchServers:rules.ResolveServers)?Ed2kDiscovery.Endpoints(settings.Ed2kServers,"eD2k-Server"):[],
            (search?rules.SearchKad:rules.ResolveKad)?Ed2kDiscovery.Endpoints(settings.Ed2kKadNodes,"Kad-Startknoten"):[]);
    }

    public async Task<Ed2kNetworkCheck> CheckEd2kNetwork(CancellationToken token, bool checkTcp = true, bool checkKad = true)
    {
        OfflineTestGuard.RequireLive();
        if (!GetSettings().Ed2kUseHostVpn) await AwaitLauncherReadiness(token);
        IPEndPoint[] servers, nodes;
        Lease lease;
        string key;
        lock (gate)
        {
            (servers, nodes) = Ed2kEndpoints();
            var profile = RequireEd2kVpn(kad: false);
            var core = CoreFor(profile);
            key = TransportKey(profile, core);
            lease = Borrow(key, profile, core);
        }
        try
        {
            var transport = await lease.Transport.WaitAsync(token);
            bool kad = transport.SupportsProtectedPeerUdp;
            var tcpTargets = checkTcp ? servers : [];
            var udpTargets = checkKad && kad ? nodes : [];
            var (tcp, udp) = await Ed2kDiscovery.Probe(tcpTargets, udpTargets, transport.OpenPeer,
                kad ? transport.OpenProtectedPeerDatagrams : null, token);
            return new(tcp, udp, Math.Min(tcpTargets.Length, 4), Math.Min(udpTargets.Length, 8), kad);
        }
        finally { Return(key, lease); }
    }

    public static async Task<string[]> ReadEd2kKadNodes(string path, CancellationToken token = default)
    {
        if (Path.GetExtension(path).Equals(".json", StringComparison.OrdinalIgnoreCase))
        {
            var review = await ReviewLocalSourceFile(path, token);
            if (review.Addresses.Length == 0) throw new FormatException(I18n.Diagnostic("Do not contain allowed Kad contacts.", "a9e3e54b811c"));
            return review.Addresses;
        }
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous);
        var data = await Torrent.ReadBounded(file, 1024 * 1024, token);
        return Ed2kDiscovery.ReadNodesFile(data).Select(endpoint => endpoint.ToString()).ToArray();
    }

    public static async Task<string[]> ReadEd2kServers(string path, CancellationToken token = default)
    {
        await using var file = File.OpenRead(path);
        var data = await Torrent.ReadBounded(file, 1024 * 1024, token);
        return Ed2kDiscovery.ReadServerFile(data).Select(endpoint => endpoint.ToString()).ToArray();
    }

    private Task<Ed2kDiscovery.FoundPeer[]> DiscoverEd2k(Transport transport, Ed2kFileLink file, CancellationToken token)
    {
        IPEndPoint[] servers, nodes;
        lock (gate) (servers, nodes) = SelectedEd2kEndpoints(state.Settings,false);
        if (nodes.Length > 0 && !transport.SupportsProtectedPeerUdp)
            throw new IOException(I18n.Diagnostic("For Kad, there is no protected UDP available on the VPN route.", "a8307e3c79a3"));
        return Ed2kDiscovery.FindWithOrigin(file, servers, nodes, transport.OpenPeer,
            transport.SupportsProtectedPeerUdp ? transport.OpenProtectedPeerDatagrams : null, token);
    }

    private (IPEndPoint[] Servers, IPEndPoint[] Nodes) Ed2kEndpoints() =>
        (Ed2kDiscovery.Endpoints(state.Settings.Ed2kServers, "eD2k-Server"),
         Ed2kDiscovery.Endpoints(state.Settings.Ed2kKadNodes, "Kad-Startknoten"));
}
