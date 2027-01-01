using System.Diagnostics;
using System.Net;
using System.Text;
using MultiTunnelDL.Core;

internal static class BandwidthChecks
{
    internal static async Task Run(Engine engine, CancellationToken token)
    {
        using var shared = new DownloadPacer();
        using var task = new DownloadPacer(shared);
        shared.Set(12);
        task.Set(8);
        Check(task.ReadSize(65536) == 2048);
        var clock = Stopwatch.StartNew();
        await task.Pace(2048, token);
        Check(clock.ElapsedMilliseconds >= 210);

        var article = new StringBuilder("=ybegin line=128 size=2048 name=test.bin\r\n");
        for (int i = 0; i < 16; i++) article.Append('k', 128).Append("\r\n");
        article.Append("=yend size=2048\r\n.\r\n");
        await using var source = new MemoryStream(Encoding.ASCII.GetBytes(article.ToString()));
        await using var destination = new MemoryStream();
        await using var session = new Usenet.Session(source) { Pacer = task };
        clock.Restart();
        var begin = await session.Begin(false, token);
        long progress = 0;
        var decoded = await session.Decode(destination, begin.Total, uint.MaxValue, token, count => progress = count);
        Check(decoded.Bytes == 2048 && progress == 2048 && destination.ToArray().All(value => value == 'A') && clock.ElapsedMilliseconds >= 225);

        using var http = new HttpClient(new Fixture());
        clock.Restart();
        Uri? acquired = null;
        var bytes = await engine.ReadNzb(http, new("https://fixture.invalid/file.nzb"), token, pacer: task,
            responseAddress: address => acquired = address);
        Check(bytes.Length == 2048 && clock.ElapsedMilliseconds >= 210 && acquired?.IdnHost == "metadata.fixture.invalid");
        Console.WriteLine("Shared and per-job limits, native NNTP article pacing and NZB payload pacing verified.");
    }

    internal static Task Distribution(string folder)
    {
        static void Close(double value, double expected)
        {
            if (Math.Abs(value - expected) > .00001)
                throw new InvalidOperationException($"Rate {value} != {expected}");
        }
        BandwidthFlow torrent = new("torrent", "fra", "first", "t");
        BandwidthFlow news = new("usenet", "zrh", "second", "n");
        BandwidthFlow http = new("https", "a", "third", "h");
        BandwidthRule[] weights = [new("down","service","torrent",0,50), new("down","service","usenet",0,30),
            new("down","service","*",0,20)];
        var result = BandwidthAllocation.Divide([torrent, news, http], 20480, weights, _ => 1);
        Close(result[0].Rate, 10 << 20);
        Close(result[1].Rate, 6 << 20);
        Close(result[2].Rate, 4 << 20);
        var capped = BandwidthAllocation.Divide([torrent, news, http], 20480,
            [.. weights, new("down","route","fra",2048)], _ => 1);
        Close(capped[0].Rate, 2 << 20);
        Close(capped[1].Rate, 10.8 * (1 << 20));
        Close(capped[2].Rate, 7.2 * (1 << 20));
        var outgoing = BandwidthAllocation.Divide([torrent, news with { Service = "ed2k" }], 4096,
            [new("up","service","torrent",0,75), new("up","service","ed2k",0,25)], _ => 1);
        Close(outgoing[0].Rate, 3 << 20);
        Close(outgoing[1].Rate, 1 << 20);
        var sameExit = BandwidthAllocation.Divide([torrent, news with { Exit = "first" }, http], 20480,
            [.. weights, new("down","exit","*",4096),new("down","job","n",512)], _ => 1);
        Close(sameExit[1].Rate, 512 << 10);
        Close(sameExit[0].Rate + sameExit[1].Rate, 4 << 20);
        Close(sameExit[2].Rate, 4 << 20);
        var paused = BandwidthAllocation.Divide([news, http], 20480, weights, _ => 1);
        Close(paused[0].Rate, 12 << 20);
        Close(paused[1].Rate, 8 << 20);
        var copy = torrent with { Route = "b" };
        var manual = torrent with { Job = "another", Priority = 1 };
        var jobs = BandwidthAllocation.Divide([torrent, copy, manual], 12288, weights, _ => 1);
        Close(jobs[0].Rate + jobs[1].Rate, 4 << 20);
        Close(jobs[2].Rate, 8 << 20);
        var bothRoutes = BandwidthAllocation.Divide([torrent, copy, manual], 0,
            [new("down","job","t",2048)], _ => 1);
        Close(bothRoutes[0].Rate + bothRoutes[1].Rate, 2 << 20);
        Check(double.IsPositiveInfinity(bothRoutes[2].Rate));
        var supply = new Torrent.PieceAvailability(10);
        using var firstPeer = supply.Join();
        Check(supply.Sources(1) == null && supply.Sources(1, true) == null);
        firstPeer.Frame([5, 0x80, 0x00]);
        Check(supply.Sources(0) == 1 && supply.Sources(1) == null && supply.Sources(1, true) == 1);
        using (var next = supply.Join())
        {
            next.Frame([4, 0, 0, 0, 0]);
            next.Frame([4, 255, 255, 255, 255]);
            Check(supply.Sources(0) == 2 && supply.Sources(15) == null);
        }
        Check(supply.Sources(0) == 1);
        var rarity = new BandwidthScheduler.Rarity();
        Close(rarity.Weight(null, 0), 1);
        Close(rarity.Weight(1, 0), 2);
        Close(rarity.Weight(20, 500), 2);
        Close(rarity.Weight(20, 1600), 1);
        Close(rarity.Weight(1, 2200), 1);
        Close(rarity.Weight(1, 4500), 2);
        var boosted = BandwidthAllocation.Divide([torrent, news], 3072, [], f => f.Service == "torrent" ? 2 : 1);
        Close(boosted[0].Rate, 2 << 20);
        Close(boosted[1].Rate, 1 << 20);
        Console.WriteLine("20 MiB/s split 10/6/4, upload 3/1, shared exit, job, route, idle redistribution and 1-20-1.");
        return Task.CompletedTask;
    }

