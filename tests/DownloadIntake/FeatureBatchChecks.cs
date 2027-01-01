using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MultiTunnelDL.Core;

internal static class FeatureBatchChecks
{
    internal static async Task RunHlsSegmentFixtures(string directory)
    {
        await HlsEncryptionChecks.Run(directory);
        await CheckParallelHls(directory);
        await CheckInterruptedHls(directory);
        using var fixture = new LiveFixture();
        using var http = new HttpClient(fixture);
        var target = Path.Combine(directory, "live.ts.tmp");
        var name = await Hls.Save(http, "https://example.invalid/live.m3u8", target, (_, _) => { },
            default, liveDuration: TimeSpan.FromSeconds(5));
        if (name != "live.ts" || !File.ReadAllBytes(target).AsSpan().SequenceEqual("abc"u8) ||
            !fixture.Requests.SequenceEqual(["/live.m3u8", "/a.ts", "/b.ts", "/live.m3u8", "/c.ts"]))
            throw new Exception("Sliding HLS playlists did not record each sequence once.");
        await CheckLiveDeadline(directory);
    }

    internal static async Task Run(string directory)
    {
        await RunHlsSegmentFixtures(directory);
        await CheckFtpResume(directory);
        await CheckDownloadHeaders();
        await CheckHttpSeeds();
        CheckTorShareSelection(directory);
        await CheckPex();
        await UsenetPar2Checks.CheckAutomaticExtraction(directory);
        await ArchiveChecks.Run(directory);
        // External archive tools are reserved for the separate lab.
        await RunAfterArchives(directory);
    }

    internal static async Task CheckPex()
    {
        var from = new IPEndPoint(IPAddress.Parse("1.2.3.4"), 3456);
        var old = new IPEndPoint(IPAddress.Parse("2606:4700::1111"), 7890);
        var pex = Torrent.EncodePeerExchange(2, [from], [old]);
        if (!Torrent.ReadPeerExchange(pex).SequenceEqual([from]) ||
            !Torrent.ReadPeerExchange(pex, dropped: true).SequenceEqual([old]))
            throw new Exception("PEX compact addresses or drop lists did not round trip.");
        if (Torrent.PeerExchangeExtension([20, 0, .. "d1:md6:ut_pexi5eee"u8]) != 5)
            throw new Exception("PEX extension negotiation ignored the peer's mapping.");
        await CheckPeerExchange(from, old);
    }

    internal static async Task RunAfterArchives(string directory)
    {
        await ContentCategoryChecks.Run(directory);
        await CheckParallelSearch();
        await using var engine = new Engine(false, allowLocalTestProxy: false, offlineFixture: true);
        engine.SaveHttpDownloadSession("https://file.example:443", "sid=fixture=; verify=approved");
        if (engine.HttpDownloadSessionOrigins() is not ["https://file.example"] ||
            Storage.Read().HttpDownloadSessions is not [{ Cookie: "sid=fixture=; verify=approved" }])
            throw new Exception("The isolated session store did not preserve its canonical origin.");
        if (!engine.RemoveHttpDownloadSession("https://file.example") || Storage.Read().HttpDownloadSessions.Count != 0)
            throw new Exception("The removed cookie session remained stored.");
        var windows = engine.SaveWeeklyQueueWindows(["Monday 22:00-02:00"]);
        if (!windows.Single().Includes(new DateTime(2026, 12, 8, 1, 0, 0)) ||
            windows.Single().Includes(new DateTime(2026, 12, 8, 2, 0, 0)))
            throw new Exception("The weekly schedule did not respect a midnight boundary.");
        var limits = engine.SaveWeeklyQueueWindows(["Monday 22:00-02:00 384", "Tuesday 00:00-00:30 128"]);
        if (!Storage.Read().WeeklyQueueWindows.SequenceEqual(limits) ||
            WeeklyQueueWindow.EffectiveLimit(0, limits, new DateTime(2026, 12, 8, 0, 10, 0)) != 128 ||
            WeeklyQueueWindow.EffectiveLimit(128, limits, new DateTime(2026, 12, 8, 1, 0, 0)) != 128 ||
            WeeklyQueueWindow.EffectiveLimit(0, limits, new DateTime(2026, 12, 8, 2, 0, 0)) != 0)
            throw new Exception("The weekly schedule did not preserve priority or an overnight bandwidth cap.");
        var duplexLimits = engine.SaveWeeklyQueueWindows(["Monday 22:00-02:00 384 70", "Tuesday 00:00-00:30 0 15"],
            pauseActive: true);
        var overnight = new DateTime(2026, 12, 8, 0, 15, 0);
        if (!Storage.Read().Settings.WeeklyPauseTransfers || !Storage.Read().WeeklyQueueWindows.SequenceEqual(duplexLimits) ||
            WeeklyQueueWindow.EffectiveLimit(0, duplexLimits, overnight, upload: true) != 15 ||
            WeeklyQueueWindow.EffectiveLimit(0, duplexLimits, overnight) != 384 ||
            !engine.SaveWeeklyQueueWindows(duplexLimits.Select(window => window.ToString())).SequenceEqual(duplexLimits))
            throw new Exception("Separate download and upload caps or the weekly pause option did not round-trip.");
        CheckWeeklyTransferPause(engine);
        engine.SaveDownloadLinkFilters(["host: blocked.example", "ext: .exe"]);
        var links = await engine.AnalyzeDownloads(
            [new("https://sub.blocked.example/file.zip"), new("https://allowed.example/app.exe"), new("https://allowed.example/file.zip")],
            default);
        if (links.Downloads.Length != 1 || links.Issues.Length != 2)
            throw new Exception("The links collector did not report both matching exclusion rules.");
        if (!new TorrentRssRule("sample", "Linux iso", "beta", "route", 10, true).Matches("Linux experimental iso") ||
            new TorrentRssRule("sample", "Linux iso", "beta", "route", 10, true).Matches("Linux beta iso"))
            throw new Exception("RSS inclusion/exclusion text did not match.");
        await CheckRssRules();
        CheckPar2(directory);
        await CheckHttpRanges(directory, engine);
        CheckProfileRename(engine);
        await CheckProfileListHistory(engine, directory);
        await CheckMissingToolSettings(directory);
        await UsenetPar2Checks.Run(directory);
        await CheckNzbIndexer();
        await CheckNzbGetReceipts();
        await CheckSabNzbReceipts();
        await CheckExternalNzbReplay(directory);
        await CheckNzbClientDefaults(engine, directory);
        await RunLinkAndUploadFixtures(directory);
        Console.WriteLine("HLS Live, outbound and inbound PEX format, overnight schedule, link filtering, RSS matching and native PAR2 verified.");
    }

    private static async Task CheckProfileListHistory(Engine engine, string directory)
    {
        var source = Path.Combine(directory, "profile-list-history-fixture.txt");
        await File.WriteAllTextAsync(source, "socks5://192.0.2.83:5080");
        var initial = await engine.PreviewProfileList(new(Path: source), default);
        if (initial is not { Id: null, ParsedProfiles: 1, NewProfiles: 1, DuplicateProfiles: 0, Warnings: 0, Protocols: [{ Count: 1, NewProfiles: 1, DuplicateProfiles: 0 }], Revision.Length: 64 })
            throw new InvalidOperationException("The first preview should classify the same profile the importer will parse.");
        var first = await engine.AddProfileList(source, null, default, expectedSha256: initial.Sha256, expectedRevision: initial.Revision);
        if (first is not { Source: { Origin: "File", TorrentChecked: 0, RecentRuns: [{ Outcome: "completed", Added: 1, ContentChanged: true, AddedProfileIds.Length: 1 }] } })
            throw new InvalidOperationException("Remembering a local profile source must persist its import result without probing.");
        if (first.Source.RecentRuns[0].ReviewRevision != initial.Revision)
            throw new InvalidOperationException("A confirmed profile list refresh must retain its planned revision.");
        try
        {
            await engine.UpdateProfileList(first.Source.Id, default, initial.Sha256, initial.Revision);
            throw new InvalidOperationException("An outdated duplicate classification was accepted.");
        }
        catch (ProfileListReviewChangedException error) when (error.CurrentSha256 == initial.Sha256 && error.CurrentRevision != initial.Revision) { }
        var refreshed = await engine.UpdateProfileList(first.Source.Id, default);
        if (refreshed.Source.RecentRuns is not [{ Known: 1, Added: 0, ContentChanged: false }, { Outcome: "review_changed" }, { Added: 1 }] ||
            refreshed.Source.TorrentChecked != 0 || refreshed.Source.ContentSha256 != first.Source.ContentSha256 ||
            refreshed.Source.ContentChangedAt != first.Source.ContentChangedAt)
            throw new InvalidOperationException("Refreshing should count existing entries under the same source instead of testing them.");
        var previous = await engine.PreviewProfileList(new(Id: first.Source.Id), default);
        if (previous is not { Changed: false, NewProfiles: 0, DuplicateProfiles: 1 } || previous.Sha256 != first.Source.ContentSha256)
            throw new InvalidOperationException("A local list preview must match its imported fingerprint without updating history.");
        await File.WriteAllTextAsync(source, "socks5://192.0.2.84:5080");
        try
        {
            await engine.UpdateProfileList(first.Source.Id, default, previous.Sha256);
            throw new InvalidOperationException("A profile list changed after the reviewed fingerprint.");
        }
        catch (ProfileListChangedException) { }
        var current = await engine.PreviewProfileList(new(Id: first.Source.Id), default);
        var refused = engine.ProfileListDetails(first.Source.Id);
        if (current.Changed != true || refused.ContentSha256 != previous.Sha256 ||
            refused.RecentRuns is not [{ Outcome: "review_changed", Id.Length: 32, Added: 0 } rejected, _, _, _] ||
            rejected.ContentSha256 != current.Sha256)
            throw new InvalidOperationException("A refused import must retain the last imported revision and record the changed source.");
        var changed = await engine.UpdateProfileList(first.Source.Id, default, current.Sha256);
        if (changed.Source.ContentSha256 == refreshed.Source.ContentSha256 ||
            changed.Source.RecentRuns[0] is not { ContentChanged: true, AddedProfileIds.Length: 1 })
            throw new InvalidOperationException("A changed source must keep a new SHA-256 and the IDs imported by that run.");
        File.Move(source, source + ".missing");
        try
        {
            _ = await engine.UpdateProfileList(first.Source.Id, default);
            throw new InvalidOperationException("A missing profile source did not report a file failure.");
        }
        catch (FileNotFoundException) { }
        var saved = Engine.SavedProfileListDetails(first.Source.Id);
        if (saved.RecentRuns is not [{ Outcome: "failed", ErrorCode: "file_missing" }, { Added: 1, ContentChanged: true },
                { Outcome: "review_changed" }, { Known: 1 }, { Outcome: "review_changed" }, { Added: 1 }] ||
            saved.UpdatedAt != changed.Source.UpdatedAt || saved.TorrentChecked != 0 ||
            Engine.SavedProfileListRunReceipt(first.Source.Id, rejected.Id!) is not { Outcome: "review_changed", Added: 0 })
            throw new InvalidOperationException("Profile source history must keep prior counts and record an unsuccessful refresh.");

        string selectionFile = Path.Combine(directory, "profile-list-selected.txt");
        await File.WriteAllLinesAsync(selectionFile,
            ["socks5://fixture-user:fixture-masked@192.0.2.85:5080#Frankfurt", "https://192.0.2.86:5080#Zürich"]);
        var pageOne = await engine.PreviewProfileList(new(Path: selectionFile, Limit: 1), default);
        var pageTwo = await Engine.PreviewSavedProfileList(new(Path: selectionFile, Offset: 1, Limit: 1, ExpectedRevision: pageOne.Revision), default);
        if (pageOne is not { NextOffset: 1, Entries: [{ Index: 0, Name: "Frankfurt", New: true }] } ||
            pageTwo is not { NextOffset: null, Entries: [{ Index: 1, Name: "Zürich", New: true }] } ||
            System.Text.Json.JsonSerializer.Serialize(pageOne).Contains("fixture-masked", StringComparison.Ordinal))
            throw new InvalidOperationException("Profile selection must page over stable indices and omit the underlying credentials.");
        var selected = await engine.ImportProfileListSelection(new(Path: selectionFile, Indices: [1], ExpectedRevision: pageOne.Revision), default);
        var selectedRun = selected.Source.RecentRuns.Single();
        if (selectedRun is not { SelectedIndices: [1], UnselectedNewProfiles: 1, AddedProfileIds: [var selectedId] } ||
            !engine.Snapshot().Profiles.Any(profile => profile.Id == selectedId && profile.Name == "Zürich" && !profile.Enabled) ||
            engine.Snapshot().Profiles.Any(profile => profile.Name == "Frankfurt"))
            throw new InvalidOperationException("Only the selected reviewed profile may be imported, disabled.");
        try
        {
            await engine.PreviewProfileList(new(Id: selected.Source.Id, Offset: 1, Limit: 1, ExpectedRevision: pageOne.Revision), default);
            throw new InvalidOperationException("An old profile preview was accepted after its duplicate classification changed.");
        }
        catch (ProfileListReviewChangedException error) when (error.CurrentSha256 == pageOne.Sha256) { }
    }

    internal static async Task CheckParallelSearch()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int started = 0;
        if (!ContentFileTypes.Matches(SearchMedia.FileExtension("bundle.tar.XZ"), "archives") ||
            !ContentFileTypes.Matches(SearchMedia.FileExtension("Tool.TSX"), "code") ||
            !ContentFileTypes.Matches(SearchMedia.FileExtension("Book.EPUB"), "documents") ||
            !ContentFileTypes.Matches(SearchMedia.FileExtension("Book.EPUB"), "books") ||
            ContentFileTypes.Matches(SearchMedia.FileExtension("Unknown.extension"), "code"))
            throw new InvalidOperationException("Search and library must share file types, compound extensions and overlapping formats.");
        var torrent = new SearchHit("Torrent fixture", "Torrent", "torrent", "https://torrent.invalid/file.torrent",
            Seeders: 10, InfoHash: new string('a', 40));
        var alternate = torrent with { Source = "Alternate", Link = "https://alternate.invalid/file.torrent", Seeders = 2 };
        var nzb = new SearchHit("NZB fixture", "Usenet", "nzb", "https://nzb.invalid/file.nzb");
        async Task<SearchResults> Search(SearchHit hit, CancellationToken token)
        {
            if (Interlocked.Increment(ref started) == 2) ready.SetResult();
            await ready.Task.WaitAsync(token);
            return new([hit], []);
        }
        var result = await Engine.RunSearchSources(
            [
                new("Torrent", ct => Search(torrent, ct)),
                new("Usenet", ct => Search(nzb, ct)),
                new("Duplicate and alternate", _ => Task.FromResult(new SearchResults([torrent, alternate], []))),
                new("Unavailable", _ => throw new IOException("fixture error"))
            ], 1000, timeout.Token);
        if (started != 2 || !result.Hits.Select(hit => hit.Kind).Order().SequenceEqual(["nzb", "torrent"]) ||
            result.Hits.Single(hit => hit.Kind == "torrent") is not { OtherSources: [{ Source: "Alternate" }], MatchHash.Length: 40 } ||
            result.Errors is not ["Unavailable · fixture error"] ||
            result.Sources?.Single(source => source.Name == "Unavailable").Phase != SearchSourcePhase.Failed)
            throw new InvalidOperationException("Concurrent sources were not merged, deduplicated or isolated on failure.");

