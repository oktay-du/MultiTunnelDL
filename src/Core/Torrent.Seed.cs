using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

internal static partial class Torrent
{
    internal sealed partial class SeedSource(byte[] raw, bool preferV2 = false)
    {
        private readonly Meta meta = Metainfo(raw, preferV2);
        private PieceAvailability? supply;
        private PieceAvailability Supply => LazyInitializer.EnsureInitialized(ref supply, () => new PieceAvailability(meta.PieceCount));
        private byte[] MetadataBytes => raw;
        public bool Public => !meta.Private && HasPublicTrackersOrNone(meta.Trackers);
        public long Length => meta.Length;
        public long PayloadLength => meta.Files.Where(file => !file.Padding).Sum(file => file.Size);
        internal string[] ReviewPaths(string root)=>meta.Files.Where(f=>!f.Padding && f.Size>0)
            .Select(f=>meta.Multi?Path.Combine(root,f.Name):root).ToArray();

        internal async Task Run(Transport route, IPAddress exit, string path, TorrentDiscoveryPolicy policy, int minutes, DownloadPacer upload,
            Action<string, int?> status, Action<int> uploaded, CancellationToken cancellation,
            CancellationToken uploadTargetReached = default, Action<int>? incomingConfirmed = null)
        {
            using var session = CancellationTokenSource.CreateLinkedTokenSource(cancellation, uploadTargetReached);
            var token = session.Token;
            if (!Public || Length == 0) throw new FormatException(I18n.Diagnostic("Seeding requires a full public torrent.", "7a0a103e5162"));
            var files = SelectFiles(meta, null).Where(file => file.Entry.Size > 0).ToArray();
            session.CancelAfter(TimeSpan.FromMinutes(minutes));

            var incoming = policy.IncomingPeers ? await OpenIncoming() : null;
            int port = incoming?.PublicEndPoint.Port ?? 0;
            var trackers = meta.Trackers.Where(UsableTracker).Distinct().Take(3).ToArray();
            if (trackers.Length == 0)
                trackers = (policy.AdditionalTrackers ?? []).Concat(policy.CandidateTrackers ?? [])
                    .Where(UsableTracker).Distinct().Take(3).ToArray();
            bool dht = policy.Dht && route.SupportsTrackerUdp;
            if (incoming is null && trackers.Length == 0 && !dht)
                throw new IOException(I18n.Diagnostic("This torrent requires a tracker, DHT or SOCKS5 input for seeding.", "0ddc705486ee"));
            status(port != 0 ? "Wait for incoming peer" : "Outbound seeding", port == 0 ? null : port);
            var id = RandomNumberGenerator.GetBytes(20);
            "-MT0100-"u8.CopyTo(id);
            var exchange = policy.PeerExchange ? new PeerExchangeCandidates(120) : null;
            long sent = 0;
            Action<int> count = bytes => { Interlocked.Add(ref sent, bytes); uploaded(bytes); };
            List<Uri> registered = [];
            using var portChanged = new SemaphoreSlim(0, 1);
            using var workers = new SemaphoreSlim(3);
            var connecting = new HashSet<IPEndPoint>();
            var accept = incoming is null ? Task.CompletedTask : AcceptIncoming(incoming);
            var discoverPeers = exchange is null ? Task.CompletedTask : DiscoverExchangedPeers(exchange);
            int announcedPort = 0;
            try
            {
                for (;;)
                {
                    List<IPEndPoint> peers = [];
                    var announcedAt = DateTimeOffset.UtcNow;
                    announcedPort = Volatile.Read(ref port);
                    foreach (var tracker in trackers)
                    {
                        try
                        {
                            bool started = !registered.Contains(tracker);
                            await RequestTracker(route, tracker, meta.InfoHash, id, 0, meta.Length, peers, token,
                                started, announcedPort, Interlocked.Read(ref sent));
                            if (started) registered.Add(tracker);
                        }
                        catch (Exception error) when (!token.IsCancellationRequested && IsNetwork(error)) { }
                    }
                    if (peers.Count == 0 && dht)
                        try
                        {
                            peers = await SearchDht(route, meta.InfoHash, meta.Bootstrap, token,
                                policy.ObserveDht, policy.DhtContacts);
                        }
                        catch (Exception error) when (!token.IsCancellationRequested && IsNetwork(error)) { }
                    var outgoing = Task.WhenAll(peers.Distinct().Where(peer => Engine.IsPublicTrackerAddress(peer.Address))
                        .Take(12).Select(ConnectOutgoing));
                    await outgoing;
                    await portChanged.WaitAsync(TimeSpan.FromMinutes(30), token);
                    var trackerCooldown = announcedAt.AddMinutes(1) - DateTimeOffset.UtcNow;
                    if (trackerCooldown > TimeSpan.Zero) await Task.Delay(trackerCooldown, token);
                }

            }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested && token.IsCancellationRequested) { }
            finally
            {
                session.Cancel();
                try { await accept; }
                catch (Exception error) when (IsNetwork(error) || error is ObjectDisposedException) { }
                try { await discoverPeers; }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                // A cancelled VPN path is left alone. Its tracker entry will expire normally.
                if (!cancellation.IsCancellationRequested)
                {
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                    deadline.CancelAfter(TimeSpan.FromSeconds(5));
                    foreach (var tracker in registered)
                        try { await RequestTracker(route, tracker, meta.InfoHash, id, 0, meta.Length, [], deadline.Token,
                                false, announcedPort, Interlocked.Read(ref sent), stopped: true); }
                        catch (Exception error) when (IsNetwork(error)) { }
                }
            }

