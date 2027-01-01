using System.Security.Cryptography;
using System.Text.Json;

namespace MultiTunnelDL.Core;

internal static partial class Usenet
{
    private const string CheckpointDirectory = ".mtd-usenet-parts";
    private const string FinalizationJournal = "finalization.json";
    private sealed record FinalizationFile(int Index, string Name);
    private sealed record CompletedFile(string Name, long Bytes, uint Crc32, string? Sha256 = null);
    private sealed record CompletionStamp(string Name, CompletedFile[] Files, string? Destination = null, long? DirectoryCreatedUtc = null,
        int Version = 0, string? StagingName = null);
    private sealed record OutputFingerprint(long Bytes, uint Crc32, string? Sha256);
    internal sealed class CompletedOutputException(string message, bool changed, Exception? cause = null) : IOException(message, cause)
    {
        public bool Changed { get; } = changed;
    }
    internal sealed record VerifiedOutput(string Name, long Bytes, string? PublishedPath);
    private const int CheckpointSegmentLimit = 64;
    private const int RetainedArticleLimit = 256;
    private sealed record Checkpoint(string Identity, int NextArticle, string Name, long Total, long Bytes, uint Crc, uint? ExpectedCrc,
        CheckpointSegment[]? Segments = null, RetainedArticle[]? Retained = null);
    private sealed record CheckpointSegment(int First, int Count, long Bytes, UsenetResumeOrigin? Origin);
    private sealed record RetainedArticle(int Number, long Offset, long Bytes, uint Crc32, uint? ExpectedFileCrc, UsenetResumeOrigin? Origin);

    private static bool ValidCheckpointOrigin(UsenetResumeOrigin? origin) =>
        origin is null || origin.Host is { Length: > 0 and <= 253 } && origin.Port is >= 1 and <= 65535 &&
        origin.RouteId is { Length: > 0 and <= 512 } && Guid.TryParseExact(origin.TransportRunId, "N", out _);

    private static Dictionary<int, RetainedArticle> CheckpointRetainedArticles(Checkpoint? saved, int articleCount, long fileLength)
    {
        var result = new Dictionary<int, RetainedArticle>();
        if (saved?.Retained is not { Length: > 0 and <= RetainedArticleLimit } articles) return result;
        long end = saved.Bytes;
        int number = saved.NextArticle;
        long bound = Math.Min(saved.Total, fileLength);
        foreach (var article in articles)
        {
            if (article is null || article.Number <= number || article.Number > articleCount ||
                article.Offset < end || article.Offset >= bound || article.Bytes <= 0 || article.Bytes > bound - article.Offset ||
                !ValidCheckpointOrigin(article.Origin)) continue;
            result.Add(article.Number, article);
            end = article.Offset + article.Bytes;
            number = article.Number;
        }
        return result;
    }

    private static async Task<uint?> ReadRetainedArticle(FileStream output, RetainedArticle article, uint runningCrc,
        byte[] buffer, CancellationToken token)
    {
        output.Position = article.Offset;
        long remaining = article.Bytes;
        uint crc = uint.MaxValue;
        while (remaining > 0)
        {
            int count = await output.ReadAsync(buffer.AsMemory(0, (int)Math.Min(remaining, buffer.Length)), token);
            if (count == 0) return null;
            for (int index = 0; index < count; index++)
            {
                var value = buffer[index];
                crc = CrcTable[(crc ^ value) & 255] ^ (crc >> 8);
                runningCrc = CrcTable[(runningCrc ^ value) & 255] ^ (runningCrc >> 8);
            }
            remaining -= count;
        }
        return ~crc == article.Crc32 ? runningCrc : null;
    }

    private static CheckpointSegment[] CheckpointSegments(Checkpoint? saved)
    {
        if (saved?.Segments is not { Length: > 0 and <= CheckpointSegmentLimit } segments) return [];
        int previous = segments[0]?.First - 1 ?? -1;
        if (previous < 0 || previous >= saved.NextArticle) return [];
        long remaining = saved.Bytes;
        foreach (var segment in segments)
        {
            if (segment is null || segment.First != previous + 1 || segment.Count < 1 ||
                segment.Count > saved.NextArticle - previous || segment.Bytes < segment.Count || segment.Bytes > remaining)
                return [];
            if (!ValidCheckpointOrigin(segment.Origin)) return [];
            previous += segment.Count;
            remaining -= segment.Bytes;
        }
        return previous == saved.NextArticle && (segments[0].First == 1 ? remaining == 0 : remaining >= segments[0].First - 1)
            ? segments : [];
    }