    internal static async Task BudgetWindow(string folder)
    {
        long now = 0;
        var exact = new BandwidthScheduler("down", () => now);
        exact.ConfigureBytes(new LocalSessionPolicy().BossBytesPerSecond, new());
        var t = exact.Pace(new("torrent","r1","ip1","x"), 62500, default).AsTask();
        var u = exact.Pace(new("usenet","r2","ip2","y"), 62500, default).AsTask();
        for (int step = 1; step <= 40; step++)
        {
            now += 25;
            exact.Advance();
            if (step < 40) Check(!t.IsCompleted && !u.IsCompleted);
        }
        Check(t.IsCompletedSuccessfully && u.IsCompletedSuccessfully);
        Console.WriteLine("Boss Key: 125000 bytes shared between two routes in one simulated second.");
        now = 0;
        var clock = new BandwidthScheduler("down", () => now);
        clock.Configure(16, new(0, false, [new("down","exit","*",8), new("down","route","slow",2),
            new("up","exit","*",1)]));
        BandwidthFlow first = new("torrent","fast","ip1","a"), second = new("usenet","slow","ip1","b");
        using var cancel = new CancellationTokenSource();
        Task One(BandwidthFlow flow) => clock.Pace(flow, 128, default).AsTask();
        var a = One(first);
        var b = One(second);
        var log = new Queue<(long When, string Exit, bool Slow)>();
        int gotA = 0, gotB = 0;
        for (int i = 1; i <= 300; i++)
        {
            now += 25;
            clock.Advance();
            while (log.TryPeek(out var old) && now - old.When >= 1000) log.Dequeue();
            if (a.IsCompleted)
            {
                await a;
                log.Enqueue((now, first.Exit, false));
                if (++gotA == 32) first = first with { Exit = "ip2" };
                a = One(first);
            }
            if (b.IsCompleted)
            {
                await b;
                log.Enqueue((now, second.Exit, true));
                gotB++;
                b = One(second);
            }
            Check(log.Count * 128 <= 16384 && log.Count(p => p.Slow) * 128 <= 2048 &&
                log.GroupBy(p => p.Exit).All(group => group.Count() * 128 <= 8192));
        }
        Check(gotA > 200 && gotB > 95);
        var cancelled = clock.Pace(second, 8192, cancel.Token).AsTask();
        cancel.Cancel();
        try { await cancelled; Check(false); } catch (OperationCanceledException) { }
        clock.Configure(0, new());
        now += 25;
        clock.Advance();
        Check(a.IsCompletedSuccessfully && b.IsCompletedSuccessfully && cancelled.IsCanceled && clock.Active().Length == 0);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var real = new BandwidthScheduler("up");
        real.Configure(0, new(0, false, [new("up","service","torrent",4)]));
        using var parent = new DownloadPacer();
        parent.Schedule(real);
        using var job = new DownloadPacer(parent).Bind(s => first with { Service = s.Service ?? first.Service });
        using var direct = job.ForSource("https");
        Check(direct.Pace(4096, deadline.Token).IsCompletedSuccessfully);
        var timer = Stopwatch.StartNew();
        await job.Pace(1024, deadline.Token);
        Check(timer.ElapsedMilliseconds >= 235);
        Console.WriteLine($"300 ticks / completed={gotA}+{gotB}, exit switch, cancellation and native pacer.");
    }

