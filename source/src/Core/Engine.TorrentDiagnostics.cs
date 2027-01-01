using System.Net;

namespace MultiTunnelDL.Core;

public sealed record TorrentMetainfoReceipt(string SourceKind, string? Source, DateTimeOffset AcceptedAt, string InfoHash,
    string? ExpectedMagnetHash, int InfoBytes, int CheckedPieceLayers, bool V2, bool Hybrid, bool Private,
    int? MetainfoBytes, string? MetainfoSha256);
public sealed record TorrentPieceStatus(int Index, int Bytes, string Kind, string Source, string Route);
public sealed record TorrentRejectedPiece(int Index, string Kind, string Source, string Route, string Reason, int RejectedBytes);
public sealed record TorrentTrackerStatus(string Address, string Route, int Attempts, int? Peers, TimeSpan Duration, string Status)
{
    public int? HttpStatus { get; init; }
    public DateTimeOffset? ServerRetryAt { get; init; }
    public bool Attempted { get; init; } = true;
}
public sealed record TorrentWebSeedStatus(string Address, string Route, bool HttpSeed, int Pieces, long Bytes,
    int HashFailures, int ReadFailures);
public sealed record I2pDhtLookupStatus(int Queried, int Answered, int Peers, string Detail)
{
    public string? Code { get; init; }
    public int Rounds { get; init; }
    public int QueryPackets { get; init; }
    public int RemainingContacts { get; init; }
}
public sealed record I2pPexStatus(int ReceivedLists, int DiscoveredPeers, int SentLists, int SentAdds, int SentDrops)
{
    public int ActiveCandidates { get; init; }
    public int ConnectedPeers { get; init; }
    public int NegotiatedPeers { get; init; }
    public int PeakNegotiatedPeers { get; init; }
    public long Revision { get; init; }
}
public sealed record I2pDownloadTrackerEvent(string Tracker, string Event, string Code, DateTimeOffset At, int? ReportedPeers = null)
{
    public DateTimeOffset? NextAnnounce { get; init; }
    public int? HttpStatus { get; init; }
    public DateTimeOffset? ServerRetryAt { get; init; }
    public TimeSpan? Duration { get; init; }
}
public sealed record I2pPeerAttempt(string Destination, string Discovery, string Purpose, string Phase, string Outcome,
    DateTimeOffset StartedAt, DateTimeOffset FinishedAt, TimeSpan Duration);
public sealed record I2pPeerAttemptTotals(int Started, int Handshakes, int Failed, int TimedOut, int Cancelled);
public sealed record I2pDownloadPeer(string Destination, string Discovery, int VerifiedPieces, long VerifiedBytes);
public sealed record I2pDownloadTransportReceipt(string Version, int SamPort, int? SamUdpPort, string DhtState,
    DateTimeOffset ObservedAt);
