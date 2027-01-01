using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MultiTunnelDL.Core;

internal static class NzbIndexerSearchOfflineChecks
{
    private const string Geek = "NZBGeek";
    private const string Finder = "NZBFinder";
    private const string Abnzb = "a.b.NZB";
    private const int GeekPort = 39220;
    private const int FinderPort = 39221;
    private const int AbnzbPort = 39222;
    private const string Term = "fixture";
    private const string LinkToken = "fixture-nzb-access";
    private const string DownloadPath = "/fixture.nzb?token=" + LinkToken;
    private const string Empty = "<rss version='2.0'><channel /></rss>";

    internal static Task Run(string folder) => NzbLoopbackOfflineChecks.WithEmptyStorage(folder, async _ =>
    {
        await CheckWorkflow();
        await CheckWaits();
        await CheckPublicSources();
    });

    private sealed class PublicFeeds : HttpMessageHandler
    {
        private int started;
        private readonly TaskCompletionSource both = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Check(request.Method == HttpMethod.Get && request.RequestUri?.Scheme == "https" &&
                request.RequestUri.Query == "?q=one%20%26%20two" && request.Headers.Authorization is null &&
                request.Options.TryGetValue(Transport.NoRedirect, out var blocked) && blocked, "Public requests must stay anonymous.");
            if (Interlocked.Increment(ref started) == 2) both.TrySetResult();
            await both.Task.WaitAsync(TimeSpan.FromSeconds(4), ct);
            string body = request.RequestUri!.GetLeftPart(UriPartial.Path) switch
            {
                "https://nzbindex.nl/rss" => """
                    <rss><channel>
                      <item><title>Fixture.One</title><enclosure length="128" url="http://nzbindex.nl/download/431.nzb"/></item>
                      <item><title>Unsafe</title><link>https://elsewhere.test/download/1.nzb</link></item>
                      <item><title>Invalid</title><link>https://nzbindex.nl/download/1.nzb?token=ignored</link></item>
                    </channel></rss>
                    """,
                "https://binsearch.info/search" => """
                    <html><form action="/nzb" method="GET"><table>
                    <tr><td><input type="checkbox" name="MTIzNDU2"/></td><td><a href="/details/MTIzNDU2">Two &amp; More</a>
                    <span>1.25MB</span></td></tr>
                    <tr><td><input type="checkbox" name="MTIzNDU2"/></td><td><a href="/details/MTIzNDU3">Wrong ID</a></td></tr>
                    </table></form></html>
                    """,
                _ => throw new InvalidOperationException("Unexpected public site.")
            };
            return new(System.Net.HttpStatusCode.OK) { Content = new StringContent(body) };
        }
    }

    private static async Task CheckPublicSources()
    {
        Storage.Save(new State());
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using (var engine = new Engine(false, false, offlineFixture: true))
        {
            engine.SaveNzbIndexer(null, Geek, "https://private.example.test/api", "private-fixture");
            Check(engine.SearchSources().Count(s => s.Network == "Usenet") == 3 &&
                engine.PublicNzbIndexers().All(s => s.Enabled), "Both public sources must coexist with private indexers.");
            using var http = new HttpClient(new PublicFeeds());
            var ops = PublicNzb.Sites.Select(site => new Engine.SearchOperation(site.Id, async ct =>
                new SearchResults(await Services.Search(site.Service, http, "one & two", ct), [])));
            var batch = await Engine.RunSearchSources(ops, 100, deadline.Token);
            Check(batch.Errors.Length == 0 && batch.Hits.Length == 2 &&
                batch.Hits.Any(h => h is { Source: "NZBIndex", Kind: "nzb", Link: "https://nzbindex.nl/download/431.nzb", Bytes: 128 }) &&
                batch.Hits.Any(h => h is { Source: "Binsearch", Title: "Two & More", Bytes: 1310720 } &&
                    h.Link == "https://binsearch.info/nzb?q=one%20%26%20two&MTIzNDU2=on"),
                "Concurrent public providers should emit distinct, validated NZB links.");
            engine.SetPublicNzbIndexer("binsearch", false);
        }
        await using (var reopened = new Engine(false, false, offlineFixture: true))
        {
            Check(!reopened.SearchSources().Any(s => s.Name == "Binsearch") &&
                reopened.SearchSources().Count(s => s.Network == "Usenet") == 2 && reopened.NzbIndexers().Single().Name == Geek,
                "A disabled public site must stay disabled without changing saved accounts.");
            reopened.SetPublicNzbIndexer("binsearch", true);
            Check(reopened.SearchSources().Count(s => s.Network == "Usenet") == 3, "Re-enable public site.");
        }
        Console.WriteLine("Registration-free public search, parallel requests, validated links and persisted opt-out passed.");
    }


    private static async Task CheckWaits()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var http = new OfflineHttpScript();
        var token = deadline.Token;
        Engine Open() => new(false, false, offlineFixture: true, loopbackFixtureConnect: http.Connect);
        void PlanProbe(int port, string status, string response = Empty) =>
            http.Expect(port, $"GET /api?t=search&q=MultiTunnelDL-Test&limit=1&apikey={FixtureKey(port)} HTTP/1.1", response, status);
        Task<Reply> Probe(Engine engine, string name) => Commands.Execute(engine, ["nzb-indexer-check", name], token);

        var before = DateTimeOffset.UtcNow;
        await using (var engine = Open())
        {
            PlanProbe(GeekPort, "429 Too Many Requests\r\nRetry-After: 120");
            var first = await Probe(engine, Geek);
            Check(first is { Ok: false, ErrorCode: "indexer_rate_limited", Result: NzbIndexerFailure
                { HttpStatus: 429, RetryAt: { } until } } && until >= before.AddSeconds(120) &&
                until <= DateTimeOffset.UtcNow.AddSeconds(120), "A delta header must become a specific UTC deadline.");
            PlanProbe(FinderPort, "200 OK", $"<error code='100' description='{FixtureKey(FinderPort)}'/>");
            var denied = await Probe(engine, Finder);
            Check(denied is { Ok: false, ErrorCode: "indexer_key_rejected", Result: NzbIndexerFailure
                { NewznabCode: 100, RetryAt: null } } &&
                !JsonSerializer.Serialize(denied).Contains(FixtureKey(FinderPort)), "A denied key must stay private.");
        }
        await using (var reopened = Open())
        {
            // No response is scheduled for Geek. Any connection attempt fails the script.
            var again = await Probe(reopened, Geek);
            Check(again is { Ok: false, ErrorCode: "indexer_rate_limited" }, "The wait survives reopening.");
            http.Expect(FinderPort, $"GET /api?t=search&q={Term}&limit=80&apikey={FixtureKey(FinderPort)}&extended=1 HTTP/1.1",
                Empty, "200 OK");
            var both = await reopened.SearchFiltered(new(Term, ["service:" + Geek, "service:" + Finder]), token);
            var limited = both.Sources!.Single(s => s.Name == Geek);
            Check(limited is { Phase: SearchSourcePhase.Failed, IndexerFailure.HttpStatus: 429 } &&
                new SearchSourceUpdate(limited).ForRetry().PreviousAttempts.Single().IndexerFailure == limited.IndexerFailure &&
                both.Sources!.Single(s => s.Name == Finder).Phase == SearchSourcePhase.Completed,
                "A blocked source must neither interrupt another service nor lose its attempt details.");

            var date = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 90);
            PlanProbe(AbnzbPort, $"503 Service Unavailable\r\nRetry-After: {date:R}");
            var unavailable = await Probe(reopened, Abnzb);
            Check(unavailable is { ErrorCode: "indexer_unavailable", Result: NzbIndexerFailure
                { HttpStatus: 503, RetryAt: { } retry } } && retry == date, "The absolute date must be respected.");
            PlanProbe(FinderPort, "429 Too Many Requests\r\nRetry-After: invalid");
            Check((await Probe(reopened, Finder)).Result is NzbIndexerFailure { RetryAt: null }, "Never invent a deadline.");
            PlanProbe(FinderPort, "200 OK");
            Check((await Probe(reopened, Finder)).Ok, "A malformed header must not permanently block an indexer.");
        }
        var state = Storage.Read();
        Check(state.NzbIndexerWaits.Count == 2, "Persist exactly the two explicit waits.");
        foreach (var key in state.NzbIndexerWaits.Keys.ToArray())
            state.NzbIndexerWaits[key] = state.NzbIndexerWaits[key] with { RetryAt = before.AddMinutes(-1) };
        Storage.Save(state);
        await using (var expired = Open())
        {
            PlanProbe(GeekPort, "200 OK");
            Check((await Probe(expired, Geek)).Ok, "Expired waits must not block a fresh request.");
        }
        http.Verify();
        Console.WriteLine("Newznab 429 and 503 deadlines survive restart, isolate providers and expire without a retry loop.");
    }

    private static async Task CheckWorkflow()
    {
        const string metadata = "<nzb><file><segments><segment number='1'>offline-indexer@example.test</segment></segments></file></nzb>";
        var digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(metadata)));
        var state = new State();
        state.Settings.UnsafeRouting = true;
        state.Settings.RequireApplicationVpn = false;
        state.Settings.DirectServices = ["app"];
        Storage.Save(state);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var token = deadline.Token;

        using var http = new OfflineHttpScript();
        await using var engine = new Engine(false, allowLocalTestProxy: false, offlineFixture: true, loopbackFixtureConnect: http.Connect);
        foreach (var (name, port) in new[] { (Geek, GeekPort), (Finder, FinderPort), (Abnzb, AbnzbPort) })
            engine.SaveNzbIndexer(null, name, $"http://127.0.0.1:{port}/api", FixtureKey(port));

        const string invalidResponse = "<html><head/><body>Login page</body></html>";
        ExpectSearch(GeekPort, $"""
            <rss version="2.0" xmlns:n="http://www.newznab.com/DTD/2010/feeds/attributes/"><channel><item>
              <title>Fixture.Show.S02E04.1080p</title>
              <enclosure url="http://127.0.0.1:{GeekPort}{DownloadPath}" type="application/x-nzb" length="32" />
              <n:attr name="category" value="5070" />
            </item></channel></rss>
            """);
        ExpectSearch(FinderPort, Empty);
        ExpectSearch(AbnzbPort, invalidResponse);
        var result = await engine.SearchFiltered(new(Term, ["service:" + Geek, "service:" + Finder, "service:" + Abnzb],
            Kind: "nzb") { Network = "Usenet" }, token);
        var hit = result.Hits.Single();
        Check(hit is { Source: Geek, Kind: "nzb", Category: ContentCategories.Anime, LinkHost: "127.0.0.1" } &&
            hit.Link.StartsWith("multitunneldl-search:", StringComparison.Ordinal) &&
            !hit.Link.Contains(LinkToken, StringComparison.Ordinal), "The hit lost its origin or exposed a download token.");
        Check(result.Sources?.Single(source => source.Name == Geek) is { Phase: SearchSourcePhase.Completed, Count: 1 } &&
            result.Sources.Single(source => source.Name == Finder) is { Phase: SearchSourcePhase.Completed, Count: 0 },
            "A hit and a valid empty feed must both complete even when another indexer fails.");
        Check(result.Sources?.Single(source => source.Name == Abnzb) is { Phase: SearchSourcePhase.Failed, Count: 0 } &&
            result.Errors.Single().Contains("does not contain a Newznab search feed", StringComparison.Ordinal),
            "An HTML login page returned as HTTP 200 was silently accepted instead of reported as a failed indexer.");

        foreach (var (status, body, expected) in new[]
        {
            ("200 OK", $"<error code='100' description='{FixtureKey(AbnzbPort)}' />", "rejected the API key"),
            ("200 OK", "<error code='500' />", "account limit"),
            ("403 Forbidden", "", "HTTP 403"),
            ("429 Too Many Requests", "", "request limit (HTTP 429)"),
            ("200 OK", "<rss", "did not provide a valid Newznab-XML")
        })
        {
            ExpectSearch(AbnzbPort, body, status);
            var failed = await engine.SearchFiltered(new(Term, ["service:" + Abnzb]), token);
            Check(failed is { Hits.Length: 0, Sources: [{ Phase: SearchSourcePhase.Failed }] } &&
                failed.Errors.Single().Contains(expected, StringComparison.Ordinal) &&
                !failed.Errors[0].Contains(FixtureKey(AbnzbPort), StringComparison.Ordinal),
                $"Normal search must report the indexer failure: {expected}.");
            await VerifyProbe(AbnzbPort, Abnzb, body, status, expected);
        }
        await VerifyProbe(GeekPort, Geek, Empty, "200 OK");
        await VerifyProbe(FinderPort, Finder, Empty, "200 OK");
        await VerifyProbe(AbnzbPort, Abnzb, Empty, "200 OK");
        ExpectSearch(AbnzbPort, Empty);
        var recovered = await engine.SearchFiltered(new(Term, ["service:" + Abnzb]), token);
        Check(recovered is { Hits.Length: 0, Errors.Length: 0, Sources: [{ Phase: SearchSourcePhase.Completed }] },
            "A later valid search must clear the indexer's error.");
        Console.WriteLine("Multi-indexer search distinguishes valid empty feeds, access failures, quotas and invalid replies.");

        var selection = new SearchTransferInput(hit.Kind, hit.Link, hit.Source, Category: hit.Category) { InspectNzb = true };
        Expect(GeekPort, DownloadPath, metadata);
        var review = (await engine.PlanSearchDownload(selection, token)).Single();
        Check(review.NzbReview is not null && review.NzbManifest is { Articles: 1 } &&
            review.NzbManifest.ContentSha256 == digest && review.NzbMetadata is { Source: Geek, Host: "127.0.0.1", RouteId: "local" },
            "Review must show the expected bytes and metadata route.");
        var approved = selection with { Route = "auto", NzbReviewId = review.NzbReview!.Id, ExpectedNzbSha256 = digest };
        try
        {
            await engine.QueueSearchDownload(approved with { ExpectedNzbSha256 = new string('0', 64) }, token);
            throw new InvalidOperationException("A different expected SHA-256 was accepted.");
        }
        catch (NzbRevisionChangedException) when (engine.ListTasks().Length == 0) { }

        await engine.QueueSearchDownload(approved, token);
        var task = Engine.SavedTaskDetails(engine.ListTasks().Single().Id);
        Check(task.Task is { Status: "paused", SearchSource: Geek, Category: ContentCategories.Anime } &&
            task.NzbMetadata is { Source: Geek, Host: "127.0.0.1", RouteId: "local", ReusedReview: true } &&
            task.NzbManifest?.ContentSha256 == digest &&
            !JsonSerializer.Serialize(task, Storage.Json).Contains(LinkToken, StringComparison.Ordinal) &&
            Convert.FromBase64String(Storage.Read().Jobs.Single().NzbData!).AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(metadata)),
            "The paused task must persist the approved bytes, indexer, category and protected acquisition evidence.");
        http.Verify();
        Console.WriteLine("The approved hit entered the native queue paused with the original bytes and no second indexer request.");

        async Task VerifyProbe(int port, string name, string body, string status, string? expected = null)
        {
            Expect(port, $"/api?t=search&q=MultiTunnelDL-Test&limit=1&apikey={FixtureKey(port)}", body, status);
            try
            {
                await engine.CheckNzbIndexer(name, token);
                Check(expected is null, "An invalid response passed the connection check.");
            }
            catch (IOException error) when (expected is not null && error.Message.Contains(expected, StringComparison.Ordinal) &&
                !error.Message.Contains(FixtureKey(port), StringComparison.Ordinal)) { }
        }

        void ExpectSearch(int port, string body, string status = "200 OK") =>
            Expect(port, $"/api?t=search&q={Term}&limit=80&apikey={FixtureKey(port)}&extended=1", body, status);

        void Expect(int port, string path, string body, string status = "200 OK") =>
            http.Expect(port, $"GET {path} HTTP/1.1", body, status);
    }

    private static string FixtureKey(int port) => $"offline-indexer-{port}";

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
