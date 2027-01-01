using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using MultiTunnelDL.Core;

internal static class Ed2kSharingChecks
{
    internal static async Task Run(string root)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = limit.Token;
        string directory = Path.Combine(root, "ed2k-sharing");
        Directory.CreateDirectory(directory);
        string sharePath = Path.Combine(directory, "fixture.bin");
        string untouched = Path.Combine(directory, "private.txt");
        byte[] bytes = Enumerable.Range(0, 64000).Select(index => (byte)(index % 231)).ToArray();
        await File.WriteAllBytesAsync(sharePath, bytes, token);
        await File.WriteAllTextAsync(untouched, "Unselected file", token);
        Directory.CreateDirectory(Path.Combine(directory, "nested"));
        await File.WriteAllTextAsync(Path.Combine(directory, "nested", "nested.txt"), "Not previewed", token);

        await using var engine = new Engine(false, false, offlineFixture: true);
        Check(Ed2kShareFiles.PreviewFolder(directory).SequenceEqual([sharePath, untouched]) && engine.Ed2kShares().Length == 0,
            "The folder preview lists ordinary direct children without adding shares");
        var share = (await engine.AddEd2kShares([sharePath], token)).Single();
        byte[] digest = Convert.FromHexString(share.Digest);
        Check(share.Size == bytes.Length && Ed2kFile.Parse(share.Link).Digest == share.Digest &&
            engine.Ed2kShareLink(sharePath) == share.Link && Storage.Read().Ed2kShares.SequenceEqual([share]),
            "An explicitly selected file has a verified identity, a link and a persistent inventory entry");

        const string run = "000000000000000000000000000000fa";
        var now = DateTimeOffset.UtcNow;
        var older = new Ed2kUploadReceipt("older", share.Name, share.Digest, share.Size, "server-lowid", "fixture",
            now.AddSeconds(-3), now.AddSeconds(-1), 12, 12, "peer-stopped") { RunId = run };
        var newer = older with { Id = "newer", FinishedAt = now };
        List<Ed2kUploadReceipt> history = [older, newer];
        var query = new Ed2kUploadQuery(Limit: 1, RunId: run, Digest: share.Digest);
        var firstPage = Engine.ReadEd2kUploads(history, query, false);
        history.Add(newer with { Id = "unrelated", RunId = null });
        Check(firstPage is { Total: 2, NextOffset: 1, Revision.Length: 64, Items: [{ Id: "newer" }] } &&
            Engine.ReadEd2kUploads(history, query with { Offset = 1, ExpectedRevision = firstPage.Revision }, false)
            is { Items: [{ Id: "older" }], NextOffset: null }, "An unrelated receipt does not change the selected history pages.");
        history.Add(newer with { Id = "overlap" });
        try
        {
            Engine.ReadEd2kUploads(history, query with { Offset = 1, ExpectedRevision = firstPage.Revision }, false);
            throw new InvalidOperationException("An old upload-history page was accepted after a matching receipt was added.");
        }
        catch (Ed2kUploadHistoryChangedException error) when (error.CurrentRevision != firstPage.Revision) { }

        var checkedShare = await engine.VerifyEd2kShare(sharePath, token);
        Check(checkedShare.Matches && checkedShare.ObservedDigest == share.Digest && checkedShare.ObservedSize == bytes.Length &&
            engine.Ed2kPublicationHistory().Items.Length == 0, "Verification reads the selected bytes without publishing them.");

