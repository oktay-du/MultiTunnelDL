using MultiTunnelDL.Core;

internal static partial class UsenetPar2Checks
{
    private const string ViperHost = "news.vipernews.com";
    private const string FarmHost = "news.usenet.farm";
    private const string FixtureRoute = "frankfurt-fixture";
    private const string FillFixtureFile = "fill-fixture.bin";
    private const string WholeFillCrc = "634a5234";
    private static readonly Usenet.NzbFile FillFixtureNzb = Usenet.Parse("""
        <nzb><file subject='"fill-fixture.bin" yEnc'><segments>
        <segment number="1">one@example.test</segment><segment number="2">two@example.test</segment>
        <segment number="3">three@example.test</segment><segment number="4">four@example.test</segment>
        </segments></file></nzb>
        """u8.ToArray()).Single();

    internal static async Task CheckNamedFillOffline(string existingFolder)
    {
        var folder = new DirectoryInfo(Path.GetFullPath(existingFolder));
        if (!folder.Exists || folder.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidOperationException("The Fill fixture requires an existing local folder.");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var token = deadline.Token;

        var state = new State
        {
            Profiles = [new(FixtureRoute, "Frankfurt (simulation)", "socks5", "socks5://127.0.0.1:9")],
            NewsServer = new(ViperHost, 563, "fixture", "test-only", FixtureRoute),
            NewsFills = [new(new(FarmHost, 563, "fixture", "test-only", FixtureRoute), 1, true, "farm-fixture")]
        };
        var task = new DownloadItem("fixture", "file.nzb", ViperHost) { Kind = "usenet", RequiredRoute = FixtureRoute };
        var plan = Engine.DescribeUsenetPlan(state, task, FixtureRoute);
        Check(plan is { JobRouteId: FixtureRoute, Primary: { Host: ViperHost, Port: 563 }, Fills:
            [{ Host: FarmHost, Port: 563, JobRouteId: FixtureRoute, Limit: 1, Order: 2, Selection: "configured" }] },
            "The saved route plan must select ViperNews and Usenet.Farm in order on the same route.");

        await WithExistingFiles(async part =>
        {
            var viper = new FixtureStream([.. Missing430, .. Missing423, .. FillFixturePart(3), .. Missing430]);
            var farm = new FixtureStream([.. FillFixturePart(1), .. FillFixturePart(2), .. FillFixturePart(4)]);
            await using var primary = new Usenet.Session(viper);
            int opened = 0, released = 0, recovered = 0;
            var data = new List<Usenet.ArticleObservation>();
            var server = new List<Usenet.ServerObservation>();
            var result = await Usenet.ReceiveFile(_ => Task.FromResult(primary), FillFixtureNzb, 1, part, (_, _) => { },
                token, false, [new(_ =>
                {
                    opened++;
                    return Task.FromResult<Usenet.Session?>(new(farm) { Release = () => released++ });
                }, () => recovered++)], null, data.Add, server.Add, CheckpointOrigin);
            await ConfirmFile(result);
            Check(opened == 1 && released == 1 && recovered == 3 && viper.Commands.SequenceEqual(
                FillFixtureNzb.Articles.Select(id => "BODY <" + id + ">")) && farm.Commands.SequenceEqual(
                ["BODY <one@example.test>", "BODY <two@example.test>", "BODY <four@example.test>"]),
                "Farm must reuse its session and request only missing segments.");
            var accepted = data.Where(item => item.Outcome == Usenet.ArticleOutcome.Accepted)
                .Select(item => (item.SegmentNumber, item.FillIndex, item.Bytes)).ToArray();
            Check(accepted.SequenceEqual([(1, 0, 3L), (2, 0, 3L), (3, -1, 3L), (4, 0, 3L)]) &&
                server.Where(item => item.Event == Usenet.ServerEvent.BodyReply && item.FillIndex == -1)
                    .Select(item => item.ReplyCode).SequenceEqual([(int?)430, 423, 222, 430]) &&
                data.All(item => item.FileNumber == 1), "The source, reply and decoded bytes must be recorded for each segment.");
            Console.WriteLine("ViperNews supplied segment 3 (3 bytes). Usenet.Farm supplied segments 1, 2, and 4 (9 bytes). The decoded file and full yEnc CRC matched.");
        });

        await WithExistingFiles(async part =>
        {
            // The old socket still has unread lines after this invalid yEnc range.
            var badRange = Article(FillFixtureFile, "DEF"u8.ToArray(), " part=2 total=4", "=ypart begin=5 end=7\r\n", 12);
            var original = new FixtureStream([.. FillFixturePart(1), .. badRange]);
            var reopened = new FixtureStream([.. FillFixturePart(3), .. Missing430]);
            var farm = new FixtureStream([.. FillFixturePart(2), .. FillFixturePart(4)]);
            Usenet.Session? primary = null;
            int opened = 0, closed = 0;
            var segments = new List<Usenet.ArticleObservation>();
            var events = new List<Usenet.ServerObservation>();
            try
            {
                var output = await Usenet.ReceiveFile(Open, FillFixtureNzb, 1, part, (_, _) => { }, token, false,
                    [new(_ => Task.FromResult<Usenet.Session?>(new(farm)), () => { })], null, segments.Add, events.Add,
                    CheckpointOrigin, Close);
                await ConfirmFile(output);
                Check(opened == 2 && closed == 1 &&
                    original.Commands.SequenceEqual(["BODY <one@example.test>", "BODY <two@example.test>"]) &&
                    reopened.Commands.SequenceEqual(["BODY <three@example.test>", "BODY <four@example.test>"]) &&
                    farm.Commands.SequenceEqual(["BODY <two@example.test>", "BODY <four@example.test>"]),
                    "After a malformed body the main server must reopen before the next request.");
                Check(segments.Where(item => item.Outcome == Usenet.ArticleOutcome.Rejected).ToArray() is
                    [{ SegmentNumber: 2, FillIndex: -1, ReplyCode: 222, Bytes: 0 }] &&
                    segments.Any(item => item is { Outcome: Usenet.ArticleOutcome.Accepted, SegmentNumber: 2, FillIndex: 0 }) &&
                    events.Any(item => item is { FillIndex: -1, Event: Usenet.ServerEvent.Failure, FailureCode: "nntp-yenc-metadata" }),
                    "A rejected primary payload must remain visible and be replaced by validated Fill data.");
                Console.WriteLine("Usenet.Farm replaced an invalid yEnc range. ViperNews reopened for subsequent segments without using unread bytes.");
            }
            finally { await Close(); }

            Task<Usenet.Session> Open(CancellationToken ct)
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(primary ??= new(opened++ == 0 ? original : reopened));
            }

            async ValueTask Close()
            {
                if (primary is not { } session) return;
                primary = null;
                closed++;
                await session.DisposeAsync();
            }
        });

        await WithExistingFiles(async part =>
        {
            var viper = new FixtureStream([.. FillFixturePart(1), .. Missing430]);
            var farm = new FixtureStream(Article(FillFixtureFile, "BAD"u8.ToArray(), " part=2 total=4",
                "=ypart begin=4 end=6\r\n", 12, " pcrc32=00000000"));
            await using var primary = new Usenet.Session(viper);
            var segments = new List<Usenet.ArticleObservation>();
            var events = new List<Usenet.ServerObservation>();
            try
            {
                await Usenet.ReceiveFile(_ => Task.FromResult(primary), FillFixtureNzb, 1, part, (_, _) => { }, token, false,
                    [new(_ => Task.FromResult<Usenet.Session?>(new(farm)),
                        () => throw new InvalidOperationException("Corrupt Fill data must never count as recovered."))],
                    null, segments.Add, events.Add, CheckpointOrigin);
                throw new InvalidOperationException("A corrupt Fill segment must not finish the file.");
            }
            catch (IOException error) when (error.Message == "yEnc segment length or checksum is not correct.") { }
            var prefix = await File.ReadAllBytesAsync(part + ".part", token);
            Check(prefix.AsSpan().SequenceEqual("ABC"u8) &&
                events.Any(item => item is { Event: Usenet.ServerEvent.PayloadDiscarded, FillIndex: 0, Bytes: 3 }) &&
                segments.Any(item => item is { Outcome: Usenet.ArticleOutcome.Unavailable, SegmentNumber: 2 }),
                "A corrupt Fill segment must be removed without losing the verified primary prefix.");
        });
        Console.WriteLine("Corrupt Usenet.Farm bytes were rolled back and the verified ViperNews prefix was preserved.");

        await WithExistingFiles(async part =>
        {
            var badRange = Article(FillFixtureFile, "DEF"u8.ToArray(), " part=2 total=4", "=ypart begin=5 end=7\r\n", 12);
            var original = new FixtureStream([.. FillFixturePart(1), .. badRange]);
            var reopened = new FixtureStream([.. FillFixturePart(3), .. FillFixturePart(4)]);
            Usenet.Session? primary = null;
            int opened = 0;
            var segments = new List<Usenet.ArticleObservation>();
            try
            {
                var result = await Usenet.ReceiveFile(Open, FillFixtureNzb, 1, part, (_, _) => { }, token,
                    repair: true, [], null, segments.Add, null, CheckpointOrigin, Close);
                var bytes = await File.ReadAllBytesAsync(result.Scratch, token);
                Check(result is { Incomplete: true, Total: 12, Name: FillFixtureFile } &&
                    bytes.AsSpan().SequenceEqual("ABC\0\0\0GHIJKL"u8), "PAR2 needs the intact bytes around the malformed segment.");
                Check(opened == 2 && original.Commands.SequenceEqual(["BODY <one@example.test>", "BODY <two@example.test>"]) &&
                    reopened.Commands.SequenceEqual(["BODY <three@example.test>", "BODY <four@example.test>"]) &&
                    segments.Any(item => item is { SegmentNumber: 2, Outcome: Usenet.ArticleOutcome.Rejected }) &&
                    segments.Any(item => item is { SegmentNumber: 2, Outcome: Usenet.ArticleOutcome.Unavailable }),
                    "PAR2 without Fill must reconnect after a malformed body and retain the rejected segment evidence.");
            }
            finally { await Close(); }

            var resumedStream = new FixtureStream(FillFixturePart(2));
            await using var resumed = new Usenet.Session(resumedStream);
            segments.Clear();
            var completed = await Usenet.ReceiveFile(_ => Task.FromResult(resumed), FillFixtureNzb, 1, part, (_, _) => { },
                token, repair: true, [], null, segments.Add, null, CheckpointOrigin);
            await ConfirmFile(completed);
            Check(resumedStream.Commands.SequenceEqual(["BODY <two@example.test>"]) &&
                segments.Where(item => item.Outcome == Usenet.ArticleOutcome.Resumed)
                    .Select(item => (item.SegmentNumber, item.Bytes, item.ResumedFrom?.Host))
                    .SequenceEqual([(1, 3L, ViperHost), (3, 3L, ViperHost), (4, 3L, ViperHost)]),
                "Only the missing segment should be requested after reopening verified data around the gap.");

            Task<Usenet.Session> Open(CancellationToken ct)
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(primary ??= new(opened++ == 0 ? original : reopened));
            }

            async ValueTask Close()
            {
                if (primary is not { } session) return;
                primary = null;
                await session.DisposeAsync();
            }
        });
        Console.WriteLine("Without Fill, a malformed yEnc segment leaves only its own gap for PAR2. On restart, only that segment was requested.");

