using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record LauncherLayerSelection(string BaseProfile, string WarpProfile, string PsiphonProfile, bool WarpFirst,
    bool BeforeMain = false, string UdpBridge = "");
public sealed record LauncherLayerOptions(LauncherLayerSelection? Selection, string[] Warp, string[] Psiphon, bool DownloadPool, string[] Bridges);

public sealed partial class Engine
{
    public LauncherLayerOptions LauncherLayers()
    {
        lock (gate) return new(state.Settings.LauncherLayers, state.Profiles.Where(IsWarpLayer).Select(profile => profile.Id).ToArray(),
            state.Profiles.Where(profile => profile.Type == "upstream/psiphon").Select(profile => profile.Id).ToArray(),
            state.Settings.LauncherDownloadPool, state.Profiles.Where(profile => IsLauncherProtocol(profile) &&
                Transport.IsTcpXudpBridge(profile)).Select(profile => profile.Id).ToArray());
    }

    public ProfileView CreateWarpPsiphonRoute(string warp, string psiphon)
    {
        lock (gate)
        {
            if (!state.Profiles.Any(profile => profile.Id == warp && IsWarpLayer(profile)) ||
                !state.Profiles.Any(profile => profile.Id == psiphon && profile.Type == "upstream/psiphon"))
                throw new FormatException(I18n.Diagnostic("Select a WARP profile and a Psiphon profile.", "2eacf66a90c5"));
            var route = AddOrderedChain([warp, psiphon]);
            if (!route.Enabled) ProfileAction(route.Id, "enable");
            return route with { Enabled = true };
        }
    }

    public LauncherVpnView ApplyLauncherLayers(LauncherLayerSelection choice, bool requireHostFilter, bool downloadPool = false)
    {
        lock (gate)
        {
            if (choice.WarpFirst && choice.WarpProfile.Length > 0 && choice.PsiphonProfile.Length > 0)
                choice = choice with { BaseProfile = "", BeforeMain = true, UdpBridge = "" };
            if (choice.WarpProfile.Length == 0 && choice.PsiphonProfile.Length == 0)
                return SetLauncherVpn(choice.BaseProfile, "", requireHostFilter, downloadPool: downloadPool);
            if (unmanagedNetworkCount != 0)
                throw new IOException(I18n.Diagnostic("A previous local or direct connection is still running.", "4dfff6534aca"));
            if (choice.WarpProfile.Length > 0 && !state.Profiles.Any(profile => profile.Id == choice.WarpProfile && IsWarpLayer(profile)))
                throw new FormatException(I18n.Diagnostic("Select an existing Cloudflare-WARP profile.", "8c0713165d35"));
            if (choice.PsiphonProfile.Length > 0 && !state.Profiles.Any(profile => profile.Id == choice.PsiphonProfile && profile.Type == "upstream/psiphon"))
                throw new FormatException(I18n.Diagnostic("Select an existing psiphon profile.", "ccf56b6f9b1b"));
            if (choice == state.Settings.LauncherLayers)
            {
                var configured = state.Profiles.Find(profile => profile.Id == state.Settings.LauncherVpnProfile);
                if (configured is { Enabled: true })
                    return SetLauncherVpn(configured.Id, "", requireHostFilter || choice.BaseProfile == LauncherWindowsVpn, choice, downloadPool);
            }

            var first = choice.WarpFirst ? choice.WarpProfile : choice.PsiphonProfile;
            var last = choice.WarpFirst ? choice.PsiphonProfile : choice.WarpProfile;
            bool windowsUnderlay = choice.BaseProfile == LauncherWindowsVpn;
            string bridge = choice.UdpBridge ?? "";
            if (bridge.Length > 0 && (choice.WarpFirst || first.Length == 0 || last.Length == 0 ||
                !state.Profiles.Any(profile => profile.Id == bridge && IsLauncherProtocol(profile) && Transport.IsTcpXudpBridge(profile))))
                throw new FormatException(I18n.Diagnostic("Select the XUDP bridge for Psiphon only before WireGuard-WARP.", "0730addd05fa"));
            if (!windowsUnderlay && choice.BaseProfile.Length > 0 && !state.Profiles.Any(profile => profile.Id == choice.BaseProfile &&
                IsLauncherProtocol(profile) && Transport.ChainStage(profile)))
                throw new FormatException(I18n.Diagnostic("Choose a supported main VPN or the protected Windows VPN adapter.", "f161cba44ca2"));
            string id;
            if (windowsUnderlay || choice.BeforeMain || choice.BaseProfile.Length == 0)
            {
                var hops = new[] { first, bridge, last, windowsUnderlay ? "" : choice.BaseProfile }
                    .Where(value => value.Length > 0).ToArray();
                id = hops.Length == 1 ? hops[0] : AddOrderedChain(hops).Id;
                requireHostFilter |= windowsUnderlay;
            }
            else
            {
                if (bridge.Length > 0) throw new FormatException(I18n.Diagnostic("For a separate XUDP bridge, select “Additional Levels before the main VPN.”", "ecc031f63ca6"));
                id = AddChain(choice.BaseProfile, first, last).Id;
            }
            var selected = state.Profiles.Find(profile => profile.Id == id)!;
            var problem = Reason(selected);
            if (problem is not null) throw new IOException(problem);
            selected.Enabled = true;
            return SetLauncherVpn(id, "", requireHostFilter, choice, downloadPool);
        }
    }

