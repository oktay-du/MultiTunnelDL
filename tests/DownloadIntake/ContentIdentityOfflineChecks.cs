using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using MultiTunnelDL.Core;

internal static class ContentIdentityOfflineChecks
{
    internal static Task Run(string folder) => NzbLoopbackOfflineChecks.WithEmptyStorage(folder, Check);
    private static void Require(bool pass, string detail)
    {
        if (!pass) throw new Exception("Content identity: " + detail);
    }

    private static async Task Check(string folder)
    {
        string prefix = Path.Combine(folder, Guid.NewGuid().ToString("N"));
        string original = prefix + ".bin", twin = prefix + "-copy.bin", changed = prefix + "-change.bin";
        string packageTorrent = prefix + "-set.torrent", duplicate = prefix + "-duplicate.torrent";
        string metadata = prefix + ".torrent", wrong = prefix + "-bad.torrent", package = prefix + "-set";
        byte[] bytes = Enumerable.Range(0, 321021).Select(n => (byte)n).ToArray();
        byte[] other = [.. bytes];
        other[927] ^= 1;
        var ct = CancellationToken.None;
        // Arbitrary query fields must stay private. Credential-bearing URLs have separate denial cases in Plan16Checks.
        DownloadItem Job(string id, string kind, string file) => new(id, "https://example.invalid/x?label=NEVER_PRINT", "example.invalid")
        {
            Kind = kind, File = file, OwnedOutput = true, Status = "Finished", CompletedAt = DateTimeOffset.UtcNow,
            Bytes = bytes.Length, Total = bytes.Length, ContentTags = ["test"]
        };
        try
        {
            File.WriteAllBytes(original, bytes); File.WriteAllBytes(twin, bytes); File.WriteAllBytes(changed, other);
            await Engine.CreateTorrent(original, metadata, [], false, ct);
            await Engine.CreateTorrent(changed, wrong, [], false, ct);
            var info = await ContentFiles.Identify(Job("new", "http", original), ct);
            var member = info.Files.Single();
            Require(info.Key == "sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes)), "sha");
            Require((await ContentFiles.Identify(Job("twin", "http", twin), ct)).Key == info.Key, "rename");
            Require((await ContentFiles.Identify(Job("wrong", "http", changed), ct)).Key != info.Key, "one byte");
            var a = member with { Name = "nested/a" };
            var b = member with { Name = "b" };
            var manifest = ContentFiles.Manifest([a, b], true);
            Require(ContentFiles.Manifest([b, a], true).Key == manifest.Key &&
                ContentFiles.Manifest([a with { Name = "a" }, b], true).Key != manifest.Key, "package paths");
            Directory.CreateDirectory(Path.Combine(package, "nested"));
            File.WriteAllBytes(Path.Combine(package, "nested", "a"), bytes);
            File.WriteAllBytes(Path.Combine(package, "b"), bytes);
            var bundle = Job("package", "usenet", package) with { UsenetMetrics = new(DateTimeOffset.UtcNow, 2, 2, 0, 0, 0, 0, 0, 0, []) };
            Require((await ContentFiles.Identify(bundle, ct)).Key == manifest.Key, "folder");
            var candidates = Engine.AssessContentSearch(info, "a", [new("e", "ed", "eD2k / Kad"), new("b", "bt", "BitTorrent")],
                new([new("a", "ed", "ed2k", "a", member.Length, InfoHash: member.Ed2k),
                     new("b", "ed", "ed2k", "b", member.Length, InfoHash: new string('0',32)),
                     new("a", "bt", "torrent", "https://example.invalid/x?token=NEVER_PRINT", member.Length, InfoHash: member.Sha256)], [])
                { Sources = [new("e", "ed", SearchSourcePhase.Completed, 2), new("b", "bt", SearchSourcePhase.Failed, 1)] });
            Require(candidates.Hits.Select(h => h.Evidence).SequenceEqual(["identifier", "different", "candidate"]) &&
                candidates.Status["torrent"] == "incomplete", "no hash or failure promotion");
            Require(!JsonSerializer.Serialize(candidates).Contains("NEVER_PRINT"), "link exposure");
            Storage.Save(new State
            {
                Settings = new() { Folder = folder, Parallel = 1, ProbeIntervalMinutes = 0, SpeedProbeIntervalMinutes = 0,
                    IdleServiceProbeMinutes = 0, LauncherDownloadPool = false },
                TorrentTrackerDefaultsSeeded = true, TorrentTrackerExtraSourcesSeeded = true, ProbeScheduleMigrated = true,
                Jobs = [new DownloadItem("pending", "https://example.invalid/part", "example.invalid") { Status="Paused", Kind="http" }, Job("one", "http", original), Job("two", "ftp", twin), Job("bad", "ares", changed),
                    Job("private", "torrent-i2p", original),
                    Job("browser", "http", twin) with { BrowserOrigin = new("automatic","example.invalid",DateTimeOffset.UtcNow) },
                    Job("swarm", "torrent", twin) with
                    { TorrentData = Convert.ToBase64String(File.ReadAllBytes(metadata)) }, bundle]
            });
            await using (var engine = new Engine(false, allowLocalTestProxy: false, offlineFixture: true))
            {
                var pending = await engine.InspectContent(new("pending"), ct);
                Require(pending.Slots.Length == 11 && pending.Slots.All(s => s.Status == "pending" && s.Action == null), "pending");
                var backfill = await engine.IndexCompletedContent(ct);
                Require(backfill.Indexed == 7 && backfill.Unavailable.Length == 0 &&
                    (await engine.IndexCompletedContent(ct)).AlreadyKnown == 7, "backfill");
                var setup = engine.Integrations();
                Require(setup.Features.Length == 12 && setup.Features.All(g => g.Actions.Length > 0 && g.Pending.Length > 0), "hub");
                var referenceNames = setup.Features.SelectMany(g => g.References).ToArray();
                foreach (var reference in new[] { "Motrix","curl","aria2","Gopeed","qBittorrent Enhanced Edition","Ghost Downloader 3",
                    "Mister Download Manager","AB Download Manager","rayburst","FluxDown","imFile Desktop","GeZi-downloader","Varia",
                    "hydra","PikaTorrent","aria2-next","YunGet","Ketch","GDownload","rayburst-connect","BATorrent",
                    "gezi-quark-downloader-main","FlameGet","Apocalipse Download Manager" })
                    Require(referenceNames.Contains(reference), reference);
                var browser = await Commands.Execute(engine, ["browser-tasks"], ct);
                Require(browser.Ok && browser.Result is BrowserTaskPage { Downloads: [{ Id:"browser" }] } &&
                    !JsonSerializer.Serialize(browser.Result).Contains("NEVER_PRINT"), "native browser summary");
                var view = await engine.InspectContent(new("one"), ct);
                Require(view.Slots[0].Id == "https" && view.Slots[0].Original && view.Slots.Select(s => s.Id).Distinct().Count() == 11, "slots");
                Require(view.Slots.Single(s => s.Id == "torrent").Action == "seed" &&
                    view.Slots.Single(s => s.Id == "ftp").Status == "verified" &&
                    view.Slots.Single(s => s.Id == "ares").Findings.Length == 0, "copies");
                Require(view.Slots.Single(s => s.Id == "torrent-i2p").Findings.Length == 0 &&
                    !JsonSerializer.Serialize(view).Contains("NEVER_PRINT"), "privacy");
                Require((await engine.InspectContent(new("private"), ct)).Slots.All(s => s.Action == null), "restricted");
                Require((await engine.InspectContent(new("package"), ct)).Slots.First().Id == "usenet", "package origin");
                var result = await Commands.Execute(engine, ["content-slots", "two"], ct);
                Require(result.Ok && result.Result is ContentView { Slots: [{ Id:"ftp" }, ..] }, "cli");
                await Api(engine, ct);
                await engine.LinkContentTorrent("one", info.Key, metadata, ct);
                Require(await engine.ReviewedTorrentPath("one", info.Key, ct) == metadata, "linked swarm");
                Require(await engine.ReviewedTorrentPath("two", info.Key, ct) == metadata, "reused metainfo after rename");
                try { await engine.LinkContentTorrent("one", info.Key, wrong, ct); throw new Exception("wrong torrent"); }
                catch (Exception e) when (e is IOException or FormatException) { }
                await GrantFlow(engine,info.Key,ct);
                var added = await engine.PrepareContentShares("one", info.Key, ["gnutella", "ed2k", "opennap"], ct);
                Require(added[0].Added == 1 && added[1].Added == 1 && added[2].Status == "failed", "independent targets");
                var repeat = await engine.PrepareContentShares("two", info.Key, ["ed2k", "gnutella"], ct);
                Require(repeat.All(r => r.Status == "existing") && engine.Ed2kShares().Length == 1 && engine.GnutellaShares().Length == 1, "no duplicate shares");
                Require(engine.ContentGrants("two").Length==0,"unrelated duplicate shares stay unowned");
                var permit=engine.ContentGrants("one").Single(s=>s.Target=="ed2k");
                Require(engine.RevokeContentGrant(permit.Id)==1 && engine.GnutellaShares().Length==1,"independent withdrawal");
                engine.ApproveContentTarget("one",info.Key,"ed2k",handoff:true);
            }
            Require(Storage.Read().Jobs.First(j => j.Id == "one").ContentProof?.Identity.Key == info.Key, "persistence");
            var saved = Storage.Read();
            var cached = saved.Jobs.Single(j => j.Id == "package");
            cached.ContentProof = cached.ContentProof! with { Discovery = Engine.AssessContentSearch(manifest, Path.GetFileName(package),
                [new("bt", "offline", "BitTorrent")], new([], []) { Sources = [new("bt", "offline", SearchSourcePhase.Completed, 0)] }) };
            Storage.Save(saved);
            await using var again = new Engine(false, allowLocalTestProxy: false, offlineFixture: true);
            var restored=again.ContentGrants("one");
            Require(restored.Length==2 && restored.Single(s=>s.Target=="ed2k") is {Handoff:true,Phase:"approved"},"opt-in handoff");
            var grant=restored.Single(s=>s.Target=="ed2k");
            Require((await GrantApi(again,"run",grant.Id,ct)).Contains("\"added\":1") && Storage.Read().SharePermits.Count==0,"restart and consume via API");
            Require((await GrantApi(again,"revoke",grant.Id,ct)).Contains("\"removed\":1") && again.Ed2kShares().Length==0 && again.GnutellaShares().Length==1,"withdraw after restart");
            var changedPermit=again.ApproveContentTarget("one",info.Key,"ed2k");
            Require((await again.InspectContent(new("package"), ct)).Slots.Single(s => s.Id == "torrent").Action == "create", "no match");
            await again.CreateContentTorrent("package", manifest.Key, packageTorrent, ct);
            Require((await again.InspectContent(new("package"), ct)).Slots.Single(s => s.Id == "torrent").Action == "seed", "package swarm");
            try { await again.CreateContentTorrent("package", manifest.Key, duplicate, ct); throw new Exception("duplicate swarm"); }
            catch (IOException) { }
            Require(!File.Exists(duplicate), "no duplicate torrent");
            var stamp = File.GetLastWriteTimeUtc(original);
            File.WriteAllBytes(original, other); File.SetLastWriteTimeUtc(original, stamp);
            try{await again.RunContentGrant(changedPermit.Id,ct);throw new Exception("same size and date");}catch(IOException){}
            Require(again.Ed2kShares().Length==0,"changed bytes cannot be published");
            var stale = await again.InspectContent(new("one"), ct);
            Require(stale.Protection == "changed" && stale.Slots.All(s => s.Action == null), "same time tamper");
            try { await again.PrepareContentShares("one", info.Key, ["ed2k"], ct); throw new Exception("stale"); }
            catch (IOException) { }
            Require(again.LocalTorrentSeeds().Length == 0 && !again.Ed2kShareStatus().Running &&
                !again.GetGnutellaSharingStatus().Running, "no listeners");
        }
        finally
        {
            foreach (string path in new[] { original, twin, changed, metadata, wrong, packageTorrent, duplicate, Path.Combine(package,"b"), Path.Combine(package,"nested","a") }) File.Delete(path);
            if (Directory.Exists(Path.Combine(package,"nested"))) Directory.Delete(Path.Combine(package,"nested"));
            if (Directory.Exists(package)) Directory.Delete(package);
        }
    }

    private static async Task GrantFlow(Engine engine,string key,CancellationToken token)
    {
        var one=engine.ApproveContentTarget("one",key,"ed2k");
        var two=engine.ApproveContentTarget("one",key,"gnutella");
        Require(engine.Ed2kShares().Length==0 && engine.GnutellaShares().Length==0 && engine.ContentGrants().Length==2,"no implicit shares");
        var list=await Commands.Execute(engine,["content-grants"],token);
        Require(list.Ok && !JsonSerializer.Serialize(list.Result).Contains(key),"no identity exposure");
        Require(engine.RevokeContentGrant(one.Id)==1,"cancel before execution");
        Require(!(await Commands.Execute(engine,["content-grants","run",one.Id],token)).Ok,"withdrawn");
        Require(!(await Commands.Execute(engine,["content-grants","approve","one",key,"gnutella"],token)).Ok,"desktop consent only");
        var ready=await Commands.Execute(engine,["content-grants","run",two.Id],token);
        Require(ready is {Ok:true,Result:ContentShareResult{ Added:1,Network:"gnutella" }},"grant execution");
        Require(engine.Ed2kShares().Length==0 && engine.GnutellaShares().Length==1,"one target");
        Require(!(await Commands.Execute(engine,["content-grants","run",two.Id],token)).Ok,"no replay");
        Require(engine.RevokeContentGrant(two.Id)==1 && engine.RevokeContentGrant(two.Id)==0 && engine.GnutellaShares().Length==0,"withdraw and repeat");
        try{engine.ApproveContentTarget("private",key,"ed2k");throw new Exception("private permission");}catch(IOException){}
        try{engine.ApproveContentTarget("one",key,"usenet");throw new Exception("unexpected posting");}catch(FormatException){}
        try{engine.ApproveContentTarget("one",new string('0',64),"ed2k");throw new Exception("stale identity");}catch(IOException){}
        var interrupted=engine.ApproveContentTarget("one",key,"ed2k");
        try{await engine.RunContentGrant(interrupted.Id,new CancellationToken(true));throw new Exception("cancel");}catch(OperationCanceledException){}
        Require(engine.ContentGrants().Length==0 && engine.Ed2kShares().Length==0,"cancel without share");
        Console.WriteLine("Content: single-target permission, no implicit publication, cancellation, conflicting jobs, replay and revocation passed.");
    }

    private static async Task<string> GrantApi(Engine engine,string operation,string id,CancellationToken ct)
    {
        string auth="Bearer "+Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var context=new DefaultHttpContext();
        context.Connection.RemoteIpAddress=System.Net.IPAddress.Loopback;
        context.Request.Host=new HostString("127.0.0.1",12345);
        context.Request.Method="POST";
        context.Request.Path="/api/v1/content-grants/"+operation;
        context.Request.Headers.Authorization=auth;
        using var input=new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(new {id}));
        using var output=new MemoryStream();
        context.Request.Body=input;
        context.Request.ContentType="application/json";
        context.Request.ContentLength=input.Length;
        context.Response.Body=output;
        await LocalTaskApi.Serve(context,engine,SHA256.HashData(Encoding.UTF8.GetBytes(auth)),ct);
        Require(context.Response.StatusCode==200,"API permission response");
        return Encoding.UTF8.GetString(output.ToArray());
    }

    private static async Task Api(Engine engine, CancellationToken ct)
    {
        string auth = "Bearer " + Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var ctx = new DefaultHttpContext();
        ctx.Connection.RemoteIpAddress = System.Net.IPAddress.Loopback;
        ctx.Request.Host = new HostString("127.0.0.1", 12345);
        ctx.Request.Method = "POST"; ctx.Request.Path = "/api/v1/content-slots";
        ctx.Request.Headers.Authorization = auth;
        using var payload = new MemoryStream("""{"id":"one"}"""u8.ToArray());
        using var output = new MemoryStream();
        ctx.Request.Body = payload; ctx.Request.ContentLength = payload.Length; ctx.Request.ContentType = "application/json";
        ctx.Response.Body = output;
        await LocalTaskApi.Serve(ctx, engine, SHA256.HashData(Encoding.UTF8.GetBytes(auth)), ct);
        Require(ctx.Response.StatusCode == 200 && Encoding.UTF8.GetString(output.ToArray()).Contains("sha256:"), "api");
    }
}
