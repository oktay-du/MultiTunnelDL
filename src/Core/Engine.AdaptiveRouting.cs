namespace MultiTunnelDL.Core;

public sealed record HosterLimitRule(string Host, int Parallel, int Maximum, int Hours, int BandwidthParallel = 0, bool Learned = false);
public enum HosterSignal { Unknown, Startup, Bandwidth }
public sealed record HosterLimitEvidence(string Host, string Exit, DateTimeOffset ObservedAt, string Signal,
    int Concurrent, int InOneHour, int InEightHours, int InTwentyFourHours, HosterSignal Kind = HosterSignal.Unknown,
    int OtherRequests = 0, double ReferenceRate = 0);
public sealed record HosterQuotaObservation(string Host, string Exit, DateTimeOffset SeenAt, DateTimeOffset DueAt,
    int Maximum, int Hours, bool Recovered = false);
public sealed record HosterExitCompletion(string Host, string Exit, DateTimeOffset At, double BytesPerSecond = 0);
public sealed record HosterExitPause(string Host, string Exit, DateTimeOffset Until);
public sealed record HosterExitUsage(string Host, string Exit, int Completed, DateTimeOffset First, DateTimeOffset Last,
    DateTimeOffset? AvailableAt);
public sealed record AdaptiveReserveRoute(string Id, string Name, string? Source, bool Reserve);

internal sealed record AdaptiveRoutingFixture(Func<Profile, HttpMessageHandler> Open, TimeSpan StartupTimeout);

public sealed partial class Engine
{
    private const int MaxAdaptiveRouteChanges = 3;
    private static readonly TimeSpan AdaptiveStartup = TimeSpan.FromSeconds(25);
    private static bool AdaptiveGuest(DownloadItem job) => job.Kind == "http" && !job.PublicMovie && job.AccountName is null &&
        job.Plugin is null && job.Builtin is null && !IsOverlayHost(job.Host) && !LocalHttp(job);

    private bool AdaptiveTask(DownloadItem job) => state.Settings.AutomaticIpSwitches && job.AdaptiveRouting && job.RequiredRoute is null &&
        job.AppliedHosterRule is null && AdaptiveGuest(job);

    public bool AutomaticIpSwitches()
    {
        lock (gate) return state.Settings.AutomaticIpSwitches;
    }

    public void SetAutomaticIpSwitches(bool enabled)
    {
        lock (gate)
        {
            if (state.Settings.AutomaticIpSwitches == enabled) return;
            var waiting = enabled ? [] : state.Jobs.Where(job => job.Status == "Waiting" &&
                (job.CountryRetryActive || job.AdaptiveRouting && job.TriedRoutes.Length > 0)).ToArray();
            state.Settings.AutomaticIpSwitches = enabled;
            foreach (var job in waiting) job.Status = "Paused";
            try { Storage.Save(state); }
            catch
            {
                state.Settings.AutomaticIpSwitches = !enabled;
                foreach (var job in waiting) job.Status = "Waiting";
                throw;
            }
            foreach (var job in waiting) individualStarts.Remove(job.Id);
        }
    }

    public HosterLimitRule[] AdaptiveHostRules()
    {
        lock (gate) return state.AdaptiveHostRules.OrderBy(rule => rule.Host).ToArray();
    }

    public HosterLimitEvidence[] AdaptiveHostSuggestions()
    {
        lock (gate) return state.AdaptiveHostSuggestions.OrderByDescending(item => item.ObservedAt).ToArray();
    }

    public AdaptiveReserveRoute[] AdaptiveReserveRoutes()
    {
        lock (gate) return DownloadCandidates().OfType<Profile>().Where(profile => profile.Enabled && profile.Type != "tor")
            .Select(profile => new AdaptiveReserveRoute(profile.Id, profile.Name, profile.SourceName, IsQuotaReserve(profile))).ToArray();
    }

    public void SetAdaptiveReserve(string[] reserveIds)
    {
        lock (gate)
        {
            var available = AdaptiveReserveRoutes().Select(item => item.Id).ToHashSet();
            var previous = state.Profiles.Where(profile => available.Contains(profile.Id))
                .Select(profile => (Profile: profile, profile.QuotaReserve, profile.ExplicitQuotaReserve)).ToArray();
            foreach (var (profile, _, _) in previous)
            {
                profile.QuotaReserve = reserveIds.Contains(profile.Id);
                profile.ExplicitQuotaReserve = true;
            }
            try { Storage.Save(state); }
            catch
            {
                foreach (var (profile, saved, explicitReserve) in previous)
                    (profile.QuotaReserve, profile.ExplicitQuotaReserve) = (saved, explicitReserve);
                throw;
            }
        }
    }

