using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

internal sealed record AresTransferFile(string Name, long Size, string Sha1, IPEndPoint[] Peers);
public sealed record AresPeerEvidence(string Endpoint, int RequestedRanges, int WrittenRanges, long WrittenBytes,
    long? LastOffset, string? LastError)
{
    public int ReceivedRanges { get; init; }
    public long ReceivedBytes { get; init; }
}
public sealed record AresRangeReceipt(int Sequence, string Endpoint, long Offset, int RequestedBytes, int ReceivedBytes,
    int WrittenBytes, string State, string? Error = null);
public sealed record AresContentVerification(long Bytes, string ExpectedSha1, string Sha1, string Sha256, bool Sha1Matches);
public sealed record AresDownloadRound(int Number, string Mode, long ReusedPrefixBytes, long CurrentBytes, string State,
    AresPeerEvidence[] Sources)
{
    public int PeakParallelRanges { get; init; } = 1;
    public string? RetryReason { get; init; }
    public long DiscardedFileBytes { get; init; }
    public AresRangeReceipt[] RecentRanges { get; init; } = [];
    public AresContentVerification? Verification { get; init; }
}
public sealed record AresRecoveryLookup(string Code, string Supernode, int NewPeers, DateTimeOffset At)
{
    public string? Reason { get; init; }
    public int? ResultsReturned { get; init; }
    public int? MatchingPeers { get; init; }
}
public sealed record AresDownloadRun(string? RouteId, string? Route, DateTimeOffset? StartedAt, AresDownloadRound[] Rounds,
    string? Id = null, DateTimeOffset? FinishedAt = null, string? Outcome = null)
{
    public AresRecoveryLookup? Recovery { get; init; }
    public string? TransportRunId { get; init; }
}
public sealed record AresTransferReceipt(string TaskId, string Sha1, long Size, AresDownloadRun Run);
public sealed record AresDownloadEvidence(string Sha1, long Size, AresDownloadRound[] Rounds)
{
    public string? RouteId { get; init; }
    public string? Route { get; init; }
    public DateTimeOffset? StartedAt { get; init; }
    public string? Id { get; init; }
    public DateTimeOffset? FinishedAt { get; init; }
    public string? Outcome { get; init; }
    public AresDownloadRun[] PreviousRuns { get; init; } = [];
    public string? TransportRunId { get; init; }
    public AresRecoveryLookup? Recovery { get; init; }
}

internal static class AresDownload
{
    internal sealed class IntegrityException() : IOException(I18n.Diagnostic("The SHA-1 checksum of the Ares file is not correct.", "dbe2c79c0a50"));
    internal sealed class NoSourcesException() : IOException(I18n.Diagnostic("None of the Ares sources included provide the desired file range.", "ec0189ca0fab"));
    internal const int ChunkBytes = 2 * 1024 * 1024;
    private sealed record RangeResult(int Sequence, IPEndPoint Peer, long Offset, int Count, int ReceivedBytes, string? Error,
        bool Cancelled = false);
    private const int HeaderBytes = 8192;

    internal static AresTransferFile Describe(string link, bool requirePeer = true)
    {
        var info = AresLink.Preview(link);
        if (info.Kind != "file")
            throw new FormatException(I18n.Diagnostic("The Ares link is a chat room, open it in the Ares link preview.", "a4c6f397e9cb"));
        if (info is not { Sha1: string sha1, Size: > 0 })
            throw new FormatException(I18n.Diagnostic("For the Ares download, a positive file size and SHA-1 are required.", "1a9772ad09b3"));
        var peers = (info.Sources ?? []).Select(value =>
            IPEndPoint.TryParse(value, out var peer) && Gnutella.PublicPeer(peer.Address, peer.Port) ? peer : null)
            .OfType<IPEndPoint>().Distinct().Take(8).ToArray();
        if (requirePeer && peers.Length == 0)
            throw new FormatException(I18n.Diagnostic("The Ares file link does not contain a public TCP source, open it in the Ares link preview.", "de4d2fc8c6f5"));
        return new(info.Name, info.Size.Value, sha1, peers);
    }