        try
        {
            await engine.AddEd2kShares([untouched, Path.Combine(directory, "missing.txt")], token);
            throw new InvalidOperationException("A missing file was accepted.");
        }
        catch (IOException) { }
        Check(engine.Ed2kShares().SequenceEqual([share]), "An unsuccessful batch does not add any entries");

        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var endpoint = (IPEndPoint)listener.LocalEndpoint;
        using var transport = await Transport.Open(new Profile("fixture", "fixture", "socks5", $"socks5://{endpoint}"),
            "", new Dictionary<string, string>(), token);
        var revokedQueue = new Ed2kUploadQueue();
        using (var activeShare = revokedQueue.Enqueue(share)!)
        using (var removed = revokedQueue.Enqueue(share with { Name = "withdrawn.bin" })!)
        {
            revokedQueue.RevokeUnshared(new HashSet<Ed2kShare> { share });
            Check(removed.Revoked.Task.IsCompletedSuccessfully && removed.Revoked.Task.Result == "revoked" &&
                revokedQueue.Snapshot().Single().Id == activeShare.Id, "A removed share loses its waiting reservation without releasing a different active share");
        }
        var clock = new QueueClock();
        var expiring = new Ed2kUploadQueue(clock);
        using (var reserved = expiring.Enqueue(share)!)
        using (var expired = expiring.Enqueue(share)!)
        {
            clock.Now = clock.Now.AddMinutes(4);
            using var next = expiring.Enqueue(share with { Name = "next.bin" })!;
            Check(expired.Revoked.Task.Result == "queue-timeout" && !expired.Granted.Task.IsCompleted && next.WaitState.Rank == 1,
                "Expired uploads release waiting space while a transfer is active.");
            expiring.RevokeUnshared(new HashSet<Ed2kShare> { next.Share });
            Check(reserved.Revoked.Task.Result == "revoked" && expiring.Snapshot()[0].Phase == "revoking" && !next.Granted.Task.IsCompleted,
                "Revocation requests cancellation before granting another upload slot.");
            reserved.Dispose();
            Check(next.Granted.Task.IsCompletedSuccessfully, "Only the next unexpired share can use the released slot.");
        }
        var uploadQueue = new Ed2kUploadQueue();
        using (var first = uploadQueue.Enqueue(share)!)
        using (var cancelled = uploadQueue.Enqueue(share)!)
        using (var next = uploadQueue.Enqueue(share)!)
        {
            Check(uploadQueue.Snapshot() is [{ Phase: "verifying", Position: 0 }, { Position: 1 }, { Position: 2 }],
                "The queue shows one checking slot and two distinct pending requests");
            var rankUpdate = next.WaitState;
            Check(!uploadQueue.CancelWaiting(first.Id) && uploadQueue.CancelWaiting(cancelled.Id) &&
                cancelled.Revoked.Task.IsCompletedSuccessfully && !cancelled.Granted.Task.IsCompleted &&
                !uploadQueue.CancelWaiting(cancelled.Id) && cancelled.Revoked.Task.Result == "queue-cancelled" &&
                rankUpdate.Rank == 2 && rankUpdate.Changed.IsCompletedSuccessfully && next.WaitState.Rank == 1,
                "Only the selected waiting reservation is revoked and later positions advance");
            first.Dispose();
            Check(uploadQueue.Snapshot() is [{ Phase: "verifying", Position: 0, GrantedAt: not null } current] &&
                current.Id == next.Id && next.Granted.Task.IsCompletedSuccessfully, "Cancelled requests do not delay the following slot");
        }
        using (var firstPeer = uploadQueue.Enqueue(share, "peer-one").Entry!)
        {
            var duplicate = uploadQueue.Enqueue(share with { Name = "another-file" }, "peer-one");
            using var secondPeer = uploadQueue.Enqueue(share, "peer-two").Entry!;
            Check(duplicate is { Entry: null, Rejection: "queue-duplicate" } && secondPeer.WaitState.Rank == 1,
                "A repeated peer identity may not reserve another slot or displace the next peer.");
            firstPeer.Dispose();
            using var nextRequest = uploadQueue.Enqueue(share, "peer-one").Entry!;
            Check(nextRequest.WaitState.Rank == 1, "An old peer identity can request a new slot after its earlier transfer ends.");
        }
        var peer = UseFixturePeer();
        await using (var binding = await transport.BindTorrentPeer(IPAddress.Parse("9.9.9.9"), token))
        {
            Check(binding?.PublicEndPoint.Port == 20480, "The selected proxy opened an IPv4 SOCKS5 binding");
            var stream = await binding!.Accept(token);
            using var pace = new DownloadPacer();
            int sent = 0;
            List<string?> active = [];
            Ed2kTransfer.UploadReport? receipt = null;
            int handshakes = 0;
            await Ed2kTransfer.Serve(stream, new byte[16], binding.PublicEndPoint.Port, Find, pace,
                active.Add, count => sent += count, token, queue: uploadQueue, receipt: report => receipt = report,
                handshakeVerified: () => handshakes++);
            await peer;
            Check(active.SequenceEqual([share.Name, null]) && sent == bytes.Length &&
                receipt is { Outcome: "peer-stopped" } && receipt.BytesSent == bytes.Length &&
                receipt.UniqueBytesSent == bytes.Length && receipt.QueueId?.Length == 32 && receipt.GrantedAt is not null && receipt.VerifiedAt >= receipt.GrantedAt &&
                handshakes == 1 && uploadQueue.Snapshot().Length == 0,
                "Only selected bytes were uploaded, and the observation describes the complete sent range");
        }
        var withProof = await Ed2kShareFiles.Prepare(sharePath, token, proof => uploadQueue.RememberParts(share, proof));
        Check(withProof == share && uploadQueue.VerifiedParts(share) is { Hashes.Length: 0 }, "A small share has a cached empty eD2k part list.");
        var changed = bytes.Select(value => (byte)(value ^ 1)).ToArray();
        await File.WriteAllBytesAsync(sharePath, changed, token);
        File.SetLastWriteTimeUtc(sharePath, DateTime.UtcNow.AddMinutes(-5));
        var alteredShare = await engine.VerifyEd2kShare(sharePath, token);
        Check(!alteredShare.Matches && alteredShare.ObservedSize == share.Size && alteredShare.ObservedDigest != share.Digest,
            "An altered file of the same size fails the stored eD2k identity check.");
        using var hashReplies = new MemoryStream();
        using var partRequest = new FeatureBatchChecks.DuplexFixture(
            new MemoryStream([.. Frame(1, Greeting()), .. Frame(0x51, digest), .. Frame(0x56, [])]), hashReplies);
        using (var pace = new DownloadPacer())
            await Ed2kTransfer.Serve(partRequest, new byte[16], 20480, Find, pace, null, null, token, queue: uploadQueue);
        using var observedParts = new MemoryStream(hashReplies.ToArray());
        Check((await Read(observedParts, token)).Type == 0x4c && (await Read(observedParts, token)).Type == 0x48,
            "A modified share cannot serve the cached part list.");
        using var outgoing = new MemoryStream();
        using var changedWire = new FeatureBatchChecks.DuplexFixture(
            new MemoryStream([.. Frame(1, Greeting()), .. Frame(0x54, digest), .. Frame(0x56, [])]), outgoing);
        using (var pace = new DownloadPacer())
            await Ed2kTransfer.Serve(changedWire, new byte[16], 20480, Find, pace, null, null, token);
        using var replies = new MemoryStream(outgoing.ToArray());
        Check((await Read(replies, token)).Type == 0x4c && (await Read(replies, token)).Type == 0x48 && replies.Position == replies.Length,
            "A file changed in place is rejected before any data is served");
        engine.RemoveEd2kShare(sharePath);
        Check(engine.Ed2kShares().Length == 0 && Storage.Read().Ed2kShares.Count == 0 && File.Exists(sharePath) && File.Exists(untouched),
            "Removing a share updates the catalog without touching its file");
        var coverage = new Ed2kUploadCoverage();
        coverage.Sent(10, 20);
        coverage.Sent(0, 15);
        coverage.Sent(4, 6);
        coverage.Sent(20, 25);
        Check(coverage.BytesSent == 32 && coverage.UniqueBytesSent == 25, "Repeated and overlapping ranges do not inflate coverage.");
        var fragmented = new Ed2kUploadCoverage();
        for (int offset = 0; offset < 8194; offset += 2) fragmented.Sent(offset, offset + 1);
        Check(fragmented.BytesSent == 4097 && fragmented.UniqueBytesSent is null,
            "Excessive fragmentation keeps the wire counter and reports unknown unique coverage.");
        Console.WriteLine("eD2k share preview, persistent allowlist and byte-identical SOCKS5 BIND upload verified on loopback.");

