namespace MultiTunnelDL.Core;

public sealed record SearchRunSource(string Id, string Name, string Phase, int Count,
    DateTimeOffset? StartedAt, double? DurationMs, string[] Errors, SearchConnection? Connection, int Attempt,
    int AvailableHits, bool CanRetry, SearchRunSourceAttempt[]? PreviousAttempts = null)
{
    public string? Query { get; init; }
    public string? QueryMode { get; init; }
    public int? Matches { get; init; }
    public NzbIndexerFailure? IndexerFailure { get; init; }
}
public sealed record SearchRunStatus(string Id, string Query, string State, long Revision, DateTimeOffset StartedAt,
    DateTimeOffset? FinishedAt, SearchRunSource[] Sources, string? Error, int Attempt = 1);
public sealed record SearchRunPage(SearchRunStatus Run, int Offset, int Limit, int Total, SearchHit[] Hits,
    long CurrentRevision, int? NextOffset);
public sealed record SearchRunHit(string Id, long Revision, long CurrentRevision, int Index, int SourceIndex,
    int SourceCount, SearchHit Source);

public sealed record SearchRunTransferInput(string? Id, long? Revision = null, int? Index = null, int SourceIndex = 0, string? Route = null,
    string? Category = null, string[]? Tags = null, bool InspectNzb = false, string? NzbReviewId = null, string? ExpectedNzbSha256 = null);
public sealed record SearchRunOrigin(string RunId, long Revision, int HitIndex, int SourceIndex, string Source);

public sealed class SearchRunRevisionException(long requestedRevision, long currentRevision) : IOException(
    "This hit is no longer available and retrieve the first page of the search run.")
{
    public long RequestedRevision { get; } = requestedRevision;
    public long CurrentRevision { get; } = currentRevision;
}

public sealed partial class Engine
{
    private const int MaxSearchRuns = 8;
    private const int ActiveSearchLimit = 2;
    private static readonly TimeSpan SearchRunLifetime = TimeSpan.FromMinutes(10);
    private readonly object searchRunGate = new();
    private readonly Dictionary<string, SearchRun> searchRuns = new(StringComparer.Ordinal);

    private sealed record SearchRunSnapshot(SearchRunStatus Status, Lazy<SearchHit[]> Hits);

    private sealed class SearchRun(string id, PreparedSearch search, CancellationTokenSource stop, object synchronization) : IProgress<SearchSourceUpdate>
    {
        public string Id { get; } = id;
        public PreparedSearch Search { get; } = search;
        public CancellationTokenSource Stop { get; set; } = stop;
        public int Attempt { get; set; } = 1;
        public DateTimeOffset StartedAt { get; } = DateTimeOffset.UtcNow;
        public Task Work { get; set; } = Task.CompletedTask;
        public long Revision { get; set; }
        public bool StopRequested { get; set; }
        public Task? Cancelling { get; set; }
        public DateTimeOffset? FinishedAt { get; set; }
        public string State { get; set; } = "running";
        public string? Error { get; set; }
        public SearchHit[]? FinalHits { get; set; }
        public Dictionary<long, SearchRunSnapshot> Snapshots { get; } = [];
        public Dictionary<string, SearchSourceUpdate> Updates { get; } = search.Sources.ToDictionary(id => id,
            id => new SearchSourceUpdate(new(id, id, SearchSourcePhase.Waiting, 0)), StringComparer.OrdinalIgnoreCase);
        public void Report(SearchSourceUpdate value)
        {
            lock (synchronization)
            {
                Updates[value.Status.Id] = value.WithRetainedHits(Updates.GetValueOrDefault(value.Status.Id));
                Revision++;
            }
        }
    }

    public SearchRunStatus StartSearchRun(SearchQuery request) => StartSearchRun(PrepareFilteredSearch(request));

    private SearchRunStatus StartSearchRun(PreparedSearch search)
    {
        lock (searchRunGate)
        {
            RequireSearchSlot();
            RemoveExpiredSearchRuns();
            if (searchRuns.Count >= MaxSearchRuns)
            {
                var oldest = searchRuns.Values.Where(run => run.FinishedAt is not null).MinBy(run => run.FinishedAt)!;
                searchRuns.Remove(oldest.Id);
            }
            var stop = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            stop.CancelAfter(TimeSpan.FromMinutes(2));
            var run = new SearchRun(Guid.NewGuid().ToString("N"), search, stop, searchRunGate);
            searchRuns.Add(run.Id, run);
            run.Work = Task.Run(() => RunSearch(run, stop, search.Sources));
            return DescribeSearchRun(run);
        }
    }

