using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using MultiTunnelDL.Core;

internal static class LegacyOverlayChecks
{
    internal static async Task AzureusExchange()
    {
        var node = IPEndPoint.Parse("9.9.9.9:2100");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var result = await AzureusDht.Query(node, 4, "fixture", AzureusDht.Key("00112233445566778899aabbccddeeff00112233"),
            (target, _) => target.Equals(node) ? Task.FromResult<Transport.IProxyDatagrams>(new AzureusDatagrams()) :
                throw new InvalidOperationException("The DHT exchange changed the explicitly selected node."),
            deadline.Token);
        if (result is not
            {
                Pong: true, Outcome: "complete", ReportedEndpoint: "4.3.2.1:2100", IgnoredPackets: 2,
                Contacts: [{ Endpoint: "9.9.9.8:2100" }, { Endpoint: "9.9.9.7:2100" }],
                Exchanges: [
                    { Phase: "ping", Status: "answered", IgnoredPackets: 1, DatagramSent: true, FirstReplyAfter: not null, FinalReplyReceived: true },
                    { Phase: "find", Status: "node-error", Error: 1, FinalReplyReceived: false, ReportedEndpoint: "4.3.2.1:2100" },
                    { Phase: "find-retry", Status: "answered", Replies: 2, DuplicatePackets: 1 }
                ]
            })
            throw new Exception("An Azureus DHT exchange did not retain its endpoint retry, continuation and discarded-packet data.");
        var time = DateTimeOffset.FromUnixTimeSeconds(1700000000);
        string receiptId = "00112233445566778899aabbccddeeff";
        var receipt = new AzureusDhtReceipt(receiptId, "biglybt", "lookup", node.ToString(), "route-fixture", "Fixture",
            time, time.AddSeconds(1), "complete", true, result.Contacts.Length, result.Peers.Length, 0, result.Exchanges);
        var later = receipt with { Id = "later", FinishedAt = time.AddSeconds(2), Outcome = "cancelled" };
        var page = Engine.ReadAzureusDhtHistory([receipt, later], 1, 1, failed: false);
        if (page is not { Total: 2, Offset: 1, Items: [{ Exchanges.Length: 3 }] })
            throw new InvalidOperationException("The DHT history must page bounded receipts in descending completion order.");
        var firstPage = Engine.ReadAzureusDhtHistory([receipt, later], new(Limit: 1, Network: "biglybt", Kind: "lookup"), false);
        if (firstPage is not { NextOffset: 1, Revision.Length: 64, Items: [{ Outcome: "cancelled" }] } ||
            Engine.ReadAzureusDhtHistory([receipt, later], new(Outcome: "complete"), false).Items is not [{ Outcome: "complete" }])
            throw new InvalidOperationException("DHT receipts must support stable operation and result filters.");
        try
        {
            Engine.ReadAzureusDhtHistory([receipt], new(Offset: 1, Limit: 1, Network: "biglybt", Kind: "lookup", ExpectedRevision: firstPage.Revision), false);
            throw new InvalidOperationException("A history page was read after its revision changed.");
        }
        catch (AzureusDhtHistoryChangedException) { }
        var one = Engine.FindAzureusDhtReceipt([later, receipt], receiptId.ToUpperInvariant());
        one.Exchanges[0] = one.Exchanges[0] with { DatagramSent = false };
        if (one.Id != receiptId || !page.Items[0].Exchanges[0].DatagramSent)
            throw new InvalidOperationException("An exact DHT receipt lookup mutated a paged receipt.");
        page.Items[0].Exchanges[0] = page.Items[0].Exchanges[0] with { DatagramSent = false };
        if (!receipt.Exchanges[0].DatagramSent) throw new InvalidOperationException("The DHT history may not expose mutable receipt arrays.");

        using var interrupted = new CancellationTokenSource();
        var phases = new List<AzureusDhtExchange>();
        try
        {
            await AzureusDht.Query(node, 4, "fixture", AzureusDht.Key("00112233445566778899aabbccddeeff00112233"),
                (_, _) => Task.FromResult<Transport.IProxyDatagrams>(new AzureusDatagrams(interrupted)),
                interrupted.Token, recordExchange: phases.Add);
            throw new InvalidOperationException("The DHT lookup completed after cancellation.");
        }
        catch (OperationCanceledException) when (interrupted.IsCancellationRequested) { }
        if (phases is not [
            { Phase: "ping", Status: "answered", FinalReplyReceived: true },
            { Phase: "find", Status: "cancelled", DatagramSent: true, FinalReplyReceived: false }])
            throw new InvalidOperationException("An interrupted DHT lookup lost its completed or in-flight phase.");
    }

