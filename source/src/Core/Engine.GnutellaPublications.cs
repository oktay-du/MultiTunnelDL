namespace MultiTunnelDL.Core;

public sealed record GnutellaPublicationReceipt(string Id, string RunId, string Ultrapeer, string Endpoint, string? Route,
    DateTimeOffset StartedAt, DateTimeOffset? QrpSentAt, DateTimeOffset FinishedAt, string Outcome,
    int SelectedFiles, long QueryHitsSent, int QrpPatchBytes, string QrpPatchSha256, string CatalogSha256);
public sealed record GnutellaPublicationQuery(string? RunId = null, int Offset = 0, int Limit = 32);
public sealed record GnutellaPublicationPage(GnutellaPublicationReceipt[] Items, int Offset, int Limit, int Total, bool HistoryWriteFailed);

public sealed partial class Engine
{
    private const int GnutellaPublicationLimit = 64;
    private bool gnutellaPublicationHistoryWriteFailed;

    public GnutellaPublicationPage GnutellaPublications(GnutellaPublicationQuery query)
    {
        lock (gate) return DescribeGnutellaPublications(state, query, gnutellaPublicationHistoryWriteFailed);
    }

    internal static GnutellaPublicationPage SavedGnutellaPublications(GnutellaPublicationQuery query) =>
        DescribeGnutellaPublications(Storage.Read(), query, false);

    public GnutellaPublicationReceipt GnutellaPublication(string id)
    {
        lock (gate) return FindGnutellaPublication(state, id);
    }

    internal static GnutellaPublicationReceipt SavedGnutellaPublication(string id) => FindGnutellaPublication(Storage.Read(), id);

    private static GnutellaPublicationReceipt FindGnutellaPublication(State saved, string id)
    {
        if (!Guid.TryParseExact(id, "N", out var key)) throw new FormatException(I18n.Diagnostic("Provide the identifier of the Gnutella publication document.", "ba07da461be4"));
        return saved.GnutellaPublications.FindLast(receipt => receipt.Id == key.ToString("N")) ??
            throw new FileNotFoundException(I18n.Diagnostic("The Gnutella publication document is not stored.", "9422d2c9cffd"));
    }

    private static GnutellaPublicationPage DescribeGnutellaPublications(State saved, GnutellaPublicationQuery query, bool failed)
    {
        if (query.Offset < 0 || query.Limit is < 1 or > GnutellaPublicationLimit)
            throw new FormatException($"{I18n.Diagnostic("Give a non-negative start index and a limit of 1 to", "f634b8c8760a")} {GnutellaPublicationLimit} an.");
        string? runId = query.RunId is null ? null : Guid.TryParseExact(query.RunId, "N", out var run) ? run.ToString("N") :
            throw new FormatException(I18n.Diagnostic("Enter the Gnutella release run identifier.", "23cac71994c4"));
        var items = saved.GnutellaPublications.Where(receipt => runId is null || receipt.RunId == runId).Reverse().ToArray();
        return new(items.Skip(query.Offset).Take(query.Limit).ToArray(), query.Offset, query.Limit, items.Length, failed);
    }

    private void RecordGnutellaPublication(GnutellaPublicationReceipt receipt)
    {
        lock (gate)
            gnutellaPublicationHistoryWriteFailed = !TrySaveBoundedHistory(state.GnutellaPublications, receipt, GnutellaPublicationLimit,
                entries => state.GnutellaPublications = entries);
    }
}