        await WithExistingFiles(async part =>
        {
            var missingFirst = new FixtureStream([.. Missing430, .. FillFixturePart(2), .. FillFixturePart(3), .. FillFixturePart(4)]);
            await using var initial = new Usenet.Session(missingFirst);
            var incomplete = await Usenet.ReceiveFile(_ => Task.FromResult(initial), FillFixtureNzb, 1, part, (_, _) => {},
                token, repair: true, [], null, null, null, CheckpointOrigin);
            Check(incomplete is { Incomplete: true, Total: 12 }, "The first segment can be absent when later segments are known.");
            using (var altered = new FileStream(incomplete.Scratch, FileMode.Open, FileAccess.Write, FileShare.None))
            {
                altered.Seek(6, SeekOrigin.Begin);
                altered.WriteByte(0xff);
            }

            var replacement = new FixtureStream([.. FillFixturePart(1), .. FillFixturePart(3)]);
            await using var resumed = new Usenet.Session(replacement);
            var segments = new List<Usenet.ArticleObservation>();
            var complete = await Usenet.ReceiveFile(_ => Task.FromResult(resumed), FillFixtureNzb, 1, part, (_, _) => {},
                token, repair: true, [], null, segments.Add, null, CheckpointOrigin);
            await ConfirmFile(complete);
            Check(replacement.Commands.SequenceEqual(["BODY <one@example.test>", "BODY <three@example.test>"]) &&
                segments.Where(item => item.Outcome == Usenet.ArticleOutcome.Resumed).Select(item => item.SegmentNumber)
                    .SequenceEqual([2, 4]), "A retained segment with changed bytes must be fetched again, even without an initial prefix.");
        });
        Console.WriteLine("With no initial prefix, changed cached bytes were reloaded and the other cached segments remained reusable.");

