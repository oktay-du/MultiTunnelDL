using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using MultiTunnelDL.Core;

internal static partial class UsenetPar2Checks
{
    internal static async Task Run(string directory)
    {
        CheckRoutePlan();
        CheckAttemptHistory();
        await CheckFullyCachedArticles(directory);
        byte[] payload = "ABCDEFGH"u8.ToArray();
        var id = new byte[16];
        id[0] = 1;
        byte[] main = [4, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, .. id];
        byte[] set = MD5.HashData(main);
        byte[] checksums = [.. id, .. MD5.HashData(payload.AsSpan(0, 4)), 0, 0, 0, 0,
            .. MD5.HashData(payload.AsSpan(4)), 0, 0, 0, 0];
        byte[] recover = [0, 0, 0, 0, .. Enumerable.Range(0, 4).Select(i => (byte)(payload[i] ^ payload[i + 4]))];
        byte[] recover2 = [1, 0, 0, 0, 0, 0, 0, 0];
        for (int i = 0; i < 4; i += 2)
        {
            int a = BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(i));
            int b = BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(i + 4));
            BinaryPrimitives.WriteUInt16LittleEndian(recover2.AsSpan(4 + i), (ushort)(Twice(a) ^ Twice(Twice(b))));
        }
        byte[] parity = [.. Packet("PAR 2.0\0Main\0\0\0\0"u8, main),
            .. Packet("PAR 2.0\0FileDesc"u8, [.. id, .. MD5.HashData(payload), .. MD5.HashData(payload),
                8, 0, 0, 0, 0, 0, 0, 0, .. "data.bin"u8]),
            .. Packet("PAR 2.0\0IFSC\0\0\0\0"u8, checksums),
            .. Packet("PAR 2.0\0RecvSlic"u8, recover), .. Packet("PAR 2.0\0RecvSlic"u8, recover2)];
        byte[] response = [.. Article("data.bin", payload.AsSpan(0, 4).ToArray(), " part=1 total=2", "=ypart begin=1 end=4\r\n", 8),
            .. "430 No such article\r\n"u8, .. Article("index.par2", parity, "", "", parity.Length)];
        byte[] metadata = """
            <nzb><file><segments><segment number="1">part1@example</segment><segment number="2">missing@example</segment></segments></file>
            <file><segments><segment number="1">par2@example</segment></segments></file></nzb>
            """u8.ToArray();
        var staging = Path.Combine(directory, "nzb-par2");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var phases = new List<string>();
        UsenetPar2Report? par2 = null;
        await using (var session = new Usenet.Session(new FixtureStream(response)))
            await Usenet.Receive(session, metadata, staging, "fixture.nzb", (_, _) => { }, timeout.Token,
                repair: true, repairReport: report => par2 = report, phase: phases.Add);
        if (!phases.SequenceEqual(["articles", "par2-check", "par2-repair"]) ||
            par2 is not { Outcome: "finished", DamagedFiles: 1, ParityVolumes: 1, ReconstructedFiles: 1, ReplacementBytes: 8,
                Files: [{ Outcome: "reconstructed", Name: "data.bin", Bytes: 8 }] })
            throw new InvalidOperationException("The NZB repair phases were absent or out of order.");
        if (!File.ReadAllBytes(Path.Combine(staging, "data.bin")).SequenceEqual(payload) ||
            Directory.EnumerateDirectories(staging).Any() || Directory.EnumerateFiles(staging, "*.part").Any())
            throw new InvalidOperationException("Automatic NZB repair must reconstruct the missing article without leaving temporary files.");
        var interruptedPath = Path.Combine(directory, "nzb-interrupted-finalization");
        using (var pause = new CancellationTokenSource())
        {
            await using var interrupted = new Usenet.Session(new FixtureStream(response));
            try
            {
                await Usenet.Receive(interrupted, metadata, interruptedPath, "fixture.nzb", (_, _) => { }, pause.Token,
                    repair: true, phase: value => { if (value == "par2-check") pause.Cancel(); });
                throw new InvalidOperationException("The Usenet fixture did not stop after moving the downloaded files.");
            }
            catch (OperationCanceledException) when (pause.IsCancellationRequested) { }
        }
        if (!Usenet.HasCheckpoint(interruptedPath))
            throw new InvalidOperationException("The interrupted Usenet finalization must retain its verified articles.");
        using var remaining = new FixtureStream("430 No such article\r\n"u8.ToArray());
        await using (var resumed = new Usenet.Session(remaining))
            await Usenet.Receive(resumed, metadata, interruptedPath, "fixture.nzb", (_, _) => { }, timeout.Token, repair: true);
        if (!remaining.Commands.SequenceEqual(["BODY <missing@example>"]) ||
            !File.ReadAllBytes(Path.Combine(interruptedPath, "data.bin")).SequenceEqual(payload) || Directory.EnumerateDirectories(interruptedPath).Any())
            throw new InvalidOperationException("Restarting PAR2 must reuse the complete parity file and verified prefix.");
        await using var disabled = new Usenet.Session(new FixtureStream(response));
        try
        {
            await Usenet.Receive(disabled, metadata, Path.Combine(directory, "nzb-no-par2"), "fixture.nzb", (_, _) => { }, timeout.Token);
            throw new InvalidOperationException("Disabled PAR2 must retain the original missing article behavior.");
        }
        catch (IOException error) when (error.Message.Contains("NNTP 430", StringComparison.Ordinal)) { }
        byte[] corrupt = [.. Article("data.bin", payload.AsSpan(0, 4).ToArray(), " part=1 total=2", "=ypart begin=1 end=4\r\n", 8),
            .. Article("data.bin", "junk"u8.ToArray(), " part=2 total=2", "=ypart begin=5 end=8\r\n", 8, " pcrc32=00000000"),
            .. Article("index.par2", parity, "", "", parity.Length)];
        await using (var session = new Usenet.Session(new FixtureStream(corrupt)))
            await Usenet.Receive(session, metadata, Path.Combine(directory, "nzb-corrupt-par2"), "fixture.nzb",
                (_, _) => { }, timeout.Token, repair: true);
        if (!File.ReadAllBytes(Path.Combine(directory, "nzb-corrupt-par2", "data.bin")).SequenceEqual(payload))
            throw new InvalidOperationException("A yEnc checksum failure did not recover using PAR2.");
        byte[] absent = [.. "430 No such article\r\n430 No such article\r\n"u8, .. Article("index.par2", parity, "", "", parity.Length)];
        byte[] namedMetadata = """
            <nzb><file subject="[fixture] &quot;data.bin&quot; yEnc (1/2)">
              <segments><segment number="1">part1@example</segment><segment number="2">missing@example</segment></segments></file>
              <file><segments><segment number="1">par2@example</segment></segments></file></nzb>
            """u8.ToArray();
        long finalBytes = 0;
        await using (var session = new Usenet.Session(new FixtureStream(absent)))
            await Usenet.Receive(session, namedMetadata, Path.Combine(directory, "nzb-entire-file-par2"), "fixture.nzb",
                (bytes, _) => finalBytes = bytes, timeout.Token, repair: true);
        if (!File.ReadAllBytes(Path.Combine(directory, "nzb-entire-file-par2", "data.bin")).SequenceEqual(payload) ||
            finalBytes != payload.Length + parity.Length)
            throw new InvalidOperationException("A fully missing, explicitly named NZB file was not recovered with its final progress.");
        await CheckParallelFiles(directory, timeout.Token);
        await CheckCategoryArchiveRules(directory, timeout.Token);
        await CheckResume(directory, timeout.Token);
        await CheckPublicationRecovery(directory, timeout.Token);
        await CheckFill(directory, metadata, response, payload, timeout.Token);
        await CheckNewsLimits(timeout.Token);
        await CheckArticleProbe();
        Console.WriteLine("Native PAR2 repaired missing NZB articles, bad yEnc checksums and a wholly missing file with a named subject.");

        static int Twice(int value) => ((value << 1) ^ ((value & 0x8000) == 0 ? 0 : 0x1100b)) & 0xffff;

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

    private static void CheckRoutePlan()
    {
        var settings = new State
        {
            Profiles = [new("primary", "Main route", "socks5", ""), new("fill", "Fill route", "socks5", "")],
            NewsServer = new("primary.invalid", 563, "fixture-user", "fixture-password", "primary"),
            NewsFills = [
                new(new("first.invalid", 563, "fixture-user", "fixture-password", "primary"), 2, true, "first"),
                new(new("second.invalid", 563, "fixture-user", "fixture-password", "fill"), 3, true, "second")
            ],
            Settings = new() { UsenetConnections = 5 }
        };
        var queued = new DownloadItem("fixture", "local.nzb", "usenet") { Kind = "usenet", RequiredRoute = "primary" };
        var fixedPlan = Engine.DescribeUsenetPlan(settings, queued, activeRoute: null);
        var deferred = Engine.DescribeUsenetPlan(settings, queued with { RequiredRoute = null, BatchDistinctExit = true }, activeRoute: null);
        if (fixedPlan is not { Mode: "fixed-job", JobRouteId: "primary", Primary.Limit: 5,
                Fills: [{ Order: 2, Selection: "configured" }, { Order: 3, Selection: "different-job-route" }] } ||
            deferred is not { Mode: "per-download", JobRouteId: null, Primary.Selection: "wait-for-job-route" } ||
            deferred.Fills.Any(fill => fill.Selection != "wait-for-job-route") ||
            System.Text.Json.JsonSerializer.Serialize(fixedPlan).Contains("fixture-password", StringComparison.Ordinal))
            throw new InvalidOperationException("A native Usenet plan must describe configured credentials-free routes and preserve the job's route restrictions.");
    }

    private static async Task CheckFullyCachedArticles(string directory)
    {
        var staging = Path.Combine(directory, "nzb-cached-before-publication");
        var payload = "verified bytes"u8.ToArray();
        var metadata = """<nzb><file><segments><segment number="1">cached@example</segment></segments></file></nzb>"""u8.ToArray();
        using var interrupted = new CancellationTokenSource();
        try
        {
            await Usenet.Save(metadata, staging, "fixture.nzb", (_, _) => { }, interrupted.Token, 1,
                _ => Task.FromResult(new Usenet.Session(new FixtureStream(Article("cache.bin", payload, "", "", payload.Length)))),
                phase: phase => { if (phase == "nzb-verify-output") interrupted.Cancel(); }, keepCompletion: true);
            throw new InvalidOperationException("Expected an interrupted publication after caching the article.");
        }
        catch (OperationCanceledException) when (interrupted.IsCancellationRequested) { }
        var observed = new List<Usenet.ArticleObservation>();
        await Usenet.Save(metadata, staging, "fixture.nzb", (_, _) => { }, CancellationToken.None, 1,
            _ => throw new InvalidOperationException("A fully verified checkpoint must not allocate an NNTP session."), observe: observed.Add);
        if (!File.ReadAllBytes(Path.Combine(staging, "cache.bin")).AsSpan().SequenceEqual(payload) ||
            observed is not [{ Outcome: Usenet.ArticleOutcome.Resumed, Count: 1 }])
            throw new InvalidOperationException("A fully cached article did not survive interrupted publication.");
    }

    private static void CheckAttemptHistory()
    {
        var state = new State { NewsServer = new("news.fixture.invalid", 563, "fixture", "secret", "route-one") };
        var job = new DownloadItem("fixture-nntp", "test.nzb", "usenet") { Kind = "usenet", Status = "Downloading" };
        var start = DateTimeOffset.FromUnixTimeSeconds(1700000000);
        Engine.BeginUsenetAttempt(state, job, "route-one", start, transportRunId: "fixture-transport-nntp");
        job.UsenetPhase = "nzb-downloading";
        job.UsenetMetrics = new(start, 1, 3, 1, 4, 1, 0, 0, 0,
            [new(new("fill.fixture.invalid", 563, "route-one", null, true, "fixture", start), 2, 8)]);
        Engine.EndUsenetAttempt(job, "interrupted", null);
        job.NzbManifest = new(1, 3, 12, null, null, null) { ContentSha256 = new string('a', 64) };
        Engine.BeginUsenetAttempt(state, job, "usenet-local", start.AddSeconds(1), transportRunId: "fixture-local-verification");
        Engine.EndUsenetAttempt(job, "finished", start.AddSeconds(2));
        if (job.UsenetAttempts is not [
            { Outcome: "interrupted", FinishedAt: null, Plan.JobRouteId: "route-one", Metrics.ResumedArticles: 1,
                TransportRunId: "fixture-transport-nntp", NzbContentSha256: null },
            { Outcome: "finished", Mode: "local-verification", Plan.Primary: null, Metrics: null,
                TransportRunId: "fixture-local-verification", NzbContentSha256.Length: 64 }])
            throw new InvalidOperationException("NNTP attempts must retain observed metrics without attributing them to local recovery.");
    }

    private static async Task CheckCategoryArchiveRules(string directory, CancellationToken token)
    {
        var previous = Storage.Read();
        var fixture = Storage.Read();
        fixture.Jobs = [];
        Storage.Save(fixture);
        var path = Path.Combine(directory, $"policy-fixture-{Guid.NewGuid():N}.nzb");
        var compressedPath = path + ".gz";
        try
        {
            var archiveFolder = Path.GetFullPath(Path.Combine(directory, "policy-unpacked"));
            await File.WriteAllTextAsync(path,
                """<nzb><head><meta type="category">TV</meta><meta type="password">fixture-secret</meta></head><file date="1700000000"><segments><segment number="1" bytes="128">fixture@example</segment></segments></file></nzb>""", token);
            await using (var output = new FileStream(compressedPath, FileMode.CreateNew, FileAccess.Write))
            await using (var compressed = new GZipStream(output, CompressionMode.Compress))
            await using (var plain = File.OpenRead(path))
                await plain.CopyToAsync(compressed, token);
            var manifest = await Engine.PreviewLocalNzb(path, token);
            if (await Engine.PreviewLocalNzb(compressedPath, token) != manifest ||
                CaptureLinks.Classify("https://fixtures.invalid/policy.nzb.gz?name=test")?.Kind != "NZB")
                throw new InvalidOperationException("Plain and compressed NZBs must have the same metadata and browser type.");
            if (manifest is not { Files: 1, Articles: 1, DeclaredBytes: 128, Category: ContentCategories.Television } ||
                manifest.OldestPost != DateTimeOffset.FromUnixTimeSeconds(1700000000) || manifest.OldestPost != manifest.NewestPost)
                throw new InvalidOperationException("The NZB metadata preview missed explicit category, bytes or publication date.");
            await using var engine = new Engine(false, allowLocalTestProxy: false, offlineFixture: true);
            engine.SetPackageRules([
                new("Defaults", Apply: new(DestinationPolicy: "rename", AutoExtractZip: true)
                    { AutoExtractAdditionalFormats = true, AutoExtractSplitZip = true }, ContinueMatching: true),
                new("Local or linked NZB", FileNameContains: "policy", Apply: new(StartPaused: true)
                    { ArchiveFolder = archiveFolder, AutoExtractSplitZip = false, UsenetPar2Repair = true }) { Protocol = "nzb" },
                new("Documents", Apply: new(AutoExtractZip: false)) { Category = ContentCategories.Documents, Protocol = "usenet" }
            ]);
            var candidate = (await engine.PrepareDownloads([new("https://fixtures.invalid/guide.nzb")], token)).Single();
            candidate.SetClassification(ContentCategories.Documents, []);
            var preview = engine.PreviewPackageRule(candidate, new() { AutoExtractAdditionalFormats = false });
            if (preview is not { Rule: "Defaults, Documents", MatchedRules: ["Defaults", "Documents"], Options.AutoExtractZip: false,
                Options.AutoExtractAdditionalFormats: false, Options.AutoExtractSplitZip: true })
                throw new InvalidOperationException("The ordered category rules or explicit archive switches were lost.");
            var imported = (await engine.PrepareDownloads([new(path, Local: true)], token)).Single();
            if (engine.PreviewPreparedQueue([imported], [null]).Items is not
                [{ MatchedPackageRules: ["Defaults", "Local or linked NZB"], UsenetPar2Repair: true,
                    ArchivePolicy: { Enabled: true, AdditionalFormats: true, SplitZip: false, Folder: var archiveTarget } }] ||
                archiveTarget != archiveFolder)
                throw new InvalidOperationException("The queue preview must show matched rules and the effective NZB post-processing options.");
            if (manifest.ContentSha256 is not { Length: 64 }) throw new InvalidOperationException("The NZB preview must expose a SHA-256 digest.");
            var plainXml = await File.ReadAllTextAsync(path, token);
            await File.AppendAllTextAsync(path, Environment.NewLine, token);
            try
            {
                await engine.AddLocalNzb(path, token, manifest.ContentSha256, paused: true);
                throw new InvalidOperationException("An NZB changed after preview was scheduled.");
            }
            catch (NzbRevisionChangedException) when (engine.ListTasks().Length == 0) { }
            await File.WriteAllTextAsync(path, plainXml, token);
            await engine.AddLocalNzb(path, token, manifest.ContentSha256, paused: true);
            await engine.NzbFile("", compressedPath, token);
            engine.Add(["https://fixtures.invalid/policy-remote.nzb.gz"]);
            var jobs = Storage.Read().Jobs;
            if (jobs.Single(job => job.NzbData is not null).ContentCategory != ContentCategories.Television)
                throw new InvalidOperationException("A local NZB import dropped the declared category.");
            if (jobs.Count != 2 || jobs.Any(job => job is not { Kind: "usenet", Status: "Paused", AutoExtractZip: true,
                AutoExtractAdditionalFormats: true, AutoExtractSplitZip: false, UsenetPar2Repair: true, DestinationPolicy: "rename" } ||
                job.ArchiveFolder != archiveFolder || engine.ArchiveWorkStatus(job.Id).Policy.Folder != archiveFolder ||
                Engine.SavedTaskDetails(job.Id).MatchedPackageRules is not ["Defaults", "Local or linked NZB"]))
                throw new InvalidOperationException("Local NZB and direct NZB links must preserve the same overrides in storage.");
        }
        finally
        {
            File.Delete(path);
            File.Delete(compressedPath);
            Storage.Save(previous);
        }
    }

    internal static async Task CheckAutomaticExtraction(string directory)
    {
        var folder = Path.Combine(directory, "nzb-extraction");
        Directory.CreateDirectory(folder);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        byte[] one = Zip("first.txt", "erste Datei"u8);
        byte[] two = Zip("second.txt", "zweite Datei"u8);
        byte[] invalid = "invalid zip"u8.ToArray();
        var good = await ReceiveArchives("good", [("one.zip", one), ("two.zip", two)]);
        var bad = await ReceiveArchives("bad", [("broken.zip", invalid)]);
        var disabled = (await ReceiveArchives("disabled", [("one.zip", one)])) with { AutoExtractZip = false };
        byte[] container = Zip("inner.zip", one);
        var retry = await ReceiveArchives("retry", [("a-container.zip", container), ("b-invalid.zip", invalid)]);

        var previous = Storage.Read();
        var fixture = Storage.Read();
        fixture.Jobs = [good, bad, disabled, retry];
        fixture.AutoExtractZip = true;
        Storage.Save(fixture);
        try
        {
            await using var engine = new Engine(false, allowLocalTestProxy: false, offlineFixture: true);
            foreach (var job in new[] { good, bad, disabled })
            {
                var waiting = await engine.ResolveDestinationConflict(job.Id, "rename");
                if (waiting.Task.Phase != (job.AutoExtractZip == false ? "finished" : "extract-waiting"))
                    throw new InvalidOperationException("An NZB did not report the expected phase at the start of post-processing.");
            }
            await engine.RunUntilIdle(timeout.Token);
            var success = engine.TaskDetails(good.Id);
            var failure = engine.TaskDetails(bad.Id);
            var skipped = engine.TaskDetails(disabled.Id);
            var output = success.Output!;
            string firstFolder = Path.Combine(output, "one"), secondFolder = Path.Combine(output, "two");
            var locations = success.Archive?.OutputFolders;
            if (locations is null || !locations.SequenceEqual([firstFolder, secondFolder]) ||
                !engine.LibraryDownloads(new(Search: Path.Combine(Path.GetFileName(output), "two"))).Items.Single().ExtractedFolders.SequenceEqual(locations))
                throw new InvalidOperationException("Each extraction directory must be visible in the library.");
            if (success.Archive is not { Status: "finished", Files: 2, CheckpointedAt: not null } || success.Task.Phase != "finished" ||
                !File.ReadAllBytes(Path.Combine(output, "one", "first.txt")).AsSpan().SequenceEqual("erste Datei"u8) ||
                !File.ReadAllBytes(Path.Combine(output, "two", "second.txt")).AsSpan().SequenceEqual("zweite Datei"u8) ||
                !File.ReadAllBytes(Path.Combine(output, "one.zip")).SequenceEqual(one) ||
                !File.ReadAllBytes(Path.Combine(output, "two.zip")).SequenceEqual(two))
                throw new InvalidOperationException("Automatic NZB extraction did not retain the archives and produce both original files.");
            if (failure.Archive is not { Status: "failed" } || failure.Task.Phase != "extract-failed" ||
                !File.ReadAllBytes(Path.Combine(failure.Output!, "broken.zip")).SequenceEqual(invalid) ||
                skipped.Archive is not null || Directory.EnumerateDirectories(skipped.Output!).Any())
                throw new InvalidOperationException("A damaged NZB archive or disabled automatic extraction was handled incorrectly.");
            if (Storage.Read().Jobs.Find(job => job.Id == bad.Id)?.Archive?.Status != "failed")
                throw new InvalidOperationException("The NZB extraction error was not persisted.");

            engine.SaveArchiveOptions(new(Subfolder: false), automatic: true);
            await engine.ResolveDestinationConflict(retry.Id, "rename");
            await engine.RunUntilIdle(timeout.Token);
            var incomplete = engine.TaskDetails(retry.Id);
            if (incomplete.Archive is not { Status: "failed", Files: 1 } || !incomplete.CanRetryArchive ||
                !File.ReadAllBytes(Path.Combine(incomplete.Output!, "inner.zip")).SequenceEqual(one))
                throw new InvalidOperationException("The failed NZB did not retain the earlier archive's output and retry action.");
            engine.SaveArchiveOptions(new(Folder: Path.Combine(folder, "changed-global-options"), Subfolder: true,
                OnConflict: ArchiveConflict.Replace), automatic: false);
        }
        catch
        {
            Storage.Save(previous);
            throw;
        }

        try
        {
            var interrupted = Storage.Read();
            var job = interrupted.Jobs.Single(item => item.Id == retry.Id);
            var prior = job.Archive!;
            if (prior is not { CheckpointedAt: { } checkpoint, InputReceipts: [{ Outcome: "finished" } completedGroup, _] })
                throw new InvalidOperationException("The completed archive group must be checkpointed before the next archive.");
            job.Archive = prior with
            {
                Status = "running", Error = null, FinishedAt = null,
                Progress = prior.Progress! with { CurrentArchive = null },
                InputReceipts = [completedGroup]
            };
            Storage.Save(interrupted);

            await using var restarted = new Engine(false, allowLocalTestProxy: false, offlineFixture: true);
            var restored = restarted.TaskDetails(retry.Id);
            if (restored.Archive is not { Status: "cancelled", Progress.CompletedArchives: 1, InputReceipts: [{ Outcome: "finished" }] } ||
                restored.Archive.CheckpointedAt != checkpoint || !restored.CanRetryArchive)
                throw new InvalidOperationException("Restarting from an archive checkpoint must retain the completed group and retry option.");
            var target = restored.Output!;
            var originalId = restarted.ArchiveWorkStatus(retry.Id).Archive?.AttemptId ??
                throw new InvalidOperationException("The initial failed archive must have a persistent ID.");
            var retryPlan = restarted.PreviewArchiveWork(retry.Id);
            if (retryPlan is not { CanRetry: true, VerifyExistingFiles: true, Options: { Subfolder: false, OnConflict: ArchiveConflict.Stop } } ||
                retryPlan.OutputRoot != target || !retryPlan.Inputs.Select(Path.GetFileName).Order().SequenceEqual(["a-container.zip", "b-invalid.zip"]))
                throw new InvalidOperationException("The archive preview must keep the original archives and output policy after a restart.");
            var completed = Path.Combine(target, "inner.zip");
            File.WriteAllBytes(Path.Combine(target, "b-invalid.zip"), two);
            if (retryPlan.Revision is not { Length: 64 } priorRevision || retryPlan.Volumes.Length != 2)
                throw new InvalidOperationException("A retry preview must identify the exact input volumes.");
            try
            {
                restarted.RetryArchiveTask(retry.Id, expectedRevision: priorRevision);
                throw new InvalidOperationException("A changed archive was started with the old preview revision.");
            }
            catch (ArchiveRetryRevisionException error) when (error.CurrentRevision != priorRevision) { }
            var stable = restarted.PreviewArchiveWork(retry.Id);
            var archivePath = Path.Combine(target, "a-container.zip");
            var beforeBytes = File.ReadAllBytes(archivePath);
            var beforeModified = File.GetLastWriteTimeUtc(archivePath);
            var beforeCreated = File.GetCreationTimeUtc(archivePath);
            var altered = beforeBytes.ToArray();
            altered[^1] ^= 1;
            File.WriteAllBytes(archivePath, altered);
            File.SetLastWriteTimeUtc(archivePath, beforeModified);
            File.SetCreationTimeUtc(archivePath, beforeCreated);
            var changed = restarted.PreviewArchiveWork(retry.Id);
            if (changed.Revision is null || changed.Revision == stable.Revision || changed.Groups.Length != 2 ||
                changed.Groups.Any(group => group.Volumes.Length != 1))
                throw new InvalidOperationException("An archive input change with unchanged size and timestamps must invalidate the sampled review.");
            File.WriteAllBytes(archivePath, beforeBytes);
            var different = one.ToArray();
            different[0] ^= 1;
            File.WriteAllBytes(completed, different);
            restarted.RetryArchiveTask(retry.Id);
            await restarted.RunUntilIdle(timeout.Token);
            var conflict = restarted.TaskDetails(retry.Id);
            if (conflict.Archive is not { Status: "failed", Error: { } detail } || !detail.Contains("differs from the archive") ||
                !File.ReadAllBytes(completed).SequenceEqual(different) || File.Exists(Path.Combine(target, "second.txt")))
                throw new InvalidOperationException("The retry accepted or overwrote an existing file with different bytes.");

            File.WriteAllBytes(completed, one);
            var reviewed = restarted.PreviewArchiveWork(retry.Id);
            restarted.RetryArchiveTask(retry.Id, expectedRevision: reviewed.Revision);
            await restarted.RunUntilIdle(timeout.Token);
            var result = restarted.TaskDetails(retry.Id);
            if (result.Archive is not { Status: "finished", Files: 2, InputReceipts: [
                    { GroupNumber: 1, ReviewedVolumes: 1, ReviewedVolumeBytes: > 0 },
                    { GroupNumber: 2, ReviewedVolumes: 1, ReviewedVolumeBytes: > 0 }] } ||
                result.Archive.ReviewedRevision != reviewed.Revision || result.CanRetryArchive ||
                !File.ReadAllBytes(Path.Combine(target, "second.txt")).AsSpan().SequenceEqual("zweite Datei"u8) ||
                !File.ReadAllBytes(completed).SequenceEqual(one) || File.Exists(Path.Combine(target, "first.txt")) ||
                Directory.Exists(Path.Combine(folder, "changed-global-options")))
                throw new InvalidOperationException("The retry did not reuse verified bytes or treated an extracted ZIP as a new input.");
            if (result.PreviousArchiveAttempts.Length != 2 || result.Archive?.AttemptId == originalId ||
                result.Archive?.PreviousAttemptId != result.PreviousArchiveAttempts.LastOrDefault()?.AttemptId ||
                Engine.SavedArchiveAttemptReceipt(retry.Id, originalId) is not
                    { Status: "cancelled", Files: 1, CheckpointedAt: not null, InputReceipts.Length: 1 })
                throw new InvalidOperationException("Retrying an archive must preserve the interrupted attempt and its completed group receipt.");
        }
        finally { Storage.Save(previous); }
        Console.WriteLine("Native NZB archives verified automatic extraction, persistent errors, and a restart-safe retry with exact output checks.");

        async Task<DownloadItem> ReceiveArchives(string id, (string Name, byte[] Bytes)[] archives)
        {
            var metadata = new StringBuilder("<nzb>");
            using var response = new MemoryStream();
            foreach (var (name, bytes) in archives)
            {
                metadata.Append($"<file><segments><segment number=\"1\">{name}@example</segment></segments></file>");
                response.Write(Article(name, bytes, "", "", bytes.Length));
            }
            metadata.Append("</nzb>");
            var staging = Path.Combine(folder, $".dna-{id}.part");
            var phases = new List<string>();
            await using var session = new Usenet.Session(new FixtureStream(response.ToArray()));
            await Usenet.Receive(session, Encoding.UTF8.GetBytes(metadata.ToString()), staging, $"{id}.nzb", (_, _) => { }, timeout.Token,
                repair: true, phase: phases.Add);
            if (!phases.SequenceEqual(["articles"]))
                throw new InvalidOperationException("A complete NZB entered the PAR2 recovery phase.");
            Directory.CreateDirectory(Path.Combine(folder, id));
            return new(id, $"{id}.nzb", "fixture") { Kind = "usenet", File = staging, Status = "Conflict", PendingOutputName = id };
        }

        static byte[] Zip(string name, ReadOnlySpan<byte> bytes)
        {
            using var output = new MemoryStream();
            using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
            using (var entry = zip.CreateEntry(name).Open())
                entry.Write(bytes);
            return output.ToArray();
        }
    }

    internal static async Task CheckArticleProbe()
    {
        byte[] metadata = """
            <nzb><file><segments><segment number="1">one@example</segment><segment number="2">two@example</segment>
            <segment number="3">three@example</segment><segment number="4">four@example</segment></segments></file></nzb>
            """u8.ToArray();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        byte[] missing = "430 No such article\r\n"u8.ToArray();
        var primary = new FixtureStream([.. missing, .. Article("data.bin", "B"u8.ToArray(), " part=2 total=4",
            "=ypart begin=2 end=2\r\n", 4), .. missing, .. missing]);
        var fill = new FixtureStream([.. Article("data.bin", "A"u8.ToArray(), " part=1 total=4", "=ypart begin=1 end=1\r\n", 4),
            .. Article("data.bin", "C"u8.ToArray(), " part=3 total=4", "=ypart begin=3 end=3\r\n", 4, " pcrc32=00000000"),
            .. "400 Server closing\r\n"u8]);
        var last = new FixtureStream([.. Article("data.bin", "C"u8.ToArray(), " part=3 total=4", "=ypart begin=3 end=3\r\n", 4),
            .. missing]);
        var result = await Usenet.CheckArticleBodies(metadata, Source("primary", primary),
            [Source("fill", fill), Source("last", last)], timeout.Token);
        if (result is not { Sampled: 4, Missing: 0, Unconfirmed: 1, MissingOnPrimary: 3, Status: "unknown", MetadataSha256.Length: 64, Sources: [
                { Verified: 1, Requested: 4, Missing: 3, SessionOpened: true },
                { Verified: 1, Selected: 3, Requested: 3, Rejected: 1, Unconfirmed: 2 },
                { Verified: 1, Requested: 2, Missing: 1 }] } ||
            !primary.Commands.SequenceEqual(["BODY <one@example>", "BODY <two@example>", "BODY <three@example>", "BODY <four@example>"]) ||
            !fill.Commands.SequenceEqual(["BODY <one@example>", "BODY <three@example>", "BODY <four@example>"]) ||
            result.Segments[2] is not { FileNumber: 1, SegmentNumber: 3, Outcome: "verified", Attempts: [
                { Outcome: "missing", ReplyCode: 430 }, { Outcome: "rejected", ReplyCode: 222 }, { Outcome: "verified", Fill: true }] } ||
            result.Segments[3] is not { Outcome: "unconfirmed", Attempts: [_, { FailureCode: "nntp-body-response", ReplyCode: 400 }, _] } ||
            !last.Commands.SequenceEqual(["BODY <three@example>", "BODY <four@example>"]))
            throw new InvalidOperationException("The probe did not distinguish valid bodies, undecidable availability and Fill order.");

        var absent = new FixtureStream([.. missing, .. missing, .. missing, .. missing]);
        var unavailable = await Usenet.CheckArticleBodies(metadata, Source("primary", absent), [], timeout.Token);
        if (unavailable is not { Missing: 4, Unconfirmed: 0, Status: "article-missing" })
            throw new InvalidOperationException("Definitive missing replies must be reported as missing.");
        Console.WriteLine("Usenet article-body probe checks passed.");

        static Usenet.ArticleSource Source(string name, FixtureStream stream) =>
            new(name, name + "-route", _ => Task.FromResult(new Usenet.Session(stream)));
    }

    private static async Task CheckFill(string directory, byte[] repairMetadata, byte[] repairResponse,
        byte[] payload, CancellationToken token)
    {
        byte[] metadata = """
            <nzb><file><segments><segment number="1">one@example</segment><segment number="2">two@example</segment><segment number="3">three@example</segment></segments></file></nzb>
            """u8.ToArray();
        var main = new FixtureStream([.. "423 No article number\r\n"u8,
            .. Article("data.bin", "DEF"u8.ToArray(), " part=2 total=3", "=ypart begin=4 end=6\r\n", 9),
            .. "430 No such article\r\n"u8]);
        var backup = new FixtureStream([
            .. Article("data.bin", "ABC"u8.ToArray(), " part=1 total=3", "=ypart begin=1 end=3\r\n", 9),
            .. Article("data.bin", "GHI"u8.ToArray(), " part=3 total=3", "=ypart begin=7 end=9\r\n", 9)]);
        int opened = 0, recovered = 0, released = 0;
        var fill = new Usenet.FillSource(_ =>
        {
            opened++;
            return Task.FromResult<Usenet.Session?>(new(backup) { Release = () => released++ });
        }, () => recovered++);
        string staging = Path.Combine(directory, "nzb-fill");
        var observed = new List<Usenet.ArticleObservation>();
        var serverEvents = new List<Usenet.ServerObservation>();
        await Usenet.Receive(new(main), metadata, staging, "fixture.nzb", (_, _) => { }, token, fills: [fill], observe: observed.Add,
            observeServer: serverEvents.Add);
        if (serverEvents.Count(item => item.Event == Usenet.ServerEvent.BodyRequest) != 5 ||
            !serverEvents.Where(item => item.Event == Usenet.ServerEvent.BodyReply).Select(item => (item.FillIndex, item.ReplyCode))
                .SequenceEqual([(-1, (int?)423), (0, 222), (-1, 222), (-1, 430), (0, 222)]))
            throw new InvalidOperationException("The NNTP receipt must preserve the missing reply and the source queried for each body.");
        if (observed.Any(item => item.FileNumber != 1) ||
            !observed.Select(item => (item.Outcome, item.SegmentNumber, item.FillIndex, item.Bytes, item.ReplyCode)).SequenceEqual([
                (Usenet.ArticleOutcome.MissingOnPrimary, 1, -1, 0L, (int?)423), (Usenet.ArticleOutcome.Accepted, 1, 0, 3L, 222),
                (Usenet.ArticleOutcome.Accepted, 2, -1, 3L, 222),
                (Usenet.ArticleOutcome.MissingOnPrimary, 3, -1, 0L, 430), (Usenet.ArticleOutcome.Accepted, 3, 0, 3L, 222)]))
            throw new InvalidOperationException("Each accepted NNTP segment must be attributed to the source that supplied it.");
        if (opened != 1 || released != 1 || recovered != 2 ||
            !main.Commands.SequenceEqual(["BODY <one@example>", "BODY <two@example>", "BODY <three@example>"]) ||
            !backup.Commands.SequenceEqual(["BODY <one@example>", "BODY <three@example>"]) ||
            !File.ReadAllBytes(Path.Combine(staging, "data.bin")).AsSpan().SequenceEqual("ABCDEFGHI"u8))
            throw new InvalidOperationException("Fill should fetch only missing articles and reuse its connection.");

        var noFillMetadata = "<nzb><file><segments><segment number=\"1\">one@example</segment></segments></file></nzb>"u8.ToArray();
        var resumePath = Path.Combine(directory, "nzb-fill-resume");
        const string originalRun = "00000000000000000000000000000001";
        var originalPrimary = new UsenetResumeOrigin("primary.invalid", 563, false, "original-primary", originalRun);
        var originalFill = new UsenetResumeOrigin("fill.invalid", 563, true, "original-fill", originalRun);
        var previousMain = new FixtureStream([.. "430 No such article\r\n"u8,
            .. Article("data.bin", "DEF"u8.ToArray(), " part=2 total=3", "=ypart begin=4 end=6\r\n", 9),
            .. "480 Authentication required\r\n"u8]);
        var previousFill = new FixtureStream(Article("data.bin", "ABC"u8.ToArray(), " part=1 total=3", "=ypart begin=1 end=3\r\n", 9));
        try
        {
            await Usenet.Save(metadata, resumePath, "fixture.nzb", (_, _) => { }, token, 1,
                _ => Task.FromResult(new Usenet.Session(previousMain)),
                fills: [new(_ => Task.FromResult<Usenet.Session?>(new(previousFill)), () => { })],
                checkpointOrigin: index => index < 0 ? originalPrimary : originalFill);
            throw new InvalidOperationException("Expected the third article to stop the original attempt.");
        }
        catch (Usenet.NewsResponseException error) when (error.Code == 480) { }
        observed.Clear();
        var newMain = new FixtureStream(Article("data.bin", "GHI"u8.ToArray(), " part=3 total=3", "=ypart begin=7 end=9\r\n", 9));
        await Usenet.Save(metadata, resumePath, "fixture.nzb", (_, _) => { }, token, 1,
            _ => Task.FromResult(new Usenet.Session(newMain)), observe: observed.Add,
            checkpointOrigin: _ => new("new-primary.invalid", 563, false, "new-route", "00000000000000000000000000000002"));
        if (observed is not [
                { Outcome: Usenet.ArticleOutcome.Resumed, SegmentNumber: 1, Bytes: 3, ResumedFrom: var resumedFill },
                { Outcome: Usenet.ArticleOutcome.Resumed, SegmentNumber: 2, Bytes: 3, ResumedFrom: var resumedPrimary },
                { Outcome: Usenet.ArticleOutcome.Accepted, SegmentNumber: 3, Bytes: 3, ResumedFrom: null }] ||
            resumedFill != originalFill || resumedPrimary != originalPrimary || !newMain.Commands.SequenceEqual(["BODY <three@example>"]) ||
            !File.ReadAllBytes(Path.Combine(resumePath, "data.bin")).AsSpan().SequenceEqual("ABCDEFGHI"u8))
            throw new InvalidOperationException("A restarted download must retain the original primary and fill provenance of local articles.");

        var never = new Usenet.FillSource(_ => throw new InvalidOperationException("Fill used for a primary article or a non-missing failure."),
            () => throw new InvalidOperationException("Fill unexpectedly recovered an article."));
        var noFill = new Usenet.Session(new FixtureStream(Article("only.bin", "PASS"u8.ToArray(), "", "", 4)));
        await Usenet.Receive(noFill, noFillMetadata, Path.Combine(directory, "nzb-no-fill-needed"), "fixture.nzb",
            (_, _) => { }, token, fills: [never]);
        try
        {
            await Usenet.Receive(new(new FixtureStream("480 Authentication required\r\n"u8.ToArray())), noFillMetadata,
                Path.Combine(directory, "nzb-primary-failure"), "fixture.nzb", (_, _) => { }, token, fills: [never]);
            throw new InvalidOperationException("Primary authentication failure did not stop transfer.");
        }
        catch (IOException error) when (error.Message.Contains("NNTP 480", StringComparison.Ordinal)) { }

        foreach (var reply in new[] { "430 No such article\r\n", "400 Connection closed\r\n", "" })
        {
            int failed = 0;
            var declined = new Usenet.FillSource(_ => Task.FromResult<Usenet.Session?>(new(new FixtureStream(Encoding.ASCII.GetBytes(reply)))),
                () => throw new InvalidOperationException("A failed Fill response returned payload."), _ => failed++);
            var repairStaging = Path.Combine(directory, $"nzb-fill-par2-{reply.Length}");
            await Usenet.Receive(new(new FixtureStream(repairResponse)), repairMetadata, repairStaging,
                "fixture.nzb", (_, _) => { }, token, repair: true, fills: [declined]);
            if (failed != (reply.StartsWith("430", StringComparison.Ordinal) ? 0 : 1) ||
                !File.ReadAllBytes(Path.Combine(repairStaging, "data.bin")).SequenceEqual(payload))
                throw new InvalidOperationException("PAR2 must still work when a Fill provider cannot supply the article.");
        }
        var order = new List<string>();
        var firstMissing = new FixtureStream("430 No such article\r\n"u8.ToArray());
        var lastPresent = new FixtureStream(Article("only.bin", "FILL"u8.ToArray(), "", "", 4));
        Usenet.FillSource[] ordered =
        [
            new(_ => { order.Add("first"); return Task.FromResult<Usenet.Session?>(new(firstMissing) { Release = () => order.Add("released") }); },
                () => throw new InvalidOperationException("A missing article triggered recovery.")),
            new(_ => { order.Add("second"); return Task.FromResult<Usenet.Session?>(new(lastPresent)); }, () => order.Add("recovered"))
        ];
        var orderedStaging = Path.Combine(directory, "nzb-two-fills");
        await Usenet.Receive(new(new FixtureStream("430 No such article\r\n"u8.ToArray())), noFillMetadata,
            orderedStaging, "fixture.nzb", (_, _) => { }, token, fills: ordered);
        if (!order.SequenceEqual(["first", "released", "second", "recovered"]) ||
            !File.ReadAllBytes(Path.Combine(orderedStaging, "only.bin")).AsSpan().SequenceEqual("FILL"u8))
            throw new InvalidOperationException("The second Fill provider was not used in priority order.");
        var corrupt = new FixtureStream(Article("wrong.bin", "BAD!"u8.ToArray(), "", "", 4, " crc32=00000000"));
        var intact = new FixtureStream(Article("right.bin", "GOOD"u8.ToArray(), "", "", 4));
        var audited = new List<Usenet.ArticleObservation>();
        Usenet.FillSource[] candidates =
        [
            new(_ => Task.FromResult<Usenet.Session?>(new(corrupt)),
                () => throw new InvalidOperationException("A rejected Fill payload was reported as recovered.")),
            new(_ => Task.FromResult<Usenet.Session?>(new(intact)), () => { })
        ];
        var repairedFill = Path.Combine(directory, "nzb-rejected-fill");
        await Usenet.Receive(new(new FixtureStream("430 No such article\r\n"u8.ToArray())), noFillMetadata,
            repairedFill, "fixture.nzb", (_, _) => { }, token, fills: candidates, observe: audited.Add);
        if (!audited.Select(item => (item.Outcome, item.FillIndex, item.Bytes)).SequenceEqual([
                (Usenet.ArticleOutcome.MissingOnPrimary, -1, 0L), (Usenet.ArticleOutcome.Rejected, 0, 0L),
                (Usenet.ArticleOutcome.Accepted, 1, 4L)]) ||
            audited.Any(item => item.FileNumber != 1 || item.SegmentNumber != 1) ||
            !File.ReadAllBytes(Path.Combine(repairedFill, "right.bin")).AsSpan().SequenceEqual("GOOD"u8) ||
            File.Exists(Path.Combine(repairedFill, "wrong.bin")))
            throw new InvalidOperationException("The next Fill server must replace rejected bytes and metadata before committing the file.");
        var primaryCorrupt = new FixtureStream(Article("wrong.bin", "BAD!"u8.ToArray(), "", "", 4, " crc32=00000000"));
        var replacement = new FixtureStream(Article("right.bin", "GOOD"u8.ToArray(), "", "", 4));
        var primaryFallback = Path.Combine(directory, "nzb-rejected-primary");
        var primaryAudit = new List<Usenet.ArticleObservation>();
        await Usenet.Receive(new(primaryCorrupt), noFillMetadata, primaryFallback, "fixture.nzb", (_, _) => { }, token,
            fills: [new(_ => Task.FromResult<Usenet.Session?>(new(replacement)), () => { })], observe: primaryAudit.Add);
        if (primaryAudit.ToArray() is not [{ Outcome: Usenet.ArticleOutcome.Rejected, SegmentNumber: 1, FillIndex: -1, ReplyCode: 222 },
                { Outcome: Usenet.ArticleOutcome.Accepted, SegmentNumber: 1, FillIndex: 0, Bytes: 4 }] ||
            !File.ReadAllBytes(Path.Combine(primaryFallback, "right.bin")).AsSpan().SequenceEqual("GOOD"u8))
            throw new InvalidOperationException("A synchronized main server must allow a Fill to replace rejected checksum data.");
        var invalidBody = new FixtureStream("222 Body follows\r\n=ybegin size=4 name=broken.bin\r\n=invalid-payload\r\n.\r\n"u8.ToArray());
        var validBody = new FixtureStream(Article("right.bin", "GOOD"u8.ToArray(), "", "", 4));
        var malformedEvents = new List<Usenet.ServerObservation>();
        var fallbackDir = Path.Combine(directory, "nzb-malformed-fill");
        await Usenet.Receive(new(new FixtureStream("430 No such article\r\n"u8.ToArray())), noFillMetadata, fallbackDir,
            "fixture.nzb", (_, _) => { }, token, fills:
            [new(_ => Task.FromResult<Usenet.Session?>(new(invalidBody)),
                () => throw new InvalidOperationException("A malformed Fill response was accepted.")),
             new(_ => Task.FromResult<Usenet.Session?>(new(validBody)), () => { })], observeServer: malformedEvents.Add);
        if (!malformedEvents.Any(item => item is { FillIndex: 0, Event: Usenet.ServerEvent.Failure, FailureCode: "nntp-yenc-format" }) ||
            !File.ReadAllBytes(Path.Combine(fallbackDir, "right.bin")).AsSpan().SequenceEqual("GOOD"u8))
            throw new InvalidOperationException("A malformed Fill body must be recorded and replaced by the next provider.");
        byte[] prefix = Article("data.bin", "ABC"u8.ToArray(), " part=1 total=2", "=ypart begin=1 end=3\r\n", 6);
        byte[] truncated = Article("data.bin", "BAD"u8.ToArray(), " part=2 total=2", "=ypart begin=4 end=6\r\n", 6);
        int footer = truncated.AsSpan().IndexOf("=yend"u8);
        byte[] tail = Article("data.bin", "DEF"u8.ToArray(), " part=2 total=2", "=ypart begin=4 end=6\r\n", 6);
        byte[] twoParts = """
            <nzb><file><segments><segment number="1">one@example</segment><segment number="2">two@example</segment></segments></file></nzb>
            """u8.ToArray();
        var failures = new List<string>();
        var disconnectedDir = Path.Combine(directory, "nzb-truncated-fill");
        var disconnectedEvents = new List<Usenet.ServerObservation>();
        await Usenet.Receive(new(new FixtureStream([.. prefix, .. "430 No such article\r\n"u8])), twoParts, disconnectedDir,
            "fixture.nzb", (_, _) => { }, token, fills:
            [new(_ => Task.FromResult<Usenet.Session?>(new(new FixtureStream(truncated[..footer]))),
                () => throw new InvalidOperationException("Incomplete Fill bytes were counted as recovered."),
                error => failures.Add(Usenet.ServerFailure(error).Code)),
             new(_ => Task.FromResult<Usenet.Session?>(new(new FixtureStream(tail))), () => { })],
            observeServer: disconnectedEvents.Add);
        if (!failures.SequenceEqual(["nntp-body-stream"]) ||
            disconnectedEvents.Where(item => item.Event == Usenet.ServerEvent.PayloadDiscarded).ToArray() is not [{ FillIndex: 0, Bytes: 3 }] ||
            !File.ReadAllBytes(Path.Combine(disconnectedDir, "data.bin")).AsSpan().SequenceEqual("ABCDEF"u8))
            throw new InvalidOperationException("A truncated Fill transfer must preserve the accepted primary prefix and use the next provider.");
        Console.WriteLine("Ordered NNTP Fill keeps one backup connection at a time and falls through to PAR2 if unavailable.");
    }

    private static async Task CheckNewsLimits(CancellationToken token)
    {
        await using var engine = new Engine(false, allowLocalTestProxy: false, offlineFixture: true);
        engine.Import([("socks5://127.0.0.1:9409#UsenetFixture", "fixture")], enabled: false);
        var route = engine.Snapshot().Profiles.Single(profile => profile.Name == "UsenetFixture").Id;
        if (!engine.UsenetFillStatus().Equals(new NewsFillView(new("", 563, "", "", false), 1, false)))
            throw new InvalidOperationException("An old configuration without Fill changed behavior.");
        engine.ConfigureUsenet("main.fixture", 563, "primary", "test-password", route);
        engine.ConfigureUsenetFill("fill.fixture", 563, "backup", "test-password", route, 1);
        var settings = engine.GetSettings();
        settings.UsenetConnections = 2;
        engine.Configure(settings);

        var mainFirst = await engine.ReserveNewsSlot("main.fixture", token);
        var mainSecond = await engine.ReserveNewsSlot("MAIN.FIXTURE", token);
        var fillFirst = await engine.ReserveNewsSlot("fill.fixture", token);
        var pendingMain = engine.ReserveNewsSlot("main.fixture", token);
        var followingMain = engine.ReserveNewsSlot("main.fixture", token);
        var pendingFill = engine.ReserveNewsSlot("fill.fixture", token);
        if (pendingMain.IsCompleted || followingMain.IsCompleted || pendingFill.IsCompleted ||
            engine.UsenetSessionUsage() is not [{ Limit: 2, Reserved: 2, Waiting: 2 }, { Fill: true, Limit: 1, Reserved: 1, Waiting: 1 }])
            throw new InvalidOperationException("Parallel jobs exceeded a provider limit or lost waiting slot evidence.");
        fillFirst();
        (await pendingFill)();
        if (pendingMain.IsCompleted)
            throw new InvalidOperationException("The Fill connection affected the primary provider limit.");
        mainSecond();
        mainSecond();
        var thirdMain = await pendingMain;
        if (followingMain.IsCompleted || engine.UsenetSessionUsage()[0] is not { Reserved: 2, Waiting: 1 })
            throw new InvalidOperationException("Provider slots must preserve wait order and ignore repeat release.");
        thirdMain();
        (await followingMain)();
        mainFirst();

        using var cancelled = new CancellationTokenSource();
        fillFirst = await engine.ReserveNewsSlot("fill.fixture", token);
        var cancelledWaiter = engine.ReserveNewsSlot("fill.fixture", cancelled.Token);
        cancelled.Cancel();
        try
        {
            (await cancelledWaiter)();
            throw new InvalidOperationException("The pending connection continued after cancellation.");
        }
        catch (OperationCanceledException) { }
        if (engine.UsenetSessionUsage()[1] is not { Reserved: 1, Waiting: 0 } ||
            Engine.SavedUsenetSessionUsage().Any(row => row.Reserved is not null || row.Waiting is not null))
            throw new InvalidOperationException("Cancelled waits and unavailable live counts must stay distinguishable.");
        fillFirst();
        (await engine.ReserveNewsSlot("fill.fixture", token))();

        var disabled = engine.DisableUsenetFill();
        if (disabled.Enabled || !disabled.Server.Configured || Storage.Read().NewsFills.Single().Enabled)
            throw new InvalidOperationException("Disabling Fill discarded its configuration.");
        engine.ConfigureUsenetFill("fill.fixture", 563, "backup", "", route, 2);
        if (!engine.UsenetFillStatus().Enabled || engine.UsenetStatus().Host != "main.fixture")
            throw new InvalidOperationException("Re-enabling Fill changed the primary server.");
        try
        {
            engine.ConfigureUsenetFill("MAIN.FIXTURE.", 563, "backup", "test-password", route, 1);
            throw new InvalidOperationException("A primary provider was accepted as its own Fill server.");
        }
        catch (FormatException) { }

        var job = new DownloadItem("fixture", "fixture.nzb", "usenet");
        if (!Engine.FillMatchesJob(job, route, "alternate") ||
            Engine.FillMatchesJob(job with { RequiredRoute = route }, route, "alternate") ||
            !Engine.FillMatchesJob(job with { RequiredRoute = route }, route, route) ||
            Engine.FillMatchesJob(job with { BatchDistinctExit = true }, route, "alternate") ||
            Engine.FillMatchesJob(job with { AvoidRoutes = [route] }, route, route))
            throw new InvalidOperationException("A Fill connection bypassed the job's route constraints.");
        var firstFill = engine.UsenetFillStatus();
        var secondFill = engine.SaveUsenetFill(null, "alt.fixture", 563, "alt", "test-password", route, 1, true);
        engine.MoveUsenetFill(secondFill.Id, -1);
        var persisted = Storage.Read().NewsFills;
        if (!persisted.Select(fill => fill.Id).SequenceEqual([secondFill.Id, firstFill.Id]))
            throw new InvalidOperationException("Reordering Fill providers did not survive saving.");
        engine.RemoveUsenetFill(secondFill.Id);
        if (engine.UsenetFills() is not [var remaining] || remaining.Id != firstFill.Id || remaining.Server.Host != "fill.fixture")
            throw new InvalidOperationException("Removing a Fill row changed a different account.");

        var legacy = Storage.Read();
        legacy.NewsFills.Clear();
        legacy.NewsFill = new(new("legacy.fixture", 563, "fixture", "test-password", route), 3, true);
        Storage.Save(legacy);
        var migrated = Storage.Read();
        if (migrated.NewsFill is not null || migrated.NewsFills is not [{ Id: "legacy-fill", Connections: 3, Enabled: true }])
            throw new InvalidOperationException("The previous single Fill account did not migrate.");

        var alpha = engine.SaveNzbIndexer(null, "Fixture A", "https://index-a.fixture/api", "fixture-key");
        engine.SaveNzbIndexer(null, "Fixture B", "https://index-b.fixture/api", "fixture-key2");
        engine.SaveNzbIndexer(alpha.Name, "Fixture A renamed", alpha.Url, "");
        if (engine.NzbIndexers().Count(view => view.Name.StartsWith("Fixture", StringComparison.Ordinal) && view.HasCredential) != 2 ||
            !Storage.Read().Services.Any(item => item.Name == "Fixture A renamed" && item.Secret == "fixture-key") ||
            Storage.Read().Services.Any(item => item.Name == alpha.Name))
            throw new InvalidOperationException("Editing a Newznab row replaced a different indexer or lost its key.");
        try
        {
            engine.SaveNzbIndexer("Fixture A renamed", "Fixture A renamed", "https://other.fixture/api", "");
            throw new InvalidOperationException("A saved Newznab key was copied to another endpoint.");
        }
        catch (FormatException) { }
        engine.RemoveNzbIndexer("Fixture B");
        if (!engine.NzbIndexers().Any(view => view.Name == "Fixture A renamed"))
            throw new InvalidOperationException("Removing an indexer changed another row.");
        Console.WriteLine("Newsserver order, migration, connection limits, route restrictions and separate indexer credentials verified.");
    }

    private static async Task CheckResume(string directory, CancellationToken token)
    {
        byte[] metadata = """
            <nzb><file><segments><segment number="1">part1@example</segment><segment number="2">part2@example</segment></segments></file></nzb>
            """u8.ToArray();
        byte[] first = Article("data.bin", "ABCD"u8.ToArray(), " part=1 total=2", "=ypart begin=1 end=4\r\n", 8);
        byte[] second = Article("data.bin", "EFGH"u8.ToArray(), " part=2 total=2", "=ypart begin=5 end=8\r\n", 8);
        byte[] cut = [.. first, .. second.AsSpan(0, second.AsSpan().IndexOf("=yend"u8))];
        foreach (var scenario in new[] { "resume", "changed-content", "changed-nzb" })
        {
            var jobId = $"fixture-{scenario}";
            var staging = Path.Combine(directory, $".dna-{jobId}.part");
            await using (var session = new Usenet.Session(new FixtureStream(cut)))
            {
                try
                {
                    await Usenet.Receive(session, metadata, staging, "resume.nzb", (_, _) => { }, token);
                    throw new InvalidOperationException("An interrupted NNTP article was accepted.");
                }
                catch (IOException error) when (Usenet.ServerFailure(error).Code == "nntp-body-stream" &&
                    error.InnerException is EndOfStreamException) { }
            }

            var partial = Directory.EnumerateFiles(staging, "*.part", SearchOption.AllDirectories).Single();
            if (!File.ReadAllBytes(partial).AsSpan().SequenceEqual("ABCD"u8) || !Usenet.HasCheckpoint(staging))
                throw new InvalidOperationException("A truncated article must roll back to the verified prefix on disk.");

            var manifest = metadata;
            if (scenario == "changed-content")
                File.WriteAllBytes(partial, "bad!"u8.ToArray());
            else if (scenario == "changed-nzb")
                manifest = Encoding.ASCII.GetBytes(Encoding.ASCII.GetString(metadata).Replace("part1@", "other@", StringComparison.Ordinal));
            else
            {
                var state = Storage.Read();
                state.Jobs.Add(new(jobId, "resume.nzb", "usenet") { Kind = "usenet", File = staging, Status = "Downloading" });
                Storage.Save(state);
                await using var restarted = new Engine(false, allowLocalTestProxy: false, offlineFixture: true);
                if (restarted.Snapshot().Jobs.Single(job => job.Id == jobId).Status != "Paused" || !Usenet.HasCheckpoint(staging))
                    throw new InvalidOperationException("Restarting the engine discarded an interrupted NZB checkpoint.");
            }

            bool reuse = scenario == "resume";
            var stream = new FixtureStream(reuse ? second : [.. first, .. second]);
            var progress = new List<long>();
            var observed = new List<Usenet.ArticleObservation>();
            await using (var session = new Usenet.Session(stream))
                await Usenet.Receive(session, manifest, staging, "resume.nzb", (bytes, _) => progress.Add(bytes), token, observe: observed.Add);
            if (!observed.Select(item => (item.Outcome, item.Bytes)).SequenceEqual([
                (reuse ? Usenet.ArticleOutcome.Resumed : Usenet.ArticleOutcome.Accepted, 4L),
                (Usenet.ArticleOutcome.Accepted, 4L)]))
                throw new InvalidOperationException("Resumed NNTP bytes must be distinguishable from articles received in this attempt.");

            string firstId = scenario == "changed-nzb" ? "other@example" : "part1@example";
            string[] expectedCommands = reuse ? ["BODY <part2@example>"] : [$"BODY <{firstId}>", "BODY <part2@example>"];
            if (!stream.Commands.SequenceEqual(expectedCommands) || !progress.SequenceEqual([4L, 8L]) ||
                !File.ReadAllBytes(Path.Combine(staging, "data.bin")).AsSpan().SequenceEqual("ABCDEFGH"u8) ||
                Directory.EnumerateDirectories(staging).Any() || Usenet.HasCheckpoint(staging))
                throw new InvalidOperationException($"Wrong Usenet checkpoint behavior in '{scenario}'.");
        }
        Console.WriteLine("NZB resume skipped the verified article after restart and discarded changed data or metadata.");
    }

    private static async Task CheckPublicationRecovery(string directory, CancellationToken token)
    {
        byte[] metadata = """
            <nzb><file><segments><segment number="1">ready@example</segment></segments></file></nzb>
            """u8.ToArray();
        const string id = "publication-resume";
        var staging = Path.Combine(directory, $".dna-{id}.part");
        var payload = "Verified payload"u8.ToArray();
        var prepared = await Usenet.Save(metadata, staging, "ready.nzb", (_, _) => { }, token, 1,
            _ => Task.FromResult(new Usenet.Session(new FixtureStream(Article("verified.bin", payload, "", "", payload.Length)))), keepCompletion: true);
        var verified = await Usenet.VerifyCompletedOutput(staging, token);
        if (verified is not { Name: "ready", PublishedPath: null } || verified.Bytes != payload.Length || !Usenet.HasCheckpoint(staging))
            throw new InvalidOperationException("A completed Usenet receipt must retain the verified pre-publication directory.");
        var occupied = Path.Combine(directory, prepared);
        Directory.CreateDirectory(occupied);
        var target = Engine.FinishDownload(staging, directory, prepared, "rename", Usenet.PlanPublication(staging));
        verified = await Usenet.VerifyCompletedOutput(staging, token);
        if (verified?.PublishedPath != target || target == occupied || !Usenet.HasCheckpoint(staging) || Directory.EnumerateDirectories(target).Any())
            throw new InvalidOperationException("The moved directory must be found without publishing checkpoint files.");
        var file = Path.Combine(target, "verified.bin");
        var stampFile = staging + ".usenet-verified.json";
        string originalStamp = await File.ReadAllTextAsync(stampFile, token);
        payload[0] ^= 1;
        await File.WriteAllBytesAsync(file, payload, token);
        var stamp = System.Text.Json.Nodes.JsonNode.Parse(originalStamp)!;
        var crc = new Crc32Accumulator();
        crc.Append(payload);
        stamp["Files"]![0]!["Crc32"] = crc.Value;
        await File.WriteAllTextAsync(stampFile, stamp.ToJsonString(), token);
        try
        {
            await Usenet.VerifyCompletedOutput(staging, token);
            throw new InvalidOperationException("A CRC match alone must not allow adoption of a changed modern receipt.");
        }
        catch (Usenet.CompletedOutputException error) when (error.Changed) { }
        payload[0] ^= 1;
        await File.WriteAllBytesAsync(file, payload, token);
        await File.WriteAllTextAsync(stampFile, originalStamp, token);

        var previous = Storage.Read();
        try
        {
            var fixture = Storage.Read();
            fixture.NewsServer = null;
            fixture.AutoExtractZip = false;
            fixture.Jobs = [new(id, "ready.nzb", "fixture")
                { Kind = "usenet", File = staging, Status = "Conflict", PendingOutputName = prepared }];
            Storage.Save(fixture);
            await using var engine = new Engine(false, allowLocalTestProxy: false, offlineFixture: true);
            var resolved = await engine.ResolveDestinationConflict(id, "rename", token);
            if (resolved.Task.Status != "finished" || resolved.Output != target || !Directory.Exists(occupied) ||
                File.Exists(stampFile) || File.ReadAllBytes(file).AsSpan().SequenceEqual(payload) == false)
                throw new InvalidOperationException("Recover the already moved directory without replacing the occupied path.");
        }
        finally { Storage.Save(previous); }
    }

    private static async Task CheckParallelFiles(string directory, CancellationToken token)
    {
        var sync = new ParallelSources();
        var firstBytes = "first"u8.ToArray();
        var secondBytes = "second"u8.ToArray();
        await using var first = new Usenet.Session(new ParallelFixture(Article("same.bin", firstBytes, "", "", firstBytes.Length), sync));
        await using var second = new Usenet.Session(new ParallelFixture(Article("same.bin", secondBytes, "", "", secondBytes.Length), sync));
        var staging = Path.Combine(directory, "parallel-nzb");
        var progress = new List<long>();
        await Usenet.ReceiveFiles([first, second], [new(["one@example"]), new(["two@example"])], staging, "fixture.nzb",
            (bytes, _) => progress.Add(bytes), token);
        if (!File.ReadAllBytes(Path.Combine(staging, "same.bin")).SequenceEqual(firstBytes) ||
            !File.ReadAllBytes(Path.Combine(staging, "same (1).bin")).SequenceEqual(secondBytes) ||
            !progress.SequenceEqual(progress.Order()) || progress.LastOrDefault() != firstBytes.Length + secondBytes.Length)
            throw new InvalidOperationException("Parallel NZB files lost ordering, data or progress.");
    }

    private sealed class ParallelSources
    {
        private int opened;
        private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Task Start(CancellationToken token)
        {
            if (Interlocked.Increment(ref opened) == 2) ready.TrySetResult();
            return ready.Task.WaitAsync(token);
        }
    }

    private sealed class ParallelFixture(byte[] data, ParallelSources sync) : MemoryStream(data, writable: false)
    {
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
            new(sync.Start(cancellationToken));
    }

    private static byte[] Article(string name, byte[] payload, string extra, string part, int total, string footer = "")
    {
        using var article = new MemoryStream();
        article.Write(Encoding.ASCII.GetBytes($"222 article\r\n=ybegin{extra} line=128 size={total} name={name}\r\n{part}"));
        for (int index = 0; index < payload.Length; index++)
        {
            byte encoded = unchecked((byte)(payload[index] + 42));
            if (index == 0 && encoded == '.') article.WriteByte((byte)'.');
            if (encoded is 0 or 10 or 13 or (byte)'=')
            {
                article.WriteByte((byte)'=');
                encoded = unchecked((byte)(encoded + 64));
            }
            article.WriteByte(encoded);
        }
        article.Write(Encoding.ASCII.GetBytes($"\r\n=yend size={payload.Length}{footer}\r\n.\r\n"));
        return article.ToArray();
    }

    private sealed class FixtureStream(byte[] response) : MemoryStream(response, writable: false)
    {
        internal List<string> Commands { get; } = [];

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Commands.Add(Encoding.ASCII.GetString(buffer.Span).TrimEnd());
            return ValueTask.CompletedTask;
        }
    }
}
