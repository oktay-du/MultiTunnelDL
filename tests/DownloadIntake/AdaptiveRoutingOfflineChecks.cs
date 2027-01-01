using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using MultiTunnelDL.Core;

internal static class AdaptiveRoutingOfflineChecks
{
    private const string PrimaryExit = "198.51.100.11";
    private const string NextExit = "198.51.100.12";
    private const string ReserveExit = "198.51.100.13";

    internal static async Task Run(string existingFolder)
    {
        var folder = new DirectoryInfo(Path.GetFullPath(existingFolder));
        if (!folder.Exists || folder.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidOperationException("The adaptive test requires an existing local folder.");
        string prefix = "mtdl-adaptive-" + Guid.NewGuid().ToString("N");
        string stateFile = Path.Combine(folder.FullName, "state.bin");
        string scratchFile = stateFile + ".tmp";
        if (File.Exists(stateFile) || File.Exists(scratchFile))
            throw new IOException("The adaptive test will not use an existing state.");
        Environment.SetEnvironmentVariable("MULTITUNNELDL_DATA", folder.FullName);
        if (Storage.Root != folder.FullName) throw new InvalidOperationException("Unexpected storage path.");

        var now = DateTimeOffset.UtcNow;
        var state = new State
        {
            TorrentTrackerDefaultsSeeded = true, TorrentTrackerExtraSourcesSeeded = true, ProbeScheduleMigrated = true,
            Settings = new() { Folder = folder.FullName, ProbeIntervalMinutes = 0, SpeedProbeIntervalMinutes = 0,
                IdleServiceProbeMinutes = 0, LauncherDownloadPool = false }
        };
        state.Profiles.AddRange([
            Route("setup-fail", 49170, PrimaryExit, 100_000_000), Route("fast", 49171, PrimaryExit, 40_000_000),
            Route("same-exit", 49172, PrimaryExit, 30_000_000), Route("next", 49173, NextExit, 15_000_000),
            Route("reserve", 49174, ReserveExit, 1_000_000) with { QuotaReserve = true }
        ]);
        const string quotaHost = "quota-fixture.invalid";
        const string capacityHost = "capacity-fixture.invalid";
        state.AdaptiveHostRules.Add(new(quotaHost, 0, 1, 8));
        state.AdaptiveHostCompletions.AddRange([new(quotaHost, PrimaryExit, now.AddMinutes(-1)),
            new(quotaHost, NextExit, now.AddMinutes(-1))]);

        var requests = new ConcurrentQueue<(string Route, string Case, DateTimeOffset At)>();
        var rateRequests = 0;
        var cancelEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelledHeaders = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelledBody = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var peersSending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var retrySending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseCapacity = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var capacityStalled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int activeCapacityPeers = 0;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        var token = deadline.Token;

        try
        {
            Storage.Save(state);
            await using var engine = new Engine(false, allowLocalTestProxy: true, offlineFixture: true,
                adaptiveRoutingFixture: new(Open, TimeSpan.FromMilliseconds(850)));

            var headers = await Queue("headers");
            await engine.RunUntilIdle(token);
            AssertFinished(headers.Id, "next");
            await cancelledHeaders.Task.WaitAsync(token);
            Assert(RouteTrace("headers") is ["fast", "next"], "Header timeout must retry on a different exit.");
            var headerJob = Job(headers.Id);
            var history = engine.JobDecision(headers.Id).History;
            Assert(history.Any(item => item.Code == "adaptive-route-retry" && item.Route == "setup-fail") &&
                history.Any(item => item.Code == "adaptive-startup-timeout" && item.Route == "fast") &&
                headerJob.AdaptiveTriedExits is [PrimaryExit], "Setup and content timeouts must be classified separately. " +
                string.Join(", ", history.Select(item => $"{item.Code}/{item.Route}")) +
                $" · exits {string.Join(", ", headerJob.AdaptiveTriedExits)}");
            Assert(Storage.Read().AdaptiveHostPauses.Count(item => item.Host == headers.Host && item.Exit == PrimaryExit) == 1 &&
                headerJob.TriedRoutes is ["setup-fail", "fast"], "A failed setup must only exclude the attempted route.");
            Console.WriteLine("Failed setup and stalled headers retried separately, with only the confirmed host request charging its exit.");

            var body = await Queue("body");
            await engine.RunUntilIdle(token);
            AssertFinished(body.Id, "next");
            await cancelledBody.Task.WaitAsync(token);
            Assert(RouteTrace("body") is ["fast", "next"], "Body startup timeout must skip the duplicate exit.");
            Console.WriteLine("A stalled first body read timed out and completed through a different confirmed exit.");

            var rate = await Queue("rate");
            await engine.RunUntilIdle(token);
            AssertFinished(rate.Id, "fast");
            var retry = requests.Where(item => item.Case == "rate").ToArray();
            Assert(retry is [{ Route: "fast" }, { Route: "fast" }] &&
                retry[1].At - retry[0].At >= TimeSpan.FromMilliseconds(950) && Job(rate.Id).AdaptiveRateLimitRetries == 1,
                "RunUntilIdle must stay alive across a short host cooldown and retry on the same exit.");
            var deferred = await Queue("long-rate");
            await engine.RunUntilIdle(token);
            Assert(Job(deferred.Id) is { Status: "Waiting", NotBefore: { } due } && due > DateTimeOffset.UtcNow.AddSeconds(30) &&
                RouteTrace("long-rate") is ["fast"], "A long provider cooldown must return a waiting job.");
            Console.WriteLine("The queue stayed active for short Retry-After, used the same route, and returned a waiting job for a longer hold.");

            var exhausted = await Queue("no-reserve");
            await engine.RunUntilIdle(token);
            Assert(Job(exhausted.Id).Status == "Error" && RouteTrace("no-reserve") is ["fast", "next"],
                "The reserve must not be unlocked by failed requests on regular routes.");
            var quota = await Queue("quota");
            await engine.RunUntilIdle(token);
            AssertFinished(quota.Id, "reserve");
            Assert(RouteTrace("quota") is ["reserve"], "Confirmed regular quotas must still unlock the reserve.");
            Console.WriteLine("Unsuccessful routes could not unlock the reserve, while confirmed host quotas still could.");

            var cancelled = await Queue("cancel");
            await cancelEntered.Task.WaitAsync(token);
            engine.JobAction(cancelled.Id, "pause");
            await engine.RunUntilIdle(token);
            Assert(Job(cancelled.Id).Status == "Paused" && RouteTrace("cancel") is ["fast"] &&
                !engine.JobDecision(cancelled.Id).History.Any(item => item.Code == "adaptive-startup-timeout"),
                "A user pause must not be reclassified as a startup timeout.");
            Console.WriteLine("A user pause cancelled the request without rotating the connection.");
            Assert(!engine.AdaptiveHostRules().Any(rule => rule.Parallel > 0),
                "An isolated timeout and successful retry must not teach a parallel limit.");

            var peerDrafts = await engine.PrepareDownloads(Enumerable.Range(1, 5)
                .Select(index => new DownloadInput($"https://{capacityHost}/{prefix}-peer-{index}.bin")), token);
            engine.QueuePreparedDownloads(peerDrafts, new string?[5], null, false, Enumerable.Repeat(true, 5).ToArray());
            await peersSending.Task.WaitAsync(token);
            Assert(engine.Snapshot().Jobs.Count(job => job.Host == capacityHost && job.Status == "Downloading" && job.LastRouteId == "fast") == 5,
                "The first five transfers must be active on the regular exit before the sixth starts.");

            var pending = await engine.PrepareDownloads([new($"https://{capacityHost}/{prefix}-blocked.bin")], token);
            engine.QueuePreparedDownloads(pending, [null], null, false, [true]);
            var blocked = engine.Snapshot().Jobs.Last();
            await retrySending.Task.WaitAsync(token);
            await capacityStalled.Task.WaitAsync(token);
            Assert(Job(blocked.Id) is { Status: "Downloading", LastRouteId: "next" } && !releaseCapacity.Task.IsCompleted,
                "Only one byte of the confirmed retry should have arrived.");
            var hostRule = Storage.Read().AdaptiveHostRules.SingleOrDefault(rule => rule.Host == capacityHost);
            Assert(hostRule is { Parallel: 5, BandwidthParallel: 0, Maximum: 0, Learned: true } &&
                engine.AdaptiveHostRules().Contains(hostRule),
                "Five active peers and a quick first byte on another exit must persist the parallel limit while the retry remains open.");
            releaseCapacity.SetResult();
            await engine.RunUntilIdle(token);
            var capacityDownloads = engine.Snapshot().Jobs.Where(job => job.Host == capacityHost).ToArray();
            Assert(capacityDownloads.Length == 6 && capacityDownloads.All(job => job.Status == "Finished" &&
                Path.GetFileName(job.File) == Path.GetFileName(new Uri(job.Url).AbsolutePath) &&
                File.ReadAllBytes(job.File).AsSpan().SequenceEqual("AB"u8)), "All six capacity transfers must complete byte-identically.");
            Console.WriteLine("Five concurrent transfers taught a parallel limit of five after a single confirmed retry byte.");

            async Task<DownloadItem> Queue(string name)
            {
                var downloadHost = name == "quota" ? quotaHost : name + "-fixture.invalid";
                var drafts = await engine.PrepareDownloads([new($"https://{downloadHost}/{prefix}-{name}.bin")], token);
                engine.QueuePreparedDownloads(drafts, [null], null, false, [true]);
                return engine.Snapshot().Jobs.Last();
            }

            DownloadItem Job(string id) => engine.Snapshot().Jobs.Single(job => job.Id == id);
            string[] RouteTrace(string name) => requests.Where(item => item.Case == name).Select(item => item.Route).ToArray();

            void AssertFinished(string id, string route)
            {
                var job = Job(id);
                Assert(job.Status == "Finished" && job.LastRouteId == route && File.ReadAllBytes(job.File).AsSpan().SequenceEqual("DATA"u8),
                    $"Expected a byte-identical download on {route}, got {job.Status} on {job.LastRouteId} ({job.Failure?.Code}).");
            }
        }
        finally
        {
            foreach (var job in Storage.Read().Jobs)
            {
                File.Delete(Path.Combine(folder.FullName, $".dna-{job.Id}.part"));
                if (Path.GetFileName(job.File).StartsWith(prefix, StringComparison.Ordinal))
                    File.Delete(Path.Combine(folder.FullName, Path.GetFileName(job.File)));
            }
            File.Delete(scratchFile);
            File.Delete(stateFile);
        }

        HttpMessageHandler Open(Profile profile)
        {
            if (profile.Id == "setup-fail") throw new IOException("Simulated transport startup failure.");
            return new ReplyHandler((request, ct) => Respond(profile, request, ct));
        }

        async Task<HttpResponseMessage> Respond(Profile profile, HttpRequestMessage request, CancellationToken ct)
        {
            var uri = request.RequestUri!;
            if (uri.Host == "api4.ipify.org")
                return new(HttpStatusCode.OK) { Content = new StringContent(profile.ExitAddress!) };
            if (uri.Host == capacityHost)
            {
                bool blocked = uri.AbsolutePath.EndsWith("-blocked.bin", StringComparison.Ordinal);
                if (!blocked)
                {
                    Assert(profile.Id == "fast", "Established peers must use the primary exit.");
                    return CapacityBody(request, new HeldBody(releaseCapacity.Task, () =>
                    {
                        if (Interlocked.Increment(ref activeCapacityPeers) == 5) peersSending.TrySetResult();
                    }));
                }
                if (profile.Id == "fast") return CapacityBody(request, new StalledBody(capacityStalled));
                Assert(profile.Id == "next", "The blocked transfer must retry on another exit.");
                return CapacityBody(request, new HeldBody(releaseCapacity.Task, () => retrySending.TrySetResult()));
            }
            var name = uri.Host == quotaHost ? "quota" : uri.Host.Replace("-fixture.invalid", "", StringComparison.Ordinal);
            requests.Enqueue((profile.Id, name, DateTimeOffset.UtcNow));
            if (name == "headers" && profile.Id == "fast")
            {
                try { await Task.Delay(Timeout.InfiniteTimeSpan, ct); }
                finally { cancelledHeaders.TrySetResult(); }
            }
            if (name == "cancel")
            {
                cancelEntered.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            }
            if (name == "long-rate" || name == "rate" && Interlocked.Increment(ref rateRequests) == 1)
            {
                var throttled = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                throttled.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(name == "long-rate" ? 120 : 1));
                return throttled;
            }
            if (name == "no-reserve") return new(HttpStatusCode.RequestTimeout);
            if (name == "body" && profile.Id == "fast")
            {
                var stalled = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new StalledBody(cancelledBody)) };
                stalled.Content.Headers.ContentLength = 4;
                return stalled;
            }
            return new(HttpStatusCode.OK) { RequestMessage = request, Content = new ByteArrayContent("DATA"u8.ToArray()) };
        }

        Profile Route(string id, int port, string exit, double bandwidth) => new(id, id, "http", $"http://127.0.0.1:{port}")
        {
            ExitAddress = exit, ExitCheckedAt = now, MeasuredDownload = bandwidth
        };
    }

    private sealed class ReplyHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            reply(request, cancellationToken);
    }

    private static HttpResponseMessage CapacityBody(HttpRequestMessage request, Stream stream)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request, Content = new StreamContent(stream) };
        response.Content.Headers.ContentLength = 2;
        return response;
    }

    private sealed class HeldBody(Task release, Action onHeld) : MemoryStream
    {
        private int reads;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            switch (reads++)
            {
                case 0:
                    buffer.Span[0] = (byte)'A';
                    return 1;
                case 1:
                    onHeld();
                    await release.WaitAsync(cancellationToken);
                    buffer.Span[0] = (byte)'B';
                    return 1;
                default:
                    return 0;
            }
        }
    }

    private sealed class StalledBody(TaskCompletionSource cancelled) : MemoryStream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            try { await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken); }
            finally { cancelled.TrySetResult(); }
            throw new InvalidOperationException("The stalled stream should have been cancelled.");
        }
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