    internal static bool HasCheckpoint(string staging)
    {
        try
        {
            var parts = Path.Combine(staging, CheckpointDirectory);
            RejectLinkedCheckpoint(staging);
            RejectLinkedCheckpoint(parts);
            if (HasCompletedOutput(staging)) return true;
            return Directory.Exists(parts) && Directory.EnumerateFiles(parts, "*.json").Any();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    internal static bool HasCompletedOutput(string staging) => File.Exists(CompletionPath(staging));

    private static string PrepareCheckpoints(string staging)
    {
        RejectLinkedCheckpoint(staging);
        var parts = Path.Combine(staging, CheckpointDirectory);
        RejectLinkedCheckpoint(parts);
        Directory.CreateDirectory(parts);
        RestoreFinalization(staging, parts);
        foreach (var temporary in Directory.EnumerateDirectories(parts, "PAR2-Repaired-*", SearchOption.TopDirectoryOnly))
        {
            const string prefix = "PAR2-Repaired-";
            string name = Path.GetFileName(temporary);
            if (!name.StartsWith(prefix, StringComparison.Ordinal) || !Guid.TryParseExact(name[prefix.Length..], "N", out _)) continue;
            RejectLinkedCheckpoint(temporary);
            Directory.Delete(temporary, recursive: true);
        }
        return parts;
    }

    private static async Task<Checkpoint?> ReadCheckpoint(string stamp, string identity, int articleCount, FileStream output,
        CancellationToken token)
    {
        RejectLinkedCheckpoint(stamp);
        var info = new FileInfo(stamp);
        if (!info.Exists || info.Length > 1024 * 1024) return null;

        Checkpoint? saved;
        try
        {
            using var input = info.OpenRead();
            saved = JsonSerializer.Deserialize<Checkpoint>(input);
        }
        catch (JsonException) { return null; }

        if (saved is null || saved.Identity != identity || string.IsNullOrEmpty(saved.Name) ||
            saved.NextArticle < 0 || saved.NextArticle > articleCount || saved.Total <= 0 ||
            saved.Bytes < 0 || saved.Bytes > saved.Total || saved.Bytes > output.Length ||
            (saved.NextArticle == 0 ? saved.Bytes != 0 || saved.Retained is not { Length: > 0 } : saved.Bytes == 0) ||
            saved.NextArticle == articleCount && (saved.Bytes != saved.Total || saved.ExpectedCrc is uint expected && ~saved.Crc != expected))
            return null;

        var crc = uint.MaxValue;
        long remaining = saved.Bytes;
        var buffer = new byte[65536];
        while (remaining > 0)
        {
            var count = await output.ReadAsync(buffer.AsMemory(0, (int)Math.Min(remaining, buffer.Length)), token);
            if (count == 0) return null;
            for (int index = 0; index < count; index++)
                crc = CrcTable[(crc ^ buffer[index]) & 255] ^ (crc >> 8);
            remaining -= count;
        }
        return crc == saved.Crc ? saved : null;
    }

    private static void WriteCheckpoint<T>(string stamp, T checkpoint)
    {
        var pending = stamp + ".pending";
        File.Delete(pending);
        using (var output = new FileStream(pending, FileMode.CreateNew, FileAccess.Write))
        {
            JsonSerializer.Serialize(output, checkpoint);
            output.Flush(flushToDisk: true);
        }
        File.Move(pending, stamp, overwrite: true);
    }

    private static FinalizationFile[] PlanFinalization(string staging, ReceivedFile[] files)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var moves = new FinalizationFile[files.Length];
        for (int index = 0; index < files.Length; index++)
        {
            var file = files[index];
            var safe = Engine.SanitizeFileName(file.Name);
            string name = safe;
            if (file.Incomplete && Occupied(name))
                throw new IOException(I18n.Diagnostic("An incomplete NZB file does not have a unique filename for PAR2.", "82a142561f3c"));
            for (int suffix = 1; Occupied(name); suffix++)
            {
                if (suffix > 10000) throw new IOException(I18n.Diagnostic("No unique name was available for an NZB file.", "b8cd3b47423b"));
                name = $"{Path.GetFileNameWithoutExtension(safe)} ({suffix}){Path.GetExtension(safe)}";
            }
            used.Add(name);
            moves[index] = new(index, name);
        }
        return moves;

        bool Occupied(string name)
        {
            var path = Path.Combine(staging, name);
            return used.Contains(name) || File.Exists(path) || Directory.Exists(path);
        }
    }

    private static void RestoreFinalization(string staging, string parts)
    {
        var journal = Path.Combine(parts, FinalizationJournal);
        RejectLinkedCheckpoint(journal);
        var info = new FileInfo(journal);
        if (!info.Exists) return;
        if (info.Length > 32 * 1024 * 1024) throw InvalidFinalization();
        FinalizationFile[]? moves;
        try
        {
            using var input = info.OpenRead();
            moves = JsonSerializer.Deserialize<FinalizationFile[]>(input);
        }
        catch (JsonException) { throw InvalidFinalization(); }
        if (moves is null || moves.Length == 0) throw InvalidFinalization();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int index = 0; index < moves.Length; index++)
        {
            var item = moves[index];
            if (item is null || item.Index != index || string.IsNullOrWhiteSpace(item.Name) || item.Name.Length > 180 ||
                item.Name != Path.GetFileName(item.Name) || item.Name != item.Name.Trim().TrimEnd('.') ||
                item.Name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                item.Name.Equals(CheckpointDirectory, StringComparison.OrdinalIgnoreCase) || !names.Add(item.Name))
                throw InvalidFinalization();
            var source = Path.Combine(staging, item.Name);
            var target = PartPath(parts, index);
            RejectLinkedCheckpoint(source);
            RejectLinkedCheckpoint(target);
            if (Directory.Exists(source) || Directory.Exists(target) || File.Exists(source) && File.Exists(target))
                throw new IOException(I18n.Diagnostic("The Usenet intermediate contains colliding file paths.", "194f20c2eabf"));
        }
        for (int index = 0; index < moves.Length; index++)
        {
            var source = Path.Combine(staging, moves[index].Name);
            if (File.Exists(source)) File.Move(source, PartPath(parts, index));
        }
        File.Delete(journal);

        static string PartPath(string parts, int index) =>
            Path.Combine(parts, index.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".part");

        static IOException InvalidFinalization() => new("The termination of the Usenet intermediate contains invalid information.");
    }

