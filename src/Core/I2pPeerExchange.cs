using System.Globalization;
using System.Text;

namespace MultiTunnelDL.Core;

internal sealed class I2pPeerExchange(string localHash, Action<I2pPexStatus>? observe = null, TimeProvider? time = null)
{
    internal const int MaxMessagePeers = 50;
    private const int MaxPerSource = 8;
    private const int MaxSources = 24;
    private const int MaxCandidates = 48;
    private const int MaxObserved = 512;
    private static readonly TimeSpan DisconnectedLifetime = TimeSpan.FromMinutes(5);
    private readonly TimeProvider clock = time ?? TimeProvider.System;
    private readonly object gate = new();
    private readonly Dictionary<string, Connection> connected = new(StringComparer.Ordinal);
    private sealed record Connection(byte[] Hash, int Count, int Negotiated = 0);
    private readonly Dictionary<string, Source> sources = new(StringComparer.Ordinal);
    private readonly HashSet<string> observed = new(StringComparer.Ordinal);
    private int receivedLists, sentLists, sentAdds, sentDrops, peakNegotiated;
    private long revision;

    private sealed class Source
    {
        internal HashSet<string> Offered { get; } = new(StringComparer.Ordinal);
        internal long? DisconnectedAt;
    }

    internal sealed record Delta(string[] Added, string[] Dropped);
    internal sealed record Update(string[] Added, string[] Dropped, byte[] Payload);

    internal void Connected(string peer)
    {
        if (peer == localHash || I2pDhtWire.DecodeHash(peer) is not { } hash || !I2pDhtWire.NotZero(hash)) return;
        I2pPexStatus? sample = null;
        lock (gate)
        {
            ExpireDisconnectedSources();
            connected[peer] = connected.TryGetValue(peer, out var current) ? current with { Count = current.Count + 1 } : new(hash, 1);
            if (sources.TryGetValue(peer, out var book)) book.DisconnectedAt = null;
            if (observe is not null) sample = Snapshot(CurrentCandidates().Count);
        }
        if (sample is not null) observe?.Invoke(sample);
    }

    internal void NegotiationChanged(string peer, bool enabled)
    {
        I2pPexStatus? sample = null;
        lock (gate)
        {
            if (!connected.TryGetValue(peer, out var current)) return;
            int count = Math.Clamp(current.Negotiated + (enabled ? 1 : -1), 0, current.Count);
            if (count == current.Negotiated) return;
            connected[peer] = current with { Negotiated = count };
            peakNegotiated = Math.Max(peakNegotiated, connected.Values.Count(item => item.Negotiated > 0));
            if (observe is not null) sample = Snapshot(CurrentCandidates().Count);
        }
        if (sample is not null) observe?.Invoke(sample);
    }

    internal void Disconnected(string peer, bool negotiated = false)
    {
        I2pPexStatus? sample = null;
        lock (gate)
        {
            if (!connected.TryGetValue(peer, out var current)) return;
            if (current.Count > 1) connected[peer] = current with
            { Count = current.Count - 1, Negotiated = Math.Clamp(current.Negotiated - (negotiated ? 1 : 0), 0, current.Count - 1) };
            else
            {
                connected.Remove(peer);
                if (sources.TryGetValue(peer, out var book)) book.DisconnectedAt = clock.GetTimestamp();
            }
            if (observe is not null) sample = Snapshot(CurrentCandidates().Count);
        }
        if (sample is not null) observe?.Invoke(sample);
    }

    internal void Received(string source, Delta update)
    {
        I2pPexStatus sample;
        lock (gate)
        {
            if (!connected.ContainsKey(source)) return;
            ExpireDisconnectedSources();
            if (!sources.TryGetValue(source, out var book) && sources.Count < MaxSources && update.Added.Length > 0)
                sources.Add(source, book = new());
            book?.Offered.ExceptWith(update.Dropped);
            var candidates = CurrentCandidates();
            if (book is not null)
                foreach (string peer in update.Added)
                {
                    if (book.Offered.Count >= MaxPerSource) break;
                    if (peer == source || peer == localHash || book.Offered.Contains(peer)) continue;
                    if (candidates.Count >= MaxCandidates && !candidates.Contains(peer)) continue;
                    candidates.Add(peer);
                    if (observed.Count < MaxObserved) observed.Add(peer);
                    book.Offered.Add(peer);
                }
            receivedLists++;
            sample = Snapshot(candidates.Count);
        }
        observe?.Invoke(sample);
    }

