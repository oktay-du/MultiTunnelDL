using System.Text;
using System.Text.Json;
using MultiTunnelDL.Core;

internal static class ContentMetadataOfflineChecks
{
    internal static Task Run(string folder) => NzbLoopbackOfflineChecks.WithEmptyStorage(folder, Check);
    private static void Require(bool pass, string detail)
    {
        if (!pass) throw new Exception("Content metadata: " + detail);
    }

    private static async Task Check(string folder)
    {
        string path = Path.Combine(folder, "review-" + Guid.NewGuid().ToString("N") + ".bin");
        string other = path + ".other";
        var ct = CancellationToken.None;
        try
        {
            var payload = Enumerable.Range(0, 270020).Select(n => (byte)(n*3)).ToArray();
            File.WriteAllBytes(path, payload);
            payload[128001] ^= 1;
            File.WriteAllBytes(other, payload);
            await Engine.CreateTorrent(path, path + ".torrent", [], false, ct);
            await Engine.CreateTorrent(other, other + ".torrent", [], false, ct);
            byte[] valid = File.ReadAllBytes(path + ".torrent"), invalid = File.ReadAllBytes(other + ".torrent");
            var hash = Torrent.LocalMetadata(valid).FileList.InfoHash;
            string magnet = "magnet:?xt=urn:btih:" + hash + "&dn=NEVER_PRINT";
            string first = "<file subject='a'><segments><segment number='1'>one@x</segment><segment number='2'>two@x</segment></segments></file>";
            string second = "<file><segments><segment number='1'>three@x</segment></segments></file>";
            byte[] Nzb(string data) => Encoding.UTF8.GetBytes("<nzb>" + data + "</nzb>");
            var a = Nzb(first + second);
            var b = Nzb(second + first.Replace("'a'", "'b'").Replace("two@x", "&lt;two@x&gt;"));
            var c = Nzb(first.Replace("one@x", "ONE@x") + second);
            Require(Engine.ArticleIdentity(a) == Engine.ArticleIdentity(b) && Engine.ArticleIdentity(a) != Engine.ArticleIdentity(c),
                "article order, case and subject");
            var job = new DownloadItem("review", "https://example.invalid/data", "example.invalid")
            {
                File = path, OwnedOutput = true, Status = "Finished", Kind = "http",
                Bytes = payload.Length, Total = payload.Length, CompletedAt = DateTimeOffset.UtcNow
            };
            var identity = await ContentFiles.Identify(job, ct);
            var query = Path.GetFileName(path);
            var hits = Engine.AssessContentSearch(identity, query, [new("t", "T", "BitTorrent"), new("n", "N", "Usenet")],
                new([new(query, "T", "torrent", magnet), new(query, "Bad", "torrent", "https://t.invalid/wrong.torrent"),
                    new(query, "First", "nzb", "https://n.invalid/first?apikey=NEVER_PRINT"),
                    new(query, "Second", "nzb", "https://n.invalid/NEVER_PRINT"),
                    new(query, "Third", "nzb", "https://n.invalid/third"),
                    new(query, "Fail", "nzb", "https://n.invalid/fail"),
                    new(query, "Local", "nzb", "https://127.0.0.1/no"),
                    new(query, "Plain", "nzb", "http://n.invalid/no")], [])
                { Sources = [new("t", "T", SearchSourcePhase.Completed, 2), new("n", "N", SearchSourcePhase.Completed, 6)] });
            Require(hits.Remote?.Length == 6 && !JsonSerializer.Serialize(hits).Contains("NEVER_PRINT"), "opaque links");
            job.ContentProof = new(path, identity, DateTimeOffset.UtcNow, hits);
            Storage.Save(new State { Jobs = [job], QueueHeld = true, TorrentTrackerDefaultsSeeded = true,
                TorrentTrackerExtraSourcesSeeded = true, ProbeScheduleMigrated = true });
            string Id(string provider) => hits.Hits.Single(h => h.Provider == provider).ReviewId!;
            ContentMetadataRequest Pick(params string[] providers) => new(job.Id, identity.Key, "routeA", providers.Select(Id).ToArray());
            int calls = 0;
            Task<byte[]> Fetch(ContentFinding f, string link, CancellationToken token)
            {
                calls++;
                Require(f.Provider != "T" || link == magnet, "magnet preserved");
                return Task.FromResult(f.Provider switch
                {
                    "First" => a, "Second" => b, "Third" => c, "T" => valid, "Bad" => invalid,
                    _ => throw new IOException("NEVER_PRINT")
                });
            }
            async Task Rejected(Engine engine, ContentMetadataRequest request)
            {
                var before = calls;
                try { await engine.ReviewContentFixture(request, Fetch, ct); throw new Exception("unexpected acceptance"); }
                catch (Exception error) when (error is IOException or FormatException) { }
                Require(calls == before, "request rejected before fetch");
            }
            await using (var engine = new Engine(false, false, offlineFixture: true))
            {
                await Rejected(engine, Pick("T") with { Route = Engine.DirectRoute });
                await Rejected(engine, Pick("T") with { ExpectedKey = "changed" });
                await Rejected(engine, Pick("T") with { ReviewIds = [Guid.NewGuid().ToString("N")] });
                await Rejected(engine, Pick("First", "First"));
                await Rejected(engine, Pick("T", "First"));
                var group = await engine.ReviewContentFixture(Pick("First", "Second", "Third", "Fail"), Fetch, ct);
                var slot = group.Slots.Single(x => x.Id == "usenet");
                Require(slot.Sources.Length == 2 && slot.Sources.Single(x => x.References == 2).Providers.Length == 2 &&
                    slot.Sources.All(s => !s.Verified) && slot.Status == "review" && group.Warnings.Length == 1 &&
                    !JsonSerializer.Serialize(group).Contains("NEVER_PRINT"), "partial result and article grouping");
                await Rejected(engine, Pick("First"));
                var wrong = await engine.ReviewContentFixture(Pick("Bad"), Fetch, ct);
                Require(wrong.Slots.Single(s => s.Id == "torrent").Action == "link" && wrong.Warnings.Length == 1, "wrong torrent");
                var review = await engine.ReviewContentFixture(Pick("T"), Fetch, ct);
                var torrent = review.Slots.Single(s => s.Id == "torrent");
                Require(torrent.Action == "seed" && torrent.Sources.Single().Verified &&
                    torrent.Sources.Single().NetworkId == hash && engine.LocalTorrentSeeds().Length == 0, "validated only");
            }
            File.Delete(path + ".torrent");
            await using (var engine = new Engine(false, false, offlineFixture: true))
            {
                var read = await engine.InspectContent(new(job.Id), ct);
                Require(read.Slots.Single(s => s.Id == "torrent").Action == "seed", "persisted review without temp files");
            }
            var state = Storage.Read();
            var proof = state.Jobs.Single().ContentProof!;
            state.Jobs.Single().ContentProof = proof with { Discovery = hits with { At = DateTimeOffset.UtcNow.AddMinutes(-12) } };
            Storage.Save(state);
            await using var expired = new Engine(false, false, offlineFixture: true);
            await Rejected(expired, Pick("T"));
            Require((await expired.InspectContent(new(job.Id), ct)).Slots.SelectMany(s => s.Findings).All(f => f.ReviewId == null),
                "expired references not actionable");
        }
        finally { foreach (string file in new[] { path, other, path + ".torrent", other + ".torrent" }) File.Delete(file); }
    }
}
