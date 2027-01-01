using System.Net;
using System.Text;
using MultiTunnelDL.Core;

internal static class LinkCollectorOfflineChecks
{
    internal static async Task Run(string directory)
    {
        string[] rules = ["host: blocked.example", "name-regex: ^draft-[0-9]+\\.zip$", "allow url: /public/"];
        const string allowed = "https://blocked.example/public/draft-7.zip";
        const string blockedHost = "https://blocked.example/private/file.zip";
        const string blockedName = "https://outside.example/draft-8.zip";
        var preview = Engine.PreviewDownloadLinkFilters(rules, allowed, null);
        Check(preview is { Blocked: false, Rule: "allow url: /public/" }, "An allow rule overrides host and name exclusions.");
        Check(Engine.PreviewDownloadLinkFilters(rules, blockedHost, null).Blocked, "The host exclusion still applies.");
        Check(Engine.PreviewDownloadLinkFilters(rules, "https://example.invalid/a", "draft-32.zip").Blocked,
            "Preview can test a supplied filename without resolving a URL.");
        Reject(() => Engine.PreviewDownloadLinkFilters(["url-regex: (?<=bad)path"], allowed, null));

        await using var engine = new Engine(false, allowLocalTestProxy: false, offlineFixture: true);
        engine.SaveDownloadLinkFilters(rules);
        Check(Storage.Read().DownloadLinkFilters.Select(filter => filter.ToString()).SequenceEqual(rules), "Filter storage round trip");
        var analysis = await engine.AnalyzeDownloads([new(allowed), new(blockedHost), new(blockedName)], default);
        Check(analysis.Downloads is [var draft] && draft.Link == allowed && analysis.Issues.Length == 2, "Desktop intake uses the new matching rules.");
        engine.QueuePreparedDownloads(analysis.Downloads, [null], new(StartPaused: true));
        engine.Add([blockedHost, blockedName, "https://blocked.example/public/approved.zip"]);
        Check(Storage.Read().Jobs.Count == 2, "CLI and Desktop both block the same links.");

        const string queuedProbe = "https://outside.example/new-queue-preview-file.zip";
        var queueInput = new DownloadQueueLinksInput([allowed, "invalid URL", queuedProbe, queuedProbe, blockedHost], Package: "Review fixture");
        var queuePreview = (DownloadQueuePreview)await engine.QueueDownloadLinks(queueInput, preview: true, default);
        Check(!queuePreview.CanCommit && queuePreview.Ready == 1 && queuePreview.Duplicates == 2 && queuePreview.Blocked == 2 &&
            queuePreview.Items is [{ Input: 1, ExistingTaskId: not null }, { Input: 2, Code: "invalid-input" },
                { Input: 3, Package: "Review fixture", StartPaused: true }, { Input: 4, DuplicateOfInput: 3 },
                { Input: 5, Code: "link-filter" }] && Storage.Read().Jobs.Count == 2,
            "Queue preview preserves every source row without modifying jobs.");
        try
        {
            await engine.QueueDownloadLinks(new([queuedProbe, blockedHost]), preview: false, default);
            throw new InvalidOperationException("A blocked row did not cancel the full commit.");
        }
        catch (DownloadQueueSelectionException error) when (error is { Input: 2, Code: "link-filter" }) { }
        Check(Storage.Read().Jobs.Count == 2, "A blocked row left the existing queue intact.");
        var validQueue = new DownloadQueueLinksInput([queuedProbe, queuedProbe, allowed]);
        var savedPreview = (DownloadQueuePreview)await Engine.QueueSavedDownloadLinks(validQueue, preview: true, default);
        Check(savedPreview is { CanCommit: true, Ready: 1, Duplicates: 2 } && Storage.Read().Jobs.Count == 2,
            "The closed application can preview the saved queue without modifying it.");
        try
        {
            await engine.QueueDownloadLinks(validQueue with { Priority = 2, ExpectedRevision = savedPreview.Revision }, preview: false, default);
            throw new InvalidOperationException("The guarded queue accepted a changed priority.");
        }
        catch (DownloadQueueRevisionException error) when (error.CurrentRevision != savedPreview.Revision) { }
        Check(Storage.Read().Jobs.Count == 2 && savedPreview.Revision?.Length == 64, "A stale queue revision leaves the queue intact.");
        var committed = System.Text.Json.JsonSerializer.SerializeToElement(
            await engine.QueueDownloadLinks(validQueue with { ExpectedRevision = savedPreview.Revision }, preview: false, default), Storage.Json);
        var receipts = committed.GetProperty("items").EnumerateArray().ToArray();
        Check(receipts.Length == 3 && receipts[1].GetProperty("duplicateOfInput").GetInt32() == 1 &&
            receipts[0].GetProperty("taskId").GetString() == receipts[1].GetProperty("taskId").GetString() &&
            engine.ListTasks().Count(task => task.Name == "new-queue-preview-file.zip" && task.Status == "paused") == 1,
            "The commit reports every original row and queues each new URL once, paused.");

        var inbox = Path.Combine(directory, "example.crawljob");
        await File.WriteAllTextAsync(inbox, """
            packageName=Local import
            text=
            https://outside.example/first.zip?sample=x
            https://outside.example/second.zip
            chunks=3
            """);
        var job = (await engine.AnalyzeDownloads([new(inbox, Local: true)], default)).Downloads;
        Check(job.Length == 2 && job.All(item => item.ImportedOptions is { Package: "Local import", HttpConnections: 3 }),
            "Plain Crawljob text can continue across multiple link lines.");
        var single = CrawlJob.Read("""{"text":"https://outside.example/file.zip","packageName":"Single"}"""u8.ToArray());
        Check(single is [{ Options.Package: "Single" }], "Single JSON object treated like one Crawljob group.");
        Check(CrawlJob.Read("""{"text":"https://outside.example/file.zip","deepAnalyseEnabled":0}"""u8.ToArray())
            is [{ DeepAnalysis: false }], "Numeric zero remains a valid disabled Crawljob flag.");
        Reject(() => CrawlJob.Read(Encoding.UTF8.GetBytes("""{"TEXT":"https://example.invalid/a","text":"https://example.invalid/b"}""")));
        var stamped = CrawlJob.Read("""
            text=https://outside.example/archive.zip
            packageName=Abend
            downloadFolder=C:\fixture\<jd:simpledate:yyyy-MM-dd>\<jd:packagename>\
            filename=<jd:simpledate:HH-mm>-<jd:orgfilenamewithoutext>.<jd:orgfiletype>
            """u8.ToArray(), new DateTimeOffset(2026, 12, 13, 15, 4, 0, TimeSpan.FromHours(1)));
        Check(stamped is [{ Options: { PackageFolder: true, Folder: @"C:\fixture\2026-12-13\", NamePattern: "15-04-{name}.{type}" } }],
            "Crawljob imports bounded date and filename tokens without changing package folder semantics.");
        Reject(() => CrawlJob.Read("""
            text=https://outside.example/archive.zip
            downloadFolder=C:\fixture\<jd:env:VALUE>
            """u8.ToArray()));
        var crawlPreview = await engine.PreviewCrawlImport(inbox, default);
        Check(crawlPreview.Entries.Length == 2 && crawlPreview.Entries.All(entry => entry.Connections == 3 && entry.Package == "Local import"),
            "Local Crawljob preview preserves the connections and package in machine-readable fields.");
        var groups = Path.Combine(directory, "groups.crawljob");
        await File.WriteAllTextAsync(groups, """
            [
              {"text":"https://outside.example/allowed-group-one.zip","packageName":"First"},
              {"text":"invalid", "downloadPassword":"password-must-stay-private"},
              {"text":"https://outside.example/bad-folder.zip","downloadFolder":"relative"},
              {"text":"https://outside.example/allowed-group-four.zip","packageName":"Fourth","extractPasswords":["archive-pass"]}
            ]
            """);
        var mixed = await engine.PreviewCrawlImport(groups, default);
        Check(mixed.Entries.Select(entry => entry.Group).SequenceEqual([1, 4]) &&
            mixed.Issues.Select(issue => issue.Group).SequenceEqual([2, 3]) &&
            mixed.Entries[1].HasArchivePasswords &&
            !System.Text.Json.JsonSerializer.Serialize(mixed).Contains("archive-pass", StringComparison.Ordinal),
            "Valid Crawljob groups survive malformed siblings and carry stable group positions without credential disclosure.");
        var selection = new CrawlImportSelection(mixed.Revision, [4]);
        var chosen = await engine.PreviewCrawlImport(groups, selection, default);
        Check(chosen.Entries is [{ Group: 4, HasArchivePasswords: true }] && chosen.Groups is [4] && chosen.Issues.Length == 0,
            "Selected Crawljob groups can be reviewed by revision without other groups.");
        Check(chosen is { PlanRevision.Length: 64, Queue.CanCommit: true }, "The selected Crawljob has a commit-ready queue revision.");
        engine.SetPackageRules([new("Output changed", FileNameContains: "allowed-group-four", Apply: new(NamePattern: "changed-{name}.{ext}"))]);
        try
        {
            await engine.QueueCrawlImport(groups, "auto", selection with { ExpectedPlanRevision = chosen.PlanRevision }, default);
            throw new InvalidOperationException("The old Crawljob plan accepted a changed package rule.");
        }
        catch (DownloadQueueRevisionException error) when (error.CurrentRevision != chosen.PlanRevision) { }
        Check(engine.ListTasks().All(task => !task.Name.Contains("allowed-group-four", StringComparison.Ordinal)),
            "A stale Crawljob plan does not add a task.");
        engine.SetPackageRules([]);
        await engine.QueueCrawlImport(groups, "auto", selection with { ExpectedPlanRevision = chosen.PlanRevision }, default);
        Check(Storage.Read().Jobs.Count(job => job.Url.Contains("allowed-group", StringComparison.Ordinal)) == 1 &&
            Storage.Read().Jobs.Any(job => job.Url.EndsWith("allowed-group-four.zip", StringComparison.Ordinal) && job.Status == "Paused"),
            "Only the reviewed Crawljob group was queued paused.");
        await File.AppendAllTextAsync(groups, Environment.NewLine);
        try
        {
            await engine.QueueCrawlImport(groups, "auto", new(mixed.Revision, [1]), default);
            throw new InvalidOperationException("A changed Crawljob was queued using the original preview revision.");
        }
        catch (FormatException) { }
        await CheckAutomaticCrawl(engine, directory);
        await CheckBrowserCapture(engine);
        await CheckCrawlPageExpansion(engine, directory);
        await CheckPageLinks();
        Console.WriteLine("Offline link filtering, browser capture, webpage link extraction, and Crawljob imports verified.");
    }

    private static async Task CheckCrawlPageExpansion(Engine engine, string directory)
    {
        var path = Path.Combine(directory, "deep.crawljob");
        await File.WriteAllTextAsync(path, """
            {"text":"https://archive.example/landing\nhttps://archive.example/direct.zip",
             "deepAnalyseEnabled":true,"packageName":"Bündel","chunks":2,"enabled":false}
            """);
        var pending = await engine.AnalyzeDownloads([new(path, Local: true)], default);
        Check(pending.UninspectedPageCount == 1 && pending.Downloads is [{ Link: "https://archive.example/direct.zip" }] &&
            pending.Issues.Length == 0, "Deep Crawljob analysis waits for consent and preserves direct downloads.");
        int visited = 0;
        var expanded = await engine.InspectCrawlPages(pending, (url, _) =>
        {
            Check(url == "https://archive.example/landing", "Only the identified page is fetched.");
            visited++;
            return Task.FromResult(new PageLinks(url,
                [new("https://archive.example/direct.zip", "File"), new("https://archive.example/included.zip", "File"),
                 new("https://blocked.example/excluded.zip", "File")], Truncated: false));
        }, default);
        Check(visited == 1 && expanded.UninspectedPageCount == 0 && expanded.Downloads.Length == 2 &&
            expanded.Downloads[1] is { Link: "https://archive.example/included.zip",
                ImportedOptions: { StartPaused: true, Package: "Bündel", HttpConnections: 2 } } &&
            expanded.Issues is [{ Reason: "Durch einen Linkfilter ausgeschlossen." }],
            "The accepted expansion keeps package options, checks filters and deduplicates direct URLs.");
    }

    private static async Task CheckPageLinks()
    {
        var page = new Uri("https://archive.example/redirect");
        using var handler = new PageFixture();
        using var http = new HttpClient(handler);
        var preview = await Engine.ReadPageLinks(http, page, default);
        Check(preview.Page == "https://archive.example/collection/page" && !preview.Truncated &&
            preview.Links.Select(link => link.Url).SequenceEqual([
                "https://archive.example/package.zip?a=1&b=2",
                "https://media.example/playlist.m3u8",
                "https://archive.example/collection/signed?ticket=test",
                "magnet:?xt=urn:btih:0123456789abcdef0123456789abcdef01234567"]),
            $"Relative addresses, media, magnet, and download attribute work. Found {string.Join(", ", preview.Links.Select(link => link.Url))}.");
        Check(handler.Paths.SequenceEqual(["/redirect", "/collection/page"]),
            "The fixture fetches the page only, never any discovered links.");
        try
        {
            await Engine.ReadPageLinks(http, new Uri(page, "/external"), default);
            throw new InvalidOperationException("Expected cross-origin redirect rejection.");
        }
        catch (IOException error) when (error.Message.Contains("Other source", StringComparison.Ordinal)) { }
        Check(handler.Paths[^1] == "/external", "Cross-origin redirect stopped before following.");
        var larger = await Engine.ReadPageLinks(http, new Uri(page, "/many"), default);
        Check(larger is { Truncated: true, Links.Length: 50 }, "Extracted links are capped and the result indicates truncation.");
        var oversized = await Engine.ReadPageLinks(http, new Uri(page, "/large"), default);
        Check(oversized is { Truncated: true, Links.Length: 0 }, "The response read stops before the trailing link.");
    }

    private sealed class PageFixture : HttpMessageHandler
    {
        public List<string> Paths { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string path = request.RequestUri!.AbsolutePath;
            Paths.Add(path);
            if (path is "/redirect" or "/external")
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = path == "/redirect" ? new("/collection/page", UriKind.Relative) : new("https://other.example/page");
                return Task.FromResult(redirect);
            }
            string html = path switch
            {
                "/collection/page" => """
                    <base href="https://irrelevant.example/"><!-- <a href="/comment.zip"> -->
                    <script>let a = '<a href="/script.zip">';</script>
                    <textarea><a href="/form.zip"></textarea>
                    <a title="unrelated > text" HREF='../package.zip?a=1&amp;b=2#preview'>Package</a>
                    <a href='../package.zip?a=1&amp;b=2'>Duplicate</a>
                    <source src=https://media.example/playlist.m3u8>
                    <a DOWNLOAD href="signed?ticket=test">Download</a>
                    <a href="magnet:?xt=urn:btih:0123456789abcdef0123456789abcdef01234567">Magnet</a>
                    <a href="https://localhost/internal.zip">Local</a>
                    <a href="http://archive.example/clear.zip">Insecure</a>
                    <a href="javascript:alert(1)" download>Script</a>
                    <a data-href="/missing.zip">Missing</a>
                    <!-- <a href="/unterminated-comment.zip">
                    """,
                "/many" => string.Concat(Enumerable.Range(1, 51).Select(i => $"<a href='/file-{i}.zip'>file</a>")),
                "/large" => new string(' ', 512 * 1024 + 1) + "<a href='/outside.zip'>file</a>",
                _ => throw new InvalidOperationException("Unexpected fixture request.")
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(html, Encoding.UTF8, "text/html")
            });
        }
    }

    internal static Task RunBrowserCapture(string folder) =>
        NzbLoopbackOfflineChecks.WithEmptyStorage(folder, async _ =>
        {
            await using var engine = new Engine(false, allowLocalTestProxy: false, offlineFixture: true);
            await CheckBrowserCapture(engine);
            Console.WriteLine("Offline browser capture, review, dismissal and queue receipts passed.");
        });

    private static async Task CheckBrowserCapture(Engine engine)
    {
        engine.AcceptBrowserIntake = true;
        engine.StageAutomaticBrowserDownload("https://download.example/one.torrent");
        Check(engine.TakeBrowserIntake().Length == 0, "Browser downloads require an explicit rule.");
        engine.SaveBrowserDownloadCapture(true, ["download.example"], ["torrent", ".nzb"]);
        foreach (var address in new[]
        {
            "https://other.example/one.torrent", "https://download.example.other.example/one.torrent",
            "https://download.example/one.exe", "http://download.example/one.torrent",
            "https://user:password@download.example/one.torrent", "https://sub.download.example/one.torrent"
        }) engine.StageAutomaticBrowserDownload(address);
        const string secondLink = "https://download.example/another.nzb?fixture=never-in-receipt";
        const string captureId = "browser-fixture-transfer";
        engine.StageAutomaticBrowserDownload(secondLink, captureId);
        engine.StageAutomaticBrowserDownload(secondLink, captureId);
        try
        {
            engine.StageAutomaticBrowserDownload("https://download.example/different.nzb", captureId);
            throw new InvalidOperationException("A browser capture ID must not accept a different link.");
        }
        catch (BrowserCaptureConflictException) { }
        var allStaged = engine.TakeBrowserIntake();
        Check(allStaged.Length == 2, "Replayed automatic browser messages are staged only once.");
        var automatic = allStaged.Single(item => item.BrowserOrigin?.CaptureId == captureId);
        engine.CompleteBrowserIntake([automatic]);
        var receipt = engine.BrowserCaptureReceipts().Receipts.Single(item => item.CaptureId == captureId);
        Check(receipt.Status == "dismissed" && !System.Text.Json.JsonSerializer.Serialize(receipt).Contains("never-in-receipt", StringComparison.Ordinal),
            "Closed automatic capture remains visible without its URL or query.");
        Check(Engine.SavedBrowserCaptureReceiptById(captureId) == receipt, "Dismissed captures must survive desktop restarts.");
        engine.SaveBrowserDownloadCapture(false, ["download.example"], ["torrent", ".nzb"]);
        var replay = System.Text.Json.JsonSerializer.SerializeToElement(engine.StageAutomaticBrowserDownload(secondLink, captureId), Storage.Json);
        Check(replay.GetProperty("receipt").GetProperty("status").GetString() == "dismissed" && !replay.GetProperty("requiresRouteSelection").GetBoolean(),
            "A known capture must return its terminal receipt even after the automatic policy is disabled.");
        engine.SaveBrowserDownloadCapture(true, ["download.example"], ["torrent", ".nzb"]);
        var staged = allStaged.Where(item => item != automatic).ToArray();
        Check(staged is [{ Value: "https://sub.download.example/one.torrent", BrowserOrigin: {
                Mode: "rule", Host: "sub.download.example", MatchedDomain: "download.example", MatchedExtension: ".torrent" } }],
            "Only the allowed HTTPS file is staged with its matching browser rule.");
        var analyzed = await engine.AnalyzeDownloads(staged, default);
        string pendingId = staged.Single().BrowserOrigin!.CaptureId!;
        var dismissed = engine.DismissBrowserCapture(pendingId);
        Check(dismissed is { Changed: true, Saved: true, Receipt.Status: "cancelled" }, "A pending capture must be individually dismissible.");
        try
        {
            engine.QueuePreparedDownloads(analyzed.Downloads, [null], new(StartPaused: true));
            throw new InvalidOperationException("An open links collector queued a previously dismissed capture.");
        }
        catch (BrowserCaptureClosedException error) when (error.CaptureId == pendingId) { }
        Check(analyzed.Downloads is [{ BrowserOrigin.Mode: "rule" }], "Browser rule survives download preparation.");
        var initial = (await engine.PrepareDownloads([new(secondLink)], default)).Single();
        engine.QueuePreparedDownloads([initial], [null], new(StartPaused: true));
        const string queuedAgain = "already-queued-fixture";
        engine.StageAutomaticBrowserDownload(secondLink, queuedAgain);
        var repeated = await engine.PrepareDownloads(engine.TakeBrowserIntake(), default);
        var queue = engine.QueuePreparedDownloads(repeated, [null], new(StartPaused: true));
        var queueReceipt = System.Text.Json.JsonSerializer.SerializeToElement(queue, Storage.Json);
        Check(queueReceipt.GetProperty("items")[0].GetProperty("taskId").GetString() == initial.Job.Id &&
            queueReceipt.GetProperty("items")[0].GetProperty("status").GetString() == "already-queued",
            "Every selected row receives the actual queued task ID.");
        Check(engine.BrowserCaptureReceiptById(queuedAgain) is { Status: "already-queued", TaskId: var taskId } && taskId == initial.Job.Id,
            "A duplicate browser handoff retains the actual existing task ID.");
        engine.StageBrowserLink("https://download.example/private.zip?token=fixture-secret", null);
        var manual = (await engine.AnalyzeDownloads(engine.TakeBrowserIntake(), default)).Downloads.Single();
        Check(manual.BrowserOrigin is { Mode: "manual", Host: "download.example", MatchedDomain: null } &&
            !System.Text.Json.JsonSerializer.Serialize(manual.BrowserOrigin).Contains("fixture-secret", StringComparison.Ordinal),
            "Manual provenance identifies its HTTPS domain without credentials or a query.");
        Check(Storage.Read().BrowserDownloadCapture is { Enabled: true, Hosts: ["download.example"], Extensions: [".torrent", ".nzb"] },
            "Browser capture rules round trip via storage.");
        engine.AcceptBrowserIntake = false;
        Check(!engine.BrowserDownloadCapture().Enabled, "Automatic intake requires the open desktop window.");
    }

    private static async Task CheckAutomaticCrawl(Engine engine, string directory)
    {
        var inbox = Path.Combine(directory, "inbox");
        Directory.CreateDirectory(inbox);
        var path = Path.Combine(inbox, "incoming.crawljob");
        var invalid = Path.Combine(inbox, "invalid.crawljob");
        await File.WriteAllTextAsync(path, "text=https://example.invalid/auto-first.zip\nautoStart=true\n");
        await File.WriteAllTextAsync(invalid, "invalid");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(-10));
        File.SetLastWriteTimeUtc(invalid, DateTime.UtcNow.AddSeconds(-10));
        engine.SaveCrawlInboxOptions(inbox, badge: false, autoQueue: false);
        await engine.ImportCrawlInbox();
        Check(engine.CrawlInboxReceipts().Length == 0, "Automatic Crawljob import has to be enabled.");
        engine.SaveCrawlInboxOptions(inbox, badge: false, autoQueue: true);
        await engine.ImportCrawlInbox();
        var state = Storage.Read();
        Check(state.Jobs.Single(job => job.Url.EndsWith("auto-first.zip")) is { Status: "Paused" }, "Imported Crawljobs never autostart.");
        Check(state.CrawlInboxReceipts.Any(receipt => receipt is { FileName: "incoming.crawljob", Queued: 1, Details: not null }) &&
            state.CrawlInboxReceipts.Any(receipt => receipt is { FileName: "invalid.crawljob", Queued: 0, Details: not null }),
            "Paused imports and invalid files both persist their receipt.");
        await engine.ImportCrawlInbox();
        Check(Storage.Read().Jobs.Count == state.Jobs.Count && engine.CrawlInboxReceipts().Length == 2, "A second scan is idempotent.");
        await File.WriteAllTextAsync(path, "text=https://example.invalid/auto-second.zip\n");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(-5));
        await engine.ImportCrawlInbox();
        Check(Storage.Read().Jobs.Single(job => job.Url.EndsWith("auto-second.zip")) is { Status: "Paused" } && File.Exists(path),
            "A changed Crawljob is queued and stays in the inbox.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (FormatException) { return; }
        throw new InvalidOperationException("Expected invalid link filter or Crawljob to be rejected.");
    }
}