    private bool IsLauncherDownloadRoute(Profile? profile) =>
        profile?.Id == I2pRoute ? state.I2p.Enabled : profile?.Id == I2pTorrentRoute ? state.I2p.TorrentEnabled : profile is not null && (profile.Enabled || profile.TorrentOnly) && AllowsProtocol(profile) &&
        profile.Id != LauncherWindowsVpn && profile.Id != state.Settings.LauncherVpnProfile;

    private bool IsDownloadRouteFor(DownloadItem job, Profile profile) =>
        IsLauncherDownloadRoute(profile) || profile.Enabled && AllowsProtocol(profile) && UsesLauncherForNews(job, profile);

    private IEnumerable<Profile?> DownloadCandidates(bool includeI2p = false, bool includeNewsLauncher = false) =>
        RouteProfiles().Where(profile => IsLauncherDownloadRoute(profile) || includeNewsLauncher &&
            state.NewsServer?.RouteId == profile.Id && IsApplicationProfile(profile)).Cast<Profile?>()
        .Concat(RankedProfiles().Where(profile => !profile.Enabled && profile.TorrentOnly &&
            IsLauncherDownloadRoute(profile) && Reason(profile) is null))
        .Concat(NativeDownloadAllowed() ? [nativeWindowsRoute] : [])
        .Concat(includeI2p ? I2pDownloadRoutes() : [])
        .Concat(state.Settings.UnsafeRouting && state.Settings.DirectServices.Length > 0 ? [null] : []);

    private IEnumerable<Profile?> PreferIndependentDownloadExits(IEnumerable<Profile?> candidates, DownloadItem? retry = null)
    {
        var active = running.Values.Select(transfer => transfer.LogProfileId ?? transfer.ProfileId)
            .Distinct().ToHashSet(StringComparer.Ordinal);
        var activeWarp = state.Profiles.Where(profile => active.Contains(profile.Id) && IsWarpExit(profile))
            .Select(profile => profile.Id).ToHashSet(StringComparer.Ordinal);
        if (retry is not null && state.Profiles.Any(profile => retry.TriedRoutes.Contains(profile.Id) && IsWarpExit(profile)))
            return candidates.Where(profile => profile is null || !IsWarpExit(profile));
        var ordered = candidates.ToArray();
        var positions = ordered.Select((profile, index) => (Id: profile?.Id ?? DirectRoute, index))
            .GroupBy(item => item.Id).ToDictionary(group => group.Key, group => group.First().index);
        return RankDownloadExits(ordered, activeWarp).OrderBy(profile => positions[profile?.Id ?? DirectRoute]);
    }

