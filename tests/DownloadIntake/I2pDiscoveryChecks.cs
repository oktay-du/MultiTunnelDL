using System.Security.Cryptography;
using System.Text.Json;
using MultiTunnelDL.Core;

internal static class I2pDiscoveryChecks
{
    internal static void Run()
    {
        var started = new DateTimeOffset(2026, 12, 1, 11, 0, 0, TimeSpan.Zero);
        const string runId = "0123456789abcdef0123456789abcdef";
        var savedRun = new I2pDownloadRun("local-i2p-sam", started, started.AddMinutes(1), "finished", 3, 3, 30, 2,
            [new("peer", "tracker", 2, 30)], [new("tracker.i2p", "stopped", "accepted", started.AddMinutes(1))], null, null)
        {
            RunId = runId, Transport = new("3.3", 7656, 7655, "ready", started), PeerAttemptTotals = new(2, 1, 0, 1, 0),
            PeerAttempts = [new("first", "I2P-DHT", "metadata", "sam-connect", "timed-out", started, started.AddSeconds(2), TimeSpan.FromSeconds(2)),
                new("peer", "I2P-Tracker", "payload", "bittorrent-handshake", "handshake", started, started.AddSeconds(1), TimeSpan.FromSeconds(1))]
        };
        var legacyRun = savedRun with { RunId = null, Transport = null, StartedAt = started.AddHours(-1) };
        var receiptState = new State { Jobs = [new("fixture", "I2P sample", "") { Kind = Engine.I2pTorrentKind, I2pDownloadRuns = [legacyRun, savedRun] }] };
        var exact = Engine.FindI2pDownloadReceipt(receiptState, "fixture", runId.ToUpperInvariant());
        exact.Run.Sources[0] = new("other peer", "dht", 4, 400);
        exact.Run.PeerAttempts[0] = exact.Run.PeerAttempts[0] with { Outcome = "changed" };
        string legacyId = $"legacy-{legacyRun.StartedAt.UtcTicks:x}-{legacyRun.FinishedAt.UtcTicks:x}";
        if (exact is not { TaskId: "fixture", Run.Transport: { SamUdpPort: 7655 } } ||
            savedRun.Sources[0].VerifiedBytes != 30 || savedRun.PeerAttempts[0].Outcome != "timed-out" ||
            exact.Run.PeerAttemptTotals is not { Started: 2, Handshakes: 1, TimedOut: 1 } || Engine.FindI2pDownloadReceipt(receiptState, "fixture", legacyId).Run.RunId != legacyId)
            throw new Exception("An I2P download receipt lost its session, isolation or compatibility with older receipts.");

        var torrentReceipt = new TorrentVerificationRun(started, started.AddSeconds(8), "finished", 2, 2,
            [new("local", null, "local", 1, 12), new("peer", "protected", "VPN", 1, 22)])
        { RunId = runId, RecentPieces = [new(0, 12, "Local", "local", "")] };
        var torrent = new DownloadItem("public-torrent", "Fixture", "") { Kind = "torrent", TorrentVerificationRuns = [torrentReceipt] };
        receiptState.Jobs.Add(torrent);
        var verified = Engine.FindTorrentVerificationReceipt(receiptState, torrent.Id, runId.ToUpperInvariant());
        verified.Run.RecentPieces[0] = new(1, 99, "Peer", "other", "other");
        if (verified.TaskId != torrent.Id || torrentReceipt.RecentPieces[0].Bytes != 12 || verified.Run.Sources.Length != 2)
            throw new Exception("The retained Torrent verification receipt lost its run identity or isolation.");

        var local = Destination("local", 41020);
        var remote = Destination("remote", 41040);
        var third = Destination("neighbor", 41060);
        byte[] infoHash = SHA1.HashData("controlled I2P torrent"u8);
        byte[] transaction = Convert.FromHexString("000102030405060708090a0b");
        byte[] query = I2pDhtWire.GetPeers(local.Id!, transaction, infoHash);
        var queryMap = Bencode.Parse(query).Map;
        var request = I2pDhtWire.ReadRequest(queryMap, transaction, local);
        if (request is not { Method: "get_peers", Target: { } target } || !target.SequenceEqual(infoHash) ||
            !queryMap["t"].Bytes.Span.SequenceEqual(transaction) ||
            I2pDhtWire.ReadRequest(queryMap, transaction, remote) is not null)
            throw new Exception("The I2P DHT query lost its target or accepted a mismatched sender.");

        byte[] response = I2pDhtWire.Answer(remote.Id!, request, [third]);
        var replyMap = Bencode.Parse(response).Map;
        var reply = I2pDhtWire.ReadReply(replyMap, remote);
        var wrongId = remote.Id!.ToArray();
        wrongId[19] ^= 1;
        if (reply?.Nodes is not [{ Destination: var neighbor, Port: 41060 }] || neighbor != third.Destination ||
            !replyMap["t"].Bytes.Span.SequenceEqual(transaction) || I2pDhtWire.ReadReply(replyMap, remote with { Id = wrongId }) is not null ||
            I2pDhtWire.ReadReply(replyMap, remote with { Port = remote.Port + 1 }) is not null)
            throw new Exception("The I2P DHT reply did not validate the compact node, query port, or pinned ID.");

        byte[] values = [.. "d1:rd2:id20:"u8, .. remote.Id!, .. "6:valuesl32:"u8, .. third.Hash,
            .. "6:bad!ipee1:t12:"u8, .. transaction, .. "1:y1:re"u8];
        if (I2pDhtWire.ReadReply(Bencode.Parse(values).Map, remote)?.Peers is not [var candidate] || candidate != third.Destination)
            throw new Exception("The I2P DHT response did not isolate compact 32-byte peer destinations.");

        byte[] rawFrame = [.. "FROM_PORT=41040 TO_PORT=41021 PROTOCOL=18\n"u8, .. response];
        if (I2pDht.DecodeFrame(rawFrame, signed: false, 41021) is not { From: 41040, Destination: null, Payload: var bytes } ||
            !bytes.SequenceEqual(response) || I2pDht.DecodeFrame(rawFrame, signed: true, 41021) is not null ||
            I2pDht.DecodeFrame(rawFrame, signed: false, 41020) is not null ||
            I2pPeerExtensions.ReadPorts("d4:porti41040e5:rporti41041ee"u8.ToArray()) != 41040 ||
            I2pPeerExtensions.ReadPorts("d4:porti41040e5:rporti41042ee"u8.ToArray()) is not null)
            throw new Exception("Wrong I2P transport, target port or reply port was accepted.");

        var bootstrap = I2pDhtWire.Bootstrap($"{remote.Destination.ToUpperInvariant()}:41040, {remote.Destination}:41040");
        if (bootstrap is not [{ Port: 41040 }] || !bootstrap[0].Hash.SequenceEqual(remote.Hash) ||
            I2pDhtWire.Bootstrap("").Length != 0)
            throw new Exception("I2P bootstrap normalization lost the explicit destination or created a duplicate.");
        Reject(() => I2pDhtWire.Bootstrap("127.0.0.1:41040"));
        Reject(() => I2pDhtWire.Bootstrap($"{remote.Destination}:65535"));

        string magnetic = "magnet:?xt=urn:btih:" + Convert.ToHexStringLower(infoHash) + "&net=I2P";
        if (!Torrent.IsI2pMagnet(magnetic) || Torrent.IsI2pMagnet(magnetic + "&net=Public") ||
            Torrent.I2pMagnetId(magnetic) != Convert.ToHexStringLower(infoHash))
            throw new Exception("The trackerless magnet lost its explicit I2P route.");
        Reject(() => Torrent.MagnetId(magnetic));

        byte[] metaPrefix = [.. "d4:infod6:lengthi1e4:name1:x12:piece lengthi16384e6:pieces20:"u8, .. SHA1.HashData([1])];
        Torrent.ValidateI2pMetadata([.. metaPrefix, .. "ee"u8]);
        Reject(() => Torrent.ValidateI2pMetadata([.. metaPrefix, .. "7:privatei1eee"u8]));

        var saved = JsonSerializer.Deserialize<I2pSettings>("""{"enabled":true,"port":4444,"torrentEnabled":true,"samPort":7656}""",
            Storage.Json);
        if (saved is not { Enabled: true, TorrentEnabled: true, DhtEnabled: false, PeerExchange: false, SamUdpPort: 7655, DhtBootstrap: "" })
            throw new Exception("An older I2P configuration did not keep the tracker route and new opt-in defaults.");

        Pex(local, remote, third);
        Metadata(remote.Destination);
    }

