using System.Buffers.Binary;
using System.Net;
using MultiTunnelDL.Core;

internal static class MojitoOfflineChecks
{
    private static readonly IPEndPoint Seed = new(IPAddress.Parse("8.8.4.4"), 6346);
    private static readonly IPEndPoint Neighbor = new(IPAddress.Parse("9.9.9.9"), 7646);
    private static readonly byte[] SeedId = Convert.FromHexString("102132435465768798A9BACBDCEDFE0F11112233");
    private static readonly byte[] NeighborId = Convert.FromHexString("101112131415161718191A1B1C1D1E1F20212223");
    private const string FileSha1 = "VGMT4NSHA2AWVOR6EVYXQUGCNSONBWE5";
    private const string ClientId = "00112233445566778899AABBCCDDEEFF";

    internal static async Task Run()
    {
        byte[] id = Convert.FromHexString("0123456789ABCDEFFEDCBA9876543210");
        byte[] key = Mojito.LookupKey(Mojito.AlternateLocation, "urn:sha1:" + FileSha1);
        byte[] find = Mojito.Request(Mojito.Opcode.FindValue, id, SeedId, key, Mojito.AlternateLocation, [NeighborId]);
        if (find.Length != 106 || !find.AsSpan(0, 16).SequenceEqual(id) || find[16] != 0x44 ||
            BinaryPrimitives.ReadInt32LittleEndian(find.AsSpan(19, 4)) != 83 || find[23] != 7 ||
            find[50] != 4 || find[55] != 0 || find[56] != 0 || find[58] != 1 ||
            !find.AsSpan(61, 20).SequenceEqual(key) || find[81] != 1 ||
            !find.AsSpan(82, 20).SequenceEqual(NeighborId) || !find.AsSpan(102).SequenceEqual("ALOC"u8))
            throw new InvalidOperationException("The Mojito FIND_VALUE wire layout must match the IPv4 passive-client contract.");

        byte[] pong = Response(2, id, SeedId, Seed, [4, 4, 2, 2, 2, 0x83, 0x84, 1, 7]);
        if (Mojito.ReadReply(pong, id, Mojito.Opcode.Ping, Seed, SeedId) is not { Observed.Port: 33668 } ||
            Mojito.ReadReply(pong, id, Mojito.Opcode.FindValue, Seed) is not null ||
            Mojito.ReadReply(pong, new byte[16], Mojito.Opcode.Ping, Seed) is not null ||
            Mojito.ReadReply(pong, id, Mojito.Opcode.Ping, Seed, NeighborId) is not null)
            throw new InvalidOperationException("Mojito must associate each datagram with the correct request and known node.");

        byte[] proxyValue = [0xc3, 9, .. "client-id"u8, 0x50, .. Convert.FromHexString(ClientId),
            0x87, .. "proxies"u8, 0x4e,
            6, 1, 1, 1, 1, 0x18, 0xca, 6, 10, 0, 0, 1, 0x18, 0xca];
        byte[] proxyKey = Mojito.LookupKey(Mojito.PushProxies, ClientId);
        var value = Mojito.ReadReply(Response(8, id, SeedId, Seed,
            [0, 0, 0, 0, 1, .. Entity(NeighborId, Neighbor, proxyKey, "PROX"u8, 0, proxyValue), 0]),
            id, Mojito.Opcode.FindValue, Seed)?.Values.Single() ??
            throw new InvalidOperationException("The Mojito PROX fixture could not be read.");
        if (Mojito.ReadProxyLocations(value, Convert.FromHexString(ClientId)).Single().ToString() != "1.1.1.1:6346" ||
            Mojito.ReadProxyLocations(value, new byte[16]).Length != 0)
            throw new InvalidOperationException("The Mojito proxy list must match a client ID and preserve only public endpoints.");

        byte[] nodePush = [0xc3, 4, .. "guid"u8, 0x50, .. Convert.FromHexString(ClientId), 0x84, .. "port"u8, 0x42, 0x18, 0xcb];
        var publisher = value with { Type = Mojito.NodePushEntry, Data = nodePush };
        if (Mojito.ReadProxyLocations(publisher, Convert.FromHexString(ClientId)).Single().ToString() != "9.9.9.9:6347" ||
            Mojito.ReadProxyLocations(publisher, new byte[16]).Length != 0)
            throw new InvalidOperationException("A Mojito NOPE value must name the selected client and use the public creator address.");

        byte[] aloc = [0xc3, 9, .. "client-id"u8, 0x50, .. Convert.FromHexString(ClientId),
            4, .. "port"u8, 0x42, 0x18, 0xca, 10, .. "firewalled"u8, 0x41, 0, 0x86, .. "length"u8, 0x41, 3];
        var found = await Mojito.Find(key, Mojito.AlternateLocation, [Seed], OpenFixture, default);
        var location = Mojito.ReadFileLocation(found.Values.Single());
        if (found.Requests.Length != 3 || found.Requests[0].Reply?.Type != Mojito.Opcode.Nodes ||
            found.Requests[1].Reply?.Type != Mojito.Opcode.Values || found.Requests[2].Reply?.Type != Mojito.Opcode.Values ||
            found.Requests.Any(request => request.IgnoredPackets != 1) || found.Requests[0].Code != "nodes" ||
            location?.Endpoint?.ToString() != "9.9.9.9:6346" || location.Size != 3 || location.Firewalled ||
            location.ClientId != ClientId)
            throw new InvalidOperationException("The DHT lookup must follow a public referral and resolve matching secondary records.");
        var nodes = await Mojito.FindNodes(NeighborId, [Seed], OpenFixture, default);
        if (nodes.Requests.Length != 2 || nodes.Requests.Last().Reply is not { Type: Mojito.Opcode.Nodes } node ||
            !node.Sender.Id.AsSpan().SequenceEqual(NeighborId) || !node.Sender.Endpoint.Equals(Neighbor))
            throw new InvalidOperationException("The node lookup must verify the exact referred ID before treating it as a responding node.");
        Console.WriteLine("Mojito packet, transaction, referral and advertised source fixtures passed.");

        Task<Transport.IProxyDatagrams> OpenFixture(IPEndPoint endpoint, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (endpoint.Equals(Seed))
                return Task.FromResult<Transport.IProxyDatagrams>(new DatagramFixture(request => Response(6, request[..16], SeedId, Seed,
                    [4, 1, 2, 3, 4, 2, .. Contact(NeighborId, Neighbor), .. Contact(SeedId, new(IPAddress.Loopback, 7646))])));
            if (!endpoint.Equals(Neighbor)) throw new InvalidOperationException("An unexpected endpoint was used by Mojito.");
            return Task.FromResult<Transport.IProxyDatagrams>(new DatagramFixture(request =>
            {
                byte[] messageId = request[..16];
                if (request[23] == 5)
                    return Response(6, messageId, NeighborId, Neighbor, [0, 0]);
                if (request[81] == 0)
                    return Response(8, messageId, NeighborId, Neighbor, [0, 0, 0, 0, 0, 1, .. NeighborId]);
                if (request[81] != 1 || !request.AsSpan(82, 20).SequenceEqual(NeighborId))
                    throw new InvalidOperationException("Mojito requested an unexpected secondary key.");
                byte[] wrongKey = [.. key];
                wrongKey[0] ^= 1;
                return Response(8, messageId, NeighborId, Neighbor, [0, 0, 0, 0, 2,
                    .. Entity(NeighborId, Neighbor, wrongKey, "ALOC"u8, 1, aloc),
                    .. Entity(NeighborId, Neighbor, key, "ALOC"u8, 1, aloc), 0]);
            }));
        }
    }

