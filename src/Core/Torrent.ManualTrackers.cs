using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

public sealed record TorrentAnnounceResult(string Address, string Status, int Peers)
{
    public int? HttpStatus { get; init; }
    public DateTimeOffset? ServerRetryAt { get; init; }
    public bool Attempted { get; init; } = true;
}
public sealed record TorrentTrackerActivity(int NewPeers, int ConnectedNewPeers, long VerifiedBytesFromNewPeers);

internal static partial class Torrent
{
    private sealed record TrackerWait(int Status, DateTimeOffset Until);

    private sealed class TrackerWaitException(TrackerWait wait, bool attempted) : IOException(I18n.Diagnostic("Tracker requires a waiting time.", "0e10f258aeac"))
    {
        internal TrackerWait Wait { get; } = wait;
        internal bool Attempted { get; } = attempted;
    }

    private static readonly ConditionalWeakTable<Transport, Dictionary<Uri, TrackerWait>> TrackerWaits = new();

    internal static DateTimeOffset? TrackerRetryAt(HttpStatusCode status, RetryConditionHeaderValue? retry, DateTimeOffset now)
    {
        if (status is not (HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)) return null;
        if (retry?.Date is { } date && date > now) return date;
        return retry?.Delta is { } delay && delay > TimeSpan.Zero && delay <= DateTimeOffset.MaxValue - now
            ? now + delay : null;
    }

    internal sealed class TrackerSession
    {
        private TrackerContext? current;
        private int newPeers;
        private int connectedNewPeers;
        private long verifiedBytesFromNewPeers;
        internal TrackerContext? Current => Volatile.Read(ref current);
        internal ConcurrentQueue<IPEndPoint> NewPeers { get; } = new();
        internal TorrentTrackerActivity Activity() => new(Volatile.Read(ref newPeers), Volatile.Read(ref connectedNewPeers),
            Interlocked.Read(ref verifiedBytesFromNewPeers));
        internal void AcceptedNewPeer() => Interlocked.Increment(ref newPeers);
        internal void ConnectedNewPeer() => Interlocked.Increment(ref connectedNewPeers);
        internal void VerifiedNewPeerBytes(long bytes) => Interlocked.Add(ref verifiedBytesFromNewPeers, bytes);

        internal void Attach(Transport transport, byte[] hash, long size, Uri[] original, byte[] peerId, CancellationToken token) =>
            Volatile.Write(ref current, new TrackerContext(transport, hash, size, original.Where(PublicTracker).ToArray(), peerId, token));
    }

    internal sealed record TrackerContext(Transport Transport, byte[] Hash, long Size, Uri[] Original,
        byte[] PeerId, CancellationToken Lifetime);

