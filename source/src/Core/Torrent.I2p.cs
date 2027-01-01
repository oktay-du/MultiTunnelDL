using System.Diagnostics;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

internal interface II2pDownloadSession
{
    bool Ready { get; }
    string Version { get; }
    int SamPort { get; }
    int? SamUdpPort { get; }
    string LocalHash { get; }
    I2pDht? Dht { get; }
    string DhtState { get; }
    Task<Stream> Connect(string destination, int remotePort, CancellationToken token);
    Task<I2pTorrentTracker.Response> AnnounceDownload(Uri tracker, byte[] hash, byte[] peerId, long left,
        long downloaded, string phase, CancellationToken token);
}

internal static partial class Torrent
{
    internal static void ValidateI2pMetadata(byte[] data)
    {
        var meta = Metainfo(data);
        if (!meta.Trackers.Any(I2pTorrentTracker.Eligible) && (meta.Private || meta.Trackers.Any(tracker => !Engine.IsI2p(tracker.IdnHost))))
            throw new FormatException(I18n.Diagnostic("This torrent file requires an HTTP(S) I2P tracker.", "5f36e25e44c9"));
    }

    internal static bool IsI2pOnly(byte[] data)
    {
        var trackers = Metainfo(data).Trackers;
        return trackers.Length > 0 && trackers.All(tracker => Engine.IsI2p(tracker.IdnHost));
    }

    private sealed class I2pTrackerRegistration(Uri address)
    {
        internal Uri Address { get; } = address;
        internal long? StartedWithLeft { get; set; }
        internal DateTimeOffset? NextAnnounce { get; private set; }
        internal DateTimeOffset? ServerRetryAt { get; set; }
        internal bool Retired { get; set; }
        private long scheduled;
        private TimeSpan interval;
        internal bool Due => !Retired && (scheduled == 0 || Stopwatch.GetElapsedTime(scheduled) >= interval);

        internal void Schedule(TimeSpan delay, DateTimeOffset? serverRetryAt = null)
        {
            scheduled = Stopwatch.GetTimestamp();
            var now = DateTimeOffset.UtcNow;
            var next = serverRetryAt is { } retry && retry > now ? retry : now + delay;
            interval = next - now;
            NextAnnounce = next;
        }
    }

    private sealed record I2pTrackerReply(I2pTrackerRegistration Entry, string Phase, long Left,
        I2pTorrentTracker.Response? Response, string Code, TimeSpan Duration, int? HttpStatus = null, DateTimeOffset? ServerRetryAt = null);

    internal static async Task<string> SaveI2p(Func<CancellationToken, Task<II2pDownloadSession>> openSession,
        bool peerExchange, bool dhtEnabled, string reference, byte[]? data, string staging, Action<long, long> progress,
        CancellationToken token, TorrentFileSelection? selection, DownloadPacer pacer, int peerLimit, int requestWindow,
        Action<TorrentFileList> discovered, Observations observations, Action<byte[], bool> metainfoReceived,
        Action<string, int, string> fileProgress, Action<string, PeerConnection> peerConnection, bool preferV2 = false,
        TorrentPeerSources? sources = null)
    {
        var magnet = reference.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase) ? ParseMagnet(reference, i2p: true) : null;
        var metadata = data is null ? null : Metainfo(data, magnet?.V2 ?? preferV2);
        byte[] hash = magnet?.WireHash ?? metadata?.InfoHash ?? throw new FormatException(I18n.Diagnostic("The I2P torrent metadata is missing.", "9d00b2cca627"));
        if (magnet is not null && metadata is not null &&
            !(metadata.FullHash ?? metadata.InfoHash).AsSpan().SequenceEqual(magnet.InfoHash))
            throw new IOException(I18n.Diagnostic("The I2P metadata does not match the magnet infohash.", "e7da2bb7a3a9"));

        if (data is not null && metadata is not null)
            RecordMetainfo(observations.Metainfo, metadata, "provided-metainfo", null, data, magnet);