    public void SaveAdaptiveHostRule(string host, int parallel, int maximum, int hours, int bandwidthParallel = 0)
    {
        host = UsageHost(host.Trim());
        if (Uri.CheckHostName(host) == UriHostNameType.Unknown ||
            parallel is < 0 or > 100 || bandwidthParallel is < 0 or > 100 || maximum is < 0 or > 10000 || hours is < 1 or > 24)
            throw new FormatException(I18n.Diagnostic("Select valid host, 0–100 parallels and 0–10000 downloads each 1–24 hours.", "c3da9cc0896f"));
        lock (gate)
        {
            var previousRules = state.AdaptiveHostRules;
            var previousSuggestions = state.AdaptiveHostSuggestions;
            state.AdaptiveHostRules = previousRules.Where(rule => rule.Host != host).ToList();
            state.AdaptiveHostSuggestions = previousSuggestions.Where(item => item.Host != host).ToList();
            if (parallel > 0 || maximum > 0 || bandwidthParallel > 0)
                state.AdaptiveHostRules.Add(new(host, parallel, maximum, hours, bandwidthParallel));
            try { Storage.Save(state); }
            catch
            {
                state.AdaptiveHostRules = previousRules;
                state.AdaptiveHostSuggestions = previousSuggestions;
                throw;
            }
        }
    }

    public void DismissAdaptiveHostSuggestion(string host)
    {
        lock (gate)
        {
            var previous = state.AdaptiveHostSuggestions;
            state.AdaptiveHostSuggestions = previous.Where(item => item.Host != host).ToList();
            try { Storage.Save(state); }
            catch { state.AdaptiveHostSuggestions = previous; throw; }
        }
    }

    public HosterExitUsage[] AdaptiveHostUsage(string host)
    {
        lock (gate)
        {
            host = UsageHost(host.Trim());
            var now = DateTimeOffset.UtcNow;
            var rule = state.AdaptiveHostRules.Find(item => item.Host == host);
            return state.AdaptiveHostCompletions.Where(item => item.Host == host && item.At > now.AddHours(-(rule?.Hours ?? 24)))
                .GroupBy(item => item.Exit).Select(group => new HosterExitUsage(host, group.Key, group.Count(),
                    group.Min(item => item.At), group.Max(item => item.At), AdaptiveAvailableAt(host, group.Key, now))).ToArray();
        }
    }

    internal static DateTimeOffset? HosterQuotaUntil(IEnumerable<DateTimeOffset> completions, int maximum,
        int hours, DateTimeOffset now)
    {
        if (maximum == 0) return null;
        return completions.Where(at => at > now.AddHours(-hours)).OrderDescending().Skip(maximum - 1)
            .Select(at => (DateTimeOffset?)at.AddHours(hours)).FirstOrDefault();
    }

    private DateTimeOffset? AdaptiveQuotaUntil(string host, string? exit, DateTimeOffset now, int reservations = 0)
    {
        if (exit is null || state.AdaptiveHostRules.Find(rule => rule.Host == host) is not { Maximum: > 0 } rule) return null;
        if (reservations >= rule.Maximum) return now.AddSeconds(1);
        return HosterQuotaUntil(state.AdaptiveHostCompletions.Where(item => item.Host == host && item.Exit == exit)
            .Select(item => item.At), rule.Maximum - reservations, rule.Hours, now);
    }

    private DateTimeOffset? AdaptivePauseUntil(string host, string? exit, DateTimeOffset now) =>
        state.AdaptiveHostPauses.FirstOrDefault(item => item.Host == host && item.Exit == exit && item.Until > now)?.Until;

    private DateTimeOffset? AdaptiveAvailableAt(string host, string? exit, DateTimeOffset now, int reservations = 0)
    {
        var quota = AdaptiveQuotaUntil(host, exit, now, reservations);
        var pause = AdaptivePauseUntil(host, exit, now);
        return quota is null || pause > quota ? pause : quota;
    }

