using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

internal static partial class Ed2kTransfer
{
    private const byte FileStatus = 0x50, HashSetRequest = 0x51, HashSetAnswer = 0x52, CancelUpload = 0x56,
        RequestName = 0x58, FileNameAnswer = 0x59, QueueRank = 0x5c;

    internal sealed record UploadCallback(IPEndPoint Server, uint ClientId, byte[]? PeerHash);
    internal sealed record UploadReport(Ed2kShare Share, DateTimeOffset StartedAt, DateTimeOffset FinishedAt,
        long BytesSent, long? UniqueBytesSent, string Outcome)
    {
        internal string? QueueId { get; init; }
        internal DateTimeOffset? RequestedAt { get; init; }
        internal DateTimeOffset? GrantedAt { get; init; }
        internal DateTimeOffset? VerifiedAt { get; init; }
    }

    private static async Task AbortRevokedUpload(Ed2kUploadQueue.Entry entry, CancellationTokenSource connection, CancellationToken finished)
    {
        try { await entry.Revoked.Task.WaitAsync(finished); }
        catch (OperationCanceledException) when (finished.IsCancellationRequested) { return; }
        await connection.CancelAsync();
    }

    internal static async Task Serve(Stream wire, byte[] user, int port, Func<string, Ed2kShare?> find,
        DownloadPacer pacer, Action<string?>? active, Action<int>? uploaded, CancellationToken token,
        UploadCallback? callback = null, Ed2kUploadQueue? queue = null, Action<UploadReport>? receipt = null,
        Action? handshakeVerified = null)
    {
        using var connection = CancellationTokenSource.CreateLinkedTokenSource(token);
        await ServePeer(wire, user, port, find, pacer, active, uploaded, connection, callback, queue, receipt, handshakeVerified);
    }

    private static async Task ServePeer(Stream wire, byte[] user, int port, Func<string, Ed2kShare?> find,
        DownloadPacer pacer, Action<string?>? active, Action<int>? uploaded, CancellationTokenSource connection,
        UploadCallback? callback, Ed2kUploadQueue? queue, Action<UploadReport>? receipt, Action? handshakeVerified)
    {
        var token = connection.Token;
        Task<(byte Mode, byte Opcode, byte[] Data)>? pendingRead = null;
        var header = new byte[6];
        try { await Run(); }
        finally
        {
            if (pendingRead is { } pending)
            {
                await connection.CancelAsync();
                try { await pending; }
                catch (Exception error) when (error is OperationCanceledException or IOException or ObjectDisposedException
                    or System.Net.Sockets.SocketException) { }
            }
        }

        async Task Run()
        {
            var hello = BuildHello(user);
            BinaryPrimitives.WriteUInt16LittleEndian(hello.AsSpan(21), (ushort)port);
            if (callback is not null)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(hello.AsSpan(17), callback.ClientId);
                callback.Server.Address.GetAddressBytes().CopyTo(hello, hello.Length - 6);
                BinaryPrimitives.WriteUInt16LittleEndian(hello.AsSpan(hello.Length - 2), (ushort)callback.Server.Port);
                await Reply(Hello, hello);
            }
            var (mode, opcode, greeting) = await Receive();
            if (mode != Protocol) return;
            if (callback is null)
            {
                if (opcode != Hello || greeting.Length < 33 || greeting[0] != 16 ||
                    greeting.AsSpan(1, 16).SequenceEqual(user)) return;
                await Reply(HelloAnswer, hello[1..]);
            }
            else if (opcode != HelloAnswer || greeting.Length < 32 || greeting.AsSpan(0, 16).SequenceEqual(user) ||
                callback.PeerHash is { } expected && !greeting.AsSpan(0, 16).SequenceEqual(expected)) return;
            handshakeVerified?.Invoke();
            byte[] peerHash = callback is null ? greeting[1..17] : greeting[..16];
            string? peerKey = peerHash.Any(value => value != 0) ? Convert.ToHexString(peerHash) : null;

            while (true)
            {
                var (protocol, request, body) = await Receive();
                if (protocol != Protocol) continue;
                if (request == CancelUpload) return;
                if (request is not (RequestName or SelectFile or HashSetRequest or StartUpload)) continue;
                if (body.Length < 16) return;
                byte[] digest = body[..16];
                string id = Convert.ToHexStringLower(digest);
                if (find(id) is not { } share)
                {
                    await Reply(NoFile, digest);
                    continue;
                }
                if (request == SelectFile) await Reply(FileStatus, [.. digest, 0, 0]);
                else if (request == RequestName)
                {
                    byte[] name = Encoding.UTF8.GetBytes(share.Name);
                    await Reply(FileNameAnswer, [.. digest, (byte)name.Length, (byte)(name.Length >> 8), .. name]);
                }
                else
                {
                    if (request == StartUpload)
                    {
                        await UploadSelected(share, digest, peerKey);
                        return;
                    }
                    await using var file = Ed2kShareFiles.Open(share.Path);
                    if (file.Length != share.Size) { await Reply(NoFile, digest); return; }
                    var proof = queue?.VerifiedParts(share);
                    if (proof is null || !proof.Matches(file))
                    {
                        var (actual, verified) = await Ed2kShareFiles.HashParts(file, token, retain: true);
                        if (!CryptographicOperations.FixedTimeEquals(digest, actual) || find(id) != share)
                        { await Reply(NoFile, digest); return; }
                        proof = verified!;
                        queue?.RememberParts(share, proof);
                    }
                    if (find(id) != share) { await Reply(NoFile, digest); return; }
                    int count = proof.Hashes.Length / 16;
                    await Reply(HashSetAnswer, [.. digest, (byte)count, (byte)(count >> 8), .. proof.Hashes]);
                }
            }
        }