        var trackers = sources?.Trackers == false ? [] :
            (metadata is { Private: true } ? metadata.Trackers : (magnet?.Trackers ?? []).Concat(metadata?.Trackers ?? []))
                .Where(I2pTorrentTracker.Eligible).Distinct().Take(6).ToArray();
        if (metadata is { Private: true } && trackers.Length == 0)
            throw new FormatException(I18n.Diagnostic("Private I2P torrents require an HTTP(S) I2P tracker.", "b841b9554807"));
        byte[] id = RandomNumberGenerator.GetBytes(20);
        "-MT0100-"u8.CopyTo(id);
        var registrations = trackers.Select(tracker => new I2pTrackerRegistration(tracker)).ToArray();
        I2pTrackerRegistration? restrictedTracker = null;
        var peers = new Dictionary<string, I2pTorrentTracker.Peer>(StringComparer.Ordinal);
        var offeredDht = new Dictionary<string, I2pDhtWire.Contact>(StringComparer.Ordinal);
        var queriedDht = new HashSet<string>(StringComparer.Ordinal);
        I2pDhtWire.Contact[] pendingDht = [];
        int dhtRounds = 0, dhtQueries = 0, dhtPackets = 0, dhtReplies = 0, dhtPeers = 0;
        II2pDownloadSession? session = null;
        I2pPeerExchange? exchange = null;
        string detail = "The I2P trackers have not reported reachable peers.";
        long written = 0, downloaded = 0, payload = 1;
        bool needsDownload = false, verifiedSelection = false;
        using var refreshStop = CancellationTokenSource.CreateLinkedTokenSource(token);
        Task<I2pTrackerReply>? refresh = null;
        try
        {
            if (metadata is null)
            {
                using var lookup = CancellationTokenSource.CreateLinkedTokenSource(token);
                lookup.CancelAfter(TimeSpan.FromMinutes(8));
                var tried = new HashSet<string>(StringComparer.Ordinal);
                while (metadata is null)
                {
                    var choices = peers.Values.Where(peer => !tried.Contains(peer.Label)).Take(2).ToArray();
                    if (choices.Length == 0)
                    {
                        await DiscoverPeers(1, peers.Count + 1, lookup.Token, stalled: restrictedTracker is not null);
                        choices = peers.Values.Where(peer => !tried.Contains(peer.Label)).Take(2).ToArray();
                    }
                    if (choices.Length == 0)
                    {
                        throw tried.Count == 0 ? new IOException(detail) : new MagnetMetadataUnavailable();
                    }
                    try
                    {
                        metadata = await ReadPeerMetadata(choices, magnet!, (address, ct) => Connect(address, extended: true, ct),
                            TimeSpan.FromSeconds(130), lookup.Token, metainfoReceived, "i2p-peer", address => address.Label,
                            observations.Metainfo, allowPrivate: trackers.Length > 0);
                    }
                    catch (MagnetMetadataUnavailable)
                    { tried.UnionWith(choices.Select(peer => peer.Label)); }
                }
            }
            payload = metadata.Files.Where(file => !file.Padding).Sum(file => file.Size);
            await SaveSelected(metadata);
            verifiedSelection = true;
            return metadata.Name;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && metadata is null)
        { throw new IOException(I18n.Diagnostic("The time limit for retrieving the I2P magnet metadata has been reached.", "1a6f808b16bb")); }
        finally
        {
            await refreshStop.CancelAsync();
            if (refresh is not null)
            {
                try { ApplyTrackerReply(await refresh); }
                catch (OperationCanceledException) when (refreshStop.IsCancellationRequested) { }
            }
            bool completed = needsDownload && verifiedSelection && Left() == 0;
            await Task.WhenAll(registrations.Where(entry => !entry.Retired && entry.StartedWithLeft is not null).Select(async entry =>
            {
                if (completed && entry.StartedWithLeft > 0) await NotifyTracker(entry, "completed", token);
                await NotifyTracker(entry, "stopped", token);
            }));
        }

