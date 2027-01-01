using System.Buffers.Binary;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

internal static partial class Ed2kDiscovery
{
    private const int MaxPacket = 65536, MaxSources = 24;
    private const byte Ed2k = 0xe3, PackedEd2k = 0xd4, Kad = 0xe4, PackedKad = 0xe5;
    private const byte Login = 0x01, ClientId = 0x40, GetSources = 0x19, FoundSources = 0x42;
    private const byte Bootstrap = 0x01, BootstrapReply = 0x09, FindNodes = 0x21, NodesReply = 0x29,
        FindSources = 0x34, SourcesReply = 0x3b;

    internal static IPEndPoint[] Endpoints(string? value, string label)
    {
        var entries = (value ?? "").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (entries.Length > Ed2kContactMerge.Capacity) throw new FormatException($"{label}{I18n.Diagnostic(": Enter up to 16 addresses.", "762d3411c339")}");
        return entries.Select(entry =>
        {
            if (!IPEndPoint.TryParse(entry, out var endpoint) || !PublicEndpoint(endpoint) || entry != endpoint.ToString())
                throw new FormatException($"{label}{I18n.Diagnostic(": Enter a public IPv4 address with port per line.", "f87cb0d162c5")}");
            return endpoint;
        }).Distinct().ToArray();
    }