        var releaseSlow = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fastReport = new TaskCompletionSource<SearchSourceUpdate>(TaskCreationOptions.RunContinuationsAsynchronously);
        var progress = new ImmediateProgress<SearchSourceUpdate>(update =>
        {
            if (update.Status.Id == "fast" && update.Status.Phase == SearchSourcePhase.Completed)
                fastReport.TrySetResult(update);
        });
        var pending = Engine.RunSearchSources(
            [
                new("Fast fixture", _ => Task.FromResult(new SearchResults([nzb], [])
                    { Connection = new("native-http", "protected-fixture", "nzb.invalid") }), "fast"),
                new("Slow fixture", async token =>
                {
                    await releaseSlow.Task.WaitAsync(token);
                    return new([torrent], ["fixture warning"]);
                }, "slow")
            ], 1000, timeout.Token, progress);
        var first = await fastReport.Task.WaitAsync(timeout.Token);
        if (pending.IsCompleted || first.Hits is not [{ Kind: "nzb" }] || first.Status is not { Count: 1, Duration: not null, Connection.RouteId: "protected-fixture" })
            throw new InvalidOperationException("Fast search results were not reported while the slow source remained open.");
        releaseSlow.SetResult();
        var finished = await pending;
        if (finished.Hits.Length != 2 || finished.Sources?.Single(source => source.Id == "slow") is not
            { Phase: SearchSourcePhase.Partial, Count: 1, Errors: ["fixture warning"] })
            throw new InvalidOperationException("A successful partial source lost its explicit status or results.");

        var filtered = await Engine.RunSearchSources([new("Mixed", _ => Task.FromResult(new SearchResults([torrent, nzb], [])))],
            10, timeout.Token, filter: hit => hit.Kind == "nzb");
        if (filtered is not { Hits: [{ Kind: "nzb" }], Sources: [{ Count: 2, Matches: 1 }] })
            throw new InvalidOperationException("The source tally must distinguish returned results from the current filter.");

        var partialSource = new SearchSourceUpdate(new("retry", "Retry fixture", SearchSourcePhase.Partial, 2,
            Errors: ["fixture warning"]), [torrent, nzb]);
        var retry = partialSource.ForRetry();
        var refreshed = new SearchSourceUpdate(new("retry", "Retry fixture", SearchSourcePhase.Completed, 1),
            [torrent with { Seeders = 1 }]).WithRetainedHits(retry);
        if (refreshed.Status.Attempt != 2 || refreshed.PreviousAttempts is not [{ Attempt: 1, Count: 2, Errors: ["fixture warning"] }] ||
            refreshed.Hits is not { Length: 2 } || refreshed.Hits.Single(hit => hit.Kind == "torrent").Seeders != 1 ||
            new SearchSourceUpdate(new("retry", "Retry fixture", SearchSourcePhase.Completed, 0), [])
                .WithRetainedHits(retry).Hits is not { Length: 2 })
            throw new InvalidOperationException("A retried source must retain earlier distinct hits and use fresh data for the same result.");

        var unknown = torrent with { Seeders = null };
        if (SearchHitOrdering.MeetsMinimumSeeders(unknown, 1) || SearchHitOrdering.MeetsMinimumSeeders(alternate, 10) ||
            !SearchHitOrdering.MeetsMinimumSeeders(nzb, 10) ||
            !SearchHitOrdering.Order([unknown, alternate, torrent], SearchHitOrder.Seeders).SequenceEqual([torrent, alternate, unknown]) ||
            !SearchHitOrdering.Order([torrent, nzb], SearchHitOrder.Title).SequenceEqual([nzb, torrent]))
            throw new InvalidOperationException("Torrent minimum-seeder filtering or result sorting failed.");

        var strong = torrent with { Title = "Fixture.1080p.mkv", ContentCategory = ContentCategories.Movies, Bytes = 1000, Seeders = 25 };
        var scored = Engine.MergeSearchHits([alternate, nzb, strong], order: SearchHitOrder.Quality);
        if (scored[0].Source != strong.Source || scored[0].Quality?.Score != SearchQuality.Maximum ||
            scored[0].Quality?.Factors.Sum(factor => factor.Points) != SearchQuality.Maximum ||
            scored[0].OtherSources is not [{ Quality: { Score: < SearchQuality.Maximum } }])
            throw new InvalidOperationException("Search quality did not explain the selected source or keep the alternate source.");

