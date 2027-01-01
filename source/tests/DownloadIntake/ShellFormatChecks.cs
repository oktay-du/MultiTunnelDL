using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MultiTunnelDL.Core;

internal static class ShellFormatChecks
{
    private const string Magnet = "magnet:?xt=urn:btih:0123456789abcdef0123456789abcdef01234567&dn=Fixture";

    public static async Task Run(string directory)
    {
        DownloadTransportHop warp = new("configured", "warp", "WARP", "wireguard");
        DownloadTransportHop vpn = new("configured", "vpn", "Frankfurt", "wireguard");
        DownloadTransportHop windows = new("underlay", null, "Adapter", "windows-adapter", "fixture-adapter");
        var opened = new DownloadTransportRun("vpn", DateTimeOffset.UnixEpoch, null, null, null, "running", null, [windows, warp, vpn])
        { ConfiguredPath = [warp, vpn] };
        Check(opened.PathStatus == "additional-hops" && (opened with { OpenedPath = [warp, vpn] }).PathStatus == "matching" &&
            (opened with { OpenedPath = [vpn, warp] }).PathStatus == "different" && (opened with { OpenedPath = [] }).PathStatus == "unobserved" &&
            (opened with { Status = "local-finished" }).PathStatus == "local-only",
            "Transport reports distinguish known planned hops, added underlays, missing hops and local-only work.");
        Check(opened.PathChanges is [{ Code: "additional-hop", ConfiguredIndex: null, OpenedIndex: 0 }] &&
            (opened with { OpenedPath = [vpn, warp] }).PathChanges is [{ Code: "order-changed" }] &&
            (opened with { ConfiguredPath = [windows, warp], OpenedPath = [windows with { WindowsAdapterId = "other" }, warp] }).PathChanges
                is [{ Code: "adapter-changed", ConfiguredIndex: 0, OpenedIndex: 0 }] &&
            (opened with { OpenedPath = [] }).PathChanges.Length == 0,
            "Route differences locate added and reordered hops and distinguish an unknown attempt from an observed adapter change.");
        var btsearch = Path.Combine(directory, "sample.btsearch");
        await File.WriteAllTextAsync(btsearch, """
            <OpenSearchDescription xmlns="http://a9.com/-/spec/opensearch/1.1/">
              <ShortName>Fixture</ShortName><Description>Fixture engine</Description>
              <Url template="http://example.org/search?q={searchTerms}&amp;limit=10"/>
            </OpenSearchDescription>
            """);
        await using var engine = new Engine(false, allowLocalTestProxy: false, offlineFixture: true)
            { AcceptBrowserIntake = true };
        await CheckWireGuardImport(directory, engine);
        var source = await engine.ImportBtSearch(btsearch, default);
        Check(source is { Name: "Fixture", Kind: "btsearch", Url: "https://example.org/" }, "BTSearch registration");
        var (_, template, endpoint) = Services.ReadBtSearch(await File.ReadAllBytesAsync(btsearch));
        using var http = new HttpClient(new SearchHandler());
        var hits = await Services.SearchBt(new("Fixture", "btsearch", endpoint.AbsoluteUri, "", template), http, "a&b", default);
        Check(hits.Length == 2 && hits.Any(hit => hit.Title == "Fixture" && hit.Link == Magnet) &&
            hits.Any(hit => hit.Link == "https://example.org/files/linux.torrent"), "BTSearch reads direct results");
        var preview = await Engine.PreviewBtSearch(btsearch, null, default);
        var route = engine.BtSearchRoutes().Single(choice => choice.Name == engine.Snapshot().Profiles.Single().Name);
        var pinned = await engine.InstallReviewedBtSearch(new(btsearch, route.Id, preview.Sha256), default);
        Check(pinned.Binding is { } binding && binding.RouteId == route.Id && binding.Sha256 == preview.Sha256 &&
            (await Commands.ReadSavedQuery(["btsearch-templates"], default))?.Result is BtSearchTemplateStatus[] saved &&
            saved.Single(item => item.Name == pinned.Name) == pinned, "Reviewed BTSearch route and digest persist in passive status");

        var updatedPath = Path.Combine(directory, "updated.btsearch");
        await File.WriteAllTextAsync(updatedPath, (await File.ReadAllTextAsync(btsearch)).Replace("limit=10", "limit=20"));
        var revised = await Engine.PreviewBtSearch(updatedPath, null, default);
        await RejectTemplate(new(updatedPath, route.Id, preview.Sha256), "A changed review file was accepted");
        await RejectTemplate(new(updatedPath, route.Id, revised.Sha256), "A stale update was accepted");
        await RejectTemplate(new(updatedPath, "direct", revised.Sha256, preview.Sha256), "A direct route was accepted");
        var updated = await engine.InstallReviewedBtSearch(new(updatedPath, route.Id, revised.Sha256, preview.Sha256), default);
        Check(updated.Binding?.Sha256 == revised.Sha256 && updated.Binding.RouteId == route.Id,
            "A reviewed update retained the route and replaced the intended revision");

        engine.StageShellInput(Magnet);
        engine.StageShellInput(btsearch);

        async Task RejectTemplate(BtSearchInstall request, string failure)
        {
            try
            {
                _ = await engine.InstallReviewedBtSearch(request, default);
                throw new InvalidOperationException(failure);
            }
            catch (FormatException) { }
        }
        Check(engine.TakeBrowserIntake() is [{ Local: false, Value: Magnet }, { Local: true }], "Shell forwards to intake");
        try
        {
            Engine.ParseShellInput(@"\\example.org\share\file.dlc");
            throw new InvalidOperationException("UNC shell path was accepted.");
        }
        catch (FormatException) { }

        var metalink = Path.Combine(directory, "sample.meta4");
        var hash = new string('A', 64);
        await File.WriteAllTextAsync(metalink, $"""
            <metalink xmlns="urn:ietf:params:xml:ns:metalink">
              <file name="test.bin"><url priority="2">https://example.org/secondary</url>
              <url priority="1">https://example.org/primary</url><hash type="sha-256">{hash}</hash></file>
              <file name="no-checksum.bin"><url>https://example.org/other</url></file>
            </metalink>
            """);
        var nzb = Path.Combine(directory, "sample.nzb.gz");
        await using (var file = File.Create(nzb))
        await using (var gzip = new GZipStream(file, CompressionLevel.Fastest))
            await gzip.WriteAsync("""
                <nzb><file poster="fixture" date="1" subject="fixture"><groups><group>alt.test</group></groups>
                <segments><segment bytes="3" number="1">fixture@example.org</segment></segments></file></nzb>
                """u8.ToArray());
        var analysis = await engine.AnalyzeDownloads([new(metalink, Local: true), new(nzb, Local: true)], default);
        Check(analysis.Issues.Length == 0 && analysis.Downloads is [_, _, { Kind: "usenet" }] &&
            analysis.Downloads[0].Job.Url == "https://example.org/primary" &&
            analysis.Downloads[0].Job.ExpectedChecksum == "SHA256:" + hash, "Metalink priority and checksums, local compressed NZB");

        var dlc = Path.Combine(directory, "sample.dlc");
        await File.WriteAllTextAsync(dlc, "not yet confirmed");
        var denied = await engine.AnalyzeDownloads([Engine.ParseShellInput(dlc)], default);
        Check(denied.Downloads.Length == 0 && denied.Issues.Single().Reason.Contains("DLC key retrieval was not confirmed"), "DLC requires confirmation");
        var xml = "<dlc><content><package name=\"Rml4dHVyZQ==\"><file><url>" +
            Convert.ToBase64String("https://example.org/sample.bin"u8) + "</url></file></package></content></dlc>";
        var plain = Encoding.ASCII.GetBytes(Convert.ToBase64String(Encoding.UTF8.GetBytes(xml)));
        var key = "0123456789abcdef"u8.ToArray();
        using var aes = Aes.Create();
        aes.Key = key;
        var encrypted = aes.EncryptCbc(plain, key);
        aes.Key = "cb99b5cbc24db398"u8.ToArray();
        var wrapped = aes.EncryptCbc(key, "9bc24cb995cb8db3"u8, PaddingMode.None);
        var answer = Encoding.ASCII.GetBytes($"<rc>{Convert.ToBase64String(wrapped)}</rc>");
        var decoded = await Engine.DecodeDlc(encrypted, answer, default);
        Check(decoded.Length == 1 && decoded[0].Job.Url == "https://example.org/sample.bin" &&
            decoded[0].ImportedOptions?.Package == "Fixture", "DLC envelope and container decoding");

        var settings = engine.GetSettings();
        settings.CorePath = typeof(Engine).Assembly.Location;
        engine.Configure(settings);
        var launcher = engine.Snapshot().Profiles.Single(profile => profile.Name == "wireguard-with-comments");
        engine.SetLauncherVpn(launcher.Id, "", requireHostFilter: true);
        engine.ConfigureUsenet("news.example.invalid", 563, "fixture", "fixture", launcher.Id);
        var drafts = await engine.PrepareDownloads([new(nzb, Local: true), new("https://example.invalid/file.bin")], default);
        var routes = engine.PlanDownloads(drafts);
        Check(routes[0].Routes.Any(route => route.Id == launcher.Id && !route.Offline) &&
            routes[1].Routes.All(route => route.Id != launcher.Id), "Only the configured native Usenet provider can use the launcher route");
        engine.QueuePreparedDownloads([drafts[0]], [launcher.Id], new(StartPaused: true));
        var job = engine.Snapshot().Jobs.Single();
        Check(job.RequiredRoute == launcher.Id && engine.DownloadRouteOptions(job.Id).Any(route => route.Id == launcher.Id && !route.Offline),
            "The queued native Usenet job retains its launcher route");
    }