        Ed2kShare? Find(string id) => engine.Ed2kShares().SingleOrDefault(entry => entry.Digest == id);

        async Task UseFixturePeer()
        {
            using var socket = await listener.AcceptTcpClientAsync(token);
            using var wire = socket.GetStream();
            byte[] socks = new byte[3];
            await wire.ReadExactlyAsync(socks, token);
            Check(socks is [5, 1, 0], "SOCKS without fixture credentials");
            await wire.WriteAsync(new byte[] { 5, 0 }, token);
            socks = new byte[10];
            await wire.ReadExactlyAsync(socks, token);
            Check(socks is [5, 2, 0, 1, 0, 0, 0, 0, 0, 0], "The app requests the BIND path");
            await wire.WriteAsync(new byte[] { 5, 0, 0, 1, 9, 9, 9, 9, 80, 0,
                5, 0, 0, 1, 1, 1, 1, 1, 80, 1 }, token);
            await wire.WriteAsync(Frame(1, Greeting()), token);
            var hello = await Read(wire, token);
            Check(hello.Type == 0x4c && BinaryPrimitives.ReadUInt16LittleEndian(hello.Data.AsSpan(20)) == 20480,
                "Hello answer advertises the bound port");

            using var privateFile = File.OpenRead(untouched);
            var privateDigest = (await Ed2kFile.Hash(privateFile, token)).Digest;
            await wire.WriteAsync(Frame(0x58, privateDigest), token);
            var denied = await Read(wire, token);
            Check(denied.Type == 0x48 && denied.Data.SequenceEqual(privateDigest), "The other file in the same folder is not shared");
            await wire.WriteAsync(Frame(0x58, digest), token);
            var name = await Read(wire, token);
            Check(name.Type == 0x59 && Encoding.UTF8.GetString(name.Data.AsSpan(18)) == share.Name, "File metadata is available by hash");
            await wire.WriteAsync(Frame(0x4f, digest), token);
            Check((await Read(wire, token)).Type == 0x50, "Peer acknowledges the selected complete file");
            await wire.WriteAsync(Frame(0x54, digest), token);
            var accepted = await Read(wire, token);
            Check(accepted is (0x55, { Length: 0 }), "The upload acknowledgement has the expected wire form");

            var request = new byte[40];
            digest.CopyTo(request, 0);
            BinaryPrimitives.WriteUInt32LittleEndian(request.AsSpan(20), 26000);
            BinaryPrimitives.WriteUInt32LittleEndian(request.AsSpan(28), 26000);
            BinaryPrimitives.WriteUInt32LittleEndian(request.AsSpan(32), (uint)bytes.Length);
            await wire.WriteAsync(Frame(0x47, request), token);
            using var received = new MemoryStream();
            while (received.Length < bytes.Length)
            {
                var chunk = await Read(wire, token);
                Check(chunk.Type == 0x46 && chunk.Data.AsSpan(0, 16).SequenceEqual(digest) &&
                    BinaryPrimitives.ReadUInt32LittleEndian(chunk.Data.AsSpan(16)) == received.Length &&
                    BinaryPrimitives.ReadUInt32LittleEndian(chunk.Data.AsSpan(20)) == received.Length + chunk.Data.Length - 24,
                    "Bounded segments carry the requested verified file and byte offsets");
                received.Write(chunk.Data.AsSpan(24));
            }
            Check(received.ToArray().SequenceEqual(bytes), "The independent wire fixture received identical bytes");
            await wire.WriteAsync(Frame(0x56, []), token);
        }
    }

    private static byte[] Greeting()
    {
        var value = new byte[33];
        value[0] = 16;
        value[1] = 42;
        return value;
    }

    private static byte[] Frame(byte type, byte[] body)
    {
        byte[] wire = [0xe3, 0, 0, 0, 0, type, .. body];
        BinaryPrimitives.WriteInt32LittleEndian(wire.AsSpan(1), body.Length + 1);
        return wire;
    }

    private static async Task<(byte Type, byte[] Data)> Read(Stream wire, CancellationToken token)
    {
        var header = new byte[6];
        await wire.ReadExactlyAsync(header, token);
        Check(header[0] == 0xe3, "Response uses eD2k framing");
        var body = new byte[BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(1)) - 1];
        await wire.ReadExactlyAsync(body, token);
        return (header[5], body);
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class QueueClock : TimeProvider
    {
        internal DateTimeOffset Now { get; set; } = new(2026, 12, 13, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
