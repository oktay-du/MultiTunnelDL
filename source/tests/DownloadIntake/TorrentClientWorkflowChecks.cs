using System.Net;
using System.Text.Json;
using MultiTunnelDL.Core;

internal static class TorrentClientWorkflowChecks
{
    private const string Magnet = "magnet:?xt=urn:btih:0123456789abcdef0123456789abcdef01234567";

    internal static async Task Run()
    {
        var endpoint = new Uri("http://127.0.0.1:8080/");
        var qbit = new Service("Fixture", "qbittorrent", endpoint.AbsoluteUri, "", "");
        using var fixture = new ClientFixture(endpoint);
        using var http = new HttpClient(fixture);

        await Reject<IOException>(() => Services.SearchQbit(qbit, http, endpoint, "C# & docs", default, "inactive", "software"));
        await Reject<FormatException>(() => Services.SearchQbit(qbit, http, endpoint, "C# & docs", default, "fixture", "movies"));
        Check(fixture.Starts == 0, "An unavailable plugin or category must not create a search.");
        var hits = await Services.SearchQbit(qbit, http, endpoint, "C# & docs", default, "fixture", "software");
        Check(hits is [{ Link: Magnet, Bytes: 123, Seeders: 7 }] && fixture.Stops == 1 && fixture.Deletes == 1,
            "Search validates its links and deletes its job even when stop fails.");

        fixture.FailResults = true;
        await Reject<IOException>(() => Services.SearchQbit(qbit, http, endpoint, "C# & docs", default, "fixture", "software"));
        Check(fixture.Starts == 2 && fixture.Stops == 2 && fixture.Deletes == 2,
            "A failed results request also cleans up its identified search job.");
        foreach (bool paused in new[] { true, false })
        {
            var receipt = JsonSerializer.SerializeToElement(
                await Services.SubmitQbitTorrent(qbit, http, endpoint, Magnet, default, paused), Storage.Json);
            Check(receipt.GetProperty("queued").GetBoolean() && receipt.GetProperty("paused").GetBoolean() == paused &&
                receipt.GetProperty("client").GetString() == qbit.Name && fixture.QueuedPaused == paused,
                "The qBittorrent receipt must describe the requested mode and match the wire flags.");
        }

        const string id = "0123456789abcdef0123456789abcdef01234567";
        string Report(int success, int failed, int pending, params string[] ids) => JsonSerializer.Serialize(new
            { added_torrent_ids = ids, success_count = success, failure_count = failed, pending_count = pending });
        Task<object> Send() => Services.SubmitQbitTorrent(qbit, http, endpoint, Magnet, default, true);
        fixture.AddResponse = Report(1, 0, 0, id.ToUpperInvariant());
        Check(await Send() is TorrentHandoffReceipt { Queued: true, Paused: true, Pending: false, TorrentId: id },
            "Modern qBittorrent confirms the selected hash.");
        fixture.AddResponse = Report(0, 0, 1);
        Check(await Send() is TorrentHandoffReceipt { Queued: false, Pending: true, TorrentId: null },
            "A pending link is not a confirmed torrent.");
        foreach (var bad in new[] { "Fails.", "Ok. but invalid", "<html>login</html>", "{}", Report(0, 1, 0),
            Report(0, 0, 0), Report(1, 0, 0), Report(1, 1, 0, id), Report(1, 0, 0, "invalid"),
            Report(1, 0, 0, new string('f', 40)), Report(1, 0, 0, id, id) })
        {
            fixture.AddResponse = bad;
            await Reject<TorrentClientException>(Send);
        }
        fixture.AddStatus = HttpStatusCode.Conflict;
        try { await Send(); throw new InvalidOperationException("Duplicate was accepted."); }
        catch (TorrentClientException error) when (error.Code == "torrent_handoff_conflict") { }

        var plugins = await Services.ConfigureDelugePlugin(http, endpoint, "Label", true, default);
        Check(plugins.Any(item => item is { Id: "Label", Scope: "Daemon", Enabled: true }), "Deluge confirms enabling the daemon plugin.");
        await Services.ConfigureDelugePlugin(http, endpoint, "Label", true, default);
        Check(fixture.DelugeUpdates == 1, "Reapplying the active Deluge state is idempotent.");
        plugins = await Services.ConfigureDelugePlugin(http, endpoint, "Label", false, default);
        Check(plugins.Any(item => item is { Id: "Label", Scope: "WebUI", Enabled: true }) &&
            plugins.Any(item => item is { Id: "Label", Scope: "Daemon", Enabled: false }),
            "Disabling the daemon plugin leaves the WebUI plugin of the same name enabled.");
        Console.WriteLine("qBittorrent search cleanup, handoff and Deluge plugin mutations verified using simulated WebUI responses.");
    }