    private static I2pDhtWire.Contact Destination(string name, int port)
    {
        byte[] hash = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(name));
        return new(I2pSamSession.HashDestination(hash), hash, port, I2pDhtWire.NodeId(hash, port));
    }

    private static void Pex(I2pDhtWire.Contact local, I2pDhtWire.Contact remote, I2pDhtWire.Contact third)
    {
        var clock = new PexClock();
        var samples = new List<I2pPexStatus>();
        var exchange = new I2pPeerExchange(local.Destination, samples.Add, time: clock);
        var advertised = new HashSet<string>(StringComparer.Ordinal);
        var extensions = new I2pPeerExtensions(null, _ => throw new Exception("DHT was disabled."), exchange, remote.Destination);
        var frames = new List<byte[]>();
        Task Write(byte[] frame) { frames.Add(frame); return Task.CompletedTask; }
        extensions.Connected();
        exchange.Connected(third.Destination);
        extensions.Process([20, 0, .. "d1:md7:i2p_pexi19eee"u8], Write).GetAwaiter().GetResult();
        if (!extensions.PexNegotiated || samples[^1] is not { NegotiatedPeers: 1, PeakNegotiatedPeers: 1, ConnectedPeers: 2 } ||
            frames is not [[20, 19, ..]] ||
            I2pPeerExchange.Read(frames[0][2..])?.Added is not [var advertisedPeer] || advertisedPeer != third.Destination)
            throw new Exception("i2p_pex did not use the negotiated remote ID or a live peer in the same swarm.");

        byte[] other = SHA256.HashData("learned peer"u8);
        extensions.Process([20, I2pPeerExtensions.PexId, .. "d5:added64:"u8, .. other, .. local.Hash, .. "e"u8], Write)
            .GetAwaiter().GetResult();
        string learned = I2pSamSession.HashDestination(other);
        if (exchange.Candidates() is not [{ Destination: var received, Discovery: "I2P-PEX" }] || received != learned ||
            I2pPeerExchange.Read([.. "d5:added6:abc123e"u8]) is not null)
            throw new Exception("The I2P exchange did not drop self or invalid compact entries.");
        exchange.Received(remote.Destination, new([], [learned]));
        if (exchange.Candidates().Length != 0)
            throw new Exception("A dropped PEX offer persisted.");
        advertised.Add(third.Destination);
        exchange.Connected(third.Destination);
        exchange.Disconnected(third.Destination);
        if (exchange.Next(remote.Destination, advertised) is not null)
            throw new Exception("A second connection must keep a peer available for I2P PEX.");
        exchange.Disconnected(third.Destination);
        var update = exchange.Next(remote.Destination, advertised);
        if (update is null || I2pPeerExchange.Read(update.Payload)?.Dropped is not [var dropped] || dropped != third.Destination)
            throw new Exception("An advertised peer disconnect did not generate a dropped entry.");
        exchange.Received(remote.Destination, new([learned], []));
        extensions.Disconnected();
        clock.Timestamp += TimeSpan.FromMinutes(4).Ticks;
        if (exchange.Candidates() is not [{ Destination: var cached }] || cached != learned)
            throw new Exception("A recent I2P PEX offer was lost when its source disconnected.");
        clock.Timestamp += TimeSpan.FromMinutes(1).Ticks;
        if (exchange.Candidates().Length != 0)
            throw new Exception("An expired I2P PEX offer from a disconnected source was retained.");
        if (samples[^1] is not { ActiveCandidates: 0, DiscoveredPeers: 1, NegotiatedPeers: 0, PeakNegotiatedPeers: 1 } ||
            samples[^2].ActiveCandidates != 1 || samples[^1].Revision <= samples[^2].Revision)
            throw new Exception("PEX expiry must publish the newer candidate count while retaining observed peers.");
    }

    private sealed class PexClock : TimeProvider
    {
        internal long Timestamp { get; set; }
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Timestamp;
    }

    private static void Metadata(string address)
    {
        byte[] data = "d6:lengthi1e4:name1:xe"u8.ToArray();
        var extensions = new I2pPeerExtensions(null, _ => { }, null, address, data, uploadOnly: true);
        var offer = Bencode.Parse(extensions.Handshake()[2..]).Map;
        if (offer["metadata_size"].Number != data.Length || offer["m"].Map["ut_metadata"].Number != 1)
            throw new Exception("The I2P seed did not advertise its checked raw info dictionary.");
        var frames = new List<byte[]>();
        Task Write(byte[] frame) { frames.Add(frame); return Task.CompletedTask; }
        extensions.Process([20, 0, .. "d1:md11:ut_metadatai89eee"u8], Write).GetAwaiter().GetResult();
        extensions.Process([20, 1, .. "d8:msg_typei0e5:piecei0ee"u8], Write).GetAwaiter().GetResult();
        extensions.Process([20, 1, .. "d8:msg_typei0e5:piecei1ee"u8], Write).GetAwaiter().GetResult();
        if (frames is not [[20, 89, ..], [20, 89, ..]])
            throw new Exception("I2P metadata responses lost the peer's negotiated message ID.");
        var reply = Bencode.Parse(frames[0][2..], allowTrailing: true);
        if (reply.Map["total_size"].Number != data.Length || reply.Map["msg_type"].Number != 1 ||
            !frames[0].AsSpan(2 + reply.End).SequenceEqual(data) || Bencode.Parse(frames[1][2..]).Map["msg_type"].Number != 2)
            throw new Exception("The I2P metadata upload changed the info bytes or accepted an out-of-range request.");
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (FormatException) { return; }
        throw new Exception("The I2P parser accepted invalid or incompatible input.");
    }
}
