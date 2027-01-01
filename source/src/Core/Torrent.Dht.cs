using System.Net;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

internal static partial class Torrent
{
    internal sealed record DhtNode(string Host, int Port, byte[]? Id = null);
    private sealed record DhtReply(DhtNode Contact, List<DhtNode> Nodes, List<IPEndPoint> Peers);

    internal static async Task ProbeDht(Transport transport, Action<DhtNode> observe, DhtNode[] contacts, CancellationToken token)
    {
        await SearchDht(transport, RandomNumberGenerator.GetBytes(20), null, token, observe, contacts, probe: true);
    }

    internal static async Task<bool> PingDht(Transport.ITrackerDatagrams channel, CancellationToken token)
    {
        var transaction = RandomNumberGenerator.GetBytes(4);
        byte[] query = [.. "d1:ad2:id20:"u8, .. RandomNumberGenerator.GetBytes(20),
            .. "e1:q4:ping2:roi1e1:t4:"u8, .. transaction, .. "1:y1:qe"u8];
        var reply = Bencode.Parse(await channel.Exchange(query, null, token)).Map;
        return reply.TryGetValue("t", out var receipt) && receipt.Bytes.Span.SequenceEqual(transaction) &&
            reply.GetValueOrDefault("y")?.Text == "r" && reply.GetValueOrDefault("r")?.Map.GetValueOrDefault("id")?.Bytes.Length == 20;
    }

    private static DhtNode[] ReadDhtBootstrap(Bencode? value)
    {
        if (value?.Value is not List<Bencode> nodes) return [];
        List<DhtNode> result = [];
        foreach (var node in nodes.Take(8))
        {
            if (node.Value is not List<Bencode> { Count: 2 } fields ||
                fields[0].Value is not ReadOnlyMemory<byte> || fields[1].Value is not long port || port is < 1 or > 65535)
                continue;
            try
            {
                var host = fields[0].Text;
                if (Uri.CheckHostName(host) != UriHostNameType.Unknown && !Engine.IsOnion(host) && !host.Contains('%'))
                    result.Add(new(host.Trim('[', ']'), (int)port));
            }
            catch (System.Text.DecoderFallbackException) { }
        }
        return result.ToArray();
    }

    private static async Task<List<IPEndPoint>> SearchDht(Transport transport, byte[] target, DhtNode[]? bootstrap,
        CancellationToken token, Action<DhtNode>? observe, DhtNode[]? contacts, bool probe = false)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(28));
        DhtNode[] defaults = [new("router.bittorrent.com", 6881), new("router.utorrent.com", 6881),
            new("dht.transmissionbt.com", 6881)];
        List<DhtNode> pending = [.. bootstrap ?? [], .. contacts ?? []];
        HashSet<(string, int)> queried = [];
        HashSet<IPEndPoint> peers = [];
        var localId = RandomNumberGenerator.GetBytes(20);
        int limit = probe ? 36 : 40;
        bool addedDefaults = false;
        while (queried.Count < limit && peers.Count < 64 && !timeout.IsCancellationRequested)
        {
            var batch = pending.Where(node => !queried.Contains((node.Host, node.Port)))
                .DistinctBy(node => (node.Host, node.Port))
                .OrderBy(node => node.Id is null ? "" : Distance(node.Id, target), StringComparer.Ordinal)
                .Take(Math.Min(6, limit - queried.Count)).ToArray();
            if (batch.Length == 0)
            {
                if (addedDefaults) break;
                pending.AddRange(defaults);
                addedDefaults = true;
                continue;
            }
            foreach (var node in batch) queried.Add((node.Host, node.Port));
            var responses = await Task.WhenAll(batch.Select(node => QueryDht(transport, node, localId, target, probe, timeout.Token)));
            foreach (var response in responses.OfType<DhtReply>())
            {
                observe?.Invoke(response.Contact);
                pending.AddRange(response.Nodes);
                peers.UnionWith(response.Peers);
            }
        }
        token.ThrowIfCancellationRequested();
        return peers.Take(80).ToList();
    }

    private static string Distance(byte[] id, byte[] hash)
    {
        Span<byte> distance = stackalloc byte[20];
        for (int i = 0; i < distance.Length; ++i) distance[i] = (byte)(id[i] ^ hash[i]);
        return Convert.ToHexString(distance);
    }

    private static async Task<DhtReply?> QueryDht(Transport transport, DhtNode node, byte[] id, byte[] target,
        bool probe, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(6));
        try
        {
            using var channel = await transport.OpenTrackerDatagrams(node.Host, node.Port, deadline.Token);
            var transaction = RandomNumberGenerator.GetBytes(4);
            byte[] query = probe
                ? [.. "d1:ad2:id20:"u8, .. id, .. "6:target20:"u8, .. target,
                    .. "4:wantl2:n42:n6ee1:q9:find_node2:roi1e1:t4:"u8, .. transaction, .. "1:y1:qe"u8]
                : [.. "d1:ad2:id20:"u8, .. id, .. "9:info_hash20:"u8, .. target,
                    .. "4:wantl2:n42:n6ee1:q9:get_peers2:roi1e1:t4:"u8, .. transaction, .. "1:y1:qe"u8];
            var packet = await channel.Exchange(query, null, deadline.Token);
            var reply = Bencode.Parse(packet).Map;
            if (!reply.TryGetValue("t", out var receipt) || !receipt.Bytes.Span.SequenceEqual(transaction) ||
                reply.GetValueOrDefault("y")?.Text != "r" || !reply.TryGetValue("r", out var payload))
                return null;
            var data = payload.Map;
            if (data.GetValueOrDefault("id")?.Value is not ReadOnlyMemory<byte> responder || responder.Length != 20 ||
                (node.Id is not null && !responder.Span.SequenceEqual(node.Id))) return null;
            List<IPEndPoint> peers = [];
            foreach (var value in (data.GetValueOrDefault("values")?.Value as List<Bencode> ?? []).Take(40))
            {
                var addressSize = value.Bytes.Length - 2;
                if (addressSize is 4 or 16) ParsePeers(value.Bytes.Span, addressSize, peers);
            }
            List<DhtNode> nodes = [];
            ReadDhtNodes(data.GetValueOrDefault("nodes"), 4, nodes);
            ReadDhtNodes(data.GetValueOrDefault("nodes6"), 16, nodes);
            return new(new(node.Host, node.Port, responder.ToArray()), nodes, peers);
        }
        catch (Exception error) when (IsNetwork(error) || error is System.Text.DecoderFallbackException)
        {
            return null;
        }
    }

    private static void ReadDhtNodes(Bencode? field, int size, List<DhtNode> nodes)
    {
        if (field?.Value is not ReadOnlyMemory<byte> compact) return;
        int stride = 20 + size + 2;
        if (compact.Length % stride != 0) return;
        for (int offset = 0; offset < Math.Min(compact.Length, 8 * stride); offset += stride)
        {
            var entry = compact.Span.Slice(offset, stride);
            var ip = new IPAddress(entry.Slice(20, size));
            if (!Engine.IsPublicTrackerAddress(ip)) continue;
            int port = System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(entry[(20 + size)..]);
            if (port != 0) nodes.Add(new(ip.ToString(), port, entry[..20].ToArray()));
        }
    }
}
