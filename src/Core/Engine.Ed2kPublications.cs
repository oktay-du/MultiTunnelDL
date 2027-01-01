namespace MultiTunnelDL.Core;

public sealed record Ed2kPublicationRound(string Id, string RunId, string Mode, string RouteId, string RouteName,
    DateTimeOffset StartedAt, DateTimeOffset FinishedAt, string Outcome, int SelectedFiles, Ed2kPublicationReceipt[] Files)
{
    public string? Target { get; init; }
    public uint? LowId { get; init; }
}
public sealed record Ed2kPublicationQuery(string? RunId = null, int Offset = 0, int Limit = 16);
public sealed record Ed2kPublicationPage(Ed2kPublicationRound[] Items, int Offset, int Limit, int Total, bool HistoryWriteFailed);

public sealed partial class Engine
{
    private const int Ed2kPublicationLimit = 16;
    private bool ed2kPublicationHistoryWriteFailed;

    public Ed2kPublicationPage Ed2kPublicationHistory(string? runId = null, int offset = 0, int limit = 16)
    {
        lock (gate) return DescribeEd2kPublications(state, runId, offset, limit, ed2kPublicationHistoryWriteFailed);
    }

    internal static Ed2kPublicationPage SavedEd2kPublicationHistory(string? runId = null, int offset = 0, int limit = 16) =>
        DescribeEd2kPublications(Storage.Read(), runId, offset, limit, false);

    public Ed2kPublicationRound Ed2kPublication(string id)
    {
        lock (gate) return FindEd2kPublication(state, id);
    }

    internal static Ed2kPublicationRound SavedEd2kPublication(string id) => FindEd2kPublication(Storage.Read(), id);

    private static Ed2kPublicationRound FindEd2kPublication(State saved, string id)
    {
        if (!Guid.TryParseExact(id, "N", out var key)) throw new FormatException(I18n.Diagnostic("Provide the identifier of the eD2k publication document.", "04a5e2704d75"));
        var round = saved.Ed2kPublications.FindLast(item => item.Id == key.ToString("N")) ??
            throw new FileNotFoundException(I18n.Diagnostic("The eD2k publication document is not stored.", "e46e7f9dfdea"));
        return round with { Files = [.. round.Files] };
    }

    private static Ed2kPublicationPage DescribeEd2kPublications(State saved, string? id, int offset, int limit, bool failed)
    {
        if (offset < 0 || limit is < 1 or > Ed2kPublicationLimit)
            throw new FormatException($"{I18n.Diagnostic("Give a non-negative start index and a limit of 1 to", "f634b8c8760a")} {Ed2kPublicationLimit} an.");
        string? runId = id is null ? null : Guid.TryParseExact(id, "N", out var key) ? key.ToString("N") :
            throw new FormatException(I18n.Diagnostic("Enter the eD2k release run identifier.", "f07778e43dbf"));
        var matching = saved.Ed2kPublications.Where(round => runId is null || round.RunId == runId).Reverse().ToArray();
        return new(matching.Skip(offset).Take(limit).Select(round => round with { Files = [.. round.Files] }).ToArray(),
            offset, limit, matching.Length, failed);
    }

    private void RecordEd2kPublication(Ed2kShareRun run, string mode, DateTimeOffset started, string outcome,
        int selected, Ed2kPublicationReceipt[] files, string? target, uint? lowId = null)
    {
        var round = new Ed2kPublicationRound(Guid.NewGuid().ToString("N"), run.Id, mode, run.Profile.Id, run.Profile.Name,
            started, DateTimeOffset.UtcNow, outcome, selected, files)
        { Target = target, LowId = lowId };
        lock (gate)
        {
            ed2kPublicationHistoryWriteFailed = !TrySaveBoundedHistory(state.Ed2kPublications, round, Ed2kPublicationLimit,
                entries => state.Ed2kPublications = entries);
            if (!ed2kPublicationHistoryWriteFailed)
                ed2kShareStatus = ed2kShareStatus with { LastPublicationId = round.Id };
        }
    }
}
