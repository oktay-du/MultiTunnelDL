using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MultiTunnelDL.Core;

internal static class ExternalNzbOfflineChecks
{
    private const int IndexerPort = 39201;
    private const int NzbGetPort = 39202;
    private const int SabPort = 39203;
    private const string Indexer = "Offline indexer";
    private const string NzbGet = "Offline NZBGet";
    private const string Sab = "Offline SABnzbd";
    private const string Link = "http://127.0.0.1:39201/review.nzb?token=test-only";
    private const string SabId = "SABnzbd_nzo_test";
    private const string RecoveredSabId = "SABnzbd_nzo_recovered";
    private const string SabPath = "completed/books";
    private const string NzbGetPath = "completed/get";
    private const long Added = 1_800_000_000;
    private static readonly byte[] Metadata =
        """<?xml version="1.0"?><nzb><file><segments><segment number="1">offline-handoff@example.test</segment></segments></file></nzb>"""u8.ToArray();

    internal static Task Run(string folder) => NzbLoopbackOfflineChecks.WithEmptyStorage(folder, CheckWorkflow);

    private sealed class NntpReplies(byte[] response) : MemoryStream(response)
    {
        public byte[]? Sent { get; private set; }
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            Sent = buffer.ToArray();
            return ValueTask.CompletedTask;
        }
    }

    private static async Task CheckNzbBridgeProtocol()
    {
        const string article = "offline@example.test";
        var wire = Encoding.Latin1.GetBytes(string.Concat(Enumerable.Repeat("..dataÿ\0\r\n", 5400)) + ".\r\n");
        using var response = new NntpReplies([.."222 0 body\r\n"u8, ..wire, .."430 not present\r\n"u8]);
        await using var session = new Usenet.Session(response);
        using var local = new MemoryStream();
        int status = await session.ForwardArticle(local, "BODY", article, default);
        Check(status == 222 && local.ToArray().AsSpan().EndsWith(wire) &&
            response.Sent.AsSpan().SequenceEqual("BODY <offline@example.test>\r\n"u8), "Article bytes or dot stuffing changed.");
        local.SetLength(0);
        Check(await session.ForwardArticle(local, "BODY", article, default) == 430 &&
            local.ToArray().AsSpan().StartsWith("430 "u8), "Missing articles must allow the next server.");
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        try
        {
            await session.ForwardArticle(local, "BODY", article, stop.Token);
            throw new InvalidOperationException("A revoked bridge did not stop.");
        }
        catch (OperationCanceledException) { }
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static void CheckDiagnosis()
    {
        var time = new Clock();
        NewsServer main = new("primary.invalid", 563, "hidden-user", "hidden-password", "tunnel");
        NzbConnectionTracker New() => new(false, [main, main with { Host = "fill.invalid" }], time);
        var t = New();
        t.Ready("vpn", "Test");
        t.Begin("start");
        time.Now = time.Now.AddSeconds(7);
        Check(t.Snapshot().Access == "unconfirmed", "Fast start is not a release lock");
        time.Now = time.Now.AddSeconds(1);
        Check(t.Snapshot() is { Access: "possible", Hint.Length: > 0 } && t.Snapshot().Steps[1].ElapsedMs == 8000,
            "Slow start must be marked as a possibility");
        t.Ready("start", "OK");
        t.Begin("api");
        Check(t.Snapshot().Access == "unconfirmed", "Remove release after process start");
        t.Fail("api", new IOException("hidden", new System.Net.Sockets.SocketException(10013)));
        time.Now = time.Now.AddHours(1);
        Check(t.Snapshot() is { Access: "denied", Outcome: "access-denied" } &&
            t.Snapshot().Steps[1].ElapsedMs == 8000 && !JsonSerializer.Serialize(t.Snapshot()).Contains("hidden"),
            "Access error and frozen clock without secrets");
        t = New();
        t.Ready("vpn", "Test");
        t.Server(0, "auth");
        t.Server(0, "ready");
        t.Reply(0, 222);
        t.Reply(0, 430);
        t.Server(1, "auth");
        t.Fail("server", new Usenet.NewsLoginException(481), 1);
        t.Fail("vpn");
        var d = t.Snapshot();
        Check(d.Outcome == "auth" && d.Summary.Contains("481") && d.Access != "denied" &&
            d.Steps.Single(x => x.ServerIndex == 0) is { Articles: 1, Missing: 1 } &&
            d.Steps.Single(x => x.ServerIndex == 1).State == "failed" && d.Steps.All(x => x.State != "running"),
            "Replacement application and first errors are preserved");
        t = New();
        t.Server(0, "tls");
        t.Fail("server", new Usenet.NewsTlsException(new IOException("hidden")), 0);
        Check(t.Snapshot().Outcome == "tls", "TLS error confused with login");
        t = New();
        t.Fail("vpn");
        Check(t.Snapshot().Outcome == "vpn", "VPN outage not recorded");
        t = New();
        t.Begin("api");
        t.Fail("api", new TimeoutException());
        Check(t.Snapshot() is { Outcome: "timeout", Access: "possible" }, "Time limit is not a confirmed lock");
        t = New();
        t.End("stopped", "Stop");
        Check(t.Snapshot().Outcome == "stopped" && t.Snapshot().Steps.All(x => x.State is "cancelled" or "skipped"),
            "Manual stop must remain recognizable");
    }

    private static async Task CheckWorkflow(string folder)
    {
        CheckDiagnosis();
        await CheckNzbBridgeProtocol();
        using var fixture = new LoopbackScript();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(18));
        var token = deadline.Token;
        string compressed = Path.Combine(folder, $"mtdl-handoff-{Guid.NewGuid():N}.nzb.gz");
        string hash = Convert.ToHexStringLower(SHA256.HashData(Metadata));
        try
        {
            await using (var file = new FileStream(compressed, FileMode.CreateNew, FileAccess.Write))
            await using (var gzip = new GZipStream(file, CompressionMode.Compress))
                await gzip.WriteAsync(Metadata, token);

            await using (var engine = Offline())
            {
                foreach (var client in new[] { Engine.VpnNzbGet, Engine.VpnSabnzbd })
                {
                    try
                    {
                        await engine.NzbFile(client, compressed, token);
                        throw new InvalidOperationException("An offline bridge must never start an external client.");
                    }
                    catch (IOException error) when (error.Message.Contains("Windows live operation")) { }
                    Check(engine.ExternalNzbJobs().Length == 0, "A blocked bridge must not fall back to a saved client.");
                }
                engine.SaveNzbIndexer(null, Indexer, $"http://127.0.0.1:{IndexerPort}/api", "indexer-test-key");
                engine.SaveService(NzbGet, "nzbget", $"http://127.0.0.1:{NzbGetPort}/sub/", "rpc-test-secret", "fixture");
                engine.SaveService(Sab, "sabnzbd", $"http://[::1]:{SabPort}/sub/", "sab-test-key", "");
                fixture.Expect(IndexerPort, "GET /review.nzb?token=test-only HTTP/1.1", Metadata);
                var review = (await engine.PlanSearchDownload(new SearchTransferInput("nzb", Link, Indexer) { InspectNzb = true }, token)).Single();
                string reviewId = review.NzbReview?.Id ?? throw new InvalidOperationException("The offline indexer produced no approval.");
                ExternalNzbRequest Reviewed(string client, string request) => new(client, request, Link: Link,
                    Source: Indexer, Sha256: hash, NzbReviewId: reviewId);

                var acceptedRequest = Reviewed(NzbGet, "offline-get");
                string? firstMarker = null, secondMarker = null;
                fixture.Rpc("append", 7, request => firstMarker = CheckAppend(request, "review.nzb"));
                var accepted = await engine.SubmitExternalNzb(acceptedRequest, token);
                CheckReviewed(accepted, "7");
                var lostRequest = Reviewed(NzbGet, "offline-get-missing");
                fixture.Rpc("append", "broken-receipt", request => secondMarker = CheckAppend(request, "review.nzb"));
                var unconfirmed = await engine.SubmitExternalNzb(lostRequest, token);
                Check(unconfirmed is { Replay: false, State: "unconfirmed", Job.ExternalId: null } &&
                    (await engine.SubmitExternalNzb(lostRequest, token)).Replay &&
                    (await engine.SubmitExternalNzb(acceptedRequest, token)).Replay, "NZBGet retries must use their own saved receipts.");
                fixture.Verify();
                Check(firstMarker == accepted.Job.TrackingId && secondMarker == unconfirmed.Job.TrackingId,
                    "The NZBGet correlation token must be part of the append.");

                fixture.Rpc("listgroups", new[] { GetJob(firstMarker!, 7, "DOWNLOADING", "") });
                fixture.Rpc("history", new[] { GetJob(secondMarker!, 8, "SUCCESS/ALL", NzbGetPath) });
                var getBatch = await engine.RefreshExternalNzbJobs([accepted.Job.TrackingId, unconfirmed.Job.TrackingId], token);
                Check(getBatch is [{ Status: "found", Job: { ExternalId: "7", Phase: "downloading", Progress: 75 } },
                    { Status: "found", Job: { ExternalId: "8", Phase: "finished", Destination: NzbGetPath, ClientCategory: "docs" } }],
                    "NZBGet history must recover the lost append reply and preserve the final path.");
                fixture.Rpc("listgroups", new[] { GetJob(secondMarker!, 88, "DOWNLOADING", "invalid") });
                var getConflict = await engine.RefreshExternalNzbJob(unconfirmed.Job.TrackingId, token);
                Check(getConflict is { Conflict: true, Found: false, Job: { ExternalId: "8", Destination: NzbGetPath,
                    LastCheck: { Outcome: "correlation-error", ObservedExternalId: "88" } } },
                    "NZBGet must preserve the saved final path when an ID disagrees.");
                Console.WriteLine("NZBGet append, byte verification, replay, queue/history recovery and mismatched ID passed.");

                fixture.AddSab($$"""{"status":true,"nzo_ids":["{{SabId}}"]}""", "review.nzb");
                var sabRequest = Reviewed(Sab, "offline-sab");
                var sab = await engine.SubmitExternalNzb(sabRequest, token);
                CheckReviewed(sab, SabId);
                Check((await engine.SubmitExternalNzb(sabRequest, token)).Replay, "The approved SABnzbd NZB must replay its receipt.");

                string uncompressedName = Path.GetFileNameWithoutExtension(compressed);
                var duplicateRequest = new ExternalNzbRequest(Sab, "offline-sab-duplicate", Path: compressed);
                fixture.AddSab($$"""{"status":true,"nzo_ids":["{{SabId}}"]}""", uncompressedName);
                var duplicate = await engine.SubmitExternalNzb(duplicateRequest, token);
                var defects = new List<string>();
                if (duplicate is not { State: "unconfirmed", Job: { ExternalId: null, CanLinkExternalId: true,
                    LastCheck: { Outcome: "correlation-error", ObservedExternalId: SabId } } })
                    defects.Add("SABnzbd assigned an ID already claimed by another handoff.");
                Check((await engine.SubmitExternalNzb(duplicateRequest, token)).Replay, "A duplicate SABnzbd response must not trigger a new upload.");

                var lostSabRequest = new ExternalNzbRequest(Sab, "offline-sab-missing", Path: compressed, Sha256: hash);
                fixture.AddSab("""{"status":true,"nzo_ids":[]}""", uncompressedName);
                var lostSab = await engine.SubmitExternalNzb(lostSabRequest, token);
                Check(lostSab is { State: "unconfirmed", Job.CanLinkExternalId: true } &&
                    (await engine.SubmitExternalNzb(lostSabRequest, token)).Replay, "Missing SABnzbd ID must leave one attachable receipt.");

                fixture.SabQueue(RecoveredSabId, SabSlot("submitted-sab", RecoveredSabId, Added));
                var preview = await engine.PreviewSabNzbLink(lostSab.Job.TrackingId, RecoveredSabId, token);
                Check(preview is { Found: true, ClientJobName: "submitted-sab", RouteId: "local" },
                    "The manual SABnzbd association must expose client identity and route.");
                fixture.SabQueue(RecoveredSabId, SabSlot("different-release", RecoveredSabId, Added + 1));
                Check(await engine.LinkSabNzbJob(lostSab.Job.TrackingId, RecoveredSabId, token, preview.Revision) is
                    { Conflict: true, Found: false, Job.ExternalId: null }, "A revised identity must invalidate the confirmation.");
                fixture.SabQueue(RecoveredSabId);
                fixture.SabHistory(RecoveredSabId);
                fixture.SabHistory(RecoveredSabId, archived: true,
                    SabSlot("submitted-sab", RecoveredSabId, Added, "Completed", SabPath, history: true));
                var linked = await engine.LinkSabNzbJob(lostSab.Job.TrackingId, RecoveredSabId, token, preview.Revision);
                Check(linked is { Found: true, Job: { LinkedManually: true, ExternalId: RecoveredSabId,
                    Destination: SabPath, ClientCategory: "books" } }, "An archived SABnzbd job should link to the approved name and time.");
                fixture.SabQueue(RecoveredSabId, SabSlot("other-nzb", RecoveredSabId, Added + 15));
                var sabConflict = await engine.RefreshExternalNzbJob(lostSab.Job.TrackingId, token);
                if (sabConflict is not { Conflict: true, Found: false, Job: { ExternalId: RecoveredSabId, Destination: SabPath,
                    LastCheck: { Outcome: "correlation-error", ObservedExternalId: RecoveredSabId } } })
                    defects.Add("SABnzbd overwrote an established receipt after the client ID changed identity.");

                string both = string.Join(',', new[] { SabId, RecoveredSabId }.Order(StringComparer.Ordinal));
                fixture.SabQueue(both, SabSlot("review", SabId, Added));
                fixture.SabHistory(RecoveredSabId, archived: false,
                    SabSlot("different-file", RecoveredSabId, Added + 16, "Completed", "wrong-target", history: true));
                var sabBatch = await engine.RefreshExternalNzbJobs([sab.Job.TrackingId, lostSab.Job.TrackingId], token);
                if (sabBatch is not [{ Status: "found", Job.Phase: "downloading" },
                    { Status: "correlation-error", Job: { ExternalId: RecoveredSabId, Destination: SabPath } }])
                    defects.Add("SABnzbd batch sync did not preserve the last verified path on a conflict.");

                const string missingId = "SABnzbd_nzo_missing";
                var missingRequest = new ExternalNzbRequest(Sab, "offline-sab-archive-fails", Path: compressed);
                fixture.AddSab($$"""{"status":true,"nzo_ids":["{{missingId}}"]}""", uncompressedName);
                var missing = await engine.SubmitExternalNzb(missingRequest, token);
                string nextBatch = string.Join(',', new[] { SabId, missingId }.Order(StringComparer.Ordinal));
                fixture.SabQueue(nextBatch, SabSlot("review", SabId, Added));
                fixture.SabHistory(missingId);
                fixture.Expect(SabPort, $"GET /sub/api?mode=history&output=json&apikey=sab-test-key&nzo_ids={missingId}&archive=1 HTTP/1.1",
                    """{"status":false}"""u8.ToArray(), status: "503 Service Unavailable");
                var partial = await engine.RefreshExternalNzbJobs([sab.Job.TrackingId, missing.Job.TrackingId], token);
                Check(partial is [{ Status: "found", Job: { ExternalId: SabId, Progress: 51 } },
                    { Status: "lookup-failed", Job.ExternalId: missingId }],
                    "An unavailable SABnzbd archive must preserve the confirmed queue entry.");
                fixture.Verify();
                Check(engine.ListTasks().Length == 0, "An explicit external submission must stay outside the native queue.");
                Check(defects.Count == 0, string.Join(" ", defects));
                Console.WriteLine("SABnzbd multipart, NZB.GZ, duplicate ID, reviewed recovery, archive, identity conflicts and partial batch passed.");

                void CheckReviewed(ExternalNzbSubmitResult result, string id) =>
                    Check(result is { State: "recorded", Replay: false, Job: { HandoffRouteId: "local",
                        NntpRouteEvidence: "external-unobserved", NzbMetadata: { Host: "127.0.0.1", ReusedReview: true } } } &&
                        result.Job.ExternalId == id && result.Job.SearchSource == Indexer,
                        "A reviewed upload must report identical bytes and the selected API route.");
            }

            await using var reopened = Offline();
            Check(reopened.ExternalNzbReceipt("offline-get-missing") is { Job: { ExternalId: "8", Destination: NzbGetPath } } get &&
                get.Sha256 == hash && reopened.ExternalNzbReceipt("offline-sab-missing") is
                { Job: { ExternalId: RecoveredSabId, Destination: SabPath, LinkedManually: true } } sabReceipt && sabReceipt.Sha256 == hash,
                "Both handoff receipts must survive a new engine instance.");
            fixture.Verify();
            Console.WriteLine("Both saved handoff receipts reopened with their SHA-256, client ID and last confirmed destination.");
        }
        finally { File.Delete(compressed); }

        Engine Offline() => new(false, allowLocalTestProxy: false, offlineFixture: true, loopbackFixtureConnect: fixture.Connect);
    }

    private static object GetJob(string tracking, int id, string status, string destination) => new
    {
        Kind = "NZB", NZBID = id, Status = status, FinalDir = destination, Category = "docs",
        FileSizeHi = 0, FileSizeLo = 4, RemainingSizeHi = 0, RemainingSizeLo = 1,
        Parameters = new[] { new { Name = Services.NzbGetReceiptParameter, Value = tracking } }
    };

    private static object SabSlot(string name, string id, long added, string status = "Downloading", string path = "", bool history = false) =>
        history ? new { nzo_id = id, status, nzb_name = name, time_added = added, storage = path, category = "books" } :
        new { nzo_id = id, status, filename = name, time_added = added, percentage = "51.5", cat = "books" };

    private static string CheckAppend(byte[] body, string name)
    {
        using var json = JsonDocument.Parse(body);
        var arguments = json.RootElement.GetProperty("params");
        Check(arguments[0].GetString() == name && arguments[1].GetBytesFromBase64().SequenceEqual(Metadata) &&
            arguments[9].GetString() == Services.NzbGetReceiptParameter, "The NZBGet request must carry the exact NZB bytes and tracking field.");
        return arguments[10].GetString()!;
    }

    private static void Check(bool expected, string message)
    {
        if (!expected) throw new InvalidOperationException(message);
    }

    private sealed class LoopbackScript : IDisposable
    {
        private readonly ConcurrentDictionary<int, ConcurrentQueue<Response>> pending = new();
        private readonly ConcurrentQueue<(Response Response, MemoryStream Captured)> served = new();
        private int unexpected;
        private sealed record Response(string Line, byte[] Reply, Action<string, byte[]>? Validate);

        internal void Expect(int port, string line, byte[] body, Action<string, byte[]>? validate = null, string status = "200 OK")
        {
            byte[] answer = [.. Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n"), .. body];
            pending.GetOrAdd(port, _ => new()).Enqueue(new(line, answer, validate));
        }

        internal void Rpc(string method, object result, Action<byte[]>? checkBody = null) => Expect(NzbGetPort, "POST /sub/jsonrpc HTTP/1.1",
            JsonSerializer.SerializeToUtf8Bytes(new { result, id = 1 }), (header, body) =>
            {
                using var json = JsonDocument.Parse(body);
                Check(json.RootElement.GetProperty("method").GetString() == method &&
                    header.Contains("\r\nAuthorization: Basic " + Convert.ToBase64String("fixture:rpc-test-secret"u8), StringComparison.OrdinalIgnoreCase),
                    "NZBGet must send the expected JSON-RPC method and credentials to the configured client.");
                checkBody?.Invoke(body);
            });

        internal void AddSab(string answer, string fileName) => Expect(SabPort,
            "POST /sub/api?mode=addfile&output=json&apikey=sab-test-key HTTP/1.1", Encoding.UTF8.GetBytes(answer), (header, body) =>
            {
                var contentType = MediaTypeHeaderValue.Parse(header.Split("\r\n").Single(line =>
                    line.StartsWith("Content-Type: ", StringComparison.OrdinalIgnoreCase))["Content-Type: ".Length..]);
                string boundary = contentType.Parameters.Single(parameter => parameter.Name.Equals("boundary", StringComparison.OrdinalIgnoreCase)).Value!.Trim('"');
                int endHeader = body.AsSpan().IndexOf("\r\n\r\n"u8);
                Check(endHeader >= 0, "SABnzbd multipart part headers are missing.");
                string partHeader = Encoding.UTF8.GetString(body.AsSpan(0, endHeader));
                var disposition = ContentDispositionHeaderValue.Parse(partHeader.Split("\r\n").Single(line =>
                    line.StartsWith("Content-Disposition: ", StringComparison.OrdinalIgnoreCase))["Content-Disposition: ".Length..]);
                byte[] final = Encoding.ASCII.GetBytes($"\r\n--{boundary}--\r\n");
                Check(disposition.Name?.Trim('"') == "nzbfile" && disposition.FileName?.Trim('"') == fileName &&
                    body.AsSpan().EndsWith(final) && body.AsSpan(endHeader + 4, body.Length - endHeader - 4 - final.Length).SequenceEqual(Metadata),
                    "SABnzbd must receive the exact unpacked NZB in its multipart file field.");
            });

        internal void SabQueue(string ids, params object[] slots) => SabRead("queue", ids, false, new { queue = new { slots } });
        internal void SabHistory(string ids, bool archived = false, params object[] slots) =>
            SabRead("history", ids, archived, new { history = new { slots } });

        private void SabRead(string mode, string ids, bool archived, object response) => Expect(SabPort,
            $"GET /sub/api?mode={mode}&output=json&apikey=sab-test-key&nzo_ids={Uri.EscapeDataString(ids)}{(archived ? "&archive=1" : "")} HTTP/1.1",
            JsonSerializer.SerializeToUtf8Bytes(response));

        internal ValueTask<Stream> Connect(IPEndPoint endpoint, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!endpoint.Address.Equals(endpoint.Port == SabPort ? IPAddress.IPv6Loopback : IPAddress.Loopback) ||
                !pending.TryGetValue(endpoint.Port, out var queue) || !queue.TryDequeue(out var response))
            {
                Interlocked.Increment(ref unexpected);
                throw new InvalidOperationException("Unexpected loopback fixture request.");
            }
            var output = new MemoryStream();
            served.Enqueue((response, output));
            return ValueTask.FromResult<Stream>(new FeatureBatchChecks.DuplexFixture(
                new MemoryStream(response.Reply, writable: false), output, ownsInput: true));
        }

        internal void Verify()
        {
            Check(unexpected == 0 && pending.Values.All(queue => queue.IsEmpty), "The workflow sent an unplanned request or skipped a response.");
            while (served.TryDequeue(out var exchange))
            {
                using var output = exchange.Captured;
                byte[] request = output.ToArray();
                int endHeader = request.AsSpan().IndexOf("\r\n\r\n"u8);
                Check(endHeader >= 0 && Encoding.ASCII.GetString(request, 0, endHeader)
                    .StartsWith(exchange.Response.Line, StringComparison.Ordinal), $"Expected {exchange.Response.Line}.");
                exchange.Response.Validate?.Invoke(Encoding.ASCII.GetString(request, 0, endHeader), request[(endHeader + 4)..]);
            }
        }

        public void Dispose()
        {
            while (served.TryDequeue(out var exchange)) exchange.Captured.Dispose();
        }
    }
}