        await WithExistingFiles(async part =>
        {
            var initialStream = new FixtureStream([.. FillFixturePart(1), .. Missing430, .. FillFixturePart(3), .. FillFixturePart(4)]);
            await using var initial = new Usenet.Session(initialStream);
            var incomplete = await Usenet.ReceiveFile(_ => Task.FromResult(initial), FillFixtureNzb, 1, part, (_, _) => { },
                token, repair: true, [], null, null, null, CheckpointOrigin);
            Check(incomplete.Incomplete, "The initial transfer must leave one missing region before the verified suffix.");

            var wrongRange = Article(FillFixtureFile, "DEFxxx"u8.ToArray(), " part=2 total=4",
                "=ypart begin=4 end=9\r\n", 12, " pcrc32=00000000");
            var viper = new FixtureStream(wrongRange);
            var farm = new FixtureStream(FillFixturePart(2));
            await using var primary = new Usenet.Session(viper);
            var events = new List<Usenet.ServerObservation>();
            var segments = new List<Usenet.ArticleObservation>();
            var completed = await Usenet.ReceiveFile(_ => Task.FromResult(primary), FillFixtureNzb, 1, part, (_, _) => { },
                token, repair: true, [new(_ => Task.FromResult<Usenet.Session?>(new(farm)), () => { })],
                null, segments.Add, events.Add, CheckpointOrigin, primary.DisposeAsync);
            await ConfirmFile(completed);
            Check(viper.Commands.SequenceEqual(["BODY <two@example.test>"]) &&
                farm.Commands.SequenceEqual(["BODY <two@example.test>"]) &&
                events.Any(item => item is { FailureCode: "nntp-yenc-metadata" }) &&
                !events.Any(item => item.Event == Usenet.ServerEvent.PayloadDiscarded) &&
                segments.Where(item => item.Outcome == Usenet.ArticleOutcome.Resumed).Select(item => item.SegmentNumber)
                    .SequenceEqual([1, 3, 4]), "The resumed segment must never overwrite the separately verified bytes that follow it.");
        });
        Console.WriteLine("An overlapping yEnc range was rejected before writing and only the gap was requested from Fill.");

