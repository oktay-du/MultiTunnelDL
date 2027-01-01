using System.Net;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record LauncherVpnView(string ProfileId, string? Name, string Status, string? Address,
    DateTimeOffset? CheckedAt, bool Ready, string IspAddress, bool RequireHostFilter);
public sealed record VpnConnectionView(string Finding, string? Route, bool? Online);

public sealed partial class Engine
{
    public const string LauncherWindowsVpn = "windows-vpn";
    private readonly Profile windowsLauncher = new(LauncherWindowsVpn, "Windows-VPN (Host)", "launcher/windows", "");
    private static readonly Uri ConnectivityCheck = new("https://www.gstatic.com/generate_204");
    private const string LauncherBlocked = "The launcher is waiting for its verified VPN profile.";
    private int launcherGeneration;
    private DateTimeOffset launcherNextCheck;
    private DateTimeOffset? launcherCheckedAt;
    private string launcherStatus = LauncherBlocked;
    private Task? launcherMonitor;
    private bool launcherReady;

    public LauncherVpnView LauncherVpnStatus()
    {
        lock (gate)
        {
            string id = LauncherEnabled ? state.Settings.LauncherVpnProfile : "";
            var profile = id == LauncherWindowsVpn ? windowsLauncher : state.Profiles.Find(item => item.Id == id);
            return new(id, profile?.Name,
                id.Length == 0 ? "Off" : launcherStatus,
                profile is null ? null : UsageExit(profile), launcherCheckedAt, id.Length > 0 && launcherReady, "",
                LauncherHostRequired);
        }
    }

    public string[] LauncherVpnOptions()
    {
        lock (gate) return state.Profiles.Where(IsLauncherProtocol).Select(profile => profile.Id).ToArray();
    }

    public async Task<LauncherVpnView> CheckLauncherVpn(CancellationToken token)
    {
        Task? check;
        lock (gate)
        {
            launcherNextCheck = default;
            ScheduleLauncherCheck();
            check = launcherMonitor;
        }
        if (check is not null) await check.WaitAsync(token);
        return LauncherVpnStatus();
    }

    public LauncherVpnView SetLauncherVpn(string profileId, string ispAddress, bool requireHostFilter,
        LauncherLayerSelection? layers = null, bool downloadPool = false)
    {
        lock (gate)
        {
            if (profileId == LauncherWindowsVpn && !CanUseHostForApp)
                throw new IOException(I18n.Diagnostic("For app services via Windows, first make the app VPN optional and give direct sharing.", "d35230a5a47b"));
            if (profileId.Length > 0 && unmanagedNetworkCount != 0)
                throw new IOException(I18n.Diagnostic("A previous direct or local service connection is still running. Save the launcher route after it has ended.", "05f817e39990"));
            if (profileId.Length > 0 && profileId != LauncherWindowsVpn)
            {
                var profile = state.Profiles.Find(item => item.Id == profileId && IsLauncherProtocol(item)) ??
                    throw new FormatException(I18n.Diagnostic("Select a supported VPN profile with a set endpoint.", "d37b76f957ca"));
                if (!profile.Enabled)
                {
                    profile.Enabled = true;
                    Storage.Save(state);
                }
            }
            var settings = state.Settings;
            bool replaceRecovery = recoveredRoute is not null;
            recoveredRoute = null;
            downloadPool = true;
            requireHostFilter = profileId == LauncherWindowsVpn || !state.Settings.UnsafeRouting || !state.Settings.AllowPhysicalUnderlay;
            if (settings.LauncherVpnProfile != profileId || settings.LauncherRequireHostFilter != requireHostFilter ||
                settings.LauncherIspAddress.Length > 0 || settings.LauncherLayers != layers || settings.LauncherDownloadPool != downloadPool || replaceRecovery)
            {
                settings.LauncherVpnProfile = profileId;
                settings.LauncherIspAddress = "";
                settings.LauncherRequireHostFilter = requireHostFilter;
                settings.LauncherLayers = layers;
                settings.LauncherDownloadPool = downloadPool;
                ResetLauncher();
                Storage.Save(state);
            }
            return LauncherVpnStatus();
        }
    }

    private bool CanUseHostForApp => state.Settings.UnsafeRouting && !state.Settings.RequireApplicationVpn && DirectAllowed("app");
    private bool LauncherEnabled => state.Settings.LauncherVpnProfile.Length != 0 &&
        (state.Settings.LauncherVpnProfile != LauncherWindowsVpn || CanUseHostForApp);
    private bool LauncherHostRequired => RecoveredAdapter() is null && (state.Settings.LauncherVpnProfile == LauncherWindowsVpn ||
        !state.Settings.UnsafeRouting || !state.Settings.AllowPhysicalUnderlay);
    private bool IsApplicationProfile(Profile? profile) => LauncherEnabled && profile?.Id == state.Settings.LauncherVpnProfile;