    internal static IPEndPoint[] ReadNodesFile(byte[] data, Action<string?>? review = null)
    {
        if (data.Length < 12 || BinaryPrimitives.ReadUInt32LittleEndian(data) != 0)
            throw new FormatException(I18n.Diagnostic("The nodes.dat file needs a supported Kad2 version.", "3992796b8fd2"));
        uint version = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4));
        int offset = 12, recordSize = 25;
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(8));
        if (version == 3 && count is 0 or 1 && data.Length >= 16)
        {
            recordSize = count == 1 ? 25 : 34;
            count = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(12));
            offset = 16;
        }
        else if (version == 2) recordSize = 34;
        else if (version != 1) throw new FormatException(I18n.Diagnostic("Unknown nodes.dat format.", "448f4affab49"));
        if (count * (long)recordSize != data.Length - offset)
            throw new FormatException(I18n.Diagnostic("The nodes.dat file contains an incomplete contact list.", "d1306f948dc8"));

        HashSet<IPEndPoint> nodes = [];
        for (; offset < data.Length && (review != null || nodes.Count < 16); offset += recordSize)
        {
            var node = ReadContactEndpoint(data, offset);
            var eligible = data[offset + 24] >= 2 && node.Port != 53 && PublicEndpoint(node);
            review?.Invoke(eligible ? node.ToString() : null);
            if (eligible && nodes.Count < 16) nodes.Add(node);
        }
        if (review == null && nodes.Count == 0) throw new FormatException(I18n.Diagnostic("The file does not contain any Kad2 public boot nodes.", "cf3311e2bc27"));
        return [.. nodes];
    }

    internal static IPEndPoint[] ReadServerFile(byte[] data, Action<string?>? review = null)
    {
        using var stream = new MemoryStream(data, writable: false);
        using var reader = new BinaryReader(stream);
        if (reader.ReadByte() is not (0xe0 or 0x0e))
            throw new FormatException(I18n.Diagnostic("Unknown server.met format.", "c3129520e4b9"));
        uint count = reader.ReadUInt32();
        if (count > 4096 || count * 10L > stream.Length - stream.Position)
            throw new FormatException(I18n.Diagnostic("The eD2k server list is incomplete or too large.", "3644c448f17b"));

        HashSet<IPEndPoint> servers = [];
        for (int index = 0; index < count; index++)
        {
            if (stream.Length - stream.Position < 10) throw new EndOfStreamException(I18n.Diagnostic("The eD2k server list ends in a data set.", "316c744ca394"));
            var server = new IPEndPoint(new IPAddress(reader.ReadBytes(4)), reader.ReadUInt16());
            uint tags = reader.ReadUInt32();
            if (tags > 256) throw new FormatException(I18n.Diagnostic("A server contains too many metadata fields.", "37f3f719603b"));
            for (int tag = 0; tag < tags; tag++)
            {
                byte type = reader.ReadByte();
                _ = ReadTagName(reader, ref type, kad: false);
                _ = ReadTagValue(reader, type);
            }
            var eligible = PublicEndpoint(server);
            review?.Invoke(eligible ? server.ToString() : null);
            if (servers.Count < 16 && eligible) servers.Add(server);
        }
        if (stream.Position != stream.Length || (review == null && servers.Count == 0))
            throw new FormatException(I18n.Diagnostic("The list does not contain a valid selection of public eD2k servers.", "5e211e279ea2"));
        return [.. servers];
    }

    internal static async Task<IPEndPoint[]> Find(Ed2kFileLink file, IPEndPoint[] servers, IPEndPoint[] seeds,
        Func<IPEndPoint, CancellationToken, Task<Stream>> dial,
        Func<IPEndPoint, CancellationToken, Task<Transport.IProxyDatagrams>>? udp, CancellationToken token) =>
        (await FindWithOrigin(file, servers, seeds, dial, udp, token)).Select(source => source.Endpoint).ToArray();

    internal sealed record FoundPeer(IPEndPoint Endpoint, bool Server, bool Kad);

    internal static async Task<FoundPeer[]> FindWithOrigin(Ed2kFileLink file, IPEndPoint[] servers, IPEndPoint[] seeds,
        Func<IPEndPoint, CancellationToken, Task<Stream>> dial,
        Func<IPEndPoint, CancellationToken, Task<Transport.IProxyDatagrams>>? udp, CancellationToken token)
    {
        if (servers.Length == 0 && seeds.Length == 0)
            throw new IOException(I18n.Diagnostic("For source search, enter eD2k Server or Kad Start Node under Settings ›.", "e202bc37f394"));
        if (servers.Length == 0 && udp is null)
            throw new IOException(I18n.Diagnostic("For the Kad source search, the selected route needs protected UDP.", "7035f2add333"));
        var hash = Convert.FromHexString(file.Digest);
        var serverSearch = FindOnServers();
        var kadSearch = udp is null || seeds.Length == 0 ? Task.FromResult(Array.Empty<IPEndPoint>()) :
            FindOnKad(seeds, udp, hash, file.Size, token);
        await Task.WhenAll(serverSearch, kadSearch);
        var fromServers = await serverSearch;
        var fromKad = await kadSearch;
        return fromServers.Interleave(fromKad).Distinct().Take(MaxSources)
            .Select(peer => new FoundPeer(peer, fromServers.Contains(peer), fromKad.Contains(peer))).ToArray();

        async Task<IPEndPoint[]> FindOnServers()
        {
            HashSet<IPEndPoint> peers = [];
            foreach (var batch in servers.Chunk(4))
            {
                var results = await Task.WhenAll(batch.Select(server => TryQuery(
                    ct => QueryServerSources(server, dial, hash, checked((uint)file.Size), ct), token)));
                foreach (var result in results) peers.UnionWith(result);
                if (peers.Count >= MaxSources) break;
            }
            return peers.Take(MaxSources).ToArray();
        }
    }

    private static IEnumerable<IPEndPoint> Interleave(this IPEndPoint[] left, IPEndPoint[] right)
    {
        for (int index = 0; index < Math.Max(left.Length, right.Length); index++)
        {
            if (index < left.Length) yield return left[index];
            if (index < right.Length) yield return right[index];
        }
    }

    private static async Task<T[]> TryQuery<T>(Func<CancellationToken, Task<T[]>> query, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(4));
        try { return await query(timeout.Token); }
        catch (Exception error) when (!token.IsCancellationRequested &&
            error is IOException or InvalidDataException or SocketException or OperationCanceledException)
        { return []; }
    }

    private static bool PublicEndpoint(IPEndPoint endpoint) => endpoint.AddressFamily == AddressFamily.InterNetwork &&
        endpoint.Port != 0 && Engine.IsPublicTrackerAddress(endpoint.Address);

    private static Task<IPEndPoint[]> QueryServerSources(IPEndPoint server,
        Func<IPEndPoint, CancellationToken, Task<Stream>> dial, byte[] hash, uint size, CancellationToken token)
    {
        var request = new byte[20];
        hash.CopyTo(request, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(request.AsSpan(16), size);
        return QueryServer(server, dial, Frame(GetSources, request), FoundSources,
            body => body.Length >= 17 && body.AsSpan(0, 16).SequenceEqual(hash) ? ServerPeers(body) : null, token);
    }

    private static async Task<T[]> QueryServer<T>(IPEndPoint server,
        Func<IPEndPoint, CancellationToken, Task<Stream>> dial, byte[] request, byte reply,
        Func<byte[], T[]?> parse, CancellationToken token)
    {
        await using var socket = await dial(server, token);
        await socket.WriteAsync(Frame(Login, BuildLogin()), token);
        bool loggedIn = false;
        for (int packet = 0; packet < 24; packet++)
        {
            var (opcode, body) = await ReadServerPacket(socket, token);
            if (!loggedIn && opcode == ClientId && body.Length >= 4 &&
                BinaryPrimitives.ReadUInt32LittleEndian(body) != 0)
            {
                await socket.WriteAsync(request, token);
                loggedIn = true;
            }
            else if (loggedIn && opcode == reply && parse(body) is { } results) return results;
        }
        return [];
    }

    private static async Task<(byte Opcode, byte[] Body)> ReadServerPacket(Stream socket, CancellationToken token)
    {
        var header = new byte[6];
        await socket.ReadExactlyAsync(header, token);
        uint sizeWithOpcode = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(1));
        if (header[0] is not (Ed2k or PackedEd2k) || sizeWithOpcode is < 1 or > MaxPacket)
            throw new InvalidDataException(I18n.Diagnostic("Invalid eD2k server frame.", "de4b389ed09e"));
        var body = new byte[sizeWithOpcode - 1];
        await socket.ReadExactlyAsync(body, token);
        if (header[0] == PackedEd2k) body = await Inflate(body, 0, token);
        return (header[5], body);
    }

    private static byte[] BuildLogin() => BuildLogin(RandomNumberGenerator.GetBytes(16), publication: false);

    private static byte[] BuildLogin(byte[] user, bool publication)
    {
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes);
        writer.Write(user);
        writer.Write(0u);
        writer.Write((ushort)0); // Outbound-only, with no listening socket.
        writer.Write(3u);
        writer.Write((byte)2);
        writer.Write((ushort)1);
        writer.Write((byte)0x01);
        writer.Write((ushort)"MultiTunnelDL".Length);
        writer.Write("MultiTunnelDL"u8);
        WriteNumber(0x11, 0x3c);
        WriteNumber(0x20, publication ? 0x10u : 0u); // Server Unicode capability.
        return bytes.ToArray();

        void WriteNumber(byte name, uint value)
        {
            writer.Write((byte)3);
            writer.Write((ushort)1);
            writer.Write(name);
            writer.Write(value);
        }
    }

    private static byte[] Frame(byte opcode, byte[] payload)
    {
        var frame = new byte[6 + payload.Length];
        frame[0] = Ed2k;
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(1), 1 + payload.Length);
        frame[5] = opcode;
        payload.CopyTo(frame, 6);
        return frame;
    }

    private static IPEndPoint[] ServerPeers(byte[] body)
    {
        if (body.Length != 17 + body[16] * 6) throw new InvalidDataException(I18n.Diagnostic("Invalid eD2k source list.", "68329d6c2267"));
        HashSet<IPEndPoint> peers = [];
        for (int offset = 17; offset < body.Length; offset += 6)
        {
            if (body[offset + 3] == 0) continue; // Low ID cannot be dialed as an IPv4 peer.
            var endpoint = new IPEndPoint(new IPAddress(body.AsSpan(offset, 4)),
                BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(offset + 4)));
            if (PublicEndpoint(endpoint)) peers.Add(endpoint);
            if (peers.Count == MaxSources) break;
        }
        return [.. peers];
    }

    private sealed record Contact(byte[] Id, IPEndPoint Endpoint, byte Version);

    private static async Task<IPEndPoint[]> FindOnKad(IPEndPoint[] seeds,
        Func<IPEndPoint, CancellationToken, Task<Transport.IProxyDatagrams>> udp, byte[] hash, long size, CancellationToken token)
    {
        var target = KadHash(hash);
        var nodes = await FindKadNodes(seeds, udp, target, token);
        var request = KadSourceQuery(target, size);
        var results = await Task.WhenAll(nodes.Select(node => TryQuery(async ct =>
        {
            var response = await Exchange(udp, node, request, SourcesReply, 18, target, ct);
            return KadPeers(response);
        }, token)));
        return results.SelectMany(result => result).Distinct().Take(MaxSources).ToArray();
    }

    private static byte[] KadHash(byte[] hash)
    {
        var target = hash.ToArray();
        for (int offset = 0; offset < target.Length; offset += 4) target.AsSpan(offset, 4).Reverse();
        return target;
    }

    private static async Task<IPEndPoint[]> FindKadNodes(IPEndPoint[] seeds,
        Func<IPEndPoint, CancellationToken, Task<Transport.IProxyDatagrams>> udp, byte[] target, CancellationToken token) =>
        (await FindKadContacts(seeds, udp, target, 0x02, token)).Select(contact => contact.Endpoint)
            .Concat(seeds).Distinct().Take(8).ToArray();

    private static byte[] KadSourceQuery(byte[] target, long size)
    {
        var request = new byte[28];
        request[0] = Kad;
        request[1] = FindSources;
        target.CopyTo(request, 2);
        BinaryPrimitives.WriteInt64LittleEndian(request.AsSpan(20), size);
        return request;
    }

    private static async Task<Contact[]> FindKadContacts(IPEndPoint[] seeds,
        Func<IPEndPoint, CancellationToken, Task<Transport.IProxyDatagrams>> udp, byte[] target, byte lookup,
        CancellationToken token)
    {
        var initial = await Task.WhenAll(seeds.Select(seed => TryQuery(
            async ct => BootstrapContacts(await Exchange(udp, seed, [Kad, Bootstrap], BootstrapReply, 0, [], ct), seed), token)));
        var contacts = initial.SelectMany(result => result).DistinctBy(contact => contact.Endpoint)
            .ToDictionary(contact => contact.Endpoint);
        HashSet<IPEndPoint> used = [];
        for (int round = 0; round < 3; round++)
        {
            var nearest = Closest().Where(contact => !used.Contains(contact.Endpoint)).Take(4).ToArray();
            if (nearest.Length == 0) break;
            used.UnionWith(nearest.Select(contact => contact.Endpoint));
            var closer = await Task.WhenAll(nearest.Select(contact => TryQuery(async ct =>
            {
                var packet = await Exchange(udp, contact.Endpoint, [Kad, FindNodes, lookup, .. target, .. contact.Id],
                    NodesReply, 2, target, ct);
                return ReadContacts(packet, 19, packet[18]);
            }, token)));
            foreach (var contact in closer.SelectMany(result => result)) contacts.TryAdd(contact.Endpoint, contact);
        }
        return Closest().Take(8).ToArray();

        IEnumerable<Contact> Closest() => contacts.Values.OrderBy(contact => Distance(contact.Id, target));
    }

    private static UInt128 Distance(byte[] id, byte[] target)
    {
        UInt128 result = 0;
        for (int offset = 0; offset < id.Length; offset += 4)
            result = (result << 32) | (BinaryPrimitives.ReadUInt32LittleEndian(id.AsSpan(offset)) ^
                BinaryPrimitives.ReadUInt32LittleEndian(target.AsSpan(offset)));
        return result;
    }

    private static Contact[] BootstrapContacts(byte[] response, IPEndPoint seed)
    {
        if (response.Length < 23) throw new InvalidDataException(I18n.Diagnostic("Incomplete Kad start response.", "a5c4acf0b8ca"));
        var contacts = ReadContacts(response, 23, BinaryPrimitives.ReadUInt16LittleEndian(response.AsSpan(21)));
        return response[20] >= 2 ? [new(response[2..18], seed, response[20]), .. contacts] : contacts;
    }

    private static Contact[] ReadContacts(byte[] packet, int offset, int count)
    {
        if (packet.Length != offset + count * 25) throw new InvalidDataException(I18n.Diagnostic("Invalid Kad contact list.", "748b2c294c8c"));
        List<Contact> contacts = [];
        for (; offset < packet.Length; offset += 25)
        {
            var endpoint = ReadContactEndpoint(packet, offset);
            if (packet[offset + 24] >= 2 && endpoint.Port != 53 && PublicEndpoint(endpoint))
                contacts.Add(new(packet[offset..(offset + 16)], endpoint, packet[offset + 24]));
        }
        return [.. contacts];
    }

    private static IPEndPoint ReadContactEndpoint(byte[] packet, int offset) =>
        new(ReadKadIp(BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(offset + 16))),
            BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(offset + 20)));

    private static IPAddress ReadKadIp(uint address)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, address);
        return new IPAddress(bytes);
    }

    private static async Task<byte[]> Exchange(Func<IPEndPoint, CancellationToken, Task<Transport.IProxyDatagrams>> udp,
        IPEndPoint node, byte[] request, byte opcode, int targetOffset, byte[] target, CancellationToken token)
    {
        using var channel = await udp(node, token);
        await channel.SendPacket(request, token);
        for (int packet = 0; packet < 8; packet++)
        {
            var response = await channel.ReceivePacket(token);
            if (response.Length is < 2 or > MaxPacket || response[1] != opcode) continue;
            if (response[0] == PackedKad)
            {
                var body = await Inflate(response, 2, token);
                response = [Kad, opcode, .. body];
            }
            if (response[0] == Kad && response.Length > targetOffset + target.Length &&
                response.AsSpan(targetOffset, target.Length).SequenceEqual(target)) return response;
        }
        throw new InvalidDataException(I18n.Diagnostic("No suitable Kad response received.", "4f2cb0c41368"));
    }

    private static IPEndPoint[] KadPeers(byte[] response)
    {
        using var reader = new BinaryReader(new MemoryStream(response, writable: false));
        Skip(reader, 34);
        int count = reader.ReadUInt16();
        HashSet<IPEndPoint> peers = [];
        for (int entry = 0; entry < count; entry++)
        {
            Skip(reader, 16);
            int tags = reader.ReadByte();
            ulong type = 0, address = 0, port = 0, crypt = 0;
            for (int i = 0; i < tags; i++)
            {
                byte format = reader.ReadByte();
                byte name = ReadTagName(reader, ref format, kad: true);
                ulong number = ReadTagValue(reader, format).Number;
                switch (name)
                {
                    case 0xff: type = number; break;
                    case 0xfe: address = number; break;
                    case 0xfd: port = number; break;
                    case 0xf3: crypt = number; break;
                }
            }
            if (type is not (1 or 4) || address > uint.MaxValue || port is 0 or > ushort.MaxValue || (crypt & 4) != 0)
                continue;
            var endpoint = new IPEndPoint(ReadKadIp((uint)address), (int)port);
            if (PublicEndpoint(endpoint)) peers.Add(endpoint);
        }
        return peers.Take(MaxSources).ToArray();
    }

    private static (ulong Number, string? Text) ReadTagValue(BinaryReader reader, byte type)
    {
        switch (type)
        {
            case 0x03: return (reader.ReadUInt32(), null);
            case 0x08: return (reader.ReadUInt16(), null);
            case 0x09: return (reader.ReadByte(), null);
            case 0x0b: return (reader.ReadUInt64(), null);
            case 0x01: Skip(reader, 16); break;
            case 0x02: return (0, ReadText(reader, reader.ReadUInt16()));
            case 0x04: Skip(reader, 4); break;
            case 0x05: Skip(reader, 1); break;
            case 0x07:
                uint length = reader.ReadUInt32();
                if (length > MaxPacket) throw new InvalidDataException(I18n.Diagnostic("Invalid binary tag.", "fd9a6a4a9b08"));
                Skip(reader, (int)length);
                break;
            case 0x0a: Skip(reader, reader.ReadByte()); break;
            case >= 0x11 and <= 0x20: return (0, ReadText(reader, type - 0x10));
            default: throw new InvalidDataException(I18n.Diagnostic("Unknown Kad-Day.", "b4551ebebfab"));
        }
        return default;
    }

    private static void Skip(BinaryReader reader, int length)
    {
        if (length > reader.BaseStream.Length - reader.BaseStream.Position) throw new EndOfStreamException();
        reader.BaseStream.Position += length;
    }

    private static async Task<byte[]> Inflate(byte[] data, int start, CancellationToken token)
    {
        using var stream = new MemoryStream(data, start, data.Length - start);
        using var unpacked = new ZLibStream(stream, CompressionMode.Decompress);
        return await Torrent.ReadBounded(unpacked, MaxPacket - 2, token);
    }
}
