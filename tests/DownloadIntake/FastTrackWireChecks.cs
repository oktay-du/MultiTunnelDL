using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using MultiTunnelDL.Core;

internal static class FastTrackWireChecks
{
    internal static async Task Run(string directory)
    {
        CheckHeader(0, [0x4b, 0x34, 0x12, 0xab, 0xcd]);
        CheckHeader(1, [0x4b, 0x12, 0xab, 0x34, 0xcd]);
        CheckHeader(2, [0x4b, 0x12, 0xcd, 0xab, 0x34]);
        byte[] query = FastTrackWire.SearchText("Probe", 0x1234, "documents");
        if (!query.SequenceEqual(new byte[] { 0, 1, 0, 200, 0x12, 0x34, 1, 0xa4, 1, 5, 0, 5, 80, 114, 111, 98, 101 }) ||
            !FastTrackWire.SearchText(new string('a', 128), 0x1234, "all").AsSpan(11, 2).SequenceEqual(new byte[] { 0x81, 0 }))
            throw new Exception("The FastTrack query layout or multibyte length is incorrect.");

        const string hash = "00112233445566778899aabbccddeeff00112233";
        byte[] digest = Convert.FromHexString(hash);
        byte[] tags = [2, 0x02, 9, .. "Probe.zip"u8, 0x0e, 9, .. "Documents"u8];
        byte[] reply =
        [
            1, 2, 3, 4, 4, 0xbe, 0x12, 0x34, 0, 2,
            1, 2, 3, 5, 4, 0xbe, 0x60, .. "Peer"u8, 1, .. "KaZaA"u8, 0, .. digest, 1, 0x81, 0, .. tags,
            1, 2, 3, 5, 4, 0xbe, 0x60, 2, .. digest, 1, 0x81, 0, .. tags
        ];
        var files = FastTrackWire.ReadSearchReply(reply, 0x1234);
        if (files.Length != 2 || files.Any(item => item.Nickname != "Peer" || item.Size != 128 ||
            item.Name != "Probe.zip" || item.Hash != hash || item.Endpoint != "1.2.3.5:1214" || item.ContentCategory != ContentCategories.Documents ||
            item.Link is null || FastTrackSource.Parse(item.Link).Peers.Length != 1) ||
            FastTrackWire.ReadSearchReply(reply, 0x4321).Length != 0)
            throw new Exception("A FastTrack search reply lost the query ID, compressed name, size or link.");
        var tried = Enumerable.Range(0, 8).Select(index => new IPEndPoint(IPAddress.Parse("1.2.3.5"), 1214 + index)).ToArray();
        var additional = IPEndPoint.Parse("1.2.3.5:2299");
        var repeated = tried.Append(additional).Select(peer => files[0] with { Endpoint = peer.ToString() }).ToArray();
        var report = new FastTrackSearchReport(new("1.2.3.4:1214", "KaZaA", 0), repeated, true, false, "Fixture");
        var resolved = Engine.ResolveFastTrackFile(FastTrackSource.Parse(files[0].Link!), report, tried);
        if (resolved is not { Matched: 9, Excluded: 8 } || !resolved.Source.Peers.SequenceEqual([additional]))
            throw new InvalidOperationException("An additional FastTrack source after eight known peers must be kept.");
        var offered = FastTrackWire.ReadNodeOffers([1, 2, 3, 5, 4, 0xbe, 12, 35,
            1, 2, 3, 5, 4, 0xbe, 12, 35, 127, 0, 0, 1, 4, 0xbe, 12, 10], "1.2.3.4:1214");
        if (offered.Length != 1 || offered[0] != new FastTrackNodeOffer("1.2.3.5:1214", "1.2.3.4:1214", 12, 35))
            throw new Exception("FastTrack node offers lost provenance or accepted a non-public endpoint.");

        using var response = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new ByteArrayContent(new byte[4]) };
        response.Content.Headers.ContentRange = new ContentRangeHeaderValue(4, 7, 8);
        string resumeHash = new('a', 64);
        const string resumePeer = "8.8.4.4:1234";
        string strongerMarker = "fasttrack-peer:" + resumePeer + "|" + resumeHash;
        if (FastTrackDownload.ReadResumePeer("fasttrack-peer:" + resumePeer, null) != resumePeer ||
            FastTrackDownload.ReadResumePeer(strongerMarker, resumeHash) != resumePeer ||
            FastTrackDownload.ReadResumePeer(strongerMarker, null) is not null ||
            FastTrackDownload.ReadResumePeer(strongerMarker, new string('b', 64)) is not null)
            throw new InvalidOperationException("A cross-peer resume must stay bound to the full expected digest.");
        if (FastTrackDownload.ResponseOffset(response, 4, 8) != 4)
            throw new Exception("A valid resumed FastTrack range was rejected.");
        try
        {
            FastTrackDownload.ResponseOffset(response, 2, 8);
            throw new Exception("A wrong FastTrack resume offset was accepted.");
        }
        catch (FastTrackDownload.PeerFailure error) when (error is { RangeRejected: true, HttpStatus: 206 }) { }

