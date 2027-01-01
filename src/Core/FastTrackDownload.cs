using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

public sealed record FastTrackTransferReceipt(string Peer, string Hash, long Size, long SampledBytes, bool Md5TreeMatched)
{
    public string? Route { get; init; }
    public string? Supernode { get; init; }
    public string? Sha256 { get; init; }
    public long ReusedBytes { get; init; }
    public string? PreviousPeer { get; init; }
    public bool VerifiedFromLocalCopy { get; init; }
    public FastTrackFileVerification? Verification { get; init; }
}

public sealed record FastTrackVerifyInput(string? Path, string? Reference, string? Sha256 = null);
public sealed record FastTrackFileVerification(string FileName, long Size, long? ExpectedSize, string ExpectedHash,
    string? ExpectedMd5Tree, string? ExpectedSha256, string Outcome)
{
    public string? Hash { get; init; }
    public long SampledBytes { get; init; }
    public bool IncludedBoundarySample { get; init; }
    public string? Md5Tree { get; init; }
    public string? Sha256 { get; init; }
}

public sealed record FastTrackPeerAttempt(string Peer, long Offset, long BytesWritten, string Code, string Detail, DateTimeOffset At)
{
    public string? RunId { get; init; }
    public string? Route { get; init; }
    public string? Supernode { get; init; }
    public int? HttpStatus { get; init; }
    public long? RequestedOffset { get; init; }
    public long? ReusedPrefixBytes { get; init; }
    public long IgnoredDuplicateBytes { get; init; }
    public DateTimeOffset? RetryAt { get; init; }
    public string? Sha256 { get; init; }
    public string? PreviousPeer { get; init; }
    public FastTrackFileVerification? Verification { get; init; }
}

public sealed record FastTrackPeerWait(string Peer, DateTimeOffset RetryAt)
{
    public DateTimeOffset? ReportedAt { get; init; }
    public string? Route { get; init; }
    public string? Supernode { get; init; }

    internal static FastTrackPeerWait FromAttempt(FastTrackPeerAttempt attempt, DateTimeOffset retryAt) =>
        new(attempt.Peer, retryAt) { ReportedAt = attempt.At, Route = attempt.Route, Supernode = attempt.Supernode };
}

internal sealed class FastTrackPeersUnavailable(string detail, DateTimeOffset? retryAt = null) : IOException(detail)
{
    internal DateTimeOffset? RetryAt { get; } = retryAt;
}

internal static class FastTrackDownload
{
    private const string ResumePrefix = "fasttrack-peer:";
    internal sealed class PeerFailure(string text, Exception? cause = null, bool rangeRejected = false,
        int? httpStatus = null, DateTimeOffset? retryAt = null) : IOException(text, cause)
    {
        internal bool RangeRejected { get; } = rangeRejected;
        internal int? HttpStatus { get; } = httpStatus;
        internal DateTimeOffset? RetryAt { get; } = retryAt;
    }

    internal static bool HasResumeMarker(string? marker) => marker?.StartsWith(ResumePrefix, StringComparison.Ordinal) == true;

    internal static string? ReadResumePeer(string? marker, string? expectedSha256)
    {
        if (!HasResumeMarker(marker)) return null;
        var parts = marker![ResumePrefix.Length..].Split('|', 2);
        if (!IPEndPoint.TryParse(parts[0], out var endpoint) || !Gnutella.PublicPeer(endpoint.Address, endpoint.Port)) return null;
        if (parts.Length == 2 && (expectedSha256 is null ||
            !parts[1].Equals(expectedSha256, StringComparison.OrdinalIgnoreCase))) return null;
        return endpoint.ToString();
    }