    private sealed class ClientFixture(Uri endpoint) : HttpMessageHandler
    {
        public int Starts { get; private set; }
        public int Stops { get; private set; }
        public int Deletes { get; private set; }
        public int DelugeUpdates { get; private set; }
        public bool FailResults { get; set; }
        public bool QueuedPaused { get; private set; }
        public string AddResponse { get; set; } = "Ok.";
        public HttpStatusCode AddStatus { get; set; } = HttpStatusCode.OK;
        private bool delugeEnabled;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var uri = request.RequestUri!;
            Check(uri.Authority == endpoint.Authority, "Client workflows must keep using the configured endpoint.");
            var form = request.Content is null ? "" : await request.Content.ReadAsStringAsync(token);
            switch (uri.AbsolutePath)
            {
                case "/api/v2/search/plugins":
                    return Reply("""
                        [{"name":"fixture","enabled":true,"supportedCategories":[{"id":"software","name":"Software"}]},
                         {"name":"inactive","enabled":false}]
                        """);
                case "/api/v2/search/start":
                    Check(request.Method == HttpMethod.Post && WebUtility.UrlDecode(form) == "pattern=C# & docs&plugins=fixture&category=software",
                        "The original query and selected plugin/category are submitted together.");
                    Starts++;
                    return Reply("""{"id":7}""");
                case "/api/v2/search/status":
                    Check(uri.Query == "?id=7", "Search status belongs to the started job.");
                    return Reply("""[{"id":7,"status":"Stopped"}]""");
                case "/api/v2/search/results":
                    Check(uri.Query.Contains("id=7", StringComparison.Ordinal), "Results belong to the started job.");
                    return FailResults ? Reply("Failed result", HttpStatusCode.BadGateway) :
                        Reply(JsonSerializer.Serialize(new
                        {
                            results = new[]
                            {
                                new { fileName = "Fixture", fileUrl = Magnet, fileSize = 123, nbSeeders = 7 },
                                new { fileName = "Invalid", fileUrl = "file:///invalid", fileSize = 1, nbSeeders = 0 }
                            }
                        }));
                case "/api/v2/search/stop":
                    Check(form == "id=7", "Stop is limited to the started job.");
                    Stops++;
                    return Reply("Fixture stop failure", HttpStatusCode.InternalServerError);
                case "/api/v2/search/delete":
                    Check(form == "id=7", "Delete is limited to the started job.");
                    Deletes++;
                    return Reply("Ok.");
                case "/api/v2/torrents/add":
                    Check(WebUtility.UrlDecode(form).Contains($"urls={Magnet}", StringComparison.Ordinal), "Paused handoff preserves the magnet.");
                    var flags = form.Split('&').Skip(1).ToArray();
                    Check(flags is [] or ["paused=true", "stopped=true"], "Send both qBittorrent flags together or neither.");
                    QueuedPaused = flags.Length > 0;
                    return Reply(AddResponse, AddStatus);
                case "/json":
                    return Deluge(form);
                default:
                    throw new InvalidOperationException($"Unexpected WebUI request {uri.AbsolutePath}.");
            }
        }

        private HttpResponseMessage Deluge(string payload)
        {
            using var json = JsonDocument.Parse(payload);
            var call = json.RootElement;
            Check(call.GetProperty("id").GetInt32() == 1, "Unexpected Deluge request ID.");
            string? method = call.GetProperty("method").GetString();
            object result = method switch
            {
                "web.get_plugins" => new { available_plugins = new[] { "Label" }, enabled_plugins = new[] { "Label" } },
                "web.connected" => true,
                "core.get_available_plugins" => new[] { "Label" },
                "core.get_enabled_plugins" => delugeEnabled ? new[] { "Label" } : Array.Empty<string>(),
                "core.enable_plugin" or "core.disable_plugin" => SetDeluge(call.GetProperty("params")[0].GetString(), method == "core.enable_plugin"),
                _ => throw new InvalidOperationException($"Unexpected Deluge method {method}.")
            };
            return Reply(JsonSerializer.Serialize(new { id = 1, result, error = (string?)null }));
        }

        private bool SetDeluge(string? id, bool enabled)
        {
            Check(id == "Label", "Only the requested Deluge daemon plugin may be changed.");
            DelugeUpdates++;
            delugeEnabled = enabled;
            return true;
        }

        private static HttpResponseMessage Reply(string text, HttpStatusCode code = HttpStatusCode.OK) =>
            new(code) { Content = new StringContent(text) };
    }

    private static async Task Reject<T>(Func<Task> work) where T : Exception
    {
        try { await work(); }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
