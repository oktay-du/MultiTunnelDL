using System.Diagnostics;
using System.Net;

namespace MultiTunnelDL.Core;

internal static partial class Torrent
{
    internal const string LocalPieceSource = "Verified local data";

    internal sealed record PieceSample(int Index, int Bytes, bool Primary, string Source, Uri? WebSeed, bool HttpSeed);
    internal sealed record TrackerSample(Uri Address, bool Primary, int? Peers, TimeSpan Duration, string Status)
    {
        internal string? AnnounceEvent { get; init; }
        internal string? AnnounceCode { get; init; }
        internal int? HttpStatus { get; init; }
        internal DateTimeOffset? ServerRetryAt { get; init; }
        internal bool Attempted { get; init; } = true;
        internal DateTimeOffset? NextAnnounce { get; init; }
    }
    internal sealed record WebSeedFailure(Uri Address, bool Primary, bool HttpSeed, int Piece, bool InvalidHash, int RejectedBytes = 0);
    internal sealed record LocalPieceFailure(int Piece, bool InvalidHash, int RejectedBytes);
    internal sealed record PeerPieceFailure(int Piece, bool Primary, int RejectedBytes, string Source);
    internal sealed record Observations(Action<int> PiecesKnown, Action<PieceSample> Piece, Action<TrackerSample> Tracker,
        Action<WebSeedFailure> WebSeedFailed, Action<I2pDhtLookupStatus>? I2pDht = null, Action<I2pPexStatus>? I2pPex = null,
        Action<LocalPieceFailure>? LocalPieceRejected = null, Action<PeerPieceFailure>? PeerPieceRejected = null,
        Action<I2pDownloadTransportReceipt>? I2pTransport = null, Action<I2pPeerAttempt>? I2pPeerAttempt = null,
        Action<TorrentMetainfoReceipt>? Metainfo = null, Action<PieceAttempt>? Attempt = null);

    private static void RecordMetainfo(Action<TorrentMetainfoReceipt>? observe, Meta meta, string sourceKind, string? source,
        byte[]? bytes, Magnet? magnet)
    {
        if (observe is null) return;
        observe(new(sourceKind, source, DateTimeOffset.UtcNow, meta.SelectionHash,
            magnet is null ? null : Convert.ToHexString(magnet.InfoHash), meta.InfoBytes, meta.CheckedPieceLayers,
            meta.PiecesV2 is not null, meta.Hybrid, meta.Private, bytes?.Length,
            bytes is null ? null : Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))));
    }

    internal static string SourceLabel(Uri address) => $"{address.Scheme}://{address.Authority}";

    private static async Task DiscoverTracker(Transport route, Uri tracker, byte[] hash, byte[] id, long length,
        List<IPEndPoint> result, CancellationToken token, Action<TrackerSample>? observe, bool primary)
    {
        long start = Stopwatch.GetTimestamp();
        int before = result.Count;
        try
        {
            await RequestTracker(route, tracker, hash, id, length, 0, result, token, started: true);
        }
        catch (TrackerWaitException error) when (!token.IsCancellationRequested)
        {
            observe?.Invoke(new(tracker, primary, null, Stopwatch.GetElapsedTime(start), error.Message)
            { HttpStatus = error.Wait.Status, ServerRetryAt = error.Wait.Until, Attempted = error.Attempted });
            return;
        }
        catch (Exception error) when (!token.IsCancellationRequested && IsNetwork(error))
        {
            observe?.Invoke(new(tracker, primary, null, Stopwatch.GetElapsedTime(start),
                error is OperationCanceledException ? "Timeout" : "Retrieval error"));
            return;
        }
        observe?.Invoke(new(tracker, primary, result.Skip(before).Distinct().Count(), Stopwatch.GetElapsedTime(start), "Response received"));
    }
}
