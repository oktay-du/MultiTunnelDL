using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using MultiTunnelDL.Core;

internal static partial class UsenetPar2Checks
{
    internal static async Task RunIndexerReview()
    {
        const string provider = "Loopback NZB review fixture";
        byte[] metadata = """
            <nzb><file><segments><segment number="1">fixture-part@example.test</segment></segments></file></nzb>
            """u8.ToArray();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var token = timeout.Token;
        var loopback = Environment.GetEnvironmentVariable("MULTITUNNELDL_TEST_IPV6_LOOPBACK") == "1"
            ? System.Net.IPAddress.IPv6Loopback : System.Net.IPAddress.Loopback;
        using var listener = new System.Net.Sockets.TcpListener(loopback, 0);
        listener.Start(1);
        string origin = $"http://{listener.LocalEndpoint}";
        string link = origin + "/fixture.nzb?auth=local-fixture";
        await using var engine = new Engine(false, allowLocalTestProxy: false, offlineFixture: true);
        engine.SaveNzbIndexer(null, provider, origin + "/api", "fixture-only");
        var request = new SearchTransferInput("nzb", link, provider) { InspectNzb = true };
        var response = Reply(listener);
        var planning = engine.PlanSearchDownload(request, token);
        await Task.WhenAll(response, planning);
        var plan = (await planning).Single();
        listener.Stop();
        if (plan.NzbReview is not { } review || plan.NzbManifest?.ContentSha256 is not { } digest)
            throw new InvalidOperationException("The inspected NZB must return its content hash and temporary review ID.");

        var approval = request with { NzbReviewId = review.Id, ExpectedNzbSha256 = digest };
        var reused = (await engine.PlanSearchDownload(approval, token)).Single();
        if (reused.NzbReview != review || reused.NzbMetadata is not { ReusedReview: true } ||
            reused.NzbManifest?.ContentSha256 != digest)
            throw new InvalidOperationException("The approved byte sequence must remain selectable without a running indexer.");

        await Expect("nzb_review_selection_changed", approval with { Link = origin + "/another.nzb" });
        await Expect("nzb_review_expired", approval with { NzbReviewId = new string('0', 32) });
        var drafts = await engine.PrepareSearchHit(new("Fixture", provider, "nzb", link), token, inspectNzb: true, nzbReviewId: review.Id);
        var selected = drafts.Single();
        selected.IndexerNzbApproval = selected.IndexerNzbApproval! with { ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(-1) };
        if (engine.PreviewPreparedQueue(drafts, [null]).Items is not [{ Status: "blocked", Code: "nzb_review_expired" }])
            throw new InvalidOperationException("An already prepared draft must recheck NZB review expiry.");
        try
        {
            engine.QueuePreparedDownloads(drafts, [null], new(StartPaused: true));
            throw new InvalidOperationException("An expired NZB draft was accepted.");
        }
        catch (IndexerNzbReviewException error) when (error.Code == "nzb_review_expired" && engine.ListTasks().Length == 0) { }

        await engine.QueueSearchDownload(approval with { Route = "auto" }, token);
        var task = engine.TaskDetails(engine.ListTasks().Single().Id);
        if (task.Task.Status != "paused" || task.NzbManifest?.ContentSha256 != digest ||
            task.NzbMetadata is not { ReusedReview: true, RouteId: "local" } ||
            System.Text.Json.JsonSerializer.Serialize(task, Storage.Json).Contains("local-fixture", StringComparison.Ordinal))
            throw new InvalidOperationException("The paused task must retain approved NZB bytes and redacted acquisition evidence.");

        using var client = new System.Net.Sockets.TcpListener(loopback, 0);
        client.Start(1);
        const string externalClient = "Loopback NZBGet review fixture";
        engine.SaveService(externalClient, "nzbget", $"http://{client.LocalEndpoint}/", "", "");
        var receiving = ReplyNzbGet(client);
        var submission = new ExternalNzbRequest(externalClient, "reviewed-fixture-request", Link: link,
            Source: provider, Sha256: digest, NzbReviewId: review.Id);
        var handoff = await engine.SubmitExternalNzb(submission, token);
        await receiving;
        client.Stop();
        if (handoff is not { Replay: false, Job.ExternalId: "7", Job.NzbMetadata.ReusedReview: true } ||
            (await engine.SubmitExternalNzb(submission, token)) is not { Replay: true, Job.NzbMetadata.ReusedReview: true })
            throw new InvalidOperationException("An external submission must reuse the inspected NZB and keep its receipt after the client closes.");

        engine.SaveNzbIndexer(provider, provider, origin + "/api", "changed-fixture-key");
        await Expect("nzb_review_provider_changed", approval);
        listener.Start(1);
        client.Start(1);
        string directOrigin = $"http://{listener.LocalEndpoint}";
        const string directProvider = "Loopback NZB direct fixture";
        const string directClient = "Loopback NZBGet direct fixture";
        engine.SaveNzbIndexer(null, directProvider, directOrigin + "/api", "fixture-only");
        engine.SaveService(directClient, "nzbget", $"http://{client.LocalEndpoint}/", "", "");
        var directResponse = Reply(listener);
        var directReceiving = ReplyNzbGet(client);
        var direct = await engine.SubmitExternalNzb(new(directClient, "direct-fixture-request",
            Link: directOrigin + "/fixture.nzb?auth=direct-fixture-key", Source: directProvider), token);
        await Task.WhenAll(directResponse, directReceiving);
        if (direct.Job is not { HandoffRouteId: "local", NntpRouteEvidence: "external-unobserved",
            NzbMetadata: { Source: directProvider, Host: var host, RouteId: "local", ReusedReview: false, OpenedPath.Length: 1 } } ||
            host.Trim('[', ']') != loopback.ToString() ||
            System.Text.Json.JsonSerializer.Serialize(engine.ExternalNzbReceipt(direct.RequestId), Storage.Json)
                .Contains("direct-fixture-key", StringComparison.Ordinal))
            throw new InvalidOperationException("A direct handoff must keep the metadata and API paths without disclosing URL credentials.");

        Console.WriteLine("NZB approvals recheck expiry and store redacted metadata evidence for reviewed and direct submissions.");

        async Task Expect(string code, SearchTransferInput candidate)
        {
            try
            {
                await engine.PlanSearchDownload(candidate, token);
                throw new InvalidOperationException($"The indexer review did not reject {code}.");
            }
            catch (IndexerNzbReviewException error) when (error.Code == code) { }
        }

        async Task ReplyNzbGet(System.Net.Sockets.TcpListener target)
        {
            using var connection = await target.AcceptTcpClientAsync(token);
            using var stream = connection.GetStream();
            using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
            int length = 0;
            while (await reader.ReadLineAsync(token) is { Length: > 0 } header)
                if (header.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                    length = int.Parse(header.AsSpan("Content-Length:".Length).Trim(),
                        System.Globalization.CultureInfo.InvariantCulture);
            if (length is <= 0 or > 8192) throw new InvalidOperationException("The fixture received an invalid append body length.");
            var body = new char[length];
            if (await reader.ReadBlockAsync(body.AsMemory(), token) != length) throw new EndOfStreamException();
            using var requestBody = System.Text.Json.JsonDocument.Parse(new string(body));
            var root = requestBody.RootElement;
            if (root.GetProperty("method").GetString() != "append" ||
                !root.GetProperty("params")[1].GetBytesFromBase64().SequenceEqual(metadata))
                throw new InvalidOperationException("NZBGet must receive the approved byte sequence.");
            byte[] responseBody = """{"result":7,"id":1}"""u8.ToArray();
            var headers = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Length: {responseBody.Length}\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(headers, token);
            await stream.WriteAsync(responseBody, token);
        }

        async Task Reply(System.Net.Sockets.TcpListener source)
        {
            using var connection = await source.AcceptTcpClientAsync(token);
            using var stream = connection.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
            var phase = "reading the request line";
            try
            {
                if (await reader.ReadLineAsync(token) is not { } requestLine || !requestLine.StartsWith("GET /fixture.nzb", StringComparison.Ordinal))
                    throw new InvalidDataException("Unexpected loopback NZB request.");
                phase = "reading the request headers";
                while (await reader.ReadLineAsync(token) is { Length: > 0 }) { }
                phase = "writing the NZB response";
                byte[] headers = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Length: {metadata.Length}\r\nConnection: close\r\n\r\n");
                byte[] response = [.. headers, .. metadata];
                await stream.WriteAsync(response, token);
            }
            catch (OperationCanceledException error) when (token.IsCancellationRequested)
            {
                throw new IOException($"The loopback indexer fixture timed out while {phase}.", error);
            }
        }
    }
}
