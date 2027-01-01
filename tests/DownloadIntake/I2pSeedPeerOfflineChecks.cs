using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;
using MultiTunnelDL.Core;

internal static partial class I2pSeedFixtureChecks
{
    internal static async Task RunSimulatedPeers(string directory)
    {
        var path = Path.Combine(directory, LocalFixtureFile);
        byte[] data = SeedData();
        var (raw, info, root, proofs) = Metadata(data);
        byte[] hash = SHA256.HashData(info)[..20];
        using var time = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = time.Token;
        await File.WriteAllBytesAsync(path, data, token);
        await SeedTwoPeers();
        await RejectChangedPiece();

        async Task SeedTwoPeers()
        {
            const int otherPeerBytes = 512;
            int target = data.Length + otherPeerBytes;
            int handshakes = 0, uploaded = 0;
            using var ratioReached = new CancellationTokenSource();
            using var upload = new DownloadPacer();
            using var sam = new MemorySeedSession(hash);
            using var extended = new MemoryDuplex();
            using var plain = new MemoryDuplex();
            using var badHash = new MemoryDuplex();
            using var ownDestination = new MemoryDuplex();
            var announced = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var pex = new ConcurrentQueue<I2pPexStatus>();
            I2pSeedLocalVerification? proof = null;
            I2pSeedTransportReceipt? transport = null;
            I2pSeedTrackerReceipt[] trackers = [];
            string? publication = null;
            var source = new Torrent.SeedSource(raw);
            await sam.Deliver(extended.Server, token);
            var work = source.RunI2p(new(TorrentEnabled: true, SamPort: 7656, PeerExchange: true), path, 1, upload,
                (_, _, confirmed) => { if (confirmed) Interlocked.Increment(ref handshakes); },
                (_, report) =>
                {
                    trackers = report;
                    if (report is [{ Code: "confirmed" }]) announced.TrySetResult();
                },
                status => publication = status.Code,
                amount => { if (Interlocked.Add(ref uploaded, amount) >= target) ratioReached.Cancel(); },
                () => true, token, ratioReached.Token, transportOpened: report => transport = report,
                observePex: pex.Enqueue, localVerification: report => proof = report,
                openSession: (port, udp, bootstrap, ct) =>
                {
                    ct.ThrowIfCancellationRequested();
                    if (port != 7656 || udp is not null || bootstrap.Length != 0 ||
                        proof is not { Outcome: "verified", CheckedPieces: 3 } || proof.CheckedPieceBytes != data.Length)
                        throw new IOException("The verified source must precede the opening of a stream-only seed session.");
                    return Task.FromResult<II2pSeedSession>(sam);
                });
            string phase = "tracker confirmation";
            try
            {
                await AwaitTracker(announced.Task, work, token);
                phase = "peer handshakes";
                await OpenPeer(extended, 2, supportsExtensions: true);
                await sam.Deliver(plain.Server, token);
                await OpenPeer(plain, 3, supportsExtensions: false);
                await SendFrame(plain.Client, [2], token);
                if (await ReadFrame(plain.Client, token) is not [1])
                    throw new IOException("The plain simulated peer did not receive an unchoke.");

                phase = "rejected peer connections";
                await sam.Deliver(ownDestination.Server, token);
                await WriteDestination(ownDestination.Client, 1);
                await ExpectClosed(ownDestination.Client, token);
                await sam.Deliver(badHash.Server, token);
                await WriteDestination(badHash.Client, 4);
                await badHash.Client.WriteAsync(Handshake(4, supportsExtensions: true, SHA1.HashData("other torrent"u8)), token);
                await ExpectClosed(badHash.Client, token);

                phase = "extension exchange";
                await SendFrame(extended.Client, [20, 0, .. "d1:md7:i2p_pexi19e11:ut_metadatai77eee"u8], token);
                var peers = await ReadFrame(extended.Client, token);
                if (peers is not [20, 19, ..] ||
                    I2pPeerExchange.Read(peers[2..])?.Added is not [var other] || other != HashDestination(3))
                    throw new IOException("The negotiated I2P PEX extension did not send the other live peer.");
                byte[] offered = SHA256.HashData("fixture PEX contact"u8);
                await SendFrame(extended.Client, [20, I2pPeerExtensions.PexId, .. "d5:added32:"u8, .. offered, .. "e"u8], token);
                await SendFrame(extended.Client, [20, I2pPeerExtensions.MetadataId, .. "d8:msg_typei0e5:piecei0ee"u8], token);
                var metadata = await ReadFrame(extended.Client, token);
                if (metadata is not [20, 77, ..] ||
                    !metadata.AsSpan(2 + Bencode.Parse(metadata[2..], allowTrailing: true).End).SequenceEqual(info))
                    throw new IOException("An I2P peer did not receive the exact BEP 9 info dictionary.");

                var request = new byte[49];
                request[0] = 21;
                root.CopyTo(request, 1);
                BinaryPrimitives.WriteInt32BigEndian(request.AsSpan(41), 2);
                BinaryPrimitives.WriteInt32BigEndian(request.AsSpan(45), 2);
                await SendFrame(extended.Client, request, token);
                var proofFrame = await ReadFrame(extended.Client, token);
                if (proofFrame.Length != 49 + proofs.Length || proofFrame[0] != 22 ||
                    !proofFrame.AsSpan(1, 48).SequenceEqual(request.AsSpan(1)) || !proofFrame.AsSpan(49).SequenceEqual(proofs))
                    throw new IOException("The v2 seed did not return the requested Merkle leaves and proof.");

                phase = "payload transfer";
                var partial = await ReadBlock(plain.Client, 0, 137, otherPeerBytes, token);
                if (!partial.AsSpan().SequenceEqual(data.AsSpan(137, otherPeerBytes)))
                    throw new IOException("The plain peer received wrong bytes for a nonzero block offset.");
                await SendFrame(extended.Client, [2], token);
                if (await ReadFrame(extended.Client, token) is not [1])
                    throw new IOException("The extension peer did not receive an unchoke.");
                using var completed = new MemoryStream();
                for (int offset = 0; offset < data.Length; offset += 16384)
                {
                    var block = await ReadBlock(extended.Client, offset / 32768, offset % 32768,
                        Math.Min(16384, data.Length - offset), token);
                    completed.Write(block);
                }
                if (!completed.ToArray().AsSpan().SequenceEqual(data))
                    throw new IOException("The simulated recipient could not reassemble the tested file byte for byte.");

                phase = "tracker withdrawal";
                if (await work.WaitAsync(token) || !ratioReached.IsCancellationRequested || uploaded != target || handshakes != 2 ||
                    publication != "disabled" || transport is not { Version: "3.2", SamPort: 7656, SamUdpPort: null, DhtState: "disabled" } ||
                    trackers is not [{ ConfirmedAnnouncements: 1, StopCode: "confirmed" }] ||
                    sam.Announcements.ToArray() is not [("started", 0), ("stopped", var total)] || total != target)
                    throw new IOException("The seed run did not retain the handshake count, upload target and tracker withdrawal.");
                if (!pex.Any(sample => sample is { ConnectedPeers: 2, NegotiatedPeers: 1, PeakNegotiatedPeers: 1 }) ||
                    pex.OrderBy(sample => sample.Revision).LastOrDefault() is not
                        { ConnectedPeers: 0, NegotiatedPeers: 0, PeakNegotiatedPeers: 1, ReceivedLists: 1, SentLists: 1 })
                    throw new IOException("The seed run did not distinguish connected and negotiated PEX peers.");
                Console.WriteLine($"I2P simulated seeding: 2 peer handshakes, {data.Length} byte-exact file bytes, {uploaded} total payload bytes, PEX, metadata, Merkle proof and tracker withdrawal passed.");
            }
            catch (OperationCanceledException error) when (token.IsCancellationRequested)
            { throw new IOException($"The simulated I2P seed timed out during {phase}.", error); }
            finally
            {
                await ratioReached.CancelAsync();
                await ((Task)work).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }

            async Task OpenPeer(MemoryDuplex link, byte identity, bool supportsExtensions)
            {
                await WriteDestination(link.Client, identity);
                await link.Client.WriteAsync(Handshake(identity, supportsExtensions, hash), token);
                await ReadHandshake(link.Client, hash, token);
                if (supportsExtensions && await ReadFrame(link.Client, token) is not [20, 0, ..])
                    throw new IOException("The seed did not advertise support for I2P extensions.");
            }
        }

        async Task RejectChangedPiece()
        {
            using var reached = new CancellationTokenSource();
            using var upload = new DownloadPacer();
            using var sam = new MemorySeedSession(hash);
            using var peer = new MemoryDuplex();
            var announced = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int uploaded = 0;
            var source = new Torrent.SeedSource(raw);
            await sam.Deliver(peer.Server, token);
            var work = source.RunI2p(new(TorrentEnabled: true, SamPort: 7656), path, 1, upload, (_, _, _) => { },
                (_, report) => { if (report is [{ Code: "confirmed" }]) announced.TrySetResult(); },
                _ => { }, amount => uploaded += amount, () => true, token, reached.Token,
                openSession: (_, _, _, _) => Task.FromResult<II2pSeedSession>(sam));
            try
            {
                await AwaitTracker(announced.Task, work, token);
                byte[] changed = data.ToArray();
                changed[0] ^= 1;
                var timeBeforeWrite = File.GetLastWriteTimeUtc(path);
                await File.WriteAllBytesAsync(path, changed, token);
                File.SetLastWriteTimeUtc(path, timeBeforeWrite);
                await WriteDestination(peer.Client, 2);
                await peer.Client.WriteAsync(Handshake(2, supportsExtensions: false, hash), token);
                await ReadHandshake(peer.Client, hash, token);
                await SendFrame(peer.Client, [2], token);
                if (await ReadFrame(peer.Client, token) is not [1]) throw new IOException("Expected a seed unchoke.");
                await RequestBlock(peer.Client, 0, 0, 512, token);
                await ExpectClosed(peer.Client, token);
                try
                {
                    await work.WaitAsync(token);
                    throw new InvalidOperationException("The seed run accepted a source that changed after verification.");
                }
                catch (IOException error) when (error.Message.Contains("source file", StringComparison.Ordinal) && uploaded == 0) { }
                if (sam.Announcements.ToArray() is not [("started", 0), ("stopped", 0)])
                    throw new IOException("A seed with changed content did not withdraw its tracker announcement.");
                Console.WriteLine("I2P simulated seeding: modified source rejected during upload, with 0 payload bytes.");
            }
            finally
            {
                await reached.CancelAsync();
                await ((Task)work).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }

        Task WriteDestination(Stream stream, byte identity) =>
            stream.WriteAsync(Encoding.ASCII.GetBytes(EncodeDestination(identity) + "\n"), token).AsTask();
    }

    private static async Task AwaitTracker(Task announced, Task seed, CancellationToken token)
    {
        var first = await Task.WhenAny(announced, seed).WaitAsync(token);
        await first;
        if (first == seed) throw new IOException("The simulated seed ended before the tracker confirmed it.");
    }

    private static byte[] Handshake(byte identity, bool supportsExtensions, byte[] hash)
    {
        var handshake = new byte[68];
        handshake[0] = 19;
        "BitTorrent protocol"u8.CopyTo(handshake.AsSpan(1));
        handshake[25] = supportsExtensions ? (byte)0x10 : (byte)0;
        hash.CopyTo(handshake, 28);
        handshake.AsSpan(48).Fill(identity);
        return handshake;
    }

    private static async Task ReadHandshake(Stream stream, byte[] hash, CancellationToken token)
    {
        var handshake = new byte[68];
        await stream.ReadExactlyAsync(handshake, token);
        if (!handshake.AsSpan(28, 20).SequenceEqual(hash) || await ReadFrame(stream, token) is not [5, 0xe0])
            throw new IOException("The seed returned the wrong infohash or bitfield.");
    }

    private static async Task ExpectClosed(Stream stream, CancellationToken token)
    {
        if (await stream.ReadAsync(new byte[1], token) != 0)
            throw new IOException("The seed sent bytes to a rejected peer.");
    }

    private static Task RequestBlock(Stream stream, int piece, int offset, int size, CancellationToken token)
    {
        byte[] frame = new byte[13];
        frame[0] = 6;
        BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(1), piece);
        BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(5), offset);
        BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(9), size);
        return SendFrame(stream, frame, token);
    }

    private static async Task<byte[]> ReadBlock(Stream stream, int piece, int offset, int size, CancellationToken token)
    {
        await RequestBlock(stream, piece, offset, size, token);
        var frame = await ReadFrame(stream, token);
        if (frame.Length != size + 9 || frame[0] != 7 ||
            BinaryPrimitives.ReadInt32BigEndian(frame.AsSpan(1)) != piece ||
            BinaryPrimitives.ReadInt32BigEndian(frame.AsSpan(5)) != offset)
            throw new IOException("The seed returned a different block from the one requested by the peer.");
        return frame[9..];
    }

    private static Task SendFrame(Stream stream, byte[] payload, CancellationToken token)
    {
        var frame = new byte[4 + payload.Length];
        BinaryPrimitives.WriteInt32BigEndian(frame, payload.Length);
        payload.CopyTo(frame, 4);
        return stream.WriteAsync(frame, token).AsTask();
    }

    private static async Task<byte[]> ReadFrame(Stream stream, CancellationToken token)
    {
        var prefix = new byte[4];
        await stream.ReadExactlyAsync(prefix, token);
        int length = BinaryPrimitives.ReadInt32BigEndian(prefix);
        if (length is < 1 or > 65536) throw new IOException("The seed sent an invalid frame length.");
        var frame = new byte[length];
        await stream.ReadExactlyAsync(frame, token);
        return frame;
    }

    private static string EncodeDestination(byte identity)
    {
        var bytes = new byte[387];
        bytes[0] = identity;
        return Convert.ToBase64String(bytes).Replace('+', '-').Replace('/', '~');
    }

    private static string HashDestination(byte identity) =>
        I2pSamSession.HashDestination(SHA256.HashData(I2pSamSession.DestinationBytes(EncodeDestination(identity))!));

    private sealed class MemorySeedSession(byte[] hash, Task? releaseCancelledListen = null,
        HttpClient? trackerHttp = null) : II2pSeedSession
    {
        private readonly Channel<Stream> incoming = Channel.CreateUnbounded<Stream>();
        public bool Ready { get; private set; } = true;
        public string Version => "3.2";
        public string LocalHash { get; } = HashDestination(1);
        public I2pDht? Dht => null;
        public string DhtState => "disabled";
        internal ConcurrentQueue<(string Phase, long Uploaded)> Announcements { get; } = new();
        internal TaskCompletionSource ListenCancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<Stream> Listen(CancellationToken token)
        {
            try { return await incoming.Reader.ReadAsync(token); }
            catch (OperationCanceledException) when (releaseCancelledListen is not null && token.IsCancellationRequested)
            {
                ListenCancelled.TrySetResult();
                await releaseCancelledListen;
                throw;
            }
        }
        internal ValueTask Deliver(Stream peer, CancellationToken token) => incoming.Writer.WriteAsync(peer, token);

        public Task<I2pTorrentTracker.Response> AnnounceSeed(Uri tracker, byte[] infoHash, byte[] peerId,
            string phase, long uploaded, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!Ready || tracker.IdnHost != "tracker.example.i2p" || !infoHash.AsSpan().SequenceEqual(hash) ||
                peerId.Length != 20 || (phase is not ("started" or "stopped") && (trackerHttp is null || phase.Length != 0)))
                throw new InvalidOperationException("The seed addressed an unexpected simulated tracker.");
            Announcements.Enqueue((phase, uploaded));
            return trackerHttp is null ? Task.FromResult(new I2pTorrentTracker.Response([], 1, 0, "Simulation")) :
                I2pTorrentTracker.Announce(trackerHttp, tracker, EncodeDestination(1), LocalHash, infoHash, peerId,
                    0, 0, phase, token, uploaded, seed: true);
        }

        public void Dispose()
        {
            Ready = false;
            incoming.Writer.TryComplete();
        }
    }
}
