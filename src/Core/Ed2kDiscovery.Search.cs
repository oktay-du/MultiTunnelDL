using System.Net;
using System.Text;

namespace MultiTunnelDL.Core;

internal static partial class Ed2kDiscovery
{
    internal static async Task<(int Tcp, int Udp)> Probe(IPEndPoint[] servers, IPEndPoint[] seeds,
        Func<IPEndPoint, CancellationToken, Task<Stream>> dial,
        Func<IPEndPoint, CancellationToken, Task<Transport.IProxyDatagrams>>? udp, CancellationToken token)
    {
        var request = Frame(0x16, StringExpression("ubuntu"));
        var tcp = servers.Take(4).Select(endpoint => TryQuery(ct => QueryServer(endpoint, dial, request, 0x33, body =>
        {
            _ = ReadSearchHits(body, false);
            return new[] { true };
        }, ct), token)).ToArray();
        var kad = udp is null ? [] : seeds.Take(8).Select(endpoint => TryQuery(async ct =>
        {
            _ = BootstrapContacts(await Exchange(udp, endpoint, [Kad, Bootstrap], BootstrapReply, 0, [], ct), endpoint);
            return new[] { true };
        }, token)).ToArray();
        await Task.WhenAll(tcp.Concat(kad));
        return (tcp.Count(task => task.Result.Length == 1), kad.Count(task => task.Result.Length == 1));
    }

    internal static async Task<SearchResults> Search(string query, IPEndPoint[] servers, IPEndPoint[] seeds,
        Func<IPEndPoint, CancellationToken, Task<Stream>> dial,
        Func<IPEndPoint, CancellationToken, Task<Transport.IProxyDatagrams>>? udp, CancellationToken token)
    {
        string[] words = query.ToLowerInvariant().Split(
            [' ', '\t', '.', ',', '-', '_', '!', '?', '[', ']', '(', ')', '{', '}', ':', ';', '/', '\\', '\'', '"', '@', '+', '=', '|'],
            StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) throw new FormatException(I18n.Diagnostic("Enter a search term with letters or numbers.", "300f5a7835b5"));
        var serverResults = QueryServers();
        var kadResults = seeds.Length == 0 || udp is null ? Task.FromResult(Array.Empty<SearchHit>()) :
            SearchKad(words, seeds, udp, token);
        await Task.WhenAll(serverResults, kadResults);
        var hits = serverResults.Result.Concat(kadResults.Result)
            .GroupBy(hit => (hit.InfoHash, hit.Bytes))
            .Select(group => Engine.CombineSearchSources(group.OrderByDescending(hit => hit.Seeders))).Take(200).ToArray();
        return new(hits, seeds.Length > 0 && udp is null ? ["Kad needs a protected route with UDP support."] : []);

        async Task<SearchHit[]> QueryServers()
        {
            var search = Frame(0x16, StringExpression(query));
            var batches = new List<SearchHit>();
            foreach (var batch in servers.Chunk(4))
            {
                var replies = await Task.WhenAll(batch.Select(server => TryQuery(ct =>
                    QueryServer(server, dial, search, 0x33, body => ReadSearchHits(body, false), ct), token)));
                batches.AddRange(replies.SelectMany(results => results));
                if (batches.Count >= 200) break;
            }
            return [.. batches];
        }
    }

    private static byte[] StringExpression(string text)
    {
        byte[] encoded = Encoding.UTF8.GetBytes(text);
        byte[] expression = new byte[3 + encoded.Length];
        expression[0] = 0x01;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(expression.AsSpan(1), checked((ushort)encoded.Length));
        encoded.CopyTo(expression, 3);
        return expression;
    }

    private static async Task<SearchHit[]> SearchKad(string[] words, IPEndPoint[] seeds,
        Func<IPEndPoint, CancellationToken, Task<Transport.IProxyDatagrams>> udp, CancellationToken token)
    {
        string keyword = words.FirstOrDefault(word => word.Length >= 3) ?? words[0];
        var hash = new Md4();
        hash.Append(Encoding.UTF8.GetBytes(keyword));
        var target = KadHash(hash.Finish());
        var nodes = await FindKadNodes(seeds, udp, target, token);
        byte[] request = [Kad, 0x33, .. target, 0, 0];
        var replies = await Task.WhenAll(nodes.Select(node => TryQuery(async ct =>
        {
            var response = await Exchange(udp, node, request, SourcesReply, 18, target, ct);
            return ReadSearchHits(response, true).Where(hit =>
                words.All(word => hit.Title.Contains(word, StringComparison.OrdinalIgnoreCase))).ToArray();
        }, token)));
        return replies.SelectMany(reply => reply).Take(200).ToArray();
    }

