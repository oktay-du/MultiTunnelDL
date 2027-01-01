using System.Net;
using MultiTunnelDL.Core;

internal static class NostalgiaChecks
{
    internal static async Task Run(string directory)
    {
        const string digest = "0102030405060708090a0b0c0d0e0f10";
        var textPath = Path.Combine(directory, "example.emulecollection");
        await File.WriteAllTextAsync(textPath, $"# eMule fixture\ned2k://|file|text.ogg|12|{digest}|/\n");
        var binaryPath = Path.Combine(directory, "binary.emulecollection");
        byte[] binary =
        [
            2, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 3, 0, 0, 0,
            0x81, 0x28, .. Convert.FromHexString(digest),
            0x8b, 0x02, 12, 0, 0, 0, 0, 0, 0, 0,
            0x82, 0x01, 10, 0, .. "binary.ogg"u8.ToArray()
        ];
        await File.WriteAllBytesAsync(binaryPath, binary);
        if (Ed2kFile.Parse(Ed2kCollection.Read(binary).Single().Value) is not { Name: "binary.ogg", Size: 12, Digest: digest })
            throw new Exception("Binary eMule collection did not preserve the filename, size and hash.");
        await using var engine = new Engine(false, allowLocalTestProxy: false, offlineFixture: true);
        var report = await engine.AnalyzeDownloads([Engine.ParseShellInput(textPath), Engine.ParseShellInput(binaryPath)], default);
        if (report.Downloads is not [{ Kind: "ed2k", FileName: "text.ogg" }] || report.Issues.Length != 1)
            throw new Exception("The links collector did not handle the eMule collection or deduplicate by eD2k hash.");

        const string i2p = "http://files.i2p/manual.pdf";
        var drafts = (await engine.AnalyzeDownloads([new(i2p), new("https://example.com/manual.pdf")], default)).Downloads;
        if (engine.PlanDownloads(drafts)[0].Routes.Length != 0)
            throw new Exception("An I2P download found a route before the local proxy was enabled.");
        engine.SaveI2pSettings(new(true, 4445));
        var plans = engine.PlanDownloads(drafts);
        if (plans[0].Routes is not [{ Id: "local-i2p-http" } route] || plans[0].SuggestedRoute != route.Id ||
            plans[1].Routes.Any(item => item.Id == route.Id) || Storage.Read().I2p != new I2pSettings(true, 4445))
            throw new Exception("I2P route escaped isolation or its port setting did not survive persistence.");
        engine.QueuePreparedDownloads([drafts[0]], [route.Id], new(StartPaused: true));
        if (Storage.Read().Jobs is not [{ RequiredRoute: "local-i2p-http", Status: "Paused" }])
            throw new Exception("I2P selection did not survive queue persistence.");

        string onion = "http://" + new string('a', 56) + ".onion/";
        if (Engine.OnionShareDownloadLink(onion) != onion + "download")
            throw new Exception("An OnionShare URL did not resolve to the ZIP endpoint.");
        try
        {
            Engine.OnionShareDownloadLink("https://example.com/");
            throw new Exception("A regular website was accepted as an OnionShare.");
        }
        catch (FormatException) { }

        using var fixture = new RedirectFixture();
        using var throughI2p = new HttpClient(new Transport.ProtectedRedirects(fixture, tor: false, i2p: true));
        using var response = await throughI2p.GetAsync(i2p);
        if (response.StatusCode != HttpStatusCode.OK || !fixture.Requests.SequenceEqual(["/manual.pdf", "/file.pdf"]))
            throw new Exception("An I2P redirect within the overlay did not reach its destination.");
        await MustReject(throughI2p, "http://files.i2p/outside");
        if (fixture.Requests.Count != 3) throw new Exception("A clearnet target reached the I2P transport.");

        using var normal = new RedirectFixture();
        using var throughWeb = new HttpClient(new Transport.ProtectedRedirects(normal, tor: false));
        await MustReject(throughWeb, i2p);
        if (normal.Requests.Count != 0) throw new Exception("A normal transport received a .i2p address.");

        using var tor = new RedirectFixture();
        using var throughTor = new HttpClient(new Transport.ProtectedRedirects(tor, tor: true));
        await MustReject(throughTor, onion + "outside");
        if (tor.Requests.Count != 1) throw new Exception("An OnionShare redirect was allowed to leave the overlay.");
        Console.WriteLine("eMule collection import, OnionShare URL validation and I2P route/redirect handling verified offline.");
    }

    private static async Task MustReject(HttpClient client, string url)
    {
        try
        {
            using var response = await client.GetAsync(url);
            throw new Exception("A cross-network transfer was not rejected.");
        }
        catch (IOException) { }
    }

    private sealed class RedirectFixture : HttpMessageHandler
    {
        internal List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string path = request.RequestUri!.AbsolutePath;
            Requests.Add(path);
            var location = path switch
            {
                "/manual.pdf" => new Uri("/file.pdf", UriKind.Relative),
                "/outside" => new Uri("https://example.com/"),
                _ => null
            };
            var response = new HttpResponseMessage(location is null ? HttpStatusCode.OK : HttpStatusCode.Found);
            response.Headers.Location = location;
            return Task.FromResult(response);
        }
    }
}
