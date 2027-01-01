using System.Globalization;
using System.Text.Json;
using MultiTunnelDL.Core;

internal static class SearchWorkflowOfflineChecks
{
    private const string Main = "Fixture A";
    private const string Alternate = "Fixture B";
    private const string RetrySource = "Fixture C";
    private const string Hash = "0123456789abcdef0123456789abcdef01234567";
    private const string NewHash = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string Title = "Fixture.Series.S02E04.1080p.mkv";

    internal static Task Run(string folder) => NzbLoopbackOfflineChecks.WithEmptyStorage(folder, CheckWorkflow);

    private static async Task CheckWorkflow(string folder)
    {
        ContentCategoryChecks.CheckClassification(folder);
        var storage = new State();
        storage.Settings.UnsafeRouting = true;
        storage.Settings.RequireApplicationVpn = false;
        storage.Settings.DirectServices = ["app"];
        Storage.Save(storage);

        Check(ContentFileTypes.Matches(ContentFileTypes.ExtensionOf("Toolkit.TAR.XZ"), "archives") &&
            ContentFileTypes.ExtensionOf("Toolkit.TAR.XZ") == ".tar.xz" &&
            ContentFileTypes.Matches(ContentFileTypes.ExtensionOf("Reader.epub"), "books") &&
            ContentFileTypes.Matches(ContentFileTypes.ExtensionOf("Reader.epub"), "documents") &&
            ContentFileTypes.Matches(ContentFileTypes.ExtensionOf("Code.PS1"), "code") &&
            ContentFileTypes.ExtensionOf("Unknown.transport") is null, "The shared file-type filter must cover compound, overlapping and unknown extensions.");

        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = limit.Token;
        using var http = new OfflineHttpScript();
        SearchRunOrigin? origin = null;
        string? queuedId = null;
        await using (var engine = new Engine(false, allowLocalTestProxy: false, offlineFixture: true, loopbackFixtureConnect: http.Connect))
        {
            foreach (var (name, port) in new[] { (Main, 39230), (Alternate, 39231), (RetrySource, 39232) })
                engine.SaveService(name, "torznab", $"http://127.0.0.1:{port}/api", $"test-{port}", "");

            await CheckDefaultSources(engine, http, token);

            var query = new SearchQuery("series", ["service:" + Main, "service:" + Alternate, "service:" + RetrySource],
                ContentCategories.Anime, "torrent", new(Language: "German", Height: 1080, Season: 2, Episode: 4),
                Order: "seeders", Limit: 1) { FileType = "video", Network = "BitTorrent" };
            var original = await Command<SearchPreset>("search-presets", "save", Json(new SearchPresetUpdate("Anime fixture", query)));
            var edited = await Command<SearchPreset>("search-presets", "save",
                Json(new SearchPresetUpdate("Reviewed anime", query, original.Id, original.Revision)));
            var saved = Engine.SavedSearchPresets().Single();
            Check(saved.Id == edited.Id && saved.Revision == edited.Revision && saved.Query.FileType == "video" &&
                saved.Query.Media == query.Media && engine.SearchRuns().Length == 0, "Saving or reading a preset must retain its filters without starting a search.");
            var obsolete = await Commands.Execute(engine, ["search-presets", "start", original.Id,
                Json(new SearchPresetStart(ExpectedRevision: original.Revision))], token);
            Check(!obsolete.Ok && engine.SearchRuns().Length == 0, "An obsolete preset revision must be rejected before the search starts.");

            Expect(39230, Feed(Item(Title, Hash, "A", 20, "de", 1080), Item("Fixture.S02E04.720p.mkv", NewHash, "low", 1000, "de", 720)));
            Expect(39231, Feed(Item(Title, Hash, "B", 8, "de", 1080), Item(Title, NewHash, "language", 900, "ja", 1080)));
            Expect(39232, "", "503 Service Unavailable");
            var started = await Command<SearchRunStatus>("search-presets", "start", saved.Id, Json(new SearchPresetStart(ExpectedRevision: saved.Revision)));
            var page = await CompleteRun(started.Id);
            Check(page is { Total: 1, Hits: [{ Source: Main, OtherSources: [{ Source: Alternate }] }] } &&
                page.Run.Sources.Single(source => source.Name == RetrySource).CanRetry, "Filtering must happen before merging and limiting, while preserving the eligible alternate source.");
            long revision = page.Run.Revision;
            var choice = await Command<SearchRunHit>("search-runs", "hit", started.Id, revision.ToString(CultureInfo.InvariantCulture), "0", "1");
            Check(choice is { SourceCount: 2, Source.Source: Alternate } &&
                choice.Source.Link.EndsWith("&dn=B", StringComparison.Ordinal), "The second source must refer to its own link.");
            var input = new SearchRunTransferInput(started.Id, revision, 0, SourceIndex: 1, Tags: ["German"]);
            var reviewed = (await Command<SearchDownloadPlan[]>("search-runs", "plan", Json(input))).Single();
            Check(reviewed is { Source: Alternate, Category: ContentCategories.Anime, Media: { Season: 2, Height: 1080 },
                SearchRunOrigin: { SourceIndex: 1, Source: Alternate } } && reviewed.SearchRunOrigin.Revision == revision,
                "The paused intake preview must preserve source, classification and selected revision.");

            Expect(39232, Feed(Item(Title, NewHash, "new", 100, "de", 1080)));
            var retry = await Command<SearchRunStatus>("search-runs", "retry", started.Id, "service:" + RetrySource);
            Check(retry.Attempt == 2, "Only the failed source should need a second attempt.");
            var latest = await CompleteRun(started.Id);
            Check(latest is { Total: 1, Hits: [{ Source: RetrySource }] } && latest.Run.Revision > revision,
                "The retried source should update the current limited page without replacing the reviewed revision.");
            var stale = await Commands.Execute(engine, ["search-runs", "queue", Json(input with
            { Revision = latest.Run.Revision + 1, Route = "auto" })], token);
            Check(!stale.Ok && engine.ListTasks().Length == 0, "An unknown hit revision cannot enqueue a task.");
            await Command<object>("search-runs", "queue", Json(input with { Route = "auto" }));
            var queued = engine.ListTasks().Single();
            origin = queued.SearchRunOrigin;
            queuedId = queued.Id;
            Check(queued is { Status: "paused", SearchSource: Alternate, Category: ContentCategories.Anime, Tags: ["German"] } &&
                origin == reviewed.SearchRunOrigin && Storage.Read().Jobs.Single().Url.EndsWith("&dn=B", StringComparison.Ordinal),
                "Queueing the reviewed choice must keep the original alternate even after the results move.");
            http.Verify();

            async Task<T> Command<T>(params string[] args)
            {
                var reply = await Commands.Execute(engine, args, token);
                if (reply is { Ok: true, Result: T result }) return result;
                throw new InvalidOperationException(reply.Error ?? $"Unexpected result for {args[0]}.");
            }

            async Task<SearchRunPage> CompleteRun(string id)
            {
                while (engine.SearchRuns().Single(run => run.Id == id).FinishedAt is null)
                    await Task.Delay(10, token);
                return await Command<SearchRunPage>("search-runs", "results", id, "0", "10");
            }

            void Expect(int port, string response, string status = "200 OK") =>
                http.Expect(port, $"GET /api?t=search&q=series&limit=80&apikey=test-{port}&extended=1 HTTP/1.1", response, status);
        }

        var completed = Storage.Read();
        var job = completed.Jobs.Single();
        string output = Path.Combine(folder, $"mtdl-search-{Guid.NewGuid():N}.mkv");
        try
        {
            await File.WriteAllBytesAsync(output, "offline fixture"u8.ToArray(), token);
            job.Status = "Finished";
            job.File = output;
            job.CompletedAt = DateTimeOffset.UtcNow;
            Storage.Save(completed);
            var library = Engine.SavedLibraryDownloads(new(Category: ContentCategories.Anime, SearchProvider: Alternate,
                GroupBy: "source") { Constraints = new() { FileType = "video" } });
            Check(library is { Total: 1, Items: [{ Group: { Kind: "source", Name: Alternate } }] } &&
                library.Items[0].Task.Id == queuedId && library.Items[0].Task.SearchRunOrigin == origin &&
                Engine.SavedLibraryDownloads(new(SearchProvider: Main)).Total == 0,
                "The saved library must find the completed fixture by the selected source and file type.");
        }
        finally { File.Delete(output); }
        Console.WriteLine("Search presets, media filters, alternate source choice, pinned revision, paused queue and shared library filters verified in memory.");
    }

