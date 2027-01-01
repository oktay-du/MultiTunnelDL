using System.Buffers.Binary;
using System.Globalization;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record WinMxWpnSourceAttempt(string User, string? Peer, long Bytes, string Outcome, string Phase,
    string? FailureCode, DateTimeOffset StartedAt, DateTimeOffset FinishedAt)
{
    public long ReusedBytes { get; init; }
}
public sealed record WinMxWpnDownload(string File, long Bytes, string MxHash, string Sha256, bool ExpectedSha256Verified)
{
    public long ReusedBytes { get; init; }
    public string? ReviewRevision { get; init; }
    public string? RouteId { get; init; }
    public string? Peer { get; init; }
    public WinMxWpnVerification? Verification { get; init; }
    public WinMxWpnSourceAttempt[] Sources { get; init; } = [];
}

public sealed record WinMxWpnVerification(string MxHash, string? ExpectedMxHash, string Sha256, string? ExpectedSha256)
{
    public bool? MxHashMatches => ExpectedMxHash is null ? null : string.Equals(MxHash, ExpectedMxHash, StringComparison.OrdinalIgnoreCase);
    public bool? Sha256Matches => ExpectedSha256 is null ? null : string.Equals(Sha256, ExpectedSha256, StringComparison.OrdinalIgnoreCase);
}

public sealed record WinMxWpnDownloadInput(WinMxWpnHit? Hit, string? Destination, string? Sha256 = null,
    WinMxWpnHit[]? Alternates = null, string? ExpectedRevision = null);
public sealed record WinMxWpnDownloadSource(string Nickname, string UserId, string RemotePath, string Queue);
public sealed record WinMxWpnDownloadPreview(string Destination, string Name, long Bytes, string Primary, string MxHash,
    string? ExpectedSha256, WinMxWpnDownloadSource[] Sources, bool CanReuseBlocksAcrossSources, string Revision);

public sealed record WinMxWpnVerifyInput(string? Path, string? MxHash = null, string? Sha256 = null);
public sealed record WinMxWpnFileCheck(string File, long Bytes, WinMxWpnVerification Verification);

public sealed class WinMxWpnTransferException(string code, string message, WinMxWpnVerification? verification = null,
    Exception? cause = null) : IOException(message, cause)
{
    public string Code { get; } = code;
    public WinMxWpnVerification? Verification { get; } = verification;
}

internal static class WinMxWpnTransfer
{
    private const int BlockBytes = 2040;
    private const int SampleBytes = 128 * 1024;

    internal sealed class Staging(string destination) : IAsyncDisposable
    {
        private FileStream? file;
        private string? path;
        internal long Length => file?.Length ?? 0;

        internal FileStream Open()
        {
            if (file is not null) return file;
            var temporary = Path.Combine(Path.GetDirectoryName(destination)!, "." + Guid.NewGuid().ToString("N") + ".part");
            file = new(temporary, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 65536, FileOptions.Asynchronous);
            path = temporary;
            return file;
        }

        internal async Task Publish(CancellationToken token)
        {
            await Close();
            _ = LocalShareFiles.ValidatePath(Path.GetDirectoryName(destination)!);
            token.ThrowIfCancellationRequested();
            File.Move(path!, destination, overwrite: false);
            path = null;
        }

        private async ValueTask Close()
        {
            if (file is not { } opened) return;
            file = null;
            await opened.DisposeAsync();
        }

        public async ValueTask DisposeAsync()
        {
            try { await Close(); }
            finally
            {
                if (path is { } temporary)
                    try { File.Delete(temporary); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    { System.Diagnostics.Debug.WriteLine(error); }
            }
        }
    }

    internal static void Validate(WinMxWpnHit hit, string? expectedSha256)
    {
        if (hit.UserId is not { Length: 12 } || !hit.UserId.All(Uri.IsHexDigit) ||
            hit.Nickname is not { Length: > 0 and <= 80 } ||
            hit.Nickname.Any(c => char.IsControl(c) || c > byte.MaxValue) ||
            hit.RemotePath is not { Length: > 0 and <= 1024 } ||
            hit.RemotePath.Any(c => char.IsControl(c) || c > byte.MaxValue || c == '"') ||
            hit.Primary is not { Length: > 0 and <= 32 } ||
            hit.Hash is not { Length: 40 } || !hit.Hash.All(Uri.IsHexDigit) || hit.Size is < 0 or > uint.MaxValue ||
            BinaryPrimitives.ReadUInt32LittleEndian(Convert.FromHexString(hit.Hash).AsSpan(16)) != hit.Size)
            throw new FormatException(I18n.Diagnostic("Select a full hit from the WPN search.", "146eb2525fb2"));
        CheckExpectedHashes(hit.Hash, expectedSha256);
    }