    private IEnumerable<Profile> AdaptiveRouteOrder(DownloadItem job, IEnumerable<Profile?> candidates, DateTimeOffset now)
    {
        var host = UsageHost(UsageHostFor(job));
        var eligible = job with { TriedRoutes = [] };
        var profiles = candidates.OfType<Profile>().Where(profile => profile.Type != "tor" && Suitable(eligible, profile)).ToArray();
        var normal = profiles.Where(profile => !IsQuotaReserve(profile)).ToArray();
        bool reserveAllowed = normal.All(profile => AdaptiveQuotaUntil(host, UsageExit(profile), now) is not null);
        return (reserveAllowed ? profiles : normal)
            .Where(profile => !job.TriedRoutes.Contains(profile.Id) &&
                (UsageExit(profile) is not string ip || !job.AdaptiveTriedExits.Contains(ip)))
            .OrderBy(IsQuotaReserve)
            .ThenByDescending(RouteQuality)
            .ThenByDescending(profile => profile.Id == job.AdaptiveInitialRoute && job.TriedRoutes.Length == 0)
            .ThenBy(profile => profile.Latency ?? int.MaxValue);
    }

    private static bool IsQuotaReserve(Profile profile) => profile.QuotaReserve &&
        (profile.ExplicitQuotaReserve || profile.FreeTier is null);

    private void AdaptiveCompletion(DownloadItem job, Transfer transfer)
    {
        if (!AdaptiveTask(job) || transfer.ExitAddress is not string exit) return;
        var now = DateTimeOffset.UtcNow;
        var host = UsageHost(transfer.Host);
        state.AdaptiveHostCompletions.RemoveAll(item => item.At <= now.AddHours(-24));
        double rate = 0;
        if (transfer.AdaptiveRequestStarted is long started && job.Bytes - transfer.AdaptiveBaseBytes >= 256 * 1024)
            rate = (job.Bytes - transfer.AdaptiveBaseBytes) /
                Math.Max(.25, System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalSeconds);
        if (job.AdaptiveEvidence is { } evidence && evidence.Exit != exit)
        {
            ConfirmAdaptivePressure(job, transfer, rate, finished: true);
            if (evidence.Kind == HosterSignal.Startup && evidence.Concurrent == 0 && evidence.OtherRequests == 0)
                RecordQuotaExhaustion(evidence);
            if (job.AdaptiveEvidence is not null && (evidence.Concurrent > 0 || evidence.InTwentyFourHours > 0) &&
                !state.AdaptiveHostSuggestions.Any(item => item.Host == host) &&
                !state.AdaptiveHostRules.Any(rule => rule.Host == host && rule.Maximum > 0))
                state.AdaptiveHostSuggestions.Add(evidence);
            job.AdaptiveEvidence = null;
        }
        state.AdaptiveHostCompletions.Add(new(host, exit, now, rate));
        foreach (var peer in AdaptivePeers(transfer, now).Where(peer => peer.AdaptiveConcurrentAtRequest > 0 &&
            peer.AdaptiveRequestStarted is long start && peer.AdaptiveFirstPayload is long first &&
            System.Diagnostics.Stopwatch.GetElapsedTime(start, first).TotalSeconds is >= 8 and <= 25 &&
            System.Diagnostics.Stopwatch.GetElapsedTime(first) < TimeSpan.FromSeconds(2)))
            LearnHosterRule(host, parallel: peer.AdaptiveConcurrentAtRequest);
    }

    private async Task WatchAdaptiveStartup(DownloadItem job, Transfer transfer, CancellationToken stop)
    {
        try { await Task.Delay(adaptiveRoutingFixture?.StartupTimeout ?? AdaptiveStartup, stop); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }

        lock (gate)
        {
            if (stop.IsCancellationRequested || transfer.Cancellation.IsCancellationRequested ||
                !AdaptiveTask(job) || !transfer.AdaptiveFirstPayloadPending) return;
            transfer.AdaptiveSignal = "The hoster did not provide file data within the start time limit.";
            transfer.AdaptiveSignalKind = HosterSignal.Startup;
            transfer.AdaptiveObservedConcurrent = AdaptivePeers(transfer, DateTimeOffset.UtcNow).Count();
            transfer.Cancellation.Cancel();
        }
    }

