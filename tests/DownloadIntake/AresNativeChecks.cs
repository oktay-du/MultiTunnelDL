using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using MultiTunnelDL.Core;

internal static class AresNativeChecks
{
    internal static async Task Run(string directory)
    {
        const ushort id = 0x4321;
        ushort port = 4567;
        byte[] payload = "abcdef"u8.ToArray();
        byte[] digest = SHA1.HashData(payload);
        var node = new IPEndPoint(IPAddress.Parse("8.8.4.4"), port);
        ushort peerPort = 6346;
        byte[] hit =
        [
            0, 0x21, 0x43, 8, 8, 4, 4, 0xd7, 0x11, 1, 1, 1, 1, 0xca, 0x18, 0x61,
            .. "fixture-peer\0"u8, 0, 0, 0, 0, 0, 6, 6, 0, 0, 0, .. digest,
            .. ".pdf\0"u8, 1, .. "Fixture\0"u8, 4, 4, .. "de\0"u8, 16, .. "Fixture.pdf\0"u8
        ];
        using var input = new MemoryStream([.. Frame(60, new byte[21]), .. Frame(1, []),
            .. Frame(18, hit), .. Frame(19, [0x21, 0x43, 4])]);
        using var output = new MemoryStream();
        using var wire = new FeatureBatchChecks.DuplexFixture(input, output);
        var session = await AresSupernode.Connect(wire, node, "Fixture", default);
        if (session.Receipt != new AresConnectReceipt("8.8.4.4:4567", "Fixture"))
            throw new InvalidOperationException("The saved Ares endpoint should confirm the supported leaf login.");
        byte[] query = AresSupernode.QueryBytes("Fixture", id);
        if (await session.Search(query, default) is not [{ Name: "Fixture.pdf", Language: "de", Peer: "1.1.1.1:6346" } result] ||
            AresSupernode.DecodeHit(hit, id + 1) is not null)
            throw new InvalidOperationException("Ares must associate a result with the current lead query and preserve the source.");
        var sent = output.ToArray();
        if (!sent.AsSpan().StartsWith(new byte[] { 3, 0, 90, 6, 6, 5 }) ||
            !sent.AsSpan().EndsWith(new byte[] { 2, 0, 12, 0x21, 0x43 }))
            throw new InvalidOperationException("The Ares search should use the documented negotiation and stop frames.");

        var first = new IPEndPoint(IPAddress.Parse("1.1.1.1"), peerPort);
        var second = new IPEndPoint(IPAddress.Parse("9.9.9.9"), peerPort);
        string link = AresLink.EncodeFile(result.Name, result.Size, digest, [first, second]);
        var file = AresDownload.Describe(link);
        if (!file.Peers.SequenceEqual([first, second]))
            throw new InvalidOperationException("Both selected Ares peers must survive the link's round trip.");
        var selected = Engine.SelectAresSources(new(link, [second.ToString()]));
        if (selected.Sha1 != file.Sha1 || selected.Bytes != file.Size || !AresDownload.Describe(selected.DownloadLink).Peers.SequenceEqual([second]))
            throw new InvalidOperationException("The Ares source selection preserves the original file identity and explicit subset.");
        try
        {
            _ = Engine.SelectAresSources(new(link, ["8.8.4.4:1234"]));
            throw new InvalidOperationException("An endpoint outside the reviewed Ares link was accepted.");
        }
        catch (FormatException) { }
        var seen = new List<IPEndPoint>();
        using var pacer = new DownloadPacer();
        string staging = Path.Combine(directory, ".dna-ares-fixture.part");
        AresDownloadEvidence? proof = null;
        await AresDownload.Save(Open, file, "Fixture", staging, (_, _) => { }, pacer, default, report => proof = report);
        if (!seen.SequenceEqual([first, second]) || !(await File.ReadAllBytesAsync(staging)).AsSpan().SequenceEqual(payload) ||
            proof?.Rounds is not [{ State: "verified", ReusedPrefixBytes: 0, Verification: { Sha1Matches: true, Bytes: 6 } verification,
                Sources: [{ WrittenRanges: 1, WrittenBytes: 3 }, { WrittenRanges: 1, WrittenBytes: 3 }] }] ||
            verification.Sha256 != Convert.ToHexStringLower(SHA256.HashData(payload)))
            throw new InvalidOperationException("Two Ares sources must produce a byte-identical SHA-1-checked file.");
        await using var engine = new Engine(false, allowLocalTestProxy: false, offlineFixture: true);
        var drafts = await engine.PrepareDownloads([new(link)], default);
        if (drafts is not [{ Kind: "ares", FileName: "Fixture.pdf" }] ||
            engine.PlanDownloads(drafts).Single().Routes.Any(route => route.Id == "direct"))
            throw new InvalidOperationException("An Ares input must use its native download kind and exclude the direct route.");
        var reviewed = new AresSourceSelection(link, [second.ToString()], ExpectedRevision: selected.Revision);
        try
        {
            await engine.QueueAresSourceSelection(reviewed with { AllowDiscovery = true }, default);
            throw new InvalidOperationException("Changing discovery policy must invalidate the selected source preview.");
        }
        catch (AresSourceSelectionChangedException) { }
        await engine.QueueAresSourceSelection(reviewed, default);
        var paused = Storage.Read().Jobs.Single(job => job.Kind == "ares" && job.Url == selected.DownloadLink);
        if (paused is not { Status: "Paused", AresAllowDiscovery: false } || engine.TaskDetails(paused.Id).AresSourceDiscoveryAllowed != false)
            throw new InvalidOperationException("The paused Ares task must keep the confirmed endpoints and prohibit extra discovery.");
        await CheckParallelRanges(directory, first, second);
        string interrupted = Path.Combine(directory, ".dna-ares-interrupted.part");
        await AresDownload.Save((peer, _) => Task.FromResult<Stream>(new RangeFixture(0, payload, digest, payload.Length,
            deliveredBytes: peer.Equals(first) ? 2 : null)), file, "Fixture", interrupted, (_, _) => { }, pacer, default, report => proof = report);
        if (proof?.Rounds.Single().RecentRanges is not
                [{ Offset: 0, ReceivedBytes: 2, WrittenBytes: 0, State: "failed" },
                 { Offset: 0, ReceivedBytes: 6, WrittenBytes: 6, State: "written" }] ||
            !File.ReadAllBytes(interrupted).AsSpan().SequenceEqual(payload))
            throw new InvalidOperationException("An incomplete Ares range must count its received bytes without advancing the file.");

        var replaced = new List<IPEndPoint>();
        var recoveredPath = Path.Combine(directory, ".dna-ares-retry.part");
        byte[] wrong = [.. payload];
        wrong[0] ^= 1;
        await AresDownload.Save((peer, _) =>
        {
            replaced.Add(peer);
            return Task.FromResult<Stream>(new RangeFixture(0, peer.Equals(first) ? wrong : payload, digest, payload.Length));
        }, file, "Fixture", recoveredPath, (_, _) => { }, pacer, default, report => proof = report);
        if (!replaced.SequenceEqual([first, second]) || !File.ReadAllBytes(recoveredPath).SequenceEqual(payload) ||
            proof?.Rounds is not [{ State: "hash-mismatch", DiscardedFileBytes: 6 }, { State: "verified", RetryReason: "sha1-mismatch", ReusedPrefixBytes: 0 }])
            throw new InvalidOperationException("A fully corrupt source must give way to a different selected peer.");
        string corrupt = Path.Combine(directory, ".dna-ares-corrupt.part");
        try
        {
            await AresDownload.Save((_, _) => Task.FromResult<Stream>(new RangeFixture(0, wrong, digest, payload.Length)),
                file with { Peers = [first] }, "Fixture", corrupt, (_, _) => { }, pacer, default, report => proof = report);
            throw new InvalidOperationException("A fully corrupt Ares file should be rejected before looking for new sources.");
        }
        catch (AresDownload.IntegrityException) when (new FileInfo(corrupt).Length == 0 &&
            proof?.Rounds is [{ State: "hash-mismatch", DiscardedFileBytes: 6, Verification: { Sha1Matches: false, Bytes: 6 } }]) { }
        var original = new AresTransferFile("Fixture.pdf", 5, Convert.ToHexStringLower(SHA1.HashData("ABCDE"u8)), [first]);
        var exact = new AresSearchFile("Other spelling.pdf", 5, original.Sha1.ToUpperInvariant(), "", second.ToString(), "other");
        var lookup = Engine.MatchAresFileSources(original, "Fixture", "fixture-supernode", new("route", "Fixture route"),
            [exact with { Size = 6 }, exact with { Sha1 = new string('a', 40) }, exact with { Peer = "127.0.0.1:9999" }, exact, exact]);
        if (lookup is not { RouteId: "route", ExistingSources.Length: 1, AddedSources.Length: 1, DownloadLink: { } resolved } ||
            !AresDownload.Describe(resolved).Peers.SequenceEqual([first, second]))
            throw new InvalidOperationException("Search must retain only distinct public TCP endpoints matching both SHA-1 and size.");
        await CheckChat();

        Task<Stream> Open(IPEndPoint peer, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            seen.Add(peer);
            return Task.FromResult<Stream>(new RangeFixture(peer.Equals(first) ? 0 : 3, payload, digest));
        }
    }