    private static byte[] Response(byte opcode, byte[] id, byte[] sender, IPEndPoint source, byte[] data)
    {
        var packet = new byte[61 + data.Length];
        id.CopyTo(packet, 0);
        packet[16] = 0x44;
        BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(19, 4), packet.Length - 23);
        packet[23] = opcode;
        Contact(sender, source).CopyTo(packet, 24);
        data.CopyTo(packet, 61);
        return packet;
    }

    private static byte[] Contact(byte[] id, IPEndPoint endpoint) =>
        [.. "TEST"u8, 0, 0, .. id, 4, .. endpoint.Address.GetAddressBytes(), (byte)(endpoint.Port >> 8), (byte)endpoint.Port];

    private static byte[] Entity(byte[] id, IPEndPoint endpoint, byte[] key, ReadOnlySpan<byte> type, byte version, byte[] data) =>
        [.. Contact(id, endpoint), .. key, .. type, 0, version, (byte)(data.Length >> 8), (byte)data.Length, .. data];

    private sealed class DatagramFixture(Func<byte[], byte[]> respond) : Transport.IProxyDatagrams
    {
        private byte[]? response;
        private bool sentWrongTransaction;

        public Task SendPacket(byte[] packet, CancellationToken token)
        {
            response = respond(packet);
            sentWrongTransaction = false;
            return Task.CompletedTask;
        }

        public Task<byte[]> ReceivePacket(CancellationToken token)
        {
            if (response is null) throw new InvalidOperationException("The fixture received before sending.");
            if (sentWrongTransaction) return Task.FromResult(response);
            sentWrongTransaction = true;
            byte[] wrong = [.. response];
            wrong[0] ^= 1;
            return Task.FromResult(wrong);
        }

        public Task<byte[]> Exchange(byte[] packet, uint? transaction, CancellationToken token) =>
            throw new InvalidOperationException("Mojito should validate its own full transaction ID.");

        public void Dispose() { }
    }
}
