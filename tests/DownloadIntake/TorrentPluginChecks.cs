using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using MultiTunnelDL.Core;

internal static class TorrentPluginChecks
{
    private const string Magnet = "magnet:?xt=urn:btih:0123456789abcdef0123456789abcdef01234567";

    internal static async Task Run()
    {
        using var freePort = new TcpListener(IPAddress.Loopback, 0);
        freePort.Start();
        var url = $"http://127.0.0.1:{((IPEndPoint)freePort.LocalEndpoint).Port}/";
        freePort.Stop();
        using var server = new HttpListener();
        server.Prefixes.Add(url);
        server.Start();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var observed = (Search: false, Stopped: false, Removed: false, Paused: false);
        bool pluginEnabled = true;
        bool catalogInstalled = false;
        bool delugeLabelEnabled = false;
        int delugeMutations = 0;
        bool qbitPaused = false;
        int qbitAdds = 0, loginVariant = 0;
        var listener = Task.Run(async () =>
        {
            while (!timeout.IsCancellationRequested)
            {
                var request = await server.GetContextAsync().WaitAsync(timeout.Token);
                using var input = new StreamReader(request.Request.InputStream, Encoding.UTF8);
                var body = await input.ReadToEndAsync(timeout.Token);
                string response;
                switch (request.Request.Url!.AbsolutePath)
                {
                    case "/api/v2/auth/login":
                        Assert(body.Contains("username=fixture") && body.Contains("password=fixture"), "qBittorrent login form");
                        if (loginVariant > 0)
                        {
                            if (loginVariant == 2) request.Response.SetCookie(new Cookie("unrelated", "fixture", "/"));
                            if (loginVariant == 3) request.Response.SetCookie(new Cookie("QBT_SID_39080", "session", "/"));
                            request.Response.StatusCode = 204;
                            request.Response.Close();
                            continue;
                        }
                        request.Response.SetCookie(new Cookie("SID", "qbit-fixture", "/"));
                        response = "Ok.";
                        break;
                    case "/api/v2/search/plugins":
                        Assert(request.Request.Cookies["SID"]?.Value == "qbit-fixture", "qBittorrent session cookie reused");
                        response = $$"""
                        [{"name":"fixture","fullName":"Example Index","version":"2.1","enabled":{{(pluginEnabled ? "true" : "false")}},
                          "supportedCategories":[{"id":"software","name":"Software"}]},
                         {"name":"inactive","fullName":"Inactive","enabled":false}{{(catalogInstalled ? ",{\"name\":\"catalog\",\"fullName\":\"Catalog Fixture\",\"enabled\":true}" : "")}}]
                        """;
                        break;
                    case "/api/v2/search/installPlugin":
                        Assert(WebUtility.UrlDecode(body).Contains("sources=https://raw.githubusercontent.com/example/search/main/catalog.py"),
                            "qBittorrent install request contains the confirmed script URL");
                        catalogInstalled = true;
                        response = "Ok.";
                        break;
                    case "/api/v2/search/enablePlugin":
                        Assert(body.Contains("names=fixture"), "plugin configuration stayed scoped to one name");
                        pluginEnabled = body.Contains("enable=true");
                        response = "Ok.";
                        break;
                    case "/api/v2/search/start":
                        Assert(body.Contains("plugins=fixture") && body.Contains("category=software"), "client sent plugin and category");
                        observed.Search = true;
                        response = """{"id":7}""";
                        break;
                    case "/api/v2/search/status":
                        response = """[{"id":7,"status":"Stopped"}]""";
                        break;
                    case "/api/v2/search/results":
                        response = JsonSerializer.Serialize(new { results = new[] { new { fileName = "Fixture", fileUrl = Magnet, fileSize = 123, nbSeeders = 7 } } });
                        break;
                    case "/api/v2/search/stop":
                        observed.Stopped = true;
                        request.Response.StatusCode = 500;
                        response = "Fixture stop failure";
                        break;
                    case "/api/v2/search/delete":
                        observed.Removed = true;
                        response = "Ok.";
                        break;
                    case "/api/v2/torrents/add":
                        qbitAdds++;
                        if (loginVariant == 3)
                            Assert(request.Request.Cookies["QBT_SID_39080"]?.Value == "session", "New qBittorrent session is reused.");
                        qbitPaused = body.Contains("paused=true") && body.Contains("stopped=true") &&
                            WebUtility.UrlDecode(body).Contains(Magnet);
                        response = "Ok.";
                        break;
                    case "/json":
                        using (var payload = JsonDocument.Parse(body))
                        {
                            var json = payload.RootElement;
                            switch (json.GetProperty("method").GetString())
                            {
                                case "auth.login":
                                    Assert(json.GetProperty("params")[0].GetString() == "fixture", "Deluge authentication request");
                                    request.Response.SetCookie(new Cookie("session", "allowed", "/"));
                                    response = """{"id":1,"result":true,"error":null}""";
                                    break;
                                case "web.get_plugins":
                                    Assert(request.Request.Cookies["session"]?.Value == "allowed", "Deluge session cookie reused");
                                    response = """{"id":1,"result":{"available_plugins":["Scheduler","Label"],"enabled_plugins":["Label"]},"error":null}""";
                                    break;
                                case "web.connected":
                                    response = """{"id":1,"result":true,"error":null}""";
                                    break;
                                case "core.get_available_plugins":
                                    response = """{"id":1,"result":["Label","Blocklist"],"error":null}""";
                                    break;
                                case "core.get_enabled_plugins":
                                    response = delugeLabelEnabled
                                        ? """{"id":1,"result":["Blocklist","Label"],"error":null}"""
                                        : """{"id":1,"result":["Blocklist"],"error":null}""";
                                    break;
                                case "core.enable_plugin":
                                case "core.disable_plugin":
                                    Assert(json.GetProperty("params")[0].GetString() == "Label", "Only the requested daemon plugin is modified");
                                    delugeLabelEnabled = json.GetProperty("method").GetString() == "core.enable_plugin";
                                    delugeMutations++;
                                    response = """{"id":1,"result":true,"error":null}""";
                                    break;
                                case "web.add_torrents":
                                    var handoff = json.GetProperty("params")[0][0];
                                    observed.Paused = handoff.GetProperty("options").GetProperty("add_paused").GetBoolean();
                                    Assert(handoff.GetProperty("path").GetString() == Magnet, "Deluge magnet handoff");
                                    response = """{"id":1,"result":[[true,"fixture"]],"error":null}""";
                                    break;
                                default: throw new InvalidOperationException("Unexpected Deluge method.");
                            }
                        }
                        break;
                    case "/index":
                        Assert(request.Request.QueryString["Query"] == "A&B #", "encoded query remained one parameter");
                        response = JsonSerializer.Serialize(new { Results = new[] { new { Title = "Fixture", Link = Magnet, Bytes = 123, Seeds = 7 } } });
                        break;
                    case "/rss":
                        response = $"""
                        <feed xmlns="http://www.w3.org/2005/Atom">
                          <entry><title>Public Fixture</title><link rel="enclosure" href="{Magnet}" length="123"/></entry>
                          <entry><title>Public HTML</title><link href="https://files.example.org/description"/></entry>
                        </feed>
                        """;
                        break;
                    case "/regex":
                        response = $"<article><title>Public &amp; Fixture</title><link>{Magnet}</link><size>321</size></article>";
                        break;
                    default: throw new InvalidOperationException("Unexpected request.");
                }
                var bytes = Encoding.UTF8.GetBytes(response);
                request.Response.ContentLength64 = bytes.Length;
                await request.Response.OutputStream.WriteAsync(bytes, timeout.Token);
                request.Response.Close();
            }
        }, timeout.Token);

        try
        {
            using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false });
            await using var engine = new Engine(false, allowLocalTestProxy: false, offlineFixture: true);
            engine.SaveService("qbit", "qbittorrent", url, "fixture", "fixture");
            engine.SaveService("Deluge", "deluge", url, "fixture", "");
            var qbit = new Service("qbit", "qbittorrent", url, "fixture", "fixture");
            var plugins = await engine.TorrentPlugins("qbit", timeout.Token);
            Assert(plugins.Length == 2 && plugins[0] is { Enabled: true, Version: "2.1" } && !plugins[1].Enabled, "qBittorrent inventory");
            await RejectAsync<IOException>(() => Services.Search(qbit, client, "Fixture", timeout.Token, "fixture|inactive"));
            await RejectAsync<FormatException>(() => Services.Search(qbit, client, "Fixture", timeout.Token, "fixture", "movies"));
            var blocked = await engine.Search("Fixture", "qbit", timeout.Token, "fixture", "software");
            Assert(blocked.Hits.Length == 0 && blocked.Errors.Length == 1 && !observed.Search, "Safe app search blocks the external indexer");
            engine.SetRoutingSafety(true, false, false);
            engine.SetDirectService("app", true);
            var search = await engine.Search("Fixture", "qbit", timeout.Token, "fixture", "software");
            Assert(search.Errors.Length == 0 && search.Hits is [{ Link: Magnet, Bytes: 123, Seeders: 7 }] &&
                observed.Search && observed.Stopped && observed.Removed, "qBittorrent search and cleanup after stop failure");
            plugins = await engine.SetQbitPlugin("qbit", "fixture", false, timeout.Token);
            Assert(!plugins.Single(item => item.Id == "fixture").Enabled, "qBittorrent plugin disabled");
            plugins = await engine.SetQbitPlugin("qbit", "fixture", true, timeout.Token);
            Assert(plugins.Single(item => item.Id == "fixture").Enabled, "qBittorrent plugin enabled");
            var catalogItem = new QbitWikiPlugin("catalog", "Catalog Fixture", "https://example.org", "Fixture", "", "",
                "https://github.com/example/search/blob/main/catalog.py", "", true);
            Assert(Engine.BundledQbitCatalog().Length >= 100 && Engine.OfficialQbitPlugins().Length == 8 &&
                Engine.QbitPluginCanInstall(catalogItem) &&
                !Engine.QbitPluginCanInstall(catalogItem with { Script = "https://127.0.0.1/plugin.py" }), "catalog and supported installation URLs");
            var installed = await engine.InstallQbitCatalogPlugin("qbit", catalogItem, timeout.Token);
            Assert(installed is { Id: "catalog", Enabled: true } && catalogInstalled, "qBittorrent confirmed the installed plugin");
            var pausedReply = await Commands.Execute(engine, ["torrent-send", "qbit", Magnet, "--paused"], timeout.Token);
            Assert(pausedReply.Ok && qbitPaused && pausedReply.Result is TorrentHandoffReceipt { Queued: true, Paused: true },
                "qBittorrent command requests a paused torrent using v4 and v5 flags");
            var invalidReply = await Commands.Execute(engine, ["torrent-send", "qbit", Magnet, "--pause"], timeout.Token);
            Assert(!invalidReply.Ok && qbitPaused && qbitAdds == 1, "An unknown option must never submit an active torrent.");
            foreach (int variant in new[] { 1, 2, 3 })
            {
                loginVariant = variant;
                var login = await Commands.Execute(engine, ["torrent-send", "qbit", Magnet, "--paused"], timeout.Token);
                Assert(variant == 3 ? login.Ok && qbitAdds == 2 :
                    !login.Ok && login.ErrorCode == "torrent_client_auth_rejected" && qbitAdds == 1,
                    "A 204 acknowledgement needs a valid session cookie before the add request.");
            }
            loginVariant = 0;

