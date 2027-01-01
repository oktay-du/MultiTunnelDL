using System.IO.Compression;
using System.Text.Json;
using MultiTunnelDL.Core;

internal static class DomainFilterChecks
{
    public static async Task Run(string directory)
    {
        var archivePath = Path.Combine(directory, "dns-filters-fixture.zip");
        var regional = new DomainFilterList("ir", "Regional", "ir", true, "fixture");
        var general = new DomainFilterList("general", "Global", "", true, "https://raw.githubusercontent.com/example/filters/main/list.txt");
        var optional = new DomainFilterList("fr", "France", "fr", false, "fixture");
        var english = new DomainFilterList("en", "English", "en", true, "fixture");
        if (DomainFilterCatalog.Enabled(optional, new(), "other", false) ||
            !DomainFilterCatalog.Enabled(optional, new(), "fr", true) ||
            DomainFilterCatalog.Enabled(optional, new() { IncludeRegionalLists = false }, "fr") ||
            !DomainFilterCatalog.Enabled(optional, new(Overrides: new() { ["fr"] = true }) { IncludeRegionalLists = false }, "de") ||
            DomainFilterCatalog.Enabled(general, new(Overrides: new() { ["general"] = false }), "de") ||
            !DomainFilterCatalog.Enabled(english, new(), "gb", true) ||
            DomainFilterCatalog.Enabled(english, new(), "de", true))
            throw new Exception("The standard selection of country and language lists is not correct.");
        using (var zip = ZipFile.Open(archivePath, ZipArchiveMode.Create))
        {
            Write("manifest.json", JsonSerializer.Serialize(new[] { general, regional }));
            Write("general.txt", """
                ||ads.example^
                @@||allowed.ads.example^
                ||priority.allowed.ads.example^$important
                @@||exception.priority.allowed.ads.example^$important
                @@|exact.ads.example|
                @@|priority.allowed.ads.example|
                @@|exact.priority.allowed.ads.example|$important
                ||limited.example^$third-party,important
                0.0.0.0 exact.example
                """);
            Write("ir.txt", "||regional.example^\n");
            Write("browser/github-sources.txt", "https://github.com/example/browser-filters\nhttps://lists.example.org/filter.txt\n");
            void Write(string name, string content)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                writer.Write(content);
            }
        }

        using var package = DomainFilterCatalog.UseFixturePackage(archivePath);
        using var client = Transport.Http(connect: (_, _) => throw new InvalidOperationException("Dial reached"));
        try
        {
            await using var engine = new Engine(false, allowLocalTestProxy: false, offlineFixture: true);
            engine.Configure(engine.Snapshot().Settings with { RoutingRegion = "ir", RoutingRegionConfirmed = true });
            CheckDecision("https://SUB.ADS.EXAMPLE.:443/video", DomainFilterDecision.Blocked, "sub.ads.example");
            CheckDecision("allowed.ads.example", DomainFilterDecision.Allowed);
            CheckDecision("exact.priority.allowed.ads.example", DomainFilterDecision.Allowed);
            CheckDecision("sub.exact.priority.allowed.ads.example", DomainFilterDecision.Blocked);
            CheckDecision("notads.example", DomainFilterDecision.NoMatch);
            CheckDecision("regional.example", DomainFilterDecision.Blocked);
            CheckDecision("ads.example", DomainFilterDecision.Inactive, use: DomainFilterUse.Browser | DomainFilterUse.Tor);
            CheckDecision("ads.example", DomainFilterDecision.NoMatch, preview: new(Overrides: new() { ["general"] = false }));
            CheckDecision("ads.example", DomainFilterDecision.Blocked);
            var cli = await Commands.Execute(engine, ["domain-filter-check", "ads.example"]);
            if (!cli.Ok || cli.Result is not DomainFilterCheck { Decision: DomainFilterDecision.Blocked })
                throw new Exception("The CLI does not use the stored filter configuration.");
            if ((await Commands.Execute(engine, ["domain-filter-check", "http://127.0.0.1/"])).Ok ||
                (await Commands.Execute(engine, ["domain-filter-check", "ads.example", "unknown"])).Ok)
                throw new Exception("The CLI accepts an invalid domain or an unknown filter area.");
            using (engine.UseDomainFilter(DomainFilterUse.Web))
            {
                await AssertHttp("https://sub.ads.example/", blocked: true);
                await AssertHttp("https://regional.example/", blocked: true);
                await AssertHttp("https://allowed.ads.example/", blocked: false);
                await AssertHttp("https://priority.allowed.ads.example/", blocked: true);
                await AssertHttp("https://exception.priority.allowed.ads.example/", blocked: false);
                await AssertHttp("https://exact.ads.example/", blocked: false);
                await AssertHttp("https://sub.exact.ads.example/", blocked: true);
                await AssertHttp("https://exact.priority.allowed.ads.example/", blocked: false);
                await AssertHttp("https://sub.exact.priority.allowed.ads.example/", blocked: true);
                await AssertHttp("https://limited.example/", blocked: false);
                await AssertHttp("https://sub.exact.example/", blocked: false);
                await AssertHttp("https://notads.example/", blocked: false);
            }
            engine.Configure(engine.Snapshot().Settings with { RoutingRegion = "tr", RoutingRegionConfirmed = true });
            using (engine.UseDomainFilter(DomainFilterUse.Web))
                await AssertHttp("https://regional.example/", blocked: false);
            engine.SaveDomainFilters(new(true, DomainFilterUse.Browser, new() { ["ir"] = true }));
            using (engine.UseDomainFilter(DomainFilterUse.Web))
                await AssertHttp("https://ads.example/", blocked: false);
            using (engine.UseDomainFilter(DomainFilterUse.Browser))
                await AssertHttp("https://regional.example/", blocked: true);
            engine.SaveDomainFilters(new(false));
            using (engine.UseDomainFilter(DomainFilterUse.Web))
                await AssertHttp("https://ads.example/", blocked: false);
            var exported = Path.Combine(directory, "exported.txt");
            DomainFilterCatalog.Export(exported, "ir");
            if (File.ReadAllText(exported) != "||regional.example^\n")
                throw new Exception("Export failed.");
            var github = Path.Combine(directory, "github.txt");
            if (DomainFilterCatalog.ExportGitHubSources(github) != 2 ||
                !File.ReadAllLines(github).SequenceEqual(new[] { "https://github.com/example/browser-filters", general.Source }))
                throw new Exception("GitHub source export failed.");

            void CheckDecision(string address, DomainFilterDecision expected, string? host = null,
                DomainFilterUse use = DomainFilterUse.Browser, DomainFilterOptions? preview = null)
            {
                var result = engine.CheckDomainFilter(address, use, preview);
                if (result != new DomainFilterCheck(host ?? address, expected))
                    throw new Exception($"Unexpected filtering decision for {address}: {result}.");
            }
        }
        finally { File.Delete(archivePath); }

        async Task AssertHttp(string url, bool blocked)
        {
            try { await client.GetAsync(url); }
            catch (Exception error) when (error.ToString().Contains(blocked ? "DNS filter" : "Dial reached", StringComparison.Ordinal))
            { return; }
            throw new Exception($"Ambiguous filter result for {url}.");
        }
    }
}