    internal void Sent(Update update)
    {
        I2pPexStatus sample;
        lock (gate)
        {
            ExpireDisconnectedSources();
            sentLists++;
            sentAdds += update.Added.Length;
            sentDrops += update.Dropped.Length;
            sample = Snapshot(CurrentCandidates().Count);
        }
        observe?.Invoke(sample);
    }

    private I2pPexStatus Snapshot(int count) => new(receivedLists, observed.Count, sentLists, sentAdds, sentDrops)
    { ActiveCandidates = count, Revision = ++revision, ConnectedPeers = connected.Count,
        NegotiatedPeers = connected.Values.Count(item => item.Negotiated > 0), PeakNegotiatedPeers = peakNegotiated };

    private HashSet<string> CurrentCandidates() =>
        sources.Values.SelectMany(source => source.Offered).ToHashSet(StringComparer.Ordinal);

    private bool ExpireDisconnectedSources()
    {
        long now = clock.GetTimestamp();
        var expired = sources.Where(entry => entry.Value.DisconnectedAt is long when &&
            clock.GetElapsedTime(when, now) >= DisconnectedLifetime).Select(entry => entry.Key).ToArray();
        foreach (string peer in expired) sources.Remove(peer);
        return expired.Length != 0;
    }

    internal I2pTorrentTracker.Peer[] Candidates()
    {
        I2pPexStatus? sample = null;
        I2pTorrentTracker.Peer[] peers;
        lock (gate)
        {
            bool expired = ExpireDisconnectedSources();
            var candidates = CurrentCandidates();
            peers = candidates.Select(peer => new I2pTorrentTracker.Peer(peer, peer, "I2P-PEX")).ToArray();
            if (expired && observe is not null) sample = Snapshot(candidates.Count);
        }
        if (sample is not null) observe?.Invoke(sample);
        return peers;
    }

    internal Update? Next(string peer, HashSet<string> advertised)
    {
        lock (gate)
        {
            var added = connected.Keys.Where(other => other != peer && !advertised.Contains(other)).Take(MaxMessagePeers).ToArray();
            var dropped = advertised.Where(other => !connected.ContainsKey(other)).Take(MaxMessagePeers).ToArray();
            if (added.Length == 0 && dropped.Length == 0) return null;
            using var data = new MemoryStream();
            data.WriteByte((byte)'d');
            if (added.Length != 0) Write("5:added", added, other => connected[other].Hash);
            if (dropped.Length != 0) Write("7:dropped", dropped, other => I2pDhtWire.DecodeHash(other)!);
            data.WriteByte((byte)'e');
            return new(added, dropped, data.ToArray());

            void Write(string key, string[] peers, Func<string, byte[]> hash)
            {
                data.Write(Encoding.ASCII.GetBytes(key + (32 * peers.Length).ToString(CultureInfo.InvariantCulture) + ":"));
                foreach (string item in peers) data.Write(hash(item));
            }
        }
    }

    internal static Delta? Read(byte[] payload)
    {
        if (payload.Length is < 1 or > 3800) return null;
        try
        {
            var map = Bencode.Parse(payload, maxNodes: 48).Map;
            var added = ReadList("added");
            var dropped = ReadList("dropped");
            if (added is null || dropped is null || added.Intersect(dropped, StringComparer.Ordinal).Any()) return null;
            if (map.TryGetValue("added.f", out var flags) &&
                (flags.Value is not ReadOnlyMemory<byte> bytes || bytes.Length != (I2pDhtWire.Bytes(map, "added")?.Length ?? 0) / 32))
                return null;
            return added.Length + dropped.Length > 0 ? new(added, dropped) : null;

            string[]? ReadList(string key)
            {
                if (!map.TryGetValue(key, out var value)) return [];
                if (value.Value is not ReadOnlyMemory<byte> bytes || bytes.Length % 32 != 0 || bytes.Length > MaxMessagePeers * 32)
                    return null;
                var result = new HashSet<string>(StringComparer.Ordinal);
                for (int offset = 0; offset < bytes.Length; offset += 32)
                {
                    var hash = bytes.Span.Slice(offset, 32);
                    if (I2pDhtWire.NotZero(hash)) result.Add(I2pSamSession.HashDestination(hash));
                }
                return result.ToArray();
            }
        }
        catch (Exception error) when (error is FormatException or DecoderFallbackException) { return null; }
    }
}