    public SearchRunStatus RetrySearchRun(string id, string[]? sources = null)
    {
        lock (searchRunGate)
        {
            var run = FindSearchRun(id);
            if (run.FinishedAt is null) throw new FormatException(I18n.Diagnostic("The search is still ongoing.", "f037b5255953"));
            RequireSearchSlot();
            var available = run.Updates.Values.Where(update => update.Status.CanRetry)
                .ToDictionary(update => update.Status.Id, StringComparer.OrdinalIgnoreCase);
            string[] selected = sources is null ? available.Keys.ToArray() : NormalizeSearchSources(sources);
            if (selected.Length == 0) throw new FormatException(I18n.Diagnostic("All sources of this search are complete.", "66fbdbd91c68"));
            if (selected.Any(source => !available.ContainsKey(source)))
                throw new FormatException(I18n.Diagnostic("Only incomplete sources of the selected search run can be repeated.", "77adb2bee8a9"));
            foreach (var source in selected) run.Updates[source] = available[source].ForRetry();
            var stop = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            stop.CancelAfter(TimeSpan.FromMinutes(2));
            run.Stop = stop;
            run.StopRequested = false;
            run.Cancelling = null;
            run.State = "running";
            run.Error = null;
            run.FinalHits = null;
            run.FinishedAt = null;
            run.Attempt++;
            run.Revision++;
            run.Work = Task.Run(() => RunSearch(run, stop, selected));
            return DescribeSearchRun(run);
        }
    }

    private void RequireSearchSlot()
    {
        if (lifetime.IsCancellationRequested) throw new IOException(I18n.Diagnostic("MultiTunnelDL is just ending.", "f5934f820ae2"));
        if (searchRuns.Values.Count(run => run.FinishedAt is null) >= ActiveSearchLimit)
            throw new IOException(I18n.Diagnostic("Two search runs are already active.", "9d381e21009e"));
    }

    public SearchRunStatus[] SearchRuns()
    {
        lock (searchRunGate)
        {
            RemoveExpiredSearchRuns();
            return searchRuns.Values.OrderByDescending(run => run.StartedAt).Select(DescribeSearchRun).ToArray();
        }
    }

    public async Task<SearchRunStatus> StopSearchRun(string id)
    {
        SearchRun run;
        SearchRunStatus requested;
        Task? cancel;
        lock (searchRunGate)
        {
            run = FindSearchRun(id);
            if (run.FinishedAt is null && !run.StopRequested)
            {
                run.StopRequested = true;
                run.State = "cancelling";
                run.Revision++;
                run.Cancelling = CancelSearch(run.Stop);
            }
            cancel = run.Cancelling;
            requested = DescribeSearchRun(run);
        }
        if (cancel is not null) await cancel;
        lock (searchRunGate) return run.Attempt == requested.Attempt ? DescribeSearchRun(run) : requested;
    }

    public SearchRunPage SearchRunResults(string id, int offset = 0, int limit = 100, long? revision = null)
    {
        if (offset < 0 || limit is < 1 or > 250 || revision < 0)
            throw new FormatException(I18n.Diagnostic("Enter a non-negative starting index, a limit of 1 to 250 and optionally a valid version.", "822c70faaec8"));
        var (snapshot, currentRevision) = GetSearchRunSnapshot(id, revision);
        var hits = snapshot.Hits.Value;
        var protectedPage = hits.Skip(offset).Take(limit).Select(AutomationSearchLinks.ProtectHit).ToArray();
        int? next = offset < hits.Length - protectedPage.Length ? offset + protectedPage.Length : null;
        return new(snapshot.Status, offset, limit, hits.Length, protectedPage, currentRevision, next);
    }