public sealed record I2pDownloadReceipt(string TaskId, I2pDownloadRun Run);
public sealed record I2pDownloadRun(string Route, DateTimeOffset StartedAt, DateTimeOffset FinishedAt, string Outcome,
    int? TotalPieces, int VerifiedPieces, long PeerBytes, long ReusedBytes, I2pDownloadPeer[] Sources,
    I2pDownloadTrackerEvent[] Trackers, I2pDhtLookupStatus? Dht, I2pPexStatus? Pex)
{
    public int AdditionalSources { get; init; }
    public string? RunId { get; init; }
    public I2pDownloadTransportReceipt? Transport { get; init; }
    public I2pPeerAttempt[] PeerAttempts { get; init; } = [];
    public I2pPeerAttemptTotals? PeerAttemptTotals { get; init; }
    public TorrentMetainfoReceipt? Metainfo { get; init; }
}
public sealed record TorrentVerifiedSource(string Kind, string? RouteId, string Route, int Pieces, long Bytes)
{
    public int HashFailures { get; init; }
    public int ReadFailures { get; init; }
    public long HashRejectedBytes { get; init; }
    public int ExtraRequests { get; init; }
    public long ExtraRequestBytes { get; init; }
    public int SupersededRequests { get; init; }
    public long SupersededBytes { get; init; }
    public long IncompleteBytes { get; init; }
    public long DiscardedBytes => HashRejectedBytes + SupersededBytes + IncompleteBytes;
}
public sealed record TorrentVerificationReceipt(string TaskId, TorrentVerificationRun Run);
public sealed record TorrentVerificationRun(DateTimeOffset StartedAt, DateTimeOffset? FinishedAt, string Outcome, int? TotalPieces,
    int VerifiedPieces, TorrentVerifiedSource[] Sources)
{
    public string? RunId { get; init; }
    public TorrentPieceStatus[] RecentPieces { get; init; } = [];
    public TorrentRejectedPiece[] RecentRejections { get; init; } = [];
    public TorrentPeerStatus[] Peers { get; init; } = [];
    public TorrentTrackerStatus[] Trackers { get; init; } = [];
    public TorrentWebSeedStatus[] WebSeeds { get; init; } = [];
    public int PeerCount { get; init; }
    public int TrackerCount { get; init; }
    public int WebSeedCount { get; init; }
    public TorrentMetainfoReceipt? Metainfo { get; init; }
}
public sealed record TorrentDiagnostics(int? TotalPieces, int VerifiedPieces, TorrentPieceStatus[] Pieces,
    TorrentPeerStatus[] Peers, TorrentTrackerStatus[] Trackers, TorrentWebSeedStatus[] WebSeeds, bool Running,
    I2pDhtLookupStatus? I2pDht = null, I2pPexStatus? I2pPex = null)
{
    public I2pDownloadTrackerEvent[] I2pTrackerEvents { get; init; } = [];
    public string? I2pRunId { get; init; }
    public I2pDownloadTransportReceipt? I2pTransport { get; init; }
    public I2pPeerAttempt[] I2pPeerAttempts { get; init; } = [];
    public I2pPeerAttemptTotals? I2pPeerAttemptTotals { get; init; }
    public I2pDownloadRun[] I2pRuns { get; init; } = [];
    public TorrentVerificationRun[] VerificationRuns { get; init; } = [];
    public TorrentMetainfoReceipt? Metainfo { get; init; }
}

public sealed partial class Engine
{
    private const int RetainedTorrentPieces = 1024;
    private const int RetainedTorrentJobs = 32;
    private const int RetainedTorrentVerificationRuns = 6;
    private const int RetainedTorrentRunPieces = 64;
    private const int RetainedTorrentSourcesPerKind = 32;

    internal sealed class TorrentTransferDiagnostics
    {
        public int? TotalPieces;
        public int VerifiedPieces;
        public I2pDhtLookupStatus? I2pDht;
        public I2pPexStatus? I2pPex;
        public long I2pReusedBytes;
        public I2pDownloadTransportReceipt? I2pTransport;
        public TorrentMetainfoReceipt? Metainfo;
        internal Queue<I2pDownloadTrackerEvent> I2pTrackerEvents { get; } = new();
        internal Queue<I2pPeerAttempt> I2pPeerAttempts { get; } = new();
        internal I2pPeerAttemptTotals? I2pAttemptTotals { get; set; }
        public Queue<TorrentPieceStatus> Pieces { get; } = new();
        public Queue<TorrentRejectedPiece> RejectedPieces { get; } = new();
        public Dictionary<(string Kind, string Route), TorrentVerifiedSource> VerifiedSources { get; } = [];
        public Dictionary<(Uri Address, string Route), TorrentTrackerStatus> Trackers { get; } = [];
        public Dictionary<(Uri Address, string Route, bool HttpSeed), TorrentWebSeedStatus> WebSeeds { get; } = [];
        private readonly Dictionary<(Uri Address, bool HttpSeed), string> webSeedLabels = [];

        public TorrentWebSeedStatus WebSeed(Uri address, string route, bool httpSeed)
        {
            if (WebSeeds.TryGetValue((address, route, httpSeed), out var seed)) return seed;
            if (!webSeedLabels.TryGetValue((address, httpSeed), out var label))
            {
                string server = Torrent.SourceLabel(address);
                int sameServer = webSeedLabels.Keys.Count(key => Torrent.SourceLabel(key.Address) == server);
                label = sameServer == 0 ? server : $"{server} · #{sameServer + 1}";
                webSeedLabels.Add((address, httpSeed), label);
            }
            return new(label, route, httpSeed, 0, 0, 0, 0);
        }
    }

    private readonly Dictionary<string, (DateTimeOffset FinishedAt, TorrentDiagnostics Status)> torrentDiagnostics = [];

