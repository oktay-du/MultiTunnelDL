using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    private readonly BandwidthScheduler inbound = new("down"), outbound = new("up");
    private static readonly string[] BudgetServices =
        ["torrent", "https", "http", "usenet", "ftp", "ed2k", "gnutella", "opennap", "winmx", "ares", "fasttrack",
         "hls", "dash", "i2p", "other"];
    private BandwidthPolicy? appliedPolicy;
    private int configuredDown = -1, configuredUp = -1;

    private void ConfigureBandwidth(int downBytes, int up)
    {
        var policy = state.Settings.Bandwidth ??= new();
        if (ReferenceEquals(appliedPolicy, policy) && configuredDown == downBytes && configuredUp == up) return;
        ValidateBudget(policy);
        inbound.ConfigureBytes(downBytes, policy);
        outbound.Configure(up, policy);
        downloadPacer.Schedule(inbound);
        scheduledUploadPacer.Schedule(outbound);
        (appliedPolicy, configuredDown, configuredUp) = (policy, downBytes, up);
    }

    private static void ValidateBudget(BandwidthPolicy policy)
    {
        ValidateDownloadLimit(policy.UploadKiB);
        var rules = policy.Rules ?? [];
        if (rules.Length > 1024) throw new FormatException(I18n.Diagnostic("Not more than 1024 bandwidth rules.", "7e7687c58d06"));
        var unique = new HashSet<(string, string, string)>();
        foreach (var rule in rules)
        {
            if (rule == null || rule.Direction is not ("down" or "up") ||
                rule.Scope is not ("service" or "job" or "route" or "exit") || string.IsNullOrWhiteSpace(rule.Key) ||
                rule.Key.Length > 160 || rule.Key.Any(char.IsControl) || rule.Weight is < 1 or > 100 ||
                rule.Scope != "service" && rule.Weight != 1 ||
                rule.Scope == "service" && rule.Key != "*" && !BudgetServices.Contains(rule.Key) ||
                !unique.Add((rule.Direction, rule.Scope, rule.Key)))
                throw new FormatException(I18n.Diagnostic("Invalid or double bandwidth rule.", "c80a0b1244d4"));
            ValidateDownloadLimit(rule.LimitKiB);
        }
    }

    private static string BudgetGroup(string? address)
    {
        string? normalized = NormalizeUsageExit(address);
        return normalized == null ? "unknown" : "exit-" +
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)))[..24].ToLowerInvariant();
    }

    // Never trigger adapter enumeration, a probe or a name lookup to apply a traffic rule.
    private string CachedGroup(string route)
    {
        var address = route is DirectRoute or LauncherWindowsVpn
            ? measuredWindowsExit is { } m && m.At > DateTimeOffset.UtcNow.AddMinutes(-30) ? m.Exit : null
            : RecentExit(state.Profiles.Find(p => p.Id == route));
        return BudgetGroup(address);
    }

    public BandwidthTarget[] BandwidthTargets(bool labels = false)
    {
        lock (gate)
        {
            var rows = new List<BandwidthTarget>();
            var seen = new HashSet<(string, string)>();
            void Add(string scope, string key, string label)
            {
                if (seen.Add((scope, key))) rows.Add(new(scope, key, labels ? label : key));
            }
            Add("route", DirectRoute, "Directly");
            Add("route", I2pTorrentRoute, "I2P / SAM");
            Add("route", "local", "Local server");
            Add("route", LauncherWindowsVpn, "Windows-VPN");
            Add("exit", "unknown", "Unknown exits together");
            foreach (var profile in state.Profiles)
            {
                Add("route", profile.Id, profile.Name);
                if (NormalizeUsageExit(RecentExit(profile)) is {} address) Add("exit", BudgetGroup(address), address);
            }
            if (measuredWindowsExit is {} measured && measured.At > DateTimeOffset.UtcNow.AddMinutes(-30))
                Add("exit", BudgetGroup(measured.Exit), measured.Exit);
            foreach (var job in state.Jobs) Add("job", job.Id, labels ? TaskName(job) : job.Id);
            return rows.ToArray();
        }
    }

    public BandwidthView Bandwidth()
    {
        lock (gate)
        {
            var saved = state.Settings.Bandwidth;
            var revision = SearchSourceRevision(new { state.Settings.DownloadLimitKiB, saved });
            return new(revision, state.Settings.DownloadLimitKiB, saved.UploadKiB, Math.Max(0, activeDownloadLimitKiB),
                Math.Max(0, activeUploadLimitKiB), saved.Smart, [.. BudgetServices], [.. saved.Rules ?? []],
                [.. inbound.Active(), .. outbound.Active()]) { EffectiveDownloadBytesPerSecond = effectiveDownloadBytes };
        }
    }

    public BandwidthView ChangeBandwidth(BandwidthChange change)
    {
        lock (gate)
        {
            if (change == null || change.Revision != Bandwidth().Revision)
                throw new IOException(I18n.Diagnostic("Bandwidth settings have been changed. Update view.", "9b1e24fa8fb2"));
            var settings = state.Settings;
            var old = settings.Bandwidth;
            int oldLimit = settings.DownloadLimitKiB;
            var policy = old;
            int download = oldLimit;
            ValidateDownloadLimit(change.LimitKiB);
            if (change.Direction is not ("down" or "up")) throw new FormatException(I18n.Diagnostic("Specify direction down or up.", "39357adb6cdc"));
            if (change.Scope == "global" && change.Key == "*" && change.Weight == 1)
            {
                int value = change.Remove ? 0 : change.LimitKiB;
                if (change.Direction == "up") policy = policy with { UploadKiB = value };
                else download = value;
            }
            else if (change is { Direction: "down", Scope: "smart", Key: "*", Weight: 1, LimitKiB: 0 or 1 })
                policy = policy with { Smart = !change.Remove && change.LimitKiB == 1 };
            else
            {
                var rules = (old.Rules ?? []).ToList();
                int removed = rules.RemoveAll(r => r.Direction == change.Direction && r.Scope == change.Scope && r.Key == change.Key);
                if (change.Remove && removed == 0) throw new FormatException(I18n.Diagnostic("Rule is missing.", "8b3c0d67d244"));
                if (!change.Remove)
                {
                    if (change.Scope != "service" && change.Key != "*" &&
                        !BandwidthTargets().Any(row => row.Scope == change.Scope && row.Key == change.Key))
                        throw new FormatException(I18n.Diagnostic("Unknown bandwidth target.", "62a330fec9bc"));
                    rules.Add(new(change.Direction, change.Scope, change.Key, change.LimitKiB, change.Weight));
                }
                policy = policy with { Rules = rules.ToArray() };
            }
            ValidateBudget(policy);
            settings.DownloadLimitKiB = download;
            settings.Bandwidth = policy;
            try { Storage.Save(state); }
            catch { settings.DownloadLimitKiB = oldLimit; settings.Bandwidth = old; throw; }
            ApplyScheduledDownloadLimit(DateTimeOffset.Now);
            return Bandwidth();
        }
    }

    private DownloadPacer BindJobBudget(DownloadPacer parent, DownloadItem job, Transfer transfer)
    {
        string service = job.Kind switch
        {
            I2pTorrentKind => "i2p", "nzb" => "usenet",
            "http" when job.Url.StartsWith("https:", StringComparison.OrdinalIgnoreCase) => "https",
            _ => BudgetServices.Contains(job.Kind) ? job.Kind : "other"
        };
        return parent.Bind(source =>
        {
            lock (gate)
            {
                string route = source.Route ?? (source.Secondary ? transfer.SecondaryProfileId : null) ?? transfer.ProfileId;
                string? address = route == transfer.ProfileId ? transfer.ExitAddress :
                    route == transfer.SecondaryProfileId ? transfer.SecondaryTransport?.Exit?.Address : null;
                return new(source.Service ?? service, route, address == null ? CachedGroup(route) : BudgetGroup(address),
                    job.Id, job.Priority, source.Availability);
            }
        });
    }

    private DownloadPacer ServiceBudget(DownloadPacer parent, string service, string route, string jobId,
        DownloadItem? job = null, string? exit = null) =>
        new DownloadPacer(parent).Bind(detail =>
        {
            lock (gate)
                return new(service, route, exit == null ? CachedGroup(route) : BudgetGroup(exit), jobId,
                    job?.Priority ?? 0, detail.Availability);
        });
}