        long Left() => Math.Max(0, payload - written);

        async Task NotifyTracker(I2pTrackerRegistration entry, string phase, CancellationToken ct)
        {
            Func<CancellationToken, Task<I2pTorrentTracker.Response>>? announce = session is { Ready: true } active
                ? requestToken => active.AnnounceDownload(entry.Address, hash, id, Left(), downloaded, phase, requestToken)
                : null;
            if (await NotifyI2pTracker(entry.Address, phase, entry.ServerRetryAt, announce, observations.Tracker, ct) is { } retry)
                entry.ServerRetryAt = retry;
        }

        async Task<bool> DiscoverPeers(long left, int wanted, CancellationToken ct, bool stalled = false)
        {
            if (session is not { Ready: true })
            {
                if (session is not null) throw new IOException(I18n.Diagnostic("The local I2P torrent session was terminated.", "a76d0619183e"));
                session = await openSession(ct);
                observations.I2pTransport?.Invoke(new(session.Version, session.SamPort, session.SamUdpPort,
                    session.DhtState, DateTimeOffset.UtcNow));
            }
            await FinishRefresh(wait: true);
            bool restricted = metadata is null or { Private: true };
            bool switched = false;
            if (restricted && restrictedTracker is { } previous)
            {
                if (!stalled) return false;
                int known = peers.Count;
                if (previous.Due && await AnnounceTracker(previous, left, ct) && peers.Count > known) return false;
                if (!registrations.Any(entry => entry != previous && entry.Due)) return false;
                await RetireTracker(previous, ct);
                peers.Clear();
                wanted = 1;
                switched = true;
            }
            foreach (var entry in registrations.Where(entry => entry.Due))
            {
                ct.ThrowIfCancellationRequested();
                if (!await AnnounceTracker(entry, left, ct)) continue;
                if (restricted)
                {
                    restrictedTracker = entry;
                    if (peers.Count != 0 || !registrations.Any(other => other != entry && other.Due)) break;
                    await RetireTracker(entry, ct);
                }
                else if (peers.Count >= wanted) break;
            }
            if (peers.Count == 0 || stalled && peers.Count < wanted) await DiscoverDht(ct);
            return switched;
        }

        async Task RetireTracker(I2pTrackerRegistration entry, CancellationToken ct)
        {
            await NotifyTracker(entry, "stopped", ct);
            entry.Retired = true;
            restrictedTracker = null;
        }

        async Task<bool> AnnounceTracker(I2pTrackerRegistration entry, long left, CancellationToken ct) =>
            ApplyTrackerReply(await RequestTrackerPeers(entry, left, ct));

        async Task FinishRefresh(bool wait)
        {
            if (refresh is not { } pending || !wait && !pending.IsCompleted) return;
            refresh = null;
            ApplyTrackerReply(await pending);
        }

        async Task RefreshOnProgress()
        {
            await FinishRefresh(wait: false);
            if (refresh is not null || session is not { Ready: true } || Left() == 0) return;
            var due = restrictedTracker is { } current && metadata?.Private == true
                ? (current.Due ? current : null)
                : registrations.Where(entry => entry.StartedWithLeft is not null && entry.Due)
                    .MinBy(entry => entry.NextAnnounce);
            if (due is not null) refresh = RequestTrackerPeers(due, Left(), refreshStop.Token);
        }