    public TorrentDiagnostics TorrentDiagnosticStatus(string id)
    {
        lock (gate)
        {
            var job = TorrentInspectionTask(id);
            var result = running.TryGetValue(id, out var transfer) ? SnapshotTorrentDiagnostics(transfer, true) :
                torrentDiagnostics.TryGetValue(id, out var previous) ? previous.Status : DescribeSavedTorrentDiagnostics(job);
            return result with
            {
                Pieces = result.Pieces.Select(piece => piece with { Route = TorrentRouteName(piece.Route) }).ToArray(),
                Peers = result.Peers.Select(peer => peer with { Route = TorrentRouteName(peer.RouteId ?? peer.Route) }).ToArray(),
                Trackers = result.Trackers.Select(tracker => tracker with { Route = TorrentRouteName(tracker.Route) }).ToArray(),
                WebSeeds = result.WebSeeds.Select(seed => seed with { Route = TorrentRouteName(seed.Route) }).ToArray(),
                I2pTrackerEvents = [.. result.I2pTrackerEvents], I2pPeerAttempts = [.. result.I2pPeerAttempts],
                I2pRuns = CopyI2pDownloadRuns(job.I2pDownloadRuns),
                VerificationRuns = VerificationRuns(job, transfer)
            };
        }
    }

    internal static TorrentDiagnostics SavedTorrentDiagnostics(string id)
    {
        var job = Storage.Read().Jobs.Find(job => job.Id == id && job.Kind is "torrent" or I2pTorrentKind)
            ?? throw new FormatException(I18n.Diagnostic("Torrent order is missing.", "0105ecda2210"));
        return DescribeSavedTorrentDiagnostics(job);
    }

    private static TorrentDiagnostics DescribeSavedTorrentDiagnostics(DownloadItem job)
    {
        var runs = CopyI2pDownloadRuns(job.I2pDownloadRuns);
        var latest = runs.LastOrDefault();
        var verification = VerificationRuns(job, null);
        var pieces = verification.LastOrDefault();
        return new(pieces?.TotalPieces ?? latest?.TotalPieces, pieces?.VerifiedPieces ?? latest?.VerifiedPieces ?? 0,
            [], pieces?.Peers.ToArray() ?? [], pieces?.Trackers.ToArray() ?? [], pieces?.WebSeeds.ToArray() ?? [],
            false, latest?.Dht, latest?.Pex)
        {
            I2pRuns = runs, I2pRunId = latest?.RunId, I2pTransport = latest?.Transport,
            I2pTrackerEvents = latest?.Trackers.ToArray() ?? [], VerificationRuns = verification,
            I2pPeerAttempts = latest?.PeerAttempts.ToArray() ?? [], I2pPeerAttemptTotals = latest?.PeerAttemptTotals,
            Metainfo = pieces?.Metainfo ?? latest?.Metainfo
        };
    }

    public I2pDownloadReceipt I2pTorrentDownloadReceipt(string taskId, string runId)
    {
        lock (gate) return FindI2pDownloadReceipt(state, taskId, runId);
    }

    internal static I2pDownloadReceipt SavedI2pTorrentDownloadReceipt(string taskId, string runId) =>
        FindI2pDownloadReceipt(Storage.Read(), taskId, runId);

