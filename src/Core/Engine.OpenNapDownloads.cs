namespace MultiTunnelDL.Core;

public sealed record OpenNapDownloadReceipt(string Id, string? ReviewedRevision, string Server, string SourceUser,
    string File, string Destination, DateTimeOffset StartedAt, DateTimeOffset FinishedAt, string Outcome,
    long AnnouncedBytes, long WrittenBytes, string ExpectedMd5, string? ExpectedSha256, bool RequireFullHash,
    RouteServiceChoice? Route, string? PeerEndpoint, string? FullMd5, string? Sha256,
    bool FullHashVerified, bool ExpectedSha256Verified)
{
    public string? RejectedAlgorithm { get; init; }
    public string? RejectedDigest { get; init; }
    public SearchRunOrigin? SearchOrigin { get; init; }
}
public sealed record OpenNapDownloadQuery(string? ReviewedRevision = null, int Offset = 0, int Limit = 32);
public sealed record OpenNapDownloadPage(OpenNapDownloadReceipt[] Items, int Offset, int Limit, int Total, bool HistoryWriteFailed);

public sealed partial class Engine
{
    private const int OpenNapDownloadHistoryLimit = 64;
    private bool openNapDownloadHistoryWriteFailed;

    public OpenNapDownloadPage OpenNapDownloads(OpenNapDownloadQuery query)
    {
        lock (gate) return DescribeOpenNapDownloads(state, query, openNapDownloadHistoryWriteFailed);
    }

    internal static OpenNapDownloadPage SavedOpenNapDownloads(OpenNapDownloadQuery query) =>
        DescribeOpenNapDownloads(Storage.Read(), query, false);

    public OpenNapDownloadReceipt OpenNapDownloadReport(string id)
    {
        lock (gate) return FindOpenNapDownload(state, id);
    }

    internal static OpenNapDownloadReceipt SavedOpenNapDownloadReport(string id) => FindOpenNapDownload(Storage.Read(), id);

    private static OpenNapDownloadReceipt FindOpenNapDownload(State saved, string id)
    {
        if (!Guid.TryParseExact(id, "N", out var key)) throw new FormatException(I18n.Diagnostic("Enter the OpenNap retrieval document identifier.", "a1b19f96a718"));
        return saved.OpenNapDownloads.FindLast(item => item.Id == key.ToString("N")) ??
            throw new FileNotFoundException(I18n.Diagnostic("The OpenNap retrieval document is not stored.", "d83523e1f15f"));
    }

    private static OpenNapDownloadPage DescribeOpenNapDownloads(State saved, OpenNapDownloadQuery query, bool failed)
    {
        if (query.Offset < 0 || query.Limit is < 1 or > OpenNapDownloadHistoryLimit)
            throw new FormatException($"{I18n.Diagnostic("Give a non-negative start index and a limit of 1 to", "f634b8c8760a")} {OpenNapDownloadHistoryLimit} an.");
        if (query.ReviewedRevision is { } revision && (revision.Length != 64 || !revision.All(Uri.IsHexDigit)))
            throw new FormatException(I18n.Diagnostic("Specify the SHA-256 version from the OpenNap preview.", "8426f353a751"));
        var items = saved.OpenNapDownloads.Where(item => query.ReviewedRevision is null ||
            string.Equals(item.ReviewedRevision, query.ReviewedRevision, StringComparison.OrdinalIgnoreCase)).Reverse().ToArray();
        return new(items.Skip(query.Offset).Take(query.Limit).ToArray(), query.Offset, query.Limit, items.Length, failed);
    }

    private async Task<OpenNapDownload> RunOpenNapDownload(string endpoint, string nick, string password, OpenNapHit hit,
        string destination, CancellationToken token, bool requireFullHash, string? expectedSha256, string? reviewedRevision,
        SearchRunOrigin? searchOrigin = null)
    {
        RequireNetworkAction("opennap","fetch");
        token.ThrowIfCancellationRequested();
        if (!OpenNapEndpoint.TryParse(endpoint, 0, out var server))
            throw new FormatException(I18n.Diagnostic("Enter OpenNap endpoint as hostname:Port or IPv4:Port.", "fba65b982ad4"));
        destination = Path.GetFullPath(destination);
        string id = Guid.NewGuid().ToString("N");
        var started = DateTimeOffset.UtcNow;
        RouteServiceChoice? opened = null;
        string? peer = null;
        long written = 0;
        string phase = "route-unavailable";
        OpenNapDownload? downloaded = null;
        OpenNapChecksumException? rejected = null;
        bool saved = false;
        try
        {
            downloaded = await UseOpenNap(server.Text, nick, password, TimeSpan.FromHours(2), async (stream, connect, operation) =>
            {
                phase = "transfer-failed";
                using var download = ServiceBudget(downloadPacer, "opennap", opened?.Id ?? "local", id);
                return await OpenNapClient.Download(stream, connect, nick, hit, destination, operation, requireFullHash, expectedSha256,
                    address => peer = address, count => written += count, download);
            }, token, routeOpened: route =>
            {
                opened = route;
                phase = "index-failed";
            });
            phase = "saved";
        }
        catch (OpenNapChecksumException error)
        {
            rejected = error;
            phase = "checksum-rejected";
            throw;
        }
        catch (OpenNapUploadLimitException)
        {
            phase = "source-limit";
            throw;
        }
        catch (OperationCanceledException)
        {
            phase = token.IsCancellationRequested || lifetime.IsCancellationRequested ? "cancelled" : "timed-out";
            throw;
        }
        finally
        {
            var receipt = new OpenNapDownloadReceipt(id, reviewedRevision, server.Text, hit.Nick, hit.File, destination, started,
                DateTimeOffset.UtcNow, phase, hit.Size, written, hit.Hash, expectedSha256, requireFullHash || hit.Nick == "MultiTunnelDL",
                opened, peer, downloaded?.FullMd5, downloaded?.Sha256, downloaded?.FullHashVerified ?? false,
                downloaded?.ExpectedSha256Verified ?? false)
            { RejectedAlgorithm = rejected?.Algorithm, RejectedDigest = rejected?.Actual, SearchOrigin = searchOrigin };
            lock (gate)
            {
                saved = TrySaveBoundedHistory(state.OpenNapDownloads, receipt, OpenNapDownloadHistoryLimit,
                    entries => state.OpenNapDownloads = entries);
                openNapDownloadHistoryWriteFailed = !saved;
            }
        }
        return downloaded with { Route = opened, ReceiptId = saved ? id : null };
    }
}
