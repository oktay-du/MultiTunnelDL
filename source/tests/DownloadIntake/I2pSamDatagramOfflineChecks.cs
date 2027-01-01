using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;
using MultiTunnelDL.Core;

internal static class I2pSamDatagramOfflineChecks
{
    internal static async Task Run()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var token = deadline.Token;
        const string id = "sam-memory";
        const int remotePort = 34321;
        string remote = Destination(2);
        var contact = I2pDhtWire.Destination(remote, remotePort) ?? throw new InvalidOperationException("Invalid fixture destination.");
        byte[] remoteId = I2pDhtWire.NodeId(contact.Hash, remotePort);
        contact = contact with { Id = remoteId };
        var signed = new MemoryDatagrams(32001);
        var raw = new MemoryDatagrams(32002);
        using var dht = new I2pDht(id, Destination(1), [contact], () => (signed, raw));
        await Subsessions(dht, id, signed.LocalPort, raw.LocalPort, token);
        dht.Start();

        byte[] infoHash = SHA1.HashData("memory torrent"u8);
        byte[] peerHash = SHA256.HashData("expected peer"u8);
        byte[] unrelated = SHA256.HashData("ignored peer"u8);
        byte[] validValues = [.. "6:valuesl32:"u8, .. peerHash, .. "e"u8];
        byte[] rejectedValues = [.. "6:valuesl32:"u8, .. unrelated, .. "e"u8];
        var lookup = dht.Lookup(infoHash, [], new HashSet<string>(), new HashSet<string>(), token);
        var query = await ReadSent(signed, id + "-q", remote, remotePort, "get_peers", token);
        byte[] tx = query["t"].Bytes.ToArray();
        if (!query["a"].Map["info_hash"].Bytes.Span.SequenceEqual(infoHash))
            throw new IOException("The signed DHT datagram has the wrong torrent hash.");
        byte[] otherTransaction = tx.ToArray();
        otherTransaction[0] ^= 1;
        byte[] wrongNode = remoteId.ToArray();
        wrongNode[^1] ^= 1;
        await Reply(remotePort, dht.ReplyPort, 18, otherTransaction, remoteId, rejectedValues);
        await Reply(remotePort + 1, dht.ReplyPort, 18, tx, remoteId, rejectedValues);
        await Reply(remotePort, dht.Port, 18, tx, remoteId, rejectedValues);
        await Reply(remotePort, dht.ReplyPort, 17, tx, remoteId, rejectedValues);
        await Reply(remotePort, dht.ReplyPort, 18, tx, wrongNode, rejectedValues);
        await Reply(remotePort, dht.ReplyPort, 18, tx, remoteId, validValues);
        if (await lookup is not { Queried: 1, Sent: 1, Answered: 1, Peers: [var peer] } ||
            peer != I2pSamSession.HashDestination(peerHash))
            throw new IOException("DHT accepted a reply with the wrong transaction, node, port or protocol.");

        var publication = dht.PublishSeed(infoHash, [], token);
        var offerRequest = await ReadSent(signed, id + "-q", remote, remotePort, "get_peers", token);
        byte[] offerTx = offerRequest["t"].Bytes.ToArray(), offerToken = "fixture-token"u8.ToArray();
        await Reply(remotePort, dht.ReplyPort, 18, offerTx, remoteId, []);
        await Reply(remotePort, dht.ReplyPort, 18, offerTx, remoteId, [.. "5:nodes0:5:token13:"u8, .. offerToken]);
        var announce = await ReadSent(raw, id + "-r", remote, remotePort + 1, "announce_peer", token);
        var body = announce["a"].Map;
        if (!body["token"].Bytes.Span.SequenceEqual(offerToken) ||
            !body["info_hash"].Bytes.Span.SequenceEqual(infoHash) || body["seed"].Number != 1)
            throw new IOException("The raw announce did not reuse the acquired token and hash.");
        byte[] announceTx = announce["t"].Bytes.ToArray();
        await Reply(remotePort, dht.ReplyPort, 18, announceTx, remoteId, "5:nodes0:"u8.ToArray());
        await Reply(remotePort, dht.ReplyPort, 18, announceTx, remoteId, []);
        if (await publication is not { Queried: 1, Tokens: 1, Attempted: 1, Announced: 1, Confirmed: 1,
            Announcements: [{ Outcome: "confirmed", Confirmed: true }] })
            throw new IOException("An announce must count only its matching acknowledgement.");

        byte[] ping = [.. "d1:ad2:id20:"u8, .. remoteId, .. "e1:q4:ping1:t4:ping1:y1:qe"u8];
        await signed.Deliver([.. Encoding.ASCII.GetBytes(FormattableString.Invariant(
            $"{remote} FROM_PORT={remotePort} TO_PORT={dht.Port}\n")), .. ping], token);
        var pong = await ReadSent(raw, id + "-r", remote, remotePort + 1, method: null, token);
        if (!pong["t"].Bytes.Span.SequenceEqual("ping"u8) || !I2pDhtWire.IsType(pong, "r"u8))
            throw new IOException("An incoming signed ping did not receive a raw reply on its return port.");