            bool UsableTracker(Uri uri) => policy.Trackers && !Engine.IsOverlayHost(uri.IdnHost) &&
                (uri.Scheme != "udp" || policy.Udp && route.SupportsTrackerUdp);

            async Task ConnectOutgoing(IPEndPoint peer)
            {
                lock (connecting)
                    if (!connecting.Add(peer)) return;
                bool acquired = false;
                try
                {
                    await workers.WaitAsync(token);
                    acquired = true;
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                    deadline.CancelAfter(TimeSpan.FromSeconds(8));
                    await using var stream = await route.OpenPeer(peer, deadline.Token);
                    await UploadPeer(stream, path, files, id, false, upload, count, token, exchange, peer);
                }
                catch (Exception error) when (!token.IsCancellationRequested && IsNetwork(error)) { }
                finally
                {
                    lock (connecting) connecting.Remove(peer);
                    if (acquired) workers.Release();
                }
            }

            async Task DiscoverExchangedPeers(PeerExchangeCandidates candidates)
            {
                using var interval = new PeriodicTimer(TimeSpan.FromSeconds(20));
                while (await interval.WaitForNextTickAsync(token))
                    await Task.WhenAll(candidates.Collect(12).Select(ConnectOutgoing));
            }

            async Task<Transport.TorrentBinding?> OpenIncoming()
            {
                try
                {
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                    deadline.CancelAfter(TimeSpan.FromSeconds(8));
                    return await route.BindTorrentPeer(exit, deadline.Token);
                }
                catch (Exception error) when (!token.IsCancellationRequested && IsNetwork(error)) { }
                return null;
            }

            async Task AcceptIncoming(Transport.TorrentBinding? listener)
            {
                while (listener is not null)
                {
                    await using (listener)
                    {
                        try
                        {
                            var peer = await listener.AcceptPeer(token);
                            Volatile.Write(ref port, 0);
                            status("Checks incoming handshake", null);
                            await UploadPeer(listener.Stream, path, files, id, true, upload, count, token, exchange,
                                incomingAddress: peer.Address, onHandshake: () => incomingConfirmed?.Invoke(listener.PublicEndPoint.Port));
                        }
                        catch (Exception error) when (!token.IsCancellationRequested && IsNetwork(error)) { }
                    }
                    if (token.IsCancellationRequested) break;
                    listener = await OpenIncoming();
                    int next = listener?.PublicEndPoint.Port ?? 0;
                    Volatile.Write(ref port, next);
                    status(next != 0 ? "Wait for incoming peer" : "Outbound seeding", next == 0 ? null : next);
                    if (portChanged.CurrentCount == 0) portChanged.Release();
                }
            }
        }

        internal async Task Verify(string path, CancellationToken token, bool i2p = false, Action<int>? checkedPiece = null)
        {
            if (i2p)
            {
                ValidateI2pMetadata(MetadataBytes);
                if (Length == 0) throw new FormatException(I18n.Diagnostic("Seeding requires a full I2P torrent.", "8b6a9bf8ada7"));
            }
            else if (!Public || Length == 0) throw new FormatException(I18n.Diagnostic("Seeding requires a full public torrent.", "7a0a103e5162"));
            var files = SelectFiles(meta, null).Where(file => file.Entry.Size > 0).ToArray();
            if (i2p) _ = LocalShareFiles.ValidatePath(path);
            else CheckPath(path);
            var buffer = new byte[meta.PieceSize];
            for (int index = 0; index < meta.PieceCount; index++)
            {
                int count = await ReadStoredPiece(meta, path, files, index, buffer, token);
                checkedPiece?.Invoke(count);
            }
        }