    private bool QueueAdaptiveRetry(DownloadItem job, Transfer transfer, string signal)
    {
        if (!AdaptiveTask(job) || job.TriedRoutes.Length >= MaxAdaptiveRouteChanges || lifetime.IsCancellationRequested) return false;
        var now = DateTimeOffset.UtcNow;
        var exit = transfer.AdaptiveRequestStarted is null ? null : transfer.ExitAddress;
        var preview = job with { TriedRoutes = [.. job.TriedRoutes, transfer.ProfileId],
            AdaptiveTriedExits = exit is null ? job.AdaptiveTriedExits : [.. job.AdaptiveTriedExits, exit] };
        if (!AdaptiveRouteOrder(preview, DownloadCandidates(), now).Any()) return false;
        job.TriedRoutes = preview.TriedRoutes;
        job.AdaptiveTriedExits = preview.AdaptiveTriedExits;
        if (exit is null)
        {
            RecordDecision(job, "adaptive-route-retry", "The route was not operational before being called up and another permitted tunnel is being checked.", transfer.ProfileId);
            return true;
        }
        var host = UsageHost(transfer.Host);
        var completed = state.AdaptiveHostCompletions.Where(item => item.Host == host && item.Exit == exit &&
            item.At > now.AddHours(-24)).ToArray();
        int concurrent = transfer.AdaptiveObservedConcurrent ?? AdaptivePeers(transfer, now).Count();
        int otherRequests = Math.Max(transfer.AdaptiveConcurrentAtRequest, running.Values.Count(item =>
            item != transfer && item.ExitAddress == exit && UsageHost(item.Host) == host && item.AdaptiveRequestStarted is not null));
        var kind = transfer.AdaptiveSignalKind == HosterSignal.Unknown && transfer.AdaptiveRequestStarted is not null &&
            transfer.AdaptiveLastPayload is null ? HosterSignal.Startup : transfer.AdaptiveSignalKind;
        state.AdaptiveHostPauses.RemoveAll(item => item.Until <= now || item.Host == host && item.Exit == exit);
        state.AdaptiveHostPauses.Add(new(host, exit, now.AddSeconds(90)));
        job.AdaptiveEvidence = new(host, exit, now, signal, concurrent, completed.Count(item => item.At > now.AddHours(-1)),
            completed.Count(item => item.At > now.AddHours(-8)), completed.Length, kind, otherRequests, transfer.AdaptiveReferenceRate);
        RecordDecision(job, "adaptive-retry", "The order is waiting for another confirmed initial IP.", transfer.ProfileId);
        return true;
    }

    private void ObserveAdaptiveRate(DownloadItem job, Transfer transfer, double rate, long sampledAt)
    {
        var now = DateTimeOffset.UtcNow;
        if (transfer.AdaptiveFirstPayload is not long first || transfer.Pacer.Active) return;
        if (job.AdaptiveTriedExits.Length > 0)
        {
            if (job.AdaptiveEvidence is { Kind: HosterSignal.Bandwidth } &&
                System.Diagnostics.Stopwatch.GetElapsedTime(first, sampledAt) >= TimeSpan.FromSeconds(10))
                ConfirmAdaptivePressure(job, transfer, rate, finished: false);
            return;
        }
        if (System.Diagnostics.Stopwatch.GetElapsedTime(first, sampledAt) < TimeSpan.FromSeconds(10)) return;
        var reference = HosterBandwidthReference(AdaptivePeers(transfer, now)
            .Where(peer => !peer.Pacer.Active).Select(peer => peer.AdaptiveSampleRate), rate);
        bool slow = reference > 0;
        transfer.SlowSamples = slow ? transfer.SlowSamples + 1 : 0;
        if (transfer.SlowSamples < 3 || transfer.ExitAddress is not string exit ||
            !AdaptiveRouteOrder(job with { AdaptiveTriedExits = [.. job.AdaptiveTriedExits, exit], TriedRoutes = [.. job.TriedRoutes, transfer.ProfileId] },
                DownloadCandidates(), now).Any()) return;
        transfer.AdaptiveSignal = "Continued throughput dip";
        transfer.AdaptiveSignalKind = HosterSignal.Bandwidth;
        transfer.AdaptiveObservedConcurrent = AdaptivePeers(transfer, now).Count();
        transfer.AdaptiveReferenceRate = reference;
        transfer.Cancellation.Cancel();
    }

    internal static double HosterBandwidthReference(IEnumerable<double> peerRates, double rate)
    {
        var active = peerRates.Where(value => value >= 128 * 1024).Order().ToArray();
        if (active.Length < 2) return 0;
        double median = active[active.Length / 2];
        return rate < median * .25 ? median : 0;
    }

