using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record ExtensionHookRun(string Hook, int Succeeded, int Failed, DateTimeOffset? LastSucceededAt, DateTimeOffset? LastFailedAt)
{
    public int Blocked { get; init; }
    public int Cancelled { get; init; }
    public DateTimeOffset? LastAttemptAt { get; init; }
    public string? LastOutcome { get; init; }
    public string? LastProblemCode { get; init; }
    public string? LastRouteId { get; init; }
}
public sealed record ExtensionTaskVersion(string Id, string ManifestSha256, string? PackageSha256)
{
    public ExtensionHookRun[] HookRuns { get; init; } = [];
}
public sealed record ExtensionDownloadEvidence(string TaskId, DateTimeOffset CompletedAt, long Bytes, string? ChecksumAlgorithm);
public sealed record ExtensionHookEvidence(string Hook, bool Declared, bool ScriptPresent, int ObservedTasks,
    DateTimeOffset? LastObservedAt, string? LastTaskId)
{
    public int FailedTasks { get; init; }
    public int BlockedTasks { get; init; }
    public int CancelledTasks { get; init; }
    public DateTimeOffset? LastFailureAt { get; init; }
    public int EarlierQueueEntries { get; init; }
}
public sealed record ExtensionHistoricalEvidence(string PluginId, string Title, string Version, DateOnly ObservedOn,
    string Source, string Outcome, string Scope, string? File, long? Bytes, string? Limitation, string? InstalledVersion, string VersionRelation);
public sealed record ExtensionInventoryItem(string Id, string Title, string? CatalogVersion, string? CatalogCommit,
    string? InstalledVersion, string? InstalledCommit, bool Enabled, bool PackageAvailable, string? ManifestSha256,
    string? PackageSha256, int CompletedDownloads, ExtensionDownloadEvidence? LastCompletion)
{
    public string? Repository { get; init; }
    public ExtensionHookEvidence[] Hooks { get; init; } = [];
    public ExtensionHistoricalEvidence[] HistoricalRuns { get; init; } = [];
}

public sealed partial class Engine
{
    private static readonly string[] TrackedExtensionHooks = ["onResolve", "onStart", "onDone", "onError"];

    private sealed record HistoricalExtension(string Id, string Title, string Version, string Outcome, string Scope,
        string? File, long? Bytes, string? Limitation);
    private sealed record HistoricalBatch(DateOnly ObservedOn, string Source, HistoricalExtension[] Entries);
    private static readonly Lazy<HistoricalBatch> historicalExtensions = new(() =>
    {
        using var stream = typeof(Engine).Assembly.GetManifestResourceStream("GopeedHistoricalRuns.json")
            ?? throw new IOException(I18n.Diagnostic("The historical proofs of extension were not supplied.", "c2c6163bf0bb"));
        return JsonSerializer.Deserialize<HistoricalBatch>(stream, Storage.Json)
            ?? throw new FormatException(I18n.Diagnostic("The historical proofs of extension are invalid.", "6c46f67f920c"));
    });

    public static ExtensionHistoricalEvidence[] GetSavedExtensionHistory() =>
        DescribeExtensionHistory(Storage.Read().GopeedManifests);

    public ExtensionHistoricalEvidence[] ExtensionHistory()
    {
        lock (gate) return DescribeExtensionHistory(state.GopeedManifests);
    }

    private static ExtensionHistoricalEvidence[] DescribeExtensionHistory(IEnumerable<GopeedManifest> manifests)
    {
        var installed = manifests.ToDictionary(item => item.Id, StringComparer.OrdinalIgnoreCase);
        var history = historicalExtensions.Value;
        return history.Entries.Select(entry =>
        {
            string? installedVersion = installed.GetValueOrDefault(entry.Id)?.Version;
            string relation = installedVersion is null ? "uninstalled" :
                entry.Version == installedVersion ? "manifest-version-only" : "different-version";
            return new ExtensionHistoricalEvidence(entry.Id, entry.Title, entry.Version, history.ObservedOn, history.Source,
                entry.Outcome, entry.Scope, entry.File, entry.Bytes, entry.Limitation, installedVersion, relation);
        }).ToArray();
    }

    public static ExtensionInventoryItem[] GetSavedExtensionInventory()
    {
        var saved = Storage.Read();
        return DescribeExtensionInventory(saved, WithBundledPluginSources(BundledCommunityStore(), false, saved.BundledPluginSources));
    }

    public ExtensionInventoryItem[] ExtensionInventory(IEnumerable<GopeedStoreEntry>? catalog = null)
    {
        lock (gate) return DescribeExtensionInventory(state, catalog ?? LocalPluginCatalog());
    }

