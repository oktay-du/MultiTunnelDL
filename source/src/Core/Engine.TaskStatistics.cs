namespace MultiTunnelDL.Core;

public sealed record DownloadSpeedSample(DateTimeOffset At, long Bytes, double Rate);
public sealed record DownloadTaskStatistics(string Id, long Bytes, long? TargetBytes, double CurrentRate, TimeSpan ActiveTime,
    double? MeanRate, double PeakRate, DownloadSpeedSample[] Samples);

public sealed partial class Engine
{
    public DownloadTaskStatistics TaskStatistics(string id)
    {
        lock (gate)
        {
            var job = state.Jobs.Find(item => item.Id == id) ?? throw new FormatException(I18n.Diagnostic("Unknown download ID.", "0299654def61"));
            var duration = job.TransferTime + (running.TryGetValue(id, out var active)
                ? DateTimeOffset.UtcNow - active.StartedAt : TimeSpan.Zero);
            return DescribeTaskStatistics(job, duration);
        }
    }

    internal static DownloadTaskStatistics SavedTaskStatistics(string id)
    {
        var job = DescribeSavedJob(Storage.Read().Jobs.Find(item => item.Id == id) ?? throw new FormatException(I18n.Diagnostic("Unknown download ID.", "0299654def61")));
        return DescribeTaskStatistics(job, job.TransferTime);
    }

    private static DownloadTaskStatistics DescribeTaskStatistics(DownloadItem job, TimeSpan duration) =>
        new(job.Id, job.Bytes, job.Total, job.BytesPerSecond, duration,
            duration.TotalSeconds > 0 ? job.Bytes / duration.TotalSeconds : null,
            job.TransferSamples.Select(sample => sample.Rate).DefaultIfEmpty(0).Max(), [.. job.TransferSamples]);

    private static void AddTaskSample(DownloadItem job, long bytes, double rate)
    {
        if (!double.IsFinite(rate) || rate < 0 || bytes < 0) return;
        job.TransferSamples = [.. job.TransferSamples.TakeLast(119), new(DateTimeOffset.UtcNow, bytes, rate)];
    }
}
