using System.Globalization;
using System.Text.RegularExpressions;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Readers;

namespace MultiTunnelDL.Core;

public sealed class ArchivePasswordException(string message) : IOException(message);

public static partial class ArchiveExtraction
{
    private static readonly Regex SplitNumbered = new(@"^(?<base>.+\.(?:7z|zip))\.(?<index>\d{3,6})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex SplitRar = new(@"^(?<base>.+)\.part(?<index>\d{1,6})\.rar$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex OldRar = new(@"^(?<base>.+)\.r(?<index>\d{2})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex ClassicZip = new(@"^(?<base>.+)\.z(?<index>\d{2,4})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static bool ManagedArchivePath(string path) =>
        path.EndsWith(".rar", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".7z", StringComparison.OrdinalIgnoreCase) ||
        SplitNumbered.IsMatch(Path.GetFileName(path)) || OldRar.IsMatch(Path.GetFileName(path)) || ClassicZip.IsMatch(Path.GetFileName(path));

    private static async Task<ArchiveOperation> ProcessManaged(string archivePath, ArchiveExtractOptions options, CancellationToken token,
        IProgress<(int Files, long Bytes)>? progress, string? password, IEnumerable<string>? savedPasswords, PreviewPage? page,
        bool singleZipOnly)
    {
        var source = Path.GetFullPath(archivePath);
        var (paths, archiveName) = GetVolumePaths(source);
        if (singleZipOnly && paths.Length != 1) throw new IOException(I18n.Diagnostic("The inner ZIP file belongs to a multi-part archive.", "e599dbddfca5"));
        var numbered = SplitNumbered.Match(Path.GetFileName(paths[0]));
        var format = (numbered.Success ? numbered.Groups["base"].Value : paths[^1]).EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? ArchiveType.Zip :
            paths[0].EndsWith(".rar", StringComparison.OrdinalIgnoreCase) ? ArchiveType.Rar : ArchiveType.SevenZip;
        _ = Validate(options);
        var candidates = new[] { password }.Concat(savedPasswords ?? []).Where(value => !string.IsNullOrEmpty(value))
            .Distinct(StringComparer.Ordinal).Take(30).ToArray();
        if (candidates.Any(value => value!.Length > 512))
            throw new FormatException(I18n.Diagnostic("Archive passwords must contain a maximum of 512 characters.", "3933717cb48a"));
        var streams = new List<Stream>();
        try
        {
            foreach (var path in paths)
            {
                var attributes = Existing(path) ?? throw new IOException(I18n.Diagnostic("An archive part is missing.", "3dc1a85cfbd9"));
                if (attributes.HasFlag(FileAttributes.Directory)) throw new IOException(I18n.Diagnostic("An archive part is a folder.", "28959967a567"));
                streams.Add(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous));
            }
            using var diskView = ClassicZip.IsMatch(Path.GetFileName(paths[0])) ? new ClassicZipStream(streams) : null;
            var input = diskView is null ? streams : [diskView];
            bool rarProtectedHeaders = false;
            var rarLayout = format == ArchiveType.Rar ? ReadRar5Layout(input, token, out rarProtectedHeaders) : null;
            var (members, validPassword, layout) = await Inspect(input, format, candidates, options.MaxBytes, token, rarLayout, rarProtectedHeaders);
            var plan = CreatePlan(source, archiveName, options, members, token, paths, createTarget: page is null);
            if (page is not null) return new(Preview: DescribePlan(source, plan, members, page, options));
            var writer = new ExtractWriter(plan, options, progress);
            using var archive = Open(input, format, validPassword, layout);
            var wanted = plan.Targets.ToDictionary(pair => members[pair.Key].Name, pair => (Member: members[pair.Key], Path: pair.Value),
                StringComparer.Ordinal);
            foreach (var (entry, open) in OpenEntries(archive))
            {
                token.ThrowIfCancellationRequested();
                if (entry.Key is not string name || !wanted.Remove(name, out var target)) continue;
                await writer.Write(target.Member, target.Path, open, token);
            }
            if (wanted.Count != 0) throw new IOException(I18n.Diagnostic("An entry could not be found during unpacking.", "d1fdfab128e0"));
            return new(Extracted: writer.Result);
        }
        finally
        {
            foreach (var stream in streams) await stream.DisposeAsync();
        }
    }

    private static async Task<(Member[] Members, string? Password, Rar5Layout? Layout)> Inspect(List<Stream> streams, ArchiveType format,
        string?[] passwords, long limit, CancellationToken token, Rar5Layout? visibleRarLayout, bool rarProtectedHeaders)
    {
        foreach (var candidate in new string?[] { null }.Concat(passwords))
        {
            bool encrypted = rarProtectedHeaders;
            token.ThrowIfCancellationRequested();
            if (encrypted && candidate is null) continue;
            try
            {
                var layout = rarProtectedHeaders
                    ? ReadRar5Layout(streams, token, out _, candidate) ?? throw InvalidRarHeader()
                    : visibleRarLayout;
                var rarProofs = layout?.Proofs;
                using var archive = Open(streams, format, candidate, layout);
                encrypted |= archive.IsEncrypted;
                var entries = archive.Entries.Take(50001).ToArray();
                if (entries.Length > 50000) throw new IOException(I18n.Diagnostic("The archive contains more than 50,000 entries.", "09f16f4276fa"));
                if (!archive.IsComplete) throw new IOException(I18n.Diagnostic("The archive is incomplete. Check if any other archive parts are missing.", "87801ed2b0ed"));
                var members = new Member[entries.Length];
                long size = 0;
                for (int index = 0; index < entries.Length; index++)
                {
                    var entry = entries[index];
                    string name = entry.Key ?? throw new IOException(I18n.Diagnostic("An archive entry has no name.", "589b8eb3b730"));
                    var proof = rarProofs?.GetValueOrDefault(name);
                    if (rarProofs is not null && !entry.IsDirectory && proof is null) throw InvalidRarHeader();
                    encrypted |= entry.IsEncrypted || proof?.Encrypted == true;
                    if (entry.Size < 0 || entry.Size > limit - size)
                        throw new IOException(I18n.Diagnostic("The archive exceeds the set unpacking limit.", "65d3ad0dfd06"));
                    size += entry.Size;
                    var attrib = entry.Attrib ?? 0;
                    var linked = entry.LinkTarget is not null || (attrib & (int)FileAttributes.ReparsePoint) != 0 ||
                        ((attrib >> 16) & 0xf000) == 0xa000;
                    if (linked) throw new IOException(I18n.Diagnostic("The archive contains a file system link.", "3675b51fb406"));
                    // AE-2 ZIP entries can deliberately omit the legacy CRC32.
                    uint? crc = entry.IsDirectory || proof?.Blake2Sp is not null ? null : proof is not null ? proof.Crc : PlainEntryCrc(entry);
                    members[index] = new(name, entry.Size, entry.IsDirectory, false,
                        entry.LastModifiedTime is DateTime modified ? new DateTimeOffset(modified) : DateTimeOffset.UnixEpoch,
                        crc, proof?.Mac is null ? proof?.Blake2Sp : null);
                }
                if (!encrypted) return (members, null, layout);
                if (candidate is null) continue;
                await VerifyProtectedEntries(archive, members, candidate, rarProofs, token);
                return (members, candidate, layout);
            }
            catch (Exception error) when (!token.IsCancellationRequested && (PasswordError(error) ||
                encrypted && candidate is not null && error is (InvalidDataException or ArchiveOperationException)))
            {
                // Try the next supplied password before touching the destination.
            }
        }
        throw new ArchivePasswordException(passwords.Length == 0
            ? "This archive requires a password." : "None of the specified passwords could confirm the archival data.");
    }

    private static IArchive Open(List<Stream> streams, ArchiveType format, string? password, Rar5Layout? layout)
    {
        if (layout?.JoinedVolumes is { } joined) streams = [new Rar5JoinedStream(joined)];
        foreach (var stream in streams) stream.Position = 0;
        var options = ReaderOptions.ForExternalStream.WithPassword(password);
        return format switch
        {
            ArchiveType.Zip => SharpCompress.Archives.Zip.ZipArchive.OpenArchive(streams, options),
            ArchiveType.Rar => SharpCompress.Archives.Rar.RarArchive.OpenArchive(streams, options),
            _ => SharpCompress.Archives.SevenZip.SevenZipArchive.OpenArchive(streams, options)
        };
    }

    private static uint? PlainEntryCrc(IEntry entry)
    {
        long crc = entry.Crc;
        return crc is >= 0 and <= uint.MaxValue && !(entry.IsEncrypted && crc == 0) ? (uint)crc : null;
    }

    private static async Task VerifyProtectedEntries(IArchive archive, Member[] members, string password,
        Dictionary<string, Rar5Proof>? rarProofs, CancellationToken token)
    {
        var expected = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int index = 0; index < members.Length; index++)
            if (!members[index].Folder && !expected.TryAdd(members[index].Name, index))
                throw new IOException(I18n.Diagnostic("Duplicate archive entries.", "4a1d3ba6ac64"));
        byte[] buffer = new byte[65536];
        foreach (var (entry, open) in OpenEntries(archive))
        {
            token.ThrowIfCancellationRequested();
            if (entry.IsDirectory) continue;
            if (entry.Key is not string name || !expected.Remove(name, out int index))
                throw new IOException(I18n.Diagnostic("Duplicate or missing archive entries.", "f2eed88f6e3a"));
            var member = members[index];
            var proof = rarProofs?.GetValueOrDefault(name);
            if (proof is { Encrypted: true, Crc: null, Blake2Sp: null })
                throw new IOException(I18n.Diagnostic("This encrypted RAR5 record does not have a supported proof of integrity.", "dc6337c48148"));
            using var stream = open();
            var checksum = member.Crc32 is not null ? new Crc32Accumulator() : null;
            var blake2Sp = proof?.Blake2Sp is not null ? new Blake2Sp() : null;
            long length = 0;
            int count;
            while ((count = await stream.ReadAsync(buffer, token)) > 0)
            {
                length += count;
                if (length > member.Length) throw new IOException(I18n.Diagnostic("An unpacked archive entry is too large.", "dc41bb59417b"));
                checksum?.Append(buffer.AsSpan(0, count));
                blake2Sp?.Append(buffer.AsSpan(0, count));
            }
            if (length != member.Length) throw InvalidProtectedEntry();
            if (proof?.Blake2Sp is { } expectedDigest && blake2Sp is not null)
            {
                byte[] actual = blake2Sp.Finish();
                if (!MatchesRar5Digest(actual, expectedDigest, proof.Mac, password)) throw InvalidProtectedEntry();
                members[index] = member with { Blake2Sp = actual };
            }
            else if (checksum is not null)
            {
                uint actual = proof?.Mac is { } mac ? Rar5Checksum(checksum.Value, mac, password) : checksum.Value;
                if (actual != member.Crc32) throw InvalidProtectedEntry();
                members[index] = member with { Crc32 = checksum.Value };
            }
        }
        if (expected.Count != 0) throw new IOException(I18n.Diagnostic("The archive contains incomplete entries.", "acbfc27c41e3"));
    }