    internal static bool IsLauncherProtocol(Profile profile)
    {
        if (profile.Type == Transport.ChainProfileType)
        {
            try { return Transport.ReadChain(profile).All(stage => stage.Type == "upstream/psiphon" || IsLauncherProtocol(stage)); }
            catch (Exception error) when (error is FormatException or JsonException) { return false; }
        }
        if (profile.Type is "sing-box/wireguard" or "sing-box/openvpn-client" or "sing-box/hysteria" or "sing-box/hysteria2" or
            "sing-box/tuic" or "sing-box/ssh" or "sing-box/anytls" or "xray/wireguard" or "xray/masque" or
            "upstream/awg" or "upstream/juicity" or "upstream/psiphon") return true;
        try
        {
            using var config = JsonDocument.Parse(profile.Data);
            var root = config.RootElement;
            return profile.Type switch
            {
                "sing-box/vless" or "sing-box/vmess" or "sing-box/trojan" =>
                    root.TryGetProperty("tls", out var tls) && tls.ValueKind == JsonValueKind.Object &&
                    tls.TryGetProperty("enabled", out var enabled) && enabled.ValueKind == JsonValueKind.True,
                "xray/vless" or "xray/vmess" or "xray/trojan" =>
                    root.TryGetProperty("streamSettings", out var stream) && stream.ValueKind == JsonValueKind.Object &&
                    stream.TryGetProperty("security", out var security) && security.GetString() is "tls" or "reality",
                "sing-box/shadowsocks" => root.TryGetProperty("method", out var method) && EncryptedCipher(method.GetString()),
                "xray/shadowsocks" => root.TryGetProperty("settings", out var settings) &&
                    settings.TryGetProperty("servers", out var servers) && servers.ValueKind == JsonValueKind.Array &&
                    servers.GetArrayLength() > 0 && servers.EnumerateArray().All(server =>
                        server.TryGetProperty("method", out var method) && EncryptedCipher(method.GetString())),
                _ => false
            };
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException) { return false; }

        static bool EncryptedCipher(string? value) => !string.IsNullOrWhiteSpace(value) &&
            !value.Equals("none", StringComparison.OrdinalIgnoreCase) && !value.Equals("plain", StringComparison.OrdinalIgnoreCase);
    }

    private bool IsLauncherManagedTor(Profile? profile) =>
        profile is not null && profile.Type == "tor" && profile.Id.StartsWith("tor-managed-", StringComparison.Ordinal) &&
        (torUpstream is not null || state.Tor.UpstreamRoute.Length == 0 && DirectAllowed("tor")) &&
        ManagedTorReady(profile);

    private bool LauncherAllows(Profile? profile) => !LauncherEnabled || profile is null ||
        profile.Id == state.Settings.LauncherVpnProfile || IsLauncherManagedTor(profile);

    private IDisposable UnmanagedNetworkOperation(string message, bool useWindowsLauncher = false)
    {
        lock (gate)
        {
            if (LauncherEnabled && !(useWindowsLauncher && launcherReady && state.Settings.LauncherVpnProfile == LauncherWindowsVpn))
                throw new IOException(message);
            unmanagedNetworkCount++;
            return new UnmanagedOperation(this);
        }
    }

    private int unmanagedNetworkCount;
    private sealed class UnmanagedOperation(Engine owner) : IDisposable
    {
        public void Dispose()
        {
            lock (owner.gate) owner.unmanagedNetworkCount--;
        }
    }

    private Profile LauncherProfile()
    {
        if (state.Settings.LauncherVpnProfile == LauncherWindowsVpn) return windowsLauncher;
        var profile = state.Profiles.Find(item => item.Id == state.Settings.LauncherVpnProfile);
        if (profile is null || !profile.Enabled || !IsLauncherProtocol(profile) ||
            RecoveredAdapter() is null && Reason(profile) is not null)
            throw new IOException(I18n.Diagnostic("The configured launcher VPN is disabled or unusable.", "aa1e5be8ac45"));
        return profile;
    }