        await WithExistingFiles(async part =>
        {
            var primaryResponse = new FixtureStream("480 Authentication required\r\n"u8.ToArray());
            await using var primary = new Usenet.Session(primaryResponse);
            try
            {
                await Usenet.ReceiveFile(_ => Task.FromResult(primary), FillFixtureNzb, 1, part, (_, _) => { },
                    token, false, [new(_ => throw new InvalidOperationException("Authentication must not use a fill server."), () => { })],
                    null, null, null, CheckpointOrigin);
                throw new InvalidOperationException("An authentication error must fail the request.");
            }
            catch (Usenet.NewsResponseException error) when (error.Code == 480) { }
        });
        Console.WriteLine("A primary authentication failure did not invoke Usenet.Farm.");
        await CheckArticleProbe();

        async Task WithExistingFiles(Func<string, Task> test)
        {
            string part = Path.Combine(folder.FullName, $"mtdl-fill-{Guid.NewGuid():N}");
            try { await test(part); }
            finally
            {
                File.Delete(part + ".part");
                File.Delete(part + ".json.pending");
                File.Delete(part + ".json");
            }
        }

        async Task ConfirmFile(Usenet.ReceivedFile result)
        {
            var bytes = await File.ReadAllBytesAsync(result.Scratch, token);
            Check(result is { Name: FillFixtureFile, Total: 12, Incomplete: false, Crc32: 0x634a5234 } &&
                bytes.AsSpan().SequenceEqual("ABCDEFGHIJKL"u8), "The verified decoded file must be byte-identical.");
        }
    }

    private static readonly byte[] Missing430 = "430 No such article\r\n"u8.ToArray();
    private static readonly byte[] Missing423 = "423 No article with that number\r\n"u8.ToArray();

    private static byte[] FillFixturePart(int segment)
    {
        int first = (segment - 1) * 3 + 1;
        string footer = segment switch
        {
            1 => " pcrc32=a3830348", 2 => " pcrc32=9a63a3eb", 3 => " pcrc32=bd347e6e",
            4 => $" pcrc32=eeab4a71 crc32={WholeFillCrc}", _ => throw new ArgumentOutOfRangeException(nameof(segment))
        };
        return Article(FillFixtureFile, "ABCDEFGHIJKL"u8.Slice(first - 1, 3).ToArray(), $" part={segment} total=4",
            $"=ypart begin={first} end={first + 2}\r\n", 12, footer);
    }

    private static UsenetResumeOrigin CheckpointOrigin(int index) =>
        new(index < 0 ? ViperHost : FarmHost, 563, index >= 0, FixtureRoute, "00000000000000000000000000000003");

    private static void Check(bool expected, string message)
    {
        if (!expected) throw new InvalidOperationException(message);
    }
}