        private async Task UploadPeer(Stream stream, string path, FileRange[] files, byte[] id, bool incoming,
            DownloadPacer upload, Action<int> count, CancellationToken token,
            PeerExchangeCandidates? exchange = null, IPEndPoint? endpoint = null, IPAddress? incomingAddress = null,
            Action? onHandshake = null, I2pSeedPeer? overlay = null)
        {
            var handshake = new byte[68];
            handshake[0] = 19;
            "BitTorrent protocol"u8.CopyTo(handshake.AsSpan(1));
            if (exchange is not null && Public || overlay?.Extensions is not null) handshake[25] = 0x10;
            meta.InfoHash.CopyTo(handshake, 28);
            id.CopyTo(handshake, 48);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(12));
            var remote = new byte[68];
            if (!incoming) await stream.WriteAsync(handshake, deadline.Token);
            await stream.ReadExactlyAsync(remote, deadline.Token);
            if (remote[0] != 19 || !remote.AsSpan(1, 19).SequenceEqual("BitTorrent protocol"u8) ||
                !remote.AsSpan(28, 20).SequenceEqual(meta.InfoHash) || remote.AsSpan(48, 20).SequenceEqual(id))
                throw new IOException(I18n.Diagnostic("An invalid handshake for this torrent.", "0da8ad435ab2"));
            if (incoming)
            {
                await stream.WriteAsync(handshake, deadline.Token);
                onHandshake?.Invoke();
            }
            deadline.CancelAfter(Timeout.InfiniteTimeSpan);
            var bitfield = new byte[1 + (meta.PieceCount + 7) / 8];
            bitfield[0] = 5;
            Array.Fill(bitfield, (byte)255, 1, bitfield.Length - 1);
            if (meta.PieceCount % 8 != 0) bitfield[^1] = (byte)(255 << (8 - meta.PieceCount % 8));
            await Send(bitfield);
            using var pex = exchange is not null && Public && (remote[25] & 0x10) != 0
                ? new PeerExchangeSession(exchange, endpoint, incomingAddress) : null;
            if (pex is not null) await Send(PeerExchangeHandshake());
            var i2pExtensions = (remote[25] & 0x10) != 0 ? overlay?.Extensions : null;
            if (i2pExtensions is not null) await Send(i2pExtensions.Handshake());
            if (endpoint is not null) exchange?.Add(endpoint);
            overlay?.Extensions?.Connected();
            try { await Serve(); }
            finally
            {
                if (endpoint is not null) exchange?.Remove(endpoint);
                overlay?.Extensions?.Disconnected();
            }

            async Task Serve()
            {
                using var supplySession = upload.Smart ? Supply.Join() : null;
                using var blocks = upload.ForSource();
                var prefix = new byte[4];
                var piece = new byte[meta.PieceSize];
                int currentPiece = -1, pieceLength = 0;
                bool interested = false;
                while (!token.IsCancellationRequested)
                {
                    deadline.CancelAfter(TimeSpan.FromSeconds(45));
                    await stream.ReadExactlyAsync(prefix, deadline.Token);
                    int length = BinaryPrimitives.ReadInt32BigEndian(prefix);
                    if (length is < 0 or > MaxMessage) throw new IOException(I18n.Diagnostic("Invalid peer message.", "ae0af7875e23"));
                    var frame = new byte[length];
                    await stream.ReadExactlyAsync(frame, deadline.Token);
                    deadline.CancelAfter(Timeout.InfiniteTimeSpan);
                    supplySession?.Frame(frame);
                    if (pex is not null) await pex.Process(frame, Send);
                    if (i2pExtensions is not null) await i2pExtensions.Process(frame, Send, token);
                    if (overlay?.Hashes is { } hashes && length == 49 && frame[0] == 21)
                    {
                        var response = await hashes.Reply(frame, path, files, token);
                        await upload.Pace(response.Length, token);
                        await Send(response);
                    }
                    else if (frame is [2]) { interested = true; await Send([1]); }
                    else if (frame is [3]) return;
                    else if (interested && length == 13 && frame[0] == 6)
                    {
                        int index = BinaryPrimitives.ReadInt32BigEndian(frame.AsSpan(1));
                        int offset = BinaryPrimitives.ReadInt32BigEndian(frame.AsSpan(5));
                        int size = BinaryPrimitives.ReadInt32BigEndian(frame.AsSpan(9));
                        if (index < 0 || index >= meta.PieceCount || size is <= 0 or > Block || offset < 0)
                            throw new IOException(I18n.Diagnostic("Invalid unit requirement.", "cbb4fec48edd"));
                        if (currentPiece != index)
                        {
                            pieceLength = overlay is null
                                ? await ReadStoredPiece(meta, path, files, index, piece, token)
                                : await ReadI2pSeedPiece(meta, path, files, index, piece, token);
                            currentPiece = index;
                        }
                        if (offset > pieceLength - size) throw new IOException(I18n.Diagnostic("The request for a piece is outside the file.", "437aae556c20"));
                        byte[] block = [7, .. frame.AsSpan(1, 8), .. piece.AsSpan(offset, size)];
                        blocks.Availability(supplySession == null ? null : Supply.Sources(index, local: true));
                        await blocks.Pace(size, token);
                        await Send(block);
                        count(size);
                    }
                }
            }

