using System.Buffers.Binary;

namespace MultiTunnelDL.Core;

public sealed record TorrentSwarmCounts(long Seeders, long Leechers, long Completed);

internal static partial class Torrent
{
    internal static async Task<TorrentSwarmCounts> ScrapeTracker(Transport transport, Uri tracker, byte[] hash,
        bool enableUdp, CancellationToken token)
    {
        if (tracker.Scheme == "udp")
        {
            if (!enableUdp || !transport.SupportsTrackerUdp || tracker.Query.Length != 0)
                throw new IOException(I18n.Diagnostic("This route or tracker address does not support the UDP statistics query.", "d6e3302158e8"));
            using var channel = await transport.OpenTrackerDatagrams(tracker.IdnHost, tracker.Port, token);
            var connected = await ConnectUdpTracker(channel, token);
            var request = new byte[36];
            connected.AsSpan(8, 8).CopyTo(request);
            uint transaction = TransactionId();
            BinaryPrimitives.WriteUInt32BigEndian(request.AsSpan(8), 2);
            BinaryPrimitives.WriteUInt32BigEndian(request.AsSpan(12), transaction);
            hash.CopyTo(request, 16);
            var reply = await channel.Exchange(request, transaction, token);
            CheckUdpTrackerReply(reply, 2, transaction, 20);
            return new(BinaryPrimitives.ReadUInt32BigEndian(reply.AsSpan(8)),
                BinaryPrimitives.ReadUInt32BigEndian(reply.AsSpan(16)), BinaryPrimitives.ReadUInt32BigEndian(reply.AsSpan(12)));
        }
        using var http = new HttpRequestMessage(HttpMethod.Get, TrackerScrapeUri(tracker, hash));
        http.Options.Set(Transport.NoRedirect, true);
        using var response = await transport.Client.SendAsync(http, HttpCompletionOption.ResponseHeadersRead, token);
        if (!response.IsSuccessStatusCode)
            throw new IOException($"{I18n.Diagnostic("The tracker has rejected the statistics query (HTTP)", "4b2f479f43eb")} {(int)response.StatusCode}).");
        await using var body = await response.Content.ReadAsStreamAsync(token);
        return ReadTrackerScrape(await ReadBounded(body, 64 * 1024, token), hash);
    }

    internal static Uri TrackerScrapeUri(Uri tracker, byte[] hash)
    {
        var path = tracker.AbsolutePath;
        int name = path.LastIndexOf('/') + 1;
        if (!path.AsSpan(name).StartsWith("announce", StringComparison.Ordinal))
            throw new IOException(I18n.Diagnostic("The tracker does not have a derivable statistic endpoint.", "e469c443c0d3"));
        var endpoint = tracker.GetLeftPart(UriPartial.Authority) + path[..name] + "scrape" + path[(name + 8)..];
        return new(endpoint + (tracker.Query.Length > 0 ? tracker.Query + "&" : "?") + "info_hash=" + BinaryQuery(hash));
    }

    internal static TorrentSwarmCounts ReadTrackerScrape(byte[] data, byte[] hash)
    {
        var root = Bencode.Parse(data, binaryDictionary: "files").Map;
        if (root.GetValueOrDefault("files")?.Map.GetValueOrDefault(Convert.ToHexString(hash))?.Map is not { } values ||
            values.GetValueOrDefault("complete")?.Value is not long seeds || seeds < 0 ||
            values.GetValueOrDefault("incomplete")?.Value is not long leeches || leeches < 0 ||
            values.GetValueOrDefault("downloaded")?.Value is not long complete || complete < 0)
            throw new IOException(I18n.Diagnostic("The tracker does not provide complete statistics for this torrent.", "5bcaf575192f"));
        return new(seeds, leeches, complete);
    }
}