    private static SearchHit[] ReadSearchHits(byte[] payload, bool kad)
    {
        using var reader = new BinaryReader(new MemoryStream(payload, writable: false));
        if (kad) Skip(reader, 34);
        uint count = kad ? reader.ReadUInt16() : reader.ReadUInt32();
        if (count > 2048) throw new InvalidDataException(I18n.Diagnostic("Too many eD2k search results in the package.", "bccbb0814031"));
        List<SearchHit> hits = [];
        for (int i = 0; i < count; i++)
        {
            byte[] hash = reader.ReadBytes(16);
            if (hash.Length != 16) throw new EndOfStreamException();
            if (!kad) Skip(reader, 6);
            uint tagCount = kad ? reader.ReadByte() : reader.ReadUInt32();
            if (tagCount > 256) throw new InvalidDataException(I18n.Diagnostic("Too many tags in the eD2k search result.", "b745a0dc3d87"));
            string? name = null;
            ulong size = 0, sizeHigh = 0, sources = 0;
            for (int tagIndex = 0; tagIndex < tagCount; tagIndex++)
            {
                byte type = reader.ReadByte();
                byte tag = ReadTagName(reader, ref type, kad);
                var value = ReadTagValue(reader, type);
                switch (tag)
                {
                    case 0x01: name = value.Text; break;
                    case 0x02: size = value.Number; break;
                    case 0x15: sources = value.Number; break;
                    case 0x3a: sizeHigh = value.Number; break;
                }
            }
            if (string.IsNullOrWhiteSpace(name) || size is 0 or > uint.MaxValue || sizeHigh != 0 ||
                hash.All(value => value == 0) || hits.Count >= 200) continue;
            var digest = Convert.ToHexStringLower(kad ? KadHash(hash) : hash);
            string filename = Engine.SanitizeFileName(name.Trim());
            if (filename is "." or "..") continue;
            var link = new Ed2kFileHash(filename, (long)size, digest, null, null).Link;
            hits.Add(new(filename, kad ? "Kad" : "eD2k-Server", "ed2k", link, (long)size,
                (int)Math.Min(sources, int.MaxValue), digest));
        }
        return [.. hits];
    }

    internal static DownloadInput[] ReadBinaryCollection(byte[] payload)
    {
        using var reader = new BinaryReader(new MemoryStream(payload, writable: false));
        Skip(reader, 4);
        ReadCollectionTags(reader, out _, out _, out _);
        uint count = reader.ReadUInt32();
        if (count is < 1 or > 500) throw new FormatException(I18n.Diagnostic("An eMule collection needs 1 to 500 file links.", "650b7400dd1f"));
        var links = new DownloadInput[count];
        for (int index = 0; index < links.Length; index++)
        {
            ReadCollectionTags(reader, out var name, out var size, out var hash);
            if (string.IsNullOrWhiteSpace(name) || size > long.MaxValue || hash is null)
                throw new FormatException(I18n.Diagnostic("An entry in the eMule collection does not contain a valid name, hash or file size.", "535986b16877"));
            string digest = Convert.ToHexStringLower(hash);
            var link = new Ed2kFileHash(Engine.SanitizeFileName(name), (long)size, digest, null, null).Link;
            links[index] = new(link, Kind: "ed2k");
        }
        return links;
    }

    private static void ReadCollectionTags(BinaryReader reader, out string? name, out ulong size, out byte[]? hash)
    {
        name = null;
        size = 0;
        hash = null;
        uint count = reader.ReadUInt32();
        if (count > 256) throw new FormatException(I18n.Diagnostic("Too much metadata in the eMule collection.", "6dfa4cd38ffc"));
        for (int index = 0; index < count; index++)
        {
            byte type = reader.ReadByte();
            byte tag = ReadTagName(reader, ref type, kad: false);
            if (tag == 0x28 && type == 1)
            {
                hash = reader.ReadBytes(16);
                if (hash.Length != 16) throw new EndOfStreamException();
                continue;
            }
            var value = ReadTagValue(reader, type);
            if (tag == 0x01) name = value.Text;
            if (tag == 0x02) size = value.Number;
        }
    }

    private static byte ReadTagName(BinaryReader reader, ref byte type, bool kad)
    {
        if (!kad && (type & 0x80) != 0)
        {
            type &= 0x7f;
            return reader.ReadByte();
        }
        int length = reader.ReadUInt16();
        if (length == 1) return reader.ReadByte();
        Skip(reader, length);
        return 0;
    }

    private static string ReadText(BinaryReader reader, int length)
    {
        byte[] bytes = reader.ReadBytes(length);
        if (bytes.Length != length) throw new EndOfStreamException();
        return Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
    }
}