            plugins = await engine.TorrentPlugins("Deluge", timeout.Token);
            Assert(plugins.Length == 4 && plugins.Any(plugin => plugin.Id == "Label" && plugin.Enabled && plugin.Scope == "WebUI") &&
                plugins.Any(plugin => plugin.Id == "Blocklist" && plugin.Enabled && plugin.Scope == "Daemon") &&
                plugins.Any(plugin => plugin.Id == "Scheduler" && !plugin.Enabled), "Deluge Web UI inventory");
            var enabled = await engine.SetDelugePlugin("Deluge", "Label", true, timeout.Token);
            Assert(enabled.Single(item => item.Id == "Label" && item.Scope == "Daemon").Enabled, "Deluge daemon plugin enabled");
            await engine.SetDelugePlugin("Deluge", "Label", true, timeout.Token);
            Assert(delugeMutations == 1, "Repeated Deluge plugin request is idempotent");
            var disabled = await engine.SetDelugePlugin("Deluge", "Label", false, timeout.Token);
            Assert(disabled.Single(item => item.Id == "Label" && item.Scope == "WebUI").Enabled &&
                !disabled.Single(item => item.Id == "Label" && item.Scope == "Daemon").Enabled,
                "Daemon changes are verified independently of the WebUI plugin with the same name");
            await engine.TorrentHandoff("Deluge", Magnet, timeout.Token, paused: true);
            Assert(observed.Paused, "Deluge did not begin downloading");

