using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

internal static partial class Torrent
{
    private static readonly TimeSpan ParallelPeerIdle = TimeSpan.FromSeconds(12);

    private static async Task SaveParallel(Meta meta, FileRange[] files, Transport primary, List<IPEndPoint> primaryPeers,
        Func<CancellationToken, Task<(Transport Transport, TorrentDiscoveryPolicy Policy)?>> openSecondary,
        TorrentDiscoveryPolicy primaryPolicy, Uri[] trackers, string staging,
        Action<long, long> progress, CancellationToken token, DownloadPacer? pacer, int peerLimit, int window,
        TrackerSession? trackerSession, byte[] primaryId, Action<bool, int>? pieceTransferred, Func<int>? uploadLimit,
        Action<string, int, bool, string>? fileProgress, Action<IPEndPoint, bool, PeerConnection>? peerConnection, DownloadPacer? uploadPacer,
        Observations? observations)
    {
        var pending = new SortedSet<int>();
        var verified = uploadLimit is not null ? new HashSet<int>() : null;
        var publicationOrder = uploadLimit is not null ? new List<int>() : null;
        var activeFiles = files.Where(file => file.Entry.Size > 0).ToArray();
        foreach (var file in activeFiles)
            for (int index = (int)(file.Start / meta.PieceSize), last = (int)((file.End - 1) / meta.PieceSize);
                index <= last && index < meta.PieceCount; index++) pending.Add(index);
        var sync = new object();
        long total = files.Sum(file => file.Entry.Size), complete = 0;
        var paths = files.ToDictionary(file => file, file => meta.Multi ? Path.Combine(staging, file.Entry.Name) : staging);
        bool existing = PrepareTorrentOutput(meta, staging, files);
        progress(0, total);
        using var writer = new SemaphoreSlim(1);
        if (existing)
        {
            var buffer = new byte[meta.PieceSize];
            foreach (int index in pending.ToArray())
            {
                token.ThrowIfCancellationRequested();
                if (!await TryReadResumePiece(meta, staging, activeFiles, index, buffer, token, observations?.LocalPieceRejected)) continue;
                await WritePiece(index, buffer.AsMemory(0, Length(index)), true, LocalPieceSource, reuse: true);
                pending.Remove(index);
                verified?.Add(index);
                publicationOrder?.Add(index);
            }
        }
        foreach (var file in files)
        {
            token.ThrowIfCancellationRequested();
            var path = paths[file];
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var output = new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
            output.SetLength(file.Entry.Size);
        }
        if(primaryPolicy.Donor is {} donor && donor.Size==meta.Length && meta.Files.Length==1 && !meta.Private)
        {
            await using var input=await donor.Open(token);
            if(input!=null)
            {
                var buffer=new byte[meta.PieceSize];
                foreach(int index in pending.ToArray())
                {
                    token.ThrowIfCancellationRequested();
                    long from=(long)index*meta.PieceSize;
                    int size=Length(index);
                    if(from+size>(donor.News?.Available??input.Length) || !donor.Current())break;
                    var piece=buffer.AsMemory(0,size);
                    try{input.Position=from;await input.ReadExactlyAsync(piece,token);}
                    catch(IOException){break;}
                    if(!VerifyPiece(meta,index,piece.Span) || !donor.Current())continue;
                    await WritePiece(index,piece,true,LocalPieceSource);
                    pending.Remove(index);
                    verified?.Add(index);
                    publicationOrder?.Add(index);
                }
            }
        }
        if (pending.Count == 0) return;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var scarcity = new PieceAvailability(meta.PieceCount);
        var reservations = new PieceReservations(pending, sync, stop, observations?.Attempt);
        using var upload = new DownloadPacer(uploadPacer);
        byte[] secondaryId = RandomNumberGenerator.GetBytes(20);
        "-MT0100-"u8.CopyTo(secondaryId);
        var exchange = new PeerExchangeCandidates(peerLimit);
        Transport? secondary = null;

        await Task.WhenAll(Worker(primary, primaryPolicy, primaryPeers, primaryId, true), DiscoverSecondary(), DirectWorker());
        if (secondary is null && pending.Count > 0 && primaryPeers.Count > 0)
            await Worker(primary, primaryPolicy, primaryPeers, primaryId, true);
        if (pending.Count > 0 && (meta.WebSeeds is { Length: > 0 } || meta.HttpSeeds is { Length: > 0 }))
        {
            var selected = files.Select(file => file.Entry).ToHashSet();
            var firstMirror = new WebSeedReader(primary.Client, meta, selected, pacer, readAhead: secondary is null, onFailure: observations?.WebSeedFailed);
            var missing = pending.ToArray();
            if (secondary is null)
                await ReadMirrors(firstMirror, missing, true);
            else
            {
                using var fallbackBudget = pacer?.ForSource(secondary: true);
                var secondMirror = new WebSeedReader(secondary.Client, meta, selected, fallbackBudget, readAhead: false, primary: false,
                    onFailure: observations?.WebSeedFailed);
                int midpoint = (missing.Length + 1) / 2;
                var failed = await Task.WhenAll(ReadMirrors(firstMirror, missing.AsMemory(0, midpoint), true),
                    ReadMirrors(secondMirror, missing.AsMemory(midpoint), false));
                await Task.WhenAll(ReadMirrors(firstMirror, failed[1], true), ReadMirrors(secondMirror, failed[0], false));
            }
        }
        if (secondary is null && pending.Count > 0 && primaryPolicy.Dht && primary.SupportsTrackerUdp)
        {
            var extra = await SearchDht(primary, meta.InfoHash, meta.Bootstrap, token, primaryPolicy.ObserveDht, primaryPolicy.DhtContacts);
            await Worker(primary, primaryPolicy, extra.Except(primaryPeers), primaryId, true);
        }
        token.ThrowIfCancellationRequested();
        if (pending.Count > 0)
            throw new IOException(secondary is null
                ? "The main route could not load all torrent pieces."
                : "Both app routes together could not load all torrent pieces.");

        async Task<int[]> ReadMirrors(WebSeedReader reader, ReadOnlyMemory<int> indices, bool primaryRoute)
        {
            if (indices.IsEmpty) return [];
            var buffer = new byte[meta.PieceSize];
            List<int> failed = [];
            for (int i = 0; i < indices.Length; i++)
            {
                int index = indices.Span[i];
                int length = Length(index);
                if (!reader.Available || await reader.ReadVerified(index, buffer.AsMemory(0, length), token) is not { } mirror)
                {
                    failed.Add(index);
                    continue;
                }
                await WritePiece(index, buffer.AsMemory(0, length), primaryRoute, SourceLabel(mirror.Address),
                    webSeed: mirror.Address, httpSeed: mirror.Pieces);
                lock (sync) pending.Remove(index);
                pieceTransferred?.Invoke(primaryRoute, length);
            }
            return failed.ToArray();
        }

        void Publish(int index)
        {
            verified?.Add(index);
            publicationOrder?.Add(index);
        }

        async Task DirectWorker()
        {
            if (primaryPolicy.Direct is not {} source || meta.Private) return;
            using var https = pacer?.ForSource("https");
            var reader = new DirectReader(primary.Client, meta, source, https);
            var buffer = new byte[meta.PieceSize];
            string endpoint = SourceLabel(source.Address);
            try
            {
                while (!stop.IsCancellationRequested && source.StillAllowed())
                {
                    using var lease = await reservations.Take(i => reader.Covers(i, Length(i)), true, endpoint, source.Address);
                    if (lease == null) return;
                    int index = lease.Index;
                    try
                    {
                        int size = Length(index);
                        var piece = buffer.AsMemory(0, size);
                        try
                        {
                            if (!await reader.Read(index, piece, lease.Source.Token, lease.Progress))
                            {
                                lease.Outcome = "hash-mismatch";
                                observations?.WebSeedFailed(new(source.Address, true, false, index, true, size));
                                return;
                            }
                        }
                        catch (Exception error) when (IsNetwork(error) || error is OperationCanceledException)
                        {
                            if (lease.Superseded) continue;
                            if (!stop.IsCancellationRequested)
                                observations?.WebSeedFailed(new(source.Address, true, false, index, false, lease.Received));
                            return;
                        }
                        if (!source.StillAllowed()) return;
                        if (await reservations.Commit(lease,
                            () => WritePiece(index, piece, true, endpoint, webSeed: source.Address), () => Publish(index)))
                            pieceTransferred?.Invoke(true, size);
                    }
                    finally { reservations.Release(lease); }
                }
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested && stop.IsCancellationRequested) { }
        }

        async Task DiscoverSecondary()
        {
            (Transport Transport, TorrentDiscoveryPolicy Policy)? opened;
            try
            {
                stop.Token.ThrowIfCancellationRequested();
                opened = await openSecondary(stop.Token);
            }
            catch (Exception error) when (!token.IsCancellationRequested && IsNetwork(error)) { return; }

            if (opened is not { Transport.SupportsPeerTcp: true } additional || stop.IsCancellationRequested) return;
            var policy = additional.Policy;
            var route = secondary = additional.Transport;
            List<IPEndPoint> peers = [];
            try
            {
                var allowedTrackers = policy.Trackers ? trackers.Where(uri => uri.Scheme != "udp" || policy.Udp).ToArray() : [];
                peers = await FindPeers(route, allowedTrackers,
                    meta.InfoHash, secondaryId, meta.Length, stop.Token, policy.Dht, meta.Bootstrap, policy.ObserveDht, policy.DhtContacts,
                    observeTracker: observations?.Tracker, primary: false);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested && stop.IsCancellationRequested) { return; }
            await Worker(route, policy, peers.Concat(primaryPeers).Distinct(), secondaryId, false);
        }

        async Task Worker(Transport route, TorrentDiscoveryPolicy policy, IEnumerable<IPEndPoint> initial, byte[] id, bool allowAnnounced)
        {
            using var routePacer = pacer?.ForSource(secondary: !allowAnnounced);
            using var routeUpload = upload.ForSource(secondary: !allowAnnounced);
            var peerExchange = policy.PeerExchange ? exchange : null;
            var peerIdle = route.TorrentFixtureIdle ?? ParallelPeerIdle;
            var buffer = new byte[meta.PieceSize];
            var peers = new Queue<(IPEndPoint Address, bool Announced)>(initial.Take(peerLimit).Select(address => (address, false)));
            var seen = new HashSet<IPEndPoint>();
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    if (allowAnnounced && trackerSession is not null)
                        while (trackerSession.NewPeers.TryDequeue(out var extra))
                            if (!seen.Contains(extra)) { peers.Enqueue((extra, true)); trackerSession.AcceptedNewPeer(); }
                    if (peerExchange is not null)
                        foreach (var endpoint in peerExchange.Collect())
                            if (!seen.Contains(endpoint) && peers.Count < peerLimit * 2) peers.Enqueue((endpoint, false));
                    if (!peers.TryDequeue(out var entry)) return;
                    if (!seen.Add(entry.Address)) continue;
                    try
                    {
                        await using var peer = await Peer.Connect(route, entry.Address, meta.InfoHash, id, false, stop.Token,
                            peerExchange, peerConnection is null ? null : info => peerConnection(entry.Address, allowAnnounced, info), policy.Utp);
                        using var supply = routePacer?.Smart == true || routeUpload.Smart ? scarcity.Join() : null;
                        peer.Availability = supply;
                        int advertised = 0;
                        bool interested = false, unchoked = false;
                        byte[]? sharedBuffer = null;
                        int bufferedPiece = -1, bufferedLength = 0;
                        if (publicationOrder is not null) peer.OnMessage = HandleUpload;
                        await PublishPieces(stop.Token);
                        if (entry.Announced) trackerSession?.ConnectedNewPeer();
                        await peer.Send([2], stop.Token);
                        await peer.WaitForUnchoke(stop.Token, peerIdle);
                        while (!stop.IsCancellationRequested)
                        {
                            using var lease = await reservations.Take(i => peer.HasPiece(i) != false,
                                allowAnnounced, entry.Address.ToString(), null);
                            if (lease == null) break;
                            int claimed = lease.Index;
                            int length = Length(claimed);
                            try
                            {
                                await PublishPieces(lease.Source.Token);
                                routePacer?.Availability(scarcity.Sources(claimed));
                                await peer.Download(claimed, buffer.AsMemory(0, length), lease.Source.Token, routePacer,
                                    window, peerIdle, lease.Progress);
                                if (!VerifyPiece(meta, claimed, buffer.AsSpan(0, length)))
                                {
                                    lease.Outcome = "hash-mismatch";
                                    observations?.PeerPieceRejected?.Invoke(new(claimed, allowAnnounced, length, entry.Address.ToString()));
                                    throw new IOException(I18n.Diagnostic("The unit checksum is not correct.", "e296e91dbb2c"));
                                }
                                if (await reservations.Commit(lease,
                                    () => WritePiece(claimed, buffer.AsMemory(0, length), allowAnnounced, entry.Address.ToString()),
                                    () => Publish(claimed)))
                                {
                                    if (entry.Announced) trackerSession?.VerifiedNewPeerBytes(length);
                                    pieceTransferred?.Invoke(allowAnnounced, length);
                                }
                            }
                            catch (Exception error) when (lease.Superseded && (IsNetwork(error) || error is OperationCanceledException))
                            {
                                // Do not let late frames for interrupted requests pollute another piece.
                                break;
                            }
                            finally { reservations.Release(lease); }
                        }

                        async Task PublishPieces(CancellationToken ct)
                        {
                            if (publicationOrder is null || uploadLimit!() == 0) return;
                            int[] additions;
                            lock (sync)
                            {
                                if (advertised == publicationOrder.Count) return;
                                additions = publicationOrder.GetRange(advertised, publicationOrder.Count - advertised).ToArray();
                                advertised += additions.Length;
                            }
                            foreach (int index in additions)
                            {
                                var message = new byte[5];
                                message[0] = 4;
                                BinaryPrimitives.WriteInt32BigEndian(message.AsSpan(1), index);
                                await peer.Send(message, ct);
                            }
                        }

                        async Task HandleUpload(byte[] frame, CancellationToken ct)
                        {
                            if (frame is [2]) interested = true;
                            else if (frame is [3]) interested = false;
                            int limit = uploadLimit!();
                            if (limit == 0)
                            {
                                if (unchoked) { await peer.Send([0], ct); unchoked = false; }
                                return;
                            }
                            await PublishPieces(ct);
                            if (interested && !unchoked) { await peer.Send([1], ct); unchoked = true; }
                            if (interested && frame.Length == 13 && frame[0] == 6)
                            {
                                int index = BinaryPrimitives.ReadInt32BigEndian(frame.AsSpan(1));
                                int offset = BinaryPrimitives.ReadInt32BigEndian(frame.AsSpan(5));
                                int size = BinaryPrimitives.ReadInt32BigEndian(frame.AsSpan(9));
                                lock (sync)
                                    if (!verified!.Contains(index)) return;
                                if (offset < 0 || size is <= 0 or > Block || offset > Length(index) - size) return;
                                if (bufferedPiece != index)
                                {
                                    sharedBuffer ??= new byte[meta.PieceSize];
                                    await writer.WaitAsync(ct);
                                    try { bufferedLength = await ReadStoredPiece(meta, staging, activeFiles, index, sharedBuffer, ct); }
                                    finally { writer.Release(); }
                                    bufferedPiece = index;
                                }
                                if (offset > bufferedLength - size) return;
                                byte[] block = [7, .. frame.AsSpan(1, 8), .. sharedBuffer!.AsSpan(offset, size)];
                                upload.Set(limit);
                                routeUpload.Availability(scarcity.Sources(index, local: true));
                                await routeUpload.Pace(size, ct);
                                if (uploadLimit() > 0) await peer.Send(block, ct);
                            }
                        }
                    }
                    catch (Exception error) when (!token.IsCancellationRequested && IsNetwork(error) &&
                        (!stop.IsCancellationRequested || error is OperationCanceledException)) { }
                }
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested && stop.IsCancellationRequested) { }
        }

        int Length(int index) => meta.PiecesV2?[index].Length ??
            (int)Math.Min(meta.PieceSize, meta.Length - (long)index * meta.PieceSize);

        async Task WritePiece(int index, ReadOnlyMemory<byte> data, bool primaryRoute, string peer, bool reuse = false, Uri? webSeed = null, bool httpSeed = false)
        {
            await writer.WaitAsync(token);
            try
            {
                long offset = (long)index * meta.PieceSize, end = offset + data.Length;
                int low = 0, high = activeFiles.Length;
                while (low < high)
                {
                    int middle = (low + high) / 2;
                    if (activeFiles[middle].End <= offset) low = middle + 1;
                    else high = middle;
                }
                for (int i = low; i < activeFiles.Length && activeFiles[i].Start < end; i++)
                {
                    var file = activeFiles[i];
                    long start = Math.Max(file.Start, offset);
                    int count = (int)(Math.Min(file.End, end) - start);
                    if (!reuse)
                    {
                        using var handle = File.OpenHandle(paths[file], FileMode.Open, FileAccess.Write, FileShare.None, FileOptions.Asynchronous);
                        await RandomAccess.WriteAsync(handle, data.Slice((int)(start - offset), count), start - file.Start, token);
                    }
                    fileProgress?.Invoke(file.Entry.Name, count, primaryRoute, peer);
                    complete += count;
                }
                observations?.Piece(new(index, data.Length, primaryRoute, peer, webSeed, httpSeed));
                progress(complete, total);
            }
            finally { writer.Release(); }
        }
    }
}