            async Task Send(byte[] payload)
            {
                var size = new byte[4];
                BinaryPrimitives.WriteInt32BigEndian(size, payload.Length);
                deadline.CancelAfter(TimeSpan.FromSeconds(15));
                await stream.WriteAsync(size, deadline.Token);
                await stream.WriteAsync(payload, deadline.Token);
                deadline.CancelAfter(Timeout.InfiniteTimeSpan);
            }
        }

        internal Task ServeVerifiedPeer(Stream stream, string root, byte[] id, DownloadPacer upload, Action<int> count,
            CancellationToken token, Action? onHandshake = null) => UploadPeer(stream, root,
                SelectFiles(meta, null).Where(file => file.Entry.Size > 0).ToArray(), id, true, upload, count, token,
                onHandshake: onHandshake);
    }

    private sealed class StoredPieceHashException() : IOException(I18n.Diagnostic("The stored torrent piece does not match the checksum.", "369d2490c7d1"));

    private static async Task<int> ReadStoredPiece(Meta meta, string root, FileRange[] files, int index, byte[] buffer,
        CancellationToken token, bool partial = false)
    {
        long start = (long)index * meta.PieceSize;
        int length = meta.PiecesV2?[index].Length ?? (int)Math.Min(meta.PieceSize, meta.Length - start);
        Array.Clear(buffer, 0, length);
        long end = start + length;
        int low = 0, high = files.Length;
        while (low < high)
        {
            int mid = (low + high) / 2;
            if (files[mid].End <= start) low = mid + 1;
            else high = mid;
        }
        for (int i = low; i < files.Length && files[i].Start < end; i++)
        {
            var file = files[i];
            var path = meta.Multi ? Path.Combine(root, file.Entry.Name) : root;
            CheckPath(path);
            if (meta.Multi)
                for (var parent = Path.GetDirectoryName(path); parent is not null && parent.Length > root.Length;
                    parent = Path.GetDirectoryName(parent)) CheckPath(parent);
            long copyStart = Math.Max(start, file.Start);
            int count = (int)(Math.Min(end, file.End) - copyStart);
            await using var input = new FileStream(path, FileMode.Open, FileAccess.Read,
                partial ? FileShare.ReadWrite : FileShare.Read, 1, FileOptions.Asynchronous);
            if (partial ? input.Length < copyStart - file.Start + count : input.Length != file.Entry.Size)
                throw new IOException(I18n.Diagnostic("The torrent file does not contain the stored piece completely.", "a749a04e8d1f"));
            input.Position = copyStart - file.Start;
            await input.ReadExactlyAsync(buffer.AsMemory((int)(copyStart - start), count), token);
        }
        if (!VerifyPiece(meta, index, buffer.AsSpan(0, length))) throw new StoredPieceHashException();
        return length;
    }

    private static bool CheckPath(string path, bool allowMissing = false)
    {
        FileAttributes attributes;
        try { attributes = File.GetAttributes(path); }
        catch (Exception error) when (allowMissing && error is FileNotFoundException or DirectoryNotFoundException)
        { return false; }
        if ((attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException(I18n.Diagnostic("Torrent files do not follow symbolic shortcuts.", "aeca890654bb"));
        return true;
    }
}