            var templateJson = $$"""
            { "vuze": { "components": [ { "type": 1, "content": {
              "type": 2, "name": "Fixture index", "web.search_url_format": "{{url}}index?Query=%s", "json.path": "Results",
              "web.maps": [{ "field": 1, "name": "Title" }, { "field": 102, "name": "Link" },
                           { "field": 3, "name": "Bytes" }, { "field": 5, "name": "Seeds" }]
            } } ] } }
            """;
            var templateFile = Path.Combine(Storage.Root, "fixture-template.json");
            await File.WriteAllTextAsync(templateFile, templateJson, timeout.Token);
            var reviewedTemplate = await engine.ReviewBiglyBtTemplates(templateFile, timeout.Token);
            Assert(reviewedTemplate is { Revision.Length: 64, Entries: [{ Availability: "new", Kind: "json" }] } &&
                engine.ListServices().All(service => service.Name != "Fixture index"), "BiglyBT review has no service side effects");
            await File.WriteAllTextAsync(templateFile, templateJson + "\n", timeout.Token);
            await RejectAsync<BiglyBtTemplateChangedException>(() => engine.ImportReviewedBiglyBtTemplates(
                new(templateFile, reviewedTemplate.Revision, [0]), timeout.Token));
            reviewedTemplate = await engine.ReviewBiglyBtTemplates(templateFile, timeout.Token);
            var imported = (await engine.ImportReviewedBiglyBtTemplates(new(templateFile, reviewedTemplate.Revision, [0]), timeout.Token)).Single();
            var templateSearch = await engine.Search("A&B #", imported.Name, timeout.Token);
            Assert(templateSearch.Errors.Length == 0 && templateSearch.Hits is [{ Link: Magnet, Bytes: 123, Seeders: 7 }],
                "BiglyBT declarative template import and search");
            var secureTemplate = templateJson.Replace(url + "index?Query=%s", "https://index.example.invalid/search?q=%s", StringComparison.Ordinal)
                .Replace("\"name\": \"Fixture index\"", "\"name\": \"Cookie fixture\", \"web.needs_auth\": true", StringComparison.Ordinal);
            string securePath = Path.Combine(Storage.Root, "fixture-template-cookie.json");
            await File.WriteAllTextAsync(securePath, secureTemplate, timeout.Token);
            var secure = await engine.ReviewBiglyBtTemplates(securePath, timeout.Token);
            _ = await engine.ImportReviewedBiglyBtTemplates(new(securePath, secure.Revision, [0]), timeout.Token);
            _ = engine.SaveBiglyBtSearchCookie("Cookie fixture", "fixture=sample");
            var same = await engine.ReviewBiglyBtTemplates(securePath, timeout.Token);
            Assert(same.Entries is [{ CookieRequired: true, CookieRetained: true }] &&
                (await engine.ImportReviewedBiglyBtTemplates(new(securePath, same.Revision, [0]), timeout.Token)).Single().HasCredential,
                "A BiglyBT update preserves the saved cookie only for the same configured endpoint");
            await File.WriteAllTextAsync(securePath, secureTemplate.Replace("/search?q=%s", "/other?q=%s", StringComparison.Ordinal), timeout.Token);
            var changedEndpoint = await engine.ReviewBiglyBtTemplates(securePath, timeout.Token);
            Assert(changedEndpoint.Entries is [{ CookieRequired: true, CookieRetained: false }] &&
                !(await engine.ImportReviewedBiglyBtTemplates(new(securePath, changedEndpoint.Revision, [0]), timeout.Token)).Single().HasCredential,
                "A changed search URL does not inherit the previous cookie");
            var regexJson = $$"""
            {"vuze":{"components":[{"type":1,"content":{"type":1,"name":"HTML example",
              "web.search_url_format":"{{url}}regex?q=%s",
              "regex.pattern":"<article><title>([^<]+)</title><link>([^<]+)</link><size>([0-9]+)</size></article>",
              "web.maps":[{"field":1,"name":"1"},{"field":102,"name":"${2}"},{"field":3,"name":"3"}] } } ] } }
            """;
            var regex = BiglyBtTemplate.Read(Encoding.UTF8.GetBytes(regexJson)).Single();
            var regexService = new Service(regex.Name, "biglybt-json", regex.Endpoint("base").AbsoluteUri,
                JsonSerializer.Serialize(regex, Storage.Json), "");
            var hits = await Services.Search(regexService, client, "fixture", timeout.Token);
            Assert(hits is [{ Title: "Public & Fixture", Link: Magnet, Bytes: 321 }], "BiglyBT regex capture groups");
            await RejectAsync<FormatException>(() => Task.FromResult(BiglyBtTemplate.Read(
                Encoding.UTF8.GetBytes(regexJson.Replace("([^<]+)", "(?=unsafe)", StringComparison.Ordinal)))));
            hits = await Services.Search(new("RSS", "torrent-rss", url + "rss", "", ""), client, "public", timeout.Token);
            Assert(hits is [{ Link: Magnet, Bytes: 123 }], "RSS/Atom feed ignored regular site entries");
            await RejectAsync<FormatException>(() => Task.FromResult(BiglyBtTemplate.Read(
                Encoding.UTF8.GetBytes(templateJson.Replace(url + "index?Query=%s", "https://%s.example.com/index", StringComparison.Ordinal)))));

