using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

internal sealed class I2pDht : IDisposable
{
    private const int QueryLimit = 18;
    private const int Concurrency = 3;
    private const int MaxContacts = 128;
    private const int PublicationLimit = 8;
    private static readonly TimeSpan ContactLifetime = TimeSpan.FromMinutes(30);
    private readonly IDatagramChannel signed;
    private readonly IDatagramChannel raw;
    private readonly string signedId;
    private readonly string rawId;
    private readonly byte[] localHash;
    private readonly string localAddress;
    private readonly byte[] nodeId;
    private readonly I2pDhtWire.Contact[] bootstrap;
    private readonly ConcurrentDictionary<string, Pending> pending = new(StringComparer.Ordinal);
    private readonly Dictionary<string, RecentContact> responsive = new(StringComparer.Ordinal);
    private readonly object neighbors = new();
    private readonly object lifecycle = new();
    private readonly SemaphoreSlim lookupSlots = new(2, 2);
    private readonly CancellationTokenSource closing = new();
    private readonly CancellationToken lifetime;
    private int began, disposed;
    private long lastReply;

    private sealed record RecentContact(I2pDhtWire.Contact Node, long LastSeen);
    private sealed record Pending(I2pDhtWire.Contact Node, bool Announce, TaskCompletionSource<I2pDhtWire.Reply?> Completion);
    internal sealed record LookupResult(string[] Peers, int Queried, int Sent, int Answered, I2pDhtWire.Contact[] Remaining);
    internal sealed record PublicationResult(int Queried, int QueryPackets, int Answered, int Tokens, int Attempted, int Announced,
        int Confirmed, bool TimedOut = false)
    {
        internal bool Cancelled { get; init; }
        internal I2pSeedDhtAnnouncement[] Announcements { get; init; } = [];
    }
    private sealed record DatagramQuery(bool Sent, I2pDhtWire.Reply? Reply, string Outcome, TimeSpan Duration);
    private sealed record Offer(I2pDhtWire.Contact Node, byte[] Token);
    private sealed record SearchResult(LookupResult Lookup, Offer[] Offers);
    internal sealed record Frame(string? Destination, int From, byte[] Payload);

    internal interface IDatagramChannel : IDisposable
    {
        int LocalPort { get; }
        ValueTask<int> Receive(Memory<byte> packet, CancellationToken token);
        ValueTask Send(ReadOnlyMemory<byte> packet, CancellationToken token);
    }

    internal int Port { get; }
    internal int ReplyPort => Port + 1;
    internal bool Ready => Volatile.Read(ref began) == 1 && Volatile.Read(ref disposed) == 0;
    internal string SignedOptions => Options(signed.LocalPort, signedId, Port, Port, "DATAGRAM");
    internal string RawOptions => Options(raw.LocalPort, rawId, Port, ReplyPort, "RAW") + " PROTOCOL=18 HEADER=true";

    internal I2pDht(string id, string destination, int udpPort, I2pDhtWire.Contact[] bootstrap)
        : this(id, destination, bootstrap, () => OpenChannels(udpPort)) { }

    internal I2pDht(string id, string destination, I2pDhtWire.Contact[] bootstrap,
        Func<(IDatagramChannel Signed, IDatagramChannel Raw)> openChannels)
    {
        Port = RandomNumberGenerator.GetInt32(1024, 65535);
        localHash = SHA256.HashData(I2pSamSession.DestinationBytes(destination)!);
        localAddress = I2pSamSession.HashDestination(localHash);
        nodeId = I2pDhtWire.NodeId(localHash, Port);
        this.bootstrap = bootstrap;
        signedId = id + "-q";
        rawId = id + "-r";
        lifetime = closing.Token;
        try { (signed, raw) = openChannels(); }
        catch { closing.Dispose(); throw; }
    }

    internal void Start()
    {
        if (Interlocked.Exchange(ref began, 1) != 0) return;
        _ = Receive(signed, isSigned: true);
        _ = Receive(raw, isSigned: false);
    }

    internal async Task<LookupResult> Lookup(byte[] infoHash, IEnumerable<I2pDhtWire.Contact> learned,
        ISet<string> alreadyQueried, IReadOnlySet<string> knownPeers, CancellationToken token) =>
        (await Search(infoHash, learned, alreadyQueried, knownPeers, publication: false, token)).Lookup;