    internal static IEnumerable<Profile?> RankDownloadExits(IEnumerable<Profile?> candidates, IReadOnlySet<string> activeWarp)
    {
        Profile? warp = null;
        foreach (var candidate in candidates)
        {
            if (candidate is null || !IsWarpExit(candidate))
            {
                yield return candidate;
                continue;
            }
            // Reuse the WARP exit already in service. Otherwise prefer a single-hop WARP profile.
            if (activeWarp.Count > 0 && !activeWarp.Contains(candidate.Id)) continue;
            if (warp is null || warp.Type == Transport.ChainProfileType && candidate.Type != Transport.ChainProfileType)
                warp = candidate;
        }
        if (warp is not null) yield return warp;
    }

    private static bool IsWarpExit(Profile profile)
    {
        if (profile.Type != Transport.ChainProfileType) return IsWarpLayer(profile);
        try { return IsWarpLayer(Transport.ReadChain(profile)[^1]); }
        catch (Exception error) when (error is JsonException or FormatException) { return false; }
    }

    private bool ShouldVerifyDownloadExit(DownloadItem job)
    {
        lock (gate) return !allowLocalTestProxy && job.AccountName is null && SeparateExitNeeded(job);
    }

    private async Task<bool> ConfirmDownloadExit(DownloadItem job, Transfer transfer, Profile profile, Transport transport,
        CancellationToken token)
    {
        string? ip = null;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        try { ip = await ReadIntakeExit(transport, deadline.Token); }
        catch (Exception error) when (error is IOException or HttpRequestException ||
            error is OperationCanceledException && !token.IsCancellationRequested) { }
        token.ThrowIfCancellationRequested();
        lock (gate)
        {
            transfer.ExitAddress = NormalizeUsageExit(ip);
            profile.ExitAddress = transfer.ExitAddress;
            profile.ExitCheckedAt = DateTimeOffset.UtcNow;
            transfer.ExitObservation = transfer.ExitAddress is { } address ? new(address, profile.ExitCheckedAt.Value) : null;
            int used = running.Values.Count(peer => !ReferenceEquals(peer, transfer) && UsageHost(peer.Host) == UsageHost(transfer.Host) &&
                (peer.ProfileId == transfer.ProfileId || peer.ExitAddress is null || peer.ExitAddress == transfer.ExitAddress));
            if (transfer.ExitAddress is not null && used < transfer.RouteLimit) return true;
            job.NotBefore = DateTimeOffset.UtcNow.AddSeconds(15);
            RecordDecision(job, transfer.ExitAddress is null ? "exit-unconfirmed" : "host-route-limit",
                transfer.ExitAddress is null ? "The initial IP has not yet been confirmed." :
                "For this output IP, the hoster limit is occupied.", profile.Id);
            return false;
        }
    }

    internal static bool TorrentLayersAllowed(Settings settings, Profile profile)
    {
        bool StageAllowed(Profile stage) => (settings.TorrentAllowWarp || !IsWarpLayer(stage)) &&
            (settings.TorrentAllowPsiphon || stage.Type != "upstream/psiphon");
        if (profile.Type != Transport.ChainProfileType) return StageAllowed(profile);
        try { return Transport.ReadChain(profile).All(StageAllowed); }
        catch (Exception error) when (error is FormatException or JsonException) { return false; }
    }

    private static bool IsWarpLayer(Profile profile)
    {
        if (profile.Type != "sing-box/wireguard") return false;
        try
        {
            using var config = JsonDocument.Parse(profile.Data);
            return config.RootElement.TryGetProperty("peers", out var peers) && peers.EnumerateArray().Any(peer =>
                peer.TryGetProperty("address", out var address) &&
                (address.GetString() == "engage.cloudflareclient.com" ||
                    profile.Name.StartsWith("Cloudflare WARP", StringComparison.OrdinalIgnoreCase)));
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException) { return false; }
    }
}