            var extra = Torrent.ValidateAdditionalTrackers(["udp://example.com:80/announce", "udp://example.com:80/announce", "https://example.com/announce"]);
            Assert(extra.Length == 2, "tracker duplicates collapse");
            await RejectAsync<FormatException>(() => Task.FromResult(Torrent.ValidateAdditionalTrackers(["https://login:password@example.com/announce"])));
            var publicFeed = Engine.ParseTrackerSource(Encoding.UTF8.GetBytes("""
                # tracker fixture
                udp://tracker.example.org:1337/announce
                udp://tracker.example.org:1337/announce
                https://127.0.0.1/announce
                udp://[::1]:1337/announce
                udp://[fc00::1]:1337/announce
                https://user:secret@tracker.example.org/
                """));
            Assert(publicFeed.SequenceEqual(["udp://tracker.example.org:1337/announce"]), "tracker feed input filtering");

            var crawl = CrawlJob.Read(Encoding.UTF8.GetBytes("""
                packageName=Example
                text=https://files.example.org/test.zip
                filename=new.zip
                comment=Fixture
                priority=HIGHER
                overwritePackagizerEnabled=TRUE
                extractAfterDownload=FALSE
                autoStart=TRUE
                extractPasswords=["fixture-archive"]
                downloadPassword=fixture-for-host
                """)).Single();
            Assert(crawl is { Links.Length: 1, OverrideRules: true, Options: { Package: "Example", Priority: 2,
                NamePattern: "new.zip", AutoExtractZip: false }, ArchivePasswords: ["fixture-archive"],
                FilePassword: "fixture-for-host" } && crawl.Notice?.Contains("Start") == true, "JDownloader text import");
            var group = CrawlJob.Read(Encoding.UTF8.GetBytes("""
                [{"enabled": false,"text":"https://files.example.org/test.zip","packageName":"Group",
                  "downloadFolder":"C:\\fixture\\<jd:packagename>"}]
                """)).Single();
            Assert(group.Options is { Package: "Group", PackageFolder: true, StartPaused: true }, "JDownloader JSON import");