    private static async Task CheckDefaultSources(Engine engine, OfflineHttpScript http, CancellationToken token)
    {
        const string usenet = "Fixture Newznab";
        foreach (var provider in engine.TorrentSearchProviders().Where(provider => provider.Enabled &&
            provider.Name is not (Main or Alternate or RetrySource)))
            engine.SetTorrentSearchProvider(provider.Id, false);
        // This fixture deliberately supplies exactly four loopback-only in-memory sources.
        // Public sites use a separate injected HTTP handler in NzbIndexerSearchOfflineChecks.
        foreach (var site in engine.PublicNzbIndexers())
            engine.SetPublicNzbIndexer(site.Id, false);
        engine.SaveNzbIndexer(null, usenet, "http://127.0.0.1:39233/api", "test-39233");
        var expected = new[] { Main, Alternate, RetrySource, usenet }.Select(name => "service:" + name);
        Check(engine.SearchSources().Select(source => source.Id).ToHashSet(StringComparer.Ordinal).SetEquals(expected),
            "The offline default search requires only its four simulated sources.");
        foreach (int port in new[] { 39230, 39231, 39232 })
            http.Expect(port, $"GET /api?t=search&q=mixed&limit=80&apikey=test-{port}&extended=1 HTTP/1.1",
                port == 39230 ? Feed(Item("Fixture Show.S01E04.mkv", Hash, "A", 20, "de", 1080)) : Feed());
        http.Expect(39233, "GET /api?t=search&q=mixed&limit=80&apikey=test-39233&extended=1 HTTP/1.1", Feed("""
            <item><title>Fixture Film 1080p.mkv</title>
              <enclosure url="http://127.0.0.1:39233/get.nzb" type="application/x-nzb" />
              <n:attr name="category" value="2040" />
            </item>
            """));
        var reply = await Commands.Execute(engine, ["search-filtered", Json(new SearchQuery("mixed"))], token);
        Check(reply is { Ok: true, Result: SearchResults results } &&
            results.Hits.Any(hit => hit is { Kind: "nzb", Source: usenet, Category: ContentCategories.Movies }) &&
            results.Hits.Any(hit => hit is { Kind: "torrent", Source: Main }) &&
            results is { Sources.Length: 4, Errors.Length: 0 },
            "Default search must ask all configured sources together and preserve distinct protocols and categories.");
        http.Verify();
        Console.WriteLine("The default search contacted all four simulated sources and retained both protocol categories.");
    }

    private static string Feed(params string[] items) =>
        "<rss xmlns:n='http://www.newznab.com/DTD/2010/feeds/attributes/'><channel>" + string.Concat(items) + "</channel></rss>";

    private static string Item(string title, string hash, string display, int seeders, string language, int height) => $"""
        <item><title>{title}</title>
        <n:attr name="magneturl" value="magnet:?xt=urn:btih:{hash}&amp;dn={display}" />
        <n:attr name="seeders" value="{seeders}" /><n:attr name="category" value="5070" />
        <n:attr name="language" value="{language}" /><n:attr name="resolution" value="{height}p" />
        </item>
        """;

    private static string Json<T>(T value) => JsonSerializer.Serialize(value, Storage.Json);

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
