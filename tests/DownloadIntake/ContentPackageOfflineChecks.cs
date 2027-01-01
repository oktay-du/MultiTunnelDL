using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using MultiTunnelDL.Core;

internal static class ContentPackageOfflineChecks
{
    internal static Task Run(string folder) => NzbLoopbackOfflineChecks.WithEmptyStorage(folder, Check);
    internal static Task RunSlots(string folder) => NzbLoopbackOfflineChecks.WithEmptyStorage(folder, CheckSlots);
    private static void Require(bool ok, string detail)
    {
        if (!ok) throw new Exception("Package checking · " + detail);
    }

    private static async Task Denied(Func<Task> invoke)
    {
        try { await invoke(); }
        catch (Exception e) when (e is IOException or FormatException or InvalidOperationException) { return; }
        throw new Exception("Invalid selection was accepted.");
    }

    private static async Task CheckSlots(string folder)
    {
        var ct = CancellationToken.None;
        string prefix = Path.Combine(folder, Guid.NewGuid().ToString("N"));
        string a = prefix + "-a.bin", b = prefix + "-b.bin", renamed = prefix + "-alt.bin";
        string set = prefix + "-set", metadata = prefix + ".torrent";
        string first = Path.Combine(set, Path.GetFileName(a)), second = Path.Combine(set, Path.GetFileName(b));
        // Arbitrary query fields must stay private. Credential-bearing URLs have separate denial cases in Plan16Checks.
        DownloadItem Job(string id, string kind, string path) =>
            new(id, "https://example.invalid/resource?SECRET_TOKEN", "example.invalid")
            {
                Kind = kind, File = path, OwnedOutput = true, CompletedAt = DateTimeOffset.UtcNow,
                Status = "Finished", Bytes = path == set ? 6 : 3, Total = path == set ? 6 : 3
            };
        Directory.CreateDirectory(set);
        try
        {
            File.WriteAllBytes(a, [7,8,9]); File.WriteAllBytes(b, [0,1,2]);
            File.Copy(a, first); File.Copy(b, second); File.Copy(a, renamed);
            await Engine.CreateTorrent(set, metadata, [], false, ct);
            Storage.Save(new State
            {
                Settings = new() { Folder = folder, Parallel = 1, ProbeIntervalMinutes = 0, SpeedProbeIntervalMinutes = 0,
                    IdleServiceProbeMinutes = 0, LauncherDownloadPool = false },
                TorrentTrackerDefaultsSeeded = true, TorrentTrackerExtraSourcesSeeded = true, ProbeScheduleMigrated = true,
                Jobs = [
                    Job("anchor","ftp",a), Job("web","http",b), Job("twin","http",renamed),
                    Job("set","usenet",set) with { UsenetMetrics = new(DateTimeOffset.UtcNow,2,2,0,0,0,0,0,0,[]) },
                    Job("swarm","torrent",set) with { TorrentData = Convert.ToBase64String(File.ReadAllBytes(metadata)) },
                    Job("protected","opennap",renamed) with { AccountName = "private" },
                    Job("alien","winmx",renamed) with { OwnedOutput = false }
                ]
            });
            await using var engine = new Engine(false, allowLocalTestProxy: false, offlineFixture: true);
            var options = await engine.ContentPackage(new("anchor"),ct);
            var keys = options.Options.Where(o => o.JobId is "anchor" or "web").Select(o=>o.Choice).ToArray();
            var selection = new ContentPackageRequest("anchor","preview",Choices:keys);
            var preview = await engine.ContentPackage(selection,ct);
            var saved = await engine.ContentPackage(selection with {Action="save",ExpectedRevision=preview.Revision},ct);
            var request = new ContentPackageRequest("anchor","slots",ExpectedRevision:saved.SavedRevision);
            await Denied(()=>engine.ContentPackage(request with {ExpectedRevision=null},ct));
            await Denied(()=>engine.ContentPackage(request with {Choices=keys},ct));
            await Denied(()=>engine.ContentPackage(request with {Destination=folder},ct));
            var before = await engine.ContentPackage(request,ct);
            Require(before.Slots!.All(s=>s.Status!="verified"), "no implicit package discovery");
            var indexed = await engine.IndexCompletedContent(ct);
            Require(indexed.Unavailable.Length == 0, "index fixtures");
            var result = await engine.ContentPackage(request,ct);
            var slots = result.Slots!;
            Require(result.SavedKey == preview.Preview!.Key && result.SavedRevision == saved.SavedRevision &&
                slots.Length == 11 && slots[0] is { Id:"ftp", Original:true } &&
                slots.All(s=>s.Search=="unchecked" && s.Action==null), "origin and read-only slots");
            Require(slots.Single(s=>s.Id=="https") is { Status:"members", Findings.Length:2 } &&
                slots.Single(s=>s.Id=="usenet").Status=="verified" &&
                slots.Single(s=>s.Id=="torrent").Findings.Single() is { Evidence:"verified",Reference: { } magnet } &&
                magnet.StartsWith("magnet:", StringComparison.Ordinal), "loose, package and torrent proof");
            Require(slots.Single(s=>s.Id=="opennap").Findings.Length==0 && slots.Single(s=>s.Id=="winmx").Findings.Length==0 &&
                !JsonSerializer.Serialize(result).Contains("SECRET_TOKEN"),"restricted and unowned");
            var cli = await Commands.Execute(engine, ["content-package",JsonSerializer.Serialize(request)], ct);
            Require(cli.Ok && cli.Result is ContentPackageView {Slots.Length:11}, "cli slots");
            var stamp = File.GetLastWriteTimeUtc(second);
            File.WriteAllBytes(second, [3,1,2]); File.SetLastWriteTimeUtc(second, stamp);
            var stale = (await engine.ContentPackage(request,ct)).Slots!;
            Require(stale.Where(s=>s.Id is "torrent" or "usenet").All(s=>s.Status=="review" &&
                s.Findings.Single() is { Evidence:"stale", Reference:null, NetworkId:null }), "stale package proof");
            File.WriteAllBytes(a, [9,8,7]);
            await Denied(()=>engine.ContentPackage(request,ct));
            Require(!engine.LocalTorrentSeeds().Any() && !engine.GetGnutellaSharingStatus().Running &&
                !engine.Ed2kShareStatus().Running, "no automatic sharing");
        }
        finally
        {
            foreach (string path in new[] { a,b,renamed,metadata,first,second }) File.Delete(path);
            Directory.Delete(set,false);
        }
    }