        async Task UploadSelected(Ed2kShare share, byte[] digest, string? peerKey)
        {
            var admission = queue?.Enqueue(share, peerKey);
            using var reservation = admission?.Entry;
            var requested = reservation?.RequestedAt ?? DateTimeOffset.UtcNow;
            if (admission?.Rejection is { } rejection)
            {
                receipt?.Invoke(new(share, requested, DateTimeOffset.UtcNow, 0, 0, rejection) { RequestedAt = requested });
                await Reply(OutOfParts, []);
                return;
            }
            DateTimeOffset? verified = null;
            string outcome = "transfer-error";
            var coverage = new Ed2kUploadCoverage();
            using var watcherStop = new CancellationTokenSource();
            Task revocation = Task.CompletedTask;
            try
            {
                Task<(byte Mode, byte Opcode, byte[] Body)>? pending = null;
                if (reservation is not null && !reservation.Granted.Task.IsCompleted)
                {
                    outcome = "waiting";
                    pending = await WaitForSlot(reservation, digest);
                    if (pending is null)
                    {
                        outcome = reservation.Revoked.Task.IsCompletedSuccessfully ? await reservation.Revoked.Task : "peer-left-queue";
                        if (reservation.Revoked.Task.IsCompletedSuccessfully) await Reply(OutOfParts, []);
                        return;
                    }
                }

                if (reservation is not null) revocation = AbortRevokedUpload(reservation, connection, watcherStop.Token);
                outcome = "verifying";
                if (reservation?.Revoked.Task.IsCompleted == true || find(share.Digest) != share) { outcome = "revoked"; await Reply(NoFile, digest); return; }
                await using var file = Ed2kShareFiles.Open(share.Path);
                if (file.Length != share.Size) { outcome = "file-changed"; await Reply(NoFile, digest); return; }
                var (actual, _) = await Ed2kFile.Hash(file, token);
                if (find(share.Digest) != share) { outcome = "revoked"; await Reply(NoFile, digest); return; }
                if (!CryptographicOperations.FixedTimeEquals(digest, actual))
                { outcome = "file-changed"; await Reply(NoFile, digest); return; }

                verified = DateTimeOffset.UtcNow;
                active?.Invoke(share.Name);
                outcome = "sending";
                await Reply(AcceptUpload, []);
                reservation?.BeginSending();
                outcome = await SendParts(file, share, digest, pending, coverage, reservation);
            }
            catch (OperationCanceledException)
            {
                if (outcome is "waiting" or "verifying" or "sending")
                    outcome = token.IsCancellationRequested ? "cancelled" : outcome == "waiting" ? "queue-timeout" : "timed-out";
                throw;
            }
            catch (EndOfStreamException)
            {
                if (outcome is "waiting" or "sending") outcome = "peer-disconnected";
                else if (outcome == "verifying") outcome = "file-unavailable";
                throw;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Net.Sockets.SocketException)
            {
                if (outcome is "waiting" or "sending") outcome = "transfer-error";
                else if (outcome == "verifying") outcome = "file-unavailable";
                throw;
            }
            finally
            {
                await watcherStop.CancelAsync();
                await revocation;
                if (reservation?.Revoked.Task.IsCompletedSuccessfully == true)
                    outcome = reservation.Revoked.Task.Result;
                if (verified is not null) active?.Invoke(null);
                receipt?.Invoke(new(share, reservation?.GrantedAt ?? requested, DateTimeOffset.UtcNow,
                    coverage.BytesSent, coverage.UniqueBytesSent, outcome)
                {
                    QueueId = reservation?.Id, RequestedAt = requested, GrantedAt = reservation?.GrantedAt, VerifiedAt = verified
                });
            }
        }

