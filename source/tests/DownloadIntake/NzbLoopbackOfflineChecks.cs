using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using MultiTunnelDL.Core;

internal static class NzbLoopbackOfflineChecks
{
    internal static Task Run(string existingDataFolder) => WithEmptyStorage(existingDataFolder, _ => CheckWorkflow());

    internal static async Task WithEmptyStorage(string existingDataFolder, Func<string, Task> check)
    {
        var folder = new DirectoryInfo(Path.GetFullPath(existingDataFolder));
        if (!folder.Exists || folder.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidOperationException("The offline NZB test needs an existing local data folder.");
        var stateFile = Path.Combine(folder.FullName, "state.bin");
        var scratchFile = stateFile + ".tmp";
        if (File.Exists(stateFile) || File.Exists(scratchFile))
            throw new IOException("The offline NZB fixture will not use an existing state file.");
        Environment.SetEnvironmentVariable("MULTITUNNELDL_DATA", folder.FullName);
        if (!string.Equals(Storage.Root, folder.FullName, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The fixture data folder must be selected before the engine starts.");
        try { await check(folder.FullName); }
        finally
        {
            File.Delete(scratchFile);
            File.Delete(stateFile);
        }
    }

    private static async Task CheckWorkflow()
    {
        byte[] metadata = """<nzb><file><segments><segment number="1">fixture@example.test</segment></segments></file></nzb>"""u8.ToArray();
        byte[] accepted = """{"result":7,"id":1}"""u8.ToArray();
        const string indexer4 = "IPv4 NZB fixture";
        const string indexer6 = "IPv6 NZB fixture";
        const string client = "NZBGet fixture";
        const string origin4 = "http://127.0.0.1:39171";
        const string origin6 = "http://[::1]:39172";
        const string clientOrigin = "http://127.0.0.1:39173";
        const string slowHeaders = "http://127.0.0.1:39174";
        const string slowBody = "http://[::1]:39175";
        var fixtures = new Dictionary<int, (IPAddress Address, byte[] Reply, bool Stall)>
        {
            [39171] = (IPAddress.Loopback, Reply(metadata), false),
            [39172] = (IPAddress.IPv6Loopback, Reply(metadata), false),
            [39173] = (IPAddress.Loopback, Reply(accepted), false),
            [39174] = (IPAddress.Loopback, [], true),
            [39175] = (IPAddress.IPv6Loopback, Reply([], declaredBytes: metadata.Length), true),
            [39177] = (IPAddress.Loopback, Reply(metadata), false)
        };
        var requests = new ConcurrentDictionary<int, ConcurrentQueue<MemoryStream>>();
        await using var engine = new Engine(false, allowLocalTestProxy: false, offlineFixture: true, loopbackFixtureConnect: Connect);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var token = deadline.Token;
        engine.SaveNzbIndexer(null, indexer4, origin4 + "/api", "indexer-fixture-key");
        engine.SaveNzbIndexer(null, indexer6, origin6 + "/api", "indexer-fixture-key");
        engine.SaveService(client, "nzbget", clientOrigin + "/", "", "");

        var original = new SearchTransferInput("nzb", origin4 + "/preview.nzb?auth=preview-fixture", indexer4) { InspectNzb = true };
        var initial = (await engine.PlanSearchDownload(original, token)).Single();
        string hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(metadata));
        if (initial.NzbReview is not { } receipt || initial.NzbManifest?.ContentSha256 != hash ||
            initial.NzbMetadata is not { RouteId: "local", Host: "127.0.0.1", OpenedPath.Length: 1 })
            throw new InvalidOperationException("IPv4 NZB preview lost its content digest, route or approval.");
        CheckRequest(39171, "GET /preview.nzb?auth=preview-fixture HTTP/1.1", "127.0.0.1:39171");

        var approved = original with { NzbReviewId = receipt.Id, ExpectedNzbSha256 = hash };
        var reused = (await engine.PlanSearchDownload(approved, token)).Single();
        var v6 = (await engine.PlanSearchDownload(new SearchTransferInput("nzb", origin6 + "/preview.nzb", indexer6)
            { InspectNzb = true }, token)).Single();
        CheckRequest(39172, "GET /preview.nzb HTTP/1.1", "[::1]:39172");
        if (reused.NzbMetadata is not { ReusedReview: true } || requests[39171].Count != 1 ||
            v6.NzbManifest?.ContentSha256 != hash || v6.NzbMetadata?.Host != "::1")
            throw new InvalidOperationException("Reused NZB approval or IPv6 metadata did not match.");

        var handoff = new ExternalNzbRequest(client, "offline-nzb-handoff", Link: approved.Link,
            Source: approved.Source, Sha256: hash, NzbReviewId: receipt.Id);
        var result = await engine.SubmitExternalNzb(handoff, token);
        if (result is not { Replay: false, Job: { ExternalId: "7", HandoffRouteId: "local", NzbMetadata.ReusedReview: true } } ||
            (await engine.SubmitExternalNzb(handoff, token)) is not { Replay: true } ||
            requests[39171].Count != 1 || requests[39173].Count != 1)
            throw new InvalidOperationException("NZBGet must reuse the approved bytes and replay its saved receipt.");
        string message = CheckRequest(39173, "POST /jsonrpc HTTP/1.1", "127.0.0.1:39173");
        int bodyOffset = message.IndexOf("\r\n\r\n", StringComparison.Ordinal) + 4;
        using var rpc = JsonDocument.Parse(message[bodyOffset..]);
        if (rpc.RootElement.GetProperty("method").GetString() != "append" ||
            !rpc.RootElement.GetProperty("params")[1].GetBytesFromBase64().SequenceEqual(metadata))
            throw new InvalidOperationException("NZBGet did not receive the original bytes.");

        var mappedOrigin = new Uri("http://[::ffff:127.0.0.1]:39177/");
        using (var mapped = Transport.OpenLoopbackService(mappedOrigin, Connect))
        using (var body = await mapped.GetAsync(mappedOrigin, token))
        {
            if (!(await body.Content.ReadAsByteArrayAsync(token)).SequenceEqual(metadata))
                throw new InvalidOperationException("The IPv4-mapped loopback address received different NZB bytes.");
        }
        CheckRequest(39177, "GET / HTTP/1.1", mappedOrigin.Authority);

        using var local = Transport.OpenLoopbackService(new Uri(origin4), (_, _) =>
            throw new InvalidOperationException("A different address or port must fail before opening a test stream."));
        foreach (var other in new[] { origin6, "http://127.0.0.1:39176", "http://127.0.0.2:39171" })
        {
            try
            {
                using var _ = await local.GetAsync(other, token);
                throw new InvalidOperationException("A client bound to a local service also accepted another endpoint.");
            }
            catch (HttpRequestException error) when (error.InnerException is IOException { Message: "The connection does not correspond to the configured local service." }) { }
        }

        engine.SaveNzbIndexer(null, "Stalled headers fixture", slowHeaders + "/api", "indexer-fixture-key");
        engine.SaveNzbIndexer(null, "Stalled body fixture", slowBody + "/api", "indexer-fixture-key");
        var first = new SearchTransferInput("nzb", slowHeaders + "/preview.nzb", "Stalled headers fixture") { InspectNzb = true };
        var second = new SearchTransferInput("nzb", slowBody + "/preview.nzb", "Stalled body fixture") { InspectNzb = true };
        long started = Stopwatch.GetTimestamp();
        var bodyFailure = ExpectTimeout(second, "response-body");
        var commandFailure = Commands.Execute(engine, ["search-plan-json", JsonSerializer.Serialize(first, Storage.Json)], token);
        await Task.WhenAll(bodyFailure, commandFailure);
        var reply = await commandFailure;
        var issue = JsonSerializer.SerializeToElement(reply.Result, Storage.Json);
        var elapsed = Stopwatch.GetElapsedTime(started);
        var phase = issue.ValueKind == JsonValueKind.Object && issue.TryGetProperty("phase", out var field) ? field.GetString() : null;
        if (reply.Ok || reply.ErrorCode != NzbMetadataTimeoutException.Code ||
            phase != "response-headers" || elapsed > TimeSpan.FromSeconds(33))
            throw new InvalidOperationException($"Unexpected NZB timeout result: {reply.ErrorCode}, {phase}, {elapsed.TotalSeconds:F1}s.");
        CheckRequest(39174, "GET /preview.nzb HTTP/1.1", "127.0.0.1:39174");
        CheckRequest(39175, "GET /preview.nzb HTTP/1.1", "[::1]:39175");
        if (engine.ListTasks().Length != 0) throw new InvalidOperationException("A metadata timeout queued a job.");

        using var caller = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        try
        {
            await engine.PlanSearchDownload(first, caller.Token);
            throw new InvalidOperationException("A cancelled preview unexpectedly succeeded.");
        }
        catch (OperationCanceledException) when (caller.IsCancellationRequested) { }

        Console.WriteLine("Numeric IPv4 and IPv6 HTTP, reviewed NZB and NZBGet receipt, endpoint pinning, caller cancellation and both timeout phases passed in memory.");

        ValueTask<Stream> Connect(IPEndPoint target, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!fixtures.TryGetValue(target.Port, out var fixture) || !target.Address.Equals(fixture.Address))
                throw new InvalidOperationException("The transport requested an unknown fixture endpoint.");
            var output = new MemoryStream();
            requests.GetOrAdd(target.Port, _ => new()).Enqueue(output);
            MemoryStream input = fixture.Stall ? new StalledReply(fixture.Reply) : new MemoryStream(fixture.Reply, writable: false);
            return ValueTask.FromResult<Stream>(new FeatureBatchChecks.DuplexFixture(input, output, ownsInput: true));
        }

        string CheckRequest(int port, string requestLine, string host)
        {
            string message = Encoding.UTF8.GetString(requests[port].Single().ToArray());
            if (!message.StartsWith(requestLine + "\r\n", StringComparison.Ordinal) ||
                !message.Contains("\r\nHost: " + host + "\r\n", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The HTTP fixture did not receive the expected request line and Host.");
            return message;
        }

        async Task ExpectTimeout(SearchTransferInput request, string phase)
        {
            try { await engine.PlanSearchDownload(request, token); }
            catch (NzbMetadataTimeoutException error) when (error.Phase == phase) { return; }
            throw new InvalidOperationException("A stalled NZB response was accepted.");
        }
    }

    private static byte[] Reply(byte[] body, int? declaredBytes = null) =>
        [.. Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Length: {declaredBytes ?? body.Length}\r\nConnection: close\r\n\r\n"), .. body];

    private sealed class StalledReply(byte[] reply) : MemoryStream(reply, writable: false)
    {
        private readonly TaskCompletionSource closed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            int count = await base.ReadAsync(buffer, token);
            if (count > 0 || buffer.IsEmpty) return count;
            await closed.Task.WaitAsync(TimeSpan.FromSeconds(35), token);
            throw new IOException("The HTTP client closed the fixture connection.");
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) closed.TrySetResult();
            base.Dispose(disposing);
        }
    }
}