    private IEnumerable<Transfer> AdaptivePeers(Transfer transfer, DateTimeOffset now) =>
        running.Values.Where(item => item != transfer && transfer.ExitAddress is not null && item.ExitAddress == transfer.ExitAddress &&
            UsageHost(item.Host) == UsageHost(transfer.Host) && item.AdaptiveLastPayload is DateTimeOffset latest && latest > now.AddSeconds(-30));

    private void ObserveAdaptivePayload(DownloadItem job, Transfer transfer)
    {
        var now = DateTimeOffset.UtcNow;
        transfer.AdaptiveLastPayload = now;
        if (!transfer.AdaptiveFirstPayloadPending) return;
        transfer.AdaptiveFirstPayloadPending = false;
        transfer.AdaptiveFirstPayload = System.Diagnostics.Stopwatch.GetTimestamp();
        if (!AdaptiveTask(job) || transfer.ExitAddress is not string exit || transfer.AdaptiveRequestStarted is not long started) return;
        var host = UsageHost(transfer.Host);
        double seconds = System.Diagnostics.Stopwatch.GetElapsedTime(started, transfer.AdaptiveFirstPayload.Value).TotalSeconds;
        if (job.AdaptiveTriedExits.Length == 0 && seconds is >= 8 and <= 25 && transfer.AdaptiveConcurrentAtRequest > 0 &&
            state.AdaptiveHostCompletions.Any(item => item.Host == host && item.Exit == exit && item.At > now.AddSeconds(-2)))
            LearnHosterRule(host, parallel: transfer.AdaptiveConcurrentAtRequest);
        if (seconds <= 8)
        {
            if (job.AdaptiveEvidence is { Kind: HosterSignal.Startup })
                ConfirmAdaptivePressure(job, transfer, rate: 0, finished: false);
            ConfirmQuotaRecovery(host, exit, now);
        }
    }

    internal static bool HosterPressureConfirmed(HosterLimitEvidence evidence, double secondsToFirstByte, double retryRate) =>
        evidence.Concurrent > 0 && secondsToFirstByte <= 8 &&
        (evidence.Kind == HosterSignal.Startup ||
            evidence.Kind == HosterSignal.Bandwidth && evidence.ReferenceRate > 0 && retryRate >= evidence.ReferenceRate * .6);

    private void ConfirmAdaptivePressure(DownloadItem job, Transfer transfer, double rate, bool finished)
    {
        if (job.AdaptiveEvidence is not { } proof || transfer.ExitAddress is not string exit || exit == proof.Exit ||
            transfer.AdaptiveFirstPayload is not long first || transfer.AdaptiveRequestStarted is not long started ||
            (!finished && proof.Kind == HosterSignal.Bandwidth && Interlocked.Read(ref transfer.AdaptivePayloadBytes) < 256 * 1024) ||
            !HosterPressureConfirmed(proof, System.Diagnostics.Stopwatch.GetElapsedTime(started, first).TotalSeconds, rate)) return;
        bool learned = proof.Kind == HosterSignal.Bandwidth
            ? LearnHosterRule(proof.Host, bandwidth: proof.Concurrent)
            : LearnHosterRule(proof.Host, parallel: proof.Concurrent);
        if (learned) job.AdaptiveEvidence = null;
    }

    private void RecordQuotaExhaustion(HosterLimitEvidence evidence)
    {
        var records = state.AdaptiveQuotaObservations;
        records.RemoveAll(item => item.SeenAt < DateTimeOffset.UtcNow.AddDays(-7));
        var completed = state.AdaptiveHostCompletions.Where(item => item.Host == evidence.Host && item.Exit == evidence.Exit &&
            item.At <= evidence.ObservedAt).Select(item => item.At).ToArray();
        foreach (int hours in new[] { 1, 8, 24 })
        {
            var within = completed.Where(at => at > evidence.ObservedAt.AddHours(-hours)).ToArray();
            if (within.Length == 0) continue;
            var due = within.Min().AddHours(hours);
            if (due - evidence.ObservedAt <= TimeSpan.FromMinutes(5) &&
                !records.Any(item => item.Host == evidence.Host && item.Exit == evidence.Exit && item.DueAt == due && item.Hours == hours))
                records.Add(new(evidence.Host, evidence.Exit, evidence.ObservedAt, due, within.Length, hours));
        }
    }

