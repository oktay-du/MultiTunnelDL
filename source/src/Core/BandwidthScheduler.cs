namespace MultiTunnelDL.Core;

// One clock for each direction. The only input to a grant is queued payload. A blocked
// socket or an idle protocol cannot hold a share. No worker runs when the queues are empty.
internal sealed class BandwidthScheduler(string direction, Func<long>? manualClock = null)
{
    private readonly object sync = new();
    private readonly Dictionary<BandwidthFlow, Lane> lanes = [];
    private readonly Dictionary<(string Scope, string Key), Window> windows = [];
    private readonly Dictionary<(string Service, string Job), Rarity> history = [];
    private BandwidthRule[] limits = [];
    private Dictionary<(string Scope, string Key), int> caps = [];
    private int globalBytes;
    private bool smart, pumping;
    private volatile bool active;
    private long lastSweep;
    private BandwidthAssignment[] snapshot = [];
    private long Now => manualClock?.Invoke() ?? Environment.TickCount64;
    internal bool Enabled => active;
    internal bool Smart => active && Volatile.Read(ref smart);

    private sealed class Ticket(int size, CancellationToken token)
    {
        internal int Remaining = size;
        internal readonly CancellationToken Token = token;
        internal readonly TaskCompletionSource Done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class Lane(long start)
    {
        internal readonly Queue<Ticket> Queue = [];
        internal long At = start;
        internal double Credit;
    }

    private sealed class Window
    {
        private readonly Queue<(long At, int Bytes)> samples = [];
        private long used;
        internal long Last;
        internal long Free(long now, int capBytes)
        {
            while (samples.TryPeek(out var head) && now - head.At >= 1000)
                used -= samples.Dequeue().Bytes;
            return Math.Max(0, capBytes - used);
        }
        internal void Reserve(long now, int amount)
        {
            samples.Enqueue((now, amount));
            used += amount;
            Last = now;
        }
    }

    // Counts are hints from the running adapter only. Unknown availability gives no boost.
    internal sealed class Rarity
    {
        private double average;
        private double boost = 1;
        private long sampled, switched;
        internal long Seen { get; private set; }

        internal double Weight(int? count, long now)
        {
            Seen = now;
            if (count is not > 0) return 1;
            if (average == 0 || now - sampled > 10000)
            {
                average = count.Value;
                sampled = switched = now;
                return boost = average <= 2 ? 2 : 1;
            }
            if (now - sampled >= 250)
            {
                average += (count.Value - average) * (1 - Math.Exp(-(now - sampled) / 650d));
                sampled = now;
                var next = average < 2.5 ? 2 : average > 4 ? 1 : boost;
                if (next != boost && now - switched >= 1500)
                {
                    boost = next;
                    switched = now;
                }
            }
            return boost;
        }
    }

    internal void Configure(int globalKiB, BandwidthPolicy policy) =>
        ConfigureBytes(checked(globalKiB * 1024), policy);

    // Store all rolling budgets in bytes so a decimal Mbit/s cap is exact.
    internal void ConfigureBytes(int bytesPerSecond, BandwidthPolicy policy)
    {
        lock (sync)
        {
            var rules = (policy.Rules ?? []).Where(r => r.Direction == direction).ToArray();
            if (globalBytes == bytesPerSecond && policy.Smart == smart && limits.SequenceEqual(rules)) return;
            globalBytes = bytesPerSecond;
            smart = policy.Smart;
            limits = rules;
            caps = rules.Where(r => r.LimitKiB > 0).ToDictionary(r => (r.Scope, r.Key), r => checked(r.LimitKiB * 1024));
            if (globalBytes > 0) caps[("global", "*")] = globalBytes;
            active = caps.Count > 0;
            foreach (var lane in lanes.Values) lane.Credit = 0;
            snapshot = [];
            if (!smart) history.Clear();
            // Keep rolling usage on changes. Reducing or reapplying a cap must not refill it.
        }
    }

    internal BandwidthAssignment[] Active()
    {
        lock (sync) return [.. snapshot];
    }

    internal ValueTask Pace(BandwidthFlow flow, int bytes, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!active || bytes <= 0) return ValueTask.CompletedTask;
        lock (sync)
        {
            if (!active) return ValueTask.CompletedTask;
            if (globalBytes == 0 && !caps.ContainsKey(("service", flow.Service)) &&
                (!caps.ContainsKey(("service", "*")) || limits.Any(r => r.Scope == "service" && r.Key == flow.Service)) &&
                !caps.ContainsKey(("route", flow.Route)) && !caps.ContainsKey(("exit", flow.Exit)) &&
                !caps.ContainsKey(("job", flow.Job)) && !caps.ContainsKey(("route", "*")) &&
                !caps.ContainsKey(("exit", "*")) && !caps.ContainsKey(("job", "*"))) return ValueTask.CompletedTask;
            var now = Now;
            if (!lanes.TryGetValue(flow, out var lane)) lanes[flow] = lane = new(now);
            if (lane.Queue.Count == 0)
            {
                if (now - lane.At > 50) lane.Credit = 0;
                int usable = (int)Math.Min(bytes, lane.Credit);
                lane.Credit -= usable;
                bytes -= usable;
                if (bytes == 0) return ValueTask.CompletedTask;
                lane.At = now;
            }
            var ticket = new Ticket(bytes, token);
            lane.Queue.Enqueue(ticket);
            if (!pumping && manualClock == null)
            {
                pumping = true;
                _ = Pump();
            }
            return new(ticket.Done.Task.WaitAsync(token));
        }
    }

