using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using MultiTunnelDL.Core;

internal static class TorrentSelectionChecks
{
    private const int PieceSize = 16384;

    public static async Task Run(string root, bool udpTracker = false)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var token = timeout.Token;
        using var peer = new TcpListener(IPAddress.Loopback, 0);
        using var tracker = udpTracker ? null : new TcpListener(IPAddress.Loopback, 0);
        using var datagrams = udpTracker ? new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)) : null;
        peer.Start();
        tracker?.Start();
        var content = Enumerable.Range(0, 4 * PieceSize + 90).Select(index => (byte)(index % 251)).ToArray();
        var hashes = content.Chunk(PieceSize).SelectMany(chunk => SHA1.HashData(chunk)).ToArray();
        var trackerAddress = tracker?.LocalEndpoint ?? datagrams!.Client.LocalEndPoint;
        string url = udpTracker ? $"udp://{trackerAddress}/" : $"http://{trackerAddress}/announce";
        byte[] metadata =
        [
            .. Encoding.ASCII.GetBytes($"d8:announce{url.Length}:{url}4:infod5:filesl" +
                $"d6:lengthi200e4:pathl5:a.bineed6:lengthi{3 * PieceSize - 300}e4:pathl5:b.binee" +
                $"d6:lengthi{PieceSize + 190}e4:pathl5:c.bineed6:lengthi0e4:pathl8:zero.binee" +
                $"e4:name7:fixture12:piece lengthi{PieceSize}e6:pieces{hashes.Length}:"),
            .. hashes, .. "7:privatei1eee"u8
        ];
        using var transport = await Transport.Open(null, "", new Dictionary<string, string>(), token);
        var list = Torrent.LocalMetadata(metadata).FileList;
        var filename = Path.Combine(root, "check.torrent");
        await File.WriteAllBytesAsync(filename, metadata, token);
        await using var engine = new Engine(false, allowLocalTestProxy: true);
        var draft = (await engine.PrepareDownloads([new(filename, Local: true)], token)).Single();
        Check(draft.LocalTorrentFiles()!.InfoHash == list.InfoHash, "Local metadata identity is shared");
        draft.SelectTorrentFiles(list, [0, 2, 3]);
        Check(draft.SelectedTorrentFiles(list).SequenceEqual([0, 2, 3]), "Selected entries are preserved");
        engine.QueuePreparedDownloads([draft], [null], new(StartPaused: true));
        Check(Storage.Read().Jobs.Last().TorrentSelection is { } selected && selected.Indices.SequenceEqual([0, 2, 3]),
            "Selection persists before start");

        var trackerTask = ReplyTracker();
        var peerTask = SendPieces(peer, content, token);
        var folder = Path.Combine(root, "selected-torrent");
        (long Bytes, long Total) progress = default;
        using var pacer = new DownloadPacer();
        pacer.Set(64);
        var timing = System.Diagnostics.Stopwatch.StartNew();
        var name = await Torrent.Save(transport, "unused", metadata, folder, (bytes, total) => progress = (bytes, total),
            token, selection: new(list.InfoHash, [0, 2, 3]), pacer: pacer);
        Check(timing.ElapsedMilliseconds >= 700, "BitTorrent accounts for every requested block, including shared piece boundaries");
        await trackerTask;
        Check((await peerTask).SequenceEqual([0, 2, 3, 4]), "Unneeded piece 1 was never requested");
        Check(name == "fixture" && progress == (PieceSize + 390L, PieceSize + 390L), "Counters use only selected bytes");
        Check(File.ReadAllBytes(Path.Combine(folder, "a.bin")).SequenceEqual(content.Take(200)), "Leading boundary bytes");
        Check(File.ReadAllBytes(Path.Combine(folder, "c.bin")).SequenceEqual(content.Skip(3 * PieceSize - 100)), "Trailing boundary bytes");
        Check(!File.Exists(Path.Combine(folder, "b.bin")) && new FileInfo(Path.Combine(folder, "zero.bin")).Length == 0,
            "Skipped file is absent and empty selection entry is present");

        var damaged = await File.ReadAllBytesAsync(Path.Combine(folder, "c.bin"), token);
        damaged[120] ^= 0x80; // Piece 3 is selected in full. Piece 4 stays intact.
        await File.WriteAllBytesAsync(Path.Combine(folder, "c.bin"), damaged, token);
        trackerTask = ReplyTracker();
        peerTask = SendPieces(peer, content, token);
        await Torrent.Save(transport, "unused", metadata, folder, (_, _) => { }, token,
            selection: new(list.InfoHash, [0, 2, 3]));
        await trackerTask;
        Check((await peerTask).SequenceEqual([0, 2, 3]), "Only unverifiable boundaries and the damaged piece are fetched");
        Check(File.ReadAllBytes(Path.Combine(folder, "c.bin")).SequenceEqual(content.Skip(3 * PieceSize - 100)),
            "The resumed selected file matches the original");
        Console.WriteLine($"Torrent selection and verified resume passed with a local {(udpTracker ? "UDP" : "HTTP")} tracker.");
        if (!udpTracker)
        {
            await RunTrackerRetry();
            await RunPeerExchange(root);
        }

        Task ReplyTracker()
        {
            int peerPort = ((IPEndPoint)peer.LocalEndpoint).Port;
            return tracker is not null ? SendTracker(tracker, peerPort, token) : SendUdpTracker(datagrams!, peerPort, token);
        }
    }

    private static async Task RunTrackerRetry()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var token = timeout.Token;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        Uri tracker = new($"http://{listener.LocalEndpoint}/announce");
        using var route = await Transport.Open(null, "", new Dictionary<string, string>(), token);
        using var alternate = await Transport.Open(null, "", new Dictionary<string, string>(), token);
        var context = new Torrent.TrackerContext(route, new byte[20], 1, [tracker], new byte[20], token);
        var rejecting = ReplyWithWait();
        var first = await Torrent.Reannounce(context, tracker, 0, false, token);
        await rejecting;
        var second = await Torrent.Reannounce(context, tracker, 0, false, token);
        Check(first.Attempted && first.HttpStatus == 429 && first.ServerRetryAt > DateTimeOffset.UtcNow &&
            !second.Attempted && second.ServerRetryAt == first.ServerRetryAt && !listener.Pending(),
            "A valid Retry-After suppresses the next HTTP request on the same transport.");
        var responding = SendTracker(listener, 50122, token);
        var third = await Torrent.Reannounce(context with { Transport = alternate }, tracker, 0, false, token);
        await responding;
        Check(third.Attempted && third.Peers == 1 && third.ServerRetryAt is null,
            "A different transport has independent tracker retry state.");

        async Task ReplyWithWait()
        {
            using var connection = await listener.AcceptTcpClientAsync(token);
            using var stream = connection.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
            while (await reader.ReadLineAsync(token) is { Length: > 0 }) { }
            await stream.WriteAsync("HTTP/1.1 429 Too Many Requests\r\nRetry-After: 120\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(), token);
        }
    }

    internal static async Task RunPeerExchange(string root, bool socks = false)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var token = timeout.Token;
        using var proxy = new TcpListener(IPAddress.Loopback, 0);
        proxy.Start();
        string protocol = socks ? "socks5" : "http";
        using var transport = await Transport.Open(
            new Profile("pex-test", "PEX fixture", protocol, $"{protocol}://{proxy.LocalEndpoint}"),
            "", new Dictionary<string, string>(), token);
        const string tracker = "http://tracker.example.test/announce";
        const int port = 50122;
        byte[] source = Enumerable.Range(0, PieceSize * 2).Select(index => (byte)(index % 253)).ToArray();
        byte[] hashes = [.. SHA1.HashData(source.AsSpan(0, PieceSize)), .. SHA1.HashData(source.AsSpan(PieceSize))];
        byte[] meta = [.. Encoding.ASCII.GetBytes($"d8:announce{tracker.Length}:{tracker}4:infod6:lengthi{source.Length}e4:name3:pex" +
            $"12:piece lengthi{PieceSize}e6:pieces40:"), .. hashes, .. "ee"u8];
        var responding = Serve();
        var output = Path.Combine(root, "torrent-pex");
        await Torrent.Save(transport, "unused", meta, output, (_, _) => { }, token,
            discovery: new(Dht: false, PeerExchange: true));
        await responding;
        Check(File.ReadAllBytes(output).SequenceEqual(source), "PEX-only second peer contributes its verified piece");
        Console.WriteLine($"PEX adds a verified peer on the same {protocol} proxy route in a local BitTorrent transfer.");

        async Task Serve()
        {
            using (var trackerClient = await proxy.AcceptTcpClientAsync(token))
            {
                var stream = trackerClient.GetStream();
                if (socks) await SocksConnect(stream, "tracker.example.test", 80);
                string target = socks ? "/announce" : tracker;
                Check((await Headers(stream)).StartsWith($"GET {target}?", StringComparison.Ordinal), "Tracker uses the protected route");
                byte[] body = [.. "d5:peers6:"u8, 8, 8, 8, 8, (byte)(port >> 8), (byte)(port & 255), (byte)'e'];
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n"), token);
                await stream.WriteAsync(body, token);
            }
            await ServePeer("8.8.8.8", 0);
            await ServePeer("9.9.9.9", 1);
        }

        async Task ServePeer(string address, int piece)
        {
            using var client = await proxy.AcceptTcpClientAsync(token);
            var stream = client.GetStream();
            if (socks) await SocksConnect(stream, address, port);
            else
            {
                Check((await Headers(stream)).StartsWith($"CONNECT {address}:{port} ", StringComparison.Ordinal),
                    "The peer was reached through the same HTTP proxy.");
                await stream.WriteAsync("HTTP/1.1 200 Connection established\r\n\r\n"u8.ToArray(), token);
            }
            byte[] handshake = new byte[68];
            await stream.ReadExactlyAsync(handshake, token);
            Check((handshake[25] & 16) != 0, "Public peer announces the extension protocol.");
            handshake[25] = 16;
            SetFixturePeerId(handshake, (uint)piece);
            await stream.WriteAsync(handshake, token);
            byte[] extension = [20, 0, .. "d1:md6:ut_pexi2eee"u8];
            Check((await ReadFrame(stream)).AsSpan().SequenceEqual(extension),
                "Peer sends the PEX extension identifier.");
            Check((await ReadFrame(stream)) is [2], "Peer declares interest.");
            await WriteFrame(stream, extension);
            await WriteFrame(stream, [5, (byte)(piece == 0 ? 0x80 : 0x40)]);
            if (piece == 0)
                await WriteFrame(stream, [20, 2, .. "d5:added6:"u8, 9, 9, 9, 9, (byte)(port >> 8), (byte)(port & 255), (byte)'e']);
            await WriteFrame(stream, [1]);
            var request = await ReadFrame(stream);
            Check(request.Length == 13 && request[0] == 6 && BinaryPrimitives.ReadInt32BigEndian(request.AsSpan(1)) == piece,
                "The peer is asked only for its piece.");
            await WriteFrame(stream, [7, .. request.AsSpan(1, 8), .. source.AsSpan(piece * PieceSize, PieceSize)]);
        }

        async Task SocksConnect(NetworkStream stream, string host, int expectedPort)
        {
            byte[] hello = new byte[3];
            await stream.ReadExactlyAsync(hello, token);
            Check(hello is [5, 1, 0], "SOCKS5 negotiates an unauthenticated test connection.");
            await stream.WriteAsync(new byte[] { 5, 0 }, token);
            var command = new byte[4];
            await stream.ReadExactlyAsync(command, token);
            Check(command is [5, 1, 0, 1 or 3], "SOCKS5 requests CONNECT with an IPv4 address or hostname.");
            bool domain = command[3] == 3;
            var length = new byte[1];
            if (domain) await stream.ReadExactlyAsync(length, token);
            var target = new byte[domain ? length[0] : 4];
            await stream.ReadExactlyAsync(target, token);
            var endpointPort = new byte[2];
            await stream.ReadExactlyAsync(endpointPort, token);
            string actualHost = domain ? Encoding.ASCII.GetString(target) : new IPAddress(target).ToString();
            Check(actualHost == host && BinaryPrimitives.ReadUInt16BigEndian(endpointPort) == expectedPort,
                "Tracker and peers use the requested SOCKS5 destinations.");
            await stream.WriteAsync(new byte[] { 5, 0, 0, 1, 127, 0, 0, 1, 0, 0 }, token);
        }

        async Task<string> Headers(NetworkStream stream)
        {
            using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
            var first = await reader.ReadLineAsync(token) ?? "";
            while (await reader.ReadLineAsync(token) is { Length: > 0 }) { }
            return first;
        }

        async Task<byte[]> ReadFrame(NetworkStream stream)
        {
            byte[] prefix = new byte[4];
            await stream.ReadExactlyAsync(prefix, token);
            int length = BinaryPrimitives.ReadInt32BigEndian(prefix);
            Check(length is > 0 and <= 256, "Fixture peer reads a small client frame.");
            byte[] frame = new byte[length];
            await stream.ReadExactlyAsync(frame, token);
            return frame;
        }

        async Task WriteFrame(NetworkStream stream, byte[] payload)
        {
            byte[] prefix = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(prefix, payload.Length);
            await stream.WriteAsync(prefix, token);
            await stream.WriteAsync(payload, token);
        }
    }

    private static async Task SendUdpTracker(UdpClient tracker, int peerPort, CancellationToken token)
    {
        const ulong connectionId = 0x0918273645546372;
        var connect = await tracker.ReceiveAsync(token);
        Check(connect.Buffer.Length == 16 && BinaryPrimitives.ReadUInt64BigEndian(connect.Buffer) == 0x41727101980 &&
            BinaryPrimitives.ReadUInt32BigEndian(connect.Buffer.AsSpan(8)) == 0, "UDP tracker receives CONNECT.");
        var connected = new byte[16];
        connect.Buffer.AsSpan(12, 4).CopyTo(connected.AsSpan(4));
        BinaryPrimitives.WriteUInt64BigEndian(connected.AsSpan(8), connectionId);
        await tracker.SendAsync(connected, connect.RemoteEndPoint, token);

        var announce = await tracker.ReceiveAsync(token);
        Check(announce.RemoteEndPoint.Equals(connect.RemoteEndPoint) && announce.Buffer.Length == 98 &&
            BinaryPrimitives.ReadUInt64BigEndian(announce.Buffer) == connectionId &&
            BinaryPrimitives.ReadUInt32BigEndian(announce.Buffer.AsSpan(8)) == 1, "UDP tracker receives the correlated ANNOUNCE.");
        var reply = new byte[26];
        BinaryPrimitives.WriteUInt32BigEndian(reply, 1);
        announce.Buffer.AsSpan(12, 4).CopyTo(reply.AsSpan(4));
        BinaryPrimitives.WriteUInt32BigEndian(reply.AsSpan(8), 60);
        BinaryPrimitives.WriteUInt32BigEndian(reply.AsSpan(16), 1);
        IPAddress.Loopback.GetAddressBytes().CopyTo(reply, 20);
        BinaryPrimitives.WriteUInt16BigEndian(reply.AsSpan(24), checked((ushort)peerPort));
        await tracker.SendAsync(reply, announce.RemoteEndPoint, token);
    }

    internal static async Task RunUbuntuHandoff(string root, string torrentPath, string piecesPath)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var token = timeout.Token;
        using var stopDownload = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var firstPeer = new TcpListener(IPAddress.Loopback, 0);
        using var secondPeer = new TcpListener(IPAddress.Loopback, 0);
        using var firstTracker = new TcpListener(IPAddress.Loopback, 0);
        using var nextTracker = new TcpListener(IPAddress.Loopback, 0);
        foreach (var server in new[] { firstPeer, secondPeer, firstTracker, nextTracker }) server.Start();
        int Port(TcpListener listener) => ((IPEndPoint)listener.LocalEndpoint).Port;
        Uri Address(TcpListener listener) => new($"http://127.0.0.1:{Port(listener)}/announce");
        var metadata = await File.ReadAllBytesAsync(torrentPath, token);
        var body = await File.ReadAllBytesAsync(piecesPath, token);
        var info = Bencode.Parse(metadata).Map["info"];
        int pieceSize = checked((int)info.Map["piece length"].Number);
        byte[] hash = SHA1.HashData(metadata.AsSpan(info.Start, info.End - info.Start));
        Check(body.Length == 2 * pieceSize, "Exactly two real Ubuntu pieces are available");
        var pieceHashes = info.Map["pieces"].Bytes;
        Check(SHA1.HashData(body.AsSpan(0, pieceSize)).AsSpan().SequenceEqual(pieceHashes.Span[..20]) &&
            SHA1.HashData(body.AsSpan(pieceSize)).AsSpan().SequenceEqual(pieceHashes.Span[20..40]), "Authentic Ubuntu payload");

        using var transport = await Transport.Open(null, "", new Dictionary<string, string>(), token);
        var session = new Torrent.TrackerSession();
        var receivedFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var originalReply = SendTracker(firstTracker, Port(firstPeer), token);
        var reannounceReply = SendTracker(nextTracker, Port(secondPeer), token,
            request => Check(request.Contains($"downloaded={pieceSize}") && !request.Contains("event=started"), "Real reannounce carries transfer counters"));
        var first = SendPieces(firstPeer, body, token, pieceSize, hash, lastPiece: 0, beforeClose: releaseFirst.Task);
        var second = SendPieces(secondPeer, body, token, pieceSize, hash, lastPiece: 1);
        var output = Path.Combine(root, "ubuntu-verified-prefix.bin");
        var transfer = Torrent.Save(transport, "unused", metadata, output, (received, _) =>
        {
            if (received == pieceSize) receivedFirst.TrySetResult();
            if (received == body.Length) stopDownload.Cancel();
        }, stopDownload.Token, discovery: new(Dht: false), trackerSession: session, trackerOverride: [Address(firstTracker)]);
        await receivedFirst.Task.WaitAsync(token);
        Check(!second.IsCompleted && session.Activity().VerifiedBytesFromNewPeers == 0, "Second peer was absent from the first tracker response");
        var announced = await Torrent.Reannounce(session.Current!, Address(nextTracker), pieceSize, true, token, session.NewPeers);
        Check(announced.Peers == 1, "New tracker returned exactly one endpoint");
        releaseFirst.TrySetResult();
        try { await transfer; }
        catch (OperationCanceledException) when (stopDownload.IsCancellationRequested && !token.IsCancellationRequested) { }
        var firstRequests = await first;
        var nextRequests = await second;
        await originalReply;
        await reannounceReply;
        var activity = session.Activity();
        Check(firstRequests.Length > 0 && firstRequests.All(piece => piece == 0) &&
            nextRequests.Length > 0 && nextRequests.All(piece => piece == 1) &&
            activity == new TorrentTrackerActivity(1, 1, pieceSize), "New peer delivered piece 1 after the first peer closed");
        Check((await File.ReadAllBytesAsync(output, token)).SequenceEqual(body), "The verified Ubuntu prefix was written without restarting the torrent");
        Console.WriteLine($"Ubuntu torrent {Convert.ToHexString(hash)}: verified {pieceSize} bytes from the original peer and {pieceSize} bytes from the new peer.");
    }

    private static async Task SendTracker(TcpListener listener, int peerPort, CancellationToken token, Action<string>? inspect = null)
    {
        using var client = await listener.AcceptTcpClientAsync(token);
        using var stream = client.GetStream();
        using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
        if (await reader.ReadLineAsync(token) is string request) inspect?.Invoke(request);
        while (await reader.ReadLineAsync(token) is { Length: > 0 }) { }
        byte[] body = [.. "d5:peers6:"u8, 127, 0, 0, 1, (byte)(peerPort >> 8), (byte)peerPort, (byte)'e'];
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n"), token);
        await stream.WriteAsync(body, token);
    }

    private static async Task<int[]> SendPieces(TcpListener peer, byte[] source, CancellationToken token, int pieceSize = PieceSize,
        byte[]? expectedHash = null, bool checkPipeline = false, int? lastPiece = null, Task? beforeClose = null)
    {
        using var client = await peer.AcceptTcpClientAsync(token);
        using var stream = client.GetStream();
        var handshake = new byte[68];
        await stream.ReadExactlyAsync(handshake, token);
        if (expectedHash is not null) Check(handshake.AsSpan(28, 20).SequenceEqual(expectedHash), "Tracker and peer use the chosen info hash");
        SetFixturePeerId(handshake, (uint)((IPEndPoint)peer.LocalEndpoint).Port);
        await stream.WriteAsync(handshake, token);
        await WriteFrame([1]);
        List<int> seen = [];
        var prefix = new byte[4];
        while (await ReadFrame() is { } frame)
        {
            if (frame.Length != 13 || frame[0] != 6) continue;
            if (lastPiece is int maximum && BinaryPrimitives.ReadInt32BigEndian(frame.AsSpan(1)) > maximum)
            {
                if (beforeClose is not null) await beforeClose.WaitAsync(token);
                break;
            }
            if (checkPipeline)
            {
                checkPipeline = false;
                var second = await ReadFrame();
                Check(second is { Length: 13 } && second[0] == 6 && second.AsSpan(1, 4).SequenceEqual(frame.AsSpan(1, 4)) &&
                    BinaryPrimitives.ReadInt32BigEndian(second.AsSpan(5)) == 16384, "Second block requested before first response");
                await Reply(second!);
            }
            await Reply(frame);
        }
        return [.. seen];

        async Task<byte[]?> ReadFrame()
        {
            if (await stream.ReadAsync(prefix.AsMemory(0, 1), token) != 1) return null;
            await stream.ReadExactlyAsync(prefix.AsMemory(1), token);
            var frame = new byte[BinaryPrimitives.ReadInt32BigEndian(prefix)];
            await stream.ReadExactlyAsync(frame, token);
            return frame;
        }

        async Task Reply(byte[] frame)
        {
            int piece = BinaryPrimitives.ReadInt32BigEndian(frame.AsSpan(1));
            int offset = BinaryPrimitives.ReadInt32BigEndian(frame.AsSpan(5));
            int length = BinaryPrimitives.ReadInt32BigEndian(frame.AsSpan(9));
            seen.Add(piece);
            var reply = new byte[9 + length];
            reply[0] = 7;
            frame.AsSpan(1, 8).CopyTo(reply.AsSpan(1));
            source.AsSpan(piece * pieceSize + offset, length).CopyTo(reply.AsSpan(9));
            await WriteFrame(reply);
        }

        async Task WriteFrame(byte[] data)
        {
            var size = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(size, data.Length);
            await stream.WriteAsync(size, token);
            await stream.WriteAsync(data, token);
        }
    }

    internal static async Task RunV2(string root)
    {
        const int size = 32768;
        var head = "onefile"u8.ToArray();
        var data = Enumerable.Range(0, size * 2 + 97).Select(value => (byte)(value % 227)).ToArray();
        var pieces = data.Chunk(size).Select(chunk => SHA256.HashData([
            .. SHA256.HashData(chunk.AsSpan(0, Math.Min(16384, chunk.Length))),
            .. (chunk.Length > 16384 ? SHA256.HashData(chunk.AsSpan(16384)) : new byte[32])
        ])).ToArray();
        var emptyPiece = SHA256.HashData(new byte[64]);
        var branch1 = SHA256.HashData([.. pieces[0], .. pieces[1]]);
        var branch2 = SHA256.HashData([.. pieces[2], .. emptyPiece]);
        var hashRoot = SHA256.HashData([.. branch1, .. branch2]);
        var virtualFile = new byte[size + data.Length];
        head.CopyTo(virtualFile, 0);
        data.CopyTo(virtualFile, size);
        byte[] tree = [.. "d5:a.bind0:d6:lengthi7e11:pieces root32:"u8, .. SHA256.HashData(head), .. "ee5:z.bind0:d6:lengthi65633e11:pieces root32:"u8,
            .. hashRoot, .. "eee"u8];
        byte[] smallInfo = [.. "d9:file tree"u8, .. "d5:a.bind0:d6:lengthi7e11:pieces root32:"u8,
            .. SHA256.HashData(head), .. "eee12:meta versioni2e4:name5:local12:piece lengthi32768ee"u8];
        byte[] smallMetainfo = Torrent.WrapPeerMetainfo(smallInfo, [], Bencode.Parse("de"u8.ToArray()));
        Check(Bencode.Parse(smallMetainfo).Map["piece layers"].Map.Count == 0 &&
            Torrent.LocalMetadata(smallMetainfo, true).FileList.InfoHash == Convert.ToHexString(SHA256.HashData(smallInfo)),
            "A single-piece v2 magnet can be read again from its cached empty piece layer dictionary.");

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(14));
        using var transport = await Transport.Open(null, "", new Dictionary<string, string>(), timeout.Token);
        foreach (bool hybrid in new[] { false, true })
        {
            using var peer = new TcpListener(IPAddress.Loopback, 0);
            using var tracker = new TcpListener(IPAddress.Loopback, 0);
            peer.Start();
            tracker.Start();
            string url = $"http://127.0.0.1:{((IPEndPoint)tracker.LocalEndpoint).Port}/announce";
            byte[] legacy = hybrid ? [.. Encoding.ASCII.GetBytes("5:filesld6:lengthi7e4:pathl5:a.bineed4:attr1:p6:lengthi32761e4:pathl4:.pad5:32761eed6:lengthi65633e4:pathl5:z.bineee")] : [];
            byte[] legacyHashes = hybrid ? [.. "6:pieces80:"u8, .. virtualFile.Chunk(size).SelectMany(chunk => SHA1.HashData(chunk))] : [];
            byte[] info = [.. "d9:file tree"u8, .. tree, .. legacy,
                .. "12:meta versioni2e4:name5:local12:piece lengthi32768e"u8, .. legacyHashes, .. "7:privatei1ee"u8];
            byte[] metadata = [.. Encoding.ASCII.GetBytes($"d8:announce{url.Length}:{url}4:info"), .. info,
                .. "12:piece layersd32:"u8, .. hashRoot, .. "96:"u8, .. pieces.SelectMany(hash => hash), .. "ee"u8];
            var list = Torrent.LocalMetadata(metadata).FileList;
            Check(list.Files.Select(file => file.Path).SequenceEqual(["a.bin", "z.bin"]), "Hybrid padding is absent from the file list");
            var expected = hybrid ? SHA1.HashData(info) : SHA256.HashData(info)[..20];
            var trackerTask = SendTracker(tracker, ((IPEndPoint)peer.LocalEndpoint).Port, timeout.Token);
            var peerTask = SendPieces(peer, virtualFile, timeout.Token, size, expected, checkPipeline: true);
            var output = Path.Combine(root, hybrid ? "torrent-hybrid-selection" : "torrent-v2-selection");
            await Torrent.Save(transport, "unused", metadata, output, (_, _) => { }, timeout.Token, selection: new(list.InfoHash, [1]));
            await trackerTask;
            Check((await peerTask).SequenceEqual([1, 1, 2, 2, 3]), "Only selected file pieces crossed the encrypted-route interface");
            Check(File.ReadAllBytes(Path.Combine(output, "z.bin")).SequenceEqual(data) && !File.Exists(Path.Combine(output, "a.bin")),
                "BitTorrent-v2 and hybrid output matched the selected fixture");
            metadata[^3] ^= 1;
            try { _ = Torrent.LocalMetadata(metadata); throw new InvalidOperationException("Invalid SHA-256 layer accepted."); }
            catch (FormatException) { }
            if (!hybrid)
            {
                var magnet = "magnet:?xt=urn:btmh:1220" + Convert.ToHexString(SHA256.HashData(info)) +
                    "&tr=" + Uri.EscapeDataString(url);
                var discovery = SendTracker(tracker, ((IPEndPoint)peer.LocalEndpoint).Port, timeout.Token);
                var peerFlow = Task.Run(async () =>
                {
                    await SendV2Metadata(peer, info, hashRoot, pieces, emptyPiece, expected, timeout.Token);
                    return await SendPieces(peer, virtualFile, timeout.Token, size, expected);
                });
                var target = Path.Combine(root, "torrent-v2-magnet-selection");
                byte[]? savedMetadata = null;
                bool seedable = true;
                TorrentMetainfoReceipt? metainfo = null;
                await Torrent.Save(transport, magnet, null, target, (_, _) => { }, timeout.Token, selection: new(list.InfoHash, [1]),
                    metainfoReceived: (bytes, canSeed) => (savedMetadata, seedable) = (bytes, canSeed),
                    observations: new(_ => {}, _ => {}, _ => {}, _ => {}, Metainfo: observed => metainfo = observed));
                await discovery;
                Check((await peerFlow).SequenceEqual([1, 1, 2, 2, 3]) && File.ReadAllBytes(Path.Combine(target, "z.bin")).SequenceEqual(data),
                    "BTMH bootstrapped metadata and SHA-256 piece layers through the peer");
                Check(savedMetadata is not null && Torrent.LocalMetadata(savedMetadata, true).FileList.InfoHash == list.InfoHash &&
                    !seedable && !new Torrent.SeedSource(savedMetadata, true).Public,
                    "Saved magnet metainfo keeps the original hash, piece layers, and private flag");
                Check(metainfo is { SourceKind: "peer", V2: true, Private: true, CheckedPieceLayers: 1 } &&
                    metainfo.Source == peer.LocalEndpoint.ToString() && metainfo.InfoBytes == info.Length &&
                    metainfo.InfoHash == list.InfoHash && metainfo.ExpectedMagnetHash == list.InfoHash &&
                    metainfo.MetainfoBytes == savedMetadata!.Length &&
                    metainfo.MetainfoSha256 == Convert.ToHexString(SHA256.HashData(savedMetadata)),
                    "Verified torrent metainfo records the exact peer, full hash, and checked layer");
            }
        }
        Console.WriteLine("Native BitTorrent v2, BTMH magnet, hybrid selection, padding and corrupted Merkle layers verified.");
    }

    private static void SetFixturePeerId(byte[] handshake, uint number)
    {
        var peerId = handshake.AsSpan(48, 20);
        "-MTTEST-PEER0000"u8.CopyTo(peerId);
        BinaryPrimitives.WriteUInt32BigEndian(peerId[16..], number);
    }

    private static async Task SendV2Metadata(TcpListener listener, byte[] info, byte[] root, byte[][] hashes, byte[] empty,
        byte[] wireHash, CancellationToken token)
    {
        using var client = await listener.AcceptTcpClientAsync(token);
        using var stream = client.GetStream();
        var greeting = new byte[68];
        await stream.ReadExactlyAsync(greeting, token);
        Check(greeting.AsSpan(28, 20).SequenceEqual(wireHash), "BTMH wire handshake uses truncated SHA-256");
        SetFixturePeerId(greeting, (uint)((IPEndPoint)listener.LocalEndpoint).Port);
        await stream.WriteAsync(greeting, token);
        var extensions = await ReadFrame();
        Check(extensions is [20, 0, ..], "Peer extension greeting supplied");
        await WriteFrame([20, 0, .. Encoding.ASCII.GetBytes($"d1:md11:ut_metadatai3ee13:metadata_sizei{info.Length}ee")]);
        var metadata = await ReadFrame();
        Check(metadata is [20, 3, ..], "Peer chose negotiated BEP 9 extension");
        await WriteFrame([20, 1, .. Encoding.ASCII.GetBytes("d8:msg_typei1e5:piecei0ee"), .. info]);
        var request = await ReadFrame();
        Check(request[0] == 21 && request.AsSpan(1, 32).SequenceEqual(root) &&
              BinaryPrimitives.ReadInt32BigEndian(request.AsSpan(33)) == 1 &&
              BinaryPrimitives.ReadInt32BigEndian(request.AsSpan(41)) == 4, "BEP 52 hash request includes base layer and padded width");
        request[0] = 22;
        await WriteFrame([.. request, .. hashes.SelectMany(hash => hash), .. empty]);

        async Task<byte[]> ReadFrame()
        {
            var header = new byte[4];
            await stream.ReadExactlyAsync(header, token);
            var frame = new byte[BinaryPrimitives.ReadInt32BigEndian(header)];
            await stream.ReadExactlyAsync(frame, token);
            return frame;
        }

        async Task WriteFrame(byte[] body)
        {
            var header = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(header, body.Length);
            await stream.WriteAsync(header, token);
            await stream.WriteAsync(body, token);
        }
    }

    internal static async Task RunWebSeeds(string root)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        var port = ((IPEndPoint)server.LocalEndpoint).Port;
        var data = Enumerable.Range(0, 3 * PieceSize + 19).Select(value => (byte)(value % 191)).ToArray();
        var hashes = data.Chunk(PieceSize).SelectMany(chunk => SHA1.HashData(chunk)).ToArray();
        var broken = $"http://127.0.0.1:{port}/broken/seed.bin";
        var valid = $"http://127.0.0.1:{port}/released/";
        byte[] metadata = [.. Encoding.ASCII.GetBytes($"d4:infod6:lengthi{data.Length}e4:name8:seed.bin12:piece lengthi{PieceSize}e6:pieces{hashes.Length}:"),
            .. hashes, .. Encoding.ASCII.GetBytes($"7:privatei1ee8:url-listl{broken.Length}:{broken}{valid.Length}:{valid}ee")];
        var mirror = Task.Run(async () =>
        {
            foreach (var path in new[] { "/broken/seed.bin", "/released/seed.bin" })
            {
                using var peer = await server.AcceptTcpClientAsync(timeout.Token);
                using var stream = peer.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                Check((await reader.ReadLineAsync(timeout.Token))?.StartsWith("GET " + path + " HTTP/", StringComparison.Ordinal) == true,
                    "Webseed URI path preserved and basename appended to directory");
                bool sawRange = false;
                while (await reader.ReadLineAsync(timeout.Token) is { Length: > 0 } line)
                    sawRange |= line.Equals($"Range: bytes=0-{data.Length - 1}", StringComparison.OrdinalIgnoreCase);
                Check(sawRange, "Webseed coalesced adjacent selected piece ranges");
                byte[] payload = [.. data];
                if (path.StartsWith("/broken", StringComparison.Ordinal)) payload[0] ^= 1;
                var response = Encoding.ASCII.GetBytes($"HTTP/1.1 206 Partial Content\r\nContent-Range: bytes 0-{data.Length - 1}/{data.Length}\r\nContent-Length: {data.Length}\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(response, timeout.Token);
                await stream.WriteAsync(payload, timeout.Token);
            }
        });
        using var transport = await Transport.Open(null, "", new Dictionary<string, string>(), timeout.Token);
        var output = Path.Combine(root, "webseed-fixture");
        var pieces = new List<Torrent.PieceSample>();
        var failures = new List<Torrent.WebSeedFailure>();
        await Torrent.Save(transport, "unused", metadata, output, (_, _) => { }, timeout.Token,
            observations: new(_ => { }, pieces.Add, _ => { }, failures.Add));
        await mirror;
        Check(pieces.Count == 4 && pieces.All(piece => piece.WebSeed?.AbsoluteUri == valid) &&
            failures is [{ InvalidHash: true, Address.AbsoluteUri: var address }] && address == broken,
            "Single route attributes committed pieces to the successful mirror and records the rejected hash");
        Check(Torrent.SourceLabel(new Uri("https://account:secret@fixture.example/private/token?api=secret")) ==
            "https://fixture.example", "Source labels omit credentials, private paths and query parameters");
        Check(File.ReadAllBytes(output).SequenceEqual(data), "Corrupt webseed discarded before data was committed");
        Check((Torrent.Discovery(metadata) & TorrentDiscoveryRoute.WebSeed) != 0, "Webseed-only metadata advertises HTTP routing");
        Console.WriteLine("BEP 19 range coalescing, mirror fallback and piece validation verified using local synthetic data.");
    }

    private static void Check(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException(description);
    }
}