    internal static async Task<FastTrackTransferReceipt> Save(Func<IPEndPoint, CancellationToken, Task<Stream>> connect,
        FastTrackSource file, string nickname, string staging, string? marker, Action<string?> remember,
        Action<long, long?> progress, DownloadPacer pace, Action<FastTrackPeerAttempt> report, CancellationToken token,
        Func<string, DateTimeOffset?>? peerRetryAt = null, string? expectedSha256 = null)
    {
        if (file is not { Size: long size, Peers.Length: > 0 })
            throw new IOException(I18n.Diagnostic("FastTrack download requires size and a direct TCP source.", "504bedea2aa5"));
        try
        {
            if ((File.GetAttributes(staging) & FileAttributes.ReparsePoint) != 0)
                throw new IOException(I18n.Diagnostic("The FastTrack part file must not be a redirection point.", "2735e441bf23"));
        }
        catch (FileNotFoundException) { }
        await using var output = new FileStream(staging, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None,
            65536, FileOptions.Asynchronous);
        string? savedPeer = ReadResumePeer(marker, expectedSha256);
        if (output.Length > size || savedPeer is null) output.SetLength(0);
        byte[] buffer = new byte[65536];
        string detail = "None of the chosen FastTrack sources could deliver the file.";
        DateTimeOffset? retryAt = null;

        int waitedPeers = 0;
        int attemptedPeers = 0;
        foreach (var peer in file.Peers.OrderByDescending(endpoint => endpoint.ToString() == savedPeer))
        {
            token.ThrowIfCancellationRequested();
            string peerName = peer.ToString();
            long existing = savedPeer is not null && (peerName == savedPeer || expectedSha256 is not null) ? output.Length : 0;
            if (existing > 0 && existing == size)
            {
                var (complete, observedSha, proof) = await Verify(savedPeer!);
                if (complete is not null)
                {
                    report(new(complete.Peer, existing, 0, "retained-output", "The stored partial file is completely checked.", DateTimeOffset.UtcNow)
                        { Sha256 = observedSha, PreviousPeer = savedPeer, Verification = proof });
                    return complete with { ReusedBytes = existing, PreviousPeer = savedPeer, VerifiedFromLocalCopy = true };
                }
                report(new(peerName, existing, 0, "invalid-retained-output", IntegrityError(proof), DateTimeOffset.UtcNow)
                    { Sha256 = observedSha, Verification = proof });
                ForgetContent();
                existing = 0;
            }
            if (peerRetryAt?.Invoke(peerName) is { } unavailableUntil && unavailableUntil > DateTimeOffset.UtcNow)
            {
                waitedPeers++;
                ConsiderRetry(unavailableUntil);
                report(new(peerName, existing, 0, "peer-waiting", "The stored waiting time of this source still applies.", DateTimeOffset.UtcNow)
                    { RetryAt = unavailableUntil });
                continue;
            }
            attemptedPeers++;
            try
            {
                try
                {
                    if (await Attempt(peer, existing) is { } verified) return verified;
                }
                catch (PeerFailure error) when (existing > 0 && error.RangeRejected)
                {
                    if (await Attempt(peer, 0) is { } restarted) return restarted;
                    existing = 0;
                }
                ForgetContent();
                if (existing == 0) continue;
                if (await Attempt(peer, 0) is { } recovered) return recovered;
                ForgetContent();
            }
            catch (PeerFailure error)
            {
                detail = $"{peerName} · {error.Message}";
                if (error.RetryAt is { } retry) ConsiderRetry(retry);
            }
        }
        if (attemptedPeers == 0 && waitedPeers > 0)
            detail = "All selected FastTrack sources still have a stored waiting time.";
        throw new FastTrackPeersUnavailable(detail, retryAt);

        void ConsiderRetry(DateTimeOffset until)
        {
            if (retryAt is null || until < retryAt) retryAt = until;
        }

        void ForgetContent()
        {
            output.SetLength(0);
            savedPeer = null;
            remember(null);
            progress(0, size);
        }

        Task<(FastTrackTransferReceipt? Receipt, string? ObservedSha, FastTrackFileVerification? Verification)> Verify(string peer) =>
            CheckContent(output, file, peer, expectedSha256, token);

        static string IntegrityError(FastTrackFileVerification? proof) => proof?.Outcome switch
        {
            "size-mismatch" => "The size of the FastTrack file deviates from the specification.",
            "md5tree-mismatch" => "The MD5 tree of the FastTrack file deviates from the specification.",
            "sha256-mismatch" => "The expected SHA-256 checksum is not correct.",
            _ => "The FastTrack file identifier deviates from the specification."
        };

        async Task<FastTrackTransferReceipt?> Attempt(IPEndPoint peer, long from)
        {
            long start = from, reused = from, received = 0, duplicates = 0;
            string? previousPeer = from > 0 ? savedPeer : null;
            int? responseStatus = null;
            try
            {
                await Copy(peer, from, (offset, writeAt, status) => (start, reused, responseStatus) = (offset, writeAt, status),
                    bytes => received += bytes, bytes => duplicates += bytes);
                var (verified, observedSha, proof) = await Verify(peer.ToString());
                if (verified is null) detail = IntegrityError(proof);
                Report(verified is not null ? "identifier-verified" : proof?.Outcome ?? "identifier-mismatch",
                    verified is null ? detail : observedSha is not null ? "FastTrack identifier and SHA-256 tested." :
                        "The FastTrack file identifier has been checked.", sha256: observedSha, proof: proof);
                return verified is null ? null : verified with
                { ReusedBytes = reused, PreviousPeer = reused > 0 ? previousPeer : null };
            }
            catch (PeerFailure error)
            {
                Report(error.RetryAt is not null ? "peer-busy" : error.RangeRejected && from > 0 ? "range-rejected" : "peer-error",
                    error.Message, error.HttpStatus, error.RetryAt);
                throw;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                Report("cancelled", "The FastTrack attempt was interrupted.");
                throw;
            }

            void Report(string code, string text, int? http = null, DateTimeOffset? until = null, string? sha256 = null,
                FastTrackFileVerification? proof = null) =>
                report(new(peer.ToString(), start, received, code, text, DateTimeOffset.UtcNow)
                    {
                        HttpStatus = http ?? responseStatus, RequestedOffset = from, ReusedPrefixBytes = responseStatus is null ? null : reused, IgnoredDuplicateBytes = duplicates, RetryAt = until,
                        Sha256 = sha256, PreviousPeer = previousPeer, Verification = proof
                    });
        }

        async Task Copy(IPEndPoint peer, long from, Action<long, long, int> started, Action<int> written, Action<int> ignored)
        {
            using var http = Transport.Http(connect: (context, ct) =>
            {
                if (!IPAddress.TryParse(context.DnsEndPoint.Host, out var address) ||
                    !address.Equals(peer.Address) || context.DnsEndPoint.Port != peer.Port)
                    throw new IOException(I18n.Diagnostic("The FastTrack retrieval has left the selected source.", "6b503c9a53d8"));
                return new ValueTask<Stream>(connect(peer, ct));
            });
            using var request = new HttpRequestMessage(HttpMethod.Get, new UriBuilder("http", peer.Address.ToString(), peer.Port, "/.hash=" + file.Hash).Uri);
            request.Version = HttpVersion.Version11;
            request.VersionPolicy = HttpVersionPolicy.RequestVersionExact;
            request.Options.Set(Transport.NoRedirect, true);
            request.Headers.UserAgent.ParseAdd("MultiTunnelDL");
            request.Headers.TryAddWithoutValidation("X-Kazaa-Network", "KaZaA");
            request.Headers.TryAddWithoutValidation("X-Kazaa-Username", nickname);
            request.Headers.AcceptEncoding.ParseAdd("identity");
            if (from > 0) request.Headers.Range = new RangeHeaderValue(from, size - 1);

            using var idle = CancellationTokenSource.CreateLinkedTokenSource(token);
            idle.CancelAfter(TimeSpan.FromSeconds(25));
            using var response = await Contact(() => http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, idle.Token));
            long start = ResponseOffset(response, from, size);
            await using var content = await Contact(() => response.Content.ReadAsStreamAsync(idle.Token));
            long writeAt = expectedSha256 is not null ? from : start;
            started(start, writeAt, (int)response.StatusCode);
            for (long duplicate = start; duplicate < writeAt;)
            {
                int count = await ReadChunk(writeAt - duplicate);
                duplicate += count;
                ignored(count);
                await pace.Pace(count, token);
            }
            if (writeAt == 0)
            {
                output.SetLength(0);
                savedPeer = null;
                remember(null);
            }
            output.Position = writeAt;
            progress(writeAt, size);
            long offset = writeAt;
            while (offset < size)
            {
                int count = await ReadChunk(size - offset);
                await pace.Pace(count, token);
                await output.WriteAsync(buffer.AsMemory(0, count), token);
                if (offset == writeAt)
                {
                    savedPeer = peer.ToString();
                    remember(ResumePrefix + savedPeer + (expectedSha256 is null ? "" : "|" + expectedSha256.ToLowerInvariant()));
                }
                written(count);
                offset += count;
                progress(offset, size);
            }
            idle.CancelAfter(TimeSpan.FromSeconds(10));
            if (await Contact(() => content.ReadAsync(buffer.AsMemory(0, 1), idle.Token).AsTask()) != 0)
            {
                ForgetContent();
                throw new PeerFailure(I18n.Diagnostic("The FastTrack source sent more bytes than expected.", "0f3a8160cfee"));
            }

            async Task<int> ReadChunk(long maximum)
            {
                idle.CancelAfter(TimeSpan.FromSeconds(35));
                var target = buffer.AsMemory(0, (int)Math.Min(maximum, pace.ReadSize(buffer.Length)));
                int count = await Contact(() => content.ReadAsync(target, idle.Token).AsTask());
                if (count == 0) throw new PeerFailure(I18n.Diagnostic("The FastTrack source terminated the file prematurely.", "da756ad4fdce"));
                idle.CancelAfter(Timeout.InfiniteTimeSpan);
                return count;
            }

            async Task<T> Contact<T>(Func<Task<T>> action)
            {
                try { return await action(); }
                catch (Exception error) when (!token.IsCancellationRequested &&
                    error is IOException or HttpRequestException or SocketException or OperationCanceledException)
                { throw new PeerFailure(I18n.Diagnostic("The FastTrack source has interrupted the transmission.", "cace9259735e"), error); }
            }
        }
    }

    internal static async Task<(FastTrackTransferReceipt? Receipt, string? ObservedSha, FastTrackFileVerification? Verification)> CheckContent(
        Stream output, FastTrackSource file,
        string peer, string? expectedSha256, CancellationToken token)
    {
        if (file.Size is not long size) return (null, null, null);
        var proof = await Verify(output, file.DisplayName, file, expectedSha256, token);
        if (proof.Outcome != "verified") return (null, proof.Sha256, proof);
        return (new(peer, file.Hash, size, proof.SampledBytes, proof.Md5Tree is not null)
            { Sha256 = proof.Sha256, Verification = proof }, proof.Sha256, proof);
    }

    internal static async Task<FastTrackFileVerification> Verify(Stream stream, string name, FastTrackSource file,
        string? expectedSha256, CancellationToken token)
    {
        long size = stream.Length;
        var proof = new FastTrackFileVerification(name, size, file.Size, file.Hash, file.Md5Tree, expectedSha256, "verified");
        if (file.Size is long expectedSize && expectedSize != size) return proof with { Outcome = "size-mismatch" };
        var identity = await FastTrackIdentity.Read(stream, name, token);
        bool boundary = identity.HashHex != file.Hash && FastTrackIdentity.CanIncludeBoundarySample(size);
        if (boundary) identity = await FastTrackIdentity.Read(stream, name, token, includeBoundarySample: true);
        proof = proof with { Hash = identity.HashHex, SampledBytes = identity.SampledBytes, IncludedBoundarySample = boundary };
        if (identity.HashHex != file.Hash) return proof with { Outcome = "identifier-mismatch" };
        if (file.Md5Tree is { } expectedTree)
        {
            using var sha = expectedSha256 is null ? null : IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var tree = await FastTrackMd5Tree.Root(stream, token, sha);
            proof = proof with { Md5Tree = tree, Sha256 = sha is null ? null : Convert.ToHexStringLower(sha.GetHashAndReset()) };
            if (!tree.Equals(expectedTree, StringComparison.OrdinalIgnoreCase)) return proof with { Outcome = "md5tree-mismatch" };
        }
        if (expectedSha256 is not null && proof.Sha256 is null)
        {
            stream.Position = 0;
            proof = proof with { Sha256 = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, token)) };
        }
        if (expectedSha256 is not null && !expectedSha256.Equals(proof.Sha256, StringComparison.OrdinalIgnoreCase))
            return proof with { Outcome = "sha256-mismatch" };
        return proof;
    }

    internal static long ResponseOffset(HttpResponseMessage response, long requested, long size)
    {
        if (response.StatusCode == HttpStatusCode.ServiceUnavailable)
        {
            var wait = response.Headers.RetryAfter;
            var now = DateTimeOffset.UtcNow;
            var delay = wait?.Delta;
            DateTimeOffset? until = wait?.Date is { } date && date > now ? date :
                delay is { } duration && duration > TimeSpan.Zero && duration <= DateTimeOffset.MaxValue - now ? now.Add(duration) : null;
            string detail = until is { } retryAt
                ? $"The FastTrack source reports a queue and asks for {Math.Ceiling((retryAt - now).TotalSeconds):N0} seconds waiting time."
                : "The FastTrack source is temporarily unavailable (HTTP 503).";
            throw new PeerFailure(detail, httpStatus: 503, retryAt: until);
        }
        if (response.Content.Headers.ContentEncoding.Any(encoding => !encoding.Equals("identity", StringComparison.OrdinalIgnoreCase)))
            throw new PeerFailure(I18n.Diagnostic("The FastTrack source provides a different content encoding.", "b437375205b1"));
        long start;
        if (response.StatusCode == HttpStatusCode.PartialContent && size > 0)
        {
            var values = response.Content.Headers.TryGetValues("Content-Range", out var ranges) ? ranges.Take(2).ToArray() : [];
            string? range = values.Length == 1 ? values[0] : null;
            if (range?.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase) == true) range = "bytes " + range[6..];
            if (!ContentRangeHeaderValue.TryParse(range, out var parsed) || !parsed.Unit.Equals("bytes", StringComparison.OrdinalIgnoreCase) ||
                parsed.From != requested || parsed.To != size - 1 || parsed.Length != size)
                throw new PeerFailure(I18n.Diagnostic("The FastTrack peer reports a deviating byte range.", "c9a158f6b594"), rangeRejected: requested > 0, httpStatus: 206);
            start = requested;
        }
        else if (response.StatusCode == HttpStatusCode.OK)
            start = 0;
        else throw new PeerFailure(FormattableString.Invariant($"{I18n.Diagnostic("The FastTrack source does not provide a file (HTTP)", "bf4761c7ee00")} {(int)response.StatusCode})."),
            rangeRejected: response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.RequestedRangeNotSatisfiable,
            httpStatus: (int)response.StatusCode);
        if (response.Content.Headers.ContentLength is long bytes && bytes != size - start)
            throw new PeerFailure(I18n.Diagnostic("The file size reported by the FastTrack source is not correct.", "87d4223d0de0"),
                rangeRejected: start > 0, httpStatus: (int)response.StatusCode);
        return start;
    }
}
