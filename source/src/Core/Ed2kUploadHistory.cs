using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record Ed2kUploadReceipt(string Id, string File, string Digest, long Size, string Mode, string RouteId,
    DateTimeOffset StartedAt, DateTimeOffset FinishedAt, long BytesSent, long? UniqueBytesSent, string Outcome)
{
    public bool? FullFileSent => UniqueBytesSent is long unique ? unique == Size : null;
    public string? QueueId { get; init; }
    public string? RunId { get; init; }
    public DateTimeOffset? RequestedAt { get; init; }
    public DateTimeOffset? GrantedAt { get; init; }
    public DateTimeOffset? VerifiedAt { get; init; }
    public double? WaitDurationMs => RequestedAt is { } requested
        ? Math.Max(0, ((GrantedAt ?? FinishedAt) - requested).TotalMilliseconds) : null;
}

public sealed record Ed2kUploadPage(Ed2kUploadReceipt[] Items, int Offset, int Limit, int Total, bool HistoryWriteFailed)
{
    public string? Revision { get; init; }
    public int? NextOffset { get; init; }
}
public sealed record Ed2kUploadQuery(int Offset = 0, int Limit = 50, string? RunId = null, string? Digest = null,
    string? ExpectedRevision = null);
public sealed class Ed2kUploadHistoryChangedException(string revision) : IOException(
    "The eD2k upload history has changed. Get the first page again.")
{
    public string CurrentRevision { get; } = revision;
}

internal sealed class Ed2kUploadCoverage
{
    private const int MaximumRanges = 4096;
    private readonly List<(long Start, long End)> ranges = [];
    private long? uniqueBytes = 0;

    internal long BytesSent { get; private set; }
    internal long? UniqueBytesSent => uniqueBytes;

    internal void Sent(long start, long end)
    {
        BytesSent += end - start;
        if (!uniqueBytes.HasValue) return;

        int first = ranges.FindIndex(range => range.End >= start);
        if (first < 0) first = ranges.Count;
        int last = first;
        while (last < ranges.Count && ranges[last].Start <= end)
        {
            (long previousStart, long previousEnd) = ranges[last++];
            start = Math.Min(start, previousStart);
            end = Math.Max(end, previousEnd);
            uniqueBytes -= previousEnd - previousStart;
        }
        ranges.RemoveRange(first, last - first);
        if (ranges.Count < MaximumRanges)
        {
            ranges.Insert(first, (start, end));
            uniqueBytes += end - start;
        }
        else
        {
            uniqueBytes = null;
            ranges.Clear();
        }
    }
}

public sealed partial class Engine
{
    private const int Ed2kUploadHistoryLimit = 128;
    private bool ed2kUploadHistoryWriteFailed;

    public Ed2kUploadPage Ed2kUploads(int offset = 0, int limit = 50) => QueryEd2kUploads(new(offset, limit));

    public Ed2kUploadPage QueryEd2kUploads(Ed2kUploadQuery query)
    {
        lock (gate) return ReadEd2kUploads(state.Ed2kUploads, query, ed2kUploadHistoryWriteFailed);
    }

    internal static Ed2kUploadPage SavedEd2kUploads(int offset = 0, int limit = 50) => QuerySavedEd2kUploads(new(offset, limit));

    internal static Ed2kUploadPage QuerySavedEd2kUploads(Ed2kUploadQuery query) =>
        ReadEd2kUploads(Storage.Read().Ed2kUploads, query, false);

    public Ed2kUploadReceipt Ed2kUpload(string id)
    {
        lock (gate) return FindEd2kUpload(state, id);
    }

    internal static Ed2kUploadReceipt SavedEd2kUpload(string id) => FindEd2kUpload(Storage.Read(), id);

    private static Ed2kUploadReceipt FindEd2kUpload(State state, string id)
    {
        if (!Guid.TryParseExact(id, "N", out var key)) throw new FormatException(I18n.Diagnostic("Enter the identifier of the eD2k upload document or waiting place.", "0fb3068f23d3"));
        string stableId = key.ToString("N");
        return state.Ed2kUploads.FindLast(receipt => receipt.Id == stableId || receipt.QueueId == stableId) ??
            throw new FileNotFoundException(I18n.Diagnostic("The eD2k upload document was not found or fell out of process.", "cf6a4a92fba2"));
    }

    internal static Ed2kUploadPage ReadEd2kUploads(List<Ed2kUploadReceipt> receipts, Ed2kUploadQuery query, bool failed)
    {
        if (query.Offset < 0 || query.Limit is < 1 or > Ed2kUploadHistoryLimit)
            throw new FormatException($"{I18n.Diagnostic("Select a non-negative starting index and a limit of 1 to", "24ab535ab7dd")} {Ed2kUploadHistoryLimit}.");
        string? run = query.RunId?.ToLowerInvariant(), digest = query.Digest?.ToLowerInvariant();
        if (run is not null && !Guid.TryParseExact(run, "N", out _)) throw new FormatException(I18n.Diagnostic("Invalid clearance run identifier.", "c1f8c3203d6e"));
        if (digest is not null && (digest.Length != 32 || !digest.All(char.IsAsciiHexDigit)))
            throw new FormatException(I18n.Diagnostic("An eD2k file hash has 32 witch characters.", "4157cb8a27ee"));
        if (query.ExpectedRevision is { } expected && (expected.Length != 64 || !expected.All(char.IsAsciiHexDigit)))
            throw new FormatException(I18n.Diagnostic("Enter the version of the first upload page.", "1a25b77797ba"));
        var matching = receipts.AsEnumerable().Reverse().Where(receipt =>
            (run is null || run.Equals(receipt.RunId, StringComparison.OrdinalIgnoreCase)) &&
            (digest is null || digest.Equals(receipt.Digest, StringComparison.OrdinalIgnoreCase))).ToArray();
        var material = $"{run}\n{digest}\n" + string.Join("\n", matching.Select(receipt => receipt.Id));
        string revision = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(material)));
        if (query.ExpectedRevision is not null && !revision.Equals(query.ExpectedRevision, StringComparison.OrdinalIgnoreCase))
            throw new Ed2kUploadHistoryChangedException(revision);
        var items = matching.Skip(query.Offset).Take(query.Limit).ToArray();
        return new(items, query.Offset, query.Limit, matching.Length, failed)
        { Revision = revision, NextOffset = query.Offset < matching.Length - items.Length ? query.Offset + items.Length : null };
    }

    private void RecordEd2kUpload(Ed2kShareRun run, string mode, Ed2kTransfer.UploadReport report)
    {
        var receipt = new Ed2kUploadReceipt(Guid.NewGuid().ToString("N"), report.Share.Name, report.Share.Digest,
            report.Share.Size, mode, run.Profile.Id, report.StartedAt, report.FinishedAt, report.BytesSent,
            report.UniqueBytesSent, report.Outcome)
        {
            QueueId = report.QueueId, RunId = run.Id, RequestedAt = report.RequestedAt, GrantedAt = report.GrantedAt, VerifiedAt = report.VerifiedAt
        };
        lock (gate)
        {
            ed2kUploadHistoryWriteFailed = !TrySaveBoundedHistory(state.Ed2kUploads, receipt, Ed2kUploadHistoryLimit,
                entries => state.Ed2kUploads = entries);
            ed2kShareStatus = ed2kShareStatus with { LastUpload = receipt, HistoryWriteFailed = ed2kUploadHistoryWriteFailed };
        }
    }
}
