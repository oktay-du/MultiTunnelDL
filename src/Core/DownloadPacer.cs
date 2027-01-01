namespace MultiTunnelDL.Core;

internal sealed class DownloadPacer(DownloadPacer? shared = null) : IDisposable
{
    private readonly SemaphoreSlim slot = new(1);
    private int bytesPerSecond;
    private BandwidthScheduler? scheduler;
    private Func<Source, BandwidthFlow>? context;
    private Source source;
    internal readonly record struct Source(string? Service, string? Route, bool Secondary, int? Availability);

    internal bool Smart => scheduler?.Smart == true || shared?.Smart == true;
    internal void Schedule(BandwidthScheduler value) => scheduler = value;
    internal DownloadPacer Bind(Func<Source, BandwidthFlow> resolve)
    {
        context = resolve;
        return this;
    }

    // A lightweight view. The parent retains its local limit and all other active views
    // are charged to that same limit even if they use a different service or exit.
    internal DownloadPacer ForSource(string? service = null, string? route = null, bool secondary = false) =>
        new(this) { source = new(service, route, secondary, null) };
    internal void Availability(int? count) => source = source with { Availability = count is > 0 ? count : null };

    private bool OwnLimit => Volatile.Read(ref bytesPerSecond) > 0;
    public bool Active => OwnLimit || scheduler?.Enabled == true || shared?.Active == true;

    public void Set(int limitKiB) => SetBytes(checked(limitKiB * 1024));
    internal void SetBytes(int limit) => Volatile.Write(ref bytesPerSecond, limit);

    public int ReadSize(int maximum)
    {
        int rate = Volatile.Read(ref bytesPerSecond);
        var size = shared?.ReadSize(maximum) ?? maximum;
        return rate > 0 ? Math.Min(Math.Max(rate / 4, 256), size) : size;
    }

    public ValueTask Pace(int bytes, CancellationToken token) => Pace(bytes, token, source, context);

    private ValueTask Pace(int bytes, CancellationToken token, Source detail, Func<Source, BandwidthFlow>? resolve)
    {
        if (scheduler != null)
        {
            if (!scheduler.Enabled) return ValueTask.CompletedTask;
            return scheduler.Pace(resolve?.Invoke(detail) ?? new("other", "unknown", "unknown", "unassigned"), bytes, token);
        }
        if (shared?.Active != true) return PaceLocal(bytes, token);
        var upstream = shared.Pace(bytes, token, detail == default ? source : detail, resolve ?? context);
        if (!OwnLimit) return upstream;
        return new(Task.WhenAll(PaceLocal(bytes, token).AsTask(), upstream.AsTask()));
    }

    private async ValueTask PaceLocal(int bytes, CancellationToken token)
    {
        double remaining = bytes;
        while (remaining > 0 && OwnLimit)
        {
            await slot.WaitAsync(token);
            try
            {
                int rate = Volatile.Read(ref bytesPerSecond);
                if (rate <= 0) return;
                var delay = TimeSpan.FromSeconds(Math.Min(remaining / rate, .25));
                if (delay == TimeSpan.Zero) return;
                await Task.Delay(TimeSpan.FromMilliseconds(Math.Ceiling(delay.TotalMilliseconds)), token);
                remaining -= delay.TotalSeconds * rate;
            }
            finally { slot.Release(); }
        }
    }

    public void Dispose() => slot.Dispose();
}
