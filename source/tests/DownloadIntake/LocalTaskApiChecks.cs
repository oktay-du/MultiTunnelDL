using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using MultiTunnelDL.Core;

internal static partial class LocalTaskApiChecks
{
    public static async Task Run()
    {
        string authorization = "Bearer " + Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        byte[] bearer = SHA256.HashData(Encoding.UTF8.GetBytes(authorization));
        await using var engine = new Engine(false, offlineFixture: true, allowLocalTestProxy: false);

        var missing = await Invoke("GET", "/api/v1/tasks");
        Check(missing is { Status: 401, Challenge: "Bearer" }, "Missing token must produce a bearer challenge.");
        var wrongToken = await Invoke("GET", "/api/v1/tasks", authorize: "Bearer invalid");
        Check(wrongToken.Status == 401, "An invalid token must be rejected.");
        Check((await Invoke("GET", "/api/v1/tasks", authorization, host: "localhost")).Status == 403,
            "Only the numeric loopback Host is accepted.");
        Check((await Invoke("GET", "/api/v1/tasks", authorization, remote: IPAddress.Parse("192.0.2.1"))).Status == 403,
            "Remote addresses must be rejected even with the token.");

        var tasks = await Invoke("GET", "/api/v1/tasks", authorization);
        Check(tasks is { Status: 200, Body: "[]", Cache: "no-store" }, "An authenticated client can read the empty queue.");
        var capture = engine.StoredBrowserDownloadCapture();
        var configuredCapture = await Invoke("PUT", "/api/v1/browser/capture", authorization, payload:
            """{"enabled":true,"hosts":["fixtures.invalid","files.fixtures.invalid"],"extensions":[".nzb.gz",".gz"]}""");
        const string candidateLink = "https://files.fixtures.invalid/lists/example.NZB.GZ?token=hidden-value";
        var capturePreview = await Invoke("POST", "/api/v1/browser/capture/preview", authorization, payload:
            """{"link":"https://files.fixtures.invalid/lists/example.NZB.GZ?token=hidden-value"}""");
        using var captureJson = JsonDocument.Parse(capturePreview.Body);
        var captureResult = captureJson.RootElement.Deserialize<BrowserCapturePreview>(Storage.Json);
        var savedCapture = await Commands.ReadSavedQuery(["browser-capture-preview", candidateLink], default);
        Check(configuredCapture.Status == 200 && capturePreview.Status == 200 &&
            captureResult is { MatchesPolicy: true, Reason: "desktop-unavailable", MatchedDomain: "files.fixtures.invalid",
                MatchedExtension: ".nzb.gz", Kind: "nzb" } && Equals(captureResult, savedCapture?.Result) &&
            !capturePreview.Body.Contains("hidden-value", StringComparison.Ordinal) &&
            engine.PreviewBrowserCapture("https://wrong-fixtures.invalid/file.nzb.gz").Reason == "domain-not-allowed" &&
            engine.PreviewBrowserCapture("https://files.fixtures.invalid/file.nzb?fake=.nzb.gz").Reason == "extension-not-allowed" &&
            engine.TakeBrowserIntake().Length == 0,
            "Browser capture preview must match the real domain and path without staging or exposing query values.");
        engine.AcceptBrowserIntake = true;
        const string captureId = "api-capture-fixture";
        string capturePath = "/api/v1/browser/capture/history/" + captureId;
        engine.StageAutomaticBrowserDownload(candidateLink, captureId);
        const string duplicateId = "api-duplicate-capture";
        engine.StageAutomaticBrowserDownload(candidateLink, duplicateId);
        Check(engine.BrowserCaptureReceiptById(duplicateId) is { Status: "already-staged", OriginalCaptureId: captureId },
            "A second capture of the pending link must retain the original ID.");
        var removed = await Invoke("DELETE", capturePath, authorization);
        using var removedJson = JsonDocument.Parse(removed.Body);
        Check(removed.Status == 200 && removedJson.RootElement.GetProperty("receipt").GetProperty("status").GetString() == "cancelled" &&
            engine.TakeBrowserIntake().Length == 0 && (await Invoke("GET", capturePath + "-missing", authorization)).Status == 404,
            "The browser API must remove the explicitly selected pending input and report missing receipt IDs.");
        var closedReplay = await Commands.ReadSavedQuery(["browser-capture-dismiss", captureId], default);
        Check(closedReplay?.Result is BrowserCaptureDismissal { Changed: false, Saved: true, Receipt.Status: "cancelled" },
            "Replaying a dismissal with saved state must return the existing receipt.");
        engine.AcceptBrowserIntake = false;
        engine.SaveBrowserDownloadCapture(capture.Enabled, capture.Hosts, capture.Extensions);
        var library = await Invoke("POST", "/api/v1/library/views", authorization,
            payload: """{"name":"Offline fixtures","query":{"protocol":"http","groupBy":"folder"}}""");
        Check(library.Status == 200, "A named library view can be saved through the same local API handler.");
        using var libraryJson = JsonDocument.Parse(library.Body);
        string libraryId = libraryJson.RootElement.GetProperty("id").GetString()!;
        string definition = libraryJson.RootElement.GetProperty("revision").GetString()!;
        string libraryPath = "/api/v1/library/views/" + libraryId;
        var libraryPage = await Invoke("POST", libraryPath + "/query", authorization, payload: """{"offset":0,"limit":1}""");
        using var pageJson = JsonDocument.Parse(libraryPage.Body);
        string entries = pageJson.RootElement.GetProperty("revision").GetString()!;
        var stablePage = await Invoke("POST", libraryPath + "/query", authorization,
            payload: JsonSerializer.Serialize(new { offset = 1, limit = 2, expectedRevision = entries }));
        Check(libraryPage.Status == 200 && stablePage.Status == 200, "Page size and offset must not invalidate a library revision.");
        string edit = JsonSerializer.Serialize(new { id = libraryId, name = "Updated library", query = new { protocol = "ftp" },
            expectedRevision = definition });
        var changed = await Invoke("POST", "/api/v1/library/views", authorization, payload: edit);
        using var changedJson = JsonDocument.Parse(changed.Body);
        string updatedDefinition = changedJson.RootElement.GetProperty("revision").GetString()!;
        var conflictingPage = await Invoke("POST", libraryPath + "/query", authorization,
            payload: JsonSerializer.Serialize(new { expectedRevision = entries }));
        using var conflictJson = JsonDocument.Parse(conflictingPage.Body);
        Check(changed.Status == 200 && updatedDefinition != definition && conflictingPage.Status == 409 &&
            conflictJson.RootElement.GetProperty("scope").GetString() == "entries" &&
            (await Invoke("POST", "/api/v1/library/views", authorization, payload: edit)).Status == 409 &&
            (await Invoke("DELETE", libraryPath + "?expectedRevision=" + definition, authorization)).Status == 409 &&
            (await Invoke("DELETE", libraryPath + "?expectedRevision=" + updatedDefinition, authorization)).Status == 200 &&
            (await Invoke("POST", libraryPath + "/query", authorization, payload: "{}")).Status == 404,
            "Stale pages, edits and removals must be rejected without losing the saved library view.");
        var hold = await Invoke("POST", "/api/v1/queue", authorization, payload: """{"action":"pause-active"}""");
        Check(hold.Status == 200 && engine.QueueControl().Held, "An authenticated client can hold the queue.");
        var malformed = await Invoke("POST", "/api/v1/queue", authorization, payload: """{"start":null,"extra":true}""");
        Check(malformed.Status == 400 && engine.QueueControl().Held, "Unexpected JSON fields must not change the queue.");
        var absent = await Invoke("GET", "/api/v1/tasks/missing", authorization);
        using var error = JsonDocument.Parse(absent.Body);
        Check(absent.Status == 404 && error.RootElement.TryGetProperty("error", out _),
            "An unknown task must return a JSON error.");
        var absentArchive = await Invoke("GET", "/api/v1/tasks/missing/archive", authorization);
        Check(absentArchive.Status == 404, "The archive status endpoint must distinguish an unknown task.");
        var rules = await Invoke("PUT", "/api/v1/package-rules", authorization, payload:
            """[{"name":"Indexed archives","protocol":"nzb","searchProvider":"Test Index","requiredTags":["guide","verified"],"apply":{"autoExtractSplitZip":false}}]""");
        Check(rules.Status == 200 && engine.PackageRules().Single() is { SearchProvider: "Test Index", Apply.AutoExtractSplitZip: false },
            "An authenticated client can save a package rule with a false archive override.");
        var preview = await Invoke("POST", "/api/v1/package-rules/preview", authorization, payload:
            """{"link":"https://example.invalid/test.nzb","searchProvider":"test index","tags":["GUIDE","verified"]}""");
        using var previewJson = JsonDocument.Parse(preview.Body);
        Check(preview.Status == 200 && previewJson.RootElement.GetProperty("rule").GetString() == "Indexed archives",
            "Both tags and the search provider must match without making a network request.");
        var missingTag = await Invoke("POST", "/api/v1/package-rules/preview", authorization, payload:
            """{"link":"https://example.invalid/test.nzb","searchProvider":"Test Index","tags":["guide"]}""");
        using var missingTagJson = JsonDocument.Parse(missingTag.Body);
        Check(missingTag.Status == 200 && missingTagJson.RootElement.GetProperty("rule").ValueKind == JsonValueKind.Null,
            "A package rule must require all configured tags.");
        var badRules = await Invoke("PUT", "/api/v1/package-rules", authorization, payload:
            """[{"name":"Broken","unknown":true,"apply":{"autoExtractZip":true}}]""");
        Check(badRules.Status == 400 && engine.PackageRules().Single().Name == "Indexed archives",
            "Invalid rules must leave the previously saved list intact.");
        engine.SaveService("Test Index", "newznab", "https://example.invalid/api", "", "");
        var plan = await Invoke("POST", "/api/v1/search/plan", authorization, payload:
            """{"kind":"nzb","link":"https://example.invalid/test.nzb","source":"Test Index","category":"Musik","tags":["guide","verified"],"audio":{"artist":"Example Artist","album":"Example Album","bitrateKbps":320}}""");
        using var planJson = JsonDocument.Parse(plan.Body);
        Check(plan.Status == 200 && planJson.RootElement[0].GetProperty("package").GetProperty("rule").GetString() == "Indexed archives" &&
            planJson.RootElement[0].GetProperty("media").GetProperty("bitrateKbps").GetInt32() == 320,
            "The unified search preview should evaluate package rules against the full classification.");
        var queued = await Invoke("POST", "/api/v1/search/queue", authorization, payload:
            """{"kind":"nzb","link":"https://example.invalid/test.nzb","source":"Test Index","route":"auto","category":"Musik","tags":["guide","verified"],"audio":{"artist":"Example Artist","album":"Example Album","bitrateKbps":320}}""");
        Check(queued.Status == 201, "A categorized search result should be accepted by the queue endpoint.");
        var job = Storage.Read().Jobs.Single();
        var details = engine.TaskDetails(job.Id);
        Check(details is { Task.Status: "paused", Task.Media.Artist: "Example Artist", Task.Media.Album: "Example Album",
            MatchedPackageRules: ["Indexed archives"] } &&
            job.AutoExtractSplitZip == false && Engine.DescribeLibraryGroup(job, "album") is { Name: "Example Album" },
            "The queued job must preserve the audio classification and explicit package override.");
        var savedStatus = await Commands.ReadSavedQuery(["status"], default);
        var savedDetail = await Commands.ReadSavedQuery(["task", job.Id], default);
        var savedSources = await Commands.ReadSavedQuery(["search-sources"], default);
        Check(savedStatus?.Result is EngineView { Live: false, Started: false, Jobs: [{ Status: "Paused" }] } &&
            savedDetail?.Result is DownloadTaskDetails { Decision.Code: "engine-offline", Task.Media.Artist: "Example Artist",
                MatchedPackageRules: ["Indexed archives"] } &&
            savedSources?.Result is SearchSourceOption[] options && options.Any(source => source.Id == "service:Test Index"),
            "Passive CLI queries preserve the stored job, search configuration and an explicit offline route status.");
        engine.TaskBatchAction([job.Id], "remove");
        engine.RemoveService("Test Index");
        engine.SetPackageRules([]);
        var savedGnutella = await Invoke("POST", "/api/v1/search/plan", authorization, payload:
            """{"kind":"gnutella","link":"gnutella://8.8.4.4:6346/file/3/VGMT4NSHA2AWVOR6EVYXQUGCNSONBWE5/example.txt/7","source":"Gnutella Classic","alternateLinks":["gnutella://1.1.1.1:6346/file/3/VGMT4NSHA2AWVOR6EVYXQUGCNSONBWE5/example.txt/8"]}""");
        using var savedGnutellaJson = JsonDocument.Parse(savedGnutella.Body);
        Check(savedGnutella.Status == 200 && savedGnutellaJson.RootElement[0].GetProperty("gnutellaCandidates").GetArrayLength() == 2,
            "A Gnutella search plan keeps two distinct candidates for the same file.");
        var template = await Invoke("POST", "/api/v1/search/presets", authorization, payload:
            """{"name":"Archivsuche","query":{"sources":["fixture:unavailable"],"fileType":"archives","order":"size"}}""");
        using var templateJson = JsonDocument.Parse(template.Body);
        var preset = templateJson.RootElement.Deserialize<SearchPreset>(Storage.Json);
        Check(template.Status == 201 && preset is { Query: { Query: "", FileType: "archives", Sources: ["fixture:unavailable"] }, Revision.Length: 64 } &&
            engine.SearchRuns().Length == 0 && Engine.SavedSearchPresets().Any(item => item.Revision == preset.Revision),
            "A saved template must hold its filters after reload without starting a search.");
        var presetPath = "/api/v1/search/presets/" + preset!.Id;
        var stalePreset = await Invoke("DELETE", presetPath + "?revision=" + new string('0', 64), authorization);
        Check(stalePreset.Status == 409 && engine.SearchPresets().Length == 1, "A stale template edit must preserve the stored selection.");
        var removedPreset = await Invoke("DELETE", presetPath + "?revision=" + preset.Revision, authorization);
        Check(removedPreset.Status == 200 && engine.SearchPresets().Length == 0, "The reviewed template can be removed by its revision.");
        var search = await Invoke("POST", "/api/v1/search/runs", authorization, payload:
            """{"query":"fixture","sources":["fixture:unavailable"],"kind":"torrent"}""");
        Check(search.Status == 202, "A background search must return a tracking ID immediately.");
        using var searchJson = JsonDocument.Parse(search.Body);
        string searchPath = "/api/v1/search/runs/" + searchJson.RootElement.GetProperty("id").GetString();
        var searchPage = await Invoke("GET", searchPath, authorization);
        using var searchPageJson = JsonDocument.Parse(searchPage.Body);
        Check(searchPage.Status == 200 && searchPageJson.RootElement.GetProperty("total").GetInt32() == 0 &&
            searchPageJson.RootElement.GetProperty("run").GetProperty("query").GetString() == "fixture",
            "A search run should be readable even while an unavailable source is being handled.");
        long pageRevision = searchPageJson.RootElement.GetProperty("run").GetProperty("revision").GetInt64();
        var stopped = await Invoke("POST", searchPath + "/stop", authorization);
        Check(stopped.Status == 200, "Stopping a search must accept a completed or active search ID.");
        using (var wait = new CancellationTokenSource(TimeSpan.FromSeconds(2)))
            while (engine.SearchRuns().Single(run => searchPath.EndsWith(run.Id, StringComparison.Ordinal)).FinishedAt is null)
                await Task.Delay(10, wait.Token);
        var retried = await Invoke("POST", searchPath + "/retry", authorization, payload: """{"sources":["fixture:unavailable"]}""");
        using var retriedJson = JsonDocument.Parse(retried.Body);
        Check(retried.Status == 202 && retriedJson.RootElement.GetProperty("attempt").GetInt32() == 2 &&
            retriedJson.RootElement.GetProperty("sources")[0].GetProperty("attempt").GetInt32() == 2,
            "An incomplete source can be retried without replacing the tracked search.");
        var pinned = await Invoke("GET", searchPath + "?offset=0&limit=1&revision=" + pageRevision, authorization);
        using var pinnedJson = JsonDocument.Parse(pinned.Body);
        Check(pinned.Status == 200 && pinnedJson.RootElement.GetProperty("run").GetProperty("revision").GetInt64() == pageRevision &&
            pinnedJson.RootElement.GetProperty("currentRevision").GetInt64() > pageRevision &&
            pinnedJson.RootElement.GetProperty("nextOffset").ValueKind == JsonValueKind.Null,
            "Stable search pagination preserves an earlier revision across retries.");
        var missingHit = await Invoke("GET", searchPath + "/hit?index=0&revision=" + pageRevision, authorization);
        var unpinnedHit = await Invoke("GET", searchPath + "/hit?index=0", authorization);
        Check(missingHit.Status == 404 && unpinnedHit.Status == 400, "A source selection requires a revision and a hit in its snapshot.");
        var runId = searchJson.RootElement.GetProperty("id").GetString();
        var selection = JsonSerializer.Serialize(new SearchRunTransferInput(runId, pageRevision, 0), Storage.Json);
        var missingTransfer = await Invoke("POST", "/api/v1/search/runs/plan", authorization, payload: selection);
        var legacySelection = JsonSerializer.Serialize(new SearchRunLegacyInput(runId, pageRevision, 0, Destination: null), Storage.Json);
        var missingLegacy = await Invoke("POST", "/api/v1/search/runs/legacy-plan", authorization, payload: legacySelection);
        using var missingLegacyJson = JsonDocument.Parse(missingLegacy.Body);
        Check(missingLegacy.Status == 404 && missingLegacyJson.RootElement.GetProperty("code").GetString() == "search_hit_not_found",
            "A pinned legacy plan rejects a missing hit without opening a transfer.");
        var unpinnedTransfer = await Invoke("POST", "/api/v1/search/runs/queue", authorization, payload: """{"id":"unpinned","route":"auto"}""");
        Check(missingTransfer.Status == 404 && unpinnedTransfer.Status == 400,
            "Planning and queueing require a hit and never default an omitted revision or index.");
        var unavailable = await Invoke("GET", searchPath + "?revision=" + long.MaxValue, authorization);
        using var unavailableJson = JsonDocument.Parse(unavailable.Body);
        Check(unavailable.Status == 409 && unavailableJson.RootElement.GetProperty("errorCode").GetString() == "search_revision_unavailable" &&
            retriedJson.RootElement.GetProperty("sources")[0].GetProperty("previousAttempts")[0].GetProperty("attempt").GetInt32() == 1,
            "An unavailable revision has a structured conflict and the retry retains the prior source attempt.");
        using (var notReady = new PendingRequestBody())
        {
            var expired = await Invoke("PATCH", "/api/v1/limits", authorization, payload: "{}",
                inputOverride: notReady, operationLimit: TimeSpan.FromMilliseconds(50));
            using var timeout = JsonDocument.Parse(expired.Body);
            Check(expired.Status == 408 && timeout.RootElement.GetProperty("errorCode").GetString() == "request_timeout" &&
                timeout.RootElement.GetProperty("phase").GetString() == "request-body",
                "An expired handler still sends its structured timeout response to an attached client.");
        }
        string validLimit = """{"downloadLimitKiB":64}""";
        var chunked = await Invoke("PATCH", "/api/v1/limits", authorization, payload: validLimit, omitContentLength: true);
        Check(chunked.Status == 200, "A bounded JSON body without a declared length must be accepted.");
        using (var shortBody = new MemoryStream("{"u8.ToArray()))
        {
            var incomplete = await Invoke("PATCH", "/api/v1/limits", authorization, payload: validLimit, inputOverride: shortBody);
            using var parsed = JsonDocument.Parse(incomplete.Body);
            Check(incomplete.Status == 400 && parsed.RootElement.GetProperty("errorCode").GetString() == "request_body_incomplete",
                "A short framed body must be reported before attempting to change the limit.");
        }
        var oversized = validLimit.PadRight(65537);
        foreach (bool noLength in new[] { false, true })
        {
            var tooLarge = await Invoke("PATCH", "/api/v1/limits", authorization, payload: oversized, omitContentLength: noLength);
            using var parsed = JsonDocument.Parse(tooLarge.Body);
            Check(tooLarge.Status == 413 && parsed.RootElement.GetProperty("errorCode").GetString() == "request_body_too_large",
                "Both fixed-length and streamed bodies must enforce the same JSON limit.");
        }
        const string op = "d99eacded8c6413b8e6826beaa9f7204";
        const string batchRequest = """{"urls":["https://receipt.fixture.example/batch.bin"],"operationId":"d99eacded8c6413b8e6826beaa9f7204"}""";
        var createdBatch = await Invoke("POST", "/api/v1/tasks", authorization, payload: batchRequest);
        var replay = await Invoke("POST", "/api/v1/tasks", authorization, payload: batchRequest);
        var storedBatch = await Invoke("GET", "/api/v1/tasks/batches/" + op, authorization);
        var conflicting = await Invoke("POST", "/api/v1/tasks", authorization, payload: batchRequest.Replace("batch.bin", "different.bin"));
        using var createdJson = JsonDocument.Parse(createdBatch.Body);
        using var replayJson = JsonDocument.Parse(replay.Body);
        using var storedJson = JsonDocument.Parse(storedBatch.Body);
        var queuedId = createdJson.RootElement.GetProperty("added")[0].GetString();
        Check(createdBatch.Status == 201 && replay.Status == 200 && storedBatch.Status == 200 && conflicting.Status == 409 &&
            replayJson.RootElement.GetProperty("replayed").GetBoolean() && replayJson.RootElement.GetProperty("added")[0].GetString() == queuedId &&
            storedJson.RootElement.GetProperty("items")[0].GetProperty("taskId").GetString() == queuedId,
            "A given batch must preserve its task IDs and reject an operation ID reused for another selection.");
        Console.WriteLine("Local task API handler verified authentication, queue control, archive status, package rules and search handoff.");

        async Task<(int Status, string Challenge, string Cache, string Body)> Invoke(string method, string path,
            string? authorize = null, string host = "127.0.0.1", IPAddress? remote = null, string? payload = null,
            Stream? inputOverride = null, TimeSpan? operationLimit = null, bool omitContentLength = false)
        {
            using var body = new MemoryStream();
            using var input = new MemoryStream(payload is null ? [] : Encoding.UTF8.GetBytes(payload));
            var context = new DefaultHttpContext();
            context.Connection.RemoteIpAddress = remote ?? IPAddress.Loopback;
            context.Request.Host = new HostString(host, 12345);
            context.Request.Method = method;
            var target = path.Split('?', 2);
            context.Request.Path = target[0];
            if (target.Length == 2) context.Request.QueryString = new("?" + target[1]);
            if (authorize is not null) context.Request.Headers.Authorization = authorize;
            if (payload is not null)
            {
                context.Request.Body = inputOverride ?? input;
                if (!omitContentLength) context.Request.ContentLength = input.Length;
                context.Request.ContentType = "application/json";
            }
            context.Response.Body = body;
            await LocalTaskApi.Serve(context, engine, bearer, CancellationToken.None, operationLimit);
            Check(context.Response.ContentLength == body.Length, "The response body length must match its header.");
            return (context.Response.StatusCode, context.Response.Headers.WWWAuthenticate.ToString(),
                context.Response.Headers.CacheControl.ToString(), Encoding.UTF8.GetString(body.ToArray()));
        }
    }

    private sealed class PendingRequestBody : MemoryStream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
