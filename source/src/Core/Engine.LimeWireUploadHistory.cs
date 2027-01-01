namespace MultiTunnelDL.Core;

public sealed record LimeWireUploadReceipt(string Id, LimeWireUploadStatus Transfer, string LastPhase, string? ContentSha256,
    bool ReusedCloudFile, DownloadTransportHop[] OpenedPath);
public sealed record LimeWireUploadHistory(LimeWireUploadReceipt[] Items, bool HistoryWriteFailed);

public sealed partial class Engine
{
    private bool limeWireUploadHistoryWriteFailed;

    public LimeWireUploadHistory LimeWireUploadHistory(string? jobId = null)
    {
        lock (gate) return ReadLimeWireUploadHistory(state, jobId, limeWireUploadHistoryWriteFailed);
    }

    internal static LimeWireUploadHistory SavedLimeWireUploadHistory(string? jobId = null) =>
        ReadLimeWireUploadHistory(Storage.Read(), jobId, false);

    public LimeWireUploadReceipt LimeWireUploadReceiptById(string id)
    {
        lock (gate) return FindLimeWireUploadReceipt(state, id);
    }

    internal static LimeWireUploadReceipt SavedLimeWireUploadReceipt(string id) => FindLimeWireUploadReceipt(Storage.Read(), id);

    private static LimeWireUploadReceipt FindLimeWireUploadReceipt(State snapshot, string id)
    {
        if (!Guid.TryParseExact(id, "N", out var key)) throw new FormatException(I18n.Diagnostic("Enter an identifier from the LimeWire upload history.", "50f246e768d7"));
        var receipt = snapshot.LimeWireUploadHistory.FindLast(item => item.Id == key.ToString("N"))
            ?? throw new FileNotFoundException(I18n.Diagnostic("The LimeWire upload document is not stored.", "13d3f7eda64b"));
        return CopyLimeWireUploadReceipt(receipt);
    }

    private static LimeWireUploadHistory ReadLimeWireUploadHistory(State snapshot, string? jobId, bool writeFailed) =>
        new(snapshot.LimeWireUploadHistory.Where(item => jobId is null || item.Transfer.JobId == jobId)
            .OrderByDescending(item => item.Transfer.FinishedAt).Select(CopyLimeWireUploadReceipt).ToArray(), writeFailed);

    private static LimeWireUploadReceipt CopyLimeWireUploadReceipt(LimeWireUploadReceipt receipt) =>
        receipt with { OpenedPath = [.. receipt.OpenedPath] };

    private void SaveLimeWireUploadReceipt(LimeWireUploadReceipt receipt) =>
        limeWireUploadHistoryWriteFailed = !TrySaveBoundedHistory(state.LimeWireUploadHistory, receipt, 32,
            history => state.LimeWireUploadHistory = history);
}