    private static async Task Check(string folder)
    {
        var prefix = Path.Combine(folder, Guid.NewGuid().ToString("N"));
        string a = prefix + ".zip", b = prefix + ".txt", ext = prefix + "-out";
        string c = Path.Combine(ext, "final.bin"), dupe = Path.Combine(ext, Path.GetFileName(b));
        var ct = CancellationToken.None;
        DownloadItem Job(string id, string file) => new(id, "https://example.invalid/x?label=PRIVATE_TOKEN", "example.invalid")
        {
            Kind = "http", File = file, OwnedOutput = true, Package = "loose", Status = "Finished",
            CompletedAt = DateTimeOffset.UtcNow, Total = 3, Bytes = 3
        };
        Directory.CreateDirectory(ext);
        try
        {
            File.WriteAllBytes(a, [1,2,3]); File.WriteAllBytes(b, [4,5,6]);
            File.WriteAllBytes(c, [7,8,9]); File.WriteAllBytes(dupe, [0,0,0]);
            Storage.Save(new State
            {
                Settings = new() { Folder = folder, Parallel = 1, ProbeIntervalMinutes = 0, SpeedProbeIntervalMinutes = 0,
                    IdleServiceProbeMinutes = 0, LauncherDownloadPool = false },
                TorrentTrackerDefaultsSeeded = true, TorrentTrackerExtraSourcesSeeded = true, ProbeScheduleMigrated = true,
                Jobs = [Job("one", a) with { Archive = new("finished", ext, Files: 2) }, Job("two", b),
                    Job("restricted", b) with { AccountName = "NoSharing" }, Job("other", c) with { OwnedOutput = false },
                    Job("partial", a) with { Status = "Paused" }]
            });
            string prev;
            await using (var engine = new Engine(false, allowLocalTestProxy: false, offlineFixture: true))
            {
                var plain = await engine.ContentPackage(new("one"), ct);
                var api = new DefaultHttpContext();
                string auth = "Bearer " + Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
                api.Connection.RemoteIpAddress = System.Net.IPAddress.Loopback;
                api.Request.Host = new HostString("127.0.0.1", 12345);
                api.Request.Method = "POST"; api.Request.Path = "/api/v1/content-package";
                api.Request.Headers.Authorization = auth;
                using var payload = new MemoryStream("""{"id":"one"}"""u8.ToArray());
                using var output = new MemoryStream();
                api.Request.Body = payload; api.Request.ContentLength = payload.Length; api.Request.ContentType = "application/json";
                api.Response.Body = output;
                await LocalTaskApi.Serve(api, engine, SHA256.HashData(Encoding.UTF8.GetBytes(auth)), ct);
                var response = Encoding.UTF8.GetString(output.ToArray());
                Require(api.Response.StatusCode == 200 && response.Contains("choice"),
                    $"api {api.Response.StatusCode} {response[..Math.Min(response.Length, 250)]}");
                var cli = await Commands.Execute(engine, ["content-package", """{"id":"one","action":"options"}"""], ct);
                Require(cli.Ok && cli.Result is ContentPackageView { Options.Length: 2, SavedCount: 0 }, "cli");
                Require(plain.Options.Length == 2 && plain.Options.All(x => !x.Saved && x.Kind == "download"), "no implicit selection");
                await Denied(() => engine.ContentPackage(new("restricted"), ct));
                var expanded = await engine.ContentPackage(new("one", Extracted: true), ct);
                Require(expanded.Options.Length == 4 && !JsonSerializer.Serialize(expanded).Contains("PRIVATE_TOKEN"), "privacy");
                string original = plain.Options.Single(x => x.JobId == "one").Choice;
                string second = plain.Options.Single(x => x.JobId == "two").Choice;
                string end = expanded.Options.Single(x => x.Name == "final.bin").Choice;
                string collision = expanded.Options.Single(x => x.Name == Path.GetFileName(b) && x.Kind == "extracted").Choice;
                await Denied(() => engine.ContentPackage(new("one","preview",true,[second,collision]),ct));
                await Denied(() => engine.ContentPackage(new("one","preview",false,[end]),ct));
                await Denied(() => engine.ContentPackage(new("one","preview",false,[second]),ct));
                await Denied(() => engine.ContentPackage(new("one","preview",false,[original,original]),ct));
                await Denied(() => engine.ContentPackage(new("one","preview",false,[original,new string('0',64)]),ct));
                var first = await engine.ContentPackage(new("one","preview",false,[original,second]),ct);
                Require(first.Preview is { Package: true, Files.Length: 2, Length: 6 }, "loose");
                var preview = await engine.ContentPackage(new("one","preview",true,[second,end]),ct);
                Require(preview.Preview!.Key != first.Preview!.Key && preview.SavedKey == null, "separate preview");
                var stamp = File.GetLastWriteTimeUtc(c);
                File.WriteAllBytes(c,[7,8,0]); File.SetLastWriteTimeUtc(c,stamp);
                await Denied(() => engine.ContentPackage(new("one","save",true,[end,second],preview.Revision),ct));
                File.WriteAllBytes(c,[7,8,9]);
                var save = new ContentPackageRequest("one","save",true,[end,second],preview.Revision);
                var saved = await engine.ContentPackage(save,ct);
                Require(saved.SavedCount == 2 && saved.SavedKey == preview.Preview.Key, "save");
                await Denied(() => engine.ContentPackage(save,ct));
                prev = saved.SavedRevision!;
                Require(!engine.LocalTorrentSeeds().Any() && !engine.GetGnutellaSharingStatus().Running &&
                    !engine.Ed2kShareStatus().Running, "purely local");
            }
            await using var again = new Engine(false,allowLocalTestProxy:false,offlineFixture:true);
            var after = await again.ContentPackage(new("one", Extracted:true),ct);
            Require(after.SavedRevision == prev && after.Options.Count(x=>x.Saved) == 2, "persistence");
            string destination = prefix + "-upload";
            Directory.CreateDirectory(destination);
            string blocked = Path.Combine(destination, "final.bin");
            try
            {
                var move = new ContentPackageRequest("one", "relocation-preview", true, ExpectedRevision: prev, Destination: destination);
                var origins = (await again.ContentPackage(move with {Action="slots",Destination=null},ct)).Slots!;
                Require(origins[0].Original && origins[0].Findings.Any(f=>f.Evidence=="extracted" &&
                    f.Name=="final.bin" && f.Reference==null) && origins.All(s=>s.Status!="verified"), "extracted provenance");
                await Denied(() => again.ContentPackage(move with { ExpectedRevision = new string('0',64) }, ct));
                await Denied(() => again.ContentPackage(move with { Extracted = false }, ct));
                await Denied(() => again.ContentPackage(move with { Choices = [after.Options[0].Choice] }, ct));
                await Denied(() => again.ContentPackage(move with { Action = "forget" }, ct));
                await Denied(() => again.ContentPackage(move with { Action = "move" }, ct));
                foreach (var path in new[] { "", @"C:\", "relative", @"\\invalid.invalid\share", @"\\?\C:\foo",
                    @"C:\NUL.txt", destination + @"\..", destination + ":stream", destination + " ", ext, b })
                    await Denied(() => again.ContentPackage(move with { Destination = path }, ct));
                var review = await again.ContentPackage(move,ct);
                var plan = review.Relocation!;
                Require(plan.CanStage && plan.SpaceSufficient && plan.RequiredBytes == 6 &&
                    plan.Members.All(m => !m.CrossVolume) && plan.Members.Length == 2 && review.SavedRevision == prev &&
                    plan.RollbackOrder.SequenceEqual(plan.Members.Reverse().Select(m => m.Name)), "copy preview and inverse");
                var scenarios = plan.Simulations.ToDictionary(s => s.Scenario);
                string head = plan.Members[0].Name, last = plan.Members[1].Name;
                Require(scenarios.Count == 5 && scenarios["cancel"] is { Staged: 1, NeedsReview: false, RestoredReferences.Length: 0 }
                    && scenarios["cancel"].RevertedCopies.SequenceEqual([head]), "abort only staged files");
                foreach (string kind in new[] { "changed", "replaced" })
                    Require(scenarios[kind] is { NeedsReview: true, ReferencesRestored: true, RestoredReferences.Length: 0 }
                        && scenarios[kind].PreservedTargets.SequenceEqual([head]) && scenarios[kind].RevertedCopies.SequenceEqual([last]),
                        "changed content or receipt " + kind);
                Require(!scenarios["switch-failed"].NeedsReview && scenarios["switch-failed"].RestoredReferences.SequenceEqual([head])
                    && scenarios["switch-failed"].RevertedCopies.SequenceEqual(plan.RollbackOrder), "restore partial reference switch");
                Require(scenarios["reference-conflict"] is { ReferencesRestored: false, NeedsReview: true } &&
                    scenarios["reference-conflict"].RevertedCopies.SequenceEqual([last]) &&
                    scenarios["reference-conflict"].PreservedTargets.SequenceEqual([head]), "preserve externally changed reference");
                Require(!JsonSerializer.Serialize(plan).Contains("PRIVATE_TOKEN") && !Directory.EnumerateFileSystemEntries(destination).Any(),
                    "read only");
                var previewCli = await Commands.Execute(again, ["content-package", JsonSerializer.Serialize(move)], ct);
                Require(previewCli.Ok && previewCli.Result is ContentPackageView { Relocation.CanStage: true }, "cli relocation");
                var scarce = ContentRelocation.Summarize(plan.PackageKey, plan.Members, 5);
                Require(!scarce.SpaceSufficient && !scarce.CanStage && scarce.RollbackOrder.Length == 0, "low space");
                var withSeed = ContentRelocation.Summarize(plan.PackageKey,
                    [plan.Members[0] with { Dependency = "Seed", CrossVolume = true }], 3);
                Require(withSeed.SpaceSufficient && !withSeed.CanStage && withSeed.Members[0].CrossVolume, "seed dependency");
                Require(!ContentRelocation.Covers(destination, destination+"2") &&
                    ContentRelocation.Covers(destination.ToUpperInvariant(), blocked), "directory boundaries");
                File.WriteAllBytes(blocked, [42]);
                var conflict = (await again.ContentPackage(move,ct)).Relocation!;
                Require(!conflict.CanStage && conflict.Simulations.Length == 0 && conflict.Members.Single(m=>m.Name=="final.bin").Conflict != null &&
                    File.ReadAllBytes(blocked) is [42] && conflict.RollbackOrder.Length == 0, "collision");
                var own = (await again.ContentPackage(move with { Destination = folder },ct)).Relocation!;
                Require(!own.CanStage && own.Members.Any(m=>m.Conflict?.Contains("identical")==true), "source equals target");
                var savedStamp = File.GetLastWriteTimeUtc(c);
                File.WriteAllBytes(c,[1,2,3]); File.SetLastWriteTimeUtc(c,savedStamp);
                await Denied(() => again.ContentPackage(move,ct));
                File.WriteAllBytes(c,[7,8,9]);
                Require((await again.ContentPackage(new("one", Extracted:true),ct)).SavedRevision == prev, "preserve selection");
            }
            finally
            {
                File.Delete(blocked);
                Directory.Delete(destination,false);
            }
            await Denied(() => again.ContentPackage(new("one","forget",ExpectedRevision:new string('0',64)),ct));
            var cleared = await again.ContentPackage(new("one","forget",ExpectedRevision:prev),ct);
            Require(cleared.SavedCount == 0 && File.Exists(a) && File.Exists(b) && File.Exists(c), "forget only");
            File.Delete(dupe);
            await Denied(() => again.ContentPackage(new("one", Extracted:true),ct));
        }
        finally
        {
            foreach (var path in new[] { a,b,c,dupe }) File.Delete(path);
            Directory.Delete(ext, false);
        }
    }
}
