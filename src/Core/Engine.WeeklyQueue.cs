using System.Globalization;

namespace MultiTunnelDL.Core;

public sealed record WeeklyQueueWindow(DayOfWeek Day, TimeOnly Start, TimeOnly End, int LimitKiB = 0, int UploadLimitKiB = 0)
{
    public override string ToString() => $"{Day} {Start:HH\\:mm}-{End:HH\\:mm}" +
        (LimitKiB > 0 || UploadLimitKiB > 0 ? " " + LimitKiB.ToString(CultureInfo.InvariantCulture) : "") +
        (UploadLimitKiB > 0 ? " " + UploadLimitKiB.ToString(CultureInfo.InvariantCulture) : "");

    internal bool Includes(DateTime time)
    {
        var at = TimeOnly.FromDateTime(time);
        if (Start < End) return time.DayOfWeek == Day && at >= Start && at < End;
        return time.DayOfWeek == Day && at >= Start ||
            time.DayOfWeek == (DayOfWeek)(((int)Day + 1) % 7) && at < End;
    }

    internal static int EffectiveLimit(int configured, IEnumerable<WeeklyQueueWindow> windows, DateTime time, bool upload = false)
    {
        foreach (var window in windows)
        {
            int limit = upload ? window.UploadLimitKiB : window.LimitKiB;
            if (limit > 0 && (configured == 0 || limit < configured) && window.Includes(time)) configured = limit;
        }
        return configured;
    }
}

public sealed partial class Engine
{
    public WeeklyQueueWindow[] WeeklyQueueWindows()
    {
        lock (gate) return state.WeeklyQueueWindows.ToArray();
    }

    public WeeklyQueueWindow[] SaveWeeklyQueueWindows(IEnumerable<string> lines, bool? pauseActive = null)
    {
        var windows = lines.Select(line => line.Trim()).Where(line => line.Length > 0).Take(43).Select(ParseWindow).Distinct()
            .OrderBy(window => ((int)window.Day + 6) % 7).ThenBy(window => window.Start).ToArray();
        if (windows.Length > 42) throw new FormatException(I18n.Diagnostic("A weekly plan supports up to 42 time windows.", "57d9866486a6"));
        if (windows.DistinctBy(window => (window.Day, window.Start, window.End)).Count() != windows.Length)
            throw new FormatException(I18n.Diagnostic("The same time window can have only one bandwidth limit.", "14cd4b95acd6"));
        lock (gate)
        {
            var previous = state.WeeklyQueueWindows;
            bool previousPause = state.Settings.WeeklyPauseTransfers;
            state.WeeklyQueueWindows = windows;
            if (pauseActive is bool requested) state.Settings.WeeklyPauseTransfers = requested;
            try { Storage.Save(state); }
            catch
            {
                state.WeeklyQueueWindows = previous;
                state.Settings.WeeklyPauseTransfers = previousPause;
                throw;
            }
            ApplyScheduledDownloadLimit(DateTimeOffset.Now);
        }
        return windows.ToArray();

        static WeeklyQueueWindow ParseWindow(string line)
        {
            var words = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            int limit = 0, upload = 0;
            if (words.Length is >= 2 and <= 4 && Enum.TryParse(words[0], ignoreCase: true, out DayOfWeek day) &&
                Enum.IsDefined(day) && !char.IsDigit(words[0][0]) && words[1].Split('-') is [var from, var until] &&
                TimeOnly.TryParseExact(from, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start) &&
                TimeOnly.TryParseExact(until, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var end) &&
                start != end && (words.Length == 2 ||
                    int.TryParse(words[2], NumberStyles.None, CultureInfo.InvariantCulture, out limit) && limit <= 1000000) &&
                (words.Length < 4 || int.TryParse(words[3], NumberStyles.None, CultureInfo.InvariantCulture, out upload) && upload <= 1000000))
                return new(day, start, end, limit, upload);
            throw new FormatException(I18n.Diagnostic("Enter time window as “Monday 08:00-18:00”. Optional download limit and then upload limit from 0 to 1,000,000 KiB/s.", "207ae5a485ca"));
        }
    }

    private bool WeeklyQueueAllows(DateTimeOffset utc) =>
        state.WeeklyQueueWindows.Length == 0 || state.WeeklyQueueWindows.Any(window => window.Includes(utc.LocalDateTime));

    // This private-session ceiling never becomes a saved bandwidth rule. Every
    // schedule or CLI change is still evaluated while the UI is locked.
    private int bossDownloadBytes, effectiveDownloadBytes = -1;
    public void SetBossDownloadCeiling(int bytesPerSecond)
    {
        if (bytesPerSecond is < 0 or > 1_000_000_000) throw new ArgumentOutOfRangeException(nameof(bytesPerSecond));
        lock(gate)
        {
            bossDownloadBytes = bytesPerSecond;
            ApplyScheduledDownloadLimit(DateTimeOffset.Now);
        }
    }

    private int activeDownloadLimitKiB = -1;
    private int activeUploadLimitKiB = -1;
    private readonly DownloadPacer scheduledUploadPacer = new();

    private void ApplyScheduledDownloadLimit(DateTimeOffset now)
    {
        var limit = WeeklyQueueWindow.EffectiveLimit(Math.Clamp(state.Settings.DownloadLimitKiB, 0, 1000000),
            state.WeeklyQueueWindows, now.LocalDateTime);
        int bytes = checked(limit * 1024);
        if (bossDownloadBytes > 0 && (bytes == 0 || bytes > bossDownloadBytes)) bytes = bossDownloadBytes;
        if (bytes != effectiveDownloadBytes)
        {
            effectiveDownloadBytes = bytes;
            activeDownloadLimitKiB = bytes == 0 ? 0 : Math.Max(1, bytes / 1024);
            downloadPacer.SetBytes(bytes);
        }
        var upload = WeeklyQueueWindow.EffectiveLimit((state.Settings.Bandwidth ??= new()).UploadKiB, state.WeeklyQueueWindows, now.LocalDateTime, upload: true);
        if (upload != activeUploadLimitKiB)
        {
            activeUploadLimitKiB = upload;
            scheduledUploadPacer.Set(upload);
        }
        ConfigureBandwidth(bytes, upload);
    }

    private void SuspendOutsideWeeklyWindow(DateTimeOffset now)
    {
        if (!state.Settings.WeeklyPauseTransfers || WeeklyQueueAllows(now)) return;
        foreach (var transfer in running.Values)
        {
            if (transfer.ManuallyStarted || transfer.Cancellation.IsCancellationRequested) continue;
            transfer.StoppedBySchedule = true;
            transfer.Restart = transfer.Reassign = false;
            transfer.AdaptiveSignal = null;
            transfer.Cancellation.Cancel();
        }
    }

    public int ActiveDownloadLimitKiB()
    {
        lock (gate) return activeDownloadLimitKiB;
    }
}