        var interpreted = SearchText.Preview("Suche „Beispiel Titel 4K“ Staffel 02 Folge 03 auf Deutsch in 1080p über Usenet");
        if (interpreted.Request is not { Query: "Beispiel Titel 4K", Network: "Usenet",
            Media: { Language: "German", Height: 1080, Season: 2, Episode: 3 } } || interpreted.Filters.Length != 5)
            throw new InvalidOperationException("Search text changed the literal title or did not explain the filters.");
        var audio = SearchText.Preview("Fixture als FLAC mindestens 320 kbps Kategorie Music");
        if (audio.Request is not { Query: "Fixture", Category: ContentCategories.Music,
            Media: { Extension: ".flac", MinimumBitrateKbps: 320 } })
            throw new InvalidOperationException("Search text did not retain the requested file format, bitrate and category.");
        foreach (var invalid in new[] { "Titel Staffel 2 Staffel 3", "Titel in 1080p in 4K", "„Offen", "Staffel 2 Folge 3" })
        {
            try
            {
                _ = SearchText.Preview(invalid);
                throw new InvalidOperationException("Invalid search text was accepted.");
            }
            catch (FormatException) { }
        }

        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        try
        {
            await Engine.RunSearchSources([new("Cancelled", _ => throw new InvalidOperationException("Unexpected dispatch"))],
                1000, cancelled.Token);
            throw new InvalidOperationException("Cancelling multi-source search did not cancel the batch.");
        }
        catch (OperationCanceledException) when (cancelled.IsCancellationRequested) { }
        Console.WriteLine("Parallel search verified early hits, source durations, partial errors, deduplication, minimum seeders and sorting.");
    }

    private sealed class ImmediateProgress<T>(Action<T> update) : IProgress<T>
    {
        public void Report(T value) => update(value);
    }

    private static async Task CheckNzbClientDefaults(Engine engine, string directory)
    {
        var external = new Service("Get", "nzbget", "http://127.0.0.1:6789/", "", "");
        var sab = new Service("Sab", "sabnzbd", "http://127.0.0.1:8080/", "", "");
        if (Engine.PickExternalNzbClient([external, sab], new(false, true)) != sab ||
            Engine.PickExternalNzbClient([sab, external], new(true, true)) != external ||
            Engine.PickExternalNzbClient([sab], new(false, true)) != sab ||
            Engine.PickExternalNzbClient([], new(true, true)) is not null)
            throw new InvalidOperationException("External NZB preference must only select a configured client and respect system installations.");

        var preferences = engine.GetSettings();
        engine.Configure(preferences with { DefaultNzbClient = external.Name });
        try
        {
            var input = new DownloadInput("https://files.invalid/test.nzb");
            var drafts = await engine.PrepareDownloads([input], default);
            var analyzed = await engine.AnalyzeDownloads([input], default);
            if (drafts is not [{ Kind: "usenet" }] || analyzed.Downloads is not [{ Kind: "usenet" }])
                throw new InvalidOperationException("An external preference must not convert a regular NZB import to a metadata-only download.");

            engine.Configure(preferences with { DefaultNzbClient = "" });
            var nzb = Path.Combine(directory, "native-default.nzb");
            await File.WriteAllTextAsync(nzb, "<nzb><file><segments><segment number='1'>native@example</segment></segments></file></nzb>");
            await engine.NzbFile("-", nzb);
            if (!engine.ListTasks().Any(task => task.Protocol == "usenet"))
                throw new InvalidOperationException("The default NZB submission must enter the native queue without contacting an external client.");
        }
        finally { engine.Configure(preferences); }
        Console.WriteLine("Native NZB queue default and installed external client preference verified.");
    }

    private static async Task CheckNzbGetReceipts()
    {
        const string trackingId = "0123456789abcdef0123456789abcdef";
        const string parameter = Services.NzbGetReceiptParameter;
        var service = new Service("Fixture", "nzbget", "https://nzbget.fixture/sub/", "fixture-password", "fixture-user");
        var tag = new[] { new { Name = parameter, Value = trackingId } };
        var otherTag = new[] { new { Name = parameter, Value = trackingId + "0" } };
        var data = "<nzb><file><segments><segment number='1'>x@example</segment></segments></file></nzb>"u8.ToArray();
        using var fixture = new NzbGetRpcFixture();
        using var client = new HttpClient(fixture);
        fixture.Reply("append", 42);
        int id = await Services.AppendNzbGet(service, client, data, "fixture.nzb", trackingId, default);
        var append = fixture.LastArguments;
        if (id != 42 || append.GetArrayLength() != 11 || append[0].GetString() != "fixture.nzb" ||
            !Convert.FromBase64String(append[1].GetString()!).SequenceEqual(data) ||
            append[9].GetString() != parameter || append[10].GetString() != trackingId)
            throw new InvalidOperationException("NZBGet append did not preserve the payload and receipt tag.");

        fixture.Reply("listgroups", new object[]
        {
            new { NZBID = 42, Kind = "NZB", Status = "PAUSED", Parameters = otherTag },
            new { NZBID = 43, Kind = "NZB", Status = "DOWNLOADING", Parameters = tag,
                FileSizeHi = 1, FileSizeLo = 0, RemainingSizeHi = 0, RemainingSizeLo = int.MinValue, Category = "manuals" }
        });
        var active = await Services.ReadNzbGetState(service, client, trackingId, default);
        if (active is not { Id: 43, Phase: "downloading", Progress: 50, Destination: null, Category: "manuals" })
            throw new InvalidOperationException("NZBGet did not find the receipt or parse 64-bit progress.");

        fixture.Reply("listgroups", Array.Empty<object>());
        fixture.Reply("history", new object[]
        {
            new { NZBID = 43, Kind = "DUP", Status = "SUCCESS/HIDDEN", Parameters = tag, DestDir = "hidden" },
            new { NZBID = 43, Kind = "NZB", Status = "SUCCESS/ALL", Parameters = tag, DestDir = "staging", FinalDir = "media" }
        });
        var completed = await Services.ReadNzbGetState(service, client, trackingId, default);
        if (completed is not { Id: 43, Phase: "finished", Progress: 100, Destination: "media" })
            throw new InvalidOperationException("NZBGet did not prefer the final directory of the visible history entry.");

        fixture.Reply("listgroups", Array.Empty<object>());
        fixture.Reply("history", new[] { new { NZBID = 43, Kind = "NZB", Status = "FAILURE/UNPACK", Parameters = tag, DestDir = "partial" } });
        if (await Services.ReadNzbGetState(service, client, trackingId, default) is not
            { Phase: "failed", RawStatus: "FAILURE/UNPACK", Destination: null })
            throw new InvalidOperationException("NZBGet treated incomplete output as a completed destination.");

        fixture.Reply("listgroups", Array.Empty<object>());
        fixture.Reply("history", Array.Empty<object>());
        if (await Services.ReadNzbGetState(service, client, trackingId, default) is not null || fixture.Pending != 0)
            throw new InvalidOperationException("NZBGet treated a missing receipt as a completed or failed download.");
        const string duplicate = "ambiguous-fixture-receipt";
        var duplicateTag = new[] { new { Name = parameter, Value = duplicate } };
        fixture.Reply("listgroups", new object[]
        {
            new { NZBID = 43, Kind = "NZB", Status = "DOWNLOADING", Parameters = tag },
            new { NZBID = 44, Kind = "NZB", Status = "PAUSED", Parameters = duplicateTag },
            new { NZBID = 45, Kind = "NZB", Status = "QUEUED", Parameters = duplicateTag }
        });
        fixture.Reply("history", new[] { new { NZBID = 42, Kind = "NZB", Status = "SUCCESS/ALL", Parameters = otherTag } });
        var batch = await Services.ReadNzbGetStates(service, client, [trackingId, trackingId + "0", duplicate, "absent"], default);
        if (batch[trackingId].State is not { Id: 43, Phase: "downloading" } ||
            batch[trackingId + "0"].State is not { Id: 42, Phase: "finished" } ||
            batch[duplicate] is not { State: null, Error: not null } || batch.ContainsKey("absent") || fixture.Pending != 0)
            throw new InvalidOperationException("One NZBGet queue and history pass must preserve valid entries when another receipt is ambiguous.");
        fixture.Reply("listgroups", new[] { new { NZBID = 42, Kind = "NZB", Status = "DOWNLOADING", Parameters = tag } });
        fixture.Reply("history", new { unexpected = "unavailable" });
        var partial = await Services.ReadNzbGetStates(service, client, [trackingId, "absent"], default);
        if (partial[trackingId].State is not { Id: 42, Phase: "downloading" } ||
            partial["absent"] is not { State: null, LookupFailed: true } || fixture.Pending != 0)
            throw new InvalidOperationException("An unavailable NZBGet history must preserve a confirmed queue item.");

        var at = DateTimeOffset.FromUnixTimeSeconds(1700000000);
        var accepted = new NzbGetJob(trackingId, service.Name, "fixture.nzb", at, NzbId: 42, Phase: "queued");
        var conflict = Engine.ApplyNzbGetObservation(accepted, new(completed), "route-1", "Fixture route", at.AddSeconds(5));
        if (conflict is not { Found: false, Conflict: true, Job: { NzbId: 42, Phase: "queued",
                Destination: null, LastCheck: { Outcome: "correlation-error", ObservedExternalId: "43" } } })
            throw new InvalidOperationException("NZBGet may not replace an accepted job ID with a new ID carrying the same tag.");
        var recovered = Engine.ApplyNzbGetObservation(accepted with { NzbId = null, Phase = "unconfirmed" },
            new(completed), "route-1", "Fixture route", at.AddSeconds(5));
        if (recovered is not { Found: true, Conflict: false, Job: { NzbId: 43, Phase: "finished", Destination: "media" } })
            throw new InvalidOperationException("An unconfirmed receipt must still recover a unique exact tagged job.");

        var missing = Engine.ApplyNzbGetObservation(recovered.Job, null, "route-2", "Other route", at.AddSeconds(10));
        if (missing.Job is not { Destination: "media", LastCheck.Outcome: "not-listed", Checks:
                [{ Outcome: "found", ObservedExternalId: "43", ObservedPhase: "finished", ObservedDestination: "media" },
                 { Outcome: "not-listed", RouteId: "route-2", ObservedDestination: null }] })
            throw new InvalidOperationException("The NZB client check history must keep the prior observation without substituting it for a missing result.");
        var many = missing.Job;
        for (int index = 0; index < 20; index++)
            many = Engine.ApplyNzbGetObservation(many, null, "route-2", "Other route", at.AddMinutes(index + 1)).Job;
        if (many.Checks.Length != 12 || many.Checks[^1] != many.LastCheck)
            throw new InvalidOperationException("The external NZB check history must remain bounded.");

        Console.WriteLine("NZBGet receipt tags, queue progress, visible history, final path and missing/error outcomes verified.");
    }

    private static async Task CheckExternalNzbReplay(string directory)
    {
        var original = Storage.Read();
        var saved = Storage.Read();
        var service = new Service("Replay fixture", "nzbget", "https://replay.invalid/", "", "");
        var sab = new Service("SAB replay fixture", "sabnzbd", "https://sab-replay.invalid/", "fixture", "");
        saved.Services = [service, sab];
        string file = Path.Combine(directory, "replay-fixture.nzb");
        var xml = """<nzb><file><segments><segment number="1">article@example</segment></segments></file></nzb>""";
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(xml)));
        await File.WriteAllTextAsync(file, xml);
        const string originalLink = "https://indexer.invalid/reviewed.nzb?ticket=fixture-only";
        saved.NzbGetHandoffs = [new(service.Url, new("prior-nzb", service.Name, "replay-fixture.nzb", DateTimeOffset.UtcNow),
            new("same-request", hash)),
            new(service.Url, new("prior-linked", service.Name, "reviewed.nzb", DateTimeOffset.UtcNow),
                new("linked-request", hash, Engine.DigestNzbLink(originalLink)))];
        saved.SabNzbHandoffs = [new(sab.Url, new("prior-sab", sab.Name, "replay-fixture.nzb", DateTimeOffset.UtcNow,
            ExternalId: "SABnzbd_nzo_fixture", Phase: "submitted"), new("sab-request", hash))];
        Storage.Save(saved);
        try
        {
            await using var engine = new Engine(false, allowLocalTestProxy: false, offlineFixture: true);
            var pending = new ExternalNzbRequest(service.Name, "same-request", Path: file);
            var storedReceipt = engine.ExternalNzbReceipt("same-request");
            if (storedReceipt is not { RequestId: "same-request", Job.TrackingId: "prior-nzb" } || storedReceipt.Sha256 != hash ||
                Engine.SavedExternalNzbReceipt("sab-request").Job.ExternalId != "SABnzbd_nzo_fixture")
                throw new InvalidOperationException("Stored NZB receipts must be readable without a second request.");
            var existing = await engine.SubmitExternalNzb(pending, CancellationToken.None);
            var linked = await engine.SubmitExternalNzb(new(service.Name, "linked-request", Link: originalLink, Sha256: hash), CancellationToken.None);
            if (linked is not { Replay: true, Job.TrackingId: "prior-linked" })
                throw new InvalidOperationException("A pinned NZB link must reuse the receipt before opening its indexer connection.");
            var confirmed = await engine.SubmitExternalNzb(new(sab.Name, "sab-request", Path: file), CancellationToken.None);
            if (existing is not { Replay: true, State: "unconfirmed", Job.TrackingId: "prior-nzb" } ||
                confirmed is not { Replay: true, State: "recorded", Job.ExternalId: "SABnzbd_nzo_fixture" })
                throw new InvalidOperationException("Retrying an external NZB must reuse its saved handoff.");
            try
            {
                await engine.SubmitExternalNzb(pending with { Client = sab.Name }, CancellationToken.None);
                throw new InvalidOperationException("A request ID was reused for a different client.");
            }
            catch (NzbHandoffConflictException) { }
            await File.AppendAllTextAsync(file, Environment.NewLine);
            try
            {
                await engine.SubmitExternalNzb(pending, CancellationToken.None);
                throw new InvalidOperationException("A request ID was reused for different input bytes.");
            }
            catch (NzbHandoffConflictException) { }
        }
        finally { Storage.Save(original); }
    }

    private static async Task CheckSabNzbReceipts()
    {
        const string id = "SABnzbd_nzo_fixture";
        var service = new Service("Fixture", "sabnzbd", "https://sab.fixture/sub/", "test-key", "");
        using var fixture = new SabNzbFixture(id);
        using var client = new HttpClient(fixture);
        fixture.Reply("queue", """{"queue":{"slots":[{"nzo_id":"unrelated","status":"Downloading"},{"nzo_id":"SABnzbd_nzo_fixture","status":"Checking","percentage":"48.8","cat":"books","filename":"Study Notes{{hidden}}","time_added":1700000000}]}}""");
        var candidate = await Services.ReadSabNzbState(service, client, id, default);
        if (candidate is not { Phase: "verifying", Progress: 48, Category: "books", Destination: null, Name: "Study Notes", AddedAt: { } added } ||
            added != DateTimeOffset.FromUnixTimeSeconds(1700000000))
            throw new InvalidOperationException("SABnzbd status must use the selected ID and preserve its pre-check phase.");
        fixture.Reply("queue", """{"queue":{"slots":[]}}""");
        fixture.Reply("history", """{"history":{"slots":[]}}""");
        fixture.Reply("history", """{"history":{"slots":[{"nzo_id":"SABnzbd_nzo_fixture","status":"Completed","category":"books","storage":"saved","nzb_name":"Study Notes.nzb","time_added":1700000000}]}}""", archive: true);
        if (await Services.ReadSabNzbState(service, client, id, default) is not
            { Phase: "finished", Destination: "saved", Category: "books", Progress: 100, Name: "Study Notes", AddedAt: { } inHistory } ||
            inHistory != added || fixture.Pending != 0)
            throw new InvalidOperationException("The SABnzbd archive fallback must preserve the client category and finished path.");
        var receipt = new SabNzbHandoff(service.Url, new("local-fixture", service.Name, "Study Notes.nzb", added));
        string revision = Engine.SabNzbLinkRevision(receipt, id, candidate, "route1");
        if (revision != Engine.SabNzbLinkRevision(receipt, id, candidate with { Phase = "finished", Progress = 100 }, "route1") ||
            revision == Engine.SabNzbLinkRevision(receipt, id, candidate with { Name = "Another NZB" }, "route1") ||
            revision == Engine.SabNzbLinkRevision(receipt, id, candidate with { AddedAt = added.AddSeconds(1) }, "route1") ||
            revision == Engine.SabNzbLinkRevision(receipt, id, candidate, "route2"))
            throw new InvalidOperationException("A SABnzbd link revision must cover job identity and its route while allowing progress to change.");
        try
        {
            await Services.ReadSabNzbState(service, client, "../invalid", default);
            throw new InvalidOperationException("An invalid SABnzbd ID must be rejected before making a request.");
        }
        catch (FormatException) { }

        const string archived = "SABnzbd_nzo_archive";
        const string absent = "SABnzbd_nzo_absent";
        fixture.Reply("queue", """{"queue":{"slots":[{"nzo_id":"SABnzbd_nzo_fixture","status":"Downloading","percentage":"20"}]}}""",
            ids: [absent, archived, id]);
        fixture.Reply("history", """{"history":{"slots":[]}}""", ids: [absent, archived]);
        fixture.Reply("history", """{"history":{"slots":[{"nzo_id":"SABnzbd_nzo_archive","status":"Completed"}]}}""",
            archive: true, ids: [absent, archived]);
        var batch = await Services.ReadSabNzbStates(service, client, [id, archived, absent], default);
        if (batch[id].State is not { Phase: "downloading", Progress: 20 } || batch[archived].State is not { Phase: "finished" } ||
            batch.ContainsKey(absent) || fixture.Pending != 0)
            throw new InvalidOperationException("SABnzbd must query only the still-unmatched IDs after each batch pass.");

        fixture.Reply("queue", """{"queue":{"slots":[{"nzo_id":"SABnzbd_nzo_fixture","status":"Queued"}]}}""", ids: [absent, id]);
        fixture.Reply("history", """{"history":{"slots":[]}}""", ids: [absent]);
        fixture.Reply("history", """{"status":false}""", archive: true, ids: [absent]);
        var partial = await Services.ReadSabNzbStates(service, client, [id, absent], default);
        if (partial[id].State is not { Phase: "queued" } || partial[absent] is not { State: null, LookupFailed: true } || fixture.Pending != 0)
            throw new InvalidOperationException("An unavailable SABnzbd archive must preserve a confirmed queue item.");
    }

    private sealed class SabNzbFixture(string id) : HttpMessageHandler
    {
        private readonly Queue<(string Mode, string Body, bool Archive, string[] Ids)> replies = new();
        internal void Reply(string mode, string body, bool archive = false, string[]? ids = null) =>
            replies.Enqueue((mode, body, archive, ids ?? [id]));
        internal int Pending => replies.Count;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var (mode, body, archived, ids) = replies.Dequeue();
            string selection = Uri.EscapeDataString(string.Join(',', ids));
            var expected = $"https://sab.fixture/sub/api?mode={mode}&output=json&apikey=test-key&nzo_ids={selection}" +
                (archived ? "&archive=1" : "");
            if (request.Method != HttpMethod.Get || request.RequestUri?.AbsoluteUri != expected ||
                !request.Options.TryGetValue(Transport.NoRedirect, out bool direct) || !direct)
                throw new InvalidOperationException("SABnzbd reconciliation tried to open an unexpected endpoint or start a download.");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }

    private sealed class NzbGetRpcFixture : HttpMessageHandler
    {
        private readonly Queue<(string Method, object Result)> replies = new();
        internal System.Text.Json.JsonElement LastArguments { get; private set; }
        internal int Pending => replies.Count;
        internal void Reply(string method, object result) => replies.Enqueue((method, result));

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            using var payload = System.Text.Json.JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            var (method, result) = replies.Dequeue();
            if (request.RequestUri?.AbsoluteUri != "https://nzbget.fixture/sub/jsonrpc" ||
                request.Headers.Authorization?.Scheme != "Basic" ||
                !request.Options.TryGetValue(Transport.NoRedirect, out bool noRedirect) || !noRedirect ||
                payload.RootElement.GetProperty("method").GetString() != method)
                throw new InvalidOperationException("NZBGet did not call the expected endpoint and method.");
            LastArguments = payload.RootElement.GetProperty("params").Clone();
            return new(HttpStatusCode.OK)
            {
                Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(new { result, error = (object?)null, id = 1 }))
            };
        }
    }

    internal static async Task RunLinkAndUploadFixtures(string directory)
    {
        await CheckRedirectTrace();
        await CheckLimeWireUpload(directory);
    }

    private static async Task CheckRedirectTrace()
    {
        using var fixture = new LinkTraceFixture("../step?session=hidden");
        using var client = new HttpClient(fixture);
        var result = await Engine.InspectRedirects(client, new("https://source.invalid/a/start"), "fixture-route", default);
        if (result is not { RouteId: "fixture-route", Download: true, Steps: [
                { Mechanism: "http-location", Status: 302, OriginChanged: false },
                { Mechanism: "html-meta-refresh", Status: 200, OriginChanged: true },
                { Mechanism: "final", Status: 200 }
            ] } || !result.Target.EndsWith("demo.nzb.gz?file=opaque", StringComparison.Ordinal) ||
            result.Steps.Any(step => step.Address.Contains('?')))
            throw new InvalidOperationException("Redirect inspection must explain both jump types while keeping query values out of each trace step.");
        using var boundary = new LinkTraceFixture("http://source.invalid/step");
        using var boundaryClient = new HttpClient(boundary);
        try
        {
            _ = await Engine.InspectRedirects(boundaryClient, new("https://source.invalid/a/start"), "fixture-route", default);
            throw new InvalidOperationException("The redirect inspector allowed an HTTP downgrade.");
        }
        catch (IOException) when (boundary.Requests == 1) { }
        using var audited = new LinkTraceFixture("http://source.invalid/step?session=fixture");
        using var auditedClient = new HttpClient(audited);
        var stopped = await Engine.InspectRedirects(auditedClient, new("https://source.invalid/a/start?session=fixture"),
            "fixture-route", default, reportStops: true);
        if (stopped is not { StopCode: "tls_downgrade", Target: "", Download: false, RouteId: "fixture-route",
                Hops: ["https://source.invalid/a/start"], Steps: [{ Status: 302 }] } || audited.Requests != 1)
            throw new InvalidOperationException("A stopped link must retain safe trace details without requesting the rejected destination.");
        using var strict = new LinkTraceFixture("../step?session=hidden");
        using var strictClient = new HttpClient(strict);
        var restricted = await Engine.InspectRedirects(strictClient, new("https://source.invalid/a/start"),
            "fixture-route", default, reportStops: true, sameOriginOnly: true);
        if (restricted is not { StopCode: "origin_changed", StoppedAt: "https://download.invalid/demo.nzb.gz",
                Steps: [{ Status: 302 }, { Mechanism: "html-meta-refresh", Destination: "https://download.invalid/demo.nzb.gz" }] } ||
            strict.Requests != 2)
            throw new InvalidOperationException("The second origin must never be requested by a same-origin inspection.");
        int routeChecks = 0;
        using var interrupted = new LinkTraceFixture("../step");
        using var interruptedClient = new HttpClient(interrupted);
        var lost = await Engine.InspectRedirects(interruptedClient, new("https://source.invalid/a/start"),
            "fixture-route", default, reportStops: true, routeReady: () => ++routeChecks == 1);
        if (lost is not { StopCode: "route_changed", Steps.Length: 1 } || interrupted.Requests != 1)
            throw new InvalidOperationException("A changed route must stop inspection before the next HTTP request.");
        using var finalFixture = new LinkTraceFixture("../step");
        using var finalClient = new HttpClient(finalFixture);
        int finalChecks = 0;
        var finalLost = await Engine.InspectRedirects(finalClient, new("https://source.invalid/a/start"), "fixture-route",
            default, reportStops: true, routeReady: () => ++finalChecks < 6);
        if (finalLost is not { StopCode: "route_changed", Steps.Length: 3, Target: "" } || finalFixture.Requests != 3)
            throw new InvalidOperationException("A route lost during the final response must not produce an adoptable target.");
        using var redactedFixture = new LinkTraceFixture("../step?session=hidden");
        using var redactedClient = new HttpClient(redactedFixture);
        var safe = await Engine.InspectRedirects(redactedClient, new("https://source.invalid/a/start"), "fixture-route",
            default, reportStops: true, redactTarget: true);
        if (safe is not { TargetRedacted: true, Target: "", SafeTarget: "https://download.invalid", Download: true,
                Hops: ["https://source.invalid", "https://source.invalid", "https://download.invalid"],
                Steps: [{ Address: "https://source.invalid", Destination: "https://source.invalid" },
                        { Address: "https://source.invalid", Destination: "https://download.invalid" },
                        { Address: "https://download.invalid", Destination: null }] })
            throw new InvalidOperationException("A redacted link report must preserve hosts without exposing signed paths or query values.");

        var inspectedAt = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000);
        var report = Engine.DescribeLinkInspection("fixture", inspectedAt, inspectedAt.AddSeconds(1), new("https://source.invalid/a/start"), safe, false);
        if (report is not { Target: "https://download.invalid", Hops: [
                { Status: 302, Mechanism: "http-location", Origin: "https://source.invalid" },
                { Status: 200, Mechanism: "html-meta-refresh", Destination: "https://download.invalid", OriginChanged: true },
                { Status: 200, Mechanism: "final", Origin: "https://download.invalid" }] } ||
            System.Text.Json.JsonSerializer.Serialize(report).Contains("opaque", StringComparison.Ordinal))
            throw new InvalidOperationException("The saved inspection must retain the response sequence and safe authorities.");

        var review = new LinkInspectionHandoff { ExpiresAt = inspectedAt.AddMinutes(15) };
        Engine.RequireFreshLinkInspection(review, inspectedAt);
        try
        {
            Engine.RequireFreshLinkInspection(review, inspectedAt.AddMinutes(15));
            throw new InvalidOperationException("A link inspection reference remained valid at its expiry.");
        }
        catch (LinkInspectionReferenceExpiredException) { }
    }

    private sealed class LinkTraceFixture(string initialLocation) : HttpMessageHandler
    {
        internal int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Requests++;
            HttpResponseMessage response;
            if (request.RequestUri?.AbsolutePath == "/a/start")
            {
                response = new(HttpStatusCode.Redirect);
                response.Headers.Location = new(initialLocation, UriKind.RelativeOrAbsolute);
            }
            else
            {
                response = new(HttpStatusCode.OK);
                response.Content = request.RequestUri?.AbsolutePath == "/step"
                    ? new StringContent(
                        """<meta http-equiv="refresh" content="0; url=https://download.invalid/demo.nzb.gz?file=opaque">""",
                        System.Text.Encoding.UTF8, "text/html")
                    : new StringContent("");
            }
            return Task.FromResult(response);
        }
    }

    internal static void CheckTorShareSelection(string directory)
    {
        string fileName = "mtdl-tor-share-" + Guid.NewGuid().ToString("N") + ".bin";
        string file = Path.Combine(directory, fileName);
        try { VerifyTorShareSelection(directory, fileName); }
        finally { File.Delete(file); }
    }

    private static void VerifyTorShareSelection(string folder, string fileName)
    {
        var allowed = Path.Combine(folder, fileName);
        File.WriteAllBytes(allowed, [1, 2, 3]);
        if (Engine.TorSharePath(folder, fileName) != allowed)
            throw new InvalidOperationException("A completed folder can share one explicitly selected file.");
        try
        {
            Engine.TorSharePath(folder, "../outside.bin");
            throw new InvalidOperationException("The Tor share escaped the completed output folder.");
        }
        catch (FormatException) { }
        var job = new DownloadItem("shared-file", "fixture", "http") { Status = "Finished", File = folder };
        var saved = new State { Jobs = [job] };
        var request = new TorShareInput(job.Id, fileName, 7);
        var preview = Engine.PreviewTorShare(saved, request);
        if (preview is not { Size: 3, Minutes: 7, Revision.Length: 64 } || preview.FileName != fileName)
            throw new InvalidOperationException("The Tor preview must bind a single file without publishing it.");
        try
        {
            Engine.PreviewTorShare(saved, request with { Minutes = 8, ExpectedRevision = preview.Revision });
            throw new InvalidOperationException("A Tor preview may not authorize a changed duration.");
        }
        catch (TorSharePreviewChangedException) { }
        var originalWrite = File.GetLastWriteTimeUtc(allowed);
        File.WriteAllBytes(allowed, [1, 2, 4]);
        File.SetLastWriteTimeUtc(allowed, originalWrite);
        if (Engine.PreviewTorShare(saved, request).Revision == preview.Revision)
            throw new InvalidOperationException("A changed Tor share file with the same size and write time must invalidate the review.");
        File.WriteAllBytes(allowed, [1, 2, 3]);
        File.SetLastWriteTimeUtc(allowed, originalWrite);
        saved.Tor = saved.Tor with { UpstreamRoute = "second-tor-route" };
        if (Engine.PreviewTorShare(saved, request) is not { UpstreamRouteId: "second-tor-route" } switched || switched.Revision == preview.Revision)
            throw new InvalidOperationException("A different Tor underlay must produce a different review.");
        string host = new string('a', 56) + ".onion";
        string token = "/download/fixture";
        string Head(string method, string address, string path) => $"{method} {path} HTTP/1.1\r\nHost: {address}\r\n\r\n";
        if (!TorShareSession.AllowsRequest(Head("GET", host, token), host, token, out bool getIsHead) || getIsHead ||
            TorShareSession.AllowsRequest(Head("HEAD", host, token), host, token, out bool isHead) || !isHead ||
            TorShareSession.AllowsRequest(Head("GET", host, token + "?guess"), host, token, out _) ||
            TorShareSession.AllowsRequest(Head("GET", "localhost", token), host, token, out _) ||
            TorShareSession.AllowsRequest(Head("POST", host, token), host, token, out _))
            throw new InvalidOperationException("A Tor file handoff must require both the onion hostname and capability path.");
        const string etag = "\"fixture\"";
        var partial = TorShareSession.SelectBytes("GET / HTTP/1.1\r\nRange: bytes=5-9\r\nIf-Range: \"fixture\"\r\n\r\n", 40, etag, head: false);
        var tail = TorShareSession.SelectBytes("GET / HTTP/1.1\r\nRange: bytes=-10\r\n\r\n", 40, etag, head: false);
        var rest = TorShareSession.SelectBytes("GET / HTTP/1.1\r\nRange: bytes=37-\r\n\r\n", 40, etag, head: false);
        var outside = TorShareSession.SelectBytes("GET / HTTP/1.1\r\nRange: bytes=40-\r\n\r\n", 40, etag, head: false);
        var stale = TorShareSession.SelectBytes("GET / HTTP/1.1\r\nRange: bytes=5-9\r\nIf-Range: W/\"fixture\"\r\n\r\n", 40, etag, head: false);
        var head = TorShareSession.SelectBytes("HEAD / HTTP/1.1\r\nRange: bytes=5-9\r\n\r\n", 40, etag, head: true);
        var multiple = TorShareSession.SelectBytes("GET / HTTP/1.1\r\nRange: bytes=1-2,6-7\r\n\r\n", 40, etag, head: false);
        if (partial is not { Offset: 5, Length: 5, Partial: true } || tail is not { Offset: 30, Length: 10, Partial: true } ||
            rest is not { Offset: 37, Length: 3, Partial: true } || !outside.Unsatisfiable ||
            stale is not { Offset: 0, Length: 40, Partial: false } || stale != head || head != multiple)
            throw new InvalidOperationException("Wrong Tor byte range, conditional resume or HEAD behavior.");

        var coverage = new TorShareSession.CoverageCounter();
        if (coverage.Add(0, 20, 40) is not { DistinctBytes: 20, Intervals: 1 } ||
            coverage.Add(10, 15, 40) is not { DistinctBytes: 25, Intervals: 1 } ||
            coverage.Add(30, 10, 40) is not { DistinctBytes: 35, Intervals: 2 } ||
            coverage.Add(25, 5, 40) is not { DistinctBytes: 40, Intervals: 1, FullyCovered: true, LowerBound: false })
            throw new InvalidOperationException("Overlapping ranges must count bytes once and adjacent ranges must close the gap.");

        var bounded = new TorShareSession.CoverageCounter();
        for (int index = 0; index < 129; index++) bounded.Add(index * 2, 1, 260);
        if (bounded.Describe(260) is not { DistinctBytes: 128, Intervals: 128, LowerBound: true } ||
            bounded.Add(0, 260, 260) is not { DistinctBytes: 260, Intervals: 1, FullyCovered: true, LowerBound: false })
            throw new InvalidOperationException("A bounded range ledger must identify a lower bound and recover exact coverage after a complete transfer.");
    }

    private static async Task CheckLimeWireUpload(string directory)
    {
        await CheckLimeWireParts(directory);
        string selected = Path.Combine(directory, "limewire-upload.bin");
        var payload = Enumerable.Repeat((byte)0x6a, 300 * 1024).ToArray();
        await File.WriteAllBytesAsync(selected, payload);
        var current = Storage.Read();
        var fixtureState = Storage.Read();
        fixtureState.Profiles.Add(new("limewire-review-route", "Review route", "https", "https://203.0.113.3:8443"));
        fixtureState.LimeWire = new("limewire-review-route", "fixture-agent");
        const string savedUpload = "000000000000000000000000000000fa";
        var finished = DateTimeOffset.UtcNow;
        fixtureState.LimeWireUploadHistory.Add(new(savedUpload, new("confirmation-unknown", Path.GetFileName(selected),
            "limewire-review-route", "fixture-limewire-job", payload.LongLength, payload.LongLength, null, finished.AddSeconds(-2), finished)
            { RunId = savedUpload }, "confirming-upload", Convert.ToHexStringLower(SHA256.HashData(payload)), false,
            [new("proxy", "limewire-review-route", "Review route", "https")]));
        Storage.Save(fixtureState);
        try
        {
            var receipts = Engine.SavedLimeWireUploadHistory("fixture-limewire-job");
            if (receipts.Items is not [{ Id: savedUpload, Transfer.State: "confirmation-unknown", Transfer.ConfirmedFileId: null,
                    LastPhase: "confirming-upload", OpenedPath: [{ ProfileId: "limewire-review-route" }] }] ||
                Engine.SavedLimeWireUploadReceipt(savedUpload).Transfer.TotalBytes != payload.LongLength ||
                Engine.SavedLimeWireUploadHistory("other-job").Items.Length != 0 ||
                System.Text.Json.JsonSerializer.Serialize(receipts).Contains("fixture-agent", StringComparison.Ordinal))
                throw new InvalidOperationException("A stored upload receipt must keep the route and confirmation state without account credentials.");
            var input = new LimeWireUploadReviewInput(selected);
            var review = await Engine.PreviewSavedLimeWireUpload(input, default);
            if (review.Bytes != payload.Length || review.RouteId != "limewire-review-route" ||
                review.Sha256 != Convert.ToHexStringLower(SHA256.HashData(payload)))
                throw new InvalidOperationException("A LimeWire upload preview must use the exact file and protected route.");
            var changed = payload.ToArray();
            changed[0] ^= 1;
            await File.WriteAllBytesAsync(selected, changed);
            await using var engine = new Engine(false, allowLocalTestProxy: false, offlineFixture: true,
                loopbackFixtureConnect: (_, _) => throw new InvalidOperationException("The upload review must not open an HTTP connection."));
            try
            {
                await engine.UploadReviewedLimeWire(input with { ExpectedRevision = review.Revision }, default);
                throw new InvalidOperationException("A changed file was accepted by the reviewed LimeWire upload.");
            }
            catch (LimeWireUploadChangedException) { }
        }
        finally
        {
            Storage.Save(current);
            await File.WriteAllBytesAsync(selected, payload);
        }
        using var fixture = new LimeWireUploadFixture(payload);
        using var http = new HttpClient(fixture);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var client = new LimeWireClient(http, "fixture-agent");
        await client.Initialize(deadline.Token);
        var updates = new List<(string Phase, long Sent, long Total)>();
        string uploaded = await client.Upload(selected, deadline.Token, (phase, sent, total) => updates.Add((phase, sent, total)));
        if (uploaded != "fixture-file" || !fixture.PutReceived || !fixture.CommitReceived ||
            !updates.Any(update => update.Phase == "sending-bytes" && update.Sent > 0 && update.Sent < update.Total) ||
            updates[^2] != ("confirming-upload", payload.LongLength, payload.LongLength) ||
            updates[^1] != ("confirmed-upload", payload.LongLength, payload.LongLength))
            throw new InvalidOperationException("The signed cloud upload must report streamed bytes and a distinct service confirmation.");

        using var lost = new LimeWireUploadFixture(payload) { LoseConfirmation = true };
        using var lostHttp = new HttpClient(lost);
        var interrupted = new LimeWireClient(lostHttp, "fixture-agent");
        await interrupted.Initialize(deadline.Token);
        LimeWireUploadCheckpoint? saved = null;
        try
        {
            _ = await interrupted.Upload(selected, deadline.Token, saveCheckpoint: checkpoint => saved = checkpoint);
            throw new InvalidOperationException("A lost signed upload confirmation was treated as acknowledged.");
        }
        catch (LimeWireCommitUnknownException) { }
        if (saved is not { Mode: "signed", CommitStartedAt: not null, FinalFileId: null, Parts: [{ Number: 1 }] } ||
            !lost.PutReceived || !lost.CommitReceived)
            throw new InvalidOperationException("Single signed uploads must keep the proof before committing.");
        try
        {
            _ = await interrupted.Upload(selected, deadline.Token, checkpoint: saved);
            throw new InvalidOperationException("Retry sent an already unconfirmed single upload again.");
        }
        catch (LimeWireCommitUnknownException) { }
        await CheckLimeWireRecoveryReplay(selected, saved, deadline.Token);

        using var declined = new LimeWireUploadFixture(payload) { RejectFirstConfirmation = true };
        using var declinedHttp = new HttpClient(declined);
        var retryable = new LimeWireClient(declinedHttp, "fixture-agent");
        await retryable.Initialize(deadline.Token);
        LimeWireUploadCheckpoint? retry = null;
        try
        {
            _ = await retryable.Upload(selected, deadline.Token, saveCheckpoint: checkpoint => retry = checkpoint);
            throw new InvalidOperationException("An explicitly rejected signed commit was accepted.");
        }
        catch (LimeWireToolRejectedException) { }
        if (retry is not { CommitStartedAt: null, FinalFileId: null, Parts: [{ Number: 1 }] } || declined.Confirmations != 1)
            throw new InvalidOperationException("An explicit commit rejection must keep the upload proof for retry.");
        if (await retryable.Upload(selected, deadline.Token, checkpoint: retry, resumeOnly: true) != "fixture-file" || declined.Confirmations != 2)
            throw new InvalidOperationException("Retry must send only the rejected commit and return the confirmed cloud ID.");
        var share = await retryable.Share("fixture-file", deadline.Token);
        var observedAt = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        if (!declined.ShareRequested || LimeWireClient.ReadExpiry(share, observedAt) != observedAt.AddHours(24) ||
            LimeWireClient.ReadExpiry(JsonSerializer.SerializeToElement(new { expires_at = 1_800_000_500L }), observedAt) != observedAt.AddSeconds(500))
            throw new InvalidOperationException("A LimeWire share must confirm its requested ID and resolve either a relative or absolute expiry.");
        Console.WriteLine("LimeWire signed commit rejection can be retried without another PUT, and share expiry is verified.");
    }

    private static async Task CheckLimeWireRecoveryReplay(string source, LimeWireUploadCheckpoint pending, CancellationToken token)
    {
        string journal = Path.Combine(Storage.Root, "limewire-uploads.bin");
        if (new[] { journal, journal + ".tmp", journal + ".lock" }.Any(Path.Exists))
            throw new IOException("The offline LimeWire recovery fixture requires an unused journal.");
        var original = Storage.Read();
        var state = Storage.Read();
        const string route = "limewire-recovery-fixture";
        const string cloudId = "fixture-file";
        const string key = "not-an-account-test-key";
        var account = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key)));
        state.LimeWire = new(route, key);
        Storage.Save(state);
        try
        {
            var entry = new LimeWirePendingUpload(account, source, pending, DateTimeOffset.UtcNow, "recovery-fixture-job");
            Storage.WriteProtected<LimeWirePendingUpload[]>(journal, [entry]);
            var preview = Engine.PreviewSavedLimeWireRecovery(source, cloudId);
            var summary = Engine.SavedLimeWirePendingUploads();
            if (preview is not { RouteId: route, CloudFileId: cloudId, Revision.Length: 64 } || preview.Sha256 != pending.Sha256 ||
                summary is not [{ State: "confirmation-unknown", ResumeRevision: null }])
                throw new InvalidOperationException("Lost commit confirmation must reopen with its proof and no resume action.");

            Storage.WriteProtected<LimeWirePendingUpload[]>(journal, [entry with { Checkpoint = pending with { UploadId = "different-session" } }]);
            await using (var engine = new Engine(false, allowLocalTestProxy: false, offlineFixture: true,
                loopbackFixtureConnect: (_, _) => throw new InvalidOperationException("The recovery fixture must not connect.")))
            {
                try
                {
                    await engine.RecoverLimeWireUpload(source, cloudId, token, preview.Revision);
                    throw new InvalidOperationException("A changed upload journal accepted an earlier recovery preview.");
                }
                catch (LimeWireRecoveryChangedException) { }
            }
            var verified = new LimeWireFile(cloudId, Path.GetFileName(source), source, entry.JobId, null, null, AccountStamp: account)
            { Recovery = new(preview.Size, preview.Sha256, DateTimeOffset.UtcNow, route) { Revision = preview.Revision } };
            state.LimeWireFiles.Add(verified);
            Storage.Save(state);
            File.Delete(journal);
            if (Engine.SavedLimeWireRecoveryReplay(source, cloudId, preview.Revision) is not
                { Id: cloudId, ReplayedReceipt: true, AccountStamp: null, Recovery.Sha256: { } digest } || digest != pending.Sha256 ||
                Engine.SavedLimeWireRecoveryReplay(source, "different-file", preview.Revision) is not null)
                throw new InvalidOperationException("The saved recovery proof must replay only for the reviewed file, without the account stamp.");
            state.LimeWire = state.LimeWire with { RouteId = "another-route" };
            Storage.Save(state);
            if (Engine.SavedLimeWireRecoveryReplay(source, cloudId, preview.Revision) is not null)
                throw new InvalidOperationException("A recovery proof for a different route was replayed.");
            Console.WriteLine("LimeWire recovered receipt survives a saved-state reread and rejects changed journal, cloud ID and route.");
        }
        finally
        {
            Storage.Save(original);
            File.Delete(journal);
            File.Delete(journal + ".tmp");
            File.Delete(journal + ".lock");
        }
    }

    private static async Task CheckLimeWireParts(string directory)
    {
        var path = Path.Combine(directory, "multipart.bin");
        var payload = "abcdefghi"u8.ToArray();
        await File.WriteAllBytesAsync(path, payload);
        using var fixture = new LimeWirePartFixture(payload);
        using var http = new HttpClient(fixture);
        using var cancelled = new CancellationTokenSource();
        var client = new LimeWireClient(http, "fixture-agent");
        await client.Initialize(default);
        LimeWireUploadCheckpoint? checkpoint = null;
        try
        {
            await client.Upload(path, cancelled.Token, saveCheckpoint: item =>
            {
                checkpoint = item;
                if (item.Parts.Length == 1) cancelled.Cancel();
            });
            throw new InvalidOperationException("An interrupted multipart upload must stop after its acknowledged part.");
        }
        catch (OperationCanceledException) when (cancelled.IsCancellationRequested) { }
        if (checkpoint?.Parts is not [{ Number: 1 }] || !fixture.Uploaded.SequenceEqual([1]))
            throw new InvalidOperationException("The interrupted upload lost the first part receipt.");
        var resumed = new LimeWireClient(http, "fixture-agent");
        await resumed.Initialize(default);
        await File.WriteAllBytesAsync(path, "xbcdefghi"u8.ToArray());
        try
        {
            await resumed.Upload(path, default, checkpoint: checkpoint, resumeOnly: true);
            throw new InvalidOperationException("A changed file was accepted for a reviewed resume.");
        }
        catch (LimeWireResumeChangedException) { }
        if (fixture.Starts != 1 || !fixture.Uploaded.SequenceEqual([1]))
            throw new InvalidOperationException("A rejected resume must leave the original upload untouched.");
        await File.WriteAllBytesAsync(path, payload);
        var result = await resumed.Upload(path, default, checkpoint: checkpoint, saveCheckpoint: item => checkpoint = item, resumeOnly: true);
        if (result != "fixture-file" || checkpoint?.FinalFileId != result || !fixture.Uploaded.SequenceEqual([1, 2, 3]) ||
            fixture.Starts != 1 || fixture.Commits != 1)
            throw new InvalidOperationException("The resumed upload must send only missing parts and commit each receipt once.");

        using var lost = new LimeWirePartFixture(payload) { LoseConfirmation = true, RejectFirstPart = true };
        using var lostHttp = new HttpClient(lost);
        var interrupted = new LimeWireClient(lostHttp, "fixture-agent");
        await interrupted.Initialize(default);
        LimeWireUploadCheckpoint? unclear = null;
        try
        {
            await interrupted.Upload(path, default, saveCheckpoint: item => unclear = item);
            throw new InvalidOperationException("A missing confirmation was treated as a successful commit.");
        }
        catch (LimeWireCommitUnknownException) { }
        if (unclear is not { CommitStartedAt: not null, FinalFileId: null, Parts.Length: 3 } || lost.Commits != 1 ||
            !lost.PartRequests.SequenceEqual([1, 1, 2, 3]) || !lost.Uploaded.SequenceEqual([1, 2, 3]))
            throw new InvalidOperationException("Only the rejected signed part may be retried, and a pending commit must be saved.");
        try
        {
            await interrupted.Upload(path, default, checkpoint: unclear);
            throw new InvalidOperationException("A commit with no response was sent again.");
        }
        catch (LimeWireCommitUnknownException) { }
        if (lost.Commits != 1 || lost.Starts != 1) throw new InvalidOperationException("Commit recovery must not initiate a new upload.");
        await interrupted.VerifyCloudBytes("fixture-file", unclear.Length, unclear.Sha256, default);
        try
        {
            await interrupted.VerifyCloudBytes("incorrect-file", unclear.Length, unclear.Sha256, default);
            throw new InvalidOperationException("An unrelated cloud file was accepted on byte length alone.");
        }
        catch (IOException) { }
    }

    private sealed class LimeWirePartFixture(byte[] payload) : HttpMessageHandler
    {
        internal List<int> Uploaded { get; } = [];
        internal List<int> PartRequests { get; } = [];
        internal bool LoseConfirmation { get; init; }
        internal bool RejectFirstPart { get; init; }
        private bool rejected;
        internal int Starts { get; private set; }
        internal int Commits { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.Method == HttpMethod.Get)
            {
                if (request.RequestUri!.Host != "storage.invalid" || request.Headers.Authorization is not null)
                    throw new InvalidOperationException("The storage request must not carry provider credentials.");
                byte[] contents = request.RequestUri.Segments[^1] == "fixture-file" ? payload : payload.Reverse().ToArray();
                return new(HttpStatusCode.OK) { Content = new ByteArrayContent(contents) };
            }
            if (request.Method == HttpMethod.Put)
            {
                int number = int.Parse(request.RequestUri!.Segments[^1], System.Globalization.CultureInfo.InvariantCulture);
                byte[] sent = await request.Content!.ReadAsByteArrayAsync(token);
                if (request.RequestUri.Host != "storage.invalid" || request.Headers.Authorization is not null ||
                    !sent.SequenceEqual(payload.Skip((number - 1) * 3).Take(3)))
                    throw new InvalidOperationException("Unexpected signed part request.");
                if (number == 1 && RejectFirstPart && !rejected)
                {
                    rejected = true;
                    return new(HttpStatusCode.Forbidden) { Headers = { RetryAfter = new(TimeSpan.Zero) } };
                }
                Uploaded.Add(number);
                return new(HttpStatusCode.OK) { Headers = { ETag = new($"\"part-{number}\"") } };
            }
            using var input = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            var call = input.RootElement;
            var method = call.GetProperty("method").GetString();
            if (method == "notifications/initialized") return new(HttpStatusCode.Accepted);
            string result = method switch
            {
                "initialize" => """{"protocolVersion":"2025-06-18"}""",
                "tools/list" => """
                    {"tools":[
                      {"name":"files_download","inputSchema":{"properties":{"file_id":{"type":"string"}},"required":["file_id"]}},
                      {"name":"files_upload_url","inputSchema":{"properties":{"filename":{"type":"string"}},"required":["filename"]}},
                      {"name":"files_upload_part_urls","inputSchema":{"properties":{"upload_id":{"type":"string"},"part_numbers":{"type":"array"}},"required":["upload_id","part_numbers"]}},
                      {"name":"files_upload_commit","inputSchema":{"properties":{"upload_id":{"type":"string"},"parts":{"type":"array","items":{"properties":{"part_number":{"type":"integer"},"etag":{"type":"string"}}}}},"required":["upload_id","parts"]}}
                    ]}
                    """,
                "tools/call" => Tool(call.GetProperty("params")),
                _ => throw new InvalidOperationException("Unexpected multipart fixture call.")
            };
            return new(HttpStatusCode.OK) { Content = new StringContent($"{{\"jsonrpc\":\"2.0\",\"id\":{call.GetProperty("id").GetInt32()},\"result\":{result}}}") };
        }

        private string Tool(JsonElement call)
        {
            var args = call.GetProperty("arguments");
            string? name = call.GetProperty("name").GetString();
            if (name == "files_upload_url")
            {
                Starts++;
                return """{"structuredContent":{"upload_id":"upload","mode":"multipart","part_size":3}}""";
            }
            if (name == "files_download")
            {
                string? id = args.GetProperty("file_id").GetString();
                return JsonSerializer.Serialize(new { structuredContent = new { url = $"https://storage.invalid/{id}" } });
            }
            if (args.GetProperty("upload_id").GetString() != "upload") throw new InvalidOperationException("Wrong multipart session.");
            if (name == "files_upload_part_urls")
            {
                int number = args.GetProperty("part_numbers").EnumerateArray().Single().GetInt32();
                PartRequests.Add(number);
                return JsonSerializer.Serialize(new { structuredContent = new
                    { parts = new[] { new { part_number = number, url = $"https://storage.invalid/{number}" } } } });
            }
            if (name != "files_upload_commit" ||
                !args.GetProperty("parts").EnumerateArray().Select(part => part.GetProperty("part_number").GetInt32()).SequenceEqual([1, 2, 3]) ||
                !args.GetProperty("parts").EnumerateArray().Select(part => part.GetProperty("etag").GetString())
                    .SequenceEqual(["\"part-1\"", "\"part-2\"", "\"part-3\""]))
                throw new InvalidOperationException("Missing signed-part confirmations at commit.");
            Commits++;
            if (LoseConfirmation) return """{"structuredContent":{}}""";
            return """{"structuredContent":{"file_id":"fixture-file"}}""";
        }
    }

    private sealed class LimeWireUploadFixture(byte[] payload) : HttpMessageHandler
    {
        internal bool PutReceived { get; private set; }
        internal bool CommitReceived { get; private set; }
        internal bool LoseConfirmation { get; init; }
        internal bool RejectFirstConfirmation { get; init; }
        internal int Confirmations { get; private set; }
        internal bool ShareRequested { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.Method == HttpMethod.Put)
            {
                if (PutReceived || request.RequestUri?.IdnHost != "storage.invalid" || request.Headers.Authorization is not null ||
                    request.Content?.Headers.ContentLength != payload.LongLength)
                    throw new InvalidOperationException("The signed file destination must receive a single credential-free PUT.");
                byte[] sent = await request.Content.ReadAsByteArrayAsync(token);
                PutReceived = sent.AsSpan().SequenceEqual(payload);
                return new(HttpStatusCode.OK) { Headers = { ETag = new("\"fixture-etag\"") } };
            }
            using var input = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            var call = input.RootElement;
            string method = call.GetProperty("method").GetString()!;
            if (method == "notifications/initialized") return new(HttpStatusCode.Accepted);
            string result = method switch
            {
                "initialize" => """{"protocolVersion":"2025-06-18"}""",
                "tools/list" => """
                    {"tools":[
                      {"name":"files_upload_url","inputSchema":{"properties":{"filename":{"type":"string"}},"required":["filename"]}},
                      {"name":"files_upload_commit","inputSchema":{"properties":{"upload_id":{"type":"string"},"etag":{"type":"string"}},"required":["upload_id","etag"]}},
                      {"name":"files_share","inputSchema":{"properties":{"file_id":{"type":"string"},"expires_in":{"type":"integer"}},"required":["file_id","expires_in"]}}
                    ]}
                    """,
                "tools/call" when call.GetProperty("params").GetProperty("name").GetString() == "files_upload_url" =>
                    """{"structuredContent":{"upload_id":"fixture-upload","upload_url":"https://storage.invalid/signed"}}""",
                "tools/call" when call.GetProperty("params").GetProperty("name").GetString() == "files_share" =>
                    Share(call.GetProperty("params").GetProperty("arguments")),
                "tools/call" => Confirm(call.GetProperty("params").GetProperty("arguments")),
                _ => throw new InvalidOperationException("Unexpected LimeWire fixture method.")
            };
            int id = call.GetProperty("id").GetInt32();
            return new(HttpStatusCode.OK) { Content = new StringContent($"{{\"jsonrpc\":\"2.0\",\"id\":{id},\"result\":{result}}}") };
        }

        private string Confirm(JsonElement args)
        {
            Confirmations++;
            CommitReceived = PutReceived && args.GetProperty("upload_id").GetString() == "fixture-upload" &&
                args.GetProperty("etag").GetString() == "\"fixture-etag\"";
            if (LoseConfirmation) throw new HttpRequestException("Fixture did not deliver the committed file ID.");
            if (RejectFirstConfirmation && Confirmations == 1) return """{"isError":true}""";
            return """{"structuredContent":{"file_id":"fixture-file"}}""";
        }

        private string Share(JsonElement args)
        {
            ShareRequested = CommitReceived && args.GetProperty("file_id").GetString() == "fixture-file" &&
                args.GetProperty("expires_in").GetInt32() == 86400;
            if (!ShareRequested) throw new InvalidOperationException("Sharing must use the confirmed file ID and requested duration.");
            return """{"structuredContent":{"share_url":"https://files.fixture.invalid/fixture","expires_in":86400}}""";
        }
    }

    private static async Task CheckNzbIndexer()
    {
        var endpoint = new Uri("https://indexer.fixture/api");
        var service = new Service("Fixture", "newznab", endpoint.AbsoluteUri, "fixture-key", "");
        (HttpStatusCode Status, string Body, string? Error)[] outcomes =
        [
            (HttpStatusCode.OK, "<rss version='2.0'><channel /></rss>", null),
            (HttpStatusCode.OK, "<error code='100' description='fixture-key' />", "rejected the API key"),
            (HttpStatusCode.OK, "<error code='500' />", "account limit"),
            (HttpStatusCode.Forbidden, "", "HTTP 403"),
            (HttpStatusCode.TooManyRequests, "", "HTTP 429"),
            (HttpStatusCode.OK, "<html><head /></html>", "No Newznab search feed"),
            (HttpStatusCode.OK, "<html", "did not provide a valid Newznab-XML")
        ];
        foreach (var (status, body, expected) in outcomes)
        {
            using var handler = new NewznabCheckFixture(status, body);
            using var client = new HttpClient(handler);
            try
            {
                await Services.CheckNewznab(service, client, endpoint, default);
                if (expected is not null) throw new InvalidOperationException("A failing Newznab response was accepted.");
            }
            catch (IOException error) when (expected is not null && error.Message.Contains(expected, StringComparison.Ordinal) &&
                !error.Message.Contains(service.Secret, StringComparison.Ordinal)) { }
            if (handler.Calls != 1) throw new InvalidOperationException("An indexer check must issue one search request.");
        }
        Console.WriteLine("NZB indexer probe accepts empty search results and detects access, quota and format failures.");
    }

    private sealed class NewznabCheckFixture(HttpStatusCode status, string body) : HttpMessageHandler
    {
        internal int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            if (request.Method != HttpMethod.Get ||
                request.RequestUri?.AbsoluteUri != "https://indexer.fixture/api?t=search&q=MultiTunnelDL-Test&limit=1&apikey=fixture-key" ||
                !request.Options.TryGetValue(Transport.NoRedirect, out var noRedirect) || !noRedirect)
                throw new InvalidOperationException("The probe must test the saved API key on its original endpoint without redirects.");
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
        }
    }

    private static async Task CheckMissingToolSettings(string directory)
    {
        var state = Storage.Read();
        string missing = Path.Combine(directory, "disconnected-tools");
        state.Settings.HlsFfmpegPath = Path.Combine(missing, "ffmpeg.exe");
        state.Settings.CorePath = Path.Combine(missing, "sing-box.exe");
        state.Settings.XrayPath = Path.Combine(missing, "xray.exe");
        state.Settings.ProtocolToolsPath = missing;
        Storage.Save(state);
        await using var engine = new Engine(false, allowLocalTestProxy: false, offlineFixture: true);
        engine.Configure(engine.GetSettings() with { FtpResume = true });
        if (!Storage.Read().Settings.FtpResume)
            throw new Exception("A stale tool path blocked an unrelated settings change.");
        try
        {
            engine.Configure(engine.GetSettings() with { HlsFfmpegPath = Path.Combine(directory, "new", "ffmpeg.exe") });
            throw new InvalidOperationException("An invalid new FFmpeg path was accepted.");
        }
        catch (FormatException) { }
    }

    private static void CheckProfileRename(Engine engine)
    {
        var imported = engine.Import([("socks5://127.0.0.1:9193#🇩🇪%20Fixture", "fixture")], enabled: false);
        if (imported.Added != 1) throw new Exception("The offline profile used for the rename fixture was not imported.");
        var before = Storage.Read().Profiles.Single(profile => profile.Name.Contains("Fixture", StringComparison.Ordinal));
        var renamed = engine.RenameProfile(before.Id, "Test profile");
        var after = Storage.Read().Profiles.Single(profile => profile.Id == before.Id);
        if (after.Name != "Test profile" || renamed.Name != after.Name ||
            after.Data != before.Data || after.Enabled != before.Enabled || after.Country != "de")
            throw new Exception("A rename changed the route, its status or the inferred country.");
    }

    internal static async Task CheckFtpResume(string directory)
    {
        const string modified = "20251210123456.7";
        const string greeting = "220 ready\r\n331 user\r\n230 login\r\n200 type\r\n213 6\r\n";
        const string passive = "229 entering (|||42100|)\r\n";
        const string transferred = "150 opening\r\n226 done\r\n";
        string? stamp = null;
        string staging = Path.Combine(directory, "ftp-resume.part");
        string first = greeting + "213 " + modified + "\r\n" + passive + transferred;
        try
        {
            await Download(first, "abc");
            throw new InvalidOperationException("The simulated FTP download should be incomplete.");
        }
        catch (IOException error) when (error.Message.Contains("incomplete", StringComparison.Ordinal)) { }
        if (!Ftp.CanResume(stamp, new FileInfo(staging).Length))
            throw new Exception("An interrupted FTP transfer did not leave validated metadata for retry.");
        string resume = greeting + "213 " + modified + "\r\n" + passive + "350 restart\r\n" + transferred + "213 " + modified + "\r\n";
        string trace = await Download(resume, "def");
        if (!trace.Contains("REST 3\r\nRETR /sample.bin\r\n", StringComparison.Ordinal) ||
            !File.ReadAllBytes(staging).AsSpan().SequenceEqual("abcdef"u8))
            throw new Exception("FTP did not resume the confirmed remote file at exactly the saved offset.");
        await File.WriteAllTextAsync(staging, "abc");
        trace = await Download(greeting + "213 20251210123459\r\n" + passive + transferred, "UVWXYZ");
        if (trace.Contains("REST", StringComparison.Ordinal) || !File.ReadAllBytes(staging).AsSpan().SequenceEqual("UVWXYZ"u8))
            throw new Exception("FTP resumed a changed file instead of restarting it.");
        await File.WriteAllTextAsync(staging, "UVW");
        trace = await Download(greeting + "213 20251210123459\r\n" + passive + "502 no REST\r\n" + transferred, "UVWXYZ");
        if (!trace.Contains("REST 3\r\nRETR /sample.bin\r\n", StringComparison.Ordinal) ||
            !File.ReadAllBytes(staging).AsSpan().SequenceEqual("UVWXYZ"u8))
            throw new Exception("An FTP server rejecting REST should receive a normal RETR without combining data.");
        await File.WriteAllTextAsync(staging, "UVW");
        string changed = greeting + "213 20251210123459\r\n" + passive + "350 restart\r\n" + transferred + "213 20251210123509\r\n";
        try
        {
            await Download(changed, "XYZ");
            throw new InvalidOperationException("FTP finished an interrupted file after its timestamp changed during transfer.");
        }
        catch (IOException error) when (error.Message.Contains("changed during the resumption", StringComparison.Ordinal) && stamp is null) { }

        async Task<string> Download(string replies, string content)
        {
            using var commands = new MemoryStream();
            var client = new DuplexFixture(new MemoryStream(System.Text.Encoding.ASCII.GetBytes(replies)), commands);
            var path = await Ftp.Save((host, port, _) =>
            {
                if (host != "archive.example") throw new InvalidOperationException("FTP connected to an unexpected host.");
                return Task.FromResult<Stream>(port switch
                {
                    21 => client,
                    42100 => new MemoryStream(System.Text.Encoding.ASCII.GetBytes(content)),
                    _ => throw new InvalidOperationException("FTP connected to an unexpected port.")
                });
            }, "ftp://archive.example/sample.bin", staging, (_, _) => { }, default,
                previousStamp: stamp, saveStamp: updated => stamp = updated);
            if (path != "sample.bin") throw new InvalidOperationException("The FTP filename changed.");
            return System.Text.Encoding.ASCII.GetString(commands.ToArray());
        }
    }

    private static async Task CheckInterruptedHls(string directory)
    {
        using var fixture = new InterruptedSegment();
        using var http = new HttpClient(fixture);
        string target = Path.Combine(directory, "interrupted-hls.part");
        HlsTransferAttempt? attempt = null;
        var active = new List<HlsTransferProgress>();
        await Hls.Save(http, "https://example.invalid/retry.m3u8", target, (_, _) => { }, default,
            segmentRetries: 1, observed: value => attempt = value, inProgress: active.Add);
        if (active.FirstOrDefault() is not { Phase: "manifest" } ||
            !active.Any(value => value is { Phase: "segments", Tracks: [{ CompletedSegments: 1, RolledBackBytes: 3 }] }) ||
            active.LastOrDefault() is not { Tracks: [{ CompletedSegments: 3, AcceptedBytes: 18 }] })
            throw new Exception("The active HLS snapshots must show committed segments and rollback before the final receipt.");
        if (fixture.Attempts != 2 || !File.ReadAllBytes(target).AsSpan().SequenceEqual("beforecorrectafter"u8) ||
            attempt is not { Outcome: "completed", Tracks: [{ CompletedSegments: 3, AcceptedBytes: 18, RolledBackBytes: 3, Retries: 1 }] })
            throw new Exception("A retried HLS segment left bytes from its failed attempt in the output.");
    }

    private sealed class InterruptedSegment : HttpMessageHandler
    {
        internal int Attempts { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            var bytes = path switch
            {
                "/retry.m3u8" => "#EXTM3U\nfirst.ts\nretry.ts\nthird.ts\n#EXT-X-ENDLIST\n"u8.ToArray(),
                "/first.ts" => "before"u8.ToArray(),
                "/retry.ts" => ++Attempts == 1 ? "bad"u8.ToArray() : "correct"u8.ToArray(),
                "/third.ts" => "after"u8.ToArray(),
                _ => throw new InvalidOperationException("Unexpected HLS fixture address.")
            };
            var content = new ByteArrayContent(bytes);
            if (path == "/retry.ts") content.Headers.ContentLength = 7;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }

    private static void CheckWeeklyTransferPause(Engine engine)
    {
        const BindingFlags privateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
        var transferType = typeof(Engine).GetNestedType("Transfer", BindingFlags.NonPublic)!;
        var running = (System.Collections.IDictionary)typeof(Engine).GetField("running", privateInstance)!.GetValue(engine)!;
        var transition = typeof(Engine).GetMethod("SuspendOutsideWeeklyWindow", privateInstance)!;
        using var automatic = new CancellationTokenSource();
        using var manual = new CancellationTokenSource();
        using var firstPacer = new DownloadPacer();
        using var secondPacer = new DownloadPacer();
        var first = Transfer(automatic, firstPacer, manual: false);
        var second = Transfer(manual, secondPacer, manual: true);
        running.Add("automatic", first);
        running.Add("manual", second);
        try
        {
            transition.Invoke(engine, [new DateTimeOffset(new DateTime(2026, 12, 8, 1, 59, 0, DateTimeKind.Local))]);
            if (automatic.IsCancellationRequested || manual.IsCancellationRequested)
                throw new Exception("An open window incorrectly paused an active download.");
            transition.Invoke(engine, [new DateTimeOffset(new DateTime(2026, 12, 8, 2, 0, 0, DateTimeKind.Local))]);
            if (!automatic.IsCancellationRequested || manual.IsCancellationRequested ||
                !(bool)transferType.GetProperty("StoppedBySchedule")!.GetValue(first)!)
                throw new Exception("Closing a weekly window must suspend only automatically started downloads.");
        }
        finally { running.Clear(); }

        object Transfer(CancellationTokenSource token, DownloadPacer pacer, bool manual)
        {
            var entry = Activator.CreateInstance(transferType, "fixture", "profile", token)!;
            transferType.GetProperty("Pacer")!.SetValue(entry, pacer);
            transferType.GetProperty("ManuallyStarted")!.SetValue(entry, manual);
            return entry;
        }
    }

    private static async Task CheckLiveDeadline(string directory)
    {
        using var fixture = new DelayedLiveFixture();
        using var http = new HttpClient(fixture);
        var path = Path.Combine(directory, "delayed-live.ts.tmp");
        using var emergencyStop = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        var name = await Hls.Save(http, "https://example.invalid/delayed.m3u8", path, (_, _) => { },
            emergencyStop.Token, liveDuration: TimeSpan.FromSeconds(2));
        if (name != "delayed.ts" || !fixture.ReloadCancelled || !File.ReadAllBytes(path).AsSpan().SequenceEqual("x"u8))
            throw new Exception("Live HLS failed to start from an empty playlist or a stalled reload exceeded the recording deadline.");
        using var stalled = new StalledLiveSegment();
        using var second = new HttpClient(stalled);
        var segmentPath = Path.Combine(directory, "hls-stalled-body.part");
        await Hls.Save(second, "https://example.invalid/stalled.m3u8", segmentPath, (_, _) => { },
            emergencyStop.Token, liveDuration: TimeSpan.FromSeconds(1));
        if (!stalled.BodyCancelled || !File.ReadAllBytes(segmentPath).AsSpan().SequenceEqual("complete"u8))
            throw new Exception("A partial live segment survived the recording deadline.");
    }

    private sealed class StalledLiveSegment : HttpMessageHandler
    {
        internal bool BodyCancelled { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            HttpContent content = request.RequestUri!.AbsolutePath switch
            {
                "/stalled.m3u8" => new StringContent("#EXTM3U\n#EXT-X-TARGETDURATION:1\n#EXTINF:1,\ncomplete.ts\n#EXTINF:1,\nstalled.ts\n"),
                "/complete.ts" => new ByteArrayContent("complete"u8.ToArray()),
                "/stalled.ts" => new StreamContent(new StalledBody(this)),
                _ => throw new InvalidOperationException("Unexpected request in the stalled body fixture.")
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }

        private sealed class StalledBody(StalledLiveSegment fixture) : MemoryStream("partial"u8.ToArray(), writable: false)
        {
            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
            {
                if (Position < Length) return await base.ReadAsync(buffer, token);
                try { await Task.Delay(Timeout.InfiniteTimeSpan, token); return 0; }
                catch (OperationCanceledException) { fixture.BodyCancelled = true; throw; }
            }
        }
    }

    private sealed class DelayedLiveFixture : HttpMessageHandler
    {
        private int playlists;
        internal bool ReloadCancelled { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            const string header = "#EXTM3U\n#EXT-X-TARGETDURATION:1\n";
            string body = "x";
            if (request.RequestUri?.AbsolutePath == "/delayed.m3u8")
            {
                body = ++playlists == 1 ? header : header + "media.ts\n";
                if (playlists > 2)
                {
                    try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
                    catch (OperationCanceledException) { ReloadCancelled = true; throw; }
                }
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body), RequestMessage = request };
        }
    }

    internal static async Task CheckHttpSeeds()
    {
        var seed = new Uri("https://seed.example/script?token=abc");
        byte[] data = [7, 11, 13];
        byte[] digest = SHA1.HashData(data);
        byte[] metadata = [.. System.Text.Encoding.ASCII.GetBytes(
            $"d9:httpseedsl{seed.AbsoluteUri.Length}:{seed.AbsoluteUri}e4:infod6:lengthi3e4:name8:seed.bin12:piece lengthi16384e6:pieces20:"),
            .. digest, .. "7:privatei1eee"u8];
        if ((Torrent.Discovery(metadata) & TorrentDiscoveryRoute.WebSeed) == 0)
            throw new Exception("BEP 17-only metadata did not advertise a web seed.");
        byte[] hash = Enumerable.Range(0, 5).SelectMany(_ => new byte[] { 0, 38, 43, 255 }).ToArray();
        var output = new byte[3];
        using var http = new HttpClient(new PieceSeedFixture(data));
        await Torrent.ReadHttpSeedPiece(http, seed, hash, 7, output, null, default);
        if (!output.SequenceEqual(data)) throw new Exception("BEP 17 did not return the requested piece.");
        using var excessive = new HttpClient(new PieceSeedFixture([.. data, 42]));
        try
        {
            await Torrent.ReadHttpSeedPiece(excessive, seed, hash, 7, output, null, default);
            throw new Exception("The HTTP seed accepted an oversized body.");
        }
        catch (IOException) { }
    }

    private sealed class PieceSeedFixture(byte[] payload) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            string query = "?token=abc&info_hash=" + string.Concat(Enumerable.Repeat("%00%26%2B%FF", 5)) + "&piece=7";
            if (request.RequestUri?.Query != query || request.Headers.Range is not null ||
                !request.Options.TryGetValue(Transport.NoRedirect, out bool value) || !value)
                throw new Exception("BEP 17 query escaping or redirect policy is wrong.");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request, Content = new ByteArrayContent(payload) });
        }
    }

    internal static async Task CheckDownloadHeaders()
    {
        var rules = DownloadHttpHeaders.Parse("""
            https://file.example Accept-Language: de-DE
            https://file.example Referer: https://source.example/title
            https://destination.example:8443 Accept-Language: en-GB
            """);
        using var http = new HttpClient(new Transport.ProtectedRedirects(new RedirectFixture(), tor: false));
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://file.example:443/start");
        rules.Apply(request);
        new HttpDownloadSession("https://file.example", "sid=fixture").Apply(request);
        using var response = await http.SendAsync(request);
        if (response.StatusCode != HttpStatusCode.OK) throw new Exception("The offline redirect chain failed.");
        using var differentScheme = new HttpRequestMessage(HttpMethod.Get, "http://file.example/start");
        rules.Apply(differentScheme);
        if (differentScheme.Headers.AcceptLanguage.Count != 0) throw new Exception("Download headers crossed schemes.");
        foreach (var invalid in new[]
        {
            "https://file.example Authorization: Bearer test",
            "https://file.example/path Referer: https://source.example/title",
            "https://file.example Referer: https://source.example/title?secret=test",
            "https://file.example Accept-Language: de-DE\nhttps://file.example:443 accept-language: en-GB"
        })
        {
            try { DownloadHttpHeaders.Parse(invalid); }
            catch (FormatException) { continue; }
            throw new Exception("An invalid origin or header was accepted.");
        }
        foreach (string cookie in new[] { "sid=one\r\nX-Extra: val", "sid=one; sid=two", "name with space=bad" })
        {
            try { HttpDownloadSession.ValidateCookie(cookie); }
            catch (FormatException) { continue; }
            throw new Exception("A malformed cookie was accepted.");
        }
    }

    private sealed class RedirectFixture : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var address = request.RequestUri!;
            string? language = request.Headers.AcceptLanguage.SingleOrDefault()?.Value;
            var referer = request.Headers.Referrer?.AbsoluteUri;
            var cookie = request.Headers.TryGetValues("Cookie", out var entries) ? entries.Single() : null;
            Uri? next;
            switch (address.AbsolutePath)
            {
                case "/start" when language == "de-DE" && referer == "https://source.example/title" && cookie == "sid=fixture":
                    next = new("/same", UriKind.Relative);
                    break;
                case "/same" when language == "de-DE" && referer == "https://source.example/title" && cookie == "sid=fixture":
                    next = new("https://destination.example/no-rule");
                    break;
                case "/no-rule" when language is null && referer is null && cookie is null:
                    next = new("https://destination.example:8443/explicit-rule");
                    break;
                case "/explicit-rule" when language == "en-GB" && referer is null && cookie is null:
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request });
                default:
                    throw new Exception("Download headers were lost or sent to the wrong origin.");
            }
            var response = new HttpResponseMessage(HttpStatusCode.Found) { RequestMessage = request };
            response.Headers.Location = next;
            return Task.FromResult(response);
        }
    }

    private static async Task CheckPeerExchange(IPEndPoint from, IPEndPoint advertised)
    {
        var candidates = new Torrent.PeerExchangeCandidates(1);
        var sourceA = new object();
        var sourceB = new object();
        var add = Torrent.EncodePeerExchange(2, [advertised], []);
        var drop = Torrent.EncodePeerExchange(2, [], [advertised]);
        candidates.Receive(add, sourceA);
        candidates.Receive(add, sourceB);
        candidates.Receive(drop, sourceA);
        if (!candidates.Collect().SequenceEqual([advertised]))
            throw new Exception("One PEX peer cancelled another peer's advertisement.");
        candidates = new(1);
        candidates.Receive(add, sourceA);
        candidates.Receive(drop, sourceA);
        candidates.Receive(Torrent.EncodePeerExchange(2, [from], []), sourceB);
        if (!candidates.Collect().SequenceEqual([from]))
            throw new Exception("A withdrawn PEX candidate did not release its slot.");

        byte[] id = Enumerable.Repeat((byte)2, 20).ToArray();
        byte[] remote = Enumerable.Repeat((byte)3, 20).ToArray();
        byte[] hash = Enumerable.Repeat((byte)8, 20).ToArray();
        byte[] handshake = [19, .. "BitTorrent protocol"u8, 0, 0, 0, 0, 0, 16, 0, 0, .. hash, .. remote];
        byte[] negotiate = [20, 0, .. "d1:md6:ut_pexi5eee"u8];
        byte[] unrelated = [20, 0, .. "d1:md11:ut_metadatai1eee"u8];
        List<Torrent.PeerConnection> events = [];
        using var input = new MemoryStream([.. handshake, .. Frame(negotiate), .. Frame(unrelated), .. Frame([1])]);
        using var output = new MemoryStream();
        var wire = new DuplexFixture(input, output);
        await using (var peer = await Torrent.Peer.ExchangeHandshake(wire, from, hash, id, false, default,
            new Torrent.PeerExchangeCandidates(2), events.Add))
        {
            await peer.WaitForUnchoke(default);
        }
        if (!events.Select(value => (value.Connected, value.Choked, value.PeerExchange))
            .SequenceEqual([(true, true, false), (true, true, true), (true, false, true), (false, false, true)]) ||
            events.Any(value => value.Id != Convert.ToHexString(remote)))
            throw new Exception("Peer state or PEX negotiation was lost across in-memory frames.");
        if (Torrent.PeerExchangeExtension([20, 0, .. "d1:md6:ut_pexi0eee"u8]) != 0 ||
            Torrent.PeerExchangeExtension(unrelated) is not null)
            throw new Exception("PEX disable must differ from a handshake that omits PEX.");

        candidates = new(4);
        candidates.Add(advertised);
        List<byte[]> messages = [];
        Task Send(byte[] frame) { messages.Add(frame); return Task.CompletedTask; }
        using (var incoming = new Torrent.PeerExchangeSession(candidates, null, from.Address))
        {
            await incoming.Process(Torrent.EncodePeerExchange(2, [from], []), Send);
            if (candidates.Collect().Length != 0)
                throw new Exception("An unnegotiated PEX frame was accepted.");
            await incoming.Process([20, 0, .. "d1:md6:ut_pexi5ee1:pi53123ee"u8], Send);
            var incomingAddress = new IPEndPoint(from.Address, 53123);
            if (!candidates.Advertisement(null).Contains(incomingAddress) ||
                messages is not [[20, 5, ..]])
                throw new Exception("Public inbound PEX peer did not publish its advertised listening port.");
            var line = messages[0].ToArray();
            line[1] = 2;
            if (!Torrent.ReadPeerExchange(line).SequenceEqual([advertised]))
                throw new Exception("The inbound peer received its own advertised endpoint.");
            await incoming.Process([20, 0, .. "d1:md6:ut_pexi0eee"u8], Send);
            if (candidates.Advertisement(null).Contains(incomingAddress) || incoming.Negotiated)
                throw new Exception("Disabling PEX should withdraw an inbound peer's published endpoint.");
            await incoming.Process([20, 0, .. "d1:md6:ut_pexi6ee1:pi53124ee"u8], Send);
            if (!candidates.Advertisement(null).Contains(new(from.Address, 53124)))
                throw new Exception("Re-enabling PEX should publish the newly advertised port.");
        }
        if (!candidates.Advertisement(null).SequenceEqual([advertised]))
            throw new Exception("Disconnecting a PEX peer retained its advertised listening endpoint.");

        static byte[] Frame(byte[] payload)
        {
            byte[] message = new byte[4 + payload.Length];
            BinaryPrimitives.WriteInt32BigEndian(message, payload.Length);
            payload.CopyTo(message, 4);
            return message;
        }
    }

    internal sealed class DuplexFixture(MemoryStream input, MemoryStream output, bool ownsInput = false) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => output.Flush();
        public override int Read(byte[] buffer, int offset, int count) => input.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default) => input.ReadAsync(buffer, token);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => output.Write(buffer, offset, count);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token = default) => output.WriteAsync(buffer, token);

        protected override void Dispose(bool disposing)
        {
            if (disposing && ownsInput) input.Dispose();
            base.Dispose(disposing);
        }
    }

    private static async Task CheckRssRules()
    {
        var state = Storage.Read();
        state.Profiles.Add(new Profile("rss-test-route", "RSS fixture", "http", "http://example.invalid:8080"));
        state.Services.Add(new Service("Fixture Feed", "torrent-rss", "https://example.invalid/rss", "", ""));
        // Read the old serialized shape without a rule name.
        var original = System.Text.Json.JsonSerializer.Deserialize<TorrentRssRule>(
            """{"Source":"Fixture Feed","Include":"linux","Exclude":"","Route":"rss-test-route","Minutes":30,"Enabled":true}""")!;
        state.TorrentRssRules.Add(original);
        state.TorrentRssHistory[original.Source] = ["legacy"];
        Storage.Save(state);
        await using var engine = new Engine(false, allowLocalTestProxy: false, offlineFixture: true);
        var first = engine.SaveTorrentRssRule(original.Source, "test", "", original.Route, 40, false, "Testing");
        var second = engine.SaveTorrentRssRule(original.Source, "stable", "beta", original.Route, 60, true, "Stable");
        engine.SaveTorrentRssRule(original.Source, "test iso", "", original.Route, 50, true, "testing");
        var reopened = Storage.Read();
        if (reopened.TorrentRssRules is not [{ Name: "" }, { Name: "Testing", Minutes: 50 }, { Name: "Stable" }] ||
            reopened.TorrentRssHistory[original.StorageKey] is not ["legacy"] || first.StorageKey == second.StorageKey)
            throw new Exception("Named RSS rules did not persist independently and preserve the original history.");
        if (!engine.RemoveTorrentRssRule(original.Source, "testing") ||
            !engine.TorrentRssRules().Select(rule => rule.Name).SequenceEqual(["", "Stable"]) ||
            Storage.Read().TorrentRssHistory[original.StorageKey] is not ["legacy"])
            throw new Exception("Removing a named RSS rule affected another rule.");
    }

    private static async Task CheckParallelHls(string directory)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var firstSegment = Enumerable.Repeat((byte)'a', 170000).ToArray();
        var path = Path.Combine(directory, "parallel.ts.tmp");
        var progress = new List<long>();
        using var http = new HttpClient(new ParallelFixture(firstSegment));
        var name = await Hls.Save(http, "https://example.invalid/parallel.m3u8", path,
            (done, _) => progress.Add(done), deadline.Token, connections: 2);
        byte[] saved = await File.ReadAllBytesAsync(path, deadline.Token);
        if (name != "parallel.ts" || !saved.AsSpan(0, firstSegment.Length).SequenceEqual(firstSegment) ||
            !saved.AsSpan(firstSegment.Length).SequenceEqual("bc"u8) ||
            !progress.SequenceEqual([170000L, 170001L, 170002L]))
            throw new Exception("Parallel HLS did not preserve playlist order and progress.");

        using var failingFixture = new ParallelFixture(firstSegment, failFirst: true);
        using var failingHttp = new HttpClient(failingFixture);
        try
        {
            await Hls.Save(failingHttp, "https://example.invalid/parallel.m3u8", path + ".failed",
                (_, _) => { }, deadline.Token, connections: 2);
            throw new Exception("A failed parallel segment was accepted.");
        }
        catch (HttpRequestException error) when (error.StatusCode == HttpStatusCode.NotFound)
        {
            if (!failingFixture.Cancelled) throw new Exception("A failed segment did not cancel the other pending request.");
        }
    }

    private sealed class ParallelFixture(byte[] first, bool failFirst = false) : HttpMessageHandler
    {
        private readonly TaskCompletionSource secondStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool Cancelled { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            switch (request.RequestUri!.AbsolutePath)
            {
                case "/parallel.m3u8":
                    return Reply("#EXTM3U\na.ts\nb.ts\nc.ts\n#EXT-X-ENDLIST\n"u8.ToArray());
                case "/a.ts":
                    await secondStarted.Task.WaitAsync(cancellationToken);
                    return failFirst ? new(HttpStatusCode.NotFound) { RequestMessage = request } : Reply(first);
                case "/b.ts":
                    secondStarted.SetResult();
                    if (failFirst)
                    {
                        try { await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken); }
                        catch (OperationCanceledException)
                        {
                            Cancelled = true;
                            throw;
                        }
                    }
                    return Reply("b"u8.ToArray());
                case "/c.ts":
                    return Reply("c"u8.ToArray());
                default:
                    throw new InvalidOperationException("Unexpected request in offline HLS fixture.");
            }

            HttpResponseMessage Reply(byte[] bytes) => new(HttpStatusCode.OK)
            {
                RequestMessage = request,
                Content = new ByteArrayContent(bytes)
            };
        }
    }

    private static async Task CheckHttpRanges(string directory, Engine engine)
    {
        var source = new byte[6 * 1024 * 1024 + 13];
        new Random(42).NextBytes(source);
        var tag = new EntityTagHeaderValue("\"range-fixture\"");
        var uri = new Uri("https://example.invalid/archive.bin");
        var path = Path.Combine(directory, "ranges.tmp");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        using var pacer = new DownloadPacer();
        using var fixture = new RangeFixture(source, tag, reject: false);
        using var http = new HttpClient(fixture);
        var completed = await HttpRanges.TrySave(http, uri, path, source.Length, tag, 3, "MultiTunnelDL test", pacer,
            _ => { }, deadline.Token);
        if (!completed || fixture.Requests.Count != 3 || !File.ReadAllBytes(path).AsSpan().SequenceEqual(source))
            throw new Exception("Three confirmed ranges did not reproduce the exact file.");
        File.Delete(path);

        using var badFixture = new RangeFixture(source, tag, reject: true);
        using var badHttp = new HttpClient(badFixture);
        completed = await HttpRanges.TrySave(badHttp, uri, path, source.Length, tag, 3, "", pacer, _ => { }, deadline.Token);
        if (completed || File.Exists(path))
            throw new Exception("An incompatible range must discard partial data and fall back.");

        var file = Path.Combine(directory, "ranges.crawljob");
        File.WriteAllText(file, "text=https://example.invalid/archive.bin\nchunks=3\n");
        var imported = await engine.AnalyzeDownloads([new(file, Local: true)], deadline.Token);
        if (imported.Downloads is not [var draft] || draft.ImportedOptions?.HttpConnections != 3)
            throw new Exception("The Crawljob did not import the HTTP chunk count.");
        engine.QueuePreparedDownloads([draft], [null], new(StartPaused: true));
        if (Storage.Read().Jobs.Single(job => job.Url == uri.AbsoluteUri).HttpConnections != 3)
            throw new Exception("The imported chunk count was not persisted with the task.");
        Console.WriteLine("Validated HTTP ranges, safe fallback, and Crawljob chunks verified.");
    }

    private sealed class RangeFixture(byte[] data, EntityTagHeaderValue tag, bool reject) : HttpMessageHandler
    {
        internal System.Collections.Concurrent.ConcurrentBag<(long, long)> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var range = request.Headers.Range!.Ranges.Single();
            long first = range.From!.Value, last = range.To!.Value;
            if (request.Headers.IfRange?.EntityTag != tag)
                throw new InvalidOperationException("The range was sent without the original ETag.");
            Requests.Add((first, last));
            var reply = new HttpResponseMessage(reject && first > 0 ? HttpStatusCode.OK : HttpStatusCode.PartialContent)
            {
                Content = new ByteArrayContent(data, (int)first, (int)(last - first + 1))
            };
            reply.Headers.ETag = tag;
            reply.Content.Headers.ContentRange = new ContentRangeHeaderValue(first, last, data.Length);
            return Task.FromResult(reply);
        }
    }

    private static void CheckPar2(string directory)
    {
        var folder = Path.Combine(directory, "par2-fixture");
        Directory.CreateDirectory(folder);
        byte[] first = [126, 200, 231, 79], second = [42, 201, 32, 155];
        var firstId = new byte[16];
        firstId[0] = 17;
        var secondId = new byte[16];
        secondId[0] = 19;
        byte[] main = [4, 0, 0, 0, 0, 0, 0, 0, 2, 0, 0, 0, .. firstId, .. secondId];
        byte[] set = MD5.HashData(main);
        var volume = Path.Combine(folder, "test.par2");
        File.WriteAllBytes(volume,
            [.. Packet("PAR 2.0\0Main\0\0\0\0"u8, main), .. Describe(firstId, "one.bin", first),
            .. Describe(secondId, "two.bin", second), .. Parity(0, 1, 1), .. Parity(1, 2, 4)]);
        var repaired = Par2Repair.Repair([volume], default);
        if (repaired.Output is not { } output || repaired.Repaired.Length != 2 ||
            !File.ReadAllBytes(Path.Combine(output, "one.bin")).SequenceEqual(first) ||
            !File.ReadAllBytes(Path.Combine(output, "two.bin")).SequenceEqual(second) ||
            File.Exists(Path.Combine(folder, "one.bin")))
            throw new Exception("Native PAR2 failed its two-missing-slice fixture.");

        byte[] original = Enumerable.Range(0, 49).Select(value => (byte)(value + 15)).ToArray();
        byte[] damaged = original.ToArray();
        damaged[33] ^= 0xFF;
        var partialFolder = Path.Combine(directory, "par2-partial-fixture");
        Directory.CreateDirectory(partialFolder);
        var sourceFile = Path.Combine(partialFolder, "one.bin");
        File.WriteAllBytes(sourceFile, damaged);
        var partialVolume = Path.Combine(partialFolder, "partial.par2");
        byte[] single = [4, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, .. firstId];
        set = MD5.HashData(single);
        int slices = (original.Length + 3) / 4;
        var inputChecksums = new byte[16 + slices * 20];
        firstId.CopyTo(inputChecksums, 0);
        var paritySlice = new byte[8];
        var padded = new byte[4];
        for (int i = 0; i < slices; i++)
        {
            Array.Clear(padded);
            original.AsSpan(i * 4, Math.Min(4, original.Length - i * 4)).CopyTo(padded);
            MD5.HashData(padded).CopyTo(inputChecksums, 16 + i * 20);
            for (int j = 0; j < 4; j++) paritySlice[4 + j] ^= padded[j];
        }
        File.WriteAllBytes(partialVolume,
            [.. Packet("PAR 2.0\0Main\0\0\0\0"u8, single), .. Describe(firstId, "one.bin", original),
             .. Packet("PAR 2.0\0IFSC\0\0\0\0"u8, inputChecksums), .. Packet("PAR 2.0\0RecvSlic"u8, paritySlice)]);
        repaired = Par2Repair.Repair([partialVolume], default);
        if (repaired.Output is not { } partialOutput || !File.ReadAllBytes(Path.Combine(partialOutput, "one.bin")).SequenceEqual(original) ||
            !File.ReadAllBytes(sourceFile).SequenceEqual(damaged))
            throw new Exception("PAR2 did not repair just the corrupted slice or altered the original.");

        var largerFolder = Path.Combine(directory, "par2-twelve-blocks");
        Directory.CreateDirectory(largerFolder);
        var recoveryPath = Path.Combine(largerFolder, "fixture.par2");
        byte[] larger = Enumerable.Range(0, 48).Select(value => (byte)(value * 7)).ToArray();
        set = MD5.HashData(single);
        var logarithms = new ushort[65536];
        var exponents = new ushort[65535];
        for (int exponent = 0, element = 1; exponent < exponents.Length; exponent++, element = (int)Product(2, (uint)element))
        {
            exponents[exponent] = (ushort)element;
            logarithms[element] = (ushort)exponent;
        }
        int[] basisPowers = [1, 2, 4, 7, 8, 11, 13, 14, 16, 19, 22, 23];
        using (var volumes = File.Create(recoveryPath))
        {
            volumes.Write(Packet("PAR 2.0\0Main\0\0\0\0"u8, single));
            volumes.Write(Describe(firstId, "full.bin", larger));
            for (int exponent = 0; exponent < basisPowers.Length; exponent++)
                volumes.Write(Packet("PAR 2.0\0RecvSlic"u8, Recovery(larger, exponent, basisPowers)));
        }
        repaired = Par2Repair.Repair([recoveryPath], default);
        if (repaired.Output is not { } largerOutput || !File.ReadAllBytes(Path.Combine(largerOutput, "full.bin")).SequenceEqual(larger))
            throw new Exception("PAR2 could not reconstruct a file with twelve missing slices.");

        var redundantFolder = Path.Combine(directory, "par2-redundant");
        Directory.CreateDirectory(redundantFolder);
        var redundantPath = Path.Combine(redundantFolder, "fixture.par2");
        byte[] threeSlices = larger[..12];
        var partial = threeSlices.ToArray();
        Array.Clear(partial, 0, 4);
        Array.Clear(partial, 8, 4);
        File.WriteAllBytes(Path.Combine(redundantFolder, "three.bin"), partial);
        using (var volumes = File.Create(redundantPath))
        {
            volumes.Write(Packet("PAR 2.0\0Main\0\0\0\0"u8, single));
            volumes.Write(Describe(firstId, "three.bin", threeSlices));
            byte[] sums = new byte[16 + 3 * 20];
            firstId.CopyTo(sums, 0);
            for (int index = 0; index < 3; index++)
                MD5.HashData(threeSlices.AsSpan(index * 4, 4)).CopyTo(sums, 16 + 20 * index);
            volumes.Write(Packet("PAR 2.0\0IFSC\0\0\0\0"u8, sums));
            foreach (var exponent in new[] { 0, 21845, 21846 })
                volumes.Write(Packet("PAR 2.0\0RecvSlic"u8, Recovery(threeSlices, exponent, basisPowers[..3])));
        }
        repaired = Par2Repair.Repair([redundantPath], default);
        if (repaired.Output is not { } redundantOutput || !File.ReadAllBytes(Path.Combine(redundantOutput, "three.bin")).SequenceEqual(threeSlices))
            throw new Exception("PAR2 did not skip a dependent recovery slice.");

        byte[] Recovery(byte[] source, int exponent, int[] powers)
        {
            var body = new byte[8];
            BinaryPrimitives.WriteInt32LittleEndian(body, exponent);
            for (int wordOffset = 0; wordOffset < 4; wordOffset += 2)
            {
                ushort word = 0;
                for (int slice = 0; slice < powers.Length; slice++)
                {
                    ushort value = BinaryPrimitives.ReadUInt16LittleEndian(source.AsSpan(slice * 4 + wordOffset));
                    if (value != 0) word ^= exponents[(logarithms[value] + exponent * powers[slice]) % 65535];
                }
                BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4 + wordOffset), word);
            }
            return body;
        }

        byte[] Describe(byte[] id, string filename, byte[] data)
        {
            var name = System.Text.Encoding.UTF8.GetBytes(filename);
            var descriptor = new byte[56 + ((name.Length + 3) & ~3)];
            id.CopyTo(descriptor, 0);
            MD5.HashData(data).CopyTo(descriptor, 16);
            MD5.HashData(data).CopyTo(descriptor, 32);
            BinaryPrimitives.WriteInt64LittleEndian(descriptor.AsSpan(48), data.Length);
            name.CopyTo(descriptor, 56);
            return Packet("PAR 2.0\0FileDesc"u8, descriptor);
        }

        byte[] Parity(byte exponent, uint a, uint b)
        {
            var body = new byte[8];
            body[0] = exponent;
            for (int index = 0; index < 4; index += 2)
            {
                uint x = BinaryPrimitives.ReadUInt16LittleEndian(first.AsSpan(index));
                uint y = BinaryPrimitives.ReadUInt16LittleEndian(second.AsSpan(index));
                BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4 + index), (ushort)(Product(a, x) ^ Product(b, y)));
            }
            return Packet("PAR 2.0\0RecvSlic"u8, body);
        }

        static uint Product(uint amount, uint word)
        {
            while (amount > 1)
            {
                word = (word << 1) ^ ((word & 0x8000) == 0 ? 0U : 0x1100bU);
                amount /= 2;
            }
            return word;
        }

        byte[] Packet(ReadOnlySpan<byte> type, byte[] body)
        {
            var packet = new byte[64 + body.Length];
            "PAR2\0PKT"u8.CopyTo(packet);
            BinaryPrimitives.WriteInt64LittleEndian(packet.AsSpan(8), packet.Length);
            set.CopyTo(packet, 32);
            type.CopyTo(packet.AsSpan(48));
            body.CopyTo(packet, 64);
            MD5.HashData(packet.AsSpan(32)).CopyTo(packet, 16);
            return packet;
        }
    }

    private sealed class LiveFixture : HttpMessageHandler
    {
        private int snapshots;
        internal List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            Requests.Add(path);
            string text = path == "/live.m3u8"
                ? ++snapshots == 1 ? "#EXTM3U\n#EXT-X-TARGETDURATION:1\n#EXT-X-MEDIA-SEQUENCE:7\na.ts\nb.ts\n"
                    : "#EXTM3U\n#EXT-X-TARGETDURATION:1\n#EXT-X-MEDIA-SEQUENCE:8\nb.ts\nc.ts\n#EXT-X-ENDLIST\n"
                : path[1].ToString();
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            { RequestMessage = request, Content = new StringContent(text, System.Text.Encoding.UTF8, "application/octet-stream") };
            return Task.FromResult(response);
        }
    }
}