    internal static WinMxWpnHit[] ReviewSources(WinMxWpnHit first, WinMxWpnHit[]? alternates, string? expectedSha256)
    {
        Validate(first, expectedSha256);
        if (alternates is not { Length: > 0 }) return [first];
        if (alternates.Length > 7 || first.GroupableHash is not string sharedHash)
            throw new FormatException(I18n.Diagnostic("Choose up to seven spare sources for a hit with valid MXHash and size.", "c896091efdbc"));
        foreach (var hit in alternates)
        {
            if (hit is null) throw new FormatException(I18n.Diagnostic("A WPN replacement source is missing.", "969894fd73f4"));
            Validate(hit, expectedSha256);
            if (hit.GroupableHash != sharedHash || hit.Size != first.Size ||
                !hit.Primary.Equals(first.Primary, StringComparison.OrdinalIgnoreCase))
                throw new FormatException(I18n.Diagnostic("Replacement sources need the same file identifier, size and WPN primary.", "12db941ab5e9"));
        }
        return new[] { first }.Concat(alternates).DistinctBy(hit =>
            (hit.UserId.ToUpperInvariant(), hit.Nickname.ToUpperInvariant(), hit.RemotePath)).ToArray();
    }

    private static void CheckExpectedHashes(string? mx, string? sha)
    {
        if (mx is not null && (mx.Length != 40 || !mx.All(Uri.IsHexDigit)))
            throw new FormatException(I18n.Diagnostic("Enter an MXHash with 40 Hex characters.", "e6d9298a3c99"));
        if (sha is not null && (sha.Length != 64 || !sha.All(Uri.IsHexDigit)))
            throw new FormatException(I18n.Diagnostic("Enter an SHA-256 checksum with 64 hex characters.", "b386f74cc110"));
    }

    internal static async Task<WinMxWpnDownload> Save(Stream source, WinMxWpnHit hit, string nickname, string destination,
        string? expectedSha256, DownloadPacer pacer, CancellationToken token, Action<long>? progress = null,
        Action<string>? phase = null, Staging? shared = null)
    {
        if (Path.Exists(destination)) throw new WinMxWpnTransferException("destination_conflict", "The chosen objective has already been proven.");
        await using var owned = shared is null ? new Staging(destination) : null;
        var staging = shared ?? owned!;
        phase?.Invoke("negotiating-transfer");
        byte[] greeting = new byte[1];
        byte[] length = Encoding.ASCII.GetBytes(hit.Size.ToString(CultureInfo.InvariantCulture));
        using var activity = CancellationTokenSource.CreateLinkedTokenSource(token);
        activity.CancelAfter(TimeSpan.FromSeconds(20));
        await ReadPeer(greeting);
        if (greeting[0] != 0x31)
            throw new WinMxWpnTransferException("transfer_refused", I18n.Diagnostic("The WPN peer did not confirm a file transfer.", "8052b8c13629"));
        await WritePeer(Encoding.Latin1.GetBytes($"GET{nickname} \"{hit.RemotePath}\" M"));
        byte[] announced = new byte[length.Length];
        await ReadPeer(announced);
        if (!announced.AsSpan().SequenceEqual(length))
            throw new WinMxWpnTransferException("size_mismatch", I18n.Diagnostic("The file size differs from the WPN search hit.", "9619a8e10f03"));

        var file = staging.Open();
        phase?.Invoke("downloading");
        byte[] chunk = new byte[BlockBytes];
        byte[] request = new byte[8];
        byte[] reply = new byte[8];
        uint reused = (uint)file.Length;
        uint offset = reused;
        file.Position = offset;
        while (offset < hit.Size)
        {
            int count = (int)Math.Min(chunk.Length, hit.Size - offset);
            uint end = offset + (uint)count;
            BinaryPrimitives.WriteUInt32LittleEndian(request, offset);
            BinaryPrimitives.WriteUInt32LittleEndian(request.AsSpan(4), end);
            activity.CancelAfter(TimeSpan.FromSeconds(30));
            await WritePeer(request);
            await ReadPeer(reply);
            if (!request.AsSpan().SequenceEqual(reply))
                throw new WinMxWpnTransferException("range_mismatch", I18n.Diagnostic("The WPN peer reports an unexpected file area.", "7d9cc90c4521"));
            await ReadPeer(chunk.AsMemory(0, count));
            activity.CancelAfter(Timeout.InfiniteTimeSpan);
            await pacer.Pace(count, token);
            await file.WriteAsync(chunk.AsMemory(0, count), token);
            offset = end;
            progress?.Invoke(offset);
        }
        phase?.Invoke("verifying");
        await file.FlushAsync(token);
        var verification = await ReadVerification(file, hit.Hash, expectedSha256, token);
        if (verification.MxHashMatches != true || verification.Sha256Matches == false)
        {
            if (shared is not null) file.SetLength(0);
            if (verification.MxHashMatches != true)
                throw new WinMxWpnTransferException("mxhash_mismatch", I18n.Diagnostic("The MXHash of the loaded file deviates from the WPN search hit.", "2f007e451082"), verification);
            throw new WinMxWpnTransferException("sha256_mismatch", I18n.Diagnostic("The SHA-256 checksum of the loaded file is not correct.", "e7a46a2b9573"), verification);
        }
        token.ThrowIfCancellationRequested();
        phase?.Invoke("publishing");
        try { await staging.Publish(token); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            var code = Path.Exists(destination) ? "destination_conflict" : "destination_unavailable";
            throw new WinMxWpnTransferException(code, I18n.Diagnostic("The fully checked file could not be placed at the destination.", "5409389e9b22"), verification, error);
        }
        return new(destination, hit.Size, verification.MxHash, verification.Sha256, verification.Sha256Matches == true)
        { Verification = verification, ReusedBytes = reused };

        async ValueTask ReadPeer(Memory<byte> data)
        {
            try { await source.ReadExactlyAsync(data, activity.Token); }
            catch (Exception error) when (!activity.IsCancellationRequested && error is IOException or SocketException)
            { throw new WinMxWpnTransferException("peer_disconnected", I18n.Diagnostic("The WPN peer has terminated the connection when reading.", "adddeb2e0efa"), cause: error); }
        }

        async ValueTask WritePeer(ReadOnlyMemory<byte> data)
        {
            try { await source.WriteAsync(data, activity.Token); }
            catch (Exception error) when (!activity.IsCancellationRequested && error is IOException or SocketException)
            { throw new WinMxWpnTransferException("peer_disconnected", I18n.Diagnostic("The WPN peer has terminated the connection before the next file area.", "08b95c45436b"), cause: error); }
        }
    }