        async Task<I2pTrackerReply> RequestTrackerPeers(I2pTrackerRegistration entry, long left, CancellationToken ct)
        {
            string phase = entry.StartedWithLeft is null ? "started" : "update";
            var clock = Stopwatch.StartNew();
            I2pTorrentTracker.Response? reply = null;
            string code;
            try
            {
                reply = await session!.AnnounceDownload(entry.Address, hash, id, left, downloaded,
                    phase == "update" ? "" : phase, ct);
                code = reply.Accepted ? "accepted" : "rejected";
            }
            catch (I2pTorrentTracker.HttpFailure error) when (!ct.IsCancellationRequested)
            {
                return new(entry, phase, left, null, error.RetryAt is null ? "http-error" : "retry-after", clock.Elapsed, error.Status, error.RetryAt);
            }
            catch (Exception error) when (!ct.IsCancellationRequested && IsNetwork(error))
            {
                code = error is OperationCanceledException ? "timeout" : "failed";
            }
            return new(entry, phase, left, reply, code, clock.Elapsed);
        }

        bool ApplyTrackerReply(I2pTrackerReply outcome)
        {
            var (entry, phase, left, reply, code, duration, httpStatus, serverRetryAt) = outcome;
            detail = reply?.Detail ?? (httpStatus is int status ? $"I2P Tracker reports HTTP {status}." :
                "An I2P tracker was unreachable or provided faulty data.");
            bool accepted = reply is { Accepted: true };
            entry.ServerRetryAt = serverRetryAt;
            entry.Schedule(accepted ? I2pTorrentTracker.AnnounceInterval(reply!.Interval) : TimeSpan.FromMinutes(3), serverRetryAt);
            if (accepted)
            {
                entry.StartedWithLeft ??= left;
                foreach (var peer in reply!.Peers)
                    if (peers.Count < 256) peers.TryAdd(peer.Label, peer);
            }
            observations.Tracker(new(entry.Address, true, accepted ? reply!.Peers.Length : null, duration, detail)
            { AnnounceEvent = phase, AnnounceCode = code, NextAnnounce = entry.NextAnnounce, HttpStatus = httpStatus, ServerRetryAt = serverRetryAt });
            return accepted;
        }

        async Task DiscoverDht(CancellationToken ct)
        {
            // A magnet with a tracker uses that tracker until its privacy flag has been verified.
            if (metadata?.Private == true)
            {
                ReportDht("private", "Private I2P torrents use only their trackers.");
                return;
            }
            if (metadata is null && trackers.Length > 0)
            {
                ReportDht("awaiting-metadata", "The Magnet search uses the registered trackers until the metadata is checked.");
                return;
            }
            if (sources?.Dht == false)
            {
                const string disabled = "I2P-DHT is disabled for this imported torrent.";
                if (trackers.Length == 0) detail = disabled;
                ReportDht("disabled-for-torrent", disabled);
                return;
            }
            if (session?.Dht is not { Ready: true } dht)
            {
                string unavailable = dhtEnabled
                    ? "I2P-DHT requires local SAM 3,3 datagrams."
                    : "I2P-DHT is disabled in the settings.";
                if (trackers.Length == 0) detail = unavailable;
                ReportDht(dhtEnabled ? "datagrams-unavailable" : "disabled", unavailable);
                return;
            }
            I2pDhtWire.Contact[] newContacts;
            lock (offeredDht) newContacts = offeredDht.Values.Where(contact =>
                !queriedDht.Contains(I2pDhtWire.ContactKey(contact))).Take(16).ToArray();
            if (dhtRounds >= 3)
            {
                ReportDht("round-limit", "The limit of three DHT search rounds has been reached.");
                return;
            }
            var knownPeers = Candidates().Select(peer => peer.Label).ToHashSet(StringComparer.Ordinal);
            var result = await dht.Lookup(hash, newContacts.Concat(pendingDht), queriedDht, knownPeers, ct);
            pendingDht = result.Remaining;
            if (result.Queried > 0) dhtRounds++;
            dhtQueries += result.Queried;
            dhtPackets += result.Sent;
            dhtReplies += result.Answered;
            int before = peers.Count;
            foreach (string address in result.Peers)
                if (peers.Count < 256 && address != session.LocalHash)
                    peers.TryAdd(address, new(address, address, "I2P-DHT"));
            int added = peers.Count - before;
            dhtPeers += added;
            detail = dhtQueries == 0 ? "I2P-DHT requires a start node or a connected I2P peer with DHT." :
                result.Queried == 0 ? "The already known I2P-DHT contacts were queried." :
                result.Answered == 0 ? "The most recently requested I2P-DHT contacts did not provide a valid response." :
                $"{added} new peers from I2P-DHT.";
            ReportDht(dhtQueries == 0 ? "no-bootstrap" : result.Queried == 0 ? "no-new-contacts" :
                result.Answered == 0 ? "no-replies" : "answered", detail);
        }

