using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record AzureusDhtContact(string Endpoint, byte Version);
public sealed record AzureusDhtPeer(string Endpoint, bool? Seeding, bool RequiresEncryption, int? UdpPort);
public sealed record AzureusDhtExchange(string Phase, string Status, int Replies, int IgnoredPackets, int DuplicatePackets,
    TimeSpan Duration, byte? Version, uint? Error)
{
    public bool DatagramSent { get; init; }
    public TimeSpan? FirstReplyAfter { get; init; }
    public bool FinalReplyReceived { get; init; }
    public string? ReportedEndpoint { get; init; }
}
public sealed record AzureusDhtResult(string Network, string Node, string Route, bool Pong, string? ReportedEndpoint, string? Key,
    AzureusDhtContact[] Contacts, AzureusDhtPeer[] Peers, int IgnoredPackets, string Detail, BiglyBtSwarmSuggestion[]? Suggestions = null)
{
    public AzureusDhtExchange[] Exchanges { get; init; } = [];
    public string? Outcome { get; init; }
    public string? ReceiptId { get; init; }
    public bool? ReceiptSaved { get; init; }
}

public sealed record AzureusDhtReceipt(string Id, string Network, string Kind, string Node, string RouteId, string Route,
    DateTimeOffset StartedAt, DateTimeOffset FinishedAt, string Outcome, bool Pong, int Contacts, int Peers, int Suggestions,
    AzureusDhtExchange[] Exchanges)
{
    public string[] SuggestionRevisions { get; init; } = [];
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public BiglyBtSwarmSuggestion[]? StoredSuggestions { get; init; }
    public int? StoredSuggestionCount { get; init; }
    public DownloadTransportHop[] OpenedPath { get; init; } = [];
    public DateTimeOffset? TransportReadyAt { get; init; }
    public string? LastPhase { get; init; }
}
public sealed record AzureusDhtHistoryQuery(int Offset = 0, int Limit = 25, string? Network = null,
    string? Kind = null, string? Outcome = null, string? ExpectedRevision = null);
public sealed record AzureusDhtHistory(AzureusDhtReceipt[] Items, int Offset, int Limit, int Total, bool HistoryWriteFailed)
{
    public string? Revision { get; init; }
    public int? NextOffset { get; init; }
}
public sealed class AzureusDhtHistoryChangedException(string revision) : IOException(I18n.Diagnostic("The DHT history has been changed. Retrieve the first result page again.", "64e89ac58476"))
{
    public string CurrentRevision { get; } = revision;
}

internal static class AzureusDht
{
    internal const uint PingRequest = 1024, PingReply = 1025, FindRequest = 1030, FindReply = 1031, ErrorReply = 1032;
    private const byte Version = 51;
    private const byte Want = 32;
    private const int DatagramLimit = 4096;
    private const int ReplyLimit = 12;

    internal sealed record Envelope(ulong Connection, uint Transaction, int Network, uint Action, bool Related = false);
    internal sealed record Packet(uint Action, byte Version, IPEndPoint? Observed = null, uint? Error = null,
        bool Continuation = false, AzureusDhtContact[]? Contacts = null, AzureusDhtPeer[]? Peers = null, BiglyBtSwarmSuggestion[]? Suggestions = null);

    internal static int Network(string name) => name.Trim().ToLowerInvariant() switch
    {
        "azureus" or "vuze" => 0,
        "biglybt" => 4,
        _ => throw new FormatException(I18n.Diagnostic("Select Azureus or BiglyBT as a DHT network.", "be4752fdb8d0"))
    };

    internal static string NetworkName(int id) => id == 0 ? "Azureus" : "BiglyBT";

    internal static IPEndPoint PublicEndpoint(string text) => IPEndPoint.TryParse(text, out var point) &&
        Gnutella.PublicPeer(point.Address, point.Port) ? point :
        throw new FormatException(I18n.Diagnostic("Specify a known public DHT node as an IPv4 address with UDP port.", "52e54f0b7c61"));

    internal static byte[] Key(string infoHash)
    {
        string value = infoHash.Trim();
        if (value.Length is not (40 or 64) || !value.All(Uri.IsHexDigit) || value.All(letter => letter == '0'))
            throw new FormatException(I18n.Diagnostic("Specify a BitTorrent infohash with 40 or 64 hex characters.", "85c1eedca4bf"));
        byte[] bytes = Convert.FromHexString(value);
        return SHA1.HashData(bytes.AsSpan(0, 20));
    }

