namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    public int DownloadLimitKiB()
    {
        lock (gate) return state.Settings.DownloadLimitKiB;
    }

    public int SetDownloadLimitKiB(int limit)
    {
        ValidateDownloadLimit(limit);
        lock (gate)
        {
            var before = state.Settings.DownloadLimitKiB;
            state.Settings.DownloadLimitKiB = limit;
            try { Storage.Save(state); }
            catch { state.Settings.DownloadLimitKiB = before; throw; }
            ApplyScheduledDownloadLimit(DateTimeOffset.Now);
            return limit;
        }
    }

    public int SetTaskDownloadLimitKiB(string id, int limit)
    {
        ValidateDownloadLimit(limit);
        lock (gate)
        {
            var job = state.Jobs.Find(item => item.Id == id) ?? throw new FormatException(I18n.Diagnostic("Unknown download ID.", "0299654def61"));
            var before = job.DownloadLimitKiB;
            job.DownloadLimitKiB = limit;
            try { Storage.Save(state); }
            catch { job.DownloadLimitKiB = before; throw; }
            if (running.TryGetValue(id, out var active)) active.Pacer.Set(limit);
            return limit;
        }
    }

    private static void ValidateDownloadLimit(int? limit)
    {
        if (limit is < 0 or > 1000000)
            throw new FormatException(I18n.Diagnostic("The download limit is between 0 and 1,000,000 KiB/s.", "a6575894a591"));
    }
}
