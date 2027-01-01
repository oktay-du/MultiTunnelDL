using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

internal static class I2pDhtWire
{
    internal const int MaxPacket = 4096;
    internal const int MaxPeers = 64;
    private const int NodeLength = 54;
    private const string Suffix = ".b32.i2p";

    internal sealed record Contact(string Destination, byte[] Hash, int Port, byte[]? Id = null);
    internal sealed record Reply(byte[] Id, Contact[] Nodes, string[] Peers, byte[]? Token, bool Acknowledgement);
    internal sealed record Request(byte[] Transaction, Contact Sender, string Method, byte[]? Target);

    internal static string ContactKey(Contact node) =>
        FormattableString.Invariant($"{I2pSamSession.HashDestination(node.Hash)}:{node.Port}");

    internal static Contact? Destination(string destination, int port)
    {
        if (port is < 1 or >= 65535) return null;
        var bytes = I2pSamSession.DestinationBytes(destination);
        var hash = bytes is not null ? SHA256.HashData(bytes) : DecodeHash(destination);
        return hash is not null && NotZero(hash) ? new(destination, hash, port) : null;
    }

    internal static Contact[] Bootstrap(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        if (text.Length > 1024) throw new FormatException(I18n.Diagnostic("The I2P-DHT start node list is too long.", "3b931f8143ad"));
        var entries = text.Split([',', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        if (entries.Length > 8) throw new FormatException(I18n.Diagnostic("Enter up to eight I2P DHT starting nodes.", "7192b753a439"));
        var result = new List<Contact>();
        foreach (var entry in entries)
        {
            int split = entry.LastIndexOf(':');
            if (split <= 0 || !int.TryParse(entry.AsSpan(split + 1), NumberStyles.None, CultureInfo.InvariantCulture, out int port) ||
                !entry[..split].EndsWith(Suffix, StringComparison.OrdinalIgnoreCase) ||
                Destination(entry[..split].ToLowerInvariant(), port) is not { } contact)
                throw new FormatException(I18n.Diagnostic("Enter I2P DHT start nodes as <52 characters>.b32.i2p:<Query port>.", "46bc524987ba"));
            if (result.All(other => other.Port != port || !other.Hash.AsSpan().SequenceEqual(contact.Hash)))
                result.Add(contact);
        }
        return result.ToArray();
    }

    internal static byte[] NodeId(byte[] hash, int port)
    {
        var id = RandomNumberGenerator.GetBytes(20);
        hash.AsSpan(0, 6).CopyTo(id);
        id[4] ^= (byte)(port >> 8);
        id[5] ^= (byte)port;
        return id;
    }

    internal static bool ValidNodeId(ReadOnlySpan<byte> id, ReadOnlySpan<byte> hash, int port) =>
        id.Length == 20 && hash.Length == 32 && port is > 0 and < 65535 && id[..4].SequenceEqual(hash[..4]) &&
        id[4] == (byte)(hash[4] ^ (port >> 8)) && id[5] == (byte)(hash[5] ^ port);

    internal static byte[] GetPeers(byte[] id, byte[] transaction, byte[] infoHash)
    {
        using var output = new MemoryStream();
        output.Write("d1:ad2:id20:"u8);
        output.Write(id);
        output.Write("9:info_hash20:"u8);
        output.Write(infoHash);
        output.Write("e1:q9:get_peers1:t"u8);
        WriteBytes(output, transaction);
        output.Write("1:y1:qe"u8);
        return output.ToArray();
    }

    internal static byte[] AnnounceSeed(byte[] id, byte[] transaction, byte[] infoHash, byte[] token)
    {
        using var output = new MemoryStream();
        output.Write("d1:ad2:id20:"u8);
        output.Write(id);
        output.Write("9:info_hash20:"u8);
        output.Write(infoHash);
        // I2P uses the destination for streaming. The announce port is for compatibility.
        output.Write("4:porti6881e4:seedi1e5:token"u8);
        WriteBytes(output, token);
        output.Write("e1:q13:announce_peer1:t"u8);
        WriteBytes(output, transaction);
        output.Write("1:y1:qe"u8);
        return output.ToArray();
    }

    internal static byte[] Answer(byte[] id, Request request, IEnumerable<Contact> nodes)
    {
        using var output = new MemoryStream();
        output.Write("d1:rd2:id20:"u8);
        output.Write(id);
        if (request.Method != "ping")
        {
            var contacts = nodes.Where(node => node.Id is not null).Take(8).ToArray();
            output.Write("5:nodes"u8);
            var compact = new byte[contacts.Length * NodeLength];
            for (int index = 0; index < contacts.Length; index++)
            {
                var node = contacts[index];
                var item = compact.AsSpan(index * NodeLength, NodeLength);
                node.Id!.CopyTo(item);
                node.Hash.CopyTo(item[20..]);
                BinaryPrimitives.WriteUInt16BigEndian(item[52..], (ushort)node.Port);
            }
            WriteBytes(output, compact);
            // Lookup-only nodes do not issue announce tokens or store announcements.
        }
        output.Write("e1:t"u8);
        WriteBytes(output, request.Transaction);
        output.Write("1:y1:re"u8);
        return output.ToArray();
    }

    internal static Request? ReadRequest(Dictionary<string, Bencode> map, byte[] transaction, Contact sender)
    {
        if (!IsType(map, "q"u8) || map.GetValueOrDefault("a")?.Value is not Dictionary<string, Bencode> args ||
            Bytes(args, "id") is not { Length: 20 } id || !ValidNodeId(id.Span, sender.Hash, sender.Port))
            return null;
        var query = Bytes(map, "q").GetValueOrDefault().Span;
        if (query.SequenceEqual("ping"u8)) return new(transaction, sender with { Id = id.ToArray() }, "ping", null);
        string? method = query.SequenceEqual("find_node"u8) ? "find_node" : query.SequenceEqual("get_peers"u8) ? "get_peers" : null;
        if (method is null || Bytes(args, method == "find_node" ? "target" : "info_hash") is not { Length: 20 } target)
            return null;
        return new(transaction, sender with { Id = id.ToArray() }, method, target.ToArray());
    }

    internal static Reply? ReadReply(Dictionary<string, Bencode> map, Contact expected)
    {
        if (!IsType(map, "r"u8) || map.GetValueOrDefault("r")?.Value is not Dictionary<string, Bencode> args ||
            Bytes(args, "id") is not { Length: 20 } id || !ValidNodeId(id.Span, expected.Hash, expected.Port) ||
            expected.Id is { } pinned && !id.Span.SequenceEqual(pinned))
            return null;
        var nodes = new List<Contact>();
        if (args.TryGetValue("nodes", out var field))
        {
            if (field.Value is not ReadOnlyMemory<byte> packed || packed.Length % NodeLength != 0) return null;
            for (int offset = 0; offset < packed.Length && nodes.Count < 16; offset += NodeLength)
            {
                var item = packed.Span.Slice(offset, NodeLength);
                var hash = item.Slice(20, 32);
                int port = BinaryPrimitives.ReadUInt16BigEndian(item[52..]);
                if (NotZero(hash) && ValidNodeId(item[..20], hash, port))
                    nodes.Add(new(I2pSamSession.HashDestination(hash), hash.ToArray(), port, item[..20].ToArray()));
            }
        }
        var peers = new HashSet<string>(StringComparer.Ordinal);
        if (args.TryGetValue("values", out var offers))
        {
            if (offers.Value is not List<Bencode> values) return null;
            foreach (var value in values.Take(MaxPeers))
                if (value.Value is ReadOnlyMemory<byte> { Length: 32 } hash && NotZero(hash.Span))
                    peers.Add(I2pSamSession.HashDestination(hash.Span));
        }
        bool hasResults = args.ContainsKey("nodes") || args.ContainsKey("values");
        bool hasToken = args.ContainsKey("token");
        var token = hasResults && Bytes(args, "token") is { Length: > 0 and <= 64 } offered ? offered.ToArray() : null;
        return new(id.ToArray(), nodes.ToArray(), peers.ToArray(), token, !hasResults && !hasToken);
    }

    internal static bool IsType(Dictionary<string, Bencode> map, ReadOnlySpan<byte> type) =>
        Bytes(map, "y") is { } value && value.Span.SequenceEqual(type);

    internal static ReadOnlyMemory<byte>? Bytes(Dictionary<string, Bencode> map, string key) =>
        map.GetValueOrDefault(key)?.Value is ReadOnlyMemory<byte> bytes ? bytes : null;

    internal static bool NotZero(ReadOnlySpan<byte> hash) => hash.IndexOfAnyExcept((byte)0) >= 0;

    private static void WriteBytes(Stream output, ReadOnlySpan<byte> value)
    {
        output.Write(Encoding.ASCII.GetBytes(value.Length.ToString(CultureInfo.InvariantCulture) + ":"));
        output.Write(value);
    }

    internal static byte[]? DecodeHash(string destination)
    {
        if (destination.Length != 52 + Suffix.Length || !destination.EndsWith(Suffix, StringComparison.OrdinalIgnoreCase))
            return null;
        const string alphabet = "abcdefghijklmnopqrstuvwxyz234567";
        var hash = new byte[32];
        uint buffer = 0;
        int bits = 0, offset = 0;
        foreach (char character in destination.AsSpan(0, 52))
        {
            int value = alphabet.IndexOf(char.ToLowerInvariant(character));
            if (value < 0) return null;
            buffer = (buffer << 5) | (uint)value;
            bits += 5;
            if (bits < 8) continue;
            bits -= 8;
            hash[offset++] = (byte)(buffer >> bits);
        }
        return (buffer & 15) == 0 ? hash : null;
    }
}