    private static async Task CheckParallelRanges(string directory, IPEndPoint first, IPEndPoint second)
    {
        const int block = AresDownload.ChunkBytes;
        byte[] bytes = new byte[block + 5];
        for (int index = 0; index < bytes.Length; index++) bytes[index] = (byte)((index / 7) % 251);
        byte[] hash = SHA1.HashData(bytes);
        var file = new AresTransferFile("Parallel fixture", bytes.Length, Convert.ToHexStringLower(hash), [first, second]);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var pacer = new DownloadPacer();
        var startSecond = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int connections = 0;
        AresDownloadEvidence? receipts = null;
        string staging = Path.Combine(directory, ".dna-ares-parallel.part");
        await AresDownload.Save(Open, file, "Fixture", staging, (_, _) => { }, pacer, stop.Token, result => receipts = result);
        if (connections != 3 || receipts?.Rounds is not [{ PeakParallelRanges: 2, State: "verified", Sources.Length: 2,
            RecentRanges: [
                { Offset: 0, WrittenBytes: block - 3, State: "written" },
                { Offset: block, WrittenBytes: 5, State: "written" },
                { Offset: block - 3, WrittenBytes: 3, State: "written" } ] }] ||
            !(await File.ReadAllBytesAsync(staging, stop.Token)).AsSpan().SequenceEqual(bytes))
            throw new InvalidOperationException("A short first range must be filled before an already received later range is written.");

        async Task<Stream> Open(IPEndPoint peer, CancellationToken token)
        {
            int count = Interlocked.Increment(ref connections);
            if (count == 1)
            {
                if (!peer.Equals(first)) throw new InvalidOperationException("The initial range should use the first source.");
                await startSecond.Task.WaitAsync(token);
                return new RangeFixture(0, bytes, hash, block - 3);
            }
            if (count == 2)
            {
                if (!peer.Equals(second)) throw new InvalidOperationException("The advance range must use a distinct pipeline source.");
                startSecond.SetResult();
                return new RangeFixture(block, bytes, hash, 5);
            }
            return new RangeFixture(block - 3, bytes, hash, 3);
        }
    }