    internal static byte[] Request(Envelope request, IPEndPoint? origin, uint instance, long time, byte[]? key)
    {
        if (request.Action is not (PingRequest or FindRequest) ||
            (request.Action == FindRequest ? key is not { Length: 20 } : key is not null))
            throw new FormatException(I18n.Diagnostic("The Azureus DHT query requires a key matching the packet type.", "1479bc3d39b6"));
        var address = origin ?? new(IPAddress.Any, 0);
        byte[] payload = new byte[43];
        BinaryPrimitives.WriteUInt64BigEndian(payload, request.Connection);
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(8), request.Action);
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(12), request.Transaction);
        payload[16] = Version;
        payload[17] = 0xff;
        BinaryPrimitives.WriteInt32BigEndian(payload.AsSpan(18), request.Network);
        payload[22] = Version;
        payload[23] = 4;
        address.Address.GetAddressBytes().CopyTo(payload, 24);
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(28), (ushort)address.Port);
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(30), instance);
        BinaryPrimitives.WriteInt64BigEndian(payload.AsSpan(34), time);
        // v51 has one generic flags byte after the timestamp.
        return key is null ? payload : [.. payload, 20, .. key, request.Related ? (byte)0 : (byte)1, request.Related ? (byte)30 : Want];
    }

    internal static Packet? Parse(ReadOnlySpan<byte> data, Envelope request)
    {
        if (data.Length is < 27 or > DatagramLimit) return null;
        try
        {
            var read = new Reader(data);
            uint action = read.Dword();
            if (read.Dword() != request.Transaction || read.Qword() != request.Connection) return null;
            if (action != ErrorReply && action != request.Action + 1) return null;
            byte version = read.Byte();
            if (version is < Version or > 55) return null;
            read.Byte(); // vendor
            if (read.Dword() != request.Network) return null;
            read.Take(5); // instance and flags
            if (version >= 53) read.Byte();
            if (version >= 54) read.Take(2);
            if (action == PingReply)
            {
                read.Positions();
                if (version >= 52)
                {
                    int alternatives = read.Byte();
                    if (alternatives > 64) return null;
                    for (int i = 0; i < alternatives; i++)
                    {
                        read.Take(4);
                        read.Take(read.Word());
                    }
                }
                return new(action, version);
            }
            if (action == ErrorReply)
            {
                uint error = read.Dword();
                var address = error == 1 ? read.Address() : null;
                if (error == 2)
                {
                    read.Take(read.Byte());
                    read.Take(read.Word());
                }
                return new(action, version, address is not null && Gnutella.PublicPeer(address.Address, address.Port) ? address : null, error);
            }
            bool continuation = read.Flag();
            if (!read.Flag())
            {
                int count = read.Word();
                if (count > 128) return null;
                var nodes = new List<AzureusDhtContact>(count);
                for (int i = 0; i < count; i++)
                {
                    var (endpoint, contactVersion) = read.Contact();
                    if (contactVersion >= Version && Gnutella.PublicPeer(endpoint.Address, endpoint.Port))
                        nodes.Add(new(endpoint.ToString(), contactVersion));
                }
                read.Positions();
                return new(action, version, Continuation: continuation, Contacts: [.. nodes.DistinctBy(node => node.Endpoint)]);
            }

            read.Byte(); // diversification type
            int values = read.Word();
            if (values > 128) return null;
            var peers = new List<AzureusDhtPeer>(values);
            var suggestions = new List<BiglyBtSwarmSuggestion>(request.Related ? values : 0);
            for (int i = 0; i < values; i++)
            {
                read.Take(12); // value version and creation time
                int length = read.Word();
                if (length > 512) return null;
                var value = read.Take(length);
                var (originator, _) = read.Contact();
                byte flags = read.Byte();
                read.Take(2); // lifetime and replication control
                if (request.Related)
                {
                    if ((flags & 0x18) == 0 && BiglyBtSwarm.Decode(value) is { } suggestion) suggestions.Add(suggestion);
                }
                else if (ParsePeer(value, originator, flags) is { } peer) peers.Add(peer);
            }
            return new(action, version, Continuation: continuation, Peers: [.. peers.DistinctBy(peer => peer.Endpoint)],
                Suggestions: request.Related ? [.. suggestions] : null);
        }
        catch (FormatException) { return null; }
    }

    private static AzureusDhtPeer? ParsePeer(ReadOnlySpan<byte> value, IPEndPoint originator, byte flags)
    {
        if (value.Length is < 1 or > 100 || value.ContainsAnyExceptInRange((byte)' ', (byte)'~') ||
            (flags & 0x03) == 0 || (flags & 0x18) != 0) return null;
        string[] fields = Encoding.ASCII.GetString(value).Split(';', StringSplitOptions.TrimEntries);
        int separator = fields[0].IndexOf(':');
        IPAddress address = originator.Address;
        string tcp = fields[0];
        if (separator >= 0)
        {
            if (!IPAddress.TryParse(tcp[..separator], out var specified)) return null;
            address = specified;
            tcp = tcp[(separator + 1)..];
        }
        if (!ushort.TryParse(tcp, NumberStyles.None, CultureInfo.InvariantCulture, out ushort port) ||
            !Gnutella.PublicPeer(address, port)) return null;
        int? udp = originator.Port > 0 ? originator.Port : null;
        bool encryption = fields.Skip(1).Any(field => field.Contains('C'));
        foreach (var field in fields.Skip(1))
            if (ushort.TryParse(field, NumberStyles.None, CultureInfo.InvariantCulture, out ushort alternate) && alternate > 0)
                udp = alternate;
        bool? seeding = (flags & 0x03) switch { 1 => false, 2 => true, _ => null };
        return new(new IPEndPoint(address, port).ToString(), seeding, encryption, udp);
    }

    internal static async Task<AzureusDhtResult> Query(IPEndPoint node, int network, string route, byte[]? key,
        Func<IPEndPoint, CancellationToken, Task<Transport.IProxyDatagrams>> open, CancellationToken token, bool related = false,
        Action<AzureusDhtExchange>? recordExchange = null)
    {
        uint instance = RandomWord();
        using var setup = CancellationTokenSource.CreateLinkedTokenSource(token);
        setup.CancelAfter(TimeSpan.FromSeconds(8));
        using var udp = await open(node, setup.Token);
        IPEndPoint? observed = null;
        bool pong = false;
        int ignored = 0;
        string? encodedKey = key is null ? null : Convert.ToHexStringLower(key);
        var exchanges = new List<AzureusDhtExchange>(4);
        var first = await Exchange("ping", PingRequest, null, null);
        if (first.LastOrDefault() is { } ping)
        {
            observed = ping.Observed;
            pong = ping.Action == PingReply;
            if (observed is not null) pong = (await Exchange("ping-retry", PingRequest, observed, null)).Any(reply => reply.Action == PingReply);
        }
        if (!pong || key is null)
            return new(NetworkName(network), node.ToString(), route, pong, observed?.ToString(), encodedKey, [], [], ignored,
                pong ? "The chosen DHT node responded." : "The selected DHT node did not deliver a valid Pong.")
            { Exchanges = [.. exchanges], Outcome = pong ? "ping-confirmed" : "ping-unconfirmed" };

        var replies = await Exchange("find", FindRequest, observed, key);
        if (replies.LastOrDefault() is { Action: ErrorReply, Error: 1, Observed: { } changed } && !changed.Equals(observed))
        {
            observed = changed;
            replies = await Exchange("find-retry", FindRequest, changed, key);
        }
        var contacts = replies.SelectMany(item => item.Contacts ?? []).DistinctBy(contact => contact.Endpoint).Take(128).ToArray();
        var peers = replies.SelectMany(item => item.Peers ?? []).DistinctBy(peer => peer.Endpoint).Take(64).ToArray();
        var suggestions = related ? BiglyBtSwarm.Collect(replies.SelectMany(reply => reply.Suggestions ?? [])) : null;
        var last = replies.LastOrDefault();
        string detail = last switch
        {
            null when exchanges[^1].Status == "reply-limit" => "The DHT search reached the packet limit without a suitable answer.",
            null => "The DHT node did not answer the search in the time limit.",
            { Action: ErrorReply, Error: 2 } => "The node has locked the query for this key.",
            { Action: ErrorReply, Error: 1 } => "The node reports a changed UDP output.",
            { Action: ErrorReply } => "The node returned a DHT error.",
            { Continuation: true } => "The node reported further packets, and the result contains the received entries.",
            _ when related => $"The node reports {suggestions!.Length} swarm proposals and {contacts.Length} DHT contacts.",
            _ => $"The node reports {peers.Length} public TCP sources; and {contacts.Length} DHT contacts."
        };
        string outcome = last switch
        {
            null => exchanges[^1].Status,
            { Action: ErrorReply } => "node-error",
            { Continuation: true } => "partial",
            _ => "complete"
        };
        return new(NetworkName(network), node.ToString(), route, pong, observed?.ToString(), encodedKey, contacts, peers, ignored, detail, suggestions)
        { Exchanges = [.. exchanges], Outcome = outcome };

        async Task<Packet[]> Exchange(string phase, uint action, IPEndPoint? origin, byte[]? lookup)
        {
            ulong connection = BinaryPrimitives.ReadUInt64BigEndian(RandomNumberGenerator.GetBytes(8)) | (1UL << 63);
            var header = new Envelope(connection, RandomWord(), network, action, Related: related);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(6));
            List<Packet> result = [];
            List<byte[]> uniqueReplies = [];
            var elapsed = Stopwatch.StartNew();
            int invalid = 0, duplicates = 0;
            bool sent = false;
            TimeSpan? firstReply = null;
            string status = "reply-limit";
            try
            {
                await udp.SendPacket(Request(header, origin, instance, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), lookup), deadline.Token);
                sent = true;
                for (int i = 0; i < ReplyLimit; i++)
                {
                    byte[] response = await udp.ReceivePacket(deadline.Token);
                    if (Parse(response, header) is not { } reply) { invalid++; continue; }
                    if (uniqueReplies.Any(bytes => bytes.AsSpan().SequenceEqual(response))) { duplicates++; continue; }
                    firstReply ??= elapsed.Elapsed;
                    uniqueReplies.Add(response);
                    result.Add(reply);
                    if (reply.Continuation) continue;
                    status = reply.Action == ErrorReply ? "node-error" : "answered";
                    break;
                }
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested && deadline.IsCancellationRequested) { status = "timeout"; }
            catch (OperationCanceledException) { status = "cancelled"; throw; }
            catch { status = "failed"; throw; }
            finally
            {
                ignored += invalid + duplicates;
                var lastReply = result.LastOrDefault();
                var exchange = new AzureusDhtExchange(phase, status, result.Count, invalid, duplicates, elapsed.Elapsed,
                    lastReply?.Version, lastReply?.Error)
                {
                    DatagramSent = sent, FirstReplyAfter = firstReply,
                    FinalReplyReceived = lastReply is { Continuation: false, Action: PingReply or FindReply },
                    ReportedEndpoint = lastReply?.Observed?.ToString()
                };
                exchanges.Add(exchange);
                recordExchange?.Invoke(exchange);
            }
            token.ThrowIfCancellationRequested();
            return [.. result];
        }

        static uint RandomWord() => BinaryPrimitives.ReadUInt32BigEndian(RandomNumberGenerator.GetBytes(4));
    }

    private ref struct Reader(ReadOnlySpan<byte> bytes)
    {
        private ReadOnlySpan<byte> remaining = bytes;

        internal ReadOnlySpan<byte> Take(int count)
        {
            if (remaining.Length < count) throw new FormatException(I18n.Diagnostic("Azureus DHT package incomplete.", "23e0975afa31"));
            var value = remaining[..count];
            remaining = remaining[count..];
            return value;
        }

        internal byte Byte() => Take(1)[0];
        internal ushort Word() => BinaryPrimitives.ReadUInt16BigEndian(Take(2));
        internal uint Dword() => BinaryPrimitives.ReadUInt32BigEndian(Take(4));
        internal ulong Qword() => BinaryPrimitives.ReadUInt64BigEndian(Take(8));
        internal bool Flag() => Byte() switch { 0 => false, 1 => true, _ => throw new FormatException(I18n.Diagnostic("Invalid Azureus DHT identifier.", "c11ddddde95c")) };

        internal void Positions()
        {
            int count = Byte();
            for (int i = 0; i < count; i++)
            {
                Byte();
                Take(Byte());
            }
        }

        internal IPEndPoint Address()
        {
            int size = Byte();
            if (size is not (4 or 16)) throw new FormatException(I18n.Diagnostic("Invalid Azureus DHT address.", "500e8648879d"));
            return new(new IPAddress(Take(size)), Word());
        }

        internal (IPEndPoint Endpoint, byte Version) Contact()
        {
            if (Byte() != 1) throw new FormatException(I18n.Diagnostic("Unknown Azureus DHT contact.", "558463f7e848"));
            byte version = Byte();
            return (Address(), version);
        }
    }
}