    internal static ExtensionInventoryItem[] DescribeExtensionInventory(State saved, IEnumerable<GopeedStoreEntry> catalog)
    {
        var offers = catalog.ToDictionary(entry => entry.Id, StringComparer.OrdinalIgnoreCase);
        var installed = saved.GopeedManifests.ToDictionary(item => item.Id, StringComparer.OrdinalIgnoreCase);
        var history = DescribeExtensionHistory(installed.Values).ToLookup(item => item.PluginId, StringComparer.OrdinalIgnoreCase);
        var jobs = saved.Jobs.Where(job => job.Plugin is { PackageKey: not null })
            .ToLookup(job => job.Plugin!.PluginId, StringComparer.OrdinalIgnoreCase);
        var events = saved.TaskEvents.Where(item => item.Event == "created" || item.Event.StartsWith("extension-on", StringComparison.Ordinal))
            .ToLookup(item => item.Id, StringComparer.Ordinal);
        return offers.Keys.Union(installed.Keys, StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)
            .Select(Status).ToArray();

        ExtensionInventoryItem Status(string id)
        {
            var offer = offers.GetValueOrDefault(id);
            var local = installed.GetValueOrDefault(id);
            var exact = local is null || local.PackageKey is null ? [] : jobs[id]
                .Where(job => job.Plugin is { } binding && binding.ManifestHash == local.Sha256 && binding.PackageKey == local.PackageKey)
                .ToArray();
            var completed = exact.Where(job => job.Status == "Finished" && job.OwnedOutput && job.CompletedAt.HasValue)
                .OrderByDescending(job => job.CompletedAt).ToArray();
            var last = completed.FirstOrDefault();
            return new(id, local?.Title ?? offer!.Title, offer?.Version, offer?.Commit, local?.Version,
                local?.SourceCommit, local?.Enabled == true, File.Exists(PluginPackagePath(local?.PackageKey)), local?.Sha256,
                local?.PackageKey, completed.Length, last is null ? null : new(last.Id, last.CompletedAt!.Value, last.Bytes,
                    last.Checksum is { Matches: true } checksum ? checksum.Algorithm : null))
            {
                Repository = local?.Repository ?? offer?.Repository,
                Hooks = local is null ? [] : ExtensionHooks(local, exact, events),
                HistoricalRuns = history[id].ToArray()
            };
        }
    }

    private static ExtensionHookEvidence[] ExtensionHooks(GopeedManifest manifest, DownloadItem[] jobs,
        ILookup<string, DownloadTaskEvent> events)
    {
        return TrackedExtensionHooks.Select(hook =>
        {
            var scripts = manifest.Scripts.Where(script => script.Event == hook).ToArray();
            int observed = 0, failed = 0, earlier = 0, blocked = 0, cancelled = 0;
            string? lastTaskId = null;
            DateTimeOffset? lastSuccess = null, lastFailure = null;
            foreach (var job in jobs)
            {
                var run = job.ExtensionHookRuns?.SingleOrDefault(item => item.Hook == hook);
                var previous = events[job.Id].Where(item => item.Event == "extension-" + hook).MaxBy(item => item.Sequence);
                if ((run?.LastSucceededAt ?? previous?.At) is { } succeededAt)
                {
                    observed++;
                    if (lastSuccess is null || succeededAt > lastSuccess)
                        (lastSuccess, lastTaskId) = (succeededAt, job.Id);
                }
                else if (hook == "onResolve" && events[job.Id].Any(item => item.Event == "created")) earlier++;
                if (run is { Blocked: > 0 }) blocked++;
                if (run is { Cancelled: > 0 }) cancelled++;
                if (run?.LastFailedAt is { } failedAt)
                {
                    failed++;
                    if (lastFailure is null || failedAt > lastFailure) lastFailure = failedAt;
                }
            }
            return new ExtensionHookEvidence(hook, scripts.Length > 0, scripts.Any(script => script.EntryPresent),
                observed, lastSuccess, lastTaskId)
            {
                FailedTasks = failed, LastFailureAt = lastFailure, EarlierQueueEntries = earlier,
                BlockedTasks = blocked, CancelledTasks = cancelled
            };
        }).ToArray();
    }

    internal static void RecordExtensionHook(DownloadItem job, string hook, string outcome, string route, string? problem = null)
    {
        var runs = job.ExtensionHookRuns ?? [];
        var previous = runs.SingleOrDefault(item => item.Hook == hook) ?? new(hook, 0, 0, null, null);
        var now = DateTimeOffset.UtcNow;
        var next = outcome switch
        {
            "succeeded" => previous with { Succeeded = previous.Succeeded + 1, LastSucceededAt = now },
            "failed" => previous with { Failed = previous.Failed + 1, LastFailedAt = now },
            "blocked" => previous with { Blocked = previous.Blocked + 1 },
            "cancelled" => previous with { Cancelled = previous.Cancelled + 1 },
            _ => throw new ArgumentOutOfRangeException(nameof(outcome))
        };
        job.ExtensionHookRuns = [.. runs.Where(item => item.Hook != hook), next with
        { LastAttemptAt = now, LastOutcome = outcome, LastProblemCode = problem, LastRouteId = route }];
    }
}