    private static async Task CheckWireGuardImport(string directory, Engine engine)
    {
        var path = Path.Combine(directory, "wireguard-with-comments.conf");
        var configuration = """
            # Exported connection

              ; Keep the DNS line when importing
            [Interface]
            PrivateKey = fixture
            Address = 192.0.2.1/32
            DNS = 192.0.2.53
            [Peer]
            PublicKey = fixture
            AllowedIPs = 0.0.0.0/0
            Endpoint = 192.0.2.2:51820
            """;
        await File.WriteAllTextAsync(path, configuration, new UTF8Encoding(true));
        var layout = new ProfileImportGrouping("Fixture Premium", false, new() { [path] = false });
        var result = await engine.ImportFiles([path], layout);
        Check(result is { Added: 1, Duplicates: 0, Errors.Count: 0 }, "WireGuard with leading comments is imported");
        var profile = engine.Snapshot().Profiles.Single(item => item.Id == result.AddedProfileIds.Single());
        Check(profile is { Type: "sing-box/wireguard", ImportGroup: "Fixture Premium", FreeTier: false },
            "WireGuard keeps the selected package and Premium status");
        Check(engine.Export(profile.Id, share: true).Text == configuration, "WireGuard export preserves the original text");
        var wireGuard = Storage.Read().Profiles.Single(item => item.Id == profile.Id);
        var exit = wireGuard with { Id = "test-exit", Data = wireGuard.Data.Replace("192.0.2.2", "192.0.2.3") };
        var runtimeStages = new[] { wireGuard };
        Transport.LimitWireGuardPathMtu(runtimeStages, 1360);
        using var sizedChain = JsonDocument.Parse(Transport.BuildChainCore([runtimeStages[0], exit], null,
            new Dictionary<string, string>(), "192.0.2.53", "", 8080, "fixture"));
        var sizedEndpoints = sizedChain.RootElement.GetProperty("endpoints");
        Check(sizedEndpoints[0].GetProperty("mtu").GetInt32() == 1280 &&
            sizedEndpoints[1].GetProperty("mtu").GetInt32() == 1200 &&
            engine.Export(profile.Id, share: true).Text == configuration, "Nested WireGuard MTUs reserve overhead without changing the imported profile");
        var chain = new Profile("test-chain", "Two WireGuard stages", Transport.ChainProfileType,
            JsonSerializer.Serialize(new[] { wireGuard, exit }, Storage.Json));
        Check(Transport.CanBootstrapAppVpn(chain) && Transport.CanRelayThroughAppVpn(chain, wireGuard) &&
            Transport.AppRelayStages(chain, wireGuard) is [{ Id: "test-exit" }] && !Transport.CanRelayThroughAppVpn(wireGuard, chain),
            "An extra route reuses the existing WireGuard hop and opens only its own remaining stages");
        using var relayed = JsonDocument.Parse(Transport.BuildChainCore([wireGuard, exit],
            new Uri("socks5://fixture:secret@127.0.0.1:1080"), new Dictionary<string, string>(),
            "192.0.2.53", "", 8080, "fixture", relayDatagrams: true));
        var root = relayed.RootElement;
        Check(root.GetProperty("outbounds")[0].GetProperty("udp_over_tcp").GetBoolean() &&
            root.GetProperty("outbounds")[0].GetProperty("password").GetString() == "secret" &&
            root.GetProperty("endpoints")[0].GetProperty("detour").GetString() == "prior-core" &&
            root.GetProperty("endpoints")[1].GetProperty("detour").GetString() == "hop-1",
            "Every extra WireGuard stage is chained behind the authenticated local App-VPN relay");
    }

    private static void Check(bool ok, string name)
    {
        if (!ok) throw new InvalidOperationException(name);
    }

    private sealed class SearchHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Check(request.RequestUri?.Query == "?q=a%26b&limit=10", "BTSearch correctly escapes input");
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent($"""
                    <a href="{Magnet.Replace("&", "&amp;")}">Fixture</a>
                    <a href="/files/linux.torrent">Linux</a>
                    <a href="https://127.0.0.1/test.torrent">Local</a>
                    <a href="javascript:void(0)">Ignore</a>
                    """, Encoding.UTF8, "text/html")
            });
        }
    }
}
