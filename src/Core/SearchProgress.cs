namespace MultiTunnelDL.Core;

public enum SearchSourcePhase { Waiting, Running, Completed, Partial, Failed, Cancelled, Unavailable }

public sealed record SearchConnection(string Mode, string RouteId, string Host, string? PackageSha256 = null)
{
    public GnutellaOobStatus? GnutellaOob { get; init; }
}

public sealed record SearchSourceStatus(string Id, string Name, SearchSourcePhase Phase, int Count,
    DateTimeOffset? StartedAt = null, TimeSpan? Duration = null, string[]? Errors = null)
{
    public SearchConnection? Connection { get; init; }
    public int? Matches { get; init; }
    public NzbIndexerFailure? IndexerFailure { get; init; }
    public int Attempt { get; init; } = 1;
    public bool CanRetry => Phase is SearchSourcePhase.Partial or SearchSourcePhase.Failed or SearchSourcePhase.Cancelled or SearchSourcePhase.Unavailable;
}

public sealed record SearchRunSourceAttempt(int Attempt, string Phase, int Count, int AvailableHits,
    DateTimeOffset? StartedAt, double? DurationMs, string[] Errors, SearchConnection? Connection)
{
    public int? Matches { get; init; }
    public NzbIndexerFailure? IndexerFailure { get; init; }
}

public sealed record SearchSourceUpdate(SearchSourceStatus Status, SearchHit[]? Hits = null)
{
    public SearchRunSourceAttempt[] PreviousAttempts { get; init; } = [];

    public SearchSourceUpdate WithRetainedHits(SearchSourceUpdate? prior)
    {
        var status = Status with { Attempt = prior?.Status.Attempt ?? Status.Attempt };
        var history = prior?.PreviousAttempts ?? PreviousAttempts;
        if (prior?.Hits is not { Length: > 0 } retained)
            return this with { Status = status, PreviousAttempts = history };
        var hits = status.Phase is SearchSourcePhase.Completed or SearchSourcePhase.Partial && Hits is { Length: > 0 } received
            ? Engine.MergeSearchHits(received.SelectMany(hit => hit.Sources())
                .Concat(retained.SelectMany(hit => hit.Sources()))
                .DistinctBy(hit => hit.SourceKey).Select(hit => hit with { OtherSources = null }))
            : retained;
        return new(status, hits) { PreviousAttempts = history };
    }

    public SearchSourceUpdate ForRetry()
    {
        var attempt = new SearchRunSourceAttempt(Status.Attempt, Status.Phase.ToString().ToLowerInvariant(), Status.Count,
            Hits?.Length ?? 0, Status.StartedAt, Status.Duration?.TotalMilliseconds, Status.Errors?.ToArray() ?? [], Status.Connection)
        { Matches = Status.Matches, IndexerFailure = Status.IndexerFailure };
        return new(new(Status.Id, Status.Name, SearchSourcePhase.Waiting, 0) { Attempt = Status.Attempt + 1 }, Hits)
        {
            PreviousAttempts = [.. PreviousAttempts.TakeLast(3), attempt]
        };
    }
}

public enum SearchHitOrder { Automatic, Seeders, Title, Size, Source, Quality }

public sealed record SearchQualityFactor(string Id, int Points, string Detail);
public sealed record SearchQuality(int Score, SearchQualityFactor[] Factors)
{
    public const int Maximum = 100;

    internal static SearchQuality Describe(SearchHit hit)
    {
        List<SearchQualityFactor> factors = [];
        if (hit.Kind != "metadata" && !string.IsNullOrWhiteSpace(hit.Link))
            factors.Add(new("transfer-reference", 30, "The source reports a download reference."));
        if (!string.IsNullOrWhiteSpace(hit.MatchHash))
            factors.Add(new("file-identity", 20, "The source shall report a file identifier."));
        if (hit.Bytes is long size && size > 0)
            factors.Add(new("size", 15, "The source reports a file size."));
        if (hit.MediaDetails().Extension is not null)
            factors.Add(new("file-format", 10, "A known file extension is specified."));
        if (hit.Category != ContentCategories.Unknown)
            factors.Add(new("category", 10, "The hit has a file category."));
        if (hit.Seeders is int peers && peers > 0 && hit.Kind != "metadata")
        {
            int points = peers >= 20 ? 15 : peers >= 5 ? 10 : 5;
            string label = hit.Kind == "torrent" ? "Seeder" : "Sources";
            factors.Add(new("reported-peers", points, $"The source shall report: {peers} {label}."));
        }
        return new(factors.Sum(factor => factor.Points), factors.ToArray());
    }
}

public static class SearchHitOrdering
{
    public static bool MeetsMinimumSeeders(SearchHit hit, int minimum) =>
        minimum <= 0 || hit.Kind != "torrent" || hit.Seeders >= minimum;

    public static IOrderedEnumerable<SearchHit> Order(IEnumerable<SearchHit> hits, SearchHitOrder order)
    {
        var comparer = StringComparer.OrdinalIgnoreCase;
        var ordered = order switch
        {
            SearchHitOrder.Seeders => hits.OrderByDescending(hit => hit.Kind == "torrent" ? hit.Seeders : null)
                .ThenByDescending(hit => hit.Kind == "torrent" ? hit.Leechers : null),
            SearchHitOrder.Title => hits.OrderBy(hit => hit.Title, comparer),
            SearchHitOrder.Size => hits.OrderByDescending(hit => hit.Bytes),
            SearchHitOrder.Source => hits.OrderBy(hit => hit.Source, comparer),
            SearchHitOrder.Quality => hits.OrderByDescending(hit => (hit.Quality ?? SearchQuality.Describe(hit)).Score)
                .ThenByDescending(hit => hit.Seeders),
            _ => hits.OrderBy(hit => hit.Kind == "metadata").ThenByDescending(hit => hit.Seeders)
                .ThenByDescending(hit => hit.Leechers)
        };
        return ordered.ThenBy(hit => hit.Title, comparer).ThenBy(hit => hit.Source, comparer)
            .ThenBy(hit => hit.Link, StringComparer.Ordinal);
    }
}