        using var restarted = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[8]) };
        if (FastTrackDownload.ResponseOffset(restarted, 4, 8) != 0)
            throw new Exception("A whole file response was treated as an accepted resume.");
        using var refused = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new ByteArrayContent([]) };
        refused.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromMinutes(5));
        refused.Content.Headers.ContentEncoding.Add("gzip");
        try
        {
            FastTrackDownload.ResponseOffset(refused, 0, 8);
            throw new Exception("A remote queue response was accepted as file content.");
        }
        catch (FastTrackDownload.PeerFailure error) when (error.Message.Contains("queue", StringComparison.Ordinal) &&
            error is { HttpStatus: 503, RetryAt: { } retry } && retry > DateTimeOffset.UtcNow.AddMinutes(4)) { }

        var retryDay = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddDays(2).ToUnixTimeSeconds());
        refused.Headers.RetryAfter = new RetryConditionHeaderValue(retryDay);
        try
        {
            FastTrackDownload.ResponseOffset(refused, 0, 8);
            throw new Exception("An absolute retry deadline was accepted as file content.");
        }
        catch (FastTrackDownload.PeerFailure error) when (error.RetryAt == retryDay) { }

        var bytes = new byte[2 * 32768 + 3];
        bytes[^1] = 0x35;
        byte[] left = MD5.HashData(bytes.AsSpan(0, 32768));
        byte[] middle = MD5.HashData(bytes.AsSpan(32768, 32768));
        byte[] right = MD5.HashData(bytes.AsSpan(2 * 32768));
        byte[] root = MD5.HashData([.. MD5.HashData([.. left, .. middle]), .. MD5.HashData(right)]);
        using var input = new MemoryStream(bytes);
        if (await FastTrackMd5Tree.Root(input, CancellationToken.None) != Convert.ToHexStringLower(root))
            throw new Exception("FastTrack MD5 tree did not promote the unpaired leaf correctly.");

        var legacy = await FastTrackIdentity.Read(input, "fixture.bin", default);
        var protectedFile = FastTrackSource.ForIdentity(legacy.HashHex + Convert.ToHexStringLower(root), bytes.Length, "fixture.bin");
        string expectedSha = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var validated = await FastTrackDownload.CheckContent(input, protectedFile, "fixture-peer", expectedSha, default);
        var rejected = await FastTrackDownload.CheckContent(input, protectedFile, "fixture-peer", new string('0', 64), default);
        if (validated.Receipt is not { Md5TreeMatched: true, Sha256: { } observed, Verification.Outcome: "verified" } || observed != expectedSha ||
            rejected.Receipt is not null || rejected.ObservedSha != expectedSha || rejected.Verification is not { Outcome: "sha256-mismatch" })
            throw new InvalidOperationException("A FastTrack candidate must satisfy the supplied full-file SHA-256 before it can be accepted.");
        var wrongTree = await FastTrackDownload.CheckContent(input, protectedFile with { Md5Tree = new string('0', 32) },
            "fixture-peer", expectedSha, default);
        if (wrongTree is not { Receipt: null, Verification: { Outcome: "md5tree-mismatch", Md5Tree: not null } } ||
            wrongTree.Verification.Sha256 != expectedSha)
            throw new InvalidOperationException("A mismatched tree must stay distinct from the SHA-256 observed in the same file pass.");

        string staging = Path.Combine(directory, "fasttrack-range.part");
        const int prefix = 4096;
        await File.WriteAllBytesAsync(staging, bytes[..prefix]);
        byte[] fullResponse = bytes.ToArray();
        fullResponse[0] = 0xff;
        byte[] header = System.Text.Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Length: {fullResponse.Length}\r\nConnection: close\r\n\r\n");
        using var requests = new MemoryStream();
        using var pacer = new DownloadPacer();
        var attempts = new List<FastTrackPeerAttempt>();
        var result = await FastTrackDownload.Save((_, _) => Task.FromResult<Stream>(
            new FeatureBatchChecks.DuplexFixture(new MemoryStream([.. header, .. fullResponse]), requests)),
            protectedFile.WithPeers([IPEndPoint.Parse(resumePeer)]), "Fixture", staging, "fasttrack-peer:" + resumePeer + "|" + expectedSha,
            _ => { }, (_, _) => { }, pacer, attempts.Add, default, expectedSha256: expectedSha);
        if (result.ReusedBytes != prefix || result.Sha256 != expectedSha || !File.ReadAllBytes(staging).SequenceEqual(bytes) ||
            attempts is not [{ HttpStatus: 200, Offset: 0, RequestedOffset: prefix, IgnoredDuplicateBytes: prefix }])
            throw new InvalidOperationException("A full FastTrack response must keep the previously staged bytes under the required SHA-256.");

        var checkedFile = await Engine.VerifyFastTrackFile(new(staging, protectedFile.Link, expectedSha), default);
        if (checkedFile is not { Outcome: "verified", Md5Tree: not null } || checkedFile.Sha256 != expectedSha || checkedFile.Hash != protectedFile.Hash)
            throw new InvalidOperationException("The local FastTrack verification must share the download integrity checks.");
        await using var engine = new Engine(false, allowLocalTestProxy: false, offlineFixture: true);
        var classified = (await engine.PrepareSearchHit(Engine.DescribeFastTrackHit(files[0]), CancellationToken.None)).Single();
        if (classified.Category != ContentCategories.Documents)
            throw new Exception("The FastTrack entry lost its server-reported category in the shared intake.");
        await engine.AddSearchHit("fasttrack", files[0].Link!, "Test-Fixture");
        var task = engine.ListTasks("paused").Single();
        if (task.Protocol != "fasttrack" || task.SearchSource != "Test-Fixture" ||
            FastTrackSource.Parse(engine.TaskDetails(task.Id).Source).Peers.Length != 1)
            throw new Exception("The FastTrack search intake failed to queue the exact file and peer paused.");
    }

    private static void CheckHeader(uint state, byte[] expected)
    {
        byte[] bytes = FastTrackWire.Header(state, 0x1234, 0xabcd);
        if (!bytes.SequenceEqual(expected) || FastTrackWire.HeaderFields(state, bytes.AsSpan(1)) != (0x1234, 0xabcd))
            throw new Exception("A FastTrack header permutation is incorrect.");
    }
}
