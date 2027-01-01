using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using MultiTunnelDL.Core;

internal static class TorrentMultipathOfflineChecks
{
    private const int PieceSize = 16 * 1024;
    private const string Tracker = "https://tracker-fixture.invalid/announce";
    private const string WebSeed = "https://webseed-fixture.invalid/fixture.bin";
    private static readonly IPEndPoint Primary = new(IPAddress.Parse("192.0.2.20"), 35001);
    private static readonly IPEndPoint Secondary = new(IPAddress.Parse("192.0.2.21"), 35002);
    private static readonly TorrentDiscoveryPolicy Policy = new(Dht: false);

    internal static async Task Run(string existingFolder)
    {
        var folder = new DirectoryInfo(Path.GetFullPath(existingFolder));
        if (!folder.Exists || folder.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidOperationException("The multipath fixture requires an existing local folder.");
        await CheckPendingRoute(folder.FullName);
        await CheckPieceHandoff(folder.FullName);
        await CheckWebSeedFallback(folder.FullName);
    }

    internal static async Task Direct(string folder)
    {
        var metadata=Fixture(out var bytes);
        var hash=Torrent.LocalMetadata(metadata).FileList.InfoHash;
        var torrent=new DownloadItem("public","fixture.torrent","torrent")
            {Kind="torrent",Status="Paused",TorrentData=Convert.ToBase64String(metadata)};
        var source=new DownloadItem("mirror",WebSeed,"webseed-fixture.invalid")
            {Status="Paused",Total=bytes.Length,ResumeTag="\"one\""};
        await using(var engine=ReviewChecks.Start(torrent,source,source with {Id="secret",Url=WebSeed+"?token=secret"},
            source with {Id="short",Total=3},source with {Id="weak",ResumeTag="W/\"weak\""}))
        {
            var list=engine.TorrentHttps(new(torrent.Id));
            Check(list.Options.Length==1 && list.Editable && !list.Attached,"Public mirror filtering.");
            var update=engine.TorrentHttps(new(torrent.Id,list.Revision,list.Options[0].Key));
            Check(update.Attached && update.Options[0].Selected,"Save mapping.");
        }
        await using(var engine=new Engine(false,false,offlineFixture:true))
        {
            var list=engine.TorrentHttps(new(torrent.Id));
            Check(list.Attached && list.Options.Single().Selected && !engine.TorrentHttps(new(torrent.Id,list.Revision,"off")).Attached,
                "Mapping survives reload and can be withdrawn.");
        }

        foreach(string mode in new[]{"good","offset","full","weak","version","corrupt","long","blocked"})
        {
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(6));
            var token=deadline.Token;
            using var peer=new MemoryDuplex();
            int calls=0;
            var ready=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var arrived=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var route=Transport.FromTorrentFixture(new Reply(async (req,ct)=>{
                if(req.RequestUri?.GetLeftPart(UriPartial.Path)==Tracker)
                {
                    byte[] reply=[.. "d5:peers6:"u8,.. Primary.Address.GetAddressBytes(),
                        (byte)(Primary.Port>>8),(byte)Primary.Port,(byte)'e'];
                    return new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(reply)};
                }
                Check(req.RequestUri?.AbsoluteUri==WebSeed && req.Options.TryGetValue(Transport.NoRedirect,out var enabled) && enabled,"strict request");
                calls++;
                await arrived.Task.WaitAsync(ct);
                var range=req.Headers.Range!.Ranges.Single();
                int from=(int)range.From!.Value;
                Check(range.To==from+PieceSize-1 && req.Headers.IfMatch.Single().Tag=="\"one\"","exact range + ETag");
                byte[] segment=bytes.AsSpan(from,PieceSize).ToArray();
                if(mode=="corrupt")segment[0]^=1;
                var msg=new HttpResponseMessage(mode=="full"?HttpStatusCode.OK:HttpStatusCode.PartialContent)
                    {Content=new ByteArrayContent(segment)};
                msg.Content.Headers.ContentRange=new ContentRangeHeaderValue(from-(mode=="offset"?1:0),range.To!.Value,
                    bytes.Length+(mode=="long"?1:0));
                msg.Headers.ETag=new EntityTagHeaderValue(mode=="version" && calls==2?"\"two\"":"\"one\"",mode=="weak");
                if(mode!="version" || calls>1)ready.TrySetResult();
                return msg;
            }),(addr,ct)=>Task.FromResult<Stream>(peer.Client),TimeSpan.FromSeconds(4));
            int served=mode switch {"good"=>1,"version"=>3,_=>4};
            var server=Serve(peer.Server,mode=="good"?(byte)0x80:(byte)0xf0,served,async(index,frame)=>{
                arrived.TrySetResult();
                await ready.Task.WaitAsync(token);
                await SendPiece(peer.Server,index,frame,bytes,token);
            },token);
            if(mode=="blocked")ready.TrySetResult();
            var policy=Policy with {Direct=new(hash,0,bytes.Length,new Uri(WebSeed),"\"one\"",()=>mode!="blocked")};
            var results=await Download(folder,route,_=>Task.FromResult<(Transport,TorrentDiscoveryPolicy)?>(null),
                metadata,bytes,token,policy);
            await server.WaitAsync(token);
            Check(results.Count(r=>r.WebSeed!=null)==4-served && calls==(mode switch {"good"=>3,"version"=>2,"blocked"=>0,_=>1}),
                "Unexpected direct pieces or requests "+mode);
        }
    }

    internal static async Task Race(string folder)
    {
        var metadata = Fixture(out var bytes);
        var hash = Torrent.LocalMetadata(metadata).FileList.InfoHash;
        foreach (string mode in new[] { "single", "stalled-peer", "corrupt-first", "stalled-https", "short-body" })
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var token = deadline.Token;
            using var peer = new MemoryDuplex();
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var rejected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var attempts = new ConcurrentQueue<Torrent.PieceAttempt>();
            bool peerWins = mode is "stalled-https" or "short-body";
            bool single = mode == "single";
            using var route = Transport.FromTorrentFixture(new Reply(async (req, ct) =>
            {
                if (req.RequestUri?.GetLeftPart(UriPartial.Path) == Tracker)
                {
                    byte[] reply = [.. "d5:peers6:"u8, .. Primary.Address.GetAddressBytes(),
                        (byte)(Primary.Port >> 8), (byte)Primary.Port, (byte)'e'];
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(reply) };
                }
                int from = (int)req.Headers.Range!.Ranges.Single().From!.Value;
                if (peerWins)
                {
                    Check(from == 3 * PieceSize, "HTTPS should own piece 3 first.");
                    started.TrySetResult();
                    if (mode == "stalled-https") await Task.Delay(Timeout.Infinite, ct);
                }
                else await started.Task.WaitAsync(ct);
                byte[] part = bytes.AsSpan(from, mode == "short-body" ? 211 : PieceSize).ToArray();
                if (mode == "corrupt-first" && from == 0) part[1] ^= 7;
                var response = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new ByteArrayContent(part) };
                response.Content.Headers.ContentRange = new ContentRangeHeaderValue(from, from + PieceSize - 1, bytes.Length);
                response.Content.Headers.ContentLength = PieceSize;
                response.Headers.ETag = new EntityTagHeaderValue("\"one\"");
                return response;
            }), (_, _) => Task.FromResult<Stream>(peer.Client), TimeSpan.FromSeconds(7));
            var server = Serve(peer.Server, single || peerWins ? (byte)0xf0 : (byte)0x80, single || peerWins ? 4 : 1, async (index, frame) =>
            {
                if (peerWins) await started.Task.WaitAsync(token);
                started.TrySetResult();
                if (mode == "stalled-peer")
                {
                    Check(await peer.Server.ReadAsync(new byte[1], token) == 0, "Interrupted peer stream must close.");
                    return;
                }
                if (mode == "corrupt-first") await rejected.Task.WaitAsync(token);
                await SendPiece(peer.Server, index, frame, bytes, token);
            }, token);
            var policy = single ? Policy : Policy with { Direct = new(hash, 0, bytes.Length, new Uri(WebSeed), "\"one\"", () => true) };
            long start = Environment.TickCount64;
            var pieces = await Download(folder, route, _ => Task.FromResult<(Transport, TorrentDiscoveryPolicy)?>(null),
                metadata, bytes, token, policy, attempt =>
                {
                    attempts.Enqueue(attempt);
                    if (attempt.Outcome == "hash-mismatch") rejected.TrySetResult();
                });
            await server.WaitAsync(token);
            var extra = attempts.Where(a => a.Extra).ToArray();
            int wasted = attempts.Where(a => a.Outcome != "stored").Sum(a => a.Received);
            Check(attempts.Count(a => a.Outcome == "stored") == 4 &&
                attempts.Sum(a => a.Received) == bytes.Length + wasted, "Exactly one commit per piece.");
            Check(extra.Length == (single || mode == "short-body" ? 0 : 1), "One competing request per stall.");
            Check(wasted == (mode == "corrupt-first" ? PieceSize : mode == "short-body" ? 211 : 0), "Actual discarded bytes.");
            if (mode.StartsWith("stalled-"))
                Check(attempts.Count(a => a.Outcome == "superseded") == 1 && extra.Single().Outcome == "stored",
                    "Only after successful write may the slow source lose.");
            if (mode == "corrupt-first") Check(pieces.Single(p => p.Index == 0).WebSeed == null, "Slow valid source was cancelled.");
            Console.WriteLine($"{mode} {Environment.TickCount64 - start} ms / committed={pieces.Count} extra={extra.Length} discarded={wasted}");
        }
    }

    internal static async Task ReservationConflicts(string folder)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        // The same verified buffer arrives on two independent tasks, including while the disk is busy.
        for (int pass = 0; pass < 64; pass++)
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
            var attempts = new ConcurrentQueue<Torrent.PieceAttempt>();
            var pending = new SortedSet<int> { 7 };
            var book = new Torrent.PieceReservations(pending, new object(), stop, attempts.Enqueue);
            using var first = (await book.Take(_ => true, true, "peer", null))!;
            first.LastActivity -= 2000;
            using var other = (await book.Take(_ => true, true, "https", new Uri(WebSeed)))!;
            var third = book.Take(_ => true, false, "peer2", null);
            Check(!third.IsCompleted && first.Index == other.Index && other.Extra, "Bounded duplication");
            int writes = 0, notifications = 0;
            var writing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var flush = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            async Task<bool> Finish(Torrent.PieceReservations.Lease lease)
            {
                lease.Progress(PieceSize);
                return await book.Commit(lease, async () =>
                {
                    Interlocked.Increment(ref writes);
                    writing.TrySetResult();
                    await flush.Task.WaitAsync(deadline.Token);
                }, () => notifications++);
            }
            var winner = pass % 2 == 0 ? first : other;
            var loser = winner == first ? other : first;
            var job = Task.Run(() => Finish(winner));
            await writing.Task.WaitAsync(deadline.Token);
            Check(!await Task.Run(() => Finish(loser)) && !loser.Source.IsCancellationRequested && notifications == 0,
                "No duplicate writes, early publication or cancellation before a successful write.");
            flush.TrySetResult();
            Check(await job && writes == 1 && notifications == 1 && loser.Source.IsCancellationRequested,
                "Exactly one write and publication.");
            book.Release(loser);
            book.Release(winner);
            try { Check(await third == null, "No third request after commit"); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            Check(attempts.Single(a => a.Outcome == "duplicate").Received == PieceSize &&
                attempts.Single(a => a.Outcome == "stored").Received == PieceSize && pending.Count == 0, "Discard tally");
        }

        using var abort = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
        var left = new SortedSet<int> { 1 };
        var failed = new Torrent.PieceReservations(left, new object(), abort, null);
        using var lease = (await failed.Take(_ => true, true, "one", null))!;
        lease.LastActivity -= 5000;
        lease.Progress(64);
        var wait = failed.Take(_ => true, false, "two", null);
        Check(!wait.IsCompleted, "Progress must extend the reservation.");
        int published = 0;
        try
        {
            await failed.Commit(lease, () => throw new IOException("synthetic write failure"), () => published++);
            throw new InvalidOperationException("Ignored disk failure");
        }
        catch (IOException) { }
        finally { failed.Release(lease); }
        try { await wait; } catch (OperationCanceledException) when (abort.IsCancellationRequested) { }
        Check(abort.IsCancellationRequested && published == 0 && left.SetEquals([1]), "Failed write must remain unconfirmed.");
        Console.WriteLine("64 double replies, single write, bounded third reader, progress extension and failed write.");
    }

    private static async Task CheckPendingRoute(string folder)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(7));
        var token = deadline.Token;
        var metadata = Fixture(out var bytes);
        using var peer = new MemoryDuplex();
        var opening = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var primary = Route(Primary, peer.Client);
        var requests = new ConcurrentQueue<int>();
        var server = Serve(peer.Server, 0xf0, 4, async (index, frame) =>
        {
            requests.Enqueue(index);
            await opening.Task.WaitAsync(token);
            await SendPiece(peer.Server, index, frame, bytes, token);
        }, token);

        async Task<(Transport, TorrentDiscoveryPolicy)?> Open(CancellationToken ct)
        {
            opening.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                return null;
            }
            finally { if (ct.IsCancellationRequested) cancelled.TrySetResult(); }
        }

        var pieces = await Download(folder, primary, Open, metadata, bytes, token);
        await Task.WhenAll(server, cancelled.Task).WaitAsync(token);
        Check(requests.SequenceEqual([0, 1, 2, 3]) && pieces.Count == 4 && pieces.All(piece => piece.Primary),
            "The primary route must finish every piece while the secondary route is still opening.");
        Console.WriteLine("The primary route finished and cancelled a pending secondary setup without waiting for that route.");
    }

    private static async Task CheckPieceHandoff(string folder)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(9));
        var token = deadline.Token;
        var metadata = Fixture(out var bytes);
        using var first = new MemoryDuplex();
        using var second = new MemoryDuplex();
        using var primary = Route(Primary, first.Client);
        using var secondary = Route(Secondary, second.Client, TimeSpan.FromMilliseconds(750));
        var reserved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstRequests = new ConcurrentQueue<int>();
        var secondRequests = new ConcurrentQueue<int>();
        var firstServer = Serve(first.Server, 0xb0, 3, async (index, frame) =>
        {
            firstRequests.Enqueue(index);
            await reserved.Task.WaitAsync(token);
            await SendPiece(first.Server, index, frame, bytes, token);
        }, token);
        var secondServer = Serve(second.Server, 0x50, 2, async (index, frame) =>
        {
            secondRequests.Enqueue(index);
            if (index == 1) await SendPiece(second.Server, index, frame, bytes, token);
            else
            {
                Check(index == 3, "The second route should stall on the fourth piece.");
                reserved.TrySetResult();
                Check(await second.Server.ReadAsync(new byte[1], token) == 0, "A stalled peer connection must be closed.");
            }
        }, token);

        var pieces = await Download(folder, primary, _ => Task.FromResult<(Transport, TorrentDiscoveryPolicy)?>(new(secondary, Policy)),
            metadata, bytes, token);
        await Task.WhenAll(firstServer, secondServer).WaitAsync(token);
        Check(firstRequests.SequenceEqual([0, 2, 3]) && secondRequests.SequenceEqual([1, 3]),
            "Only the released piece should have been requested on both routes.");
        Check(pieces.OrderBy(piece => piece.Index).Select(piece => piece.Primary).SequenceEqual([true, false, true, true]),
            "Verified pieces must be attributed to the successful route after handoff.");
        Console.WriteLine("Both routes supplied verified pieces, and only the silent peer's reserved piece was reassigned.");
    }

    private static async Task CheckWebSeedFallback(string folder)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var token = deadline.Token;
        var metadata = Fixture(out var bytes, webSeed: true);
        int requests = 0;
        using var primary = Transport.FromTorrentFixture(new Reply((request, _) =>
        {
            Check(request.RequestUri?.AbsoluteUri == WebSeed, "Unexpected URL in the offline WebSeed fixture.");
            var range = request.Headers.Range?.Ranges.Single();
            Check(range?.From == 0 && range?.To == 4 * PieceSize - 1, "The sole route must use the existing sequential WebSeed reader.");
            Interlocked.Increment(ref requests);
            var response = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new ByteArrayContent(bytes) };
            response.Content.Headers.ContentRange = new ContentRangeHeaderValue(0, bytes.Length - 1, bytes.Length);
            return Task.FromResult(response);
        }), (_, _) => throw new InvalidOperationException("This fixture has no peers."));

        var pieces = await Download(folder, primary, _ => Task.FromException<(Transport, TorrentDiscoveryPolicy)?>(
            new IOException("The optional route could not be opened.")), metadata, bytes, token);
        Check(requests == 1 && pieces.Count == 4 && pieces.All(piece => piece.Primary && piece.WebSeed?.AbsoluteUri == WebSeed),
            "An unavailable secondary route must leave the primary WebSeed usable.");
        Console.WriteLine("An unavailable secondary route fell back to the primary WebSeed and verified the complete output.");
    }

    private static async Task<List<Torrent.PieceSample>> Download(string folder, Transport primary,
        Func<CancellationToken, Task<(Transport, TorrentDiscoveryPolicy)?>> openSecondary, byte[] metadata,
        byte[] bytes, CancellationToken token,TorrentDiscoveryPolicy? policy=null,
        Action<Torrent.PieceAttempt>? observe = null)
    {
        string path = Path.Combine(folder, $"mtdl-multipath-{Guid.NewGuid():N}.bin");
        var samples = new List<Torrent.PieceSample>();
        var reports = new List<(bool Primary, int Size)>();
        try
        {
            await Torrent.Save(primary, "fixture", metadata, path, (_, _) => { }, token, discovery: policy??Policy,
                secondary: openSecondary, pieceTransferred: (route, size) => { lock (reports) reports.Add((route, size)); },
                observations: new(_ => { }, samples.Add, _ => { }, _ => { }, Attempt: observe));
            Check(File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes) && samples.Count == 4 &&
                samples.Select(piece => piece.Index).Order().SequenceEqual([0, 1, 2, 3]) &&
                reports.Sum(report => report.Size) == bytes.Length &&
                reports.Count(report => report.Primary) == samples.Count(piece => piece.Primary),
                "Output, per-piece verification and route accounting must agree.");
            return samples;
        }
        finally { File.Delete(path); }
    }

    private static byte[] Fixture(out byte[] content, bool webSeed = false)
    {
        content = Enumerable.Range(0, 4 * PieceSize).Select(index => (byte)(index % 251)).ToArray();
        byte[] hashes = content.Chunk(PieceSize).SelectMany(chunk => SHA1.HashData(chunk)).ToArray();
        string start = webSeed ? "d4:info" : $"d8:announce{Tracker.Length}:{Tracker}4:info";
        string tail = webSeed ? $"e8:url-list{WebSeed.Length}:{WebSeed}e" : "ee";
        return [.. Encoding.ASCII.GetBytes(start +
            $"d6:lengthi{content.Length}e4:name11:fixture.bin12:piece lengthi{PieceSize}e6:pieces{hashes.Length}:"),
            .. hashes, .. Encoding.ASCII.GetBytes(tail)];
    }

    private static Transport Route(IPEndPoint endpoint, Stream client, TimeSpan? peerIdle = null) =>
        Transport.FromTorrentFixture(new Reply((request, _) =>
        {
            Check(request.RequestUri?.GetLeftPart(UriPartial.Path) == Tracker, "Unexpected tracker URL.");
            byte[] reply = [.. "d5:peers6:"u8, .. endpoint.Address.GetAddressBytes(),
                (byte)(endpoint.Port >> 8), (byte)endpoint.Port, (byte)'e'];
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(reply) });
        }), (peer, token) =>
        {
            token.ThrowIfCancellationRequested();
            return peer.Equals(endpoint) ? Task.FromResult(client) : throw new IOException("Peer unavailable on this fixture route.");
        }, peerIdle);

    private static async Task Serve(Stream stream, byte bitmap, int requests,
        Func<int, byte[], Task> reply, CancellationToken token)
    {
        byte[] handshake = new byte[68];
        await stream.ReadExactlyAsync(handshake, token);
        handshake[^1] ^= 255;
        await stream.WriteAsync(handshake, token);
        Check((await Frame(stream, token)) is [2], "Peer should express interest.");
        await Send(stream, [5, bitmap], token);
        await Send(stream, [1], token);
        for (int i = 0; i < requests; i++)
        {
            var frame = await Frame(stream, token);
            int index = BinaryPrimitives.ReadInt32BigEndian(frame.AsSpan(1));
            Check(frame.Length == 13 && frame[0] == 6 && index is >= 0 and < 4 && (bitmap & (128 >> index)) != 0,
                "Peer must request an advertised piece.");
            await reply(index, frame);
        }
    }

    private static Task SendPiece(Stream stream, int index, byte[] frame, byte[] bytes, CancellationToken token) =>
        Send(stream, [7, .. frame.AsSpan(1, 8), .. bytes.AsSpan(index * PieceSize, PieceSize)], token);

    private static async Task<byte[]> Frame(Stream stream, CancellationToken token)
    {
        byte[] header = new byte[4];
        await stream.ReadExactlyAsync(header, token);
        byte[] body = new byte[BinaryPrimitives.ReadInt32BigEndian(header)];
        await stream.ReadExactlyAsync(body, token);
        return body;
    }

    private static Task Send(Stream stream, byte[] payload, CancellationToken token)
    {
        byte[] frame = new byte[payload.Length + 4];
        BinaryPrimitives.WriteInt32BigEndian(frame, payload.Length);
        payload.CopyTo(frame, 4);
        return stream.WriteAsync(frame, token).AsTask();
    }

    private sealed class Reply(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(request, cancellationToken);
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
