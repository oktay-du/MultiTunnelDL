using System.Net;

namespace MultiTunnelDL.Core;

public sealed record RecoveryResult(string Profile, string ProfileId, string Exit, int Tried, string Adapter, int Working = 1,
    bool ByeDpi = false);

public sealed partial class Engine
{
    private readonly SemaphoreSlim recoverLauncher = new(1);
    private sealed class RecoveryInterrupted() : InvalidOperationException(I18n.Diagnostic("The app VPN selection was changed during the exam.", "decde3cd9bf1"));
    private (string Profile, string Adapter, bool ByeDpi)? recoveredRoute;

    public HostVpnAdapter[] RecoveryAdapters() => HostVpn.AvailableAdapters().Where(RecoveryAdapter).ToArray();

    internal static bool RecoveryAdapter(HostVpnAdapter adapter) => adapter.Physical && adapter.Up && adapter.VpnHint is null &&
        !new[] { "virtual", "vmware", "hyper-v", "wintun", "tap-windows" }
            .Any(name => adapter.Description.Contains(name, StringComparison.OrdinalIgnoreCase));

    private string? RecoveredAdapter() => recoveredRoute is { } recovery &&
        recovery.Profile == state.Settings.LauncherVpnProfile ? recovery.Adapter : null;

    private bool AppServiceUnderlayReady() => RecoveredAdapter() is not null || TunnelUnderlayReady() || AppVpnFallbackReady;

    internal static HostVpnAdapter? SelectAppBootstrapAdapter(HostVpnView? host)
    {
        if (host is null || AppTunnelHostReady(host)) return null;
        var activeVpn = HostVpn.SelectAdapter(host, "auto", "", host.ExcludedAdapters, false);
        if (activeVpn is not null) return activeVpn;
        return new[] { host.DefaultIpv4, host.Ipv6DisabledOutsideLoopback ? null : host.DefaultIpv6 }
            .Select(name => host.Adapters.FirstOrDefault(adapter => adapter.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && RecoveryAdapter(adapter) &&
                !host.ExcludedAdapters.Contains(adapter.Id, StringComparer.OrdinalIgnoreCase)))
            .FirstOrDefault(adapter => adapter is not null);
    }

    private bool AppVpnFallbackReady => state.Settings.AppVpnFallback && launcherReady && LauncherEnabled &&
        transports.TryGetValue($"launcher:{launcherGeneration}|{state.Settings.LauncherVpnProfile}", out var lease) &&
        lease.Transport.IsCompletedSuccessfully && lease.Transport.Result is { AppBootstrapAdapter: not null, LauncherTransportAvailable: true };

    private bool IsAppVpnRelayRoute(Profile profile) => !IsApplicationProfile(profile) &&
        profile.Id is not (LauncherWindowsVpn or NativeWindowsRoute or I2pRoute or I2pTorrentRoute) && AppVpnFallbackReady &&
        state.Profiles.Find(item => item.Id == state.Settings.LauncherVpnProfile) is { } launcher &&
        Transport.CanRelayThroughAppVpn(profile, launcher) && !TunnelUnderlayReady();

    private bool TunnelRouteReady(Profile profile) => TunnelUnderlayReady() ||
        (IsApplicationProfile(profile) ? AppVpnFallbackReady || RecoveredAdapter() is not null : IsAppVpnRelayRoute(profile));