    internal static I2pDownloadReceipt FindI2pDownloadReceipt(State saved, string taskId, string runId)
    {
        if (string.IsNullOrWhiteSpace(runId) || runId.Length > 40) throw new FormatException(I18n.Diagnostic("Enter the I2P download run identifier.", "7877eae42144"));
        var job = saved.Jobs.Find(item => item.Id == taskId && item.Kind == I2pTorrentKind)
            ?? throw new FileNotFoundException(I18n.Diagnostic("The I2P torrent order was not found.", "ee7f90522752"));
        var run = (job.I2pDownloadRuns ?? []).LastOrDefault(candidate =>
            string.Equals(I2pRunId(candidate), runId.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? throw new FileNotFoundException(I18n.Diagnostic("This I2P download run is not saved for the job.", "d14d610e82e4"));
        return new(job.Id, CopyI2pDownloadRun(run));
    }

    private static string I2pRunId(I2pDownloadRun run) => run.RunId ?? $"legacy-{run.StartedAt.UtcTicks:x}-{run.FinishedAt.UtcTicks:x}";

    private static I2pDownloadRun CopyI2pDownloadRun(I2pDownloadRun run) => run with
    {
        RunId = I2pRunId(run), Sources = [.. run.Sources], Trackers = [.. run.Trackers], PeerAttempts = [.. run.PeerAttempts]
    };

    private static I2pDownloadRun[] CopyI2pDownloadRuns(I2pDownloadRun[]? runs) => (runs ?? [])
        .Select(CopyI2pDownloadRun).ToArray();

    internal static void RetainI2pDownload(DownloadItem job, Transfer transfer, string status)
    {
        var data = transfer.TorrentDiagnostics;
        var peers = transfer.TorrentPeers.Values.Where(peer => peer.Transport == "SAM" && (peer.VerifiedPieces > 0 || peer.VerifiedBytes > 0))
            .OrderByDescending(peer => peer.VerifiedBytes).ThenBy(peer => peer.Endpoint, StringComparer.Ordinal).ToArray();
        var sources = peers.Take(32).Select(peer => new I2pDownloadPeer(peer.Endpoint, peer.Discovery ?? "I2P-SAM",
            peer.VerifiedPieces, peer.VerifiedBytes)).ToArray();
        string outcome = status switch
        {
            "Finished" => "finished", "Paused" => "paused", "Waiting" => "waiting", "Conflict" => "conflict",
            "Skipped" => "skipped", _ => "failed"
        };
        var receipt = new I2pDownloadRun(I2pTorrentRoute, transfer.StartedAt, DateTimeOffset.UtcNow, outcome,
            data.TotalPieces, data.VerifiedPieces, peers.Sum(peer => peer.VerifiedBytes), data.I2pReusedBytes,
            sources, data.I2pTrackerEvents.ToArray(), data.I2pDht, data.I2pPex)
        {
            AdditionalSources = peers.Length - sources.Length, RunId = transfer.TransportRunId, Transport = data.I2pTransport,
            PeerAttempts = data.I2pPeerAttempts.ToArray(), PeerAttemptTotals = data.I2pAttemptTotals, Metainfo = data.Metainfo
        };
        job.I2pDownloadRuns = [.. (job.I2pDownloadRuns ?? []).TakeLast(3), receipt];
    }

    private string TorrentRouteName(string id) =>
        id == I2pTorrentRoute ? i2pTorrentProfile.Name :
            state.Profiles.Find(profile => profile.Id == id)?.Name ?? (id.Length == 0 ? "–" : id);

    public TorrentVerificationReceipt TorrentVerificationReceipt(string taskId, string runId)
    {
        lock (gate) return FindTorrentVerificationReceipt(state, taskId, runId, running.GetValueOrDefault(taskId));
    }

    internal static TorrentVerificationReceipt SavedTorrentVerificationReceipt(string taskId, string runId) =>
        FindTorrentVerificationReceipt(Storage.Read(), taskId, runId);

    internal static TorrentVerificationReceipt FindTorrentVerificationReceipt(State snapshot, string taskId, string runId) =>
        FindTorrentVerificationReceipt(snapshot, taskId, runId, null);

    private static TorrentVerificationReceipt FindTorrentVerificationReceipt(State snapshot, string taskId, string runId, Transfer? active)
    {
        if (string.IsNullOrWhiteSpace(runId) || runId.Length > 40)
            throw new FormatException(I18n.Diagnostic("Provide the torrent test run identifier.", "bfdd2df84790"));
        var job = snapshot.Jobs.Find(item => item.Id == taskId && item.Kind is "torrent" or I2pTorrentKind)
            ?? throw new FileNotFoundException(I18n.Diagnostic("The torrent order was not found.", "8a0ecfaabe47"));
        if (active is not null && string.Equals(active.TransportRunId, runId, StringComparison.OrdinalIgnoreCase))
            return new(job.Id, VerificationRun(active, null, "running"));
        var run = (job.TorrentVerificationRuns ?? []).LastOrDefault(candidate =>
            string.Equals(VerificationId(candidate), runId, StringComparison.OrdinalIgnoreCase))
            ?? throw new FileNotFoundException(I18n.Diagnostic("This torrent test run is not stored for the job.", "147f945cac87"));
        return new(job.Id, CopyVerificationRun(run));
    }

    private static string VerificationId(TorrentVerificationRun run) => run.RunId ??
        $"legacy-{run.StartedAt.UtcTicks:x}-{run.FinishedAt?.UtcTicks ?? 0:x}";

    private static TorrentVerificationRun CopyVerificationRun(TorrentVerificationRun run) => run with
    {
        RunId = VerificationId(run), RecentPieces = [.. run.RecentPieces], RecentRejections = [.. run.RecentRejections],
        Sources = [.. run.Sources],
        Peers = [.. run.Peers], Trackers = [.. run.Trackers], WebSeeds = [.. run.WebSeeds]
    };

    private static TorrentVerificationRun[] VerificationRuns(DownloadItem job, Transfer? active)
    {
        var history = (job.TorrentVerificationRuns ?? []).TakeLast(RetainedTorrentVerificationRuns).Select(CopyVerificationRun).ToArray();
        return active is null ? history : [.. history, VerificationRun(active, null, "running")];
    }

    private static TorrentVerificationRun VerificationRun(Transfer transfer, DateTimeOffset? end, string outcome)
    {
        var data = transfer.TorrentDiagnostics;
        return new(transfer.StartedAt, end, outcome, data.TotalPieces, data.VerifiedPieces,
            data.VerifiedSources.Values.OrderByDescending(source => source.Bytes).ThenBy(source => source.Kind).ToArray())
        {
            RunId = transfer.TransportRunId, RecentPieces = data.Pieces.TakeLast(RetainedTorrentRunPieces).Reverse().ToArray(),
            RecentRejections = data.RejectedPieces.Reverse().ToArray(),
            Peers = transfer.TorrentPeers.Values.OrderByDescending(peer => peer.VerifiedBytes).ThenByDescending(peer => peer.LastSeen)
                .Take(RetainedTorrentSourcesPerKind).Select(peer => end is null ? peer : peer with { Connected = false, PeerId = null }).ToArray(),
            Trackers = data.Trackers.Values.OrderByDescending(tracker => tracker.Attempts).Take(RetainedTorrentSourcesPerKind).ToArray(),
            WebSeeds = data.WebSeeds.Values.OrderByDescending(seed => seed.Bytes).ThenByDescending(seed => seed.HashFailures + seed.ReadFailures)
                .Take(RetainedTorrentSourcesPerKind).ToArray(),
            PeerCount = transfer.TorrentPeers.Count, TrackerCount = data.Trackers.Count, WebSeedCount = data.WebSeeds.Count,
            Metainfo = data.Metainfo
        };
    }

    private void RetainTorrentDiagnostics(DownloadItem job, Transfer transfer)
    {
        var id = job.Id;
        var data = transfer.TorrentDiagnostics;
        if (data.Metainfo is not null || data.TotalPieces is not null || data.VerifiedSources.Count > 0 || data.Trackers.Count > 0 ||
            data.WebSeeds.Count > 0 || transfer.TorrentPeers.Count > 0)
            job.TorrentVerificationRuns = [.. (job.TorrentVerificationRuns ?? []).TakeLast(RetainedTorrentVerificationRuns - 1),
                VerificationRun(transfer, DateTimeOffset.UtcNow, TaskStatus(job))];
        if (!torrentDiagnostics.ContainsKey(id) && torrentDiagnostics.Count >= RetainedTorrentJobs)
            torrentDiagnostics.Remove(torrentDiagnostics.MinBy(entry => entry.Value.FinishedAt).Key);
        torrentDiagnostics[id] = (DateTimeOffset.UtcNow, SnapshotTorrentDiagnostics(transfer, false));
    }

    private static TorrentDiagnostics SnapshotTorrentDiagnostics(Transfer transfer, bool active)
    {
        var data = transfer.TorrentDiagnostics;
        return new(data.TotalPieces, data.VerifiedPieces, data.Pieces.Reverse().ToArray(),
            transfer.TorrentPeers.Values.Select(peer => active ? peer : peer with { Connected = false })
                .OrderByDescending(peer => peer.Connected).ThenByDescending(peer => peer.VerifiedBytes).ToArray(),
            data.Trackers.Values.ToArray(), data.WebSeeds.Values.ToArray(), active, data.I2pDht, data.I2pPex)
        {
            I2pTrackerEvents = data.I2pTrackerEvents.ToArray(), I2pTransport = data.I2pTransport,
            I2pPeerAttempts = data.I2pPeerAttempts.ToArray(), I2pPeerAttemptTotals = data.I2pAttemptTotals,
            I2pRunId = transfer.ProfileId == I2pTorrentRoute ? transfer.TransportRunId : null,
            Metainfo = data.Metainfo
        };
    }

    private Torrent.Observations ObserveTorrent(Transfer transfer) => new(
        count => { lock (gate) transfer.TorrentDiagnostics.TotalPieces = count; },
        piece =>
        {
            lock (gate)
            {
                var data = transfer.TorrentDiagnostics;
                bool local = piece.Source == Torrent.LocalPieceSource;
                string route = local ? "" : TorrentPeerRoute(transfer, piece.Primary);
                string kind = local ? "Local" : piece.WebSeed is not null ? "Webseed" : route == I2pTorrentRoute ? "I2P-Peer" : "Peer";
                string source = piece.Source;
                if (piece.WebSeed is { } mirror)
                {
                    var seed = data.WebSeed(mirror, route, piece.HttpSeed);
                    data.WebSeeds[(mirror, route, piece.HttpSeed)] = seed with { Pieces = seed.Pieces + 1, Bytes = seed.Bytes + piece.Bytes };
                    source = seed.Address;
                }
                else if (route == I2pTorrentRoute)
                    RecordTorrentPeer(transfer, piece.Source, route, 0, verifiedPiece: true, sam: true);
                else if (IPEndPoint.TryParse(piece.Source, out var endpoint))
                    RecordTorrentPeer(transfer, endpoint, route, 0, verifiedPiece: true);
                data.VerifiedPieces++;
                var category = local ? "local" : piece.HttpSeed ? "http-seed" : piece.WebSeed is not null ? "webseed" :
                    route == I2pTorrentRoute ? "i2p-peer" : "peer";
                var key = (category, route);
                var tally = VerificationSource(data, category, route);
                data.VerifiedSources[key] = tally with { Pieces = tally.Pieces + 1, Bytes = tally.Bytes + piece.Bytes };
                if (data.Pieces.Count == RetainedTorrentPieces) data.Pieces.Dequeue();
                data.Pieces.Enqueue(new(piece.Index, piece.Bytes, kind, source, route));
            }
        },
        sample =>
        {
            lock (gate)
            {
                string route = TorrentPeerRoute(transfer, sample.Primary);
                var diagnostics = transfer.TorrentDiagnostics;
                if (route == I2pTorrentRoute && sample.AnnounceEvent is { } phase)
                {
                    if (diagnostics.I2pTrackerEvents.Count >= 24) diagnostics.I2pTrackerEvents.Dequeue();
                    diagnostics.I2pTrackerEvents.Enqueue(new(Torrent.SourceLabel(sample.Address), phase,
                        sample.AnnounceCode ?? "unknown", DateTimeOffset.UtcNow, sample.Peers)
                    {
                        NextAnnounce = sample.NextAnnounce, Duration = sample.Attempted ? sample.Duration : null,
                        HttpStatus = sample.HttpStatus, ServerRetryAt = sample.ServerRetryAt
                    });
                    if (phase is not ("started" or "update")) return;
                }
                var rows = diagnostics.Trackers;
                var key = (sample.Address, route);
                int attempts = (rows.GetValueOrDefault(key)?.Attempts ?? 0) + (sample.Attempted ? 1 : 0);
                rows[key] = new(Torrent.SourceLabel(sample.Address), route, attempts, sample.Peers, sample.Duration, sample.Status)
                { HttpStatus = sample.HttpStatus, ServerRetryAt = sample.ServerRetryAt, Attempted = sample.Attempted };
            }
        },
        failure =>
        {
            lock (gate)
            {
                string route = TorrentPeerRoute(transfer, failure.Primary);
                var data = transfer.TorrentDiagnostics;
                var seed = data.WebSeed(failure.Address, route, failure.HttpSeed);
                data.WebSeeds[(failure.Address, route, failure.HttpSeed)] = failure.InvalidHash
                    ? seed with { HashFailures = seed.HashFailures + 1 }
                    : seed with { ReadFailures = seed.ReadFailures + 1 };
                RecordRejectedTorrentPiece(data, failure.Piece, failure.HttpSeed ? "http-seed" : "webseed", seed.Address,
                    route, failure.InvalidHash, failure.RejectedBytes);
            }
        },
        sample => { lock (gate) transfer.TorrentDiagnostics.I2pDht = sample; },
        pex =>
        {
            lock (gate)
                if (transfer.TorrentDiagnostics.I2pPex is not { } previous || pex.Revision > previous.Revision)
                    transfer.TorrentDiagnostics.I2pPex = pex;
        },
        failure =>
        {
            lock (gate) RecordRejectedTorrentPiece(transfer.TorrentDiagnostics, failure.Piece, "local", "Local sub-file", "",
                failure.InvalidHash, failure.RejectedBytes);
        },
        failure =>
        {
            lock (gate)
            {
                string route = TorrentPeerRoute(transfer, failure.Primary);
                RecordRejectedTorrentPiece(transfer.TorrentDiagnostics, failure.Piece, route == I2pTorrentRoute ? "i2p-peer" : "peer",
                    failure.Source, route, mismatch: true, failure.RejectedBytes);
            }
        },
        session => { lock (gate) transfer.TorrentDiagnostics.I2pTransport = session; },
        attempt => { lock (gate) RecordI2pPeerAttempt(transfer.TorrentDiagnostics, attempt); },
        metainfo => { lock (gate) transfer.TorrentDiagnostics.Metainfo = metainfo; },
        attempt =>
        {
            lock (gate)
            {
                var data = transfer.TorrentDiagnostics;
                string route = TorrentPeerRoute(transfer, attempt.Primary);
                string kind = attempt.Mirror == null ? "peer" : "webseed";
                var source = VerificationSource(data, kind, route);
                bool lost = attempt.Outcome is "duplicate" or "superseded";
                bool incomplete = attempt.Outcome == "incomplete";
                if (lost || incomplete && attempt.Mirror == null)
                {
                    if (data.RejectedPieces.Count == RetainedTorrentRunPieces) data.RejectedPieces.Dequeue();
                    data.RejectedPieces.Enqueue(new(attempt.Index, kind, attempt.Endpoint, source.Route,
                        lost ? "superseded" : "read-failure", attempt.Received));
                }
                data.VerifiedSources[(kind, route)] = source with
                {
                    ExtraRequests = source.ExtraRequests + (attempt.Extra ? 1 : 0),
                    ExtraRequestBytes = source.ExtraRequestBytes + (attempt.Extra ? attempt.Received : 0),
                    SupersededRequests = source.SupersededRequests + (lost ? 1 : 0),
                    SupersededBytes = source.SupersededBytes + (lost ? attempt.Received : 0),
                    IncompleteBytes = source.IncompleteBytes + (incomplete ? attempt.Received : 0),
                    ReadFailures = source.ReadFailures + (incomplete && attempt.Mirror == null ? 1 : 0)
                };
            }
        });

    private static void RecordI2pPeerAttempt(TorrentTransferDiagnostics diagnostics, I2pPeerAttempt attempt)
    {
        if (diagnostics.I2pPeerAttempts.Count == 48) diagnostics.I2pPeerAttempts.Dequeue();
        diagnostics.I2pPeerAttempts.Enqueue(attempt);
        var totals = diagnostics.I2pAttemptTotals ?? new(0, 0, 0, 0, 0);
        diagnostics.I2pAttemptTotals = totals with
        {
            Started = totals.Started + 1, Handshakes = totals.Handshakes + (attempt.Outcome == "handshake" ? 1 : 0),
            Failed = totals.Failed + (attempt.Outcome == "failed" ? 1 : 0), TimedOut = totals.TimedOut + (attempt.Outcome == "timed-out" ? 1 : 0),
            Cancelled = totals.Cancelled + (attempt.Outcome == "cancelled" ? 1 : 0)
        };
    }

    private TorrentVerifiedSource VerificationSource(TorrentTransferDiagnostics data, string kind, string route) =>
        data.VerifiedSources.GetValueOrDefault((kind, route)) ??
        new TorrentVerifiedSource(kind, route.Length == 0 ? null : route, route.Length == 0 ? "Local data" : TorrentRouteName(route), 0, 0);

    private void RecordRejectedTorrentPiece(TorrentTransferDiagnostics data, int index, string kind, string endpoint, string route,
        bool mismatch, int bytes)
    {
        var source = VerificationSource(data, kind, route);
        if (data.RejectedPieces.Count == RetainedTorrentRunPieces) data.RejectedPieces.Dequeue();
        data.RejectedPieces.Enqueue(new(index, kind, endpoint, source.Route, mismatch ? "hash-mismatch" : "read-failure", bytes));
        data.VerifiedSources[(kind, route)] = mismatch
            ? source with { HashFailures = source.HashFailures + 1, HashRejectedBytes = source.HashRejectedBytes + bytes }
            : source with { ReadFailures = source.ReadFailures + 1 };
    }
}
