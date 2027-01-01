using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
using MultiTunnelDL.Core;

internal static class WinMxWpnChecks
{
    internal static async Task Run(string directory)
    {
        const uint searchId = 0x04030201;
        byte[] serverBlock = Convert.FromHexString("7C47496ABF7B1368DF88E4C9030D02A1");
        byte[] loginAck = Convert.FromHexString("FFB2313A3E93");
        if (!WinMxWpnCipher.ReadSecondaryServerKeys(serverBlock, out uint send, out uint receive) ||
            send != 0x130ddf9e || receive != 0x7b886abc)
            throw new InvalidOperationException("The secondary server key block must derive both directional keys.");
        byte[] damagedKey = [.. serverBlock];
        damagedKey[3] ^= 1;
        if (WinMxWpnCipher.ReadSecondaryServerKeys(damagedKey, out _, out _))
            throw new InvalidOperationException("A damaged secondary key block must be rejected before login.");
        byte[] payload = "abc"u8.ToArray();
        byte[] mxHash = new byte[20];
        mxHash[16] = 3;
        byte[] hit = [1, 2, 3, 4, 1, 1, 1, 1, 0x39, 0x30, 0, 0, 0, 0, 0,
            .. "C:\\Share\\fixture.bin\0"u8, .. mxHash, 3, 0, 0, 0,
            0, 0, 0, 0, 0, 0, .. "peer_00001\0"u8, .. "9001 1 available\0"u8];
        byte[] encryptedHit = Frame(0x177a, hit);
        var serverCipher = new WinMxWpnCipher(receive);
        byte[] clearAck = [0x60, 4, 2, 0, 42, 0];
        serverCipher.Encode(clearAck);
        if (!clearAck.AsSpan().SequenceEqual(loginAck))
            throw new InvalidOperationException("The first encoded WPN frame must match the known wire bytes.");
        serverCipher.Encode(encryptedHit);
        using var input = new MemoryStream([0x31, .. serverBlock, .. loginAck, .. encryptedHit]);
        using var output = new MemoryStream();
        using var wire = new FeatureBatchChecks.DuplexFixture(input, output);
        var primary = new IPEndPoint(IPAddress.Parse("8.8.4.4"), 6346);
        var session = await WinMxWpnClient.Connect(wire, primary, "Fixture", default);
        if (session.Peer.Nickname != "Fixture_00042") throw new InvalidOperationException("The WPN login ID must become the assigned nickname.");
        byte[] query = WinMxWpnClient.SearchBody("fixture");
        BinaryPrimitives.WriteUInt32LittleEndian(query, searchId);
        if (WinMxWpnClient.DecodeHit(hit, searchId + 1, primary.ToString()) is not null ||
            await session.Search(query, default) is not [{ UserId: "010101013039", Name: "fixture.bin", Size: 3 } source])
            throw new InvalidOperationException("Only the current WPN search should receive the original peer metadata.");
        if (source.GroupKey == (source with { Nickname = "other_00001" }).GroupKey)
            throw new InvalidOperationException("Length-only MXHash values must keep different peers as separate results.");
        var comparable = source with { Hash = "00112233445566778899aabbccddeeff40000000", Size = 64 };
        if (comparable.GroupKey != (comparable with { Nickname = "other_00001", Hash = comparable.Hash.ToUpperInvariant() }).GroupKey ||
            comparable.GroupKey == (comparable with { Size = 65 }).GroupKey)
            throw new InvalidOperationException("Comparing full MXHash values must preserve size and ignore letter case.");
        var groups = Engine.GroupWinMxWpnHits([comparable, source, comparable with { Nickname = "other_00001" }, source with { Nickname = "other_00001" }]);
        if (groups is not [{ Sources.Length: 2, Size: 64 }, { MxHash: null, Sources.Length: 1 }, { MxHash: null, Sources.Length: 1 }] ||
            groups.Select(group => group.Id).Distinct().Count() != groups.Length)
            throw new InvalidOperationException("Desktop and structured WPN search must share the same strong grouping rules.");
        var grouped = groups[0].Sources;
        if (!WinMxWpnTransfer.ReviewSources(grouped[0], [grouped[0], grouped[1]], null).SequenceEqual(grouped))
            throw new InvalidOperationException("The selected source must remain first and repeated alternatives must be ignored.");
        try
        {
            _ = WinMxWpnTransfer.ReviewSources(grouped[0], [grouped[1] with { Primary = "4.4.4.4:6699" }], null);
            throw new InvalidOperationException("A fallback must not redirect WPN work to a different primary.");
        }
        catch (FormatException) { }
        var settings = new WinMxWpnSettings(true, primary.ToString(), "Fixture");
        var previewInput = new WinMxWpnDownloadInput(grouped[0], Path.Combine(directory, "wpn-reviewed.bin"),
            new string('a', 64), [grouped[1]]);
        var reviewed = Engine.PreviewWinMxWpnDownload(previewInput, settings);
        var refreshed = Engine.PreviewWinMxWpnDownload(previewInput with { Hit = grouped[0] with { Queue = "busy" } }, settings);
        var reordered = Engine.PreviewWinMxWpnDownload(previewInput with { Hit = grouped[1], Alternates = [grouped[0]] }, settings);
        if (reviewed is not { Sources.Length: 2, CanReuseBlocksAcrossSources: true, Revision.Length: 64 } ||
            reviewed.Revision != refreshed.Revision || reviewed.Revision == reordered.Revision || File.Exists(reviewed.Destination))
            throw new InvalidOperationException("A WPN preview must bind the chosen source order without creating an output or binding the transient queue.");
        var sent = output.ToArray();
        var clientDecoder = new WinMxWpnCipher(send);
        clientDecoder.Decode(sent.AsSpan(16));
        if (!sent.AsSpan(16).StartsWith(Frame(0x03e9, [.. "Fixture\0"u8, 0, 0, 0, 0])) ||
            !sent.AsSpan().EndsWith(Frame(0x1775, [1, 2, 3, 4])))
            throw new InvalidOperationException("Secondary login and search stop must use the appropriate WPN frame.");

        byte[] channel = [3, 0, 0, 0, 10, 0, 0, 0, .. "Demo_0808040418CA\0"u8, .. "Test topic\0"u8];
        if (WinMxWpnClient.DecodeRoom(channel) is not { Users: 3, Limit: 10, Topic: "Test topic" } ||
            WinMxWpnClient.DecodeRoom(channel[..^1]) is not null)
            throw new InvalidOperationException("A room reply needs a complete name and topic.");
        byte[] fileEndpoint = [.. "Fixture_00042\0WinMX 010101013039\0peer_00001\0C:\\Share\\fixture.bin\0"u8,
            1, 1, 1, 1, 0x39, 0x30];
        if (WinMxWpnClient.FileEndpoint(fileEndpoint, "other_00042", source) is not null ||
            WinMxWpnClient.FileEndpoint(fileEndpoint, session.Peer.Nickname, source)?.Port != 12345)
            throw new InvalidOperationException("A transfer must belong to the current client and the chosen hit.");

        using var data = new MemoryStream([0x31, (byte)'3', 0, 0, 0, 0, 3, 0, 0, 0, .. payload]);
        using var requests = new MemoryStream();
        using var blockPeer = new FeatureBatchChecks.DuplexFixture(data, requests);
        using var rate = new DownloadPacer();
        string destination = Path.Combine(directory, "wpn-copy.bin");
        string expected = Convert.ToHexString(SHA256.HashData(payload));
        var phases = new List<string>();
        var saved = await WinMxWpnTransfer.Save(blockPeer, source, session.Peer.Nickname, destination, expected, rate, default, phase: phases.Add);
        if (!saved.ExpectedSha256Verified || saved.Verification is not { MxHashMatches: true, Sha256Matches: true } ||
            !phases.SequenceEqual(["negotiating-transfer", "downloading", "verifying", "publishing"]) ||
            !File.ReadAllBytes(destination).AsSpan().SequenceEqual(payload) ||
            !requests.ToArray().AsSpan().EndsWith(new byte[] { 0, 0, 0, 0, 3, 0, 0, 0 }))
            throw new InvalidOperationException("The WPN transfer must request and verify the declared byte range before committing the file.");
        var verifiedLocal = await Engine.VerifyWinMxWpnFile(new(destination, saved.MxHash, saved.Sha256), default);
        if (verifiedLocal.Verification is not { MxHashMatches: true, Sha256Matches: true } || verifiedLocal.Bytes != payload.Length)
            throw new InvalidOperationException("A published WinMX output must match its saved proof on local recheck.");
        string rejected = Path.Combine(directory, "wpn-rejected.bin");
        string differentSha256 = new('0', 64);
        using var wrongSource = new MemoryStream([0x31, (byte)'3', 0, 0, 0, 0, 3, 0, 0, 0, .. payload]);
        using var wrongRequests = new MemoryStream();
        using var wrongPeer = new FeatureBatchChecks.DuplexFixture(wrongSource, wrongRequests);
        try
        {
            _ = await WinMxWpnTransfer.Save(wrongPeer, source, session.Peer.Nickname, rejected, differentSha256, rate, default);
            throw new InvalidOperationException("An incorrect expected SHA-256 was accepted.");
        }
        catch (WinMxWpnTransferException error) when (error.Code == "sha256_mismatch" && !File.Exists(rejected) &&
            error.Verification?.ExpectedSha256 == differentSha256 &&
            error.Verification.Sha256.Equals(expected, StringComparison.OrdinalIgnoreCase)) { }
        string interrupted = Path.Combine(directory, "wpn-interrupted.bin");
        using var shortSource = new MemoryStream([0x31, (byte)'3', 0, 0, 0, 0, 3, 0, 0, 0, payload[0]]);
        using var retryRequests = new MemoryStream();
        using var interruptedPeer = new FeatureBatchChecks.DuplexFixture(shortSource, retryRequests);
        try
        {
            _ = await WinMxWpnTransfer.Save(interruptedPeer, source, session.Peer.Nickname, interrupted, expected, rate, default);
            throw new InvalidOperationException("A partial WPN range was accepted.");
        }
        catch (WinMxWpnTransferException error) when (error.Code == "peer_disconnected" && !File.Exists(interrupted)) { }
        const int firstBlock = 2040;
        byte[] combined = new byte[firstBlock + 5];
        new Random(328).NextBytes(combined);
        string sha = Convert.ToHexString(SHA256.HashData(combined));
        using var hashInput = new MemoryStream(combined);
        var largerHit = source with { Size = combined.Length, Hash = Convert.ToHexString(await WinMxWpnTransfer.ReadMxHash(hashInput, default)) };
        string resumedPath = Path.Combine(directory, "wpn-resumed.bin");
        await using var checkpoint = new WinMxWpnTransfer.Staging(resumedPath);
        byte[] header = [0x31, .. System.Text.Encoding.ASCII.GetBytes("2045")];
        byte[] firstRange = Range(0, firstBlock), tailRange = Range(firstBlock, combined.Length);
        await using var firstPeer = new FeatureBatchChecks.DuplexFixture(new MemoryStream([.. header, .. firstRange, .. combined[..firstBlock]]), new MemoryStream());
        try
        {
            await WinMxWpnTransfer.Save(firstPeer, largerHit, session.Peer.Nickname, resumedPath, sha, rate, default, shared: checkpoint);
            throw new InvalidOperationException("A stopped WPN source returned success.");
        }
        catch (WinMxWpnTransferException error) when (error.Code == "peer_disconnected" && checkpoint.Length == firstBlock) { }
        using var tailRequest = new MemoryStream();
        await using var tailPeer = new FeatureBatchChecks.DuplexFixture(new MemoryStream([.. header, .. tailRange, .. combined[firstBlock..]]), tailRequest);
        var resumed = await WinMxWpnTransfer.Save(tailPeer, largerHit, session.Peer.Nickname, resumedPath, sha, rate, default, shared: checkpoint);
        if (!resumed.ExpectedSha256Verified || resumed.ReusedBytes != firstBlock ||
            !tailRequest.ToArray().AsSpan().EndsWith(tailRange) || !File.ReadAllBytes(resumedPath).SequenceEqual(combined))
            throw new InvalidOperationException("The replacement WPN source must request only the missing range and verify the assembled file.");
        await CheckChat();

        static byte[] Range(int start, int end)
        {
            var body = new byte[8];
            BinaryPrimitives.WriteInt32LittleEndian(body, start);
            BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(4), end);
            return body;
        }
    }

    private static async Task CheckChat()
    {
        const string room = "Demo_0404080818CA";
        const string nick = "Fixture_00042";
        if (WinMxChatWire.RoomEndpoint(room).ToString() != "8.8.4.4:6346")
            throw new InvalidOperationException("The WPN room identifier carries a little-endian IPv4 address and a hex port.");
        try
        {
            _ = WinMxChatWire.RoomEndpoint("Local_0100007F18CA");
            throw new InvalidOperationException("A WPN room identifier must not open a private or loopback endpoint.");
        }
        catch (FormatException) { }

        byte[] keyBlock = new byte[16];
        WinMxWpnCipher.WriteKeyBlock(keyBlock, 0x58);
        if (!WinMxWpnCipher.ReadChatServerKeys(keyBlock, out uint send, out uint receive) ||
            WinMxWpnCipher.ReadSecondaryServerKeys(keyBlock, out _, out _))
            throw new InvalidOperationException("The chat server key block must be distinct from the Secondary server block.");
        var serverCipher = new WinMxWpnCipher(receive);
        byte[] incoming =
        [
            .. Frame(0x0068, []), .. Frame(0x0066, [0x31]),
            .. Frame(0x012c, "Fixture topic\0"u8.ToArray()),
            .. Frame(0x0071, [.. "peer_00043\0"u8, .. new byte[13]]),
            .. Frame(0x00c9, "peer_00043\0Example message\0"u8.ToArray())
        ];
        serverCipher.Encode(incoming);
        using var receiveStream = new MemoryStream([0x31, .. keyBlock, .. incoming]);
        using var sendStream = new MemoryStream();
        using var transport = new FeatureBatchChecks.DuplexFixture(receiveStream, sendStream);
        var chat = await WinMxChatWire.Connect(transport, room, nick, default);
        if (await chat.Read(default) is not { Kind: "topic", Text: "Fixture topic" } ||
            await chat.Read(default) is not { Kind: "participant", Name: "peer_00043" } ||
            await chat.Read(default) is not { Kind: "message", Name: "peer_00043", Text: "Example message" } ||
            WinMxChatWire.Interpret(0x00c9, "peer_00043\0incomplete"u8) is not null)
            throw new InvalidOperationException("The encrypted chat should distinguish participants, topic, and complete messages.");
        await chat.Send(WinMxChatWire.MessageBody("Hello"), default);
        byte[] outgoing = sendStream.ToArray();
        new WinMxWpnCipher(send).Decode(outgoing.AsSpan(16));
        byte[] expected =
        [
            0xed, 0x13, 1, 0, 0x31,
            .. Frame(0x64, [.. "Demo_0404080818CA\0"u8, 0, 0, 255, 255, 255, 255, 255, 255, 0, 0, 0, 0, .. "Fixture_00042\0"u8]),
            .. Frame(0xc8, "Hello\0"u8.ToArray())
        ];
        if (!outgoing.AsSpan(16).SequenceEqual(expected))
            throw new InvalidOperationException("The chat emits the identify, join, and explicit public message frames with no shared files.");
    }

    private static byte[] Frame(ushort type, byte[] body)
    {
        var frame = new byte[body.Length + 4];
        BinaryPrimitives.WriteUInt16LittleEndian(frame, type);
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(2), (ushort)body.Length);
        body.CopyTo(frame, 4);
        return frame;
    }
}