    public async Task<RecoveryResult> RecoverLauncher(string adapterId, IProgress<string>? progress, CancellationToken token,
        bool adopt = true, bool allowByeDpi = false)
    {
        if (!await recoverLauncher.WaitAsync(0, token)) throw new IOException(I18n.Diagnostic("The connection fixer is already running.", "ed4cfca97f49"));
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
        try
        {
            var adapter = RecoveryAdapters().FirstOrDefault(item => item.Id == adapterId) ??
                throw new IOException(I18n.Diagnostic("Select a connected WLAN or Ethernet adapter.", "10eff5835c98"));
            Profile[] profiles;
            string profileBefore;
            string core;
            string wireGuardCore;
            Dictionary<string, string> endpoints;
            lock (gate)
            {
                if (adopt && launcherReady) throw new IOException(I18n.Diagnostic("The app VPN is already online.", "72d95de50833"));
                profileBefore = state.Settings.LauncherVpnProfile;
                core = state.Settings.XrayPath;
                wireGuardCore = state.Settings.CorePath;
                endpoints = new(state.Settings.EndpointAddresses, StringComparer.OrdinalIgnoreCase);
                profiles = RankedProfiles().Where(profile => profile.Enabled && RegionAllows(profile) &&
                    Transport.CanRecover(profile) && IsLauncherProtocol(profile)).Take(adopt ? int.MaxValue : 32).ToArray();
            }
            if (profiles.Length == 0) throw new IOException(I18n.Diagnostic("There are no suitable active Xray or WireGuard profiles available.", "2f0b060c2d57"));
            int tried = 0;
            int working = 0;
            string? byeDpiUnavailable = null;
            RecoveryResult? preferred = null;
            double preferredQuality = double.NegativeInfinity;
            foreach (var profile in profiles)
            {
                operation.Token.ThrowIfCancellationRequested();
                progress?.Report($"{++tried}/{profiles.Length} · {profile.Name}");
                var candidateCore = profile.Type == "sing-box/wireguard" ? wireGuardCore : core;
                var candidate = await TryRecoveryProfile(profile, candidateCore, adapter.Id, endpoints, byeDpi: false, operation.Token);
                bool byeDpi = false;
                if (candidate is null && allowByeDpi && byeDpiUnavailable is null && Transport.CanRecoverWithByeDpi(profile))
                {
                    operation.Token.ThrowIfCancellationRequested();
                    try
                    {
                        await Transport.VerifyByeDpiBinary(Transport.ByeDpiBinary, operation.Token);
                        progress?.Report($"{tried}/{profiles.Length} · {profile.Name} · Second attempt with ByeDPI");
                        byeDpi = true;
                        candidate = await TryRecoveryProfile(profile, candidateCore, adapter.Id, endpoints, byeDpi, operation.Token);
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    {
                        byeDpiUnavailable = error.Message;
                        progress?.Report("ByeDPI is not available. The connection fixer checks the other profiles.");
                    }
                }
                if (candidate is not { } confirmed) continue;
                Transport? opened = confirmed.Transport;
                var result = new RecoveryResult(profile.Name, profile.Id, confirmed.Exit, tried, adapter.Name, ByeDpi: byeDpi);
                try
                {
                    lock (gate)
                    {
                        operation.Token.ThrowIfCancellationRequested();
                        if (state.Settings.LauncherVpnProfile != profileBefore || !state.Profiles.Contains(profile) || !profile.Enabled)
                            throw new RecoveryInterrupted();
                        profile.ExitAddress = confirmed.Exit;
                        profile.ExitCheckedAt = DateTimeOffset.UtcNow;
                        profile.Health = "Reachable";
                        profile.Latency = confirmed.Latency;
                        if (!adopt)
                        {
                            var quality = RouteQuality(profile);
                            if (quality > preferredQuality)
                            {
                                preferred = result;
                                preferredQuality = quality;
                            }
                            working++;
                            Storage.Save(state);
                            continue;
                        }
                        SetLauncherVpn(profile.Id, "", requireHostFilter: true);
                        recoveredRoute = (profile.Id, adapter.Id, byeDpi);
                        ResetLauncher();
                        var lease = new Lease(Task.FromResult(opened)) { Users = 0, Idle = DateTime.UtcNow };
                        transports.Add(TransportKey(profile, CoreFor(profile)), lease);
                        opened = null;
                        launcherCheckedAt = DateTimeOffset.UtcNow;
                        launcherNextCheck = DateTimeOffset.UtcNow.AddSeconds(20);
                        launcherStatus = byeDpi ? "App tunnels via connection fixer · ByeDPI" : "App tunnels via connection fixers";
                        launcherReady = true;
                        return result;
                    }
                }
                finally { opened?.Dispose(); }
            }
            return preferred is not null ? preferred with { Tried = tried, Working = working } :
                throw new IOException($"{I18n.Diagnostic("None of the", "40d637faa000")} {tried} {I18n.Diagnostic("Profile has confirmed an app tunnel.", "be441c53a3c1")}" +
                    (byeDpiUnavailable is null ? "" : $" ByeDPI was not available. {byeDpiUnavailable}"));
        }
        finally { recoverLauncher.Release(); }
    }

    private async Task<(Transport Transport, string Exit, int Latency)?> TryRecoveryProfile(Profile profile, string core,
        string adapter, Dictionary<string, string> endpoints, bool byeDpi, CancellationToken token)
    {
        Transport? opened = null;
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(token);
        attempt.CancelAfter(TimeSpan.FromSeconds(11));
        try
        {
            opened = await Transport.OpenRecoveryWorker(profile, core, adapter, endpoints, attempt.Token, byeDpi);
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            if (!await ProbeConnection(opened.Client, attempt.Token)) return null;
            var latency = (int)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            if (!IPAddress.TryParse(await ReadIntakeExit(opened, attempt.Token), out var address) || !IsPublicTrackerAddress(address)) return null;
            var result = (opened, address.ToString(), latency);
            opened = null;
            return result;
        }
        catch (Exception error) when (!token.IsCancellationRequested &&
            (ProbeError(error) || error is System.ComponentModel.Win32Exception)) { return null; }
        finally { opened?.Dispose(); }
    }
}