        void ReportDht(string code, string message) =>
            observations.I2pDht?.Invoke(new(dhtQueries, dhtReplies, dhtPeers, message)
            { Code = code, Rounds = dhtRounds, QueryPackets = dhtPackets, RemainingContacts = pendingDht.Length });

        async Task<Peer> Connect(I2pTorrentTracker.Peer address, bool extended, CancellationToken ct)
        {
            var started = DateTimeOffset.UtcNow;
            var elapsed = Stopwatch.StartNew();
            string phase = "sam-connect";
            string outcome = "failed";
            try
            {
                var current = session!;
                var stream = await current.Connect(address.Destination, 0, ct);
                phase = "bittorrent-handshake";
                using var handshake = CancellationTokenSource.CreateLinkedTokenSource(ct);
                handshake.CancelAfter(TimeSpan.FromSeconds(45));
                bool extensionsAllowed = !extended && metadata is { Private: false };
                var dht = extensionsAllowed && sources?.Dht != false && current.Dht is { Ready: true } datagrams ? datagrams : null;
                var pex = extensionsAllowed ? exchange : null;
                I2pPeerExtensions? extensions = dht is not null || pex is not null
                    ? new(dht, port =>
                    {
                        if (I2pDhtWire.Destination(address.Destination, port) is not { } contact) return;
                        lock (offeredDht)
                            if (offeredDht.Count < 40) offeredDht.TryAdd(I2pDhtWire.ContactKey(contact), contact);
                    }, pex, address.Label) : null;
                var peer = await Peer.ExchangeHandshake(stream, null, hash, id, extended, handshake.Token, null,
                    report => peerConnection(address.Label, report with { Discovery = address.Discovery }), extensions);
                outcome = "handshake";
                return peer;
            }
            catch (OperationCanceledException)
            {
                outcome = ct.IsCancellationRequested ? "cancelled" : "timed-out";
                throw;
            }
            finally
            {
                observations.I2pPeerAttempt?.Invoke(new(address.Label, address.Discovery, extended ? "metadata" : "payload",
                    phase, outcome, started, DateTimeOffset.UtcNow, elapsed.Elapsed));
            }
        }

        I2pTorrentTracker.Peer[] Candidates() => peers.Values.Concat(exchange?.Candidates() ?? [])
            .DistinctBy(item => item.Label, StringComparer.Ordinal).ToArray();

        async Task<Peer?> OpenCandidate(I2pTorrentTracker.Peer address, CancellationToken ct)
        {
            try { return await Connect(address, extended: false, ct); }
            catch (Exception error) when (IsNetwork(error)) { return null; }
        }

