namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    // The caller holds the engine gate while replacing and saving the list.
    private bool TrySaveBoundedHistory<T>(List<T> previous, T receipt, int maximum, Action<List<T>> replace)
        => TrySaveBoundedHistoryBatch(previous, [receipt], maximum, replace);

    private bool TrySaveBoundedHistoryBatch<T>(List<T> previous, IReadOnlyList<T> receipts, int maximum, Action<List<T>> replace)
    {
        if (receipts.Count == 0) return true;
        replace(previous.Concat(receipts).TakeLast(maximum).ToList());
        try
        {
            Storage.Save(state);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            replace(previous);
            return false;
        }
    }
}
