using System.Net;

namespace MultiTunnelDL.Core;

public sealed record RouteCompletion(string ProfileId, string? Exit, string Host, DateTimeOffset CompletedAt, string? Link);
public sealed record RouteUsage(string? Exit, int Active, int? Completed24Hours);
public sealed record RouteUsageHost(string Host, int Active, int? Completed24Hours);
public sealed record ActiveRouteDownload(string ProfileId, string ProfileName, string Host, string JobId, string Name, string? Link);
public sealed record RouteUsageExit(string? Exit, RouteUsageHost[] Hosts, ActiveRouteDownload[] Active, RouteCompletion[] Links);
public sealed record RouteLogView(string ProfileId, string Name, string Setting, string EffectiveMode, RouteUsageExit[] Exits);

public sealed partial class Engine
{
    private ILookup<(string Route, string Host), RouteCompletion>? completionIndex;
    private DateTimeOffset nextLogPrune;
    private (string Adapter, string Exit, DateTimeOffset At)? measuredWindowsExit;

    private static string UsageProfile(string profileId) => profileId;

    private string? UsageExit(Profile? profile)
    {
        if (profile is not null && profile.Id != LauncherWindowsVpn) return NormalizeUsageExit(RecentExit(profile));
        return measuredWindowsExit is { } measured && measured.At > DateTimeOffset.UtcNow.AddMinutes(-30) &&
            measured.Adapter == WindowsDownloadAdapter() ? measured.Exit : null;
    }

    private static string? NormalizeUsageExit(string? exit) => IPAddress.TryParse(exit, out var ip)
        ? (ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip).ToString() : null;

    private static string UsageKey(string id, string? exit) => exit is null ? "profile:" + id : "ip:" + exit;
    private static string UsageHost(string host) => host.TrimEnd('.').ToLowerInvariant();
    private string UsageHostFor(DownloadItem job) => DispatchLimit(job, null).Host;
    private string UsageMode(string id) => state.Settings.RouteLogging == "off" ? "off" :
        state.RouteLogOverrides.GetValueOrDefault(id, state.Settings.RouteLogging);

    private int? CompletedUsage(string id, string? exit, string host)
    {
        if (UsageMode(id) == "off") return null;
        completionIndex ??= state.RouteCompletions.ToLookup(entry => (UsageKey(entry.ProfileId, entry.Exit), entry.Host));
        var cutoff = DateTimeOffset.UtcNow.AddHours(-24);
        return completionIndex[(UsageKey(id, exit), UsageHost(host))].Count(entry => entry.CompletedAt > cutoff);
    }

    private RouteUsage DescribeUsage(string id, string? exit, string host)
    {
        var key = UsageKey(id, exit);
        var active = running.Values.Count(transfer => UsageHost(transfer.Host) == UsageHost(host) &&
            UsageKey(transfer.LogProfileId ?? transfer.ProfileId, transfer.ExitAddress) == key);
        return new(exit, active, CompletedUsage(id, exit, host));
    }

    private IEnumerable<Profile?> PreferLessUsed(Profile?[] routes, IEnumerable<Profile?> ordered, string host)
    {
        if (routes.Length < 2) return ordered;
        return ordered.OrderBy(profile => profile is null ? int.MaxValue : UsedOnRoute(host, profile))
            .ThenBy(profile => profile is not null && UsageExit(profile) is { } exit ?
                CompletedUsage(profile.Id, exit, host) ?? int.MaxValue : int.MaxValue);
    }

    private Dictionary<string, RouteUsage> DownloadUsage()
    {
        var profiles = state.Profiles.ToDictionary(profile => profile.Id);
        var usage = new Dictionary<string, RouteUsage>();
        foreach (var job in state.Jobs)
        {
            if (running.TryGetValue(job.Id, out var transfer))
            {
                usage[job.Id] = DescribeUsage(transfer.LogProfileId ?? transfer.ProfileId, transfer.ExitAddress, transfer.Host);
                continue;
            }
            var route = job.Status == "Waiting" ? job.RequiredRoute : job.LastRouteId ?? job.RequiredRoute;
            if (route is not null && (route == DirectRoute || profiles.TryGetValue(route, out _)))
                usage[job.Id] = DescribeUsage(UsageProfile(route), UsageExit(profiles.GetValueOrDefault(route)), UsageHostFor(job));
        }
        return usage;
    }

    private static string? OriginalLink(DownloadItem job) =>
        Uri.TryCreate(job.Url, UriKind.Absolute, out var link) &&
        link.Scheme is "http" or "https" or "ftp" or "magnet" ? job.Url : null;

