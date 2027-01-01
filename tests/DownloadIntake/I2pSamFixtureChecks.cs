using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using MultiTunnelDL.Core;

internal static class I2pSamFixtureChecks
{
    internal static async Task Run()
    {
        await DatagramSession();
        await StreamFallback();
        Console.WriteLine("The I2P SAM fixture checked local subsessions, DHT reply correlation and the SAM 3.2 fallback.");
    }

    private static async Task DatagramSession()
    {
        using var time = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        using var bridge = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        int localPort = ((IPEndPoint)server.LocalEndpoint).Port;
        int udpPort = ((IPEndPoint)bridge.Client.LocalEndPoint!).Port;
        byte[] destinationHash = SHA256.HashData("fixture remote destination"u8);
        string address = I2pSamSession.HashDestination(destinationHash);
        const int remotePort = 34321;
        Task<I2pSamSession> opening = I2pSamSession.Open(localPort, time.Token, udpPort,
            I2pDhtWire.Bootstrap($"{address}:{remotePort}"));
        using var control = await server.AcceptTcpClientAsync(time.Token);
        using var stream = control.GetStream();
        using var lines = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
        await Hello(lines, stream, "3.3", "PRIMARY", time.Token);
        _ = await Add(lines, stream, "STREAM", time.Token);
        var queries = await Add(lines, stream, "DATAGRAM", time.Token);
        var replies = await Add(lines, stream, "RAW", time.Token);
        int senderPort = Port(queries, "FROM_PORT");
        int rawPort = Port(replies, "PORT");
        int replyPort = Port(replies, "LISTEN_PORT");
        if (Port(replies, "FROM_PORT") != senderPort || replyPort != senderPort + 1 ||
            I2pSamSession.Field(replies, "PROTOCOL") != "18" || I2pSamSession.Field(replies, "HEADER") != "true")
            throw new Exception("SAM RAW setup did not keep the I2P query and response ports separate.");

        using var session = await opening;
        if (session.Dht is not { Ready: true } dht || session.DhtState != "ready")
            throw new Exception("The negotiated primary SAM session did not activate its datagram children.");

        byte[] infoHash = SHA1.HashData("fixture torrent"u8);
        var lookup = dht.Lookup(infoHash, [], new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal), time.Token);
        var packet = await bridge.ReceiveAsync(time.Token);
        int end = Array.IndexOf(packet.Buffer, (byte)'\n');
        if (end <= 0) throw new Exception("The DHT query did not have a SAM datagram header.");
        string header = Encoding.ASCII.GetString(packet.Buffer, 0, end);
        string[] words = header.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length < 5 || words[0] != "3.3" || words[1] != I2pSamSession.Field(queries, "ID") || words[2] != address ||
            Port(header, "FROM_PORT") != senderPort || Port(header, "TO_PORT") != remotePort)
            throw new Exception("The DHT query left through the wrong SAM child or target.");
        var body = Bencode.Parse(packet.Buffer[(end + 1)..]).Map;
        if (!body["a"].Map["info_hash"].Bytes.Span.SequenceEqual(infoHash))
            throw new Exception("The SAM packet lost the torrent infohash.");

        byte[] transaction = body["t"].Bytes.ToArray();
        byte[] wrongTransaction = transaction.ToArray();
        wrongTransaction[0] ^= 1;
        var fixturePeer = SHA256.HashData("fixture peer"u8);
        var ignoredPeer = SHA256.HashData("ignored unsolicited peer"u8);
        var node = I2pDhtWire.NodeId(destinationHash, remotePort);
        await RawReply(remotePort, wrongTransaction, ignoredPeer);
        await RawReply(remotePort + 1, transaction, ignoredPeer);
        await RawReply(remotePort, transaction, fixturePeer);
        var result = await lookup;
        if (result is not { Queried: 1, Answered: 1, Peers: [var found] } || found != I2pSamSession.HashDestination(fixturePeer))
            throw new Exception("The lookup did not match the expected transaction and source query port.");

        var publication = dht.PublishSeed(infoHash, [], time.Token);
        var tokenRequest = await bridge.ReceiveAsync(time.Token);
        int tokenHeaderEnd = Array.IndexOf(tokenRequest.Buffer, (byte)'\n');
        if (tokenHeaderEnd < 1) throw new Exception("The DHT publication did not first acquire a token.");
        string tokenHeader = Encoding.ASCII.GetString(tokenRequest.Buffer, 0, tokenHeaderEnd);
        var tokenQuery = Bencode.Parse(tokenRequest.Buffer[(tokenHeaderEnd + 1)..]).Map;
        if (tokenHeader.Split(' ')[1] != I2pSamSession.Field(queries, "ID") ||
            !tokenQuery["q"].Bytes.Span.SequenceEqual("get_peers"u8) || !tokenQuery["a"].Map["info_hash"].Bytes.Span.SequenceEqual(infoHash))
            throw new Exception("The token request did not use the signed query child for the same torrent.");
        byte[] offer = "testtok1"u8.ToArray();
        await ForwardRaw(remotePort, tokenQuery["t"].Bytes.ToArray(), []);
        await ForwardRaw(remotePort, tokenQuery["t"].Bytes.ToArray(), [.. "5:nodes0:5:token8:"u8, .. offer]);

        var announcePacket = await bridge.ReceiveAsync(time.Token);
        int announceHeaderEnd = Array.IndexOf(announcePacket.Buffer, (byte)'\n');
        if (announceHeaderEnd < 1) throw new Exception("The I2P DHT announce did not have a SAM header.");
        string announceHeader = Encoding.ASCII.GetString(announcePacket.Buffer, 0, announceHeaderEnd);
        var announce = Bencode.Parse(announcePacket.Buffer[(announceHeaderEnd + 1)..]).Map;
        var advertised = announce["a"].Map;
        if (announceHeader.Split(' ')[1] != I2pSamSession.Field(replies, "ID") ||
            Port(announceHeader, "TO_PORT") != remotePort + 1 || Port(announceHeader, "FROM_PORT") != senderPort ||
            !announce["q"].Bytes.Span.SequenceEqual("announce_peer"u8) || advertised["seed"].Number != 1 ||
            !advertised["token"].Bytes.Span.SequenceEqual(offer) || !advertised["info_hash"].Bytes.Span.SequenceEqual(infoHash))
            throw new Exception("The DHT announce used the wrong child, reply port, token or hash.");
        await ForwardRaw(remotePort, announce["t"].Bytes.ToArray(), "5:nodes0:"u8.ToArray());
        await ForwardRaw(remotePort, announce["t"].Bytes.ToArray(), []);
        if (await publication is not { Queried: 1, Answered: 1, Announced: 1, Confirmed: 1 })
            throw new Exception("The DHT ACK was not counted for the announced torrent.");

        Task RawReply(int source, byte[] tx, byte[] peer) =>
            ForwardRaw(source, tx, [.. "6:valuesl32:"u8, .. peer, .. "e"u8]);

        async Task ForwardRaw(int source, byte[] tx, byte[] fields)
        {
            var prefix = Encoding.ASCII.GetBytes(FormattableString.Invariant($"FROM_PORT={source} TO_PORT={replyPort} PROTOCOL=18\n"));
            var length = Encoding.ASCII.GetBytes(tx.Length.ToString(CultureInfo.InvariantCulture) + ":");
            byte[] payload = [.. prefix, .. "d1:rd2:id20:"u8, .. node, .. fields, .. "e1:t"u8,
                .. length, .. tx, .. "1:y1:re"u8];
            await bridge.SendAsync(payload.AsMemory(), new IPEndPoint(IPAddress.Loopback, rawPort), time.Token);
        }
    }

    private static async Task StreamFallback()
    {
        using var time = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        int port = ((IPEndPoint)server.LocalEndpoint).Port;
        Task<I2pSamSession> opening = I2pSamSession.Open(port, time.Token, 7655);
        using var control = await server.AcceptTcpClientAsync(time.Token);
        using var stream = control.GetStream();
        using var lines = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
        await Hello(lines, stream, "3.2", "STREAM", time.Token);
        using var session = await opening;
        if (session.Version != "3.2" || session.Dht is not null || session.DhtState != "unsupported")
            throw new Exception("Older SAM still needs the local stream route with a distinct DHT status.");
    }

    private static async Task Hello(StreamReader lines, NetworkStream stream, string version, string style, CancellationToken token)
    {
        string hello = await Read(lines, token);
        if (hello != "HELLO VERSION MIN=3.1 MAX=3.3")
            throw new Exception("This fixture expects a SAM 3.3 negotiation.");
        await Write(stream, $"HELLO REPLY RESULT=OK VERSION={version}", token);
        string create = await Read(lines, token);
        if (!create.StartsWith("SESSION CREATE ", StringComparison.Ordinal) || I2pSamSession.Field(create, "STYLE") != style)
            throw new Exception("The engine selected the wrong SAM session kind.");
        await Write(stream, "SESSION STATUS RESULT=OK", token);
        if (await Read(lines, token) != "NAMING LOOKUP NAME=ME")
            throw new Exception("The SAM session did not request its own public destination.");
        byte[] destination = new byte[387];
        destination[0] = 0x19;
        string encoded = Convert.ToBase64String(destination).Replace('+', '-').Replace('/', '~');
        await Write(stream, $"NAMING REPLY RESULT=OK NAME=ME VALUE={encoded}", token);
    }

    private static async Task<string> Add(StreamReader lines, NetworkStream stream, string style, CancellationToken token)
    {
        string line = await Read(lines, token);
        if (!line.StartsWith("SESSION ADD ", StringComparison.Ordinal) || I2pSamSession.Field(line, "STYLE") != style ||
            I2pSamSession.Field(line, "ID") is not { } id ||
            style != "STREAM" && I2pSamSession.Field(line, "HOST") != "127.0.0.1")
            throw new Exception("A SAM subsession used an unexpected ID, style or forwarding address.");
        await Write(stream, $"SESSION STATUS RESULT=OK ID=\"{id}\"", token);
        return line;
    }

    private static int Port(string line, string field) =>
        int.Parse(I2pSamSession.Field(line, field) ?? throw new Exception("Missing fixture port."), CultureInfo.InvariantCulture);

    private static async Task<string> Read(StreamReader lines, CancellationToken token) =>
        await lines.ReadLineAsync(token) ?? throw new EndOfStreamException("Fixture SAM control socket closed.");

    private static ValueTask Write(NetworkStream stream, string line, CancellationToken token) =>
        stream.WriteAsync(Encoding.ASCII.GetBytes(line + "\n").AsMemory(), token);
}
