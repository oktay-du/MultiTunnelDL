using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using MultiTunnelDL.Core;

internal static partial class I2pSeedFixtureChecks
{
    internal static Task RunTrackerRetryAfter(string folder) =>
        NzbLoopbackOfflineChecks.WithEmptyStorage(folder, CheckTrackerRetryAfter);

    private static async Task CheckTrackerRetryAfter(string folder)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var token = deadline.Token;
        var statuses = new[] { HttpStatusCode.TooManyRequests, HttpStatusCode.ServiceUnavailable };
        foreach (var status in statuses)
            await CheckDownloadStop(status, token);
        await CheckSeedStops(folder, statuses, token);
    }

    private static async Task CheckDownloadStop(HttpStatusCode status, CancellationToken token)
    {
        using var fixture = new RetryAfterTracker(status, phaseToThrottle: "completed");
        using var client = new HttpClient(fixture);
        var tracker = new Uri("http://tracker.example.i2p/announce");
        byte[] hash = SHA1.HashData("fixture download"u8);
        byte[] id = SHA1.HashData("fixture peer"u8);
        List<Torrent.TrackerSample> events = [];
        var wait = await Torrent.NotifyI2pTracker(tracker, "completed", retryAt: null,
            ct => Announce("completed", ct), events.Add, token);
        await Torrent.NotifyI2pTracker(tracker, "stopped", wait, ct => Announce("stopped", ct), events.Add, token);
        if (wait is not { } retryAt || !fixture.MatchesDeadline(retryAt) ||
            events is not [{ AnnounceEvent: "completed", AnnounceCode: "retry-after", Attempted: true } completed,
                { AnnounceEvent: "stopped", AnnounceCode: "retry-after-pending", Attempted: false, HttpStatus: null } stopped] ||
            completed.HttpStatus != (int)status || completed.ServerRetryAt != retryAt || stopped.ServerRetryAt != retryAt ||
            !fixture.Requests.SequenceEqual(["completed"]))
            throw new IOException($"The I2P download sent a stopped event during the HTTP {(int)status} wait or lost its evidence.");

        await Torrent.NotifyI2pTracker(tracker, "stopped", DateTimeOffset.UnixEpoch,
            ct => Announce("stopped", ct), events.Add, token);
        if (events[^1] is not { AnnounceCode: "accepted", Attempted: true } ||
            !fixture.Requests.SequenceEqual(["completed", "stopped"]))
            throw new IOException("An expired I2P download tracker wait still prevented the stopped event.");
        Console.WriteLine($"I2P download HTTP {(int)status}: stop suppressed before the Retry-After deadline, allowed with an expired deadline.");

        Task<I2pTorrentTracker.Response> Announce(string phase, CancellationToken ct) =>
            I2pTorrentTracker.Announce(client, tracker, EncodeDestination(1), HashDestination(1), hash, id,
                0, 818, phase, ct);
    }

    private static async Task CheckSeedStops(string folder, HttpStatusCode[] statuses, CancellationToken token)
    {
        string file = Path.Combine(folder, "i2p-retry-after-source.bin");
        string metainfo = Path.Combine(folder, "i2p-retry-after-source.torrent");
        if (Path.Exists(file) || Path.Exists(metainfo))
            throw new IOException("The tracker Retry-After check needs free fixture filenames.");
        byte[] data = SeedData();
        var (raw, info, _, _) = Metadata(data);
        byte[] hash = SHA256.HashData(info)[..20];
        using var rateLimited = new RetryAfterTracker(statuses[0], phaseToThrottle: "refresh");
        using var unavailable = new RetryAfterTracker(statuses[1], phaseToThrottle: "refresh");
        using var rateLimitedHttp = new HttpClient(rateLimited);
        using var unavailableHttp = new HttpClient(unavailable);
        using var rateLimitedPeer = new MemoryDuplex();
        using var unavailablePeer = new MemoryDuplex();
        using var first = new MemorySeedSession(hash, trackerHttp: rateLimitedHttp);
        using var second = new MemorySeedSession(hash, trackerHttp: unavailableHttp);
        var sessions = new ConcurrentQueue<MemorySeedSession>([first, second]);
        var settings = new I2pSettings(TorrentEnabled: true);
        try
        {
            await File.WriteAllBytesAsync(file, data, token);
            await File.WriteAllBytesAsync(metainfo, raw, token);
            Storage.Save(new State { I2p = settings });
            await first.Deliver(rateLimitedPeer.Server, token);
            await second.Deliver(unavailablePeer.Server, token);
            await using (var engine = new Engine(false, allowLocalTestProxy: false, offlineFixture: true,
                i2pSeedFixture: (port, udpPort, bootstrap, ct) =>
                {
                    ct.ThrowIfCancellationRequested();
                    if (port != settings.SamPort || udpPort is not null || bootstrap.Length != 0 || !sessions.TryDequeue(out var session))
                        throw new InvalidOperationException("The fixture opened an unexpected simulated SAM session.");
                    return Task.FromResult<II2pSeedSession>(session);
                }))
            {
                var a = await engine.SeedLocalI2pTorrent(metainfo, file, 3, 8192, token);
                await WaitForAnnouncement(engine, a, token);
                var b = await engine.SeedLocalI2pTorrent(metainfo, file, 3, 8192, token);
                await WaitForAnnouncement(engine, b, token);
                Console.WriteLine("I2P seeds announced to the simulated trackers. Waiting for their one-minute refresh interval.");
                await Task.WhenAll(
                    StopAfterReply(engine, a, rateLimited, token),
                    StopAfterReply(engine, b, unavailable, token));
            }

            await using var reopened = new Engine(false, allowLocalTestProxy: false, offlineFixture: true);
            var saved = reopened.I2pSeedHistory();
            if (saved is not { Total: 2, HistoryWriteFailed: false } ||
                saved.Items.Any(item => reopened.I2pSeedReceipt(item.Id).Run is not
                    { Outcome: "manual-stop", Trackers: [{ StopCode: "retry-after-pending" }] }) ||
                !saved.Items.Select(entry => entry.Run.Trackers.Single().HttpStatus).Order()
                    .SequenceEqual(statuses.Select(status => (int?)status).Order()))
                throw new IOException("The persisted I2P seed receipts lost the stopped-event dispositions.");
            Console.WriteLine("I2P seeding HTTP 429 and 503: no stopped event sent during the waits. Both persisted receipts reopened with the reason and deadline.");
        }
        finally
        {
            File.Delete(metainfo);
            File.Delete(file);
        }
    }

    private static async Task StopAfterReply(Engine engine, string id, RetryAfterTracker fixture, CancellationToken token)
    {
        I2pSeedTrackerReceipt limited;
        while (true)
        {
            var view = engine.I2pTorrentSeeding(id);
            if (view.I2pTrackers is [{ Code: "retry-after" } observed])
            {
                limited = observed;
                break;
            }
            if (!view.Running) throw new IOException("The seed ended before the simulated tracker throttled its refresh.");
            await Task.Delay(100, token);
        }
        if (limited is not { LastPhase: "refresh", ServerRetryAt: { } retryAt, AnnounceAttempts: 2, ConfirmedAnnouncements: 1 } ||
            limited.HttpStatus != (int)fixture.Status || limited.NextAttempt != retryAt || !fixture.MatchesDeadline(retryAt))
            throw new IOException("The I2P seed failed to retain the announced Retry-After or reschedule its refresh.");
        if (!engine.StopLocalI2pTorrentSeed(id))
            throw new IOException("The simulated seed could not be stopped while the tracker wait was active.");
        var receipt = await WaitForReceipt(engine, id, token);
        if (receipt.Run is not { Outcome: "manual-stop", Trackers: [{ StopCode: "retry-after-pending",
                StopHttpStatus: null, StopAt: { } stopAt, AnnounceAttempts: 2 } stopped] } ||
            stopped.StopServerRetryAt != retryAt || stopAt >= retryAt ||
            !fixture.Requests.SequenceEqual(["started", "refresh"]))
            throw new IOException("The I2P seed sent its stopped event during Retry-After or lost the stop deadline.");
    }

    private sealed class RetryAfterTracker(HttpStatusCode status, string phaseToThrottle) : HttpMessageHandler
    {
        private readonly ConcurrentQueue<string> requests = new();
        private DateTimeOffset responseAt, absoluteDeadline;

        internal HttpStatusCode Status => status;
        internal string[] Requests => requests.ToArray();

        internal bool MatchesDeadline(DateTimeOffset retryAt) =>
            status == HttpStatusCode.TooManyRequests
                ? retryAt >= responseAt.AddSeconds(120) && retryAt <= responseAt.AddSeconds(122)
                : retryAt == absoluteDeadline && absoluteDeadline > responseAt;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (request.Method != HttpMethod.Get || request.RequestUri is not { Scheme: "http", Host: "tracker.example.i2p", AbsolutePath: "/announce" } uri)
                throw new InvalidOperationException("Unexpected request in the memory-backed I2P tracker.");
            string phase = uri.Query[1..].Split('&').SingleOrDefault(field => field.StartsWith("event=", StringComparison.Ordinal))?[6..]
                ?? "refresh";
            if (phase is not ("started" or "refresh" or "completed" or "stopped"))
                throw new InvalidOperationException("Unexpected I2P tracker event.");
            requests.Enqueue(phase);
            if (phase != phaseToThrottle)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = request,
                    Content = new StringContent(phase == "stopped" ? "" : "d8:intervali60e5:peers0:e")
                });

            responseAt = DateTimeOffset.UtcNow;
            var response = new HttpResponseMessage(status) { RequestMessage = request };
            if (status == HttpStatusCode.TooManyRequests)
                response.Headers.TryAddWithoutValidation("Retry-After", "120");
            else
            {
                absoluteDeadline = DateTimeOffset.FromUnixTimeSeconds(responseAt.AddMinutes(4).ToUnixTimeSeconds());
                response.Headers.TryAddWithoutValidation("Retry-After", absoluteDeadline.ToString("r", CultureInfo.InvariantCulture));
            }
            return Task.FromResult(response);
        }
    }
}
