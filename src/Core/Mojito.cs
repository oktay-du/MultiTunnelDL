using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

internal static partial class Mojito
{
    private const int EnvelopeLength = 23;
    private const int HeaderLength = 61;
    private const int KeyLength = 20;
    private const int MessageIdLength = 16;
    private const int MaxPacketSize = 1440;
    private const int MaxLookupRequests = 12;
    private const int MaxResultValues = 16;
    private const byte DhtMessage = 0x44;
    private const byte Firewalled = 1;
    private const byte ShuttingDown = 2;
    private const uint AnyValue = 0x2a2a2a2a;
    internal const uint AlternateLocation = 0x414c4f43; // ALOC
    internal const uint PushProxies = 0x50524f58; // PROX
    internal const uint NodePushEntry = 0x4e4f5045; // NOPE

    internal enum Opcode : byte { Ping = 1, Pong = 2, FindNode = 5, Nodes = 6, FindValue = 7, Values = 8 }

    internal sealed record Contact(byte[] Id, IPEndPoint Endpoint, string Vendor, byte Major, byte Minor);
    internal sealed record Value(Contact Creator, byte[] Key, uint Type, ushort Version, byte[] Data);
    internal sealed record Reply(Opcode Type, Contact Sender, byte Flags, IPEndPoint? Observed,
        Contact[] Neighbors, Value[] Values, byte[][] SecondaryKeys);
    internal sealed record ExchangeResult(IPEndPoint Endpoint, Reply? Reply, string Status, double Milliseconds, string Code, int IgnoredPackets);
    internal sealed record LookupResult(Value[] Values, ExchangeResult[] Requests);

    internal delegate Task<Transport.IProxyDatagrams> OpenDatagrams(IPEndPoint endpoint, CancellationToken token);

    internal static bool IsPublicEndpoint(IPEndPoint endpoint) => Gnutella.PublicPeer(endpoint.Address, endpoint.Port);

    internal static byte[] LookupKey(uint type, string value)
    {
        if (type == AlternateLocation) return Gnutella.Sha1Bytes(value);
        if (type == PushProxies && Gnutella.ValidPushId(value)) return SHA1.HashData(Convert.FromHexString(value));
        throw new FormatException(I18n.Diagnostic("For Mojito Push proxys, specify a hexadecimal Gnutella client ID with 32 characters.", "c5c37e308f3e"));
    }

