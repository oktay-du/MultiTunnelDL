using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

internal static partial class Gnutella
{
    private const byte VendorMessage = 0x31;
    private const int OobHitBudget = 64;
    private const int OobOffers = 16;
    private const int OobPerSender = 8;
    private const int OobTokenSize = 8;
    private const byte UdpCanInflate = 0x08;
    internal const int OobDatagramSize = 4096;

    internal sealed class OobQuery
    {
        private sealed class Offer(byte[] token, int count)
        {
            internal byte[] Token { get; } = token;
            internal int Remaining { get; set; } = count;
            internal HashSet<string> Seen { get; } = new(StringComparer.Ordinal);
        }

        private readonly Dictionary<IPEndPoint, Offer> offers = [];
        private readonly HashSet<string> accepted = new(StringComparer.Ordinal);
        private int reserved;
        private int sent;

        internal OobQuery(IPEndPoint endpoint)
        {
            if (!PublicPeer(endpoint.Address, endpoint.Port))
                throw new ArgumentException(I18n.Diagnostic("Out-of-band hits require a public IPv4 endpoint.", "00780dbeb05c"), nameof(endpoint));
            Id = RandomNumberGenerator.GetBytes(16);
            endpoint.Address.GetAddressBytes().CopyTo(Id, 0);
            BinaryPrimitives.WriteUInt16LittleEndian(Id.AsSpan(13), (ushort)endpoint.Port);
        }

        internal byte[] Id { get; }
        internal int OfferCount => offers.Count;
        internal bool QuerySent => Volatile.Read(ref sent) != 0;

        internal void MarkSent() => Volatile.Write(ref sent, 1);

        internal int KeptHits
        {
            get { lock (accepted) return accepted.Count; }
        }

        internal void RecordHits(IEnumerable<FileLink> hits)
        {
            lock (accepted)
                foreach (var hit in hits) accepted.Add(hit.Key);
        }

        // Both datagram handlers are called by the same reader. TCP readers only update the result count.
        internal byte[]? AcceptOffer(IPEndPoint from, ReadOnlySpan<byte> packet)
        {
            if (offers.Count >= OobOffers || reserved >= OobHitBudget ||
                !PublicPeer(from.Address, from.Port) || offers.ContainsKey(from) ||
                !ReadOobFrame(packet, Id, out byte type, out var body) || !IsVendorMessage(type) || body.Length < 10 ||
                !IsVendorBody(body, "LIME"u8, 12, 3) || body[8] == 0) return null;

            int count = Math.Min(Math.Min((int)body[8], OobPerSender), OobHitBudget - reserved);
            byte[] token = RandomNumberGenerator.GetBytes(OobTokenSize);
            reserved += count;
            offers.Add(from, new(token, count));
            var ack = new byte[8 + 1 + 5 + token.Length];
            "LIME"u8.CopyTo(ack);
            BinaryPrimitives.WriteUInt16LittleEndian(ack.AsSpan(4), 11);
            BinaryPrimitives.WriteUInt16LittleEndian(ack.AsSpan(6), 3);
            ack[8] = (byte)count;
            new byte[] { 0xc3, 0x82, (byte)'S', (byte)'O', (byte)(0x40 | OobTokenSize) }.CopyTo(ack, 9);
            token.CopyTo(ack, 14);
            return Frame(Id, VendorMessage, 1, ack);
        }

        internal void ForgetUnacknowledgedOffer(IPEndPoint from)
        {
            if (offers.Remove(from, out var offer)) reserved -= offer.Remaining;
        }

        internal FileLink[] AcceptHits(IPEndPoint from, ReadOnlySpan<byte> packet)
        {
            if (!offers.TryGetValue(from, out var offer) || offer.Remaining == 0 ||
                !ReadOobFrame(packet, Id, out byte type, out var body) || type != QueryHit ||
                body.IsEmpty || body[0] == 0 || body[0] > offer.Remaining) return [];
            var hits = ReadHits(body, includePush: true, requiredOobToken: offer.Token)
                .Where(hit => offer.Seen.Add(hit.Key + "|" + hit.Identity)).ToArray();
            if (hits.Length == 0) return [];
            offer.Remaining -= body[0];
            RecordHits(hits);
            return hits;
        }
    }

    private static bool ReadOobFrame(ReadOnlySpan<byte> packet, ReadOnlySpan<byte> id, out byte type,
        out ReadOnlySpan<byte> body)
    {
        body = default;
        type = 0;
        // Permit a sender's compression capability flag. Compressed replies are not negotiated.
        if (packet.Length is < HeaderSize or > OobDatagramSize || (packet[17] & ~UdpCanInflate) > 7 || packet[18] > 2 ||
            BinaryPrimitives.ReadUInt32LittleEndian(packet[19..]) != packet.Length - HeaderSize ||
            !packet[..16].SequenceEqual(id)) return false;
        type = packet[16];
        body = packet[HeaderSize..];
        return true;
    }

    private static bool IsVendorMessage(byte type) => type is VendorMessage or 0x32;

    private static bool IsVendorBody(ReadOnlySpan<byte> body, ReadOnlySpan<byte> vendor, ushort selector, ushort version) =>
        body.Length >= 8 && body[..4].SequenceEqual(vendor) &&
        BinaryPrimitives.ReadUInt16LittleEndian(body[4..]) == selector &&
        BinaryPrimitives.ReadUInt16LittleEndian(body[6..]) == version;

    private static byte[] OobSupportedMessages() => Frame(new byte[16], VendorMessage, 1,
        [0, 0, 0, 0, 0, 0, 0, 0, 2, 0, (byte)'B', (byte)'E', (byte)'A', (byte)'R', 11, 0, 1, 0,
            (byte)'L', (byte)'I', (byte)'M', (byte)'E', 12, 0, 3, 0]);

    private static byte[] OobSearchStatus(byte[] id, ushort count)
    {
        byte[] body = [(byte)'B', (byte)'E', (byte)'A', (byte)'R', 12, 0, 1, 0, 0, 0];
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(8), count);
        return Frame(id, VendorMessage, 1, body);
    }

    private static bool HasOobToken(ReadOnlySpan<byte> descriptor, byte[] expected)
    {
        var extensions = QueryHitGgep(descriptor);
        byte[]? actual = null;
        for (int blocks = 0; blocks < 4 && !extensions.IsEmpty && extensions[0] == 0xc3; blocks++)
        {
            var fields = ReadGgepFields(extensions, out int consumed, "SO");
            if (fields is null) return false;
            if (fields.TryGetValue("SO", out var token))
            {
                if (actual is not null) return false;
                actual = token;
            }
            extensions = extensions[consumed..];
        }
        return actual is not null && (extensions.IsEmpty || extensions[0] != 0xc3) &&
            CryptographicOperations.FixedTimeEquals(expected, actual);
    }
}