        async Task SaveSelected(Meta torrent)
        {
            var chosen = SelectFiles(torrent, selection);
            var ranges = chosen.Where(file => file.Entry.Size > 0).ToArray();
            var selectedBytes = ranges.Sum(file => file.Entry.Size);
            observations.PiecesKnown(torrent.PieceCount);
            discovered(FileList(torrent));
            bool existing = PrepareTorrentOutput(torrent, staging, chosen);
            await using var output = new TorrentFiles(staging, torrent.Multi, chosen.Select(file => file.Entry).ToArray());
            progress(0, selectedBytes);
            if (ranges.Length == 0)
            {
                await output.Complete(token);
                return;
            }

            byte[] buffer = new byte[torrent.PieceSize];
            int range = 0, piece = NextPiece(0);
            await Reuse();
            if (piece < torrent.PieceCount)
            {
                needsDownload = true;
                int initial = Math.Min(peerLimit, 8);
                if (peers.Count < initial) await DiscoverPeers(Left(), initial, token);
                if (!torrent.Private && sources?.PeerExchange != false && peerExchange && session is not null)
                    exchange = new(session.LocalHash, observations.I2pPex);
                var failures = new Dictionary<string, int>(StringComparer.Ordinal);
                int attemptsWithoutProgress = 0;
                int attemptLimit = Math.Clamp(peerLimit * 3, 12, 72);
                while (piece < torrent.PieceCount)
                {
                    int before = piece;
                    await FinishRefresh(wait: false);
                    var known = Candidates();
                    var available = known.Where(item => failures.GetValueOrDefault(item.Label) < 2)
                        .OrderBy(item => failures.GetValueOrDefault(item.Label)).Take(Math.Min(Math.Min(peerLimit, 24), attemptLimit - attemptsWithoutProgress)).ToArray();
                    using var prefetchStop = CancellationTokenSource.CreateLinkedTokenSource(token);
                    Task<Peer?>? prefetch = null;
                    try
                    {
                        for (int index = 0; index < available.Length && piece < torrent.PieceCount; index++)
                        {
                            var address = available[index];
                            int entered = piece;
                            bool writing = false;
                            try
                            {
                                var pending = prefetch;
                                prefetch = null;
                                await using var peer = pending is not null ? await pending : await OpenCandidate(address, token);
                                token.ThrowIfCancellationRequested();
                                if (peer is not null)
                                {
                                    if (exchange is not null && peerLimit >= 2 && index + 1 < available.Length)
                                        prefetch = OpenCandidate(available[index + 1], prefetchStop.Token);
                                    using var interested = CancellationTokenSource.CreateLinkedTokenSource(token);
                                    interested.CancelAfter(TimeSpan.FromSeconds(30));
                                    await peer.Send([2], interested.Token);
                                    while (piece < torrent.PieceCount && peer.HasPiece(piece) != false)
                                    {
                                        int length = PieceLength();
                                        await peer.Download(piece, buffer.AsMemory(0, length), token, pacer, requestWindow,
                                            networkIdle: TimeSpan.FromSeconds(90));
                                        downloaded += length;
                                        if (!VerifyPiece(torrent, piece, buffer.AsSpan(0, length)))
                                        {
                                            observations.PeerPieceRejected?.Invoke(new(piece, true, length, address.Label));
                                            throw new IOException(I18n.Diagnostic("The piece checksum of the I2P peer is not correct.", "2a74350eac70"));
                                        }
                                        writing = true;
                                        await Commit(length, address.Label, reuse: false);
                                        await Reuse();
                                        writing = false;
                                    }
                                }
                            }
                            catch (Exception error) when (!writing && !token.IsCancellationRequested && IsNetwork(error)) { }
                            if (piece != entered)
                            {
                                failures.Clear();
                                attemptsWithoutProgress = 0;
                            }
                            failures[address.Label] = failures.GetValueOrDefault(address.Label) + 1;
                            attemptsWithoutProgress++;
                        }
                    }
                    finally
                    {
                        await prefetchStop.CancelAsync();
                        if (prefetch is not null && await prefetch is { } extra) await extra.DisposeAsync();
                    }
                    if (piece > before) continue;
                    if (attemptsWithoutProgress >= attemptLimit)
                        throw new IOException(I18n.Diagnostic("The I2P peers did not deliver a suitable piece within the test limit.", "37bf3ce1bc71"));
                    if (Candidates().Any(item => failures.GetValueOrDefault(item.Label) < 2)) continue;
                    var previous = known.Select(item => item.Label).ToHashSet(StringComparer.Ordinal);
                    bool switched = await DiscoverPeers(Left(), peers.Count + 1, token, stalled: true);
                    if (switched && Candidates().Length > 0) { failures.Clear(); continue; }
                    if (!Candidates().Any(item => !previous.Contains(item.Label)))
                        throw new IOException(previous.Count == 0 ? detail : I18n.Diagnostic("The reported I2P peers did not deliver a matching piece.", "aa4fbb47f8d2"));
                }
            }
            await output.Complete(token);

            int NextPiece(int next) => range == ranges.Length ? torrent.PieceCount :
                Math.Max(next, (int)(ranges[range].Start / torrent.PieceSize));

            int PieceLength() => torrent.PiecesV2?[piece].Length ??
                (int)Math.Min(buffer.Length, torrent.Length - (long)piece * torrent.PieceSize);

            async Task Reuse()
            {
                while (existing && piece < torrent.PieceCount &&
                    await TryReadResumePiece(torrent, staging, ranges, piece, buffer, token, observations.LocalPieceRejected))
                    await Commit(PieceLength(), LocalPieceSource, reuse: true);
            }

            async Task Commit(int length, string source, bool reuse)
            {
                long offset = (long)piece * torrent.PieceSize;
                long end = offset + length;
                while (range < ranges.Length && ranges[range].Start < end)
                {
                    var current = ranges[range];
                    int start = (int)(Math.Max(current.Start, offset) - offset);
                    int amount = (int)(Math.Min(current.End, end) - offset - start);
                    await output.Write(buffer.AsMemory(start, amount), token, reuse);
                    written += amount;
                    fileProgress(current.Entry.Name, amount, source);
                    if (current.End > end) break;
                    range++;
                }
                observations.Piece(new(piece, length, true, source, null, false));
                piece = NextPiece(piece + 1);
                progress(written, selectedBytes);
                if (!reuse && piece < torrent.PieceCount) await RefreshOnProgress();
            }
        }
    }

    internal static async Task<DateTimeOffset?> NotifyI2pTracker(Uri tracker, string phase, DateTimeOffset? retryAt,
        Func<CancellationToken, Task<I2pTorrentTracker.Response>>? announce, Action<TrackerSample> observe, CancellationToken token)
    {
        if (token.IsCancellationRequested || announce is null)
        {
            observe(new(tracker, true, null, TimeSpan.Zero, "The tracker event was not sent.")
            {
                AnnounceEvent = phase,
                AnnounceCode = token.IsCancellationRequested ? "cancelled-before-send" : "route-unavailable",
                Attempted = false
            });
            return null;
        }
        if (I2pTorrentTracker.RetryPending(retryAt, DateTimeOffset.UtcNow))
        {
            observe(new(tracker, true, null, TimeSpan.Zero, "The waiting time of the I2P tracker is still running.")
            { AnnounceEvent = phase, AnnounceCode = "retry-after-pending", ServerRetryAt = retryAt, Attempted = false });
            return null;
        }
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(4));
        var clock = Stopwatch.StartNew();
        try
        {
            var result = await announce(deadline.Token);
            observe(new(tracker, true, null, clock.Elapsed, result.Accepted ? "Announced" : result.Detail)
            { AnnounceEvent = phase, AnnounceCode = result.Accepted ? "accepted" : "rejected" });
            return null;
        }
        catch (Exception error) when (IsNetwork(error))
        {
            var http = error as I2pTorrentTracker.HttpFailure;
            observe(new(tracker, true, null, clock.Elapsed, "I2P Tracker did not confirm the event.")
            {
                AnnounceEvent = phase, AnnounceCode = token.IsCancellationRequested ? "cancelled" :
                    http is not null ? http.RetryAt is null ? "http-error" : "retry-after" :
                    error is OperationCanceledException ? "timeout" : "failed",
                HttpStatus = http?.Status, ServerRetryAt = http?.RetryAt
            });
            return http?.RetryAt;
        }
    }
}