    private void ResetLauncher()
    {
        launcherGeneration++;
        InvalidateRouteServices();
        launcherNextCheck = default;
        launcherCheckedAt = null;
        launcherReady = false;
        launcherStatus = LauncherBlocked;
        CancelLauncherTraffic();
        directPermission.Cancel();
        directPermission.Dispose();
        directPermission = new();
        if (LauncherEnabled)
        {
            foreach (var assignment in state.AppRoutes.Where(entry => entry.ProfileId == state.Settings.LauncherVpnProfile))
            {
                if (gateways.TryGetValue(assignment.Id, out var gateway)) gateway.CloseConnections();
                CancelAppWfpRelay(assignment.Id);
            }
            foreach (var transfer in running.Values.Where(transfer => transfer.UsesRoute(state.Settings.LauncherVpnProfile)))
                transfer.Cancellation.Cancel();
            foreach (var pair in transports.Where(pair => pair.Key.StartsWith(state.Settings.LauncherVpnProfile + "|", StringComparison.Ordinal)).ToArray())
                RemoveLease(pair.Key, pair.Value);
            if (state.Tor.UpstreamRoute == state.Settings.LauncherVpnProfile) StopPortableTor();
        }
    }

    private void CancelLauncherTraffic()
    {
        CancelEd2kSearches();
        CancelReport();
        RevokeNzbBridges();
        InterruptGnutellaWork();
        InterruptFastTrackWork();
        CancelWinMxWpnWork();
        aresOperation?.Cancel();
        CancelRoom(RoomNetwork.Ares, "The protected route has been changed.");
        foreach (var pair in transports.Where(pair => pair.Key.StartsWith("launcher:", StringComparison.Ordinal) ||
            pair.Key.StartsWith("app-relay:", StringComparison.Ordinal)).ToArray())
            RemoveLease(pair.Key, pair.Value);
    }

    private void CancelAllRouteTraffic()
    {
        CancelReport();
        foreach (var gateway in gateways.Values) gateway.CloseConnections();
        foreach (var operation in appWfpRelays.Values) _ = operation.CancelAsync();
        foreach (var transfer in running.Values)
        {
            transfer.Reassign = false;
            transfer.Cancellation.Cancel();
        }
        foreach (var pair in transports.ToArray()) RemoveLease(pair.Key, pair.Value);
    }