        async Task<Task<(byte Mode, byte Opcode, byte[] Body)>?> WaitForSlot(Ed2kUploadQueue.Entry entry, byte[] digest)
        {
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(token);
            var delay = entry.Deadline - DateTimeOffset.UtcNow;
            wait.CancelAfter(delay > TimeSpan.Zero ? delay : TimeSpan.Zero);
            uint lastRank = 0;
            while (true)
            {
                var (rank, changed) = entry.WaitState;
                if (entry.Revoked.Task.IsCompleted) return null;
                if (rank > 0 && rank != lastRank)
                {
                    var payload = new byte[4];
                    BinaryPrimitives.WriteUInt32LittleEndian(payload, rank);
                    await Reply(QueueRank, payload);
                    lastRank = rank;
                }
                // Preserve a single pending read across rank changes and slot assignment.
                var next = pendingRead ??= ReadPacket(wire, header, token);
                var winner = await Task.WhenAny(entry.Granted.Task, entry.Revoked.Task, next, changed).WaitAsync(wait.Token);
                if (entry.Revoked.Task.IsCompleted) return null;
                if (entry.Granted.Task.IsCompletedSuccessfully) return next;
                if (winner == changed) continue;
                var (protocol, request, body) = await next;
                pendingRead = null;
                if (protocol != Protocol || request != StartUpload || !body.AsSpan().SequenceEqual(digest)) return null;
                lastRank = 0;
            }
        }

        async Task<string> SendParts(FileStream file, Ed2kShare share, byte[] digest, Task<(byte, byte, byte[])>? pending,
            Ed2kUploadCoverage coverage, Ed2kUploadQueue.Entry? reservation)
        {
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(token);
            wait.CancelAfter(TimeSpan.FromSeconds(30));
            while (true)
            {
                if (find(share.Digest) != share) return "revoked";
                var (protocol, request, data) = pending is null ? await Receive() : await pending.WaitAsync(wait.Token);
                pendingRead = null;
                pending = null;
                if (protocol != Protocol) continue;
                if (request == CancelUpload) return "peer-stopped";
                if (request != RequestParts) continue;
                if (data.Length != 40 || !data.AsSpan(0, 16).SequenceEqual(digest)) return "invalid-request";
                for (int slot = 0; slot < 3; slot++)
                {
                    uint offset = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(16 + slot * 4));
                    uint end = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(28 + slot * 4));
                    if (offset == 0 && end == 0) continue;
                    if (end <= offset || end > share.Size || end - offset > MaxBlock) return "invalid-request";
                    file.Position = offset;
                    while (offset < end && find(share.Digest) == share)
                    {
                        int length = (int)Math.Min((uint)pacer.ReadSize(10 * 1024), end - offset);
                        var payload = new byte[24 + length];
                        digest.CopyTo(payload, 0);
                        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(16), offset);
                        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(20), offset + (uint)length);
                        await file.ReadExactlyAsync(payload.AsMemory(24), token);
                        await pacer.Pace(length, token);
                        if (find(share.Digest) != share) return "revoked";
                        await Reply(SendingPart, payload);
                        coverage.Sent(offset, offset + (long)length);
                        reservation?.ReportSent(length);
                        uploaded?.Invoke(length);
                        offset += (uint)length;
                    }
                }
            }
        }

        async Task<(byte, byte, byte[])> Receive()
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(30));
            return await ReadPacket(wire, header, deadline.Token);
        }

        async Task Reply(byte type, byte[] payload)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(15));
            await Send(wire, type, payload, deadline.Token);
        }
    }
}