    private void ConfirmQuotaRecovery(string host, string exit, DateTimeOffset now)
    {
        var records = state.AdaptiveQuotaObservations;
        var matching = records.Where(item => !item.Recovered && item.Host == host && item.Exit == exit &&
            now >= item.DueAt && now <= item.DueAt.AddMinutes(3)).ToArray();
        if (matching.Length != 1) return;
        var observation = matching[0];
        records[records.IndexOf(observation)] = observation with { Recovered = true };
        if (records.Count(item => item.Recovered && item.Host == host && item.Hours == observation.Hours &&
            item.Maximum == observation.Maximum) >= 2)
            LearnHosterRule(host, maximum: observation.Maximum, hours: observation.Hours);
    }

    private bool LearnHosterRule(string host, int parallel = 0, int bandwidth = 0, int maximum = 0, int hours = 1)
    {
        var old = state.AdaptiveHostRules.Find(rule => rule.Host == host);
        if (old is { Learned: false }) return false;
        var current = old ?? new HosterLimitRule(host, 0, 0, 1, Learned: true);
        var learned = current with
        {
            Parallel = Tighter(current.Parallel, parallel),
            BandwidthParallel = Tighter(current.BandwidthParallel, bandwidth),
            Maximum = maximum > 0 ? maximum : current.Maximum,
            Hours = maximum > 0 ? hours : current.Hours
        };
        if (learned == old) return true;
        var previous = state.AdaptiveHostRules;
        state.AdaptiveHostRules = [.. previous.Where(rule => rule.Host != host), learned];
        try { Storage.Save(state); return true; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { state.AdaptiveHostRules = previous; return false; }

        static int Tighter(int known, int observed) => observed > 0 ? known > 0 ? Math.Min(known, observed) : observed : known;
    }

    private async Task<Dispatch> ConfirmAdaptiveExit(DownloadItem job, Transfer transfer, Profile profile,
        Lease lease, Transport transport, CancellationToken token)
    {
        string? address;
        string? cached;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        DateTimeOffset cachedAt;
        lock (gate)
        {
            cachedAt = lease.AdaptiveExitCheckedAt;
            cached = cachedAt >= DateTimeOffset.UtcNow.AddMinutes(-2) && job.AdaptiveTriedExits.Length == 0 ? lease.AdaptiveExit : null;
        }
        try
        {
            address = allowLocalTestProxy && adaptiveRoutingFixture is null ? RecentExit(profile) :
                cached ?? await ReadIntakeExit(transport, deadline.Token);
        }
        catch (Exception error) when (!token.IsCancellationRequested && ProbeError(error)) { address = null; }
        token.ThrowIfCancellationRequested();
        lock (gate)
        {
            var exit = NormalizeUsageExit(address);
            transfer.ExitAddress = exit;
            var now = DateTimeOffset.UtcNow;
            transfer.ExitObservation = !allowLocalTestProxy && exit is not null ? new(exit, cached is null ? now : cachedAt, cached is not null) : null;
            if (cached is null)
            {
                profile.ExitAddress = lease.AdaptiveExit = exit;
                profile.ExitCheckedAt = lease.AdaptiveExitCheckedAt = now;
            }
            if (exit is null || job.AdaptiveTriedExits.Contains(exit))
            {
                bool canRetry = job.TriedRoutes.Length < MaxAdaptiveRouteChanges;
                job.TriedRoutes = [.. job.TriedRoutes, transfer.ProfileId];
                return new("adaptive-exit-unconfirmed", "This tunnel does not provide a new confirmed source IP.", profile,
                    RetryAt: canRetry && AdaptiveRouteOrder(job, DownloadCandidates(), now).Any() ? now.AddSeconds(1) : null);
            }
            int held = running.Values.Count(item => item != transfer && UsageHost(item.Host) == UsageHost(transfer.Host) &&
                (item.ExitAddress == exit || item.ProfileId == transfer.ProfileId));
            var next = AdaptiveAvailableAt(UsageHost(transfer.Host), exit, now, held);
            if (next is not null || held >= transfer.RouteLimit)
                return new("adaptive-exit-wait", "A free hoster place on this IP is awaited.", profile, held,
                    now.AddSeconds(1));
            return new("ready", "", profile);
        }
    }
}