            var gopeedParams = JsonSerializer.SerializeToUtf8Bytes(new
            {
                req = new { url = Magnet },
                opts = new { name = "Gopeed Fixture", selectFiles = new[] { 2, 0 }, path = @"\\workstation\untrusted" }
            });
            var encoded = Convert.ToBase64String(gopeedParams).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            var input = Engine.ParseDownloadUri("gopeed:///create?params=" + encoded).Single();
            Assert(input is { Value: Magnet, SuggestedName: "Gopeed Fixture", SuggestedTorrentFiles: [0, 2] }, "Gopeed URL-safe options");
            engine.SetRoutingSafety(false, true, false);
        }
        finally
        {
            await timeout.CancelAsync();
            try { await listener; }
            catch (OperationCanceledException) { }
        }
    }

    private static async Task RejectAsync<T>(Func<Task> run) where T : Exception
    {
        try { await run(); }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }

    internal static async Task CheckCrawlInbox(string directory)
    {
        var folder = Path.Combine(directory, "crawl-inbox");
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, "test.crawljob");
        await File.WriteAllTextAsync(file, """
            [{"text":"https://files.example.org/archive.zip","filename":"imported.zip","packageName":"Documented",
              "extractPasswords":["job-only-fixture"],"overwritePackagizerEnabled":true}]
            """);
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddSeconds(-10));
        await using var engine = new Engine(false, allowLocalTestProxy: false, offlineFixture: true);
        engine.SetCrawlInboxFolder(folder);
        Assert(engine.CrawlInboxSettings() == (folder, false), "Crawljob main-window badge defaults off");
        engine.SetCrawlInboxBadge(true);
        Assert(engine.CrawlInboxSettings() == (folder, true) && Storage.Read().Settings.CrawlJobInboxBadge,
            "Crawljob main-window badge persists for the approved folder");
        Assert(engine.ScanCrawlInbox() is [{ FileName: "test.crawljob" }], "Crawljob inbox selection");
        engine.SetPackageRules([new("fallback", HostSuffix: "files.example.org", Apply: new(Package: "Fallback"))]);
        var stage = await engine.AnalyzeDownloads([new(file, Local: true)], default);
        Assert(stage.Downloads.Length == 1 && engine.Snapshot().Jobs.Length == 0, "Crawljob import stages before queuing");
        var draft = stage.Downloads.Single();
        var preview = engine.PreviewPackageRule(draft, new());
        Assert(preview.Options.Package == "Documented" && preview.Options.NamePattern == "imported.zip",
            "Crawljob fields overlay matching package rules");
        Assert(draft.ArchivePasswords().SequenceEqual(["job-only-fixture"]), "The password editor can see the existing per-file entries.");
        draft.SetArchivePasswords(["edited-job-secret", "edited-job-secret"]);
        engine.QueuePreparedDownloads([draft], [null], new(StartPaused: true));
        Assert(engine.Snapshot().Jobs is [{ Package: "Documented", Status: "Paused", JobArchivePasswords: null }],
            "Crawljob archive secret excluded from snapshot");
        Assert(Storage.Read().Jobs.Single().JobArchivePasswords?.SequenceEqual(["edited-job-secret"]) == true &&
            Storage.Read().ArchivePasswords.Count == 0 &&
            File.Exists(file), "Crawljob password stored only with task and inbox file preserved");
    }

    private static void CheckGopeedInventoryEvidence()
    {
        var at = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        string hash = new('a', 64), installed = new('b', 64), old = new('c', 64);
        var manifest = new GopeedManifest("local@evidence", "Evidence fixture", "1.0.0", "", "test/extension", hash,
            [new("onResolve", "resolver.js", [], [], true), new("onDone", "done.js", [], [], true),
                new("onError", "missing.js", [], [], false)], []) { PackageKey = installed };
        var state = new State
        {
            GopeedManifests = [manifest],
            Jobs = [Job("new-a", installed) with { ExtensionHookRuns = [new("onResolve", 1, 0, at, null), new("onDone", 1, 1, at, at)] },
                Job("new-b", installed), Job("old", old) with { ExtensionHookRuns = [new("onDone", 2, 1, at, at)] }],
            TaskEvents = [Event(1, "new-a", "created"), Event(2, "new-a", "extension-onDone"),
                Event(3, "new-a", "extension-onDone"), Event(4, "old", "extension-onDone"), Event(5, "new-b", "created")]
        };
        Engine.RecordExtensionHook(state.Jobs[0], "onDone", "blocked", "protected", "plugin-package-unavailable");
        Engine.RecordExtensionHook(state.Jobs[0], "onDone", "cancelled", "protected", "plugin-cancelled");
        Engine.RecordExtensionHook(state.Jobs[2], "onDone", "blocked", "retired", "plugin-route-changed");
        Assert(state.Jobs[0].ExtensionHookRuns!.Single(run => run.Hook == "onDone") is
            { LastOutcome: "cancelled", LastProblemCode: "plugin-cancelled", LastRouteId: "protected", Succeeded: 1, Failed: 1 },
            "A later cancellation must retain earlier outcomes and the selected route.");
        var item = Engine.DescribeExtensionInventory(state, []).Single();
        var hooks = item.Hooks.ToDictionary(evidence => evidence.Hook);
        Assert(item.CompletedDownloads == 2 && hooks["onResolve"] is { ObservedTasks: 1, LastTaskId: "new-a", EarlierQueueEntries: 1 } &&
            hooks["onDone"] is { ObservedTasks: 1, LastTaskId: "new-a", FailedTasks: 1, BlockedTasks: 1, CancelledTasks: 1 } &&
            hooks["onError"] is { Declared: true, ScriptPresent: false, ObservedTasks: 0 } &&
            hooks["onStart"] is { Declared: false, ScriptPresent: false, ObservedTasks: 0 },
            "Gopeed evidence counts only distinct tasks bound to the exact installed package");

        var recorded = manifest with { Id = "Locon213@gopeed-extension-mediafire" };
        var related = Engine.DescribeExtensionInventory(new State { GopeedManifests = [recorded] }, []).Single();
        var upgraded = Engine.DescribeExtensionInventory(new State
            { GopeedManifests = [recorded with { Version = "2.0.0" }] }, []).Single();
        Assert(related.CompletedDownloads == 0 && related.LastCompletion is null && related.Hooks.All(hook => hook.ObservedTasks == 0) &&
            related.HistoricalRuns is [{ Version: "1.0.0", VersionRelation: "manifest-version-only", Bytes: 21 }] &&
            upgraded.HistoricalRuns is [{ Version: "1.0.0", VersionRelation: "different-version" }],
            "Historical plugin results stay tied to the documented version and do not certify the installed package");

        DownloadItem Job(string id, string key) => new(id, "https://example.org/file", "example.org")
        {
            Status = "Finished", OwnedOutput = true, CompletedAt = at, Bytes = 10,
            Plugin = new("", manifest.Id, hash, "protected", new(), key)
        };
        DownloadTaskEvent Event(long sequence, string id, string kind) => new(sequence, id, kind, "finished", "http", at);
    }

    internal static async Task CheckGopeedManifests(string directory)
    {
        CheckGopeedInventoryEvidence();
        await GopeedStoreChecks.Run();
        var zip = Path.Combine(directory, "gopeed-package.zip");
        using (var archive = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create))
        {
            using (var manifest = new StreamWriter(archive.CreateEntry("sample/manifest.json").Open()))
                await manifest.WriteAsync("""
                    {"author":"local","name":"sample","title":"Local fixture","version":"1.0.0",
                     "scripts":[{"event":"onResolve","match":{"urls":["*://*.example.org/files/*","magnet:?*"]},"entry":"dist/index.js"}],
                     "settings":[{"name":"token","type":"string","required":true,"value":"do-not-import-secret",
                       "options":[{"label":"A","value":"hidden"}]}]}
                    """);
            using var content = new StreamWriter(archive.CreateEntry("sample/dist/index.js").Open());
            await content.WriteAsync("throw Error('This file must remain inactive');");
        }
        await using var engine = new Engine(false, allowLocalTestProxy: false, offlineFixture: true);
        var package = (await engine.ImportGopeedManifests(zip, default)).Single();
        Assert(package is { Id: "local@sample", Scripts: [{ EntryPresent: true }],
            Settings: [{ Name: "token", Required: true, Choices: ["A"] }] }, "Gopeed ZIP import reads scope and script entry presence");
        Assert(!JsonSerializer.Serialize(package).Contains("do-not-import-secret", StringComparison.Ordinal), "Manifest settings values remain private");
        Assert(engine.MatchGopeedManifests("https://media.example.org/files/test").Length == 1 &&
            engine.MatchGopeedManifests("https://media.example.org.evil.test/files/test").Length == 0 &&
            engine.MatchGopeedManifests(Magnet).Length == 1, "Gopeed manifest URL and magnet matching");
        engine.SetGopeedManifest(package.Id, false);
        Assert((await engine.ImportGopeedManifests(zip, default)).Single().Enabled == false &&
            engine.MatchGopeedManifests(Magnet).Length == 0, "Manifest refresh preserves local state");
        engine.SetGopeedManifest(package.Id, null);
        Assert(engine.GopeedManifests().Length == 0 && File.Exists(zip), "Unregister manifest preserves original archive");
        if (Environment.GetEnvironmentVariable("MULTITUNNELDL_TEST_GOPEED_STORE") is { Length: > 0 } store)
        {
            var files = Directory.GetFiles(store, "*.zip");
            var passed = 0;
            foreach (var file in files)
            {
                try { _ = await GopeedManifest.Read(file, default); passed++; }
                catch (Exception error) when (error is FormatException or IOException or JsonException)
                { Console.WriteLine($"Gopeed package without compatible manifest: {Path.GetFileName(file)} ({error.Message})"); }
            }
            Console.WriteLine($"{passed}/{files.Length} Gopeed source archives accepted for static manifest inspection.");
        }
    }

    private static void Assert(bool passes, string detail)
    {
        if (!passes) throw new InvalidOperationException(detail);
    }
}