    internal async Task<PublicationResult> PublishSeed(byte[] infoHash, IEnumerable<I2pDhtWire.Contact> learned,
        CancellationToken token)
    {
        using var time = CreateLookupLifetime(token);
        if (token.IsCancellationRequested) return new(0, 0, 0, 0, 0, 0, 0) { Cancelled = true };
        if (time is null) return new(0, 0, 0, 0, 0, 0, 0);
        time.CancelAfter(TimeSpan.FromMinutes(3));
        var result = await Search(infoHash, learned,
            new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal), publication: true, time.Token);
        List<I2pSeedDhtAnnouncement> announcements = new(PublicationLimit);
        foreach (var batch in result.Offers.OrderBy(offer => Distance(offer.Node, infoHash), StringComparer.Ordinal)
            .Take(PublicationLimit).Chunk(Concurrency))
        {
            if (time.IsCancellationRequested) break;
            var replies = await Task.WhenAll(batch.Select(async offer =>
            {
                var query = await Query(offer.Node, tx => I2pDhtWire.AnnounceSeed(nodeId, tx, infoHash, offer.Token),
                    rawAnnounce: true, time.Token);
                return new I2pSeedDhtAnnouncement(I2pSamSession.HashDestination(offer.Node.Hash), offer.Node.Port + 1,
                    query.Sent, query.Reply?.Acknowledgement == true, query.Outcome, query.Duration, DateTimeOffset.UtcNow);
            }));
            announcements.AddRange(replies);
        }
        bool cancelled = token.IsCancellationRequested;
        return new(result.Lookup.Queried, result.Lookup.Sent, result.Lookup.Answered, result.Offers.Length, announcements.Count,
            announcements.Count(item => item.SentToSam), announcements.Count(item => item.Confirmed),
            TimedOut: !cancelled && time.IsCancellationRequested && Ready)
        { Cancelled = cancelled, Announcements = [.. announcements] };
    }

    private async Task<SearchResult> Search(byte[] infoHash, IEnumerable<I2pDhtWire.Contact> learned,
        ISet<string> alreadyQueried, IReadOnlySet<string> knownPeers, bool publication, CancellationToken token)
    {
        if (infoHash.Length != 20) throw new ArgumentException(I18n.Diagnostic("The DHT infohash must be 20 bytes long.", "5f03683edf6b"), nameof(infoHash));
        using var time = CreateLookupLifetime(token);
        if (time is null) return new(new([], 0, 0, 0, []), []);
        time.CancelAfter(TimeSpan.FromSeconds(90));
        var ct = time.Token;
        var frontier = new Dictionary<string, I2pDhtWire.Contact>(StringComparer.Ordinal);
        var peers = new HashSet<string>(StringComparer.Ordinal);
        var offers = new List<Offer>();
        int queried = 0, sent = 0, answered = 0;
        bool slot = false;
        try
        {
            foreach (var contact in learned.Concat(bootstrap).Concat(RecentContacts())) Add(contact);
            if (frontier.Count == 0) return new(new([], 0, 0, 0, []), []);
            await lookupSlots.WaitAsync(ct);
            slot = true;
            while (queried < QueryLimit && (publication ? offers.Count < PublicationLimit : peers.Count == 0) && frontier.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                var batch = frontier.OrderBy(item => Distance(item.Value, infoHash), StringComparer.Ordinal)
                    .Take(Math.Min(Concurrency, QueryLimit - queried)).ToArray();
                foreach (var item in batch)
                {
                    alreadyQueried.Add(item.Key);
                    frontier.Remove(item.Key);
                }
                queried += batch.Length;
                var replies = await Task.WhenAll(batch.Select(async item =>
                    (Node: item.Value, Result: await Query(item.Value,
                        tx => I2pDhtWire.GetPeers(nodeId, tx, infoHash), rawAnnounce: false, ct))));
                foreach (var entry in replies)
                {
                    if (entry.Result.Sent) sent++;
                    if (entry.Result.Reply is not { } reply) continue;
                    answered++;
                    var verified = entry.Node with { Id = reply.Id };
                    Remember(verified);
                    if (publication && reply.Token is { } remoteToken) offers.Add(new(verified, remoteToken));
                    foreach (var node in reply.Nodes) Add(node);
                    foreach (string peer in reply.Peers)
                    {
                        if (peers.Count == I2pDhtWire.MaxPeers) break;
                        if (peer != localAddress && !knownPeers.Contains(peer)) peers.Add(peer);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (publication || !token.IsCancellationRequested) { }
        finally { if (slot) lookupSlots.Release(); }
        if (!publication) token.ThrowIfCancellationRequested();
        return new(new(peers.ToArray(), queried, sent, answered, frontier.Values.ToArray()), offers.ToArray());

        void Add(I2pDhtWire.Contact node)
        {
            if (frontier.Count >= MaxContacts || node.Hash.AsSpan().SequenceEqual(localHash)) return;
            string key = I2pDhtWire.ContactKey(node);
            if (!alreadyQueried.Contains(key)) frontier.TryAdd(key, node);
        }
    }

    private CancellationTokenSource? CreateLookupLifetime(CancellationToken token)
    {
        lock (lifecycle)
            return Ready ? CancellationTokenSource.CreateLinkedTokenSource(token, lifetime) : null;
    }

    private async Task<DatagramQuery> Query(I2pDhtWire.Contact contact, Func<byte[], byte[]> packet, bool rawAnnounce, CancellationToken token)
    {
        long started = Stopwatch.GetTimestamp();
        byte[] transaction = RandomNumberGenerator.GetBytes(12);
        string key = Convert.ToHexString(transaction);
        var completion = new TaskCompletionSource<I2pDhtWire.Reply?>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!pending.TryAdd(key, new(contact, rawAnnounce, completion))) return new(false, null, "not-sent", Stopwatch.GetElapsedTime(started));
        using var time = CancellationTokenSource.CreateLinkedTokenSource(token);
        time.CancelAfter(TimeSpan.FromSeconds(27));
        bool sent = false;
        try
        {
            await Send(rawAnnounce ? raw : signed, rawAnnounce ? rawId : signedId, contact.Destination,
                rawAnnounce ? contact.Port + 1 : contact.Port, packet(transaction), time.Token);
            sent = true;
            var response = await completion.Task.WaitAsync(time.Token);
            return Outcome(response, response is null ? "datagrams-closed" : rawAnnounce && !response.Acknowledgement ? "unexpected-reply" : "confirmed");
        }
        catch (OperationCanceledException)
        {
            return Outcome(null, token.IsCancellationRequested ? (sent ? "cancelled-after-send" : "cancelled-before-send") :
                sent ? "reply-timeout" : "send-timeout");
        }
        catch (Exception error) when (error is SocketException or ObjectDisposedException)
        { return Outcome(null, sent ? "datagrams-closed" : "send-failed"); }
        finally { pending.TryRemove(key, out _); }

        DatagramQuery Outcome(I2pDhtWire.Reply? reply, string outcome) => new(sent, reply, outcome, Stopwatch.GetElapsedTime(started));
    }

    internal static Frame? DecodeFrame(ReadOnlySpan<byte> packet, bool signed, int port)
    {
        int end = packet.IndexOf((byte)'\n');
        if (end is < 1 or > 768 || packet.Length - end - 1 is < 1 or > I2pDhtWire.MaxPacket) return null;
        string header = Encoding.ASCII.GetString(packet[..end]).TrimEnd('\r');
        if (!Number(header, "FROM_PORT", out int source) || source is < 1 or >= 65535 ||
            !Number(header, "TO_PORT", out int target) || target != port) return null;
        string? destination = null;
        if (signed)
        {
            int space = header.IndexOf(' ');
            if (space <= 0) return null;
            destination = header[..space];
            if (I2pSamSession.DestinationBytes(destination) is null) return null;
        }
        else if (!Number(header, "PROTOCOL", out int protocol) || protocol != 18) return null;
        return new(destination, source, packet[(end + 1)..].ToArray());

        static bool Number(string header, string key, out int value) => int.TryParse(I2pSamSession.Field(header, key),
            System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out value);
    }

    private async Task Receive(IDatagramChannel channel, bool isSigned)
    {
        var buffer = new byte[I2pDhtWire.MaxPacket + 770];
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                int count;
                try { count = await channel.Receive(buffer.AsMemory(), lifetime); }
                catch (SocketException error) when (error.SocketErrorCode == SocketError.MessageSize) { continue; }
                catch (SocketException error) when (error.SocketErrorCode == SocketError.ConnectionReset)
                {
                    // An unavailable local bridge can produce an ICMP error on a connected UDP socket.
                    if (!isSigned)
                        foreach (var request in pending.Values) request.Completion.TrySetResult(null);
                    continue;
                }
                var frame = DecodeFrame(buffer.AsSpan(0, count), isSigned, isSigned ? Port : ReplyPort);
                if (frame is null) continue;
                Dictionary<string, Bencode> map;
                try { map = Bencode.Parse(frame.Payload, maxNodes: 180).Map; }
                catch (Exception error) when (error is FormatException or DecoderFallbackException) { continue; }
                if (I2pDhtWire.Bytes(map, "t") is not { Length: >= 1 and <= 16 } transaction) continue;
                if (!isSigned)
                {
                    if (!pending.TryGetValue(Convert.ToHexString(transaction.Span), out var expected) ||
                        expected.Node.Port != frame.From) continue;
                    var reply = I2pDhtWire.ReadReply(map, expected.Node);
                    if (reply is not null && reply.Acknowledgement == expected.Announce)
                        expected.Completion.TrySetResult(reply);
                    // Raw KRPC errors cannot establish the source destination.
                    continue;
                }
                if (frame.Destination is not { } sender || I2pDhtWire.Destination(sender, frame.From) is not { } contact ||
                    contact.Hash.AsSpan().SequenceEqual(localHash) ||
                    I2pDhtWire.ReadRequest(map, transaction.ToArray(), contact) is not { } query) continue;
                await Answer(query);
            }
        }
        catch (Exception error) when (error is SocketException or OperationCanceledException or ObjectDisposedException)
        { Dispose(); }
        finally
        {
            foreach (var request in pending.Values) request.Completion.TrySetResult(null);
        }
    }

    private async Task Answer(I2pDhtWire.Request request)
    {
        long stamp = Stopwatch.GetTimestamp();
        if (lastReply != 0 && Stopwatch.GetElapsedTime(lastReply, stamp) < TimeSpan.FromMilliseconds(500)) return;
        lastReply = stamp;
        I2pDhtWire.Contact[] contacts = [];
        if (request.Target is { } target)
            contacts = RecentContacts().Where(node => !node.Hash.AsSpan().SequenceEqual(request.Sender.Hash))
                .OrderBy(node => Distance(node, target), StringComparer.Ordinal).Take(8).ToArray();
        try
        {
            await Send(raw, rawId, request.Sender.Destination, request.Sender.Port + 1,
                I2pDhtWire.Answer(nodeId, request, contacts), lifetime);
        }
        catch (SocketException) { }
    }

    private I2pDhtWire.Contact[] RecentContacts()
    {
        lock (neighbors)
        {
            var stamp = Stopwatch.GetTimestamp();
            foreach (string key in responsive.Where(entry => Stopwatch.GetElapsedTime(entry.Value.LastSeen, stamp) >= ContactLifetime)
                .Select(entry => entry.Key).ToArray())
                responsive.Remove(key);
            return responsive.Values.Select(contact => contact.Node).ToArray();
        }
    }

    private void Remember(I2pDhtWire.Contact node)
    {
        lock (neighbors)
        {
            string key = I2pDhtWire.ContactKey(node);
            if (responsive.Count >= MaxContacts && !responsive.ContainsKey(key))
                responsive.Remove(responsive.MinBy(entry => entry.Value.LastSeen).Key);
            responsive[key] = new(node, Stopwatch.GetTimestamp());
        }
    }

    private static string Distance(I2pDhtWire.Contact node, byte[] target)
    {
        var id = node.Id ?? node.Hash;
        Span<byte> xor = stackalloc byte[20];
        for (int n = 0; n < xor.Length; n++) xor[n] = (byte)(id[n] ^ target[n]);
        return Convert.ToHexString(xor);
    }

    private async Task Send(IDatagramChannel channel, string id, string destination, int target, byte[] payload, CancellationToken token)
    {
        string framing = FormattableString.Invariant($"3.3 {id} {destination} FROM_PORT={Port} TO_PORT={target}\n");
        var header = Encoding.ASCII.GetBytes(framing);
        var packet = new byte[header.Length + payload.Length];
        header.CopyTo(packet, 0);
        payload.CopyTo(packet, header.Length);
        await channel.Send(packet.AsMemory(), token);
    }

    private static (IDatagramChannel Signed, IDatagramChannel Raw) OpenChannels(int port)
    {
        var signed = OpenChannel(port);
        try { return (signed, OpenChannel(port)); }
        catch { signed.Dispose(); throw; }
    }

    private static SocketChannel OpenChannel(int port)
    {
        OfflineTestGuard.RequireLive();
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            socket.Connect(new IPEndPoint(IPAddress.Loopback, port));
            return new(socket);
        }
        catch { socket.Dispose(); throw; }
    }

    private sealed class SocketChannel(Socket socket) : IDatagramChannel
    {
        public int LocalPort { get; } = ((IPEndPoint)socket.LocalEndPoint!).Port;
        public ValueTask<int> Receive(Memory<byte> packet, CancellationToken token) =>
            socket.ReceiveAsync(packet, SocketFlags.None, token);
        public async ValueTask Send(ReadOnlyMemory<byte> packet, CancellationToken token) =>
            _ = await socket.SendAsync(packet, SocketFlags.None, token);
        public void Dispose() => socket.Dispose();
    }

    private static string Options(int localPort, string id, int from, int listen, string style) =>
        FormattableString.Invariant($"SESSION ADD STYLE={style} ID={id} HOST=127.0.0.1 PORT={localPort} FROM_PORT={from} LISTEN_PORT={listen}");

    public void Dispose()
    {
        lock (lifecycle)
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        closing.Cancel();
        signed.Dispose();
        raw.Dispose();
        closing.Dispose();
    }
}