    internal static async Task Save(Func<IPEndPoint, CancellationToken, Task<Stream>> connect, AresTransferFile file, string nickname,
        string staging, Action<long, long?> progress, DownloadPacer pacer, CancellationToken token,
        Action<AresDownloadEvidence>? evidence = null)
    {
        try
        {
            if ((File.GetAttributes(staging) & FileAttributes.ReparsePoint) != 0)
                throw new IOException(I18n.Diagnostic("The Ares subfile shall not be a redirection point.", "ea76e28eeddc"));
        }
        catch (FileNotFoundException) { }
        await using var output = new FileStream(staging, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None,
            65536, FileOptions.Asynchronous);
        if (output.Length > file.Size) output.SetLength(0);
        long offset = output.Length;
        bool resumed = offset > 0;
        byte[] hash = Convert.FromHexString(file.Sha1);
        byte[] payload = ArrayPool<byte>.Shared.Rent(ChunkBytes);
        byte[]? ahead = file.Peers.Length > 1 && file.Size - offset > ChunkBytes ? ArrayPool<byte>.Shared.Rent(ChunkBytes) : null;
        var successfulPeers = new HashSet<IPEndPoint>();
        List<AresDownloadRound> finished = [];
        var observations = new Dictionary<IPEndPoint, AresPeerEvidence>();
        var ranges = new Dictionary<int, AresRangeReceipt>();
        var recent = new Queue<int>();
        int sequence = 0;
        long reused = offset;
        string mode = "multi-source";
        string? retryReason = null;
        string state = "downloading";
        int peakParallel = 1;
        long sample = System.Diagnostics.Stopwatch.GetTimestamp();
        AresContentVerification? verification = null;
        try
        {
            Publish();
            var initial = file.Peers.ToList();
            await Fetch(initial);
            if (await Check()) return;
            var soleUnverifiedPeer = !resumed && successfulPeers.Count == 1 ? successfulPeers.Single() : null;
            var retryPeers = file.Peers.Where(peer => !peer.Equals(soleUnverifiedPeer))
                .Select(peer => (Peer: peer, Observation: observations.GetValueOrDefault(peer)))
                .Where(candidate => candidate.Observation?.LastError is null || candidate.Observation.WrittenBytes > 0)
                .OrderBy(candidate => candidate.Observation?.LastError is not null)
                .ThenByDescending(candidate => candidate.Observation?.WrittenBytes ?? 0)
                .Take(2).Select(candidate => candidate.Peer).ToArray();
            foreach (var peer in retryPeers)
            {
                finished.Add(Snapshot() with { DiscardedFileBytes = offset });
                Reset();
                observations.Clear();
                ranges.Clear();
                recent.Clear();
                sequence = 0;
                reused = 0;
                peakParallel = 1;
                verification = null;
                mode = "single-source";
                retryReason = "sha1-mismatch";
                state = "downloading";
                Publish();
                try { await Fetch([peer]); }
                catch (Exception error) when (error is PeerFailure or NoSourcesException) { state = "no-source"; EndUnwrittenRanges("discarded"); continue; }
                if (await Check()) return;
            }
            var rejected = Snapshot() with { DiscardedFileBytes = offset };
            Reset();
            Publish(rejected);
            throw new IntegrityException();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            state = "cancelled";
            EndUnwrittenRanges("cancelled");
            Publish();
            throw;
        }
        catch (Exception) when (state is "downloading" or "verifying")
        {
            state = observations.Count != 0 && observations.Values.All(source => source.LastError is not null) ? "no-source" : "failed";
            EndUnwrittenRanges("discarded");
            Publish();
            throw;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(payload);
            if (ahead is not null) ArrayPool<byte>.Shared.Return(ahead);
            if (output.Length > offset) output.SetLength(offset);
        }

        async Task Fetch(List<IPEndPoint> peers)
        {
            progress(offset, file.Size);
            while (offset < file.Size)
            {
                token.ThrowIfCancellationRequested();
                var first = NextPeer(peers);
                if (ahead is null || peers.Count < 2 || file.Size - offset <= ChunkBytes)
                {
                    var result = await RequestRange(first, offset, file.Size, payload);
                    await Accept(result, payload, peers);
                    continue;
                }

                // The later range can arrive first. Keep it in memory until the prefix is contiguous.
                long nextOffset = offset + ChunkBytes;
                var second = NextPeer(peers);
                var current = RequestRange(first, offset, nextOffset, payload);
                if (!current.IsCompleted) peakParallel = 2;
                var later = RequestRange(second, nextOffset, file.Size, ahead);
                var pair = await Task.WhenAll(current, later);
                Observe(pair[0], peers);
                Observe(pair[1], peers);
                token.ThrowIfCancellationRequested();
                if (pair[0].Count > 0) await Commit(pair[0], payload);
                if (pair[1].Count == 0) continue;
                while (offset < nextOffset)
                {
                    var gap = await RequestRange(NextPeer(peers), offset, nextOffset, payload);
                    await Accept(gap, payload, peers);
                }
                await Commit(pair[1], ahead);
            }
        }

        static IPEndPoint NextPeer(List<IPEndPoint> peers)
        {
            if (peers.Count == 0) throw new NoSourcesException();
            var peer = peers[0];
            peers.RemoveAt(0);
            peers.Add(peer);
            return peer;
        }

        async Task<RangeResult> RequestRange(IPEndPoint peer, long from, long until, byte[] buffer)
        {
            var prior = observations.GetValueOrDefault(peer) ?? new(peer.ToString(), 0, 0, 0, null, null);
            observations[peer] = prior with { RequestedRanges = prior.RequestedRanges + 1, LastOffset = from };
            int requested = (int)Math.Min(ChunkBytes, until - from);
            int id = ++sequence;
            if (recent.Count == 24) ranges.Remove(recent.Dequeue());
            recent.Enqueue(id);
            ranges.Add(id, new(id, peer.ToString(), from, requested, 0, 0, "requested"));
            int buffered = 0;
            try
            {
                int count = await ReadRange(connect, peer, file.Size, hash, nickname, from,
                    buffer.AsMemory(0, requested), pacer, bytes => buffered += bytes, token);
                return new(id, peer, from, count, buffered, null);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            { return new(id, peer, from, 0, buffered, null, Cancelled: true); }
            catch (Exception failure) when (!token.IsCancellationRequested &&
                failure is IOException or SocketException or InvalidDataException or OperationCanceledException)
            {
                return new(id, peer, from, 0, buffered, failure switch
                {
                    PeerFailure => failure.Message,
                    EndOfStreamException => "Source has terminated the area prematurely.",
                    OperationCanceledException => "Time limit at source.",
                    _ => "Ares source could not be read."
                });
            }
        }

        async Task Accept(RangeResult range, byte[] buffer, List<IPEndPoint> peers)
        {
            Observe(range, peers);
            token.ThrowIfCancellationRequested();
            if (range.Count > 0) await Commit(range, buffer);
        }

        void Observe(RangeResult range, List<IPEndPoint> peers)
        {
            var prior = observations[range.Peer];
            var received = prior with {
                ReceivedRanges = prior.ReceivedRanges + (range.Count > 0 ? 1 : 0),
                ReceivedBytes = prior.ReceivedBytes + range.ReceivedBytes
            };
            if (ranges.TryGetValue(range.Sequence, out var recorded))
                ranges[range.Sequence] = recorded with { ReceivedBytes = range.ReceivedBytes,
                    State = range.Cancelled ? "cancelled" : range.Error is null ? "received" : "failed", Error = range.Error };
            if (range.Error is not null)
            {
                observations[range.Peer] = received with { LastError = range.Error };
                peers.Remove(range.Peer);
                Publish();
                return;
            }
            observations[range.Peer] = received;
        }

        async Task Commit(RangeResult range, byte[] buffer)
        {
            if (range.Offset != offset) throw new InvalidOperationException(I18n.Diagnostic("Ares file ranges must be written seamlessly.", "ce5686e2c4f0"));
            output.Position = offset;
            await output.WriteAsync(buffer.AsMemory(0, range.Count), token);
            offset += range.Count;
            successfulPeers.Add(range.Peer);
            if (ranges.TryGetValue(range.Sequence, out var recorded))
                ranges[range.Sequence] = recorded with { WrittenBytes = range.Count, State = "written" };
            var prior = observations[range.Peer];
            observations[range.Peer] = prior with { WrittenRanges = prior.WrittenRanges + 1, WrittenBytes = prior.WrittenBytes + range.Count };
            if (System.Diagnostics.Stopwatch.GetElapsedTime(sample) >= TimeSpan.FromMilliseconds(350))
            {
                sample = System.Diagnostics.Stopwatch.GetTimestamp();
                Publish();
            }
            progress(offset, file.Size);
        }

        async Task<bool> Check()
        {
            state = "verifying";
            Publish();
            output.Position = 0;
            verification = await VerifyContent(output, file.Sha1, token);
            state = verification.Sha1Matches ? "verified" : "hash-mismatch";
            Publish();
            return verification.Sha1Matches;
        }

        AresDownloadRound Snapshot() => new(finished.Count + 1, mode, reused, offset, state, observations.Values.ToArray())
        { PeakParallelRanges = peakParallel, RecentRanges = recent.Select(id => ranges[id]).ToArray(), RetryReason = retryReason, Verification = verification };

        void EndUnwrittenRanges(string result)
        {
            foreach (var id in recent)
                if (ranges[id] is { State: "received" or "requested" } item)
                    ranges[id] = item with { State = result };
        }

        void Publish(AresDownloadRound? last = null) => evidence?.Invoke(new(file.Sha1, file.Size, [.. finished, last ?? Snapshot()]));

        void Reset()
        {
            output.SetLength(0);
            offset = 0;
            progress(0, file.Size);
        }
    }

    internal static async Task<AresContentVerification> VerifyContent(Stream stream, string expectedSha1, CancellationToken token)
    {
        using var sha1 = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        using var sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(65536);
        long bytes = 0;
        try
        {
            int read;
            while ((read = await stream.ReadAsync(buffer.AsMemory(0, 65536), token)) != 0)
            {
                sha1.AppendData(buffer, 0, read);
                sha256.AppendData(buffer, 0, read);
                bytes += read;
            }
            token.ThrowIfCancellationRequested();
            string actual = Convert.ToHexStringLower(sha1.GetHashAndReset());
            return new(bytes, expectedSha1, actual, Convert.ToHexStringLower(sha256.GetHashAndReset()),
                string.Equals(expectedSha1, actual, StringComparison.OrdinalIgnoreCase));
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    internal static byte[] Request(ReadOnlySpan<byte> hash, string nickname, long from, long to, ushort responseKey)
    {
        using var body = new MemoryStream(128);
        using var writer = new BinaryWriter(body);
        writer.Write((byte)1);
        writer.Write((ushort)3);
        writer.Write((byte)50);
        writer.Write((byte)1);
        writer.Write(responseKey);
        writer.Write((ushort)20);
        writer.Write((byte)1);
        writer.Write(hash);
        WriteText(2, nickname);
        WriteText(9, "MultiTunnelDL");
        writer.Write((ushort)16);
        writer.Write((byte)11);
        writer.Write(from);
        writer.Write(to);
        var request = new byte[3 + 8 + 2 + (int)body.Length];
        RandomNumberGenerator.Fill(request.AsSpan(0, 11));
        request[2] = 8;
        BinaryPrimitives.WriteUInt16LittleEndian(request.AsSpan(11), (ushort)body.Length);
        body.GetBuffer().AsSpan(0, (int)body.Length).CopyTo(request.AsSpan(13));
        new Cipher(16298, 55291, 16125).Apply(request.AsSpan(13), encode: true);
        new Cipher(23836, 23712, 5612).Apply(request, encode: true);
        return request;

        void WriteText(byte tag, string value)
        {
            byte[] bytes = Encoding.ASCII.GetBytes(value);
            writer.Write((ushort)bytes.Length);
            writer.Write(tag);
            writer.Write(bytes);
        }
    }

    private static async Task<int> ReadRange(Func<IPEndPoint, CancellationToken, Task<Stream>> connect, IPEndPoint peer,
        long size, byte[] hash, string nickname, long offset, Memory<byte> payload, DownloadPacer pacer, Action<int> received,
        CancellationToken token)
    {
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(token);
        idle.CancelAfter(TimeSpan.FromSeconds(20));
        await using var stream = await connect(peer, idle.Token);
        long end = offset + payload.Length - 1;
        ushort key = (ushort)RandomNumberGenerator.GetInt32(ushort.MaxValue + 1);
        await stream.WriteAsync(Request(hash, nickname, offset, end, key), idle.Token);
        var cipher = new Cipher(key, 52079, 16826);
        int expected = await ReadResponse(stream, cipher, offset, end, size, idle.Token);
        for (int total = 0; total < expected;)
        {
            idle.CancelAfter(TimeSpan.FromSeconds(30));
            var buffer = payload.Slice(total, Math.Min(expected - total, pacer.ReadSize(65536)));
            int count = await stream.ReadAsync(buffer, idle.Token);
            if (count == 0) throw new EndOfStreamException(I18n.Diagnostic("The Ares source terminated the file range prematurely.", "966d2fc8d83f"));
            cipher.Apply(buffer.Span[..count]);
            received(count);
            idle.CancelAfter(Timeout.InfiniteTimeSpan);
            await pacer.Pace(count, token);
            total += count;
        }
        return expected;
    }

    internal static async Task<int> ReadResponse(Stream stream, Cipher cipher, long from, long to, long size,
        CancellationToken token)
    {
        var header = new byte[HeaderBytes];
        await stream.ReadExactlyAsync(header.AsMemory(0, 3), token);
        cipher.Apply(header.AsSpan(0, 3));
        int padding = header[2];
        if (padding > 16) throw new PeerFailure(I18n.Diagnostic("The Ares response starts with an invalid header.", "96381cd89c2c"));
        await stream.ReadExactlyAsync(header.AsMemory(0, padding), token);
        cipher.Apply(header.AsSpan(0, padding));
        for (int length = 1; length <= header.Length; length++)
        {
            await stream.ReadExactlyAsync(header.AsMemory(length - 1, 1), token);
            cipher.Apply(header.AsSpan(length - 1, 1));
            if (length >= 4 && header.AsSpan(length - 4, 4).SequenceEqual("\r\n\r\n"u8))
                return RangeLength(Encoding.ASCII.GetString(header, 0, length - 4), from, to, size);
        }
        throw new PeerFailure(I18n.Diagnostic("The Ares response exceeds the header limit.", "e7a0f17caca3"));
    }

    private static int RangeLength(string header, long from, long to, long size)
    {
        string[] lines = header.Split("\r\n");
        var status = lines[0].Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in lines.Skip(1))
        {
            int at = line.IndexOf(':');
            if (at <= 0) throw new PeerFailure(I18n.Diagnostic("The Ares source sent an invalid header.", "c570a922f7f7"));
            string name = line[..at].Trim();
            if (name.Equals("Content-Range", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                if (!fields.TryAdd(name, line[(at + 1)..].Trim())) throw new PeerFailure(I18n.Diagnostic("The Ares response contains duplicate length data.", "fcfb93831c29"));
        }
        if (status.Length < 2 || status[0] is not ("HTTP/1.0" or "HTTP/1.1") ||
            !int.TryParse(fields.GetValueOrDefault("Content-Length"), NumberStyles.None, CultureInfo.InvariantCulture, out int bytes) ||
            bytes <= 0 || bytes > to - from + 1)
            throw new PeerFailure(I18n.Diagnostic("The Ares source did not provide the requested file range.", "92b0987f8f90"));
        if (status[1] == "200" && from == 0 && bytes == size) return bytes;
        string? range = fields.GetValueOrDefault("Content-Range");
        if (range?.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase) == true) range = "bytes " + range[6..];
        if (status[1] != "206" || !ContentRangeHeaderValue.TryParse(range, out var reply) ||
            !reply.Unit.Equals("bytes", StringComparison.OrdinalIgnoreCase) || reply.From != from || reply.Length != size ||
            reply.To != from + (bytes - 1))
            throw new PeerFailure(I18n.Diagnostic("The delivered Ares file range does not match the request.", "ec7a4ffb0903"));
        return bytes;
    }

    internal sealed class Cipher(ushort state, int factor, int addend)
    {
        internal void Apply(Span<byte> bytes, bool encode = false)
        {
            for (int index = 0; index < bytes.Length; index++)
            {
                byte before = bytes[index];
                bytes[index] ^= (byte)(state >> 8);
                state = unchecked((ushort)(((encode ? bytes[index] : before) + state) * factor + addend));
            }
        }
    }

    private sealed class PeerFailure(string reason) : IOException(reason);
}