    internal static Uri[] OriginalTrackers(string link, byte[]? local) => local is not null ? Metainfo(local).Trackers.Where(PublicTracker).ToArray() :
        link.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase) ? ParseMagnet(link).Trackers : [];

    internal static async Task<TrackerContext> ReadTrackerContext(Transport transport, string link, byte[]? local, CancellationToken token)
    {
        var peerId = RandomNumberGenerator.GetBytes(20);
        "-MT0100-"u8.CopyTo(peerId);
        if (local is null && link.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
        {
            var magnet = ParseMagnet(link);
            if (magnet.ExactSource is null)
                throw new IOException(I18n.Diagnostic("For this magnetic link, first retrieve the metadata via an active torrent connection.", "9ea9958873a9"));
            var meta = Metainfo(await Fetch(transport.Client, magnet.ExactSource, MaxMetadata, token), magnet.InfoHash.Length == 32);
            RequirePublicTrackers(meta.Trackers);
            if (!(meta.FullHash ?? meta.InfoHash).AsSpan().SequenceEqual(magnet.InfoHash))
                throw new IOException(I18n.Diagnostic("The torrent file does not match the magnet infohash.", "30e0e5cd86e6"));
            return new(transport, meta.InfoHash, meta.Length, meta.Trackers, peerId, token);
        }
        var parsed = Metainfo(local ?? await Fetch(transport.Client, Engine.WebUrl(link), MaxMetadata, token));
        RequirePublicTrackers(parsed.Trackers);
        return new(transport, parsed.InfoHash, parsed.Length, parsed.Trackers, peerId, token);
    }

    internal static async Task<TorrentAnnounceResult> Reannounce(TrackerContext context, Uri tracker, long downloaded,
        bool enableUdp, CancellationToken token, ConcurrentQueue<IPEndPoint>? additionalPeers = null)
    {
        if (tracker.Scheme == "udp" && (!enableUdp || !context.Transport.SupportsTrackerUdp))
            return new(tracker.AbsoluteUri, "UDP Tracker Not Available on This Route", 0) { Attempted = false };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token, context.Lifetime);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var peers = new List<IPEndPoint>();
        try
        {
            downloaded = Math.Clamp(downloaded, 0, context.Size);
            await RequestTracker(context.Transport, tracker, context.Hash, context.PeerId, context.Size - downloaded,
                downloaded, peers, timeout.Token, started: false);
            var unique = peers.Distinct().ToArray();
            if (additionalPeers is not null)
                foreach (var peer in unique.Take(Math.Max(0, 160 - additionalPeers.Count))) additionalPeers.Enqueue(peer);
            return new(tracker.AbsoluteUri, "Tracker has responded.", unique.Length);
        }
        catch (TrackerWaitException error) when (!token.IsCancellationRequested && !context.Lifetime.IsCancellationRequested)
        {
            return new(tracker.AbsoluteUri, error.Message, 0)
            { HttpStatus = error.Wait.Status, ServerRetryAt = error.Wait.Until, Attempted = error.Attempted };
        }
        catch (Exception error) when (!token.IsCancellationRequested && !context.Lifetime.IsCancellationRequested &&
            (IsNetwork(error) || error is ObjectDisposedException))
        {
            return new(tracker.AbsoluteUri, error is OperationCanceledException ? "Timeout" : "Tracker unavailable or request rejected", 0);
        }
    }

    private static async Task RequestTracker(Transport transport, Uri tracker, byte[] hash, byte[] id, long remaining,
        long downloaded, List<IPEndPoint> result, CancellationToken token, bool started, int listenPort = 0,
        long uploaded = 0, bool stopped = false)
    {
        if (Engine.IsOverlayHost(tracker.IdnHost))
            throw new IOException(I18n.Diagnostic("Overlay trackers require the appropriate I2P or Tor transport.", "36458f741ba6"));
        if (tracker.Scheme == "udp")
        {
            await AnnounceUdp(transport, tracker, hash, id, remaining, result, token, started, downloaded, listenPort, uploaded, stopped);
            return;
        }
        token.ThrowIfCancellationRequested();
        var waits = TrackerWaits.GetOrCreateValue(transport);
        lock (waits)
        {
            if (waits.TryGetValue(tracker, out var wait) && wait.Until > DateTimeOffset.UtcNow)
                throw new TrackerWaitException(wait, attempted: false);
            waits.Remove(tracker);
        }
        string separator = tracker.Query.Length > 0 ? "&" : "?";
        var announce = new Uri(tracker.GetLeftPart(UriPartial.Query) + separator +
            FormattableString.Invariant($"info_hash={BinaryQuery(hash)}&peer_id={BinaryQuery(id)}&port={listenPort}&uploaded={uploaded}&downloaded={downloaded}&left={remaining}&compact=1&numwant={(stopped ? 0 : 50)}") +
            (stopped ? "&event=stopped" : started ? "&event=started" : ""));
        using var request = new HttpRequestMessage(HttpMethod.Get, announce);
        if (!started || listenPort != 0) request.Options.Set(Transport.NoRedirect, true);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(18));
        using var response = await transport.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        if (TrackerRetryAt(response.StatusCode, response.Headers.RetryAfter, DateTimeOffset.UtcNow) is { } retryAt)
        {
            var wait = new TrackerWait((int)response.StatusCode, retryAt);
            lock (waits)
            {
                if (waits.TryGetValue(tracker, out var previous) && previous.Until > wait.Until) wait = previous;
                if (waits.Count >= 64 && !waits.ContainsKey(tracker))
                    waits.Remove(waits.MinBy(entry => entry.Value.Until).Key);
                waits[tracker] = wait;
            }
            throw new TrackerWaitException(wait, attempted: true);
        }
        response.EnsureSuccessStatusCode();
        await using var body = await response.Content.ReadAsStreamAsync(timeout.Token);
        var reply = Bencode.Parse(await ReadBounded(body, 512 * 1024, timeout.Token)).Map;
        if (reply.ContainsKey("failure reason")) throw new IOException(I18n.Diagnostic("Tracker has refused to register.", "8dd35bcc357f"));
        if (reply.GetValueOrDefault("peers")?.Value is ReadOnlyMemory<byte> compact) ParsePeers(compact.Span, 4, result);
        else if (reply.GetValueOrDefault("peers")?.Value is List<Bencode> list)
            foreach (var peer in list.Take(100))
                if (IPAddress.TryParse(peer.Map.GetValueOrDefault("ip")?.Text, out var address) &&
                    peer.Map.GetValueOrDefault("port")?.Number is >= 1 and <= 65535 and long port)
                    result.Add(new(address, (int)port));
        if (reply.GetValueOrDefault("peers6") is Bencode ipv6) ParsePeers(ipv6.Bytes.Span, 16, result);
    }
}
