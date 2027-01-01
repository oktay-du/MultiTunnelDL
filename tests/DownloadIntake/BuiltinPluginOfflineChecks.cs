using MultiTunnelDL.Core;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Http;

internal static class BuiltinPluginOfflineChecks
{
    internal static Task Run(string existingFolder) => NzbLoopbackOfflineChecks.WithEmptyStorage(existingFolder, Check);

    private static async Task Check(string folder)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        var token = timeout.Token;
        const string route = "protected-fixture";
        const string exit = "198.51.100.11";
        string prefix = "mtdl-builtin-" + Guid.NewGuid().ToString("N");
        var pages = new Dictionary<string, string>
        {
            ["https://files.example.org/files/"] = """
                <a href="../private.bin">up</a><a href="sub/">sub</a><a href="sub/a">other</a>
                <script><a href="bad.txt">trap</a></script><a href="https://other.example.org/file">other</a>
                <a href="PREFIX-1.bin">first</a><a href="PREFIX-1.bin#copy">again</a><a href="skip.txt">skip</a>
                """,
            ["https://api.github.com/repos/demo/data/releases/tags/v1"] = """
                {"tag_name":"v1","assets":[{"name":"PREFIX-2.bin","size":4,"browser_download_url":"https://github.com/demo/data/releases/download/v1/PREFIX-2.bin"},
                {"name":"wrong.bin","browser_download_url":"https://github.com/demo/data/releases/download/v2/wrong.bin"}]}
                """,
            ["https://api.github.com/repos/demo/data/contents/docs?ref=main"] = """
                [{"type":"file","name":"PREFIX-3.bin","size":4,"download_url":"https://raw.githubusercontent.com/demo/data/main/docs/PREFIX-3.bin"},
                {"type":"file","name":"bad","download_url":"https://raw.githubusercontent.com/demo/data/main/other/bad"},
                {"type":"dir","name":"docs"}]
                """,
            ["https://huggingface.co/api/datasets/demo/data/tree/main"] = """
                [{"type":"file","size":4,"path":"PREFIX-4.bin"},{"type":"file","path":"else/bad"},{"type":"directory","path":"other"}]
                """,
            ["https://www.mediafire.com/file/demo/name/file"] = """
                <a id="downloadButton" href="https://download.mediafire.com.example.org/bad">fake</a>
                <a href="https://download27.mediafire.com/s/demo/PREFIX-5.bin" id="downloadButton">download</a>
                """,
            ["https://pixeldrain.com/api/file/Abc123/info"] = """{"id":"Abc123","name":"PREFIX-6.bin","size":4}""",
            ["https://pixeldrain.com/api/file/Short/info"] = """{"id":"Short","name":"PREFIX-10.bin","size":9}""",
            ["https://api.github.com/repos/demo/data/releases/latest"] = "[]",
            ["https://files.example.org/huge/"] = new string('x', 2097153),
            ["https://files.example.org/many/"] = string.Concat(Enumerable.Range(0, 101).Select(i => $"<a href='{i}.txt'>file</a>")),
            ["https://huggingface.co/api/models/demo/data/tree/main/docs"] = """
                [{"type":"file","path":"docs/a.bin"},{"type":"file","path":"docs/b.bin"}]
                """
        };
        static string Wrap(string scheme, string text) => scheme + "://" + Convert.ToBase64String(Encoding.UTF8.GetBytes(text)).TrimEnd('=');
        (string Plugin, string Page, string File)[] cases =
        [
            ("web-folder", "https://files.example.org/files/", "https://files.example.org/files/PREFIX-1.bin"),
            ("github-release", "https://github.com/demo/data/releases/tag/v1", "https://github.com/demo/data/releases/download/v1/PREFIX-2.bin"),
            ("github-folder", "https://github.com/demo/data/tree/main/docs", "https://raw.githubusercontent.com/demo/data/main/docs/PREFIX-3.bin"),
            ("huggingface", "https://huggingface.co/datasets/demo/data/tree/main", "https://huggingface.co/datasets/demo/data/resolve/main/PREFIX-4.bin"),
            ("mediafire", "https://www.mediafire.com/file/demo/name/file", "https://download27.mediafire.com/s/demo/PREFIX-5.bin"),
            ("pixeldrain", "https://pixeldrain.com/u/Abc123", "https://pixeldrain.com/api/file/Abc123?download"),
            ("github-file", $"https://github.com/demo/data/blob/{new string('a', 40)}/docs/{prefix}-7.bin#L5",
                $"https://raw.githubusercontent.com/demo/data/{new string('a', 40)}/docs/{prefix}-7.bin"),
            ("arxiv", "https://arxiv.org/abs/2301.01234v2", "https://arxiv.org/pdf/2301.01234v2"),
            ("wrapped-link", Wrap("thunder", $"AAhttps://files.example.org/files/{prefix}-9.binZZ"),
                "https://files.example.org/files/PREFIX-9.bin")
        ];
        int requests = 0;
        var expected = cases.Select(c => c.File.Replace("PREFIX", prefix)).ToHashSet();
        expected.Add("https://pixeldrain.com/api/file/Short?download");
        var names = Enumerable.Range(1, cases.Length + 1).Select(i => Path.Combine(folder, $"{prefix}-{i}.bin")).ToArray();
        names[7] = Path.Combine(folder, "arXiv-2301.01234v2.pdf");
        Require(!names.Any(File.Exists), "Unexpected fixture files.");
        Storage.Save(new State
        {
            Settings = new() { Folder = folder, Parallel = 1, ProbeIntervalMinutes = 0, SpeedProbeIntervalMinutes = 0,
                IdleServiceProbeMinutes = 0, LauncherDownloadPool = false },
            TorrentTrackerDefaultsSeeded = true, TorrentTrackerExtraSourcesSeeded = true, ProbeScheduleMigrated = true,
            Profiles = [new Profile(route, "Test", "http", "http://127.0.0.1:49170")
                { ExitAddress = exit, ExitCheckedAt = DateTimeOffset.UtcNow, MeasuredDownload = 1000 }]
        });
        try
        {
            await using var engine = new Engine(false, allowLocalTestProxy: true, offlineFixture: true,
                adaptiveRoutingFixture: new(p => new Handler(req =>
                {
                    Require(p.Id == route, "Unexpected route.");
                    var url = req.RequestUri!.AbsoluteUri;
                    Interlocked.Increment(ref requests);
                    HttpContent content = req.RequestUri.Host == "api4.ipify.org" ? new StringContent(exit) :
                        pages.TryGetValue(url, out var page) ? new StringContent(page.Replace("PREFIX", prefix), Encoding.UTF8) :
                        expected.Contains(url) ? new ByteArrayContent("DATA"u8.ToArray()) :
                        throw new InvalidOperationException("Unexpected request " + url);
                    return new(HttpStatusCode.OK) { RequestMessage = req, Content = content };
                }), TimeSpan.FromSeconds(8)));
            Require(engine.BuiltinRoutes() is [{ Id: route }], "Route choices.");
            await Reject(engine.PreviewBuiltin(new("auto", cases[0].Page, "direct"), token));
            await Reject(engine.PreviewBuiltin(new("auto", "https://127.0.0.1/", route), token));
            await Reject(engine.PreviewBuiltin(new("github-folder", "https://github.com.example.org/a/b", route), token));
            await Reject(engine.PreviewBuiltin(new("auto", "https://github.com/demo/data/blob/main/foo", route), token));
            foreach (var bad in new[] { "http://example.org/x", "https://user@example.org/f", "https://example.org/",
                "https://example.org/test?q=private", "file:///x", "https://127.0.0.1/file",
                "https://a.local/x", "https://example.org/%E2%80%AEa", "https://example.org/a%2Fb", cases[^1].Page })
                await Reject(engine.PreviewBuiltin(new("auto", Wrap("qqdl", bad), route), token));
            await Reject(engine.PreviewBuiltin(new("auto", Wrap("thunder", "https://example.org/f"), route), token));
            await Reject(engine.PreviewBuiltin(new("auto", "thunder://!!!", route), token));
            foreach (string valid in new[] { Wrap("qqdl", "https://example.org/demo.txt"),
                Wrap("flashget", "[FLASHGET]https://example.org/demo.txt[/FLASHGET]"),
                Wrap("flashget", "[FLASHGET]https://example.org/demo.txt[FLASHGET]") })
            {
                var wrapped = await engine.PreviewBuiltin(new("wrapped-link", valid, route), token);
                Require(wrapped.Files.Single() is { Name: "demo.txt", Host: "example.org" }, "Visible wrapped link target.");
            }
            await Reject(engine.PreviewBuiltin(new("auto", "https://arxiv.org/abs/2301.01234", "direct"), token));
            foreach (string part in new[] { "abs/1412.12345", "abs/1501.1234", "pdf/2300.12345",
                "html/0703.2222", "pdf/1703.01234v0", "abs/hep-th/0704001", "abs/2101.22222?key=bad" })
                await Reject(engine.PreviewBuiltin(new("auto", "https://arxiv.org/" + part, route), token));
            foreach (var (page, target) in new[] { ("abs/0704.0001", "0704.0001"), ("html/1501.12345", "1501.12345"),
                ("pdf/hep-th/9901001v2.pdf", "hep-th-9901001v2") })
            {
                var pdf = await engine.PreviewBuiltin(new("auto", "https://arxiv.org/" + page, route), token);
                Require(pdf.Files.Single().Name == $"arXiv-{target}.pdf", "arXiv PDF " + page);
            }
            Require(requests == 0, "Invalid input reached the transport.");
            await Reject(engine.PreviewBuiltin(new("auto", "https://files.example.org/huge/", route), token));
            await Reject(engine.PreviewBuiltin(new("github-release", "https://github.com/demo/data", route), token));
            var many = await engine.PreviewBuiltin(new("auto", "https://files.example.org/many/", route), token);
            Require(many.Limited && many.Files.Length == 100, "Listing limit.");
            var one = await engine.PreviewBuiltin(new("auto", "https://huggingface.co/demo/data/blob/main/docs/a.bin", route), token);
            Require(one.Files is [{ Name: "a.bin" }], "Blob selection.");
            foreach (var c in cases)
            {
                int initial = requests;
                var v = await engine.PreviewBuiltin(new("auto", c.Page, route), token);
                if (c.Plugin is "arxiv" or "github-file" or "wrapped-link") Require(initial == requests, "Local link derivation.");
                Require(v.Plugin.Id == c.Plugin && v.Files.Length == (c.Plugin == "web-folder" ? 2 : 1), "Preview " + c.Plugin);
                var f = v.Files[0];
                var before = requests;
                await Reject(engine.QueueBuiltin(new(v.PreviewId, [many.Files[0].Id]), token));
                await Reject(engine.QueueBuiltin(new(v.PreviewId, [f.Id, f.Id]), token));
                var receipt = await engine.QueueBuiltin(new(v.PreviewId, [f.Id]), token);
                Require(receipt.Added.Length == 1 && receipt.Duplicates == 0, "Selection count.");
                await Reject(engine.QueueBuiltin(new(v.PreviewId, [f.Id]), token));
                var job = engine.Snapshot().Jobs.Single(j => j.Builtin?.Id == c.Plugin);
                Require(requests == before && job.Url == c.File.Replace("PREFIX", prefix) && job.Status == "Paused" &&
                    job.Builtin is { RouteId: route, CoreSha256.Length: 64 } proof && proof.FileId == f.Id, "Queue " + c.Plugin);
                engine.JobAction(job.Id, "resume");
                await engine.RunUntilIdle(token);
                var done = engine.Snapshot().Jobs.Single(j => j.Id == job.Id);
                Require(done.Status == "Finished" && done.LastRouteId == route && names.Contains(done.File) &&
                    Path.GetFileName(done.File) == f.Name && File.ReadAllBytes(done.File).AsSpan().SequenceEqual("DATA"u8),
                    $"Download {c.Plugin} {done.Status} {done.Failure?.Code} {done.Error} {done.File}");
                Console.WriteLine("Verified offline preview, selection, paused queue, route and downloaded bytes for " + c.Plugin);
            }
            await AutomationChecks(engine, cases[0].Page, route, token);
            var again = await engine.PreviewBuiltin(new("auto", cases[0].Page, route), token);
            var duplicate = await engine.QueueBuiltin(new(again.PreviewId, [again.Files[0].Id]), token);
            Require(duplicate.Added.Length == 0 && duplicate.Duplicates == 1, "Duplicate count.");
            var changed = await engine.PreviewBuiltin(new("auto", "https://pixeldrain.com/u/Short", route), token);
            var mismatch = await engine.QueueBuiltin(new(changed.PreviewId, [changed.Files[0].Id]), token);
            engine.JobAction(mismatch.Added.Single(), "resume");
            await engine.RunUntilIdle(token);
            var rejected = engine.Snapshot().Jobs.Single(j => j.Id == mismatch.Added[0]);
            Require(rejected.Status == "Error" && rejected.Error.Contains("file size is different from the preview") && !File.Exists(names[^1]),
                $"Changed file size must block publication. {rejected.Status} {rejected.Error}");
            Require(Storage.Read().Jobs.Count(j => j.Builtin != null && j.Status == "Finished") == cases.Length, "Persisted evidence.");
        }
        finally { foreach (var file in names) File.Delete(file); }
    }

    private static async Task AutomationChecks(Engine engine, string page, string route, CancellationToken token)
    {
        const string root = "/api/v1/builtin-plugins";
        string authorization = "Bearer " + Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var bearer = SHA256.HashData(Encoding.UTF8.GetBytes(authorization));
        async Task<JsonElement> Invoke(string path, object? payload = null, int expected = 200)
        {
            var context = new DefaultHttpContext();
            using var body = new MemoryStream();
            using var input = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(payload, Storage.Json));
            context.Connection.RemoteIpAddress = IPAddress.Loopback;
            context.Request.Host = new HostString("127.0.0.1", 12345);
            context.Request.Method = payload == null ? "GET" : "POST";
            context.Request.Path = root + path;
            context.Request.Headers.Authorization = authorization;
            if (payload != null)
            {
                context.Request.Body = input;
                context.Request.ContentLength = input.Length;
                context.Request.ContentType = "application/json";
            }
            context.Response.Body = body;
            await LocalTaskApi.Serve(context, engine, bearer, token);
            Require(context.Response.StatusCode == expected, $"API {path} {context.Response.StatusCode}.");
            return JsonSerializer.Deserialize<JsonElement>(body.ToArray());
        }
        Require((await Invoke("")).GetArrayLength() == Engine.BuiltinPlugins().Length &&
            (await Invoke("/routes"))[0].GetProperty("id").GetString() == route, "API catalog and routes.");
        var apiPreview = await Invoke("/preview", new { plugin = "auto", link = page, route });
        var queue = new { previewId = apiPreview.GetProperty("previewId").GetString(),
            files = new[] { apiPreview.GetProperty("files")[0].GetProperty("id").GetString() } };
        var cliQueue = await Commands.Execute(engine, ["builtin-queue-json", JsonSerializer.Serialize(queue)], token);
        Require(cliQueue.Ok && cliQueue.Result is BuiltinQueueResult { Duplicates: 1, Added.Length: 0 }, "API preview to CLI queue.");
        var cliPreview = await Commands.Execute(engine, ["builtin-preview", "web-folder", route, page], token);
        Require(cliPreview.Ok && cliPreview.Result is BuiltinPluginPreview, "CLI preview.");
        var preview = (BuiltinPluginPreview)cliPreview.Result!;
        var apiQueue = await Invoke("/queue", new BuiltinQueueInput(preview.PreviewId, [preview.Files[0].Id]), 201);
        Require(apiQueue.GetProperty("duplicates").GetInt32() == 1 && apiQueue.GetProperty("added").GetArrayLength() == 0,
            "CLI preview to API queue.");
        Console.WriteLine("Verified authenticated in-memory API and CLI preview exchanges without new downloads.");
    }

    private static async Task Reject(Task operation)
    {
        try { await operation; }
        catch (Exception e) when (e is IOException or FormatException) { return; }
        throw new InvalidOperationException("Unexpectedly accepted invalid request.");
    }

    private static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(reply(request));
    }
}
