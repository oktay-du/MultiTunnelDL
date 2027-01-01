namespace MultiTunnelDL.Core;

public sealed record BandwidthRule(string Direction, string Scope, string Key, int LimitKiB, int Weight = 1);
public sealed record BandwidthPolicy(int UploadKiB = 0, bool Smart = false, BandwidthRule[]? Rules = null);
public sealed record BandwidthChange(string Revision, string Direction, string Scope, string Key,
    int LimitKiB = 0, int Weight = 1, bool Remove = false);
public sealed record BandwidthAssignment(string Direction, string Service, string Route, string ExitGroup,
    string Job, int Priority, double Weight, double? AssignedKiB, int Waiting);
public sealed record BandwidthView(string Revision, int DownloadKiB, int UploadKiB, int EffectiveDownloadKiB,
    int EffectiveUploadKiB, bool Smart, string[] Services, BandwidthRule[] Rules, BandwidthAssignment[] Active)
{
    public int EffectiveDownloadBytesPerSecond {get;init;}
}
public sealed record BandwidthTarget(string Scope, string Key, string Label);

internal readonly record struct BandwidthFlow(string Service, string Route, string Exit, string Job,
    int Priority = 0, int? Sources = null);

// Water filling over intersecting caps. Extra connections do not multiply the weight of a job.
// The scheduler asks for rates only for streams that actually have a pending payload.
internal static class BandwidthAllocation
{
    internal sealed record Share(BandwidthFlow Flow, double Rate, double Weight);
    private sealed class Ceiling(double capacity, int[] members)
    {
        internal double Capacity = capacity;
        internal readonly int[] Members = members;
    }

    internal static Share[] Divide(BandwidthFlow[] flows, double globalKiB, BandwidthRule[] rules,
        Func<BandwidthFlow, double> rarity)
    {
        if (flows.Length == 0) return [];
        var map = rules.ToDictionary(rule => (rule.Scope, rule.Key));
        var all = Enumerable.Range(0, flows.Length).ToArray();
        var weights = new double[flows.Length];
        var rates = new double[flows.Length];
        var ceilings = new List<Ceiling>();
        void Add(double limit, IEnumerable<int> members)
        {
            if (limit > 0) ceilings.Add(new(limit * 1024d, members.ToArray()));
        }
        Add(globalKiB, all);
        foreach (string scope in new[] { "route", "exit", "job" })
        {
            foreach (var group in all.GroupBy(i => scope switch
                { "route" => flows[i].Route, "exit" => flows[i].Exit, _ => flows[i].Job }))
            {
                if (map.TryGetValue((scope, group.Key), out var rule)) Add(rule.LimitKiB, group);
                if (group.Key != "*" && map.TryGetValue((scope, "*"), out var fallback)) Add(fallback.LimitKiB, group);
            }
        }

        // A wildcard service represents a single pool for all services without their own rule.
        string Service(int n) => map.ContainsKey(("service", flows[n].Service)) || !map.ContainsKey(("service", "*"))
            ? flows[n].Service : "*";
        foreach (var service in all.GroupBy(Service))
        {
            var rule = map.GetValueOrDefault(("service", service.Key));
            Add(rule?.LimitKiB ?? 0, service);
            var jobs = service.GroupBy(i => flows[i].Job).ToArray();
            double sum = 0;
            foreach (var job in jobs)
            {
                double factor = Math.Pow(2, Math.Clamp(flows[job.First()].Priority, -3, 3));
                double smart = job.Max(i => Math.Clamp(rarity(flows[i]), 1, 3));
                int count = job.Count();
                foreach (var i in job) weights[i] = factor * smart / count;
                // Normalize task priority within the service. Rarity is also allowed to
                // shift share between services, including when each has a single job.
                sum += factor;
            }
            foreach (int i in service) weights[i] *= (rule?.Weight ?? 1) / sum;
        }

        bool[] open = all.Select(_ => true).ToArray();
        while (true)
        {
            double increment = double.PositiveInfinity;
            Ceiling? limiting = null;
            foreach (var cap in ceilings)
            {
                double active = 0;
                foreach (var i in cap.Members) if (open[i]) active += weights[i];
                if (active <= 0 || cap.Capacity / active >= increment) continue;
                increment = cap.Capacity / active;
                limiting = cap;
            }
            if (limiting == null)
            {
                foreach (int i in all) if (open[i]) rates[i] = double.PositiveInfinity;
                break;
            }
            foreach (int i in all) if (open[i]) rates[i] += weights[i] * increment;
            foreach (var cap in ceilings)
            {
                foreach (int i in cap.Members) if (open[i]) cap.Capacity -= weights[i] * increment;
                cap.Capacity = Math.Max(0, cap.Capacity);
            }
            foreach (int i in limiting.Members) open[i] = false;
        }
        return all.Select(i => new Share(flows[i], rates[i], weights[i])).ToArray();
    }
}
