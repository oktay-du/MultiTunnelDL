using System.Net;
using System.Net.Sockets;
using System.Text;
using MultiTunnelDL.Core;

internal static class AdaptiveRoutingChecks
{
    internal static async Task Run(string root)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(43));
        var token = deadline.Token;
        var now = DateTimeOffset.UtcNow;
        Check(Engine.HosterQuotaUntil([now.AddHours(-8), now.AddHours(-5), now.AddHours(-3), now.AddHours(-1)], 3, 8, now)
            == now.AddHours(3), "Rolling quota releases at the oldest counted completion plus the window");
        Check(Engine.HosterQuotaUntil([now.AddHours(-1)], 1, 1, now) is null &&
            Engine.HosterQuotaUntil([now.AddHours(-23)], 1, 24, now) == now.AddHours(1), "Window boundaries and 24-hour quotas");
        double speed = 25 * 1024 * 1024;
        var normal = Enumerable.Repeat(speed, 5).ToArray();
        var bandwidth = new HosterLimitEvidence("fixture.invalid", "198.51.100.1", now, "bandwidth", 5, 0, 0, 0,
            HosterSignal.Bandwidth, ReferenceRate: speed);
        Check(Engine.HosterBandwidthReference(normal, speed) == 0 &&
            Engine.HosterBandwidthReference(normal, 1024 * 1024) == speed &&
            Engine.HosterBandwidthReference([speed], 1024 * 1024) == 0, "Only a sustained peer-rate contrast can indicate bandwidth pressure");
        Check(!Engine.HosterPressureConfirmed(bandwidth, 1, 1024 * 1024) &&
            Engine.HosterPressureConfirmed(bandwidth, 1, speed) &&
            !Engine.HosterPressureConfirmed(bandwidth with { Concurrent = 0, Kind = HosterSignal.Startup }, 1, speed),
            "Retry performance confirms bandwidth pressure, and an idle timeout alone cannot prove a parallel limit");

        const string hostname = "adaptive.invalid";
        using var fast = Listen();
        using var next = Listen();
        using var reserve = Listen();
        var state = new State
        {
            TorrentTrackerDefaultsSeeded = true, TorrentTrackerExtraSourcesSeeded = true, ProbeScheduleMigrated = true,
            Settings = new() { Folder = Path.Combine(root, "adaptive"), ProbeIntervalMinutes = 0,
                SpeedProbeIntervalMinutes = 0, IdleServiceProbeMinutes = 0 }
        };
        state.Profiles.Add(ProfileFor("fast", fast, "198.51.100.11", 1000));
        state.Profiles.Add(ProfileFor("same-exit", fast, "198.51.100.11", 900));
        state.Profiles.Add(ProfileFor("next", next, "198.51.100.12", 500));
        state.Profiles.Add(ProfileFor("reserve", reserve, "198.51.100.13", 10) with { QuotaReserve = true });
        state.AdaptiveHostCompletions.Add(new(hostname, "198.51.100.11", now.AddMinutes(-12)));
        const string windowHost = "adaptive-window.invalid";
        state.AdaptiveQuotaObservations.Add(new(windowHost, "198.51.100.12", now.AddDays(-1).AddMinutes(-2),
            now.AddDays(-1), 1, 24, Recovered: true));
        state.AdaptiveQuotaObservations.Add(new(windowHost, "198.51.100.11", now.AddMinutes(-2), now, 1, 24));
        Storage.Save(state);
        await using var engine = new Engine(false, allowLocalTestProxy: true);

        var stalled = Reply(fast, "/retry.bin", stall: true);
        var retrieved = Reply(next, "/retry.bin");
        await Queue("/retry.bin", "fast");
        await engine.RunUntilIdle(token);
        await Task.WhenAll(stalled, retrieved);
        Check(engine.Snapshot().Jobs.Single() is { Status: "Finished", LastRouteId: "next", RequiredRoute: null },
            "First request is cancelled on a body timeout and rescheduled on a different IP");
        Check(engine.AdaptiveHostSuggestions() is [{ Host: hostname, Exit: "198.51.100.11", InOneHour: 1 }] &&
            Storage.Read().AdaptiveHostPauses.Any(item => item.Host == hostname && item.Exit == "198.51.100.11"),
            "Signal and earlier per-IP usage are persisted only as a suggestion after successful retry");
        Check(!reserve.Pending(), "A timeout alone does not consume reserve exits");

        engine.SaveAdaptiveHostRule(hostname, 0, 1, 8);
        Check(engine.AdaptiveHostUsage(hostname).Count(item => item.AvailableAt > now) == 2, "Both regular exits are at the 8-hour quota");
        var reserveTransfer = Reply(reserve, "/reserve.bin");
        await Queue("/reserve.bin", "reserve");
        await engine.RunUntilIdle(token);
        await reserveTransfer;
        Check(engine.Snapshot().Jobs.Last() is { Status: "Finished", LastRouteId: "reserve" } &&
            Storage.Read().AdaptiveHostRules is [{ Hours: 8, Maximum: 1 }], "Only confirmed quotas release the reserve");

        var throttled = Reply(fast, "/429.bin", retryAfter: true);
        await Queue("/429.bin", "fast", "adaptive-rate.invalid");
        engine.Queue(true);
        await throttled;
        var waitStarted = System.Diagnostics.Stopwatch.StartNew();
        await Reply(fast, "/429.bin");
        await engine.RunUntilIdle(token);
        Check(waitStarted.Elapsed >= TimeSpan.FromMilliseconds(800) &&
            engine.Snapshot().Jobs.Last() is { Status: "Finished", LastRouteId: "fast", AdaptiveRateLimitRetries: 1 } && !next.Pending(),
            "An explicit Retry-After is respected for the whole host and does not rotate to the other IP");
        var recovered = Reply(fast, "/recovered.bin");
        await Queue("/recovered.bin", "fast", windowHost);
        await engine.RunUntilIdle(token);
        await recovered;
        Check(Storage.Read().AdaptiveHostRules.Any(rule => rule.Host == windowHost && rule is { Maximum: 1, Hours: 24, Learned: true, Parallel: 0 }),
            "Consistent recovery across two 24-hour observations learns a time rule");
        engine.SetAutomaticIpSwitches(false);
        Check(!engine.AutomaticIpSwitches() && !Storage.Read().Settings.AutomaticIpSwitches &&
            engine.Snapshot().Jobs.Last() is { Status: "Finished", LastRouteId: "fast" }, "The master switch persists without changing a completed route");

        async Task Queue(string path, string expected, string host = hostname)
        {
            var drafts = await engine.PrepareDownloads([new($"http://{host}{path}")], token);
            var plan = engine.PlanDownloads(drafts, adaptive: true);
            Check(plan.Single().SuggestedRoute is null && plan.Single().Routes.Any(route => route.Id == expected),
                "Adaptive jobs do not receive a route suggestion before actual dispatch");
            engine.QueuePreparedDownloads(drafts, [null], null, false, [true]);
        }

        async Task Reply(TcpListener listener, string path, bool stall = false, bool retryAfter = false)
        {
            using var connection = await listener.AcceptTcpClientAsync(token);
            using var stream = connection.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
            var request = await reader.ReadLineAsync(token);
            Check(request?.Contains(path, StringComparison.Ordinal) == true, "Mock proxy received the intended file request");
            while (await reader.ReadLineAsync(token) is { Length: > 0 }) { }
            if (retryAfter)
            {
                await stream.WriteAsync("HTTP/1.1 429 Too Many Requests\r\nRetry-After: 1\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(), token);
                return;
            }
            await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 4\r\nConnection: close\r\n\r\n"u8.ToArray(), token);
            if (stall)
            {
                var closed = await stream.ReadAsync(new byte[1], token);
                Check(closed == 0, "The stalled connection was closed by the downloader");
            }
            else await stream.WriteAsync("DATA"u8.ToArray(), token);
        }

        Profile ProfileFor(string id, TcpListener listener, string ip, double speed) =>
            new(id, id, "http", $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}")
            { ExitAddress = ip, ExitCheckedAt = now, MeasuredDownload = speed };
    }

    internal static async Task CheckCapacity(string root)
    {
        const string host = "capacity.invalid";
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(75));
        var token = deadline.Token;
        using var original = Listen();
        using var alternate = Listen();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var retryReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finishRetry = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstConnections = ServeOriginal();
        var nextConnection = ServeRetry();
        var state = new State
        {
            TorrentTrackerDefaultsSeeded = true, TorrentTrackerExtraSourcesSeeded = true, ProbeScheduleMigrated = true,
            Settings = new() { Folder = Path.Combine(root, "capacity"), Parallel = 6, ProbeIntervalMinutes = 0,
                SpeedProbeIntervalMinutes = 0, IdleServiceProbeMinutes = 0 }
        };
        state.Profiles.Add(Route("fast", original, "198.51.100.11", 1000));
        state.Profiles.Add(Route("next", alternate, "198.51.100.12", 500));
        Storage.Save(state);
        await using var engine = new Engine(false, allowLocalTestProxy: true);
        var inputs = Enumerable.Range(1, 6).Select(i => new DownloadInput($"http://{host}/file-{i}.bin")).ToArray();
        var drafts = await engine.PrepareDownloads(inputs, token);
        engine.QueuePreparedDownloads(drafts, new string?[6], null, false, Enumerable.Repeat(true, 6).ToArray());
        engine.Queue(true);
        await retryReady.Task.WaitAsync(token);
        while (!engine.AdaptiveHostRules().Any(rule => rule.Host == host && rule is { Parallel: 5, Maximum: 0, Learned: true }))
            await Task.Delay(150, token);
        Check(engine.Snapshot().Jobs.Single(job => job.Url.EndsWith("file-6.bin")) is { Status: "Downloading", LastRouteId: "next" } &&
            Storage.Read().AdaptiveHostRules.Any(rule => rule.Host == host && rule.Parallel == 5),
            "The alternate retry remains active while the parallel rule is saved");
        engine.SetAutomaticIpSwitches(false);
        finishRetry.TrySetResult();
        release.TrySetResult();
        await Task.WhenAll(firstConnections, nextConnection);
        await engine.RunUntilIdle(token);
        Check(engine.Snapshot().Jobs.All(job => job.Status == "Finished"), "Toggling off keeps active connections intact");

        async Task ServeOriginal()
        {
            var sessions = new List<Task>();
            for (int i = 0; i < 6; i++)
                sessions.Add(Respond(await original.AcceptTcpClientAsync(token)));
            await Task.WhenAll(sessions);
        }

        async Task Respond(TcpClient client)
        {
            using (client)
            using (var wire = client.GetStream())
            {
                var request = await ReadRequest(wire);
                await wire.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 24\r\nConnection: close\r\n\r\n"u8.ToArray(), token);
                if (request.Contains("file-6.bin", StringComparison.Ordinal))
                {
                    Check(await wire.ReadAsync(new byte[1], token) == 0, "Sixth request is cancelled after startup timeout");
                    return;
                }
                int sent = 0;
                do
                {
                    await wire.WriteAsync("A"u8.ToArray(), token);
                    sent++;
                    await Task.WhenAny(release.Task, Task.Delay(TimeSpan.FromSeconds(4), token)).WaitAsync(token);
                }
                while (!release.Task.IsCompleted && sent < 24);
                if (sent < 24) await wire.WriteAsync(new byte[24 - sent], token);
            }
        }

        async Task ServeRetry()
        {
            using var client = await alternate.AcceptTcpClientAsync(token);
            using var wire = client.GetStream();
            Check((await ReadRequest(wire)).Contains("file-6.bin", StringComparison.Ordinal), "Only the sixth request moves to the other IP");
            await wire.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 524289\r\nConnection: close\r\n\r\n"u8.ToArray(), token);
            await wire.WriteAsync(new byte[524288], token);
            retryReady.TrySetResult();
            await finishRetry.Task.WaitAsync(token);
            await wire.WriteAsync("B"u8.ToArray(), token);
        }

        async Task<string> ReadRequest(Stream wire)
        {
            using var reader = new StreamReader(wire, Encoding.ASCII, leaveOpen: true);
            string request = await reader.ReadLineAsync(token) ?? "";
            while (await reader.ReadLineAsync(token) is { Length: > 0 }) { }
            return request;
        }

        static Profile Route(string id, TcpListener listener, string ip, double speed) =>
            new(id, id, "http", $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}")
            { ExitAddress = ip, ExitCheckedAt = DateTimeOffset.UtcNow, MeasuredDownload = speed };
    }

    private static TcpListener Listen()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return listener;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
