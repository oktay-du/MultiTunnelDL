using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

public sealed record I2pSeedDhtAnnouncement(string DestinationHash, int SamDestinationPort, bool SentToSam, bool Confirmed,
    string Outcome, TimeSpan Duration, DateTimeOffset FinishedAt);

public sealed record I2pSeedPublicationStatus(string Code, int Queried = 0, int Answered = 0,
    int Announced = 0, int Confirmed = 0, DateTimeOffset? At = null)
{
    public int QueryPackets { get; init; }
    public int Tokens { get; init; }
    public int AnnounceAttempts { get; init; }
    public DateTimeOffset? NextAttempt { get; init; }
    public I2pSeedDhtAnnouncement[] Announcements { get; init; } = [];
    public string Detail => Code switch
    {
        "confirmed" => $"I2P-DHT · {Confirmed}/{Announced} Confirmed announcements sent",
        "publishing" => "I2P-DHT · Publication is ongoing",
        "private" => "I2P-DHT · Private Tracker",
        "disabled" => "I2P-DHT · Publication from",
        "no-contacts" => "I2P-DHT · Starting node missing",
        "no-replies" => "I2P-DHT · no valid answers",
        "no-tokens" => "I2P-DHT · not receiving announce tokens",
        "query-send-failed" => "I2P-DHT · do not pass a search package to the SAM datagram port",
        "announce-send-failed" => "I2P-DHT · not to transfer announce packet to the SAM datagram port",
        "unconfirmed" => "I2P-DHT · Announcement so far without confirmation",
        "timeout" => "I2P-DHT · Time limit reached",
        "cancelled" => "I2P-DHT · Release cancelled",
        _ => "I2P-DHT · SAM datagrams not available"
    };
}

public sealed record I2pSeedTrackerReceipt(string Host, string Code, DateTimeOffset At, DateTimeOffset NextAttempt)
{
    public int? TrackerIndex { get; init; }
    public string? LastPhase { get; init; }
    public string? StopCode { get; init; }
    public DateTimeOffset? StopAt { get; init; }
    public int? HttpStatus { get; init; }
    public int? StopHttpStatus { get; init; }
    public DateTimeOffset? StopServerRetryAt { get; init; }
    public DateTimeOffset? ServerRetryAt { get; init; }
    public int AnnounceAttempts { get; init; }
    public int ConfirmedAnnouncements { get; init; }
    public DateTimeOffset? FirstConfirmedAt { get; init; }
    public DateTimeOffset? LastConfirmedAt { get; init; }
}

public sealed record I2pSeedTransportReceipt(string Version, int SamPort, int? SamUdpPort, string Destination, string DhtState,
    DateTimeOffset At);

public sealed record I2pSeedLocalVerification(string InfoHash, string MetainfoSha256, int Files, int TotalPieces,
    int CheckedPieces, long CheckedPieceBytes, DateTimeOffset StartedAt, DateTimeOffset FinishedAt, string Outcome);

public sealed record I2pSeedRunReceipt(DateTimeOffset StartedAt, DateTimeOffset FinishedAt, string Outcome, string Detail,
    string? Destination, long Uploaded, int ConfirmedHandshakes, DateTimeOffset? LastHandshake,
    I2pSeedPublicationStatus? Dht, I2pSeedTrackerReceipt[] Trackers)
{
    public string? RunId { get; init; }
    public int? SamPort { get; init; }
    public I2pSeedTransportReceipt? Transport { get; init; }
    public DateTimeOffset? ListeningSince { get; init; }
    public int? DurationLimitMinutes { get; init; }
    public long? UploadTargetBytes { get; init; }
    public I2pSeedPublicationStatus[] DhtRounds { get; init; } = [];
    public I2pPexStatus? PeerExchange { get; init; }
    public I2pSeedLocalVerification? LocalVerification { get; init; }
}

internal interface II2pSeedSession : IDisposable
{
    bool Ready { get; }
    string Version { get; }
    string LocalHash { get; }
    I2pDht? Dht { get; }
    string DhtState { get; }
    Task<Stream> Listen(CancellationToken token);
    Task<I2pTorrentTracker.Response> AnnounceSeed(Uri tracker, byte[] hash, byte[] peerId, string phase,
        long uploaded, CancellationToken token);
}

