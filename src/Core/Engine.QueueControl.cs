namespace MultiTunnelDL.Core;

public sealed record QueueControlState(bool Started, string? StopAfter, int Active, bool Held);

public sealed partial class Engine
{
    public QueueControlState QueueControl()
    {
        lock (gate) return new(started, state.QueueStopAfter, running.Count, state.QueueHeld);
    }

    public QueueControlState StopAfterTask(string? id)
    {
        lock (gate)
        {
            var job = id is null ? null : state.Jobs.Find(job => job.Id == id && (job.Status == "Waiting" || job.Status == "Downloading"))
                ?? throw new FormatException(I18n.Diagnostic("Select a waiting or active order for the stop mark.", "ccf7b90f44db"));
            var before = (state.QueueStopAfter, state.QueueHeld);
            bool active = job?.Status == "Downloading";
            state.QueueStopAfter = active ? null : id;
            if (active) state.QueueHeld = true;
            try { Storage.Save(state); }
            catch { (state.QueueStopAfter, state.QueueHeld) = before; throw; }
            if (active)
            {
                started = false;
                individualStarts.Clear();
            }
            return QueueControl();
        }
    }

    public QueueControlState PauseActiveQueue()
    {
        lock (gate)
        {
            if (!state.QueueHeld)
            {
                state.QueueHeld = true;
                try { Storage.Save(state); }
                catch { state.QueueHeld = false; throw; }
            }
            started = false;
            individualStarts.Clear();
            foreach (var transfer in running.Values)
            {
                transfer.Reassign = false;
                transfer.Restart = false;
                transfer.StoppedBySchedule = false;
                transfer.Cancellation.Cancel();
            }
            return QueueControl();
        }
    }

    private IEnumerable<DownloadItem> DispatchQueue(bool includeDelayed = false)
    {
        var now = DateTimeOffset.UtcNow;
        bool automatic = started && WeeklyQueueAllows(now);
        var ordered = state.Jobs.OrderByDescending(job => individualStarts.Contains(job.Id)).ThenByDescending(job => job.Priority);
        foreach (var job in ordered)
        {
            bool individual = individualStarts.Contains(job.Id);
            if (job.Status == "Waiting" && (individual || automatic) &&
                (includeDelayed || job.Recording==null || job.Recording.Start<=now) &&
                (includeDelayed || job.NotBefore is null || job.NotBefore <= now || individual && !AdaptiveTask(job) && job.Recording==null))
                yield return job;
            if (job.Id == state.QueueStopAfter) yield break;
        }
    }
}