    internal static async Task OpenNapBudget(string folder)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        var token = limit.Token;
        var data = Enumerable.Range(0, 2048).Select(i => (byte)i).ToArray();
        string hash = Convert.ToHexString(System.Security.Cryptography.MD5.HashData(data)).ToLowerInvariant();
        using var index = new MemoryDuplex();
        using var peer = new MemoryDuplex();
        var budget = new BandwidthScheduler("down");
        budget.Configure(0, new(0, false, [new("down","service","opennap",8)]));
        using var parent = new DownloadPacer();
        parent.Schedule(budget);
        using var child = new DownloadPacer(parent).Bind(_ => new("opennap","demo","exit","test"));
        var path = Path.Combine(folder, Guid.NewGuid().ToString("N")+".bin");
        await OpenNapWire.Write(index.Server, 204, $"demo 1234 5555 demo.bin {hash}", token);
        async Task Reply()
        {
            await peer.Server.WriteAsync("1"u8.ToArray(), token);
            byte[] request = new byte[Encoding.Latin1.GetByteCount("GETtester \"demo.bin\" 0")];
            await peer.Server.ReadExactlyAsync(request, token);
            await peer.Server.WriteAsync("2048"u8.ToArray(), token);
            await peer.Server.WriteAsync(data, token);
            peer.Server.Dispose();
        }
        var served = Reply();
        long start = Environment.TickCount64;
        try
        {
            var result = await OpenNapClient.Download(index.Client, (_,_) => Task.FromResult(peer.Client),
                "tester", new("demo.bin","demo",data.Length,hash),path,token,true,pacer:child);
            await served;
            Check(result.FullHashVerified && File.ReadAllBytes(path).SequenceEqual(data) && Environment.TickCount64 - start >= 235);
        }
        finally { File.Delete(path); }
    }

    internal static async Task Persist(string folder)
    {
        var item = new DownloadItem("band-job","https://fixture.invalid/test","fixture.invalid") { Status="Paused" };
        await using (var engine = ReviewChecks.Start(item))
        {
            var start = engine.Bandwidth();
            Check(!start.Smart && start.Rules.Length == 0);
            var next = engine.ChangeBandwidth(new(start.Revision, "down", "global", "*", 200));
            try { engine.ChangeBandwidth(new(start.Revision, "up", "global", "*", 1)); Check(false); } catch (IOException) { }
            next = engine.ChangeBandwidth(new(next.Revision, "up", "global", "*", 400));
            next = engine.ChangeBandwidth(new(next.Revision, "down", "service", "torrent", 128, 60));
            next = engine.ChangeBandwidth(new(next.Revision, "down", "job", item.Id, 100));
            next = engine.ChangeBandwidth(new(next.Revision, "down", "smart", "*", 1));
            Check(next.Smart && next.Rules.Length == 2 && next.EffectiveUploadKiB == 400 && next.EffectiveDownloadKiB == 200);
            foreach (var bad in new[] { new BandwidthChange(next.Revision,"up","route","not-real",12),
                new(next.Revision,"up","service","torrent",-1), new(next.Revision,"up","job","*",1,200) })
            {
                try { engine.ChangeBandwidth(bad); Check(false); } catch (FormatException) { }
            }
            next.Rules[0] = new("up","service","*",10);
            Check(engine.Bandwidth().Rules[0].Key == "torrent");
        }
        await using var restored = new Engine(false,false,offlineFixture:true);
        var saved = restored.Bandwidth();
        Check(saved.Smart && saved.Rules.Length == 2 && saved.UploadKiB == 400 && saved.DownloadKiB == 200);
        saved = restored.ChangeBandwidth(new(saved.Revision, "down", "service", "torrent", Remove:true));
        Check(saved.Rules.Single().Key == item.Id);
        Console.WriteLine("Revision, input bounds, persistence and selective removal.");
    }

    private sealed class Fixture : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(new byte[2048]),
                RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://metadata.fixture.invalid/nzb")
            });
    }

    private static void Check(bool ok, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(ok))] string? expression = null)
    {
        if (!ok) throw new InvalidOperationException("Bandwidth fixture assertion failed: " + expression);
    }
}