    public SearchRunHit ReadSearchRunHit(string id, long revision, int index, int sourceIndex = 0)
    {
        var selected = FindSearchRunHit(id, revision, index, sourceIndex);
        return selected with { Source = AutomationSearchLinks.ProtectHit(selected.Source) };
    }

    private SearchRunHit FindSearchRunHit(string id, long revision, int index, int sourceIndex)
    {
        if (revision < 0 || index < 0 || sourceIndex < 0)
            throw new FormatException(I18n.Diagnostic("Provide hitting and not negative hit and source indices.", "3a0afca7efbc"));
        var (snapshot, currentRevision) = GetSearchRunSnapshot(id, revision);
        var hits = snapshot.Hits.Value;
        if (index >= hits.Length) throw new FileNotFoundException(I18n.Diagnostic("The hit record does not contain a hit with this index.", "4c8f7320beb9"));
        var hit = hits[index];
        var source = SearchSourceAt(hit, sourceIndex);
        return new(snapshot.Status.Id, revision, currentRevision, index, sourceIndex, (hit.OtherSources?.Length ?? 0) + 1, source);
    }

    public async Task<SearchDownloadPlan[]> PlanSearchRunDownload(SearchRunTransferInput input, CancellationToken token)
    {
        if (input.Route is not null) throw new FormatException(I18n.Diagnostic("The preview lists routes to choose from.", "f8ff7a34a696"));
        var drafts = await PrepareSearchRunTransfer(input, token, holdNzbReview: true);
        return DescribeSearchDownloadPlan(drafts);
    }

    public async Task<object> QueueSearchRunDownload(SearchRunTransferInput input, CancellationToken token)
    {
        string route = RequireSearchQueueRoute(input.Route);
        var drafts = await PrepareSearchRunTransfer(input, token, holdNzbReview: false);
        return QueueSearchDrafts(drafts, route, token);
    }

    private async Task<DownloadDraft[]> PrepareSearchRunTransfer(SearchRunTransferInput input, CancellationToken token, bool holdNzbReview)
    {
        if (string.IsNullOrWhiteSpace(input.Id) || input.Revision is not long revision || input.Index is not int index)
            throw new FormatException(I18n.Diagnostic("Enter search run, hit and hit index.", "a018342ba3c1"));
        var selected = FindSearchRunHit(input.Id, revision, index, input.SourceIndex);
        var hit = selected.Source;
        if (hit.Kind == "metadata" || hit.OpenNapPeer is not null || hit.WinMxPeer is not null)
            throw new FormatException(I18n.Diagnostic("This source requires a follow-up search or file retrieval of its own adapter.", "26ed5b270687"));
        string? category = input.Category is null ? null : ContentCategories.NormalizeCategory(input.Category);
        string[]? tags = input.Tags is null ? null : ContentCategories.NormalizeTags(input.Tags);
        bool inspectNzb = input.InspectNzb || input.NzbReviewId is not null || input.ExpectedNzbSha256 is not null;
        var drafts = await PrepareSearchHit(hit, token, inspectNzb: inspectNzb,
            holdNzbReview: holdNzbReview, nzbReviewId: input.NzbReviewId, expectedNzbSha256: input.ExpectedNzbSha256);
        foreach (var draft in drafts)
        {
            draft.Job.SearchRunOrigin = new(selected.Id, selected.Revision, selected.Index, selected.SourceIndex, hit.Source);
            if (category is not null || tags is not null) draft.SetClassification(category, tags);
        }
        return drafts;
    }

    private (SearchRunSnapshot Snapshot, long CurrentRevision) GetSearchRunSnapshot(string id, long? revision)
    {
        lock (searchRunGate)
        {
            var run = FindSearchRun(id);
            long current = run.Revision;
            long requested = revision ?? current;
            if (run.Snapshots.TryGetValue(requested, out var snapshot)) return (snapshot, current);
            if (requested != current) throw new SearchRunRevisionException(requested, current);
            var final = run.FinalHits;
            var search = run.Search;
            var updates = final is null ? run.Updates.Values.ToArray() : [];
            snapshot = new(DescribeSearchRun(run), new(() => final ?? SearchSnapshot(search, updates)));
            run.Snapshots.Add(requested, snapshot);
            if (run.Snapshots.Count > 3) run.Snapshots.Remove(run.Snapshots.Keys.Min());
            return (snapshot, current);
        }
    }

