using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using MultiTunnelDL.Core;

internal static class TorrentMultipathChecks
{
    private const int Piece = 16 * 1024;

    internal static async Task Run(string root)
    {
        await RunIncomingProof();
        await RunTransfer(root, false);
        await RunTransfer(root, true);
        await RunWebseedTransfer(root);
    }

    private static async Task RunIncomingProof()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var listener = Listener();
        using var observer = await Transport.Open(null, "", new Dictionary<string, string>(), timeout.Token);
        await Torrent.ProveIncomingPeer(async token =>
        {
            var client = await listener.AcceptTcpClientAsync(token);
            return client.GetStream();
        }, observer, (IPEndPoint)listener.LocalEndpoint, timeout.Token);
    }

    private static async Task RunWebseedTransfer(string root)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        using var first = Listener();
        using var second = Listener();
        var data = Enumerable.Range(0, 4 * Piece).Select(value => (byte)(value % 211)).ToArray();
        var hashes = data.Chunk(Piece).SelectMany(chunk => SHA1.HashData(chunk)).ToArray();
        const string url = "http://release.example.org/fixture";
        byte[] meta = [.. Encoding.ASCII.GetBytes($"d4:infod6:lengthi{data.Length}e4:name7:fixture12:piece lengthi{Piece}e6:pieces{hashes.Length}:"),
            .. hashes, .. Encoding.ASCII.GetBytes($"e8:url-list{url.Length}:{url}e")];
        var bothRoutes = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int arrivals = 0, a = 0, b = 0;
        var firstServer = Serve(first, [0, 1, 2], failFirst: false);
        var secondServer = Serve(second, [2, 3], failFirst: true);
        using var primary = await Open(first);
        using var secondary = await Open(second);
        var policy = new TorrentDiscoveryPolicy(Dht: false);
        var output = Path.Combine(root, "multipath-webseed");
        var mirrorPieces = new List<Torrent.PieceSample>();
        var mirrorErrors = new System.Collections.Concurrent.ConcurrentQueue<Torrent.WebSeedFailure>();
        int total = 0;
        await Torrent.Save(primary, "fixture", meta, output, (_, _) => { }, token, discovery: policy,
            secondary: _ => Task.FromResult<(Transport, TorrentDiscoveryPolicy)?>(new(secondary, policy)),
            observations: new(count => total = count, mirrorPieces.Add, _ => { }, mirrorErrors.Enqueue),
            pieceTransferred: (isPrimary, bytes) =>
            {
                if (isPrimary) Interlocked.Add(ref a, bytes);
                else Interlocked.Add(ref b, bytes);
            });
        await Task.WhenAll(firstServer, secondServer);
        Check(File.ReadAllBytes(output).SequenceEqual(data) && a == 3 * Piece && b == Piece,
            "Each verified webseed piece is attributed to the route that successfully downloaded it");
        Check(total == 4 && mirrorPieces.Count == 4 &&
            mirrorPieces.OrderBy(piece => piece.Index).Select(piece => piece.Primary).SequenceEqual(new[] { true, true, true, false }) &&
            mirrorPieces.All(piece => piece.WebSeed?.AbsoluteUri == url && !piece.HttpSeed && piece.Bytes == Piece) &&
            mirrorErrors.TryDequeue(out var failed) && mirrorErrors.IsEmpty && !failed.Primary && !failed.InvalidHash,
            "Webseed diagnostics report the source, route and failed HTTP request");
        var damaged = (byte[])data.Clone();
        damaged[Piece] ^= 0x80;
        await File.WriteAllBytesAsync(output, damaged, token);
        var repair = Serve(first, [1], failFirst: false);
        long transferred = 0;
        mirrorPieces.Clear();
        await Torrent.Save(primary, "fixture", meta, output, (_, _) => { }, token, discovery: policy,
            secondary: _ => Task.FromResult<(Transport, TorrentDiscoveryPolicy)?>(new(secondary, policy)),
            pieceTransferred: (_, bytes) => transferred += bytes,
            observations: new(_ => { }, mirrorPieces.Add, _ => { }, _ => { }));
        await repair;
        Check(mirrorPieces.Count == 4 && mirrorPieces.Count(piece => piece.Source == Torrent.LocalPieceSource) == 3 &&
            mirrorPieces.Single(piece => piece.WebSeed is not null).Index == 1, "Diagnostics distinguish resumed pieces from network transfers");
        Check(File.ReadAllBytes(output).SequenceEqual(data) && transferred == Piece,
            "The resumed multipath job downloaded only the damaged piece");

        Task<Transport> Open(TcpListener listener) => Transport.Open(
            new Profile(Port(listener).ToString(), "fixture", "http", $"http://127.0.0.1:{Port(listener)}"),
            "", new Dictionary<string, string>(), token);

        async Task Serve(TcpListener listener, int[] indices, bool failFirst)
        {
            foreach (int i in indices)
            {
                using var peer = await listener.AcceptTcpClientAsync(token);
                using var stream = peer.GetStream();
                using var request = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                Check(await request.ReadLineAsync(token) == $"GET {url} HTTP/1.1", "Request travels through its selected HTTP proxy");
                int start = i * Piece, end = (i + 1) * Piece - 1;
                bool range = false;
                while (await request.ReadLineAsync(token) is { Length: > 0 } line)
                    range |= line.Equals($"Range: bytes={start}-{end}", StringComparison.OrdinalIgnoreCase);
                Check(range, "Webseed workers request only their reserved piece");
                if (i == indices[0])
                {
                    if (Interlocked.Increment(ref arrivals) == 2) bothRoutes.TrySetResult();
                    await bothRoutes.Task.WaitAsync(token);
                }
                if (failFirst && i == indices[0])
                {
                    await stream.WriteAsync("HTTP/1.1 503 Service Unavailable\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(), token);
                    continue;
                }
                var response = Encoding.ASCII.GetBytes($"HTTP/1.1 206 Partial Content\r\nContent-Range: bytes {start}-{end}/{data.Length}\r\nContent-Length: {Piece}\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(response, token);
                await stream.WriteAsync(data.AsMemory(start, Piece), token);
            }
        }
    }

    private static async Task RunTransfer(string root, bool dropSecondPeer)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(22));
        var token = timeout.Token;
        using var first = Listener();
        using var second = Listener();
        using var tracker = Listener();
        var content = Enumerable.Range(0, 4 * Piece).Select(i => (byte)(i % 251)).ToArray();
        var hashes = content.Chunk(Piece).SelectMany(chunk => SHA1.HashData(chunk)).ToArray();
        var address = $"http://127.0.0.1:{Port(tracker)}/announce";
        byte[] info = [.. Encoding.ASCII.GetBytes($"d6:lengthi{content.Length}e4:name7:fixture12:piece lengthi{Piece}e6:pieces{hashes.Length}:"),
            .. hashes, (byte)'e'];
        byte[] metadata = [.. Encoding.ASCII.GetBytes($"d8:announce{address.Length}:{address}4:info"), .. info, (byte)'e'];
        var routeA = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var routeB = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondaryCommitted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int[] requested = new int[4];
        var firstFlow = Provide(first, dropSecondPeer ? (byte)0xf0 : (byte)0xa0, dropSecondPeer ? 4 : 2,
            routeA, routeB);
        var secondFlow = Provide(second, dropSecondPeer ? (byte)0x40 : (byte)0x50, 2, routeB, routeA, dropSecondPeer);
        var trackerFlow = Supply();
        using var primary = await Transport.Open(null, "", new Dictionary<string, string>(), token);
        using var secondary = await Transport.Open(null, "", new Dictionary<string, string>(), token);
        string output = Path.Combine(root, dropSecondPeer ? "multipath-failover" : "multipath-fixture");
        var policy = new TorrentDiscoveryPolicy(Dht: false);
        int primaryBytes = 0, secondaryBytes = 0;
        var peerPieces = new List<Torrent.PieceSample>();
        var trackerReports = new System.Collections.Concurrent.ConcurrentQueue<Torrent.TrackerSample>();
        await Torrent.Save(primary, "fixture", metadata, output, (_, _) => { }, token, discovery: policy,
            secondary: _ => Task.FromResult<(Transport, TorrentDiscoveryPolicy)?>(new(secondary, policy)),
            pieceTransferred: (isPrimary, bytes) =>
            {
                if (isPrimary) Interlocked.Add(ref primaryBytes, bytes);
                else
                {
                    Interlocked.Add(ref secondaryBytes, bytes);
                    secondaryCommitted.TrySetResult();
                }
            }, parallelUploadLimit: dropSecondPeer ? null : () => 256,
            observations: new(_ => { }, peerPieces.Add, trackerReports.Enqueue, _ => { }));
        await Task.WhenAll(firstFlow, secondFlow, trackerFlow);
        Check(File.ReadAllBytes(output).SequenceEqual(content), "Verified pieces landed at their original file offsets");
        Check(peerPieces.Select(piece => piece.Index).Order().SequenceEqual(new[] { 0, 1, 2, 3 }) &&
            peerPieces.All(piece => piece.WebSeed is null && piece.Bytes == Piece &&
                piece.Source == (piece.Primary ? first.LocalEndpoint : second.LocalEndpoint).ToString()),
            "Each checked piece is associated with a concrete peer after writing");
        Check(trackerReports.Count == 2 && trackerReports.Count(report => report.Primary) == 1 &&
            trackerReports.All(report => report.Peers == 1 && report.Address.AbsoluteUri == address && report.Duration >= TimeSpan.Zero),
            "Tracker observations show the last reply per route with a peer count and elapsed time");
        if (dropSecondPeer)
            Check(requested.SequenceEqual(new[] { 1, 2, 1, 1 }) && primaryBytes == 4 * Piece && secondaryBytes == 0,
                "The surviving peer took over only the failed request");
        else
        {
            Check(requested.All(count => count == 1) && primaryBytes == 2 * Piece && secondaryBytes == 2 * Piece,
                "Two peers served disjoint pieces without duplicate requests");
            await new Torrent.SeedSource(metadata).Verify(output, token);
            await Task.WhenAll(CheckIncomingSeed(metadata, info, output, content, 0, token),
                CheckIncomingSeed(metadata, info, output, content, 1, token));
            await CheckRepeatedIncoming(info, output, content, token);
        }

        async Task Supply()
        {
            foreach (var endpoint in new[] { first, second })
            {
                using var client = await tracker.AcceptTcpClientAsync(token);
                using var stream = client.GetStream();
                using var reader = new StreamReader(stream, leaveOpen: true);
                while (await reader.ReadLineAsync(token) is { Length: > 0 }) { }
                int port = Port(endpoint);
                byte[] body = [.. "d5:peers6:"u8, 127, 0, 0, 1, (byte)(port >> 8), (byte)port, (byte)'e'];
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n"), token);
                await stream.WriteAsync(body, token);
            }
        }

        async Task Provide(TcpListener listener, byte bitmap, int pieceCount, TaskCompletionSource own,
            TaskCompletionSource other, bool disconnect = false)
        {
            using var connection = await listener.AcceptTcpClientAsync(token);
            using var stream = connection.GetStream();
            var handshake = new byte[68];
            await stream.ReadExactlyAsync(handshake, token);
            handshake[^1] ^= 255;
            await stream.WriteAsync(handshake, token);
            Check((await Frame(stream, token)) is [2], "Peer expresses interest");
            await Send(stream, [5, bitmap], token);
            await Send(stream, [1], token);
            for (int i = 0; i < pieceCount; i++)
            {
                byte[] frame;
                do { frame = await Frame(stream, token); } while (frame is [4, _, _, _, _]);
                int index = BinaryPrimitives.ReadInt32BigEndian(frame.AsSpan(1));
                Check(frame.Length == 13 && frame[0] == 6 && (bitmap & (128 >> index)) != 0, "Request uses peer availability");
                if (listener == first && i == 0) Check(index == 0, "Primary and secondary started on different pieces");
                Interlocked.Increment(ref requested[index]);
                own.TrySetResult();
                await other.Task.WaitAsync(token);
                if (disconnect) return;
                if (!dropSecondPeer && listener == first && i == 0)
                {
                    await secondaryCommitted.Task.WaitAsync(token);
                    await Send(stream, [2], token);
                    bool advertisedSecondPiece = false;
                    byte[] reply;
                    do
                    {
                        reply = await Frame(stream, token);
                        advertisedSecondPiece |= reply is [4, 0, 0, 0, 1];
                    }
                    while (reply is [4, _, _, _, _]);
                    Check(advertisedSecondPiece && reply is [1], "First route advertises a piece received on the second route");
                    await Send(stream, [6, 0, 0, 0, 0, 0, 0, 0, 5, 0, 0, 0, 12], token);
                    await Send(stream, [6, 0, 0, 0, 1, 0, 0, 0, 5, 0, 0, 0, 12], token);
                    do { reply = await Frame(stream, token); } while (reply is [4, _, _, _, _]);
                    Check(reply.Length == 21 && reply[0] == 7 && reply[4] == 1 &&
                        reply.AsSpan(9).SequenceEqual(content.AsSpan(Piece + 5, 12)),
                        "While leeching, route A returns data verified by route B and withholds unfinished data");
                }
                await Send(stream, [7, .. frame.AsSpan(1, 8), .. content.AsSpan(index * Piece, Piece)], token);
            }
        }
    }

    private static async Task CheckIncomingSeed(byte[] metadata, byte[] info, string path, byte[] content, byte index, CancellationToken token)
    {
        using var listener = Listener();
        int sent = 0;
        var mock = RequestSeedPiece(listener, info, content, index, token);
        using var transport = await Transport.Open(new Profile("fixture", "fixture", "socks5", $"socks5://127.0.0.1:{Port(listener)}"),
            "", new Dictionary<string, string>(), token);
        await using var binding = await transport.BindTorrentPeer(IPAddress.Parse("8.8.8.8"), token);
        Check(binding?.PublicEndPoint.Port == 20000, "BIND returns only the expected exit and forwarded port");
        var stream = await binding!.Accept(token);
        using var pacer = new DownloadPacer();
        await new Torrent.SeedSource(metadata).ServeVerifiedPeer(stream, path, new byte[20], pacer, size => sent += size, token);
        await mock;
        Check(sent == 12, "Only the requested verified bytes were uploaded");
    }

    private static async Task CheckRepeatedIncoming(byte[] info, string path, byte[] content, CancellationToken token)
    {
        using var listener = Listener();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var pacer = new DownloadPacer();
        using var transport = await Transport.Open(new Profile("fixture", "fixture", "socks5", $"socks5://127.0.0.1:{Port(listener)}"),
            "", new Dictionary<string, string>(), token);
        var source = new Torrent.SeedSource([.. "d4:info"u8, .. info, (byte)'e']);
        int sent = 0;
        var delivered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var confirmations = new System.Collections.Concurrent.ConcurrentQueue<int>();
        var first = RequestSeedPiece(listener, info, content, 0, token, invalid: true);
        var seed = source.Run(transport, IPAddress.Parse("8.8.8.8"), path,
            new TorrentDiscoveryPolicy(Dht: false, IncomingPeers: true, PeerExchange: true), 1, pacer,
            (_, _) => { }, bytes =>
            {
                if (Interlocked.Add(ref sent, bytes) >= 24) delivered.TrySetResult();
            }, stop.Token, incomingConfirmed: confirmations.Enqueue);
        try
        {
            await first;
            Check(confirmations.IsEmpty, "A bound socket with an invalid BitTorrent handshake is not counted");
            await RequestSeedPiece(listener, info, content, 0, token, pex: true);
            await RequestSeedPiece(listener, info, content, 3, token, pex: true);
            await delivered.Task.WaitAsync(token);
            Check(Volatile.Read(ref sent) == 24, "The same seed route opens a fresh BIND subscription after a peer leaves");
            Check(confirmations.SequenceEqual(new[] { 20000, 20000 }), "Each verified incoming handshake identifies its listening port");
        }
        finally
        {
            stop.Cancel();
            try { await seed; }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
        }
    }

    private static async Task RequestSeedPiece(TcpListener listener, byte[] info, byte[] content, byte index, CancellationToken token,
        bool pex = false, bool invalid = false)
    {
        using var client = await listener.AcceptTcpClientAsync(token);
        using var wire = client.GetStream();
        var greeting = new byte[3];
        await wire.ReadExactlyAsync(greeting, token);
        await wire.WriteAsync(new byte[] { 5, 0 }, token);
        var request = new byte[10];
        await wire.ReadExactlyAsync(request, token);
        Check(request[1] == 2, "SOCKS5 BIND command");
        await wire.WriteAsync(new byte[] { 5, 0, 0, 1, 8, 8, 8, 8, 78, 32 }, token);
        await wire.WriteAsync(new byte[] { 5, 0, 0, 1, 1, 1, 1, 1, 78, 33 }, token);
        byte[] handshake = [19, .. "BitTorrent protocol"u8, .. new byte[8], .. SHA1.HashData(info), .. Enumerable.Repeat((byte)1, 20)];
        if (pex) handshake[25] = 0x10;
        if (invalid) handshake[28] ^= 255;
        await wire.WriteAsync(handshake, token);
        if (invalid)
        {
            Check(await wire.ReadAsync(new byte[1], token) == 0, "Seeder closes a wrong-infohash connection");
            return;
        }
        await wire.ReadExactlyAsync(handshake, token);
        Check(((handshake[25] & 0x10) != 0) == pex, "The seed handshake advertises extensions only with PEX enabled");
        Check((await Frame(wire, token)) is [5, 0xf0], "Seeder announces the verified pieces");
        if (pex)
        {
            Check(Torrent.PeerExchangeExtension(await Frame(wire, token)) == 2, "Seeder advertises an incoming PEX message ID");
            await Send(wire, [20, 0, .. "d1:md6:ut_pexi7eee"u8], token);
            await Send(wire, Torrent.EncodePeerExchange(2, [], []), token);
        }
        await Send(wire, [2], token);
        Check((await Frame(wire, token)) is [1], "Seeder unchokes the requesting peer");
        await Send(wire, [6, 0, 0, 0, index, 0, 0, 0, 5, 0, 0, 0, 12], token);
        var block = await Frame(wire, token);
        Check(block[0] == 7 && block.AsSpan(9).SequenceEqual(content.AsSpan(index * Piece + 5, 12)),
            "Each seed connection reads the verified shared file");
        await Send(wire, [3], token);
    }

    private static TcpListener Listener()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return listener;
    }
    private static int Port(TcpListener listener) => ((IPEndPoint)listener.LocalEndpoint).Port;
    private static async Task<byte[]> Frame(Stream stream, CancellationToken token)
    {
        var header = new byte[4];
        await stream.ReadExactlyAsync(header, token);
        var body = new byte[BinaryPrimitives.ReadInt32BigEndian(header)];
        await stream.ReadExactlyAsync(body, token);
        return body;
    }
    private static async Task Send(Stream stream, byte[] payload, CancellationToken token)
    {
        var bytes = new byte[4 + payload.Length];
        BinaryPrimitives.WriteInt32BigEndian(bytes, payload.Length);
        payload.CopyTo(bytes, 4);
        await stream.WriteAsync(bytes, token);
    }
    private static void Check(bool ok, string label)
    {
        if (!ok) throw new InvalidOperationException(label);
    }
}