    private static async Task CheckChat()
    {
        using var input = new MemoryStream(
        [
            .. Frame(3, []), .. Frame(32, "Fixture topic"u8.ToArray()),
            .. Frame(30, [.. new byte[19], .. "Besucher\0"u8]),
            .. Frame(10, "Besucher\0Hallo zusammen"u8.ToArray())
        ]);
        using var output = new MemoryStream();
        using var wire = new FeatureBatchChecks.DuplexFixture(input, output);
        var session = await AresChatWire.Connect(wire, "Fixture", default);
        if (await session.Read(default) is not { Kind: "topic", Text: "Fixture topic" } ||
            await session.Read(default) is not { Kind: "participant", Name: "Besucher" } ||
            await session.Read(default) is not { Kind: "message", Name: "Besucher", Text: "Hallo zusammen" })
            throw new InvalidOperationException("The room must distinguish the initial topic, members, and public messages.");
        await session.Send(AresChatWire.MessageBody("Grüße"), default);
        var sent = output.ToArray();
        if (sent[2] != 2 || sent.AsSpan(19, 15).IndexOfAnyExcept((byte)0) >= 0 ||
            !sent.AsSpan().EndsWith(Frame(10, "Grüße"u8.ToArray())))
            throw new InvalidOperationException("Joining Ares must publish no share or client endpoint, and text is sent as UTF-8.");
        using var redirect = new MemoryStream(Frame(6, [8, 8, 4, 4, 53, 0]));
        using var unused = new MemoryStream();
        using var direct = new FeatureBatchChecks.DuplexFixture(redirect, unused);
        try { await AresChatWire.Connect(direct, "Fixture", default); }
        catch (IOException) { return; }
        throw new InvalidOperationException("An Ares room redirect must not implicitly open a second address.");
    }

    private static byte[] Frame(byte code, byte[] payload) =>
        [(byte)payload.Length, (byte)(payload.Length >> 8), code, .. payload];

    private sealed class RangeFixture(int start, byte[] payload, byte[] digest, int length = 3, int? deliveredBytes = null) : MemoryStream
    {
        private bool answered;

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (answered) throw new InvalidOperationException("A fixture accepts one range request.");
            answered = true;
            byte[] request = buffer.ToArray();
            new AresDownload.Cipher(23836, 23712, 5612).Apply(request);
            int offset = request[2] + 5;
            var fields = request.AsSpan(offset);
            new AresDownload.Cipher(16298, 55291, 16125).Apply(fields);
            if (!fields.StartsWith(new byte[] { 1, 3, 0, 50, 1 }) || !fields[10..30].SequenceEqual(digest) ||
                BinaryPrimitives.ReadInt64LittleEndian(fields[^16..]) != start)
                throw new InvalidOperationException("The requested Ares range and SHA-1 must belong to the chosen file.");
            ushort key = BinaryPrimitives.ReadUInt16LittleEndian(fields[5..]);
            string header = FormattableString.Invariant(
                $"HTTP/1.1 206 OK\r\nContent-Length: {length}\r\nContent-Range: bytes={start}-{start + length - 1}/{payload.Length}\r\n\r\n");
            byte[] response = [1, 1, 1, 0, .. Encoding.ASCII.GetBytes(header), .. payload.AsSpan(start, deliveredBytes ?? length)];
            new AresDownload.Cipher(key, 52079, 16826).Apply(response, encode: true);
            base.Write(response);
            Position = 0;
            return ValueTask.CompletedTask;
        }
    }
}