    internal static byte[] Request(Opcode opcode, ReadOnlySpan<byte> messageId, ReadOnlySpan<byte> ownId,
        ReadOnlySpan<byte> key = default, uint valueType = 0, byte[][]? secondaryKeys = null)
    {
        int secondaryCount = secondaryKeys?.Length ?? 0;
        if (messageId.Length != MessageIdLength || ownId.Length != KeyLength ||
            secondaryCount > 4 || secondaryKeys?.Any(id => id.Length != KeyLength) == true)
            throw new ArgumentException(I18n.Diagnostic("Invalid Mojito message identifier.", "e953ece66da4"));
        if ((opcode is Opcode.FindNode or Opcode.FindValue) != (key.Length == KeyLength))
            throw new ArgumentException(I18n.Diagnostic("Mojito requires a 160-bit search key.", "3b30f5032013"));

        int size = opcode switch
        {
            Opcode.Ping when key.IsEmpty => 0,
            Opcode.FindNode => KeyLength,
            Opcode.FindValue when valueType is AlternateLocation or PushProxies or AnyValue =>
                KeyLength + 1 + secondaryCount * KeyLength + 4,
            _ => throw new ArgumentException(I18n.Diagnostic("Unknown Mojito request.", "7098045ac704"))
        };

        var packet = new byte[HeaderLength + size];
        messageId.CopyTo(packet);
        packet[16] = DhtMessage;
        BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(19), packet.Length - EnvelopeLength);
        packet[23] = (byte)opcode;
        "MTDL"u8.CopyTo(packet.AsSpan(24));
        ownId.CopyTo(packet.AsSpan(30));
        // A passive requester has no incoming UDP port. The peer uses the datagram's observed source.
        packet[50] = 4;
        IPAddress.Loopback.GetAddressBytes().CopyTo(packet, 51);
        packet[57] = 1;
        packet[58] = Firewalled;
        key.CopyTo(packet.AsSpan(HeaderLength));
        if (opcode == Opcode.FindValue)
        {
            int offset = HeaderLength + KeyLength;
            packet[offset++] = (byte)secondaryCount;
            foreach (var secondaryKey in secondaryKeys ?? [])
            {
                secondaryKey.CopyTo(packet, offset);
                offset += KeyLength;
            }
            BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(offset), valueType);
        }
        return packet;
    }

    internal static Reply? ReadReply(ReadOnlySpan<byte> packet, ReadOnlySpan<byte> messageId, Opcode request,
        IPEndPoint source, byte[]? expectedNodeId = null)
    {
        if (packet.Length is < HeaderLength or > MaxPacketSize || !packet[..MessageIdLength].SequenceEqual(messageId) ||
            packet[16] != DhtMessage || packet[17] != 0 || packet[50] != 4 ||
            BinaryPrimitives.ReadUInt32LittleEndian(packet[19..]) != packet.Length - EnvelopeLength)
            return null;

        var opcode = (Opcode)packet[23];
        bool expected = request switch
        {
            Opcode.Ping => opcode == Opcode.Pong,
            Opcode.FindNode => opcode == Opcode.Nodes,
            Opcode.FindValue => opcode is Opcode.Nodes or Opcode.Values,
            _ => false
        };
        if (!expected) return null;

        var reader = new PacketReader(packet[24..]);
        var sender = reader.ReadContact();
        if (!ValidId(sender.Id) || expectedNodeId is not null && !sender.Id.AsSpan().SequenceEqual(expectedNodeId))
            return null;
        _ = reader.ReadByte(); // instance
        byte flags = reader.ReadByte();
        reader.ReadBytes(reader.ReadUInt16()); // optional header

        IPEndPoint? observed = null;
        Contact[] contacts = [];
        Value[] values = [];
        byte[][] secondaries = [];
        switch (opcode)
        {
            case Opcode.Pong:
                var endpoint = reader.ReadEndpoint();
                if (IsPublicEndpoint(endpoint)) observed = endpoint;
                reader.ReadBytes(reader.ReadCount(KeyLength)); // size estimate
                break;
            case Opcode.Nodes:
                reader.ReadBytes(reader.ReadByte()); // STORE token, unused by this passive client
                contacts = new Contact[reader.ReadCount(20)];
                for (int index = 0; index < contacts.Length; index++) contacts[index] = reader.ReadContact();
                contacts = contacts.Where(contact => ValidId(contact.Id) && IsPublicEndpoint(contact.Endpoint)).ToArray();
                break;
            case Opcode.Values:
                reader.ReadBytes(4); // publisher's request-load estimate
                values = new Value[reader.ReadCount(32)];
                for (int index = 0; index < values.Length; index++)
                {
                    var creator = reader.ReadContact();
                    var key = reader.ReadBytes(KeyLength).ToArray();
                    uint type = BinaryPrimitives.ReadUInt32BigEndian(reader.ReadBytes(4));
                    ushort version = reader.ReadUInt16();
                    var data = reader.ReadBytes(reader.ReadUInt16()).ToArray();
                    // The connected remote endpoint is more authoritative than that same node's advertised IP.
                    if (creator.Id.AsSpan().SequenceEqual(sender.Id))
                        creator = creator with { Endpoint = new(source.Address, creator.Endpoint.Port == 0 ? source.Port : creator.Endpoint.Port) };
                    values[index] = new(creator, key, type, version, data);
                }
                secondaries = new byte[reader.ReadCount(32)][];
                for (int index = 0; index < secondaries.Length; index++) secondaries[index] = reader.ReadBytes(KeyLength).ToArray();
                break;
        }
        if (!reader.AtEnd) throw new InvalidDataException(I18n.Diagnostic("Unexpected bytes at the end of the Mojito response.", "2ad270def038"));
        return new(opcode, sender with { Endpoint = source }, flags, observed, contacts, values, secondaries);
    }

    internal static Task<ExchangeResult[]> Check(IPEndPoint[] seeds, OpenDatagrams open, CancellationToken token)
    {
        byte[] ownId = RandomNumberGenerator.GetBytes(KeyLength);
        return Task.WhenAll(seeds.Select(seed => Exchange(Opcode.Ping, seed, null, ownId, null, 0, null, open, token)));
    }

    internal static Task<LookupResult> FindNodes(byte[] key, IPEndPoint[] seeds, OpenDatagrams open, CancellationToken token) =>
        Find(key, 0, seeds, open, token);

    internal static Contact[] ClosestContacts(IEnumerable<Contact> contacts, byte[] key) =>
        contacts.OrderBy(contact => contact.Id, Comparer<byte[]?>.Create((left, right) => CompareDistance(left, right, key)))
            .DistinctBy(contact => Convert.ToHexString(contact.Id)).DistinctBy(contact => contact.Endpoint).Take(20).ToArray();

    internal static async Task<LookupResult> Find(byte[] key, uint valueType, IPEndPoint[] seeds, OpenDatagrams open,
        CancellationToken token)
    {
        byte[] ownId = RandomNumberGenerator.GetBytes(KeyLength);
        var opcode = valueType == 0 ? Opcode.FindNode : Opcode.FindValue;
        // A GUID lookup can return either a proxy list or a node publishing itself as a proxy.
        uint wireType = valueType == PushProxies ? AnyValue : valueType;
        var candidates = new Dictionary<IPEndPoint, byte[]?>();
        foreach (var seed in seeds) candidates.TryAdd(seed, null);
        HashSet<IPEndPoint> queried = [];
        HashSet<string> knownIds = new(StringComparer.Ordinal);
        List<ExchangeResult> requests = [];
        List<Value> values = [];
        var stored = new HashSet<string>(StringComparer.Ordinal);
        var distance = Comparer<byte[]?>.Create((left, right) => CompareDistance(left, right, key));

        while (requests.Count < MaxLookupRequests && values.Count < MaxResultValues)
        {
            token.ThrowIfCancellationRequested();
            var batch = candidates.Where(candidate => !queried.Contains(candidate.Key))
                .OrderBy(candidate => candidate.Value, distance).Take(Math.Min(3, MaxLookupRequests - requests.Count)).ToArray();
            if (batch.Length == 0) break;
            foreach (var candidate in batch) queried.Add(candidate.Key);
            var replies = await Task.WhenAll(batch.Select(candidate =>
                Exchange(opcode, candidate.Key, candidate.Value, ownId, key, wireType, null, open, token)));
            requests.AddRange(replies);
            if (opcode == Opcode.FindNode && replies.Any(result => result.Reply is { } reply && reply.Sender.Id.AsSpan().SequenceEqual(key)))
                break;
            foreach (var result in replies)
            {
                if (result.Reply is not { } reply) continue;
                knownIds.Add(Convert.ToHexString(reply.Sender.Id));
                if (reply.Type == Opcode.Nodes)
                {
                    foreach (var contact in reply.Neighbors)
                        if (!contact.Id.AsSpan().SequenceEqual(ownId) && candidates.Count < 128 &&
                            !candidates.ContainsKey(contact.Endpoint) && knownIds.Add(Convert.ToHexString(contact.Id)))
                            candidates.Add(contact.Endpoint, contact.Id);
                    continue;
                }
                AddValues(reply.Values);
                if (values.Count >= MaxResultValues || requests.Count == MaxLookupRequests) continue;
                var secondary = reply.SecondaryKeys.Where(ValidId).DistinctBy(Convert.ToHexString).Take(4).ToArray();
                if (secondary.Length == 0) continue;
                var extra = await Exchange(Opcode.FindValue, result.Endpoint, reply.Sender.Id, ownId,
                    key, wireType, secondary, open, token);
                requests.Add(extra);
                if (extra.Reply is { Type: Opcode.Values } more)
                    AddValues(more.Values.Where(value => secondary.Any(id => id.AsSpan().SequenceEqual(value.Creator.Id))));
            }
        }

        return new([.. values], [.. requests]);

        void AddValues(IEnumerable<Value> found)
        {
            foreach (var value in found)
            {
                if (values.Count >= MaxResultValues) return;
                if ((value.Type == valueType || valueType == PushProxies && value.Type == NodePushEntry) &&
                    value.Key.AsSpan().SequenceEqual(key) && ValidId(value.Creator.Id) &&
                    value.Data.Length > 0 && stored.Add(Convert.ToHexString(value.Creator.Id) + "|" + Convert.ToHexString(value.Data)))
                    values.Add(value);
            }
        }
    }

    private static async Task<ExchangeResult> Exchange(Opcode opcode, IPEndPoint endpoint, byte[]? knownId, byte[] ownId,
        byte[]? key, uint type, byte[][]? secondary, OpenDatagrams open, CancellationToken token)
    {
        if (!IsPublicEndpoint(endpoint)) throw new FormatException(I18n.Diagnostic("Mojito requires a public IPv4 address with UDP port.", "e228cc9e6083"));
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        int ignored = 0;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(4));
        try
        {
            using var datagrams = await open(endpoint, timeout.Token);
            byte[] messageId = RandomNumberGenerator.GetBytes(MessageIdLength);
            await datagrams.SendPacket(Request(opcode, messageId, ownId, key, type, secondary), timeout.Token);
            for (int received = 0; received < 8; received++)
            {
                var packet = await datagrams.ReceivePacket(timeout.Token);
                try
                {
                    if (ReadReply(packet, messageId, opcode, endpoint, knownId) is { } reply &&
                        !reply.Sender.Id.AsSpan().SequenceEqual(ownId) && (reply.Flags & ShuttingDown) == 0)
                        return reply.Type switch
                        {
                            Opcode.Pong => Result(reply, "pong", "Mojito-PONG confirmed"),
                            Opcode.Nodes => Result(reply, "nodes", "Mojito node list confirmed"),
                            _ => Result(reply, "values", "Mojito value response confirmed")
                        };
                }
                catch (InvalidDataException) { }
                ignored++;
            }
            return Result(null, "unmatched-packets", "No suitable Mojito answer");
        }
        catch (Exception error) when (!token.IsCancellationRequested &&
            error is IOException or SocketException or HttpRequestException or OperationCanceledException)
        {
            if (error is not OperationCanceledException)
                return Result(null, "udp-error", "Mojito-UDP connection failed.");
            return ignored == 0 ? Result(null, "timeout", "Mojito's response was missing.") :
                Result(null, "unmatched-packets", "Mojito has not provided a suitable answer until the time limit.");
        }

        ExchangeResult Result(Reply? reply, string code, string status) =>
            new(endpoint, reply, status, System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds, code, ignored);
    }

    private static bool ValidId(byte[] id) => id.Length == KeyLength && id.Any(value => value != 0);

    private static int CompareDistance(byte[]? left, byte[]? right, byte[] key)
    {
        if (left is null) return right is null ? 0 : -1;
        if (right is null) return 1;
        for (int index = 0; index < KeyLength; index++)
        {
            int comparison = (left[index] ^ key[index]).CompareTo(right[index] ^ key[index]);
            if (comparison != 0) return comparison;
        }
        return 0;
    }

    private ref struct PacketReader(ReadOnlySpan<byte> bytes)
    {
        private ReadOnlySpan<byte> remaining = bytes;
        internal bool AtEnd => remaining.IsEmpty;

        internal ReadOnlySpan<byte> ReadBytes(int amount)
        {
            if (amount > remaining.Length) throw new InvalidDataException(I18n.Diagnostic("Incomplete Mojito response.", "793bad2f52b6"));
            var result = remaining[..amount];
            remaining = remaining[amount..];
            return result;
        }

        internal byte ReadByte() => ReadBytes(1)[0];

        internal ushort ReadUInt16() => BinaryPrimitives.ReadUInt16BigEndian(ReadBytes(2));

        internal int ReadCount(int maximum)
        {
            int result = ReadByte();
            if (result > maximum) throw new InvalidDataException(I18n.Diagnostic("Too many entries in the Mojito answer.", "2a07b569c4d4"));
            return result;
        }

        internal IPEndPoint ReadEndpoint()
        {
            int size = ReadByte();
            if (size is not (4 or 16)) throw new InvalidDataException(I18n.Diagnostic("Unknown Mojito address format.", "177e838b5a52"));
            return new(new IPAddress(ReadBytes(size)), ReadUInt16());
        }

        internal Contact ReadContact()
        {
            var label = ReadBytes(4);
            string vendor = label.IndexOfAnyExceptInRange((byte)32, (byte)126) < 0 ? Encoding.ASCII.GetString(label) : "?";
            byte major = ReadByte();
            byte minor = ReadByte();
            return new(ReadBytes(KeyLength).ToArray(), ReadEndpoint(), vendor, major, minor);
        }
    }
}