    private void ScheduleLauncherCheck()
    {
        if (!BackgroundNetworkEnabled || !LauncherEnabled || launcherMonitor?.IsCompleted == false || launcherNextCheck > DateTimeOffset.UtcNow)
            return;
        int generation = launcherGeneration;
        launcherNextCheck = DateTimeOffset.UtcNow.AddSeconds(20);
        launcherMonitor = Task.Run(async () =>
        {
            Lease? lease = null;
            string? key = null;
            try
            {
                bool existing, chain;
                lock (gate)
                {
                    if (generation != launcherGeneration || lifetime.IsCancellationRequested) return;
                    var profile = LauncherProfile();
                    chain = profile.Type == Transport.ChainProfileType || RecoveredAdapter() is not null;
                    var core = CoreFor(profile);
                    key = TransportKey(profile, core);
                    existing = transports.ContainsKey(key);
                    lease = Borrow(key, profile, core);
                }
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(existing ? 12 : 80));
                var transport = await lease.Transport.WaitAsync(timeout.Token);
                if (existing)
                {
                    if ((chain || transport.AppBootstrapAdapter is not null) && !await ProbeLauncherConnection(transport, timeout.Token))
                        throw new IOException(I18n.Diagnostic("The launcher chain does not reach the test goal.", "7599301ad365"));
                    ValidateLauncherRoute(transport, generation);
                }
            }
            catch (Exception error) when (error is IOException or HttpRequestException or OperationCanceledException or
                System.Net.Sockets.SocketException or System.ComponentModel.Win32Exception or FormatException or JsonException or InvalidOperationException)
            {
                lock (gate)
                {
                    if (generation == launcherGeneration && !lifetime.IsCancellationRequested)
                    {
                        launcherGeneration++;
                        InvalidateRouteServices();
                        launcherReady = false;
                        launcherCheckedAt = DateTimeOffset.UtcNow;
                        launcherStatus = error is IOException ? error.Message : "VPN check failed. Internet access waited.";
                        CancelLauncherTraffic();
                    }
                }
            }
            finally { if (lease is not null && key is not null) Return(key, lease); }
        });
    }

    private void CheckLauncherHost(bool required)
    {
        if (!required) return;
        var host = HostVpn.Status();
        if (!AppTunnelHostReady(host))
            throw new IOException(HostVpnSummary());
    }

    private void ValidateLauncherRoute(Transport transport, int generation)
    {
        bool requireHost;
        lock (gate) requireHost = LauncherHostRequired;
        if (transport.AppBootstrapAdapter is { } adapter)
        {
            if (SelectAppBootstrapAdapter(HostVpn.Status())?.Id != adapter)
                throw new IOException(I18n.Diagnostic("The launch adapter of the app VPN replacement has changed.", "78caa5b4c7d7"));
        }
        else CheckLauncherHost(requireHost);
        if (!transport.LauncherTransportAvailable)
            throw new IOException(I18n.Diagnostic("The process of the chosen launcher VPN is not currently running.", "84f82086da85"));
        lock (gate)
        {
            if (generation != launcherGeneration) throw new IOException(I18n.Diagnostic("The launcher VPN has been changed.", "ea7e8eec1dd8"));
            launcherCheckedAt = DateTimeOffset.UtcNow;
            launcherStatus = transport.AppBootstrapAdapter is not null ? "App VPN replacement ready" :
                RecoveredAdapter() is not null ? "App tunnels via connection fixers" : "Tunnel route ready";
            launcherReady = true;
        }
    }

    public async Task<VpnConnectionView> CheckVpnConnection(bool online, CancellationToken token)
    {
        if (online) await AwaitLauncherReadiness(token);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        Lease? lease = null;
        string? key = null;
        bool probeWindowsVpn = false;
        VpnConnectionView result;
        try
        {
            lock (gate)
            {
                if (LauncherEnabled)
                {
                    var view = LauncherVpnStatus();
                    result = new(view.Ready ? "Launcher VPN Connected" : "Launcher VPN Not Confirmed Currently", view.Name, null);
                    if (online && view.Ready)
                    {
                        var profile = LauncherProfile();
                        var core = CoreFor(profile);
                        key = TransportKey(profile, core);
                        // Use only the transport validated by the launcher monitor.
                        if (transports.TryGetValue(key, out var current) && current.Transport.IsCompletedSuccessfully)
                        {
                            lease = current;
                            lease.Users++;
                        }
                    }
                }
                else
                {
                    var host = ReadHostNetwork();
                    var selected = host is { RoutesThroughSelection: true };
                    var actual = host?.Adapters.FirstOrDefault(item =>
                        selected ? item.Id == host.AdapterId : item.Name == (host.DefaultIpv4 ?? host.DefaultIpv6));
                    result = new(selected && host?.AllowUnprotected == false ? "Windows VPN adapter with active filter" :
                        actual?.VpnHint is not null ? "Windows reports a VPN route" :
                        actual is null ? "Windows does not report an Internet route" : "No VPN detected on the Windows route",
                        actual?.Name, null);
                    probeWindowsVpn = online && selected && host?.AllowUnprotected == false;
                }
            }
            if (lease is not null)
            {
                var transport = await lease.Transport.WaitAsync(timeout.Token);
                return result with { Online = await ProbeConnection(transport.Client, timeout.Token) };
            }
            if (!probeWindowsVpn) return result;
            using var windows = Transport.OpenWindowsLauncher();
            return result with { Online = await ProbeConnection(windows.Client, timeout.Token) };
        }
        finally
        {
            if (lease is not null && key is not null) Return(key, lease);
        }
    }

    private async Task AwaitLauncherReadiness(CancellationToken token)
    {
        Task? check;
        lock (gate)
        {
            if (!LauncherEnabled || launcherReady) return;
            ScheduleLauncherCheck();
            check = launcherMonitor;
        }
        if (check is not null) await check.WaitAsync(token);
    }

    private async Task<bool> ProbeLauncherConnection(Transport transport, CancellationToken token)
    {
        NewsServer? news;
        lock (gate) news = transport.AppBootstrapAdapter is not null &&
            state.NewsServer?.RouteId == state.Settings.LauncherVpnProfile ? state.NewsServer : null;
        if (news is null) return await ProbeConnection(transport.Client, token);

        using var greeting = CancellationTokenSource.CreateLinkedTokenSource(token);
        greeting.CancelAfter(TimeSpan.FromSeconds(7));
        try
        {
            await Usenet.CheckGreeting(transport, news, greeting.Token);
            return true;
        }
        catch (Exception error) when (!token.IsCancellationRequested && ProbeError(error))
        {
            try
            {
                if (await ProbeConnection(transport.Client, token)) return true;
            }
            catch (Exception httpsError) when (!token.IsCancellationRequested && ProbeError(httpsError)) { }
            throw new IOException(I18n.Diagnostic("The app VPN replacement could not confirm NNTP over TLS or HTTPS.", "b14fe5ff07f4"), error);
        }
    }

    private static async Task<bool> ProbeConnection(HttpClient http, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, ConnectivityCheck);
        request.Options.Set(Transport.NoRedirect, true);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        return response.StatusCode == HttpStatusCode.NoContent;
    }
}