    internal static async Task<WinMxWpnFileCheck> VerifyLocal(WinMxWpnVerifyInput request, CancellationToken token)
    {
        var path = request.Path ?? throw new FormatException(I18n.Diagnostic("Select a local file for verification.", "48c99a1d8e39"));
        CheckExpectedHashes(request.MxHash, request.Sha256);
        await using var input = LocalShareFiles.Open(path);
        var result = await ReadVerification(input, request.MxHash, request.Sha256, token);
        return new(Path.GetFullPath(path), input.Length, result);
    }

    private static async Task<WinMxWpnVerification> ReadVerification(Stream file, string? expectedMx, string? expectedSha,
        CancellationToken token)
    {
        var mx = await ReadMxHash(file, token);
        file.Position = 0;
        var sha = await SHA256.HashDataAsync(file, token);
        return new(Convert.ToHexStringLower(mx), expectedMx?.ToLowerInvariant(), Convert.ToHexStringLower(sha),
            expectedSha?.ToLowerInvariant());
    }

    internal static async Task<byte[]> ReadMxHash(Stream file, CancellationToken token)
    {
        long size = file.Length;
        if (size is < 0 or > uint.MaxValue) throw new IOException(I18n.Diagnostic("MXHash supports file sizes up to 4 GiB minus one byte.", "60fd5c659ad4"));
        byte[] result = new byte[20];
        byte[] window = new byte[SampleBytes];
        long stride = Math.Max(5, size / (10 * SampleBytes)) * SampleBytes;
        for (long start = 0; start < size; start += stride)
        {
            file.Position = start;
            int count = (int)Math.Min(SampleBytes, size - start);
            await file.ReadExactlyAsync(window.AsMemory(0, count), token);
            AccumulateSample(window.AsSpan(0, count), result);
        }
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(16), (uint)size);
        return result;
    }

    private static void AccumulateSample(ReadOnlySpan<byte> sample, Span<byte> result)
    {
        byte carry = 0xc9;
        byte chunk = 0;
        for (int position = 0; position + 16 < sample.Length; position += 16)
        {
            for (int column = 0; column < 16; column++)
            {
                byte previous = column == 0 ? carry : result[column - 1];
                result[column] = unchecked((byte)((result[column] + sample[position + column]) ^ previous));
            }
            byte value = unchecked((byte)(chunk + result[15]));
            carry = unchecked((byte)((value << 1) | (value >> 7)));
            chunk = unchecked((byte)(chunk + 1));
        }
    }
}