    private static string CompletionPath(string staging) => staging + ".usenet-verified.json";

    private static async Task WriteCompletion(string staging, string name, FinalizationFile[] finalized,
        ReceivedFile[] received, CancellationToken token)
    {
        CompletedFile[] entries = new CompletedFile[finalized.Length];
        byte[] buffer = new byte[65536];
        foreach (var moved in finalized)
        {
            token.ThrowIfCancellationRequested();
            var file = received[moved.Index];
            var path = Path.Combine(staging, moved.Name);
            var actual = await ReadOutputFingerprint(path, buffer, sha256: true, token);
            if (!file.Incomplete && (actual.Bytes != file.Total || actual.Crc32 != file.Crc32))
                throw InvalidCompletedOutput();
            entries[moved.Index] = new(moved.Name, actual.Bytes, actual.Crc32, actual.Sha256);
        }
        token.ThrowIfCancellationRequested();
        WriteCheckpoint(CompletionPath(staging), new CompletionStamp(name, entries, Version: 1, StagingName: Path.GetFileName(staging)));
    }

    internal static async Task<VerifiedOutput?> VerifyCompletedOutput(string staging, CancellationToken token)
    {
        try { return await VerifyCompletedOutputCore(staging, token); }
        catch (CompletedOutputException) { throw; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new CompletedOutputException(I18n.Diagnostic("The finished Usenet output is not readable right now. Share files and try again.", "533b20847a89"),
                changed: false, error);
        }
    }

    private static async Task<VerifiedOutput?> VerifyCompletedOutputCore(string staging, CancellationToken token)
    {
        RejectLinkedCheckpoint(staging);
        var stamp = ReadCompletion(staging);
        if (stamp is null) return null;
        string directory = staging;
        string? published = null;
        if (!Directory.Exists(staging))
        {
            if (!SafeCompletionName(stamp.Destination) || stamp.DirectoryCreatedUtc is not long created)
                throw InvalidCompletedOutput();
            directory = Path.Combine(Path.GetDirectoryName(staging)!, stamp.Destination!);
            RejectLinkedCheckpoint(directory);
            if (!Directory.Exists(directory) || Directory.GetCreationTimeUtc(directory).Ticks != created)
                throw InvalidCompletedOutput();
            published = directory;
        }
        var expected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long bytes = 0;
        byte[] buffer = new byte[65536];
        foreach (var file in stamp.Files)
        {
            token.ThrowIfCancellationRequested();
            if (file is null || !SafeCompletionName(file.Name) ||
                file.Name.Equals(CheckpointDirectory, StringComparison.OrdinalIgnoreCase) || !expected.Add(file.Name) ||
                file.Bytes < 0 || file.Bytes > long.MaxValue - bytes ||
                stamp.Version == 1 && (file.Sha256 is not { Length: 64 } digest || !digest.All(char.IsAsciiHexDigit)))
                throw InvalidCompletedOutput();
            var target = Path.Combine(directory, file.Name);
            var actual = await ReadOutputFingerprint(target, buffer, file.Sha256 is not null, token, file.Bytes);
            if (actual.Bytes != file.Bytes || actual.Crc32 != file.Crc32 ||
                !string.Equals(actual.Sha256, file.Sha256, StringComparison.OrdinalIgnoreCase))
                throw InvalidCompletedOutput();
            bytes += file.Bytes;
        }
        foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
        {
            var leaf = Path.GetFileName(entry);
            if (expected.Contains(leaf) || published is null && leaf.Equals(CheckpointDirectory, StringComparison.OrdinalIgnoreCase)) continue;
            throw InvalidCompletedOutput();
        }
        if (published is null)
        {
            var parts = Path.Combine(staging, CheckpointDirectory);
            RejectLinkedCheckpoint(parts);
            token.ThrowIfCancellationRequested();
            if (Directory.Exists(parts)) Directory.Delete(parts, recursive: true);
        }
        return new(stamp.Name, bytes, published);
    }