    private async Task Pump()
    {
        try
        {
            do { await Task.Delay(20).ConfigureAwait(false); } while (Advance());
        }
        catch (Exception error)
        {
            lock (sync)
            {
                foreach (var lane in lanes.Values)
                    while (lane.Queue.TryDequeue(out var ticket)) ticket.Done.TrySetException(error);
                lanes.Clear();
                snapshot = [];
                pumping = false;
            }
        }
    }

    // Manual invocations in fixtures use exactly the same allocator and rolling ledger.
    internal bool Advance()
    {
        lock (sync)
        {
            long now = Now;
            if (now - lastSweep >= 1000)
            {
                foreach (var key in lanes.Where(p => p.Value.Queue.Count == 0 && now - p.Value.At > 1000).Select(p => p.Key).ToArray())
                    lanes.Remove(key);
                foreach (var key in windows.Where(p => now - p.Value.Last > 1000).Select(p => p.Key).ToArray())
                    windows.Remove(key);
                foreach (var key in history.Where(p => now - p.Value.Seen > 10000).Select(p => p.Key).ToArray())
                    history.Remove(key);
                lastSweep = now;
            }

            foreach (var lane in lanes.Values) SkipCancelled(lane);
            var flows = lanes.Where(l => l.Value.Queue.Count > 0).Select(l => l.Key).ToArray();
            var shares = BandwidthAllocation.Divide(flows, globalBytes / 1024d, limits, flow =>
            {
                if (!smart || flow.Sources is not > 0) return 1;
                var key = (flow.Service, flow.Job);
                if (!history.TryGetValue(key, out var state)) history[key] = state = new();
                return state.Weight(flow.Sources, now);
            });
            var views = new List<BandwidthAssignment>();
            foreach (var share in shares)
            {
                var flow = share.Flow;
                var lane = lanes[flow];
                long elapsed = Math.Clamp(now - lane.At, 0, 50);
                lane.At = now;
                bool free = double.IsPositiveInfinity(share.Rate);
                if (!free)
                {
                    double allowance = share.Rate * elapsed / 1000d;
                    int count = (int)(allowance + lane.Credit % 1);
                    lane.Credit += allowance - count;
                    if (count > 0) lane.Credit += Reserve(flow, now, count);
                }
                while (lane.Queue.TryPeek(out var item))
                {
                    if (item.Token.IsCancellationRequested)
                    {
                        SkipCancelled(lane);
                        continue;
                    }
                    if (!free)
                    {
                        int grant = (int)Math.Min(item.Remaining, lane.Credit);
                        lane.Credit -= grant;
                        item.Remaining -= grant;
                        if (item.Remaining > 0) break;
                    }
                    lane.Queue.Dequeue().Done.TrySetResult();
                }
                views.Add(new(direction, flow.Service, flow.Route, flow.Exit, flow.Job, flow.Priority, share.Weight,
                    free ? null : share.Rate / 1024, lane.Queue.Count));
            }
            pumping = views.Any(s => s.Waiting > 0);
            snapshot = pumping ? views.ToArray() : [];
            return pumping;
        }
    }

    private static void SkipCancelled(Lane lane)
    {
        while (lane.Queue.TryPeek(out var item) && item.Token.IsCancellationRequested)
            lane.Queue.Dequeue().Done.TrySetCanceled(item.Token);
    }

    private int Reserve(BandwidthFlow flow, long now, int count)
    {
        var charges = new List<Window>(8);
        void Charge(string scope, string key, string? group = null)
        {
            if (!caps.TryGetValue((scope, key), out int limit)) return;
            var id = (scope, group ?? key);
            if (!windows.TryGetValue(id, out var meter)) windows[id] = meter = new();
            count = (int)Math.Min(count, meter.Free(now, limit));
            charges.Add(meter);
        }
        Charge("global", "*");
        Charge("service", limits.Any(r => r.Scope == "service" && r.Key == flow.Service) ? flow.Service : "*");
        foreach (var (scope, key) in new[] { ("route", flow.Route), ("exit", flow.Exit), ("job", flow.Job) })
        {
            Charge(scope, key);
            Charge(scope, "*", "each:" + key);
        }
        if (count > 0) foreach (var meter in charges) meter.Reserve(now, count);
        return count;
    }
}
