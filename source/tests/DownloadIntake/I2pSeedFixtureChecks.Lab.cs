using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using MultiTunnelDL.Core;

internal static partial class I2pSeedFixtureChecks
{
    internal static async Task Run(string directory)
    {
        CheckHistory();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        using var reached = new CancellationTokenSource();
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        using var pacer = new DownloadPacer();
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        byte[] data = SeedData();
        string path = Path.Combine(directory, "i2p-seed-fixture.bin");
        await File.WriteAllBytesAsync(path, data, deadline.Token);
        var (raw, info, root, proofs) = Metadata(data);
        var settings = new I2pSettings(TorrentEnabled: true, SamPort: port);
        const string tracker = "tracker.example.i2p";
        byte[] peerKey = new byte[387];
        peerKey[0] = 8;
        byte[] localKey = new byte[387];
        localKey[0] = 9;
        string Destination(byte[] key) => Convert.ToBase64String(key).Replace('+', '-').Replace('/', '~');
        string address = I2pSamSession.HashDestination(SHA256.HashData(localKey));
        int handshakes = 0, uploaded = 0;
        var trackerReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        I2pSeedTransportReceipt? transport = null;
        I2pSeedLocalVerification? sourceProof = null;
        var seed = new Torrent.SeedSource(raw);
        var work = seed.RunI2p(settings, path, 1, pacer, (peer, _, confirmed) =>
        {
            if (peer != address) throw new Exception("The seed did not keep the same I2P destination.");
            if (confirmed) Interlocked.Increment(ref handshakes);
        }, (status, receipts) =>
        {
            if (status.Contains("bestätigt · 1/1", StringComparison.Ordinal) && receipts is [{ Code: "confirmed" }]) trackerReady.TrySetResult();
        }, state =>
        {
            if (state.Code != "disabled") throw new Exception("Tracker-only seeding used DHT.");
        }, amount =>
        {
            if (Interlocked.Add(ref uploaded, amount) == 16384) reached.Cancel();
        }, () => true, deadline.Token, reached.Token, transportOpened: receipt => transport = receipt,
            localVerification: proof => sourceProof = proof);

        using var control = await listener.AcceptTcpClientAsync(deadline.Token);
        using var controlWire = control.GetStream();
        using var controlLines = new StreamReader(controlWire, Encoding.ASCII, leaveOpen: true);
        await Hello(controlLines, controlWire);
        string create = await Read(controlLines);
        if (!create.StartsWith("SESSION CREATE STYLE=STREAM ", StringComparison.Ordinal) ||
            I2pSamSession.Field(create, "ID") is not { } id)
            throw new Exception("The seed did not create a single SAM streaming session.");
        await Line(controlWire, "SESSION STATUS RESULT=OK");
        if (await Read(controlLines) != "NAMING LOOKUP NAME=ME") throw new Exception("Missing seed destination lookup.");
        await Line(controlWire, "NAMING REPLY RESULT=OK NAME=ME VALUE=" + Destination(localKey));

        using var inbound = await listener.AcceptTcpClientAsync(deadline.Token);
        using var peer = inbound.GetStream();
        using var inboundLines = new StreamReader(peer, Encoding.ASCII, leaveOpen: true);
        await Hello(inboundLines, peer);
        if (await Read(inboundLines) != $"STREAM ACCEPT ID={id} SILENT=false")
            throw new Exception("The seed did not listen on its SAM streaming session.");
        await Line(peer, "STREAM STATUS RESULT=OK");
        await Tracker("started", 0, id);
        await trackerReady.Task.WaitAsync(deadline.Token);

        await Line(peer, Destination(peerKey));
        var handshake = new byte[68];
        handshake[0] = 19;
        "BitTorrent protocol"u8.CopyTo(handshake.AsSpan(1));
        handshake[25] = 0x10;
        var infoHash = SHA256.HashData(info)[..20];
        infoHash.CopyTo(handshake, 28);
        "-I2PTEST-00000000001"u8.CopyTo(handshake.AsSpan(48));
        await peer.WriteAsync(handshake, deadline.Token);
        var remote = new byte[68];
        await peer.ReadExactlyAsync(remote, deadline.Token);
        if (!remote.AsSpan(28, 20).SequenceEqual(infoHash) || await Frame(peer) is not [5, 0xe0] ||
            await Frame(peer) is not [20, 0, ..])
            throw new Exception("The I2P seed did not send a v2 identity, checked bitfield and metadata offer.");

        await Send(peer, [20, 0, .. "d1:md11:ut_metadatai77eee"u8]);
        await Send(peer, [20, 1, .. "d8:msg_typei0e5:piecei0ee"u8]);
        var metadata = await Frame(peer);
        var header = Bencode.Parse(metadata[2..], allowTrailing: true);
        if (metadata is not [20, 77, ..] || !metadata.AsSpan(2 + header.End).SequenceEqual(info))
            throw new Exception("An incoming I2P peer could not retrieve the exact raw info dictionary.");

        var hashes = new byte[49];
        hashes[0] = 21;
        root.CopyTo(hashes, 1);
        BinaryPrimitives.WriteInt32BigEndian(hashes.AsSpan(41), 2);
        BinaryPrimitives.WriteInt32BigEndian(hashes.AsSpan(45), 2);
        await Send(peer, hashes);
        var proof = await Frame(peer);
        if (proof.Length != 49 + 128 || proof[0] != 22 || !proof.AsSpan(1, 48).SequenceEqual(hashes.AsSpan(1)) ||
            !proof.AsSpan(49).SequenceEqual(proofs))
            throw new Exception("The I2P v2 seed did not serve the two leaf hashes and two Merkle siblings.");

        await Send(peer, [2]);
        if (await Frame(peer) is not [1]) throw new Exception("The seed did not unchoke the verified peer.");
        var block = new byte[13];
        block[0] = 6;
        BinaryPrimitives.WriteInt32BigEndian(block.AsSpan(9), 16384);
        await Send(peer, block);
        var piece = await Frame(peer);
        if (piece[0] != 7 || !piece.AsSpan(9).SequenceEqual(data.AsSpan(0, 16384)))
            throw new Exception("The I2P peer did not receive the verified source bytes.");
        await Tracker("stopped", 16384, id);
        await work.WaitAsync(deadline.Token);
        if (handshakes != 1 || uploaded != 16384 || transport is not { Version: "3.1", SamUdpPort: null } || transport.SamPort != port ||
            sourceProof is not { Outcome: "verified", CheckedPieces: 3, TotalPieces: 3, Files: 1 } ||
            sourceProof.CheckedPieceBytes != data.LongLength || sourceProof.FinishedAt > transport.At ||
            sourceProof.MetainfoSha256 != Convert.ToHexString(SHA256.HashData(raw)) ||
            sourceProof.InfoHash != Convert.ToHexString(SHA256.HashData(info)))
            throw new Exception("The seed metrics must retain verified local pieces before the SAM session began.");

        string corrupt = Path.Combine(directory, "i2p-seed-corrupt.bin");
        byte[] changed = [.. data];
        changed[0] ^= 1;
        await File.WriteAllBytesAsync(corrupt, changed, deadline.Token);
        sourceProof = null;
        try
        {
            await seed.VerifyI2pSeedFiles(corrupt, deadline.Token, proof => sourceProof = proof);
            throw new InvalidOperationException("A changed seed piece was verified.");
        }
        catch (IOException) when (sourceProof is { Outcome: "failed", CheckedPieces: 0, TotalPieces: 3 }) { }
        Console.WriteLine("A local SAM fixture verified I2P v2 seeding, BEP 9, Merkle proofs and tracker withdrawal.");

        async Task Tracker(string phase, int uploadedBytes, string sessionId)
        {
            using var connection = await listener.AcceptTcpClientAsync(deadline.Token);
            using var wire = connection.GetStream();
            using var lines = new StreamReader(wire, Encoding.ASCII, leaveOpen: true);
            await Hello(lines, wire);
            string command = await Read(lines);
            if (!command.StartsWith("STREAM CONNECT ", StringComparison.Ordinal) ||
                I2pSamSession.Field(command, "ID") != sessionId || I2pSamSession.Field(command, "DESTINATION") != tracker)
                throw new Exception("The I2P tracker used a different route or destination from the seed.");
            await Line(wire, "STREAM STATUS RESULT=OK");
            string http = await Read(lines);
            if (!http.StartsWith("GET ", StringComparison.Ordinal) || !http.Contains($"&event={phase}", StringComparison.Ordinal) ||
                !http.Contains($"&uploaded={uploadedBytes}&downloaded=0&left=0", StringComparison.Ordinal))
                throw new Exception("The I2P tracker did not receive the correct seeding phase and byte counters.");
            while ((await Read(lines)).Length != 0) { }
            const string body = "d8:intervali1800ee";
            string message = $"HTTP/1.1 200 OK\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}";
            await wire.WriteAsync(Encoding.ASCII.GetBytes(message), deadline.Token);
        }

        async Task Hello(StreamReader lines, Stream stream)
        {
            if (!(await Read(lines)).StartsWith("HELLO VERSION ", StringComparison.Ordinal)) throw new Exception("Missing SAM hello.");
            await Line(stream, "HELLO REPLY RESULT=OK VERSION=3.1");
        }

        async Task<string> Read(StreamReader lines) => await lines.ReadLineAsync(deadline.Token) ?? throw new EndOfStreamException();
        ValueTask Line(Stream stream, string text) => stream.WriteAsync(Encoding.ASCII.GetBytes(text + "\n").AsMemory(), deadline.Token);
        async Task Send(Stream stream, byte[] bytes)
        {
            var frame = new byte[4 + bytes.Length];
            BinaryPrimitives.WriteInt32BigEndian(frame, bytes.Length);
            bytes.CopyTo(frame, 4);
            await stream.WriteAsync(frame, deadline.Token);
        }

        async Task<byte[]> Frame(Stream stream)
        {
            var length = new byte[4];
            await stream.ReadExactlyAsync(length, deadline.Token);
            int value = BinaryPrimitives.ReadInt32BigEndian(length);
            if (value is < 1 or > 64 * 1024) throw new Exception("Invalid seed fixture frame length.");
            var frame = new byte[value];
            await stream.ReadExactlyAsync(frame, deadline.Token);
            return frame;
        }
    }
}