    internal static Action<string>? PlanPublication(string staging)
    {
        var stamp = ReadCompletion(staging);
        if (stamp is null) return null;
        RejectLinkedCheckpoint(staging);
        var createdAt = Directory.GetCreationTimeUtc(staging).Ticks;
        string directory = Path.GetDirectoryName(staging)!;
        return target =>
        {
            var leaf = Path.GetFileName(target);
            if (!SafeCompletionName(leaf) || !string.Equals(Path.GetDirectoryName(target), directory, StringComparison.OrdinalIgnoreCase))
                throw new IOException(I18n.Diagnostic("The Usenet output must be in the destination folder of the intermediate status.", "f87a208d441f"));
            WriteCheckpoint(CompletionPath(staging), stamp with { Destination = leaf, DirectoryCreatedUtc = createdAt });
        };
    }

    private static CompletionStamp? ReadCompletion(string staging)
    {
        string path = CompletionPath(staging);
        RejectLinkedCheckpoint(path);
        var info = new FileInfo(path);
        if (!info.Exists) return null;
        if (info.Length > 32 * 1024 * 1024) throw InvalidCompletedOutput();
        try
        {
            using var input = info.OpenRead();
            var stamp = JsonSerializer.Deserialize<CompletionStamp>(input);
            if (stamp?.Name is not { Length: > 0 } name || name != Engine.SanitizeFileName(name) ||
                stamp.Files is not { Length: > 0 and <= 50000 } || stamp.Version is not (0 or 1) ||
                stamp.Version == 1 && !string.Equals(stamp.StagingName, Path.GetFileName(staging), StringComparison.OrdinalIgnoreCase))
                throw InvalidCompletedOutput();
            return stamp;
        }
        catch (JsonException) { throw InvalidCompletedOutput(); }
    }

    private static bool SafeCompletionName(string? leaf) => leaf is { Length: > 0 and <= 180 } &&
        leaf == Path.GetFileName(leaf) && leaf == leaf.Trim().TrimEnd('.') &&
        leaf.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

    internal static CompletedOutputException InvalidCompletedOutput() =>
        new("The finished Usenet output does not fit the test document.", changed: true);

    private static async Task<OutputFingerprint> ReadOutputFingerprint(string path, byte[] buffer, bool sha256,
        CancellationToken token, long? expectedBytes = null)
    {
        RejectLinkedCheckpoint(path);
        try
        {
            await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, buffer.Length,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            if (expectedBytes is long expected && input.Length != expected) throw InvalidCompletedOutput();
            using var hash = sha256 ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null;
            var checksum = new Crc32Accumulator();
            long bytes = 0;
            int count;
            while ((count = await input.ReadAsync(buffer, token)) > 0)
            {
                bytes += count;
                checksum.Append(buffer.AsSpan(0, count));
                hash?.AppendData(buffer, 0, count);
            }
            return new(bytes, checksum.Value, hash is null ? null : Convert.ToHexStringLower(hash.GetHashAndReset()));
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        { throw InvalidCompletedOutput(); }
    }

    internal static void ClearCompletion(string staging)
    {
        if (staging.Length == 0) return;
        string path = CompletionPath(staging);
        try
        {
            File.Delete(path);
            File.Delete(path + ".pending");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private static void RejectLinkedCheckpoint(string path)
    {
        try
        {
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException(I18n.Diagnostic("A linked Usenet intermediate path is not allowed.", "1f3ed18e43f2"));
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
    }
}