    private sealed class AzureusDatagrams(CancellationTokenSource? cancelOnFind = null) : Transport.IProxyDatagrams
    {
        private readonly Queue<byte[]> incoming = new();

        public Task SendPacket(byte[] packet, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            uint action = BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(8));
            byte[] Reply(uint responseAction, int network = 4)
            {
                byte[] bytes = new byte[27];
                BinaryPrimitives.WriteUInt32BigEndian(bytes, responseAction);
                packet.AsSpan(12, 4).CopyTo(bytes.AsSpan(4));
                packet.AsSpan(0, 8).CopyTo(bytes.AsSpan(8));
                bytes[16] = 51;
                BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(18), network);
                return bytes;
            }
            if (action == AzureusDht.PingRequest)
            {
                incoming.Enqueue(Reply(AzureusDht.PingReply));
                incoming.Enqueue([.. Reply(AzureusDht.PingReply), 0]);
            }
            else if (cancelOnFind is not null) cancelOnFind.Cancel();
            else if (packet.AsSpan(24, 4).SequenceEqual(new byte[4]))
                incoming.Enqueue([.. Reply(AzureusDht.ErrorReply), 0, 0, 0, 1, 4, 4, 3, 2, 1, 8, 52]);
            else
            {
                if (!packet.AsSpan(24, 6).SequenceEqual(new byte[] { 4, 3, 2, 1, 8, 52 }))
                    throw new InvalidOperationException("The retried DHT request omitted the reported origin.");
                byte[] first = [.. Reply(AzureusDht.FindReply), 1, 0, 0, 1, 1, 51, 4, 9, 9, 9, 8, 8, 52, 0];
                incoming.Enqueue(first);
                incoming.Enqueue(first);
                incoming.Enqueue([.. Reply(AzureusDht.FindReply), 0, 0, 0, 1, 1, 51, 4, 9, 9, 9, 7, 8, 52, 0]);
            }
            return Task.CompletedTask;
        }

        public Task<byte[]> ReceivePacket(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            return Task.FromResult(incoming.Dequeue());
        }

        public Task<byte[]> Exchange(byte[] packet, uint? transaction, CancellationToken token) => throw new NotSupportedException();
        public void Dispose() { }
    }

    internal static async Task BiglyBtChatExchange()
    {
        var selection = new BiglyBtSwarmSelection("00112233445566778899aabbccddeeff00112233", "I2P", "Test", ["one"]);
        var swarm = Engine.PreviewBiglyBtSwarm(selection);
        if (!swarm.NeedsI2pDht || swarm.Revision is null ||
            Engine.PreviewBiglyBtSwarm(selection with { ExpectedRevision = swarm.Revision }).Magnet != swarm.Magnet)
            throw new InvalidOperationException("The preview must return the exact I2P swarm selection and its discovery requirement.");
        try
        {
            _ = Engine.PreviewBiglyBtSwarm(selection with { Network = "Public", ExpectedRevision = swarm.Revision });
            throw new InvalidOperationException("A reviewed I2P swarm must not be silently changed to Public.");
        }
        catch (BiglyBtSwarmRevisionException) { }
        var suggestion = new BiglyBtSwarmSuggestion("Test", selection.Hash, null, null, 1, 0, ["I2P"], ["one"], null);
        var source = new AzureusDhtReceipt("00112233445566778899aabbccddeeff", "BiglyBT", "related", "fixture", "route", "Route",
            DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, "complete", true, 0, 0, 1, [])
        {
            SuggestionRevisions = BiglyBtSwarm.RetainSuggestionRevisions([suggestion]),
            StoredSuggestions = [suggestion], StoredSuggestionCount = 1
        };
        var reloaded = System.Text.Json.JsonSerializer.Deserialize<AzureusDhtReceipt>(
            System.Text.Json.JsonSerializer.Serialize(source, Storage.Json), Storage.Json)!;
        var suggestions = Engine.ReadBiglyBtStoredSuggestions([reloaded], new(source.Id, SwarmNetwork: "i2p"));
        if (suggestions is not { Available: true, Total: 1, Items: [{ Choices: [var choice] }] } ||
            choice.SourceReceiptId != source.Id || choice.ExpectedRevision != swarm.Revision ||
            Engine.ReadBiglyBtStoredSuggestions([reloaded], new(source.Id, SwarmNetwork: "public")).Total != 0 ||
            Engine.ReadBiglyBtStoredSuggestions([source with { StoredSuggestions = null }], new(source.Id)).Available)
            throw new InvalidOperationException("Restored BiglyBT suggestions must keep their network, receipt and reviewed revision.");
        var publicSelection = selection with { Network = "Public", SourceReceiptId = null, ExpectedRevision = null };
        var storedSelection = selection with { SourceReceiptId = source.Id };
        var batch = new BiglyBtSwarmBatchInput([publicSelection, storedSelection]);
        var reviewedBatch = Engine.DescribeBiglyBtSwarmBatch(batch, [source]);
        if (reviewedBatch.Items is not [{ Network: "Public", SourceReceiptId: null }, { Network: "I2P" } retained] || retained.SourceReceiptId != source.Id)
            throw new InvalidOperationException("A BiglyBT batch must preserve both selected networks and the relevant DHT receipt.");
        try
        {
            Engine.DescribeBiglyBtSwarmBatch(new([storedSelection, publicSelection], reviewedBatch.Revision), [source]);
            throw new InvalidOperationException("A reordered batch was accepted under the earlier revision.");
        }
        catch (BiglyBtSwarmRevisionException) { }
        if (Engine.ReviewBiglyBtSwarm(selection, source).SourceReceiptId != source.Id)
            throw new InvalidOperationException("The stored suggestion must match the selected network, hash and tags.");
        try
        {
            _ = Engine.ReviewBiglyBtSwarm(selection with { Network = "Public" }, source);
            throw new InvalidOperationException("A stored I2P suggestion was accepted as a Public suggestion.");
        }
        catch (BiglyBtSwarmSourceException) { }
        var chat = BiglyBtChat.Parse("chat:anon?key=%20R%C3%A4ume+%26+%2B%20");
        if (chat is not { Network: "I2P", Channel: " Räume & + " } || BiglyBtChat.Parse(chat.BiglyBtUri) != chat)
            throw new Exception("An explicit BiglyBT channel key did not preserve UTF-8, spaces or literal delimiters.");
        foreach (var invalid in new[] { "chat:?key=%FF", "chat:?key=room&format=rss", "chat:?key=%0D" })
        {
            try { _ = BiglyBtChat.Parse(invalid); }
            catch (FormatException) { continue; }
            throw new Exception("The BiglyBT handoff accepted an invalid channel or an extra command option.");
        }
        var preview = BiglyBtChat.Preview(chat, 6880);
        if (preview.Revision != BiglyBtChat.Preview(chat.BiglyBtUri, 6880).Revision ||
            preview.Revision == BiglyBtChat.Preview(chat, 6881).Revision)
            throw new InvalidOperationException("The chat revision must pin the canonical channel and the selected local port.");
        var trimmed = BiglyBtChat.Create(chat.Network, chat.Channel);
        if (preview.Channel != chat.Channel || preview.ChatUri != chat.ChatUri || preview.BiglyBtUri != chat.BiglyBtUri ||
            preview.Revision == BiglyBtChat.Preview(trimmed, 6880).Revision)
            throw new InvalidOperationException("Previewing a channel key with escaped edge spaces must bind the exact link that will be sent.");
        if (BiglyBtChat.ConfirmPreview(chat, 6880, preview.Revision) != preview)
            throw new InvalidOperationException("The exact preview must still be accepted at the approved port.");
        foreach (var (link, port) in new[] { (trimmed, 6880), (chat, 6881) })
        {
            try
            {
                _ = BiglyBtChat.ConfirmPreview(link, port, preview.Revision);
                throw new InvalidOperationException("The former preview was accepted for a changed channel or port.");
            }
            catch (BiglyBtChatRevisionException) { }
        }
        var spoofed = chat with { ChatUri = "chat:?Changed", BiglyBtUri = "azplug:?id=different" };
        if (BiglyBtChat.Preview(spoofed, preview.LocalPort) != preview ||
            new BiglyBtChatTransferException("fixture", "send", "incomplete").RequestState != "uncertain" ||
            new BiglyBtChatTransferException("fixture", "connect", "incomplete").RequestState != "not-sent")
            throw new Exception("The chat preview or request-state evidence was not canonical.");
        using var stream = new BiglyBtStartStream(chat, "Azureus Start Server Access;"u8.ToArray());
        await BiglyBtChat.Handoff(stream, chat, CancellationToken.None);
        await ExpectAcknowledgementFailure("Another Start Server Access;"u8.ToArray(), "biglybt_chat_ack_invalid");
        await ExpectAcknowledgementFailure("Azureus Start Server"u8.ToArray(), "biglybt_chat_ack_missing");

        async Task ExpectAcknowledgementFailure(byte[] response, string code)
        {
            using var invalid = new BiglyBtStartStream(chat, response);
            try { await BiglyBtChat.Handoff(invalid, chat, CancellationToken.None); }
            catch (BiglyBtChatTransferException error) when (error.Code == code && error is
                { Phase: "acknowledgement", RequestState: "sent", RequestSentAt: not null }) { return; }
            throw new InvalidOperationException($"Expected the BiglyBT handoff to return {code}.");
        }
    }

    private sealed class BiglyBtStartStream(BiglyBtChatLink link, byte[] response) : MemoryStream(response, writable: false)
    {
        private bool requested;

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!buffer.Span.SequenceEqual(BiglyBtChat.Request(link)))
                throw new InvalidOperationException("The local BiglyBT server did not receive the expected channel request.");
            requested = true;
            return ValueTask.CompletedTask;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!requested) throw new InvalidOperationException("The local BiglyBT client waited for a response before sending its request.");
            return base.ReadAsync(buffer, cancellationToken);
        }
    }

    internal static void Run()
    {
        I2pDiscoveryChecks.Run();
        const string hash = "00112233445566778899aabbccddeeff00112233";
        byte[] id = Convert.FromHexString(hash);
        byte[] key = AzureusDht.Key(hash);
        var request = new AzureusDht.Envelope(0x8000010203040506UL, 0x20304050, 4, AzureusDht.FindRequest);
        byte[] encoded = AzureusDht.Request(request, IPEndPoint.Parse("1.2.3.4:2100"), 0x01020304, 0x0123456789, key);
        if (encoded.Length != 66 || encoded[16] != 51 || encoded[22] != 51 || encoded[23] != 4 ||
            BinaryPrimitives.ReadUInt16BigEndian(encoded.AsSpan(28)) != 2100 ||
            encoded[42] != 0 || encoded[43] != 20 || !encoded.AsSpan(44, 20).SequenceEqual(SHA1.HashData(id)))
            throw new Exception("The Azureus DHT query header or encoded key is incorrect.");

        byte[] reply = new byte[27];
        BinaryPrimitives.WriteUInt32BigEndian(reply, AzureusDht.FindReply);
        BinaryPrimitives.WriteUInt32BigEndian(reply.AsSpan(4), request.Transaction);
        BinaryPrimitives.WriteUInt64BigEndian(reply.AsSpan(8), request.Connection);
        reply[16] = 51;
        BinaryPrimitives.WriteInt32BigEndian(reply.AsSpan(18), 4);
        byte[] contacts = [.. reply, 0, 0, 0, 2, 1, 51, 4, 1, 2, 3, 4, 8, 52, 1, 51, 4, 127, 0, 0, 1, 8, 52, 0];
        var parsed = AzureusDht.Parse(contacts, request);
        if (parsed?.Contacts is not [{ Endpoint: "1.2.3.4:2100" }] || AzureusDht.Parse(contacts, request with { Network = 0 }) is not null ||
            AzureusDht.Parse(contacts.AsSpan(0, contacts.Length - 1), request) is not null)
            throw new Exception("The Azureus DHT decoder accepted a different network, private contact or truncated record.");

        string suggestionData = "d1:d6:Sample1:h20:" + Encoding.Latin1.GetString(id) + "1:o" + "i1e1:ri1e1:si64e1:zi2ee";
        byte[] suggestionBytes = Encoding.Latin1.GetBytes(suggestionData);
        var suggestion = BiglyBtSwarm.Decode(suggestionBytes);
        if (suggestion is not { Title: "Sample", Bytes: 64, Seeders: 2, Magnet: { } magnet, I2pMagnet: null } ||
            Torrent.MagnetId(magnet) != hash ||
            WithNetwork("i2e") is not { Magnet: null, I2pMagnet: string overlay } || Torrent.I2pMagnetId(overlay) != hash ||
            WithNetwork("i3e") is not { Magnet: not null, I2pMagnet: not null } ||
            WithNetwork("i4e") is not { Magnet: null, I2pMagnet: null } ||
            WithNetwork("i-1e") is not null || WithNetwork("i9e") is not null || WithNetwork("1:1") is not null ||
            !BiglyBtSwarm.AssociationKey(hash).SequenceEqual(SHA1.HashData(Encoding.ASCII.GetBytes("az:rcm:assoc:" + hash.ToUpperInvariant()))))
            throw new Exception("Swarm suggestions lost their metadata or created a public link for an I2P-only result.");

        var merged = BiglyBtSwarm.Collect([suggestion, WithNetwork("i2e")!, WithNetwork("i3e")!]);
        if (merged is not [
            { Networks: ["I2P"], Magnet: null, I2pMagnet: not null, Reports: 2 },
            { Networks: ["Public"], Magnet: not null, I2pMagnet: null, Reports: 2 }
        ])
            throw new Exception("One BiglyBT identity did not remain two independently selectable network variants.");
        var review = Engine.PreviewBiglyBtSwarm(new(hash, "I2P", "Sample", ["test", "Test"]));
        if (review.Kind != Engine.I2pTorrentKind || !Torrent.IsI2pMagnet(review.Magnet) || review.Tags is not ["test"])
            throw new Exception("Preparing a swarm suggestion lost its I2P route or selected tags.");

        BiglyBtSwarmSuggestion? WithNetwork(string network) =>
            BiglyBtSwarm.Decode(Encoding.Latin1.GetBytes(suggestionData.Replace("1:oi1e", "1:o" + network)));

        if (I2pSamSession.Field("STREAM STATUS MESSAGE=\"simulated RESULT=OK\"", "RESULT") is not null ||
            I2pSamSession.Field("SESSION STATUS MESSAGE=\"status delayed\" RESULT=I2P_ERROR", "RESULT") != "I2P_ERROR")
            throw new Exception("A quoted SAM message was treated as a protocol result.");

        byte[] destinationHash = Enumerable.Repeat((byte)0x31, 32).ToArray();
        string b32 = I2pSamSession.HashDestination(destinationHash);
        byte[] tracker = [.. "d5:peers32:"u8, .. destinationHash, .. "e"u8];
        var peers = I2pTorrentTracker.Parse(tracker, "");
        if (peers.Peers is not [{ Label: var endpoint }] || endpoint != b32 || b32.Length != 60 ||
            I2pTorrentTracker.Parse(tracker, b32).Peers.Length != 0)
            throw new Exception("I2P compact replies did not preserve the destination or remove the local peer.");
        var announce = I2pTorrentTracker.AnnounceUri(new("http://tracker.example.i2p/announce"), new string('A', 516), id, id, 80, 0, "started");
        if (announce.IdnHost != "tracker.example.i2p" || !announce.Query.Contains("&compact=1", StringComparison.Ordinal) ||
            !announce.Query.Contains("&left=80", StringComparison.Ordinal) ||
            I2pTorrentTracker.Eligible(new("https://tracker.example.org/announce")))
            throw new Exception("The I2P tracker builder allowed a public destination or lost binary announce fields.");

        var reviewedTracker = I2pTorrentTracker.AnnounceUri(new("http://tracker.example.i2p/announce?passkey=a%2Bb&left=99&%65vent=stopped&x=1"),
            new string('A', 516), id, id, 80, 0, "started");
        if (!reviewedTracker.Query.Contains("passkey=a%2Bb", StringComparison.OrdinalIgnoreCase) ||
            !reviewedTracker.Query.Contains("x=1", StringComparison.Ordinal) ||
            reviewedTracker.Query.Contains("left=99", StringComparison.Ordinal) ||
            reviewedTracker.Query.Contains("stopped", StringComparison.Ordinal) ||
            !reviewedTracker.Query.Contains("event=started", StringComparison.Ordinal))
            throw new InvalidOperationException("An I2P announce must preserve tracker-specific query values and replace owned fields.");
        var now = DateTimeOffset.UnixEpoch;
        var wait = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromMinutes(17));
        if (Torrent.TrackerRetryAt(HttpStatusCode.TooManyRequests, wait, now) != now.AddMinutes(17) ||
            Torrent.TrackerRetryAt(HttpStatusCode.ServiceUnavailable,
                new System.Net.Http.Headers.RetryConditionHeaderValue(now.AddHours(3)), now) != now.AddHours(3) ||
            Torrent.TrackerRetryAt(HttpStatusCode.Forbidden, wait, now) is not null)
            throw new InvalidOperationException("I2P retry hints must preserve a valid server deadline only for temporary HTTP failures.");
        var completed = I2pTorrentTracker.AnnounceUri(new(announce.GetLeftPart(UriPartial.Path)), new string('A', 516), id, id, 0, 48, "completed");
        if (!completed.Query.Contains("&event=completed", StringComparison.Ordinal) ||
            !completed.Query.Contains("&numwant=0", StringComparison.Ordinal) ||
            !completed.Query.Contains("&downloaded=48&left=0", StringComparison.Ordinal))
            throw new Exception("A completed I2P tracker event must report actual downloaded bytes and no new peer request.");

        byte[] fullDestination = new byte[387];
        fullDestination[0] = 0xbd;
        string encodedDestination = Convert.ToBase64String(fullDestination).Replace('+', '-').Replace('/', '~');
        string destinationUrl = "http://" + encodedDestination + ".i2p:8080/announce?filter=1";
        var destinationTracker = I2pTorrentTracker.DestinationUrl(destinationUrl);
        if (destinationTracker is null || destinationTracker.IdnHost != I2pSamSession.HashDestination(SHA256.HashData(fullDestination)) ||
            destinationTracker.Port != 8080 || destinationTracker.Query != "?filter=1")
            throw new Exception("The I2P tracker lost its full destination, port or query during parsing.");

        string magnetPrefix = "magnet:?xt=urn:btih:" + hash;
        string i2pMagnet = magnetPrefix + "&tr=" + Uri.EscapeDataString(announce.GetLeftPart(UriPartial.Path));
        string publicMagnet = i2pMagnet + "&net=Public&tr=https%3A%2F%2Ftracker.example.org%2Fannounce";
        if (!Torrent.IsI2pMagnet(i2pMagnet) || Torrent.I2pMagnetId(i2pMagnet) != hash ||
            Torrent.IsI2pMagnet(publicMagnet) || Torrent.MagnetId(publicMagnet) != hash ||
            !Torrent.PrefersV2("magnet:?xt=urn:btmh:1220" + new string('a', 64) + "&net=I2P&tr=" +
                Uri.EscapeDataString(announce.GetLeftPart(UriPartial.Path))))
            throw new Exception("Magnet identities or discovery crossed the I2P and public routes.");
        try
        {
            _ = Torrent.MagnetId(i2pMagnet);
            throw new Exception("The public Torrent API accepted an I2P-only magnet.");
        }
        catch (FormatException) { }

        var results = Engine.MergeSearchHits([
            new("Overlay", "I2P", "torrent", i2pMagnet, 10, InfoHash: hash),
            new("Public", "Tracker", "torrent", publicMagnet, 10, InfoHash: hash)
        ]);
        if (results.Length != 2 || results.Any(result => result.OtherSources is { Length: > 0 }))
            throw new Exception("Search merged incompatible I2P and public routes by the same infohash.");

        const string channel = "Example & Probe; I2P";
        var chat = BiglyBtChat.Create("i2p", channel);
        string command = Encoding.UTF8.GetString(BiglyBtChat.Request(chat));
        if (BiglyBtChat.Parse(chat.BiglyBtUri) != chat || !command.Contains(";args;azplug:?id=azbuddy&&arg=", StringComparison.Ordinal) ||
            command.Count(letter => letter == '\n') != 1)
            throw new Exception("The local BiglyBT handoff changed the channel or did not escape its argument.");
    }
}
