using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using MultiTunnelDL.Core;

internal static class I2pPeerAttemptOfflineChecks
{
    private const string Route = "local-i2p-sam";
    private const string Tracker = "http://tracker.example.i2p/announce";
    private const string TaskId = "i2p-peer-attempt-fixture";

    internal static Task Run(string folder) => NzbLoopbackOfflineChecks.WithEmptyStorage(folder, Check);

    private static async Task Check(string folder)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = deadline.Token;
        string firstPath = Path.Combine(folder, "i2p-peer-attempt-first.bin");
        string secondPath = Path.Combine(folder, "i2p-peer-attempt-second.bin");
        string magnetPath = Path.Combine(folder, "i2p-peer-attempt-magnet.bin");
        if (new[] { firstPath, secondPath, magnetPath }.Any(Path.Exists))
            throw new IOException("The I2P download fixture needs unused local filenames.");
        byte[] payload = Enumerable.Range(0, 4096).Select(index => (byte)(index % 251)).ToArray();
        byte[] info = [.. "d6:lengthi4096e4:name11:fixture.bin12:piece lengthi16384e6:pieces20:"u8, .. SHA1.HashData(payload), (byte)'e'];
        byte[] metainfo = [.. Encoding.ASCII.GetBytes(FormattableString.Invariant($"d8:announce{Tracker.Length}:{Tracker}4:info")), .. info, (byte)'e'];
        byte[] hash = SHA1.HashData(info);
        var legacyStart = DateTimeOffset.UnixEpoch.AddYears(40);
        var legacy = new I2pDownloadRun(Route, legacyStart, legacyStart.AddSeconds(7), "paused", 1, 0, 0, 0, [], [], null, null);
        var job = new DownloadItem(TaskId, "Fixture", "bittorrent.i2p")
        {
            Kind = Engine.I2pTorrentKind, Status = "Finished", TorrentData = Convert.ToBase64String(metainfo),
            TorrentPeerSources = new(Trackers: true, Dht: false, PeerExchange: false, Incoming: false),
            I2pDownloadRuns = [legacy]
        };
        var magnet = new DownloadItem("i2p-peer-magnet-fixture",
            $"magnet:?xt=urn:btih:{Convert.ToHexStringLower(hash)}&net=I2P&tr={Uri.EscapeDataString(Tracker)}", "bittorrent.i2p")
        {
            Kind = Engine.I2pTorrentKind, Status = "Finished", TorrentPeerSources = job.TorrentPeerSources
        };
        var state = new State { Jobs = [job, magnet] };
        string firstId, secondId, magnetId;
        string refused = Address("refused");
        string wrongHandshake = Address("wrong handshake");
        string source = Address("verified source");
        string[] overflow = Enumerable.Range(0, 52).Select(index => Address("overflow " + index)).ToArray();
        try
        {
            Storage.Save(state);
            await using (var engine = new Engine(false, allowLocalTestProxy: false, offlineFixture: true))
            {
                using var first = new DownloadFixture(hash, payload, [refused, wrongHandshake, source], source, wrongHandshake);
                firstId = await Download(first, engine, job, firstPath, payload, token);
                var run = job.I2pDownloadRuns!.Last();
                if (run.PeerAttemptTotals is not { Started: 3, Handshakes: 1, Failed: 2, TimedOut: 0, Cancelled: 0 } ||
                    run.PeerAttempts is not
                    [
                        { Phase: "sam-connect", Outcome: "failed", Destination: var a },
                        { Phase: "bittorrent-handshake", Outcome: "failed", Destination: var b },
                        { Phase: "bittorrent-handshake", Outcome: "handshake", Destination: var c }
                    ] || a != refused || b != wrongHandshake || c != source ||
                    run.PeerAttempts.Any(attempt => attempt is not { Discovery: "I2P-Tracker", Purpose: "payload" } ||
                        attempt.Duration < TimeSpan.Zero || attempt.FinishedAt < attempt.StartedAt))
                    throw new IOException("The real download path did not distinguish SAM refusal, handshake rejection and success.");

                using var second = new DownloadFixture(hash, payload, [.. overflow, source], source, timeoutPeer: overflow[0]);
                secondId = await Download(second, engine, job, secondPath, payload, token);
                run = job.I2pDownloadRuns!.Last();
                if (firstId == secondId || run.PeerAttemptTotals is not { Started: 53, Handshakes: 1, Failed: 51, TimedOut: 1, Cancelled: 0 } ||
                    run.PeerAttempts.Length != 48 || run.PeerAttempts[0].Destination != overflow[5] ||
                    run.PeerAttempts[^1] is not { Outcome: "handshake" } || run.PeerAttempts[^1].Destination != source)
                    throw new IOException("Retaining the latest 48 peer attempts lost the totals or evicted the wrong peer records.");

                using var magnetPeer = new DownloadFixture(hash, payload, [source], source, suppliedInfo: info);
                magnetId = await Download(magnetPeer, engine, magnet, magnetPath, payload, token);
                if (magnet.I2pDownloadRuns is not [{ PeerAttempts:
                        [{ Purpose: "metadata", Outcome: "handshake" }, { Purpose: "payload", Outcome: "handshake" }],
                        Metainfo: { SourceKind: "i2p-peer", Source: var provider } }] ||
                    provider != source || magnet.TorrentData is null)
                    throw new IOException("The Magnet run lost the distinct metadata and payload connections.");
                Storage.Save(state);
            }

            await using var reopened = new Engine(false, allowLocalTestProxy: false, offlineFixture: true);
            var diagnostics = reopened.TorrentDiagnosticStatus(TaskId);
            var firstReceipt = Engine.SavedI2pTorrentDownloadReceipt(TaskId, firstId.ToUpperInvariant());
            var secondReceipt = reopened.I2pTorrentDownloadReceipt(TaskId, secondId);
            if (diagnostics is not { I2pRuns.Length: 3, I2pPeerAttemptTotals.Started: 53, I2pPeerAttempts.Length: 48 } ||
                diagnostics.I2pRunId != secondId || firstReceipt.Run.PeerAttempts.Length != 3 ||
                secondReceipt.Run.PeerAttempts.Length != 48 || firstReceipt.Run.RunId != firstId)
                throw new IOException("Reopening the I2P diagnostics did not restore the run IDs and peer counts.");
            if (firstReceipt.Run.Sources is not [{ Discovery: "I2P-Tracker", VerifiedPieces: 1, VerifiedBytes: 4096 }] ||
                firstReceipt.Run.Transport is not { Version: "3.2", SamPort: 7656, SamUdpPort: null, DhtState: "disabled" } ||
                !string.Equals(firstReceipt.Run.Metainfo?.MetainfoSha256, Convert.ToHexString(SHA256.HashData(metainfo)), StringComparison.OrdinalIgnoreCase))
                throw new IOException("Reopening an I2P receipt lost the verified source, SAM details or metainfo hash.");
            firstReceipt.Run.PeerAttempts[0] = firstReceipt.Run.PeerAttempts[0] with { Outcome = "modified" };
            var legacyId = $"legacy-{legacy.StartedAt.UtcTicks:x}-{legacy.FinishedAt.UtcTicks:x}";
            if (reopened.I2pTorrentDownloadReceipt(TaskId, firstId).Run.PeerAttempts[0].Outcome != "failed" ||
                Engine.SavedI2pTorrentDownloadReceipt(TaskId, legacyId).Run is not { Outcome: "paused" })
                throw new IOException("Retrieving a receipt modified stored evidence or lost legacy receipt addressing.");
            if (Engine.SavedI2pTorrentDownloadReceipt(magnet.Id, magnetId).Run.PeerAttempts is not [{ Purpose: "metadata" }, { Purpose: "payload" }])
                throw new IOException("The persisted Magnet receipt failed to distinguish both connection purposes.");
            Console.WriteLine("I2P downloads offline: SAM refusal, wrong handshake and verified payload distinguished. 53 attempts counted, 48 retained. Metadata and payload attempts, run IDs and legacy receipt reopened.");
        }
        finally
        {
            File.Delete(firstPath);
            File.Delete(secondPath);
            File.Delete(magnetPath);
        }
    }

    private static async Task<string> Download(DownloadFixture session, Engine engine, DownloadItem job, string path,
        byte[] payload, CancellationToken token)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var pacer = new DownloadPacer();
        var transfer = new Engine.Transfer(job.Host, Route, cancellation) { Pacer = pacer };
        string name = await engine.DownloadI2pTorrent(job, transfer, path, (_, _) => { }, 24, 1,
            ct => { ct.ThrowIfCancellationRequested(); return Task.FromResult<II2pDownloadSession>(session); },
            peerExchange: false, dhtEnabled: false, cancellation.Token);
        if (name != "fixture.bin" || !(await File.ReadAllBytesAsync(path, token)).AsSpan().SequenceEqual(payload))
            throw new IOException("The I2P downloader did not reconstruct a byte-identical file in the existing folder.");
        session.AssertExchange();
        Engine.RetainI2pDownload(job, transfer, "Finished");
        var run = job.I2pDownloadRuns!.Last();
        if (run is not { Outcome: "finished", TotalPieces: 1, VerifiedPieces: 1, ReusedBytes: 0,
            Trackers: [{ Event: "started", Code: "accepted" }, { Event: "completed", Code: "accepted" },
                { Event: "stopped", Code: "accepted" }] } || run.PeerBytes != payload.Length)
            throw new IOException("The I2P completion receipt lost verified bytes or the tracker lifecycle.");
        return transfer.TransportRunId;
    }

    private static string Address(string label) =>
        I2pSamSession.HashDestination(SHA256.HashData(Encoding.UTF8.GetBytes(label)));

    private sealed class DownloadFixture(byte[] hash, byte[] data, string[] peers, string validPeer,
        string? rejectedHandshake = null, string? timeoutPeer = null, byte[]? suppliedInfo = null) : II2pDownloadSession, IDisposable
    {
        public bool Ready => true;
        public string Version => "3.2";
        public int SamPort => 7656;
        public int? SamUdpPort => null;
        public string LocalHash { get; } = Address("local");
        public I2pDht? Dht => null;
        public string DhtState => "disabled";
        private readonly List<(string Phase, long Left, long Downloaded)> trackerEvents = [];
        private readonly MemoryStream acceptedWire = new();
        private readonly MemoryStream rejectedWire = new();
        private readonly MemoryStream metadataWire = new();
        private bool metainfoOffered;

        public Task<I2pTorrentTracker.Response> AnnounceDownload(Uri tracker, byte[] infoHash, byte[] id, long left,
            long downloaded, string phase, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (tracker.AbsoluteUri != Tracker || !infoHash.AsSpan().SequenceEqual(hash))
                throw new InvalidOperationException("An unexpected tracker or infohash reached the offline fixture.");
            trackerEvents.Add((phase, left, downloaded));
            return Task.FromResult(new I2pTorrentTracker.Response(
                peers.Select(address => new I2pTorrentTracker.Peer(address, address)).ToArray(), 1, 0, "Simulation"));
        }

        public Task<Stream> Connect(string destination, int remotePort, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (remotePort != 0 || !peers.Contains(destination, StringComparer.Ordinal))
                throw new InvalidOperationException("The simulated SAM bridge received an unexpected target.");
            if (destination == timeoutPeer) throw new OperationCanceledException("Simulated SAM timeout.");
            if (destination != validPeer && destination != rejectedHandshake) throw new IOException("Simulated SAM refusal.");
            var handshake = new byte[68];
            handshake[0] = 19;
            "BitTorrent protocol"u8.CopyTo(handshake.AsSpan(1));
            hash.CopyTo(handshake, 28);
            handshake.AsSpan(48).Fill(42);
            if (destination == rejectedHandshake)
            {
                handshake[28] ^= 1;
                return Task.FromResult<Stream>(new FeatureBatchChecks.DuplexFixture(new(handshake), rejectedWire, ownsInput: true));
            }
            if (suppliedInfo is not null && !metainfoOffered)
            {
                metainfoOffered = true;
                handshake[25] = 0x10;
                byte[] offer = Encoding.ASCII.GetBytes(FormattableString.Invariant($"d1:md11:ut_metadatai7ee13:metadata_sizei{suppliedInfo.Length}ee"));
                byte[] input = [.. handshake, .. Frame([20, 0, .. offer]),
                    .. Frame([20, 1, .. "d8:msg_typei1e5:piecei0ee"u8, .. suppliedInfo])];
                return Task.FromResult<Stream>(new FeatureBatchChecks.DuplexFixture(new(input), metadataWire, ownsInput: true));
            }
            return Task.FromResult<Stream>(new FeatureBatchChecks.DuplexFixture(new(
                [.. handshake, .. Frame([5, 0x80]), .. Frame([1]), .. Frame([7, 0, 0, 0, 0, 0, 0, 0, 0, .. data])]),
                acceptedWire, ownsInput: true));
        }

        internal void AssertExchange()
        {
            byte[] request = new byte[13];
            request[0] = 6;
            BinaryPrimitives.WriteInt32BigEndian(request.AsSpan(9), data.Length);
            byte[] expected = [.. Frame([2]), .. Frame(request)];
            if (acceptedWire.Length < 68 || !acceptedWire.ToArray().AsSpan(68).SequenceEqual(expected) ||
                (rejectedHandshake is not null && rejectedWire.Length != 68) ||
                (suppliedInfo is not null && (metadataWire.Length <= 68 ||
                    metadataWire.ToArray().AsSpan().IndexOf(Frame([20, 7, .. "d8:msg_typei0e5:piecei0ee"u8])) < 68)) ||
                trackerEvents.ToArray() is not [("started", var left, 0), ("completed", 0, var downloaded), ("stopped", 0, var atStop)] ||
                left != (suppliedInfo is null ? data.Length : 1) || downloaded != data.Length || atStop != data.Length)
                throw new IOException("The simulated peers or tracker did not receive the expected download protocol messages.");
        }

        private static byte[] Frame(byte[] payload)
        {
            byte[] frame = new byte[4 + payload.Length];
            BinaryPrimitives.WriteInt32BigEndian(frame, payload.Length);
            payload.CopyTo(frame, 4);
            return frame;
        }

        public void Dispose()
        {
            acceptedWire.Dispose();
            rejectedWire.Dispose();
            metadataWire.Dispose();
        }
    }
}
