namespace MultiTunnelDL.Core;

public sealed record TunnelCheckPlan(int ReplyMinutes = 0, int SpeedMinutes = 0, int TorrentMinutes = 0,
    int TorMinutes = 0, int TorMinimumMbps = 8);
public sealed record TunnelExitCheck(string Ip, string ProfileId, string Result);

public sealed partial class Engine
{
    private Task? tunnelChecksRunning;
    private readonly Dictionary<string, DateTimeOffset> nextTunnelCheck = new(StringComparer.Ordinal);
    private int tunnelCheckIndex;

    public TunnelCheckPlan TunnelChecks() { lock (gate) return state.TunnelChecks; }

    public void SetTunnelChecks(TunnelCheckPlan plan)
    {
        if (new[] { plan.ReplyMinutes, plan.SpeedMinutes, plan.TorrentMinutes, plan.TorMinutes }
            .Any(interval => interval != 0 && interval is < 5 or > 1440) || plan.TorMinimumMbps is < 1 or > 1000)
            throw new FormatException(I18n.Diagnostic("Select intervals between 5 and 1440 minutes. 0 turns off the test.", "71f98b39a623"));
        lock (gate)
        {
            var previous = state.TunnelChecks;
            state.TunnelChecks = plan;
            try { Storage.Save(state); }
            catch { state.TunnelChecks = previous; throw; }
            nextTunnelCheck.Clear();
        }
    }

    public TunnelExitCheck[] TunnelExitChecks()
    { lock (gate) return state.TunnelExitChecks.Values.ToArray(); }

    private void CheckTunnelsInBackground()
    {
        if (running.Count > 0 || torrentSeeds.Count > 0 || tunnelChecksRunning?.IsCompleted == false ||
            !TunnelUnderlayReady()) return;
        var plan = state.TunnelChecks;
        var now = DateTimeOffset.UtcNow;
        if (plan.ReplyMinutes == 0 && plan.SpeedMinutes == 0 && plan.TorrentMinutes == 0 && plan.TorMinutes == 0) return;
        var candidates = DownloadCandidates().OfType<Profile>().Where(profile => profile.Enabled && profile.Type != "tor").ToArray();
        if (candidates.Length == 0) return;
        var profile = candidates[tunnelCheckIndex % candidates.Length];
        string? ip = RecentExit(profile);
        var tor = TorStatus().Settings;
        // Rotate one candidate each minute, even when none of its checks is due.
        if (!Due("rotate", 1)) return;
        Allocate("rotate", 1);
        tunnelCheckIndex = (tunnelCheckIndex + 1) % candidates.Length;
        bool reply = Due("reply/" + profile.Id, plan.ReplyMinutes);
        bool speed = Due("speed/" + profile.Id, plan.SpeedMinutes);
        bool torrent = ip is not null && !state.TunnelExitChecks.ContainsKey("torrent/" + ip) && Due("torrent/" + profile.Id, plan.TorrentMinutes);
        bool torCheck = ip is not null && !state.TunnelExitChecks.ContainsKey("tor/" + ip) && Due("tor/" + profile.Id, plan.TorMinutes) &&
            tor.UpstreamRoute == profile.Id && profile.Health == "Reachable" &&
            profile.MeasuredDownload >= plan.TorMinimumMbps * 125000d &&
            BrowserRoutes().Any(route => route.Id == $"tor-managed-{tor.Port}");
        if (!reply && !speed && !torrent && !torCheck) return;
        if (reply) Allocate("reply/" + profile.Id, plan.ReplyMinutes);
        if (speed) Allocate("speed/" + profile.Id, plan.SpeedMinutes);
        if (torrent) Allocate("torrent/" + profile.Id, plan.TorrentMinutes);
        if (torCheck) Allocate("tor/" + profile.Id, plan.TorMinutes);
        tunnelChecksRunning = Task.Run(async () =>
        {
            try
            {
                if (reply || speed)
                {
                    await ProbeProfiles([profile.Id], speed: speed, activeOnly: true, cancellation: lifetime.Token);
                    await ProbeProfiles([profile.Id], exitAddress: true, activeOnly: true, cancellation: lifetime.Token);
                }
                lock (gate)
                    if (RecentExit(profile) != ip) return;
                if (torrent)
                {
                    var result = (await CheckRouteServices([profile.Id], lifetime.Token)).Single();
                    if (result.Https.Confirmed)
                        Remember("torrent", result.Dht.Confirmed || result.UdpTracker.Confirmed ? "UDP confirmed" :
                            result.TcpTracker.Confirmed ? "Tracker-TCP" : "No tracker confirmation");
                }
                if (torCheck)
                    Remember("tor", await CheckBrowserTor($"tor-managed-{tor.Port}", lifetime.Token) ? "Confirmed" : "No Tor exit");
            }
            catch (Exception error) when (ProbeError(error) || error is UnauthorizedAccessException or InvalidOperationException) { }
        });

        bool Due(string key, int interval) => interval > 0 && nextTunnelCheck.GetValueOrDefault(key) <= now;
        void Allocate(string key, int interval) => nextTunnelCheck[key] = now.AddMinutes(interval);
        void Remember(string kind, string result)
        {
            lock (gate)
            {
                if (ip is null || RecentExit(profile) != ip) return;
                if (state.TunnelExitChecks.Count >= 4096) state.TunnelExitChecks.Remove(state.TunnelExitChecks.Keys.First());
                state.TunnelExitChecks[kind + "/" + ip] = new(ip, profile.Id, result);
                Storage.Save(state);
            }
        }
    }

    public string? CachedTunnelCheck(string id, string? ip, bool tor)
    {
        lock (gate)
        {
            if (ip is null || !state.TunnelExitChecks.TryGetValue((tor ? "tor/" : "torrent/") + ip, out var check) ||
                check.ProfileId != id) return null;
            return check.Result;
        }
    }
}