    private static ArchivePasswordException InvalidProtectedEntry() =>
        new("The integrity check of the protected archive file failed.");

    private static IEnumerable<(IEntry Entry, Func<Stream> Open)> OpenEntries(IArchive archive)
    {
        if (archive.IsSolid || archive.Type == ArchiveType.SevenZip)
        {
            using var reader = archive.ExtractAllEntries();
            while (reader.MoveToNextEntry()) yield return (reader.Entry, reader.OpenEntryStream);
        }
        else
        {
            foreach (var entry in archive.Entries) yield return (entry, entry.OpenEntryStream);
        }
    }

    private static bool PasswordError(Exception error) => error is ArchivePasswordException or CryptographicException or System.Security.Cryptography.CryptographicException ||
        error.GetType().Name.Contains("Password", StringComparison.OrdinalIgnoreCase) ||
        error.Message.Contains("password", StringComparison.OrdinalIgnoreCase);

    internal static string[] RetryVolumePaths(string input) => GetVolumePaths(LocalShareFiles.ValidatePath(input)).Paths;

    private static (string[] Paths, string Name) GetVolumePaths(string source)
    {
        var filename = Path.GetFileName(source);
        var series = SplitNumbered.Match(filename);
        if (series.Success)
            return (Series(SplitNumbered, series.Groups["base"].Value, 1), Path.GetFileNameWithoutExtension(series.Groups["base"].Value));
        series = ClassicZip.Match(filename);
        if (series.Success || source.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            var stem = series.Success ? series.Groups["base"].Value : Path.GetFileNameWithoutExtension(filename);
            var siblings = Series(ClassicZip, stem, 1, optional: !series.Success);
            var last = series.Success ? Path.Combine(Path.GetDirectoryName(source)!, stem + ".zip") : source;
            return ([.. siblings, last], stem);
        }
        series = SplitRar.Match(filename);
        if (series.Success)
            return (Series(SplitRar, series.Groups["base"].Value, 1), series.Groups["base"].Value);
        series = OldRar.Match(filename);
        if (series.Success || source.EndsWith(".rar", StringComparison.OrdinalIgnoreCase))
        {
            var stem = series.Success ? series.Groups["base"].Value : Path.GetFileNameWithoutExtension(filename);
            var siblings = Series(OldRar, stem, 0, optional: true);
            var first = series.Success ? Path.Combine(Path.GetDirectoryName(source)!, stem + ".rar") : source;
            return ([first, .. siblings], stem);
        }
        return ([source], Path.GetFileNameWithoutExtension(filename));

        string[] Series(Regex regex, string stem, int start, bool optional = false)
        {
            var volumes = Directory.EnumerateFiles(Path.GetDirectoryName(source)!, stem + ".*", SearchOption.TopDirectoryOnly)
                .Select(path => (Path: path, Match: regex.Match(Path.GetFileName(path))))
                .Where(item => item.Match.Success && item.Match.Groups["base"].Value.Equals(stem, StringComparison.OrdinalIgnoreCase))
                .Take(1025).Select(item => (item.Path, Index: int.Parse(item.Match.Groups["index"].Value, CultureInfo.InvariantCulture)))
                .OrderBy(item => item.Index).ToArray();
            if (volumes.Length == 0 && optional) return [];
            if (volumes.Length is 0 or > 1024 || volumes.Where((item, index) => item.Index != index + start).Any())
                throw new IOException(I18n.Diagnostic("In the order of the archive parts, a part or a number appears twice.", "ba7d4c0d936a"));
            return volumes.Select(item => item.Path).ToArray();
        }
    }
}