internal delegate Task<II2pSeedSession> OpenI2pSeedSession(int port, int? udpPort, I2pDhtWire.Contact[] bootstrap,
    CancellationToken token);

internal static partial class Torrent
{
    private sealed record I2pSeedPeer(I2pPeerExtensions? Extensions, I2pSeedHashes? Hashes);

    private sealed class SeedContentChanged(Exception inner) :
        IOException(I18n.Diagnostic("The I2P source file is missing or no longer matches the tested torrent pieces.", "1c93f5043635"), inner);

    private static async Task<int> ReadI2pSeedPiece(Meta meta, string path, FileRange[] files, int index,
        byte[] buffer, CancellationToken token)
    {
        try { return await ReadStoredPiece(meta, path, files, index, buffer, token); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { throw new SeedContentChanged(error); }
    }

    internal sealed partial class SeedSource
    {
        internal void RequireI2pSeed(I2pSettings settings, TorrentFileSelection? selection = null, TorrentPeerSources? sources = null)
        {
            ValidateI2pMetadata(MetadataBytes);
            if (meta.Length == 0 || selection is not null && SelectFiles(meta, selection).Sum(file => file.Entry.Size) != PayloadLength)
                throw new FormatException(I18n.Diagnostic("Seeding requires all the user files of the I2P torrent.", "84afb2d1d658"));
            if (!settings.TorrentEnabled)
                throw new IOException(I18n.Diagnostic("For I2P seeding, first activate the local SAM route.", "2b9e8c74477e"));
            if (sources?.Incoming == false)
                throw new IOException(I18n.Diagnostic("I2P seeding requires incoming peers, and they are disabled for this imported torrent.", "75e8e9f0e6e7"));
            if (sources?.Trackers != false && meta.Trackers.Any(I2pTorrentTracker.Eligible)) return;
            if (meta.Private) throw new IOException(I18n.Diagnostic("Private I2P seeding requires an approved tracker.", "7828db066789"));
            if (sources?.Dht == false || !settings.DhtEnabled || !settings.PublishDht || I2pDhtWire.Bootstrap(settings.DhtBootstrap).Length == 0)
                throw new IOException(I18n.Diagnostic("Trackerless I2P seeding requires approved DHT publication and a registered start node.", "c030af9a9798"));
        }

        internal async Task VerifyI2pSeedFiles(string path, CancellationToken token, Action<I2pSeedLocalVerification>? report)
        {
            var started = DateTimeOffset.UtcNow;
            int pieces = 0;
            long bytes = 0;
            string outcome = "failed";
            try
            {
                await Verify(path, token, i2p: true, checkedPiece: count => { pieces++; bytes += count; });
                outcome = "verified";
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            { outcome = "cancelled"; throw; }
            finally
            {
                report?.Invoke(new(meta.SelectionHash, Convert.ToHexString(SHA256.HashData(MetadataBytes)),
                    meta.Files.Count(file => !file.Padding), meta.PieceCount, pieces, bytes, started, DateTimeOffset.UtcNow, outcome));
            }
        }

        internal async Task<bool> RunI2p(I2pSettings settings, string path, int minutes, DownloadPacer upload,
            Action<string, bool, bool> ingress, Action<string, I2pSeedTrackerReceipt[]> trackerStatus, Action<I2pSeedPublicationStatus> publication,
            Action<int> uploaded, Func<bool> canNotifyStop, CancellationToken cancellation, CancellationToken ratioReached, TorrentPeerSources? sources = null,
            Action<I2pSeedTransportReceipt>? transportOpened = null, Action<I2pPexStatus>? observePex = null,
            Action<I2pSeedLocalVerification>? localVerification = null,
            OpenI2pSeedSession? openSession = null)
        {
            RequireI2pSeed(settings, sources: sources);
            await VerifyI2pSeedFiles(path, cancellation, localVerification);
            var files = SelectFiles(meta, null).Where(file => file.Entry.Size > 0).ToArray();
            var info = Bencode.Parse(MetadataBytes).Map["info"];
            var rawInfo = meta.Private ? default : MetadataBytes.AsMemory(info.Start, info.End - info.Start);
            var hashes = meta.PiecesV2 is null ? null : new I2pSeedHashes(meta, info.Map);
            var trackers = sources?.Trackers == false ? [] : meta.Trackers.Where(I2pTorrentTracker.Eligible).Distinct().Take(meta.Private ? 1 : 3).ToArray();
            bool publishDht = !meta.Private && sources?.Dht != false && settings.DhtEnabled && settings.PublishDht;
            using var duration = new CancellationTokenSource();
            using var time = CancellationTokenSource.CreateLinkedTokenSource(cancellation, ratioReached, duration.Token);
            var token = time.Token;
            int? udpPort = publishDht ? settings.SamUdpPort : null;
            var bootstrap = I2pDhtWire.Bootstrap(settings.DhtBootstrap);
            using II2pSeedSession sam = openSession is null
                ? await I2pSamSession.Open(settings.SamPort, token, udpPort, bootstrap)
                : await openSession(settings.SamPort, udpPort, bootstrap, token);
            var dht = sam.Dht is { Ready: true } ready ? ready : null;
            transportOpened?.Invoke(new(sam.Version, settings.SamPort, dht is null ? null : settings.SamUdpPort,
                sam.LocalHash, sam.DhtState, DateTimeOffset.UtcNow));
            if (trackers.Length == 0 && dht is null)
                throw new IOException(I18n.Diagnostic("The DHT publication for this trackerless torrent requires local SAM 3,3 datagrams.", "250c66fb338b"));
            var exchange = settings.PeerExchange && sources?.PeerExchange != false && !meta.Private
                ? new I2pPeerExchange(sam.LocalHash, observePex) : null;
            if (exchange is not null) observePex?.Invoke(new(0, 0, 0, 0, 0));
            var learned = new ConcurrentDictionary<string, I2pDhtWire.Contact>(StringComparer.Ordinal);
            var acceptedTrackers = new HashSet<Uri>();
            var trackerReceipts = new Dictionary<Uri, I2pSeedTrackerReceipt>();
            long bytes = 0;
            byte[] id = RandomNumberGenerator.GetBytes(20);
            "-MT0100-"u8.CopyTo(id);
            await using var first = await sam.Listen(token);
            duration.CancelAfter(TimeSpan.FromMinutes(minutes));
            ingress(sam.LocalHash, true, false);
            publication(new(meta.Private ? "private" : !publishDht ? "disabled" : dht is null ? sam.DhtState : "publishing"));
            try
            {
                var tasks = new List<Task>
                {
                    Guard(() => Accept(first)),
                    Guard(Trackers),
                    Guard(Publish)
                };
                // SAM 3.2 introduced parallel STREAM ACCEPTs.
                if (sam.Version != "3.1")
                    for (int worker = 1; worker < 3; worker++) tasks.Add(Guard(() => Accept(null)));
                await Task.WhenAll(tasks);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested && !cancellation.IsCancellationRequested) { }
            finally
            {
                ingress(sam.LocalHash, false, false);
                duration.CancelAfter(Timeout.InfiniteTimeSpan);
                if (acceptedTrackers.Count > 0) await StopAnnouncements();
            }
            return duration.IsCancellationRequested;

            async Task Guard(Func<Task> run)
            {
                try { await run(); }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                catch
                {
                    await time.CancelAsync();
                    throw;
                }
            }

            async Task Accept(Stream? prepared)
            {
                while (!token.IsCancellationRequested)
                {
                    await using var stream = prepared ?? await sam.Listen(token);
                    prepared = null;
                    try
                    {
                        string destination = await I2pSamSession.IncomingDestination(stream, token);
                        string label = I2pSamSession.HashDestination(SHA256.HashData(I2pSamSession.DestinationBytes(destination)!));
                        if (label == sam.LocalHash) continue;
                        var extensions = meta.Private ? null : new I2pPeerExtensions(dht, port =>
                        {
                            if (learned.Count < 40 && I2pDhtWire.Destination(destination, port) is { } contact)
                                learned.TryAdd(label, contact);
                        }, exchange, label, rawInfo, upload, uploadOnly: true);
                        await UploadPeer(stream, path, files, id, incoming: true, upload,
                            amount => { Interlocked.Add(ref bytes, amount); uploaded(amount); }, token,
                            onHandshake: () => ingress(sam.LocalHash, true, true), overlay: new(extensions, hashes));
                    }
                    catch (Exception error) when (!token.IsCancellationRequested && sam.Ready &&
                        error is not SeedContentChanged && IsNetwork(error)) { }
                }
            }

            async Task StopAnnouncements()
            {
                using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                var stopped = await Task.WhenAll(acceptedTrackers.Select(async tracker =>
                {
                    string code = "route-unavailable";
                    int? httpStatus = null;
                    DateTimeOffset? retryAt = trackerReceipts[tracker].ServerRetryAt;
                    if (sam.Ready && canNotifyStop() && I2pTorrentTracker.RetryPending(retryAt, DateTimeOffset.UtcNow))
                        code = "retry-after-pending";
                    else if (sam.Ready && canNotifyStop())
                    {
                        try
                        {
                            var reply = await sam.AnnounceSeed(tracker, meta.InfoHash, id, "stopped", Interlocked.Read(ref bytes), stop.Token);
                            code = reply.Accepted ? "confirmed" : "rejected";
                        }
                        catch (OperationCanceledException) { code = "timeout"; }
                        catch (I2pTorrentTracker.HttpFailure error)
                        {
                            code = error.RetryAt is null ? "http-error" : "retry-after";
                            httpStatus = error.Status;
                            retryAt = error.RetryAt;
                        }
                        catch (Exception error) when (IsNetwork(error)) { code = "unavailable"; }
                    }
                    return (Tracker: tracker, Code: code, At: DateTimeOffset.UtcNow, HttpStatus: httpStatus,
                        ServerRetryAt: code is "retry-after" or "retry-after-pending" ? retryAt : null);
                }));
                foreach (var entry in stopped)
                    trackerReceipts[entry.Tracker] = trackerReceipts[entry.Tracker] with
                    { StopCode = entry.Code, StopAt = entry.At, StopHttpStatus = entry.HttpStatus, StopServerRetryAt = entry.ServerRetryAt };
                trackerStatus($"I2P-Tracker · {stopped.Count(item => item.Code == "confirmed")}/{stopped.Length} Certified deregistration",
                    TrackersSnapshot());
            }

            I2pSeedTrackerReceipt[] TrackersSnapshot() => trackers.Where(trackerReceipts.ContainsKey)
                .Select(tracker => trackerReceipts[tracker]).ToArray();

            async Task Trackers()
            {
                if (trackers.Length == 0) return;
                var next = trackers.ToDictionary(tracker => tracker, _ => DateTimeOffset.UtcNow);
                while (!token.IsCancellationRequested)
                {
                    var now = DateTimeOffset.UtcNow;
                    foreach (var tracker in trackers.Where(tracker => next[tracker] <= now))
                    {
                        if (token.IsCancellationRequested) return;
                        TimeSpan interval = TimeSpan.FromMinutes(3);
                        string receipt = "unavailable";
                        int? httpStatus = null;
                        DateTimeOffset? serverRetryAt = null;
                        var phase = acceptedTrackers.Contains(tracker) ? "" : "started";
                        try
                        {
                            var reply = await sam.AnnounceSeed(tracker, meta.InfoHash, id, phase, Interlocked.Read(ref bytes), token);
                            receipt = reply.Accepted ? "confirmed" : "rejected";
                            if (reply.Accepted)
                            {
                                acceptedTrackers.Add(tracker);
                                interval = I2pTorrentTracker.AnnounceInterval(reply.Interval);
                            }
                        }
                        catch (OperationCanceledException) { receipt = token.IsCancellationRequested ? "cancelled" : "timeout"; }
                        catch (I2pTorrentTracker.HttpFailure error)
                        {
                            receipt = error.RetryAt is null ? "http-error" : "retry-after";
                            httpStatus = error.Status;
                            serverRetryAt = error.RetryAt;
                        }
                        catch (Exception error) when (!token.IsCancellationRequested && IsNetwork(error)) { }
                        // Clamp the local delay to a supported timer duration and recheck the schedule after waking.
                        var at = DateTimeOffset.UtcNow;
                        next[tracker] = serverRetryAt is { } retry && retry > at ? retry : at + interval;
                        var prior = trackerReceipts.GetValueOrDefault(tracker);
                        bool confirmedNow = receipt == "confirmed";
                        trackerReceipts[tracker] = new(tracker.IdnHost, receipt, at, next[tracker])
                        {
                            TrackerIndex = Array.IndexOf(trackers, tracker) + 1,
                            LastPhase = phase.Length == 0 ? "refresh" : phase, HttpStatus = httpStatus, ServerRetryAt = serverRetryAt,
                            AnnounceAttempts = (prior?.AnnounceAttempts ?? 0) + 1,
                            ConfirmedAnnouncements = (prior?.ConfirmedAnnouncements ?? 0) + (confirmedNow ? 1 : 0),
                            FirstConfirmedAt = prior?.FirstConfirmedAt ?? (confirmedNow ? at : null),
                            LastConfirmedAt = confirmedNow ? at : prior?.LastConfirmedAt
                        };
                        var snapshot = TrackersSnapshot();
                        int confirmed = snapshot.Count(value => value.Code == "confirmed");
                        trackerStatus(confirmed == 0 ? "I2P tracker has not confirmed the seed last." :
                            $"I2P tracker confirmed · {confirmed}/{trackers.Length}", snapshot);
                        if (token.IsCancellationRequested) return;
                    }
                    var delay = next.Values.Min() - DateTimeOffset.UtcNow;
                    if (delay > TimeSpan.Zero) await Task.Delay(delay > TimeSpan.FromHours(1) ? TimeSpan.FromHours(1) : delay, token);
                }
            }

            async Task Publish()
            {
                if (dht is null) return;
                while (!token.IsCancellationRequested)
                {
                    I2pDht.PublicationResult result;
                    try { result = await dht.PublishSeed(meta.InfoHash, learned.Values, token); }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested)
                    {
                        var now = DateTimeOffset.UtcNow;
                        publication(new("timeout", At: now) { NextAttempt = now.AddMinutes(3) });
                        await Task.Delay(TimeSpan.FromMinutes(3), token);
                        continue;
                    }
                    string code = result switch
                    {
                        { Cancelled: true } => "cancelled",
                        _ when !dht.Ready => "datagrams-closed",
                        { Confirmed: > 0 } => "confirmed",
                        { TimedOut: true } => "timeout",
                        { Queried: 0 } => "no-contacts",
                        { QueryPackets: 0 } => "query-send-failed",
                        { Answered: 0 } => "no-replies",
                        { Tokens: 0 } => "no-tokens",
                        { Announced: 0 } => "announce-send-failed",
                        _ => "unconfirmed"
                    };
                    var interval = TimeSpan.FromMinutes(result.Confirmed > 0 ? 12 : 3);
                    var at = DateTimeOffset.UtcNow;
                    publication(new(code, result.Queried, result.Answered, result.Announced, result.Confirmed, at)
                    {
                        QueryPackets = result.QueryPackets, Tokens = result.Tokens, AnnounceAttempts = result.Attempted,
                        NextAttempt = dht.Ready && !result.Cancelled ? at + interval : null,
                        Announcements = result.Announcements
                    });
                    if (result.Cancelled || token.IsCancellationRequested) return;
                    if (!dht.Ready)
                    {
                        if (trackers.Length == 0) throw new IOException(I18n.Diagnostic("The SAM datagrams for trackerless I2P seeding have been terminated.", "fa93c4c91017"));
                        return;
                    }
                    await Task.Delay(interval, token);
                }
            }
        }
    }
}
