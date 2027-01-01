using System.Buffers.Binary;
using System.Net;
using System.Text;
using MultiTunnelDL.Core;

internal static class GnutellaOobOfflineChecks
{
    internal static async Task Run(string digest)
    {
        var endpoint = new IPEndPoint(IPAddress.Parse("8.8.4.4"), 6346);
        var peer = new IPEndPoint(IPAddress.Parse("1.1.1.1"), 12345);
        var other = new IPEndPoint(peer.Address, peer.Port + 1);
        var query = new Gnutella.OobQuery(endpoint);
        if (!query.Id.AsSpan(0, 4).SequenceEqual(endpoint.Address.GetAddressBytes()) ||
            BinaryPrimitives.ReadUInt16LittleEndian(query.Id.AsSpan(13)) != endpoint.Port)
            throw new InvalidOperationException("An OOB query ID must encode the public IPv4 address and UDP port.");

        byte[] announcement = Packet(query.Id, 0x31, [.. "LIME"u8, 12, 0, 3, 0, 15, 1, 0x41]);
        byte[] obsolete = [.. announcement];
        obsolete[29] = 2;
        var privatePeer = new IPEndPoint(IPAddress.Loopback, 12345);
        byte[] unrelated = [.. announcement];
        unrelated[6] ^= 1;
        if (query.AcceptOffer(privatePeer, announcement) is not null || query.AcceptOffer(peer, obsolete) is not null ||
            query.AcceptOffer(peer, unrelated) is not null || query.AcceptOffer(peer, announcement[..^1]) is not null)
            throw new InvalidOperationException("Only public IPv4 OOB v3 offers for the current search may receive an ACK.");
        byte[] ack = query.AcceptOffer(peer, announcement) ?? throw new InvalidOperationException("The OOB v3 offer needs an ACK.");
        if (!ack.AsSpan(0, 16).SequenceEqual(query.Id) || ack[16] != 0x31 ||
            !ack.AsSpan(23, 9).SequenceEqual(new byte[] { (byte)'L', (byte)'I', (byte)'M', (byte)'E', 11, 0, 3, 0, 8 }) ||
            query.AcceptOffer(peer, announcement) is not null || query.OfferCount != 1)
            throw new InvalidOperationException("OOB offers are acknowledged once with a bounded result count and the correct vendor selector.");
        byte[] token = Gnutella.ReadGgepFields(ack.AsSpan(32), "SO")?["SO"] ?? [];
        if (token.Length != 8) throw new InvalidOperationException("The ACK must carry a non-empty GGEP SO token.");

        byte[] record = [1, 0xca, 0x18, 1, 1, 1, 1, 0, 0, 0, 0, 7, 0, 0, 0, 3, 0, 0, 0,
            .. "example.txt\0"u8, .. Encoding.ASCII.GetBytes($"urn:sha1:{digest}\0")];
        byte[] otherExtension = [0xc3, 0x81, (byte)'X', 0x40];
        byte[] key = ack[32..];
        byte[] wrongKey = [.. key];
        wrongKey[^1] ^= 1;
        byte[] descriptor = [.. "LIME"u8, 4, 0x20, 0x20, 1, 0, 0];
        byte[] servent = Convert.FromHexString("00112233445566778899AABBCCDDEEFF");
        byte[] response = Packet(query.Id, 0x81, [.. record, .. descriptor, .. otherExtension, .. key, 0, .. servent]);
        byte[] missingToken = Packet(query.Id, 0x81, [.. record, .. descriptor, .. otherExtension, 0, .. servent]);
        byte[] badToken = Packet(query.Id, 0x81, [.. record, .. descriptor, .. wrongKey, 0, .. servent]);
        byte[] duplicateToken = Packet(query.Id, 0x81, [.. record, .. descriptor, .. wrongKey, .. key, 0, .. servent]);
        if (query.AcceptHits(other, response).Length != 0 || query.AcceptHits(peer, missingToken).Length != 0 ||
            query.AcceptHits(peer, badToken).Length != 0 || query.AcceptHits(peer, duplicateToken).Length != 0 ||
            query.AcceptHits(peer, response).Single().Sha1 != digest || query.AcceptHits(peer, response).Length != 0)
            throw new InvalidOperationException("The result must echo one correct token from the acknowledged endpoint and must not replay.");

        byte[] status = Packet(query.Id, 0x31, [.. "BEAR"u8, 11, 0, 1, 0]);
        using var input = new MemoryStream([.. "GNUTELLA/0.6 200 OK\r\nX-Ultrapeer: True\r\n\r\n"u8, .. status]);
        using var output = new MemoryStream();
        using var stream = new FeatureBatchChecks.DuplexFixture(input, output);
        await Gnutella.Search(stream, "example", default, query);
        byte[] bytes = output.ToArray();
        if (bytes.AsSpan().IndexOf("Vendor-Message: 0.2\r\n"u8) < 0 ||
            bytes.AsSpan().IndexOf(Packet(query.Id, 0x80, [0xdc, 64, .. "example\0"u8, 0xc3, 0x82, .. "SO"u8, 0x40], ttl: 2)) < 0 ||
            bytes.AsSpan().IndexOf(Packet(query.Id, 0x31, [.. "BEAR"u8, 12, 0, 1, 0, 1, 0])) < 0 ||
            !bytes.AsSpan().EndsWith(Packet(query.Id, 0x31, [.. "BEAR"u8, 12, 0, 1, 0, 0xff, 0xff])))
            throw new InvalidOperationException("OOB searches must advertise secure replies and report leaf-guided status.");
    }

    private static byte[] Packet(byte[] id, byte type, byte[] body, byte ttl = 1)
    {
        var packet = new byte[23 + body.Length];
        id.CopyTo(packet, 0);
        packet[16] = type;
        packet[17] = ttl;
        BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(19), body.Length);
        body.CopyTo(packet, 23);
        return packet;
    }
}
