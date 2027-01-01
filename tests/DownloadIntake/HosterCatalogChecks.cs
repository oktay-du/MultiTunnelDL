using System.Text;
using System.Text.Json;
using MultiTunnelDL.Core;

internal static class HosterCatalogChecks
{
    public static async Task Run()
    {
        var state = new State();
        state.Settings.HostLimits["fixed.invalid"] = 4;
        state.Profiles.Add(new("fixture-route", "VPN", "http", "http://127.0.0.1:31280"));
        state.Accounts.Add(new("Test account", "debrid-link", "fixture-route", "fixtures-only", "",
            [], "premium", 2, true, "")
        {
            CheckedAt = DateTimeOffset.UtcNow, DetectedPlan = "premium", DetectedDomains = ["checked.invalid"]
        });
        Storage.Save(state);
        await using var engine = new Engine(false, allowLocalTestProxy: true, offlineFixture: true);
        engine.SaveHosterRule("protected.invalid", ["Test account"], false, true, parallelPerRoute: 2);

        Assert(engine.HosterCatalog().Rows.Any(row => row.Domain == "checked.invalid" && row.Sources.Contains("Account verification")));
        var first = await ImportCatalog("""
            {"schema":1,"version":1,"source":"first fixture","entries":[{"provider":"debrid-link","domain":"PROTECTED.invalid"}]}
            """);
        Assert(first is { Version: 1, PreviousVersion: 0, Source: "first fixture" } &&
            first.Rows.Any(row => row.Domain == "protected.invalid" && row.LocalRule == "protected.invalid" && row.LocalLimit == 2));
        await Reject(() => ImportCatalog("""
            {"schema":1,"version":2,"source":"bad fixture","entries":[{"provider":"debrid-link","domain":"alias.invalid"},{"provider":"external","domain":"other.invalid"}]}
            """));
        await Reject(() => ImportCatalog("""
            {"schema":1,"version":1,"source":"stale fixture","entries":[]}
            """));
        Assert(engine.HosterCatalog().Version == 1 && Storage.Read().HosterCatalog?.Version == 1);
        const string next = """
            {"ok":true,"result":{"schema":1,"version":2,"source":"second fixture","entries":[{"provider":"debrid-link","domain":"alias.invalid"}]}}
            """;
        using var initialPreview = new MemoryStream(Encoding.UTF8.GetBytes(next));
        var reviewed = await engine.ReviewHosterCatalog(initialPreview, default);
        Assert(reviewed is { CurrentVersion: 1, ProposedVersion: 2, Added: 1, Removed: 1, CanImport: true } &&
            reviewed.Changes.Any(item => item is { Domain: "protected.invalid", Action: "remove", LocalRule: "protected.invalid", LocalLimit: 2 }));
        using var changedFile = new MemoryStream(Encoding.UTF8.GetBytes(next + "\n"));
        try
        {
            _ = await engine.ImportHosterCatalog(changedFile, default, reviewed.Revision);
            throw new InvalidOperationException("The catalog changed after review.");
        }
        catch (HosterCatalogReviewChangedException error) when (error.CurrentRevision != reviewed.Revision) { }
        Assert(engine.HosterCatalog().Version == 1);
        using var approved = new MemoryStream(Encoding.UTF8.GetBytes(next));
        var second = await engine.ImportHosterCatalog(approved, default, reviewed.Revision);
        Assert(second is { Version: 2, PreviousVersion: 1 } && second.Rows.Any(row => row.Domain == "alias.invalid"));
        Assert(engine.Accounts().Single().Domains.SequenceEqual(["checked.invalid"]));
        Assert(engine.RollbackHosterCatalog().Version == 1 && Storage.Read().HosterCatalog?.Version == 1);
        Assert(engine.RollbackHosterCatalog().Version is null && Storage.Read().HosterCatalog is null);

        var result = await ImportRules("""
            {"ok":true,"result":[
              {"domain":"protected.invalid","accounts":[],"allowGuest":true,"requireVerified":false},
              {"domain":"sub.protected.invalid","accounts":[],"allowGuest":true,"requireVerified":false},
              {"domain":"fixed.invalid","accounts":[],"allowGuest":true,"requireVerified":false,"parallelPerRoute":1},
              {"domain":"portable.invalid","accounts":["Test account"],"allowGuest":false,"requireVerified":true}
            ]}
            """);
        Assert(result is { Added: 2, Skipped: 2, PreservedLimits: 1 });
        Assert(engine.HosterRules().Single(rule => rule.Domain == "protected.invalid") is { AllowGuest: false, ParallelPerRoute: 2 });
        Assert(engine.HosterRules().Single(rule => rule.Domain == "fixed.invalid").ParallelPerRoute == 4);
        await Reject(() => ImportRules("""
            [
              {"domain":"new.invalid","accounts":[],"allowGuest":true,"requireVerified":false},
              {"domain":"bad.invalid","accounts":["Missing account"],"allowGuest":false,"requireVerified":true}
            ]
            """));
        Assert(Storage.Read().HosterRules.All(rule => rule.Domain != "new.invalid"));
        var legacy = await ImportRules("""
            {"settings":{"hostLimits":{"legacy.invalid":3}},"hosterRules":[
              {"domain":"legacy.invalid","accounts":[],"allowGuest":true,"requireVerified":false,"guestRoute":"fixture-route"}
            ]}
            """);
        Assert(legacy.Added == 1 && engine.HosterRules().Single(rule => rule.Domain == "legacy.invalid") is
            { ParallelPerRoute: 3, GuestRoute: "fixture-route" });
        var exported = JsonSerializer.Serialize(engine.ExportHosterRules(), Storage.Json);
        Assert(!exported.Contains("fixtures-only", StringComparison.Ordinal));
        Assert((await ImportRules(exported)).Skipped == engine.HosterRules().Length);
        Console.WriteLine("Catalog versioning, provenance, rollback, legacy rule merge and local rule precedence verified.");

        async Task<HosterCatalogView> ImportCatalog(string json)
        {
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(json));
            return await engine.ImportHosterCatalog(input);
        }

        async Task<HosterRulesImport> ImportRules(string json)
        {
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(json));
            return await engine.ImportHosterRules(input);
        }
    }

    private static async Task Reject(Func<Task> operation)
    {
        try { await operation(); }
        catch (FormatException) { return; }
        throw new InvalidOperationException("An invalid hoster document was accepted.");
    }

    private static void Assert(bool condition)
    {
        if (!condition) throw new InvalidOperationException("Unexpected hoster catalog or rule state.");
    }
}