    private static SearchHit[] SearchSnapshot(PreparedSearch search, IEnumerable<SearchSourceUpdate> updates) =>
        MergeSearchHits(updates.SelectMany(item => item.Hits ?? []), search.Limit, search.Order, search.Matches);

    private async Task RunSearch(SearchRun run, CancellationTokenSource stop, string[] sources)
    {
        string state = "finished";
        string? error = null;
        try
        {
            var search = run.Search;
            await SearchSourcesCore(search.Query, sources, stop.Token, progress: run,
                filter: search.Matches, limit: search.Limit, order: search.Order, sourceQueries: search.SourceQueries);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            state = "cancelled";
        }
        catch (Exception problem)
        {
            state = "failed";
            error = problem is FormatException ? problem.Message : "The search run could not be completed.";
        }
        SearchSourceUpdate[] updates;
        lock (searchRunGate) updates = run.Updates.Values.ToArray();
        SearchHit[]? final = null;
        try { final = SearchSnapshot(run.Search, updates); }
        catch (Exception failure)
        {
            System.Diagnostics.Debug.WriteLine(failure);
            state = "failed";
            error = "The hits could not be merged.";
        }
        Task? cancelling;
        lock (searchRunGate)
        {
            if (state == "cancelled" && !run.StopRequested && !lifetime.IsCancellationRequested) state = "timed-out";
            foreach (var source in sources)
            {
                var update = run.Updates[source];
                if (update.Status.Phase is SearchSourcePhase.Waiting or SearchSourcePhase.Running)
                    run.Updates[source] = update with { Status = update.Status with
                    { Phase = state == "failed" ? SearchSourcePhase.Failed : SearchSourcePhase.Cancelled } };
            }
            run.State = state;
            run.FinalHits = final;
            run.Error = error;
            run.FinishedAt = DateTimeOffset.UtcNow;
            run.Revision++;
            cancelling = run.Cancelling;
        }
        try { if (cancelling is not null) await cancelling; }
        finally { stop.Dispose(); }
    }

    private static async Task CancelSearch(CancellationTokenSource stop)
    {
        try { await stop.CancelAsync(); }
        catch (Exception error) { System.Diagnostics.Debug.WriteLine(error); }
    }

    private static SearchRunStatus DescribeSearchRun(SearchRun run)
    {
        return new(run.Id, run.Search.Query, run.State, run.Revision, run.StartedAt, run.FinishedAt,
            run.Updates.Values.OrderBy(update => update.Status.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(update => update.Status.Id, StringComparer.Ordinal).Select(update =>
                {
                    var source = update.Status;
                    var term = run.Search.SourceQueries?.GetValueOrDefault(source.Id);
                    return new SearchRunSource(source.Id, source.Name, SourcePhase(source), source.Count,
                        source.StartedAt, source.Duration?.TotalMilliseconds, source.Errors?.ToArray() ?? [], source.Connection,
                        source.Attempt, update.Hits?.Length ?? 0, source.CanRetry,
                        update.PreviousAttempts.Select(attempt => attempt with { Errors = [.. attempt.Errors] }).ToArray())
                    { Query = term?.Query, QueryMode = term?.Mode, Matches = source.Matches, IndexerFailure = source.IndexerFailure };
                }).ToArray(), run.Error, run.Attempt);
    }

    private static string SourcePhase(SearchSourceStatus status) => status.Phase.ToString().ToLowerInvariant();

    private SearchRun FindSearchRun(string id)
    {
        RemoveExpiredSearchRuns();
        return searchRuns.GetValueOrDefault(id) ?? throw new FormatException(I18n.Diagnostic("The search run is unknown or expired.", "01cc6a3ff661"));
    }

    private void RemoveExpiredSearchRuns()
    {
        var cutoff = DateTimeOffset.UtcNow - SearchRunLifetime;
        foreach (var id in searchRuns.Values.Where(run => run.FinishedAt <= cutoff).Select(run => run.Id).ToArray())
            searchRuns.Remove(id);
    }

    private Task FinishSearchRuns()
    {
        lock (searchRunGate) return Task.WhenAll(searchRuns.Values.Select(run => run.Work));
    }
}