    private void LogCompletion(DownloadItem job, Transfer transfer)
    {
        string route = transfer.LogProfileId ?? transfer.ProfileId;
        string mode = UsageMode(route);
        if (mode == "off") return;
        state.RouteCompletions.Add(new(route, transfer.ExitAddress, UsageHost(transfer.Host), DateTimeOffset.UtcNow,
            mode == "links" ? OriginalLink(job) : null));
        completionIndex = null;
    }

    private void MaintainRouteLog()
    {
        var now = DateTimeOffset.UtcNow;
        if (now < nextLogPrune) return;
        nextLogPrune = now.AddMinutes(5);
        if (PruneRouteLog(now)) Storage.Save(state);
    }

    private bool PruneRouteLog(DateTimeOffset now)
    {
        bool changed = state.RouteCompletions.RemoveAll(entry =>
            entry.CompletedAt <= now.AddHours(-24) || UsageMode(entry.ProfileId) == "off") > 0;
        for (var i = 0; i < state.RouteCompletions.Count; i++)
        {
            var entry = state.RouteCompletions[i];
            if (entry.Link is null || UsageMode(entry.ProfileId) == "links") continue;
            state.RouteCompletions[i] = entry with { Link = null };
            changed = true;
        }
        if (changed) completionIndex = null;
        return changed;
    }

    private Profile? UsageRoute(string id) => id == DirectRoute ? null :
        id == LauncherWindowsVpn ? windowsLauncher : state.Profiles.Find(item => item.Id == id) ??
            throw new FormatException(I18n.Diagnostic("Unknown connection profile.", "db9e04f158d2"));

    public void SetRouteLogging(string id, string mode)
    {
        if (mode is not ("default" or "off" or "counts" or "links")) throw new FormatException(I18n.Diagnostic("Unknown protocol mode.", "e9e8922dcd5c"));
        lock (gate)
        {
            id = UsageProfile(id);
            UsageRoute(id);
            if (mode == "default") state.RouteLogOverrides.Remove(id);
            else state.RouteLogOverrides[id] = mode;
            PruneRouteLog(DateTimeOffset.UtcNow);
            Storage.Save(state);
        }
    }

    public RouteLogView RouteLog(string id)
    {
        lock (gate)
        {
            id = UsageProfile(id);
            var selected = UsageRoute(id);
            string? current = id == DirectRoute || id == LauncherWindowsVpn ? UsageExit(null) : NormalizeUsageExit(RecentExit(selected));
            string mode = UsageMode(id);
            var cutoff = DateTimeOffset.UtcNow.AddHours(-24);
            var completed = mode == "off" ? [] : state.RouteCompletions.Where(entry => entry.CompletedAt > cutoff).ToArray();
            var addresses = completed.Where(entry => entry.ProfileId == id).Select(entry => entry.Exit)
                .Concat(running.Values.Where(transfer => transfer.LogProfileId == id).Select(transfer => transfer.ExitAddress))
                .Prepend(current).Distinct().ToArray();
            var jobs = state.Jobs.ToDictionary(job => job.Id);
            var exits = addresses.Select(exit =>
            {
                var key = UsageKey(id, exit);
                var recent = completed.Where(entry => UsageKey(entry.ProfileId, entry.Exit) == key).ToArray();
                var active = running.Where(pair => UsageKey(pair.Value.LogProfileId ?? pair.Value.ProfileId, pair.Value.ExitAddress) == key)
                    .Select(pair =>
                    {
                        var owner = pair.Value.LogProfileId ?? pair.Value.ProfileId;
                        var job = jobs[pair.Key];
                        var profileName = state.Profiles.Find(profile => profile.Id == owner)?.Name ??
                            (owner == LauncherWindowsVpn ? windowsLauncher.Name : DirectName);
                        return new ActiveRouteDownload(owner, profileName, UsageHost(pair.Value.Host), job.Id, TaskName(job),
                            mode == "links" && UsageMode(owner) == "links" ? OriginalLink(job) : null);
                    }).ToArray();
                var hosts = recent.Select(entry => entry.Host).Concat(active.Select(entry => entry.Host)).Distinct()
                    .Order(StringComparer.Ordinal).Select(host => new RouteUsageHost(host, active.Count(item => item.Host == host),
                        mode == "off" ? null : recent.Count(item => item.Host == host))).ToArray();
                return new RouteUsageExit(exit, hosts, active,
                    mode == "links" ? recent.Where(entry => entry.Link is not null).OrderByDescending(entry => entry.CompletedAt).ToArray() : []);
            }).ToArray();
            return new(id, selected?.Name ?? DirectName, state.RouteLogOverrides.GetValueOrDefault(id, "default"), mode, exits);
        }
    }
}