        using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(token);
        var stillPending = dht.Lookup(infoHash, [], new HashSet<string>(), new HashSet<string>(), cancelled.Token);
        await ReadSent(signed, id + "-q", remote, remotePort, "get_peers", token);
        await cancelled.CancelAsync();
        try
        {
            await stillPending.WaitAsync(token);
            throw new InvalidOperationException("A cancelled lookup returned a result.");
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
        Console.WriteLine("SAM datagrams offline: subsessions, signed lookup, raw token announcement and acknowledgement, frame rejection, ping and cancellation passed.");

        Task Reply(int from, int to, int protocol, byte[] transaction, byte[] node, byte[] fields)
        {
            byte[] header = Encoding.ASCII.GetBytes(FormattableString.Invariant($"FROM_PORT={from} TO_PORT={to} PROTOCOL={protocol}\n"));
            byte[] length = Encoding.ASCII.GetBytes(FormattableString.Invariant($"{transaction.Length}:"));
            return raw.Deliver([.. header, .. "d1:rd2:id20:"u8, .. node, .. fields, .. "e1:t"u8,
                .. length, .. transaction, .. "1:y1:re"u8], token);
        }

        async Task<Dictionary<string, Bencode>> ReadSent(MemoryDatagrams channel, string child, string destination,
            int target, string? method, CancellationToken ct)
        {
            var packet = await channel.Next(ct);
            int end = Array.IndexOf(packet, (byte)'\n');
            var expected = FormattableString.Invariant($"3.3 {child} {destination} FROM_PORT={dht.Port} TO_PORT={target}");
            if (end <= 0 || Encoding.ASCII.GetString(packet, 0, end) != expected)
                throw new IOException("SAM sent a datagram through the wrong subsession or I2P port.");
            var map = Bencode.Parse(packet[(end + 1)..]).Map;
            if (method is not null && map["q"].Text != method) throw new IOException("Unexpected DHT command.");
            return map;
        }
    }

    private static async Task Subsessions(I2pDht dht, string id, int signedPort, int rawPort, CancellationToken token)
    {
        var responses = Encoding.ASCII.GetBytes($"SESSION STATUS RESULT=OK ID={id}-stream\n" +
            $"SESSION STATUS RESULT=OK ID=\"{id}-q\"\nSESSION STATUS RESULT=OK ID={id}-r\n");
        using var input = new MemoryStream(responses);
        using var output = new MemoryStream();
        using var stream = new FeatureBatchChecks.DuplexFixture(input, output);
        await I2pSamSession.AddDatagramSubsessions(stream, id, dht, token);
        string expected = FormattableString.Invariant($"SESSION ADD STYLE=STREAM ID={id}-stream\n") +
            FormattableString.Invariant($"SESSION ADD STYLE=DATAGRAM ID={id}-q HOST=127.0.0.1 PORT={signedPort} FROM_PORT={dht.Port} LISTEN_PORT={dht.Port}\n") +
            FormattableString.Invariant($"SESSION ADD STYLE=RAW ID={id}-r HOST=127.0.0.1 PORT={rawPort} FROM_PORT={dht.Port} LISTEN_PORT={dht.ReplyPort} PROTOCOL=18 HEADER=true\n");
        if (Encoding.ASCII.GetString(output.ToArray()) != expected)
            throw new IOException("SAM did not keep the local channels and their I2P ports separate.");

        using var wrongChild = new MemoryStream(Encoding.ASCII.GetBytes($"SESSION STATUS RESULT=OK ID={id}-stream\n" +
            $"SESSION STATUS RESULT=OK ID={id}-r\n"));
        using var rejectedOutput = new MemoryStream();
        using var rejected = new FeatureBatchChecks.DuplexFixture(wrongChild, rejectedOutput);
        try
        {
            await I2pSamSession.AddDatagramSubsessions(rejected, id, dht, token);
            throw new InvalidOperationException("SAM accepted a confirmation for a different subsession.");
        }
        catch (IOException error) when (error.Message.Contains("another part-session", StringComparison.Ordinal) &&
            !Encoding.ASCII.GetString(rejectedOutput.ToArray()).Contains("STYLE=RAW", StringComparison.Ordinal)) { }
    }

    private static string Destination(byte firstByte)
    {
        byte[] bytes = new byte[387];
        bytes[0] = firstByte;
        return Convert.ToBase64String(bytes).Replace('+', '-').Replace('/', '~');
    }

    private sealed class MemoryDatagrams(int localPort) : I2pDht.IDatagramChannel
    {
        private readonly Channel<byte[]> received = Channel.CreateUnbounded<byte[]>();
        private readonly Channel<byte[]> sent = Channel.CreateUnbounded<byte[]>();

        public int LocalPort { get; } = localPort;
        public ValueTask Send(ReadOnlyMemory<byte> packet, CancellationToken token) => sent.Writer.WriteAsync(packet.ToArray(), token);
        internal Task Deliver(byte[] packet, CancellationToken token) => received.Writer.WriteAsync(packet, token).AsTask();
        internal ValueTask<byte[]> Next(CancellationToken token) => sent.Reader.ReadAsync(token);

        public async ValueTask<int> Receive(Memory<byte> packet, CancellationToken token)
        {
            try
            {
                var record = await received.Reader.ReadAsync(token);
                record.AsMemory().CopyTo(packet);
                return record.Length;
            }
            catch (ChannelClosedException) { throw new ObjectDisposedException(nameof(MemoryDatagrams)); }
        }

        public void Dispose()
        {
            received.Writer.TryComplete();
            sent.Writer.TryComplete();
        }
    }
}
