using System.Globalization;
using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace MultiTunnelDL.Core;

public enum ArchiveConflict { Stop, Skip, Rename, Replace }
public sealed record ArchiveExtractOptions(string? Folder = null, bool Subfolder = true, string SubfolderPattern = "{archive}",
    int MinimumFiles = 0, int MinimumFolders = 0, int MinimumItems = 0, bool PreserveTime = true,
    ArchiveConflict OnConflict = ArchiveConflict.Stop, string[]? Excludes = null, long MaxBytes = 8L * 1024 * 1024 * 1024)
{
    public bool ExtractNestedZip { get; init; }
    internal bool VerifyExistingFiles { get; init; }
    internal string? ExpectedPreviewRevision { get; init; }
}

public sealed record ArchiveExtractResult(string Folder, int Files, int Folders, int Excluded, int Skipped, long Bytes)
{
    public string[]? NestedFolders { get; init; }
    internal int VerifiedExistingFiles { get; init; }
    internal long DeclaredBytes { get; init; }
    internal string[] NestedZipInputs { get; init; } = [];
}

public sealed record ArchivePreviewEntry(string Entry, string Target, long Bytes, bool Folder, bool Exists, bool ArchiveName)
{
    public string? OutputTarget { get; init; }
    public string Action { get; init; } = "create";
}
public sealed record ArchivePreviewVolume(string Name, long Bytes, DateTimeOffset LastWriteAt);

public sealed record ArchiveExtractionPreview(string Archive, string Destination, int Files, int Folders, int Excluded,
    long PlannedBytes, int TotalEntries, int Offset, ArchivePreviewEntry[] Entries)
{
    public string Revision { get; init; } = "";
    public int? NextOffset { get; init; }
    public int Conflicts { get; init; }
    public int Blocked { get; init; }
    public long BytesToWrite { get; init; }
    public bool FitsFreeSpace { get; init; }
    public bool ExtractNestedZip { get; init; }
    public ArchivePreviewVolume[] Volumes { get; init; } = [];
    public bool CanExtract => Blocked == 0 && FitsFreeSpace;
}

public sealed class ArchivePreviewChangedException(string? currentRevision = null) : IOException(
    "Archive, options or destination assignment have been changed since the preview.")
{
    public string? CurrentRevision { get; } = currentRevision;
}

public static partial class ArchiveExtraction
{
    private sealed record Member(string Name, long Length, bool Folder, bool Linked, DateTimeOffset Modified, uint? Crc32, byte[]? Blake2Sp = null);
    private sealed record Item(int Index, Member Member, string[] Parts);
    private enum TargetAction { Create, Keep, Skip, Rename, Replace, Verify, Blocked }
    private sealed record TargetState(FileAttributes Attributes, long Length, long Modified, long Created);
    private sealed record TargetReview(TargetState? Existing, string? Output, TargetAction Action);
    private sealed record VolumeReview(string Path, TargetState State);
    private sealed record Plan(string Root, Dictionary<int, string> Targets, HashSet<string> ReservedNames, int Files, int Folders,
        int Excluded, long PlannedBytes, long BytesToWrite, bool FitsFreeSpace, string? Revision, IReadOnlyDictionary<string, TargetReview> Reviews,
        VolumeReview[] Volumes);
    private sealed record PreviewPage(int Offset, int Limit);
    private sealed record ArchiveOperation(ArchiveExtractResult? Extracted = null, ArchiveExtractionPreview? Preview = null);
    private static readonly string[] Reserved = ["CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        .. Enumerable.Range(0, 10).SelectMany(number => new[] { $"COM{number}", $"LPT{number}" }),
        "COM¹", "COM²", "COM³", "LPT¹", "LPT²", "LPT³"];

    public static async Task<ArchiveExtractResult> ExtractZip(string archivePath, ArchiveExtractOptions options,
        CancellationToken token, IProgress<(int Files, long Bytes)>? progress = null)
    {
        var source = Path.GetFullPath(archivePath);
        if (!Path.GetExtension(source).Equals(".zip", StringComparison.OrdinalIgnoreCase))
            throw new FormatException(I18n.Diagnostic("A ZIP file is required for this unpacking function.", "3c13680eaab7"));
        using var archive = ZipFile.OpenRead(source);
        if (archive.Entries.Count > 50000) throw new IOException(I18n.Diagnostic("The ZIP contains more than 50,000 entries.", "0cb0f720a385"));
        var members = archive.Entries.Select(entry => new Member(entry.FullName, entry.Length,
            entry.FullName.Replace('\\', '/').EndsWith('/'), ((entry.ExternalAttributes >> 16) & 0xf000) == 0xa000 ||
            (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0, entry.LastWriteTime, entry.Crc32)).ToArray();
        var plan = CreatePlan(source, Path.GetFileNameWithoutExtension(source), options, members, token);
        var writer = new ExtractWriter(plan, options, progress);
        foreach (var pair in plan.Targets)
            await writer.Write(members[pair.Key], pair.Value, archive.Entries[pair.Key].Open, token);
        return await ExtractNestedZips(writer.Result, options, token, progress, null, null);
    }

    public static bool IsSupported(string path) =>
        path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".tar", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".tgz", StringComparison.OrdinalIgnoreCase) ||
        ManagedArchivePath(path);

    internal static bool IsAutomaticArchive(string path, bool additionalFormats, bool splitZip = false)
    {
        if (path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            return splitZip || !File.Exists(Path.ChangeExtension(path, ".z01"));
        if (!additionalFormats || !IsSupported(path)) return false;
        var filename = Path.GetFileName(path);
        if (SplitNumbered.IsMatch(filename) || SplitRar.IsMatch(filename) || OldRar.IsMatch(filename) ||
            ClassicZip.IsMatch(filename)) return false;
        return !path.EndsWith(".rar", StringComparison.OrdinalIgnoreCase) || !File.Exists(Path.ChangeExtension(path, ".r00"));
    }

    internal static string[] AutomaticArchiveInputs(IEnumerable<string> files, bool additionalFormats, bool splitZip)
    {
        var paths = files.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        var available = paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var split = paths.Where(path => ClassicZip.IsMatch(Path.GetFileName(path)))
            .ToLookup(path => Path.ChangeExtension(path, ".zip"), StringComparer.OrdinalIgnoreCase);
        return paths.Where(path =>
        {
            if (ClassicZip.IsMatch(Path.GetFileName(path)))
            {
                string final = Path.ChangeExtension(path, ".zip");
                // Select one representative when the final volume is absent, so the job can report it.
                return splitZip && !available.Contains(final) && split[final].First() == path;
            }
            if (path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && split.Contains(path)) return splitZip;
            return IsAutomaticArchive(path, additionalFormats, splitZip);
        }).ToArray();
    }

    internal static string[] UniqueArchiveRetryInputs(IEnumerable<string> paths)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        foreach (string path in paths)
        {
            bool part = ClassicZip.IsMatch(Path.GetFileName(path));
            string canonical = part ? Path.ChangeExtension(path, ".zip") : path;
            if (seen.Add(canonical)) result.Add(part && File.Exists(canonical) ? canonical : path);
        }
        return result.ToArray();
    }

    public static async Task<ArchiveExtractResult> Extract(string archivePath, ArchiveExtractOptions options, CancellationToken token,
        IProgress<(int Files, long Bytes)>? progress = null, string? password = null, IEnumerable<string>? savedPasswords = null,
        string? expectedRevision = null)
    {
        if (expectedRevision is not null) options = options with { ExpectedPreviewRevision = ValidateRevision(expectedRevision) };
        var result = (await ProcessArchive(archivePath, options, token, progress, password, savedPasswords, null)).Extracted!;
        return await ExtractNestedZips(result, options, token, progress, password, savedPasswords);
    }

    private static async Task<ArchiveExtractResult> ExtractNestedZips(ArchiveExtractResult result, ArchiveExtractOptions options,
        CancellationToken token, IProgress<(int Files, long Bytes)>? progress, string? password, IEnumerable<string>? savedPasswords)
    {
        if (result.NestedZipInputs.Length == 0) return result;
        if (result.NestedZipInputs.Length > 16) throw new IOException(I18n.Diagnostic("A maximum of 16 nested ZIP files can be processed in an archive.", "eaf53eda329f"));
        var nestedFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var input in result.NestedZipInputs)
        {
            token.ThrowIfCancellationRequested();
            if (result.DeclaredBytes >= options.MaxBytes)
                throw new IOException(I18n.Diagnostic("The common unpacking limit for the archive and its ZIP files has been reached.", "506cdb41ee65"));
            var childOptions = options with
            {
                Folder = Path.GetDirectoryName(input), Subfolder = true, SubfolderPattern = "{archive}",
                MinimumFiles = 0, MinimumFolders = 0, MinimumItems = 0, ExtractNestedZip = false,
                OnConflict = ArchiveConflict.Stop, MaxBytes = options.MaxBytes - result.DeclaredBytes, ExpectedPreviewRevision = null
            };
            try
            {
                var childPath = LocalShareFiles.ValidatePath(input);
                var child = (await ProcessArchive(childPath, childOptions, token,
                    progress is null ? null : new CombinedArchiveProgress(result.Files, result.Bytes, progress),
                    password, savedPasswords, null, singleZipOnly: true)).Extracted!;
                nestedFolders.Add(child.Folder);
                result = result with
                {
                    Files = result.Files + child.Files, Folders = result.Folders + child.Folders,
                    Excluded = result.Excluded + child.Excluded, Skipped = result.Skipped + child.Skipped,
                    Bytes = result.Bytes + child.Bytes, VerifiedExistingFiles = result.VerifiedExistingFiles + child.VerifiedExistingFiles,
                    DeclaredBytes = result.DeclaredBytes + child.DeclaredBytes
                };
            }
            catch (ArchivePasswordException error)
            { throw new ArchivePasswordException($"{Path.GetFileName(input)} · {error.Message}"); }
            catch (IOException error)
            { throw new IOException($"{Path.GetFileName(input)} · {error.Message}", error); }
        }
        return result with { NestedFolders = nestedFolders.Order(StringComparer.OrdinalIgnoreCase).ToArray(), NestedZipInputs = [] };
    }

    private sealed class CombinedArchiveProgress(int files, long bytes, IProgress<(int Files, long Bytes)> target)
        : IProgress<(int Files, long Bytes)>
    {
        public void Report((int Files, long Bytes) value) => target.Report((files + value.Files, bytes + value.Bytes));
    }

    public static async Task<ArchiveExtractionPreview> Preview(string archivePath, ArchiveExtractOptions options, CancellationToken token,
        int offset = 0, int limit = 100, string? password = null, IEnumerable<string>? savedPasswords = null,
        string? expectedRevision = null)
    {
        if (expectedRevision is not null) options = options with { ExpectedPreviewRevision = ValidateRevision(expectedRevision) };
        if (offset < 0 || limit is < 1 or > 500)
            throw new FormatException(I18n.Diagnostic("The archive preview needs a non-negative start index and a limit of 1 to 500.", "beab957e07e5"));
        var source = LocalShareFiles.ValidatePath(archivePath);
        if (options.Folder is { } target) options = options with { Folder = LocalShareFiles.ValidateVolumePath(target) };
        return (await ProcessArchive(source, options, token, null, password, savedPasswords, new(offset, limit))).Preview!;
    }

    private static Task<ArchiveOperation> ProcessArchive(string source, ArchiveExtractOptions options, CancellationToken token,
        IProgress<(int Files, long Bytes)>? progress, string? password, IEnumerable<string>? savedPasswords, PreviewPage? page,
        bool singleZipOnly = false) =>
        ManagedArchivePath(source) || source.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
            ? ProcessManaged(source, options, token, progress, password, savedPasswords, page, singleZipOnly)
            : ProcessTar(source, options, token, progress, page);

    private static ArchiveExtractionPreview DescribePlan(string source, Plan plan, IReadOnlyList<Member> members, PreviewPage page, ArchiveExtractOptions options)
    {
        var entries = plan.Targets.Skip(page.Offset).Take(page.Limit).Select(pair =>
        {
            var member = members[pair.Key];
            var review = plan.Reviews[pair.Value];
            return new ArchivePreviewEntry(member.Name, pair.Value, member.Length, member.Folder, review.Existing is not null,
                !member.Folder && IsSupported(member.Name))
            { OutputTarget = review.Output, Action = review.Action.ToString().ToLowerInvariant() };
        }).ToArray();
        return new(source, plan.Root, plan.Files, plan.Folders, plan.Excluded, plan.PlannedBytes, plan.Targets.Count, page.Offset, entries)
        {
            Revision = plan.Revision!,
            NextOffset = (long)page.Offset + entries.Length < plan.Targets.Count ? page.Offset + entries.Length : null,
            Conflicts = plan.Reviews.Values.Count(review => review.Action is TargetAction.Skip or TargetAction.Rename or TargetAction.Replace or TargetAction.Blocked),
            Blocked = plan.Reviews.Values.Count(review => review.Action == TargetAction.Blocked),
            BytesToWrite = plan.BytesToWrite, FitsFreeSpace = plan.FitsFreeSpace, ExtractNestedZip = options.ExtractNestedZip,
            Volumes = plan.Volumes.Select(volume => new ArchivePreviewVolume(Path.GetFileName(volume.Path), volume.State.Length,
                new DateTimeOffset(volume.State.Modified, TimeSpan.Zero))).ToArray()
        };
    }

    private static string ValidateRevision(string revision) => revision.Length == 64 && revision.All(Uri.IsHexDigit) ? revision :
        throw new FormatException(I18n.Diagnostic("The archival revision must consist of 64 hexadecimal characters.", "ec01003fc73e"));

    private static async Task<ArchiveOperation> ProcessTar(string archivePath, ArchiveExtractOptions options,
        CancellationToken token, IProgress<(int Files, long Bytes)>? progress, PreviewPage? page)
    {
        var source = Path.GetFullPath(archivePath);
        bool gzip = source.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase) || source.EndsWith(".tgz", StringComparison.OrdinalIgnoreCase);
        if (!gzip && !source.EndsWith(".tar", StringComparison.OrdinalIgnoreCase))
            throw new FormatException(I18n.Diagnostic("Support is provided for ZIP, TAR, TAR.GZ and TGZ.", "24085e464625"));
        await using var archive = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous);
        List<Member> members = [];
        long declared = 0;
        _ = Validate(options);
        using (var compressed = gzip ? new GZipStream(archive, CompressionMode.Decompress, leaveOpen: true) : null)
        await using (var reader = new TarReader((Stream?)compressed ?? archive, leaveOpen: true))
        {
            while (await reader.GetNextEntryAsync(copyData: false, token) is { } entry)
            {
                var member = Describe(entry);
                if (member.Length < 0 || member.Length > options.MaxBytes - declared || members.Count >= 50000)
                    throw new IOException(I18n.Diagnostic("The TAR archive exceeds the entry or unpacking limit.", "dbe87b25dfcc"));
                if (member.Linked) throw new IOException(I18n.Diagnostic("The TAR archive contains a link or special file type.", "59dbf4eaa084"));
                declared += member.Length;
                members.Add(member);
            }
        }
        var name = Path.GetFileNameWithoutExtension(source);
        if (source.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase)) name = Path.GetFileNameWithoutExtension(name);
        var plan = CreatePlan(source, name, options, members, token, createTarget: page is null);
        if (page is not null) return new(Preview: DescribePlan(source, plan, members, page, options));
        var writer = new ExtractWriter(plan, options, progress);
        archive.Position = 0;
        using var body = gzip ? new GZipStream(archive, CompressionMode.Decompress, leaveOpen: true) : null;
        await using var entries = new TarReader((Stream?)body ?? archive, leaveOpen: true);
        for (int index = 0; index < members.Count; index++)
        {
            var entry = await entries.GetNextEntryAsync(copyData: false, token);
            if (entry is null || Describe(entry) != members[index]) throw new IOException(I18n.Diagnostic("The TAR content list has changed.", "5d6320650e98"));
            if (plan.Targets.TryGetValue(index, out var target))
                await writer.Write(members[index], target, () => entry.DataStream ?? Stream.Null, token, leaveInputOpen: true);
        }
        return new(Extracted: writer.Result);

        static Member Describe(TarEntry entry) => new(entry.Name, entry.Length, entry.EntryType == TarEntryType.Directory,
            entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile or TarEntryType.Directory), entry.ModificationTime, null);
    }

    internal static Regex[] Validate(ArchiveExtractOptions options)
    {
        if (options.MaxBytes <= 0 || options.MinimumFiles < 0 || options.MinimumFolders < 0 || options.MinimumItems < 0 ||
            !Enum.IsDefined(options.OnConflict))
            throw new FormatException(I18n.Diagnostic("Unpacking limits or conflict mode are invalid.", "89856c689d43"));
        if (options.Folder is string directory && !Path.IsPathFullyQualified(directory))
            throw new FormatException(I18n.Diagnostic("The destination folder must be an absolute path.", "9960a322996a"));
        var patterns = (options.Excludes ?? []).Select(line => line.Trim()).Where(line => line.Length != 0 && !line.StartsWith("##", StringComparison.Ordinal))
            .ToArray();
        if (patterns.Length > 100 || patterns.Any(pattern => pattern.Length > 500))
            throw new FormatException(I18n.Diagnostic("Up to 100 exclusions with 500 characters are possible.", "26b5561b86b8"));
        if (options.Subfolder)
        {
            var example = options.SubfolderPattern.Replace("{archive}", "Archive", StringComparison.Ordinal)
                .Replace("{date}", "2026-01-01", StringComparison.Ordinal);
            if (example.IndexOfAny(['{', '}']) >= 0)
                throw new FormatException("Use {archive} and {date} as subfolder placeholders.");
            ValidateName(example);
        }
        return patterns.Select(pattern => new Regex(pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50))).ToArray();
    }

    private static Plan CreatePlan(string source, string archiveName, ArchiveExtractOptions options, IReadOnlyList<Member> entries,
        CancellationToken token, IReadOnlyList<string>? volumePaths = null, bool createTarget = true)
    {
        var exclusions = Validate(options);
        var root = Path.GetFullPath(options.Folder ?? Path.GetDirectoryName(source)!);
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        List<Item> included = [];
        int excluded = 0;
        long bytesExpected = 0;
        for (int index = 0; index < entries.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            var member = entries[index];
            if (member.Linked)
                throw new IOException(I18n.Diagnostic("The archive contains a file system link.", "3675b51fb406"));
            var raw = member.Name.Replace('\\', '/');
            if (member.Folder && raw.EndsWith('/')) raw = raw[..^1];
            while (raw.StartsWith("./", StringComparison.Ordinal)) raw = raw[2..];
            if (member.Folder && raw is "." or "") continue;
            var parts = raw.Split('/');
            foreach (var part in parts) ValidateName(part);
            if (exclusions.Any(pattern => pattern.IsMatch(raw))) { excluded++; continue; }
            for (int depth = 1; depth < parts.Length; depth++) directories.Add(string.Join('/', parts.Take(depth)));
            if (member.Folder)
            {
                if (directories.Add(raw)) included.Add(new(index, member, parts));
                continue;
            }
            if (!files.Add(raw)) throw new IOException(I18n.Diagnostic("The archive contains several files with the same destination path.", "6ec613932361"));
            if (member.Length < 0 || member.Length > options.MaxBytes - bytesExpected)
                throw new IOException(I18n.Diagnostic("The archive exceeds the set unpacking limit.", "65d3ad0dfd06"));
            bytesExpected += member.Length;
            included.Add(new(index, member, parts));
        }

        if (files.Overlaps(directories)) throw new IOException(I18n.Diagnostic("An archive path designates a file and a folder at the same time.", "91059c5795fc"));
        var topFiles = files.Count(path => !path.Contains('/'));
        var topFolders = directories.Count(path => !path.Contains('/'));
        if (options.Subfolder && topFiles >= options.MinimumFiles && topFolders >= options.MinimumFolders &&
            topFiles + topFolders >= options.MinimumItems)
        {
            var name = options.SubfolderPattern.Replace("{archive}", archiveName, StringComparison.Ordinal)
                .Replace("{date}", DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), StringComparison.Ordinal);
            ValidateName(name);
            root = Path.Combine(root, name);
        }
        EnsureDirectory(root, create: false);
        var planned = included.Select(item => (Item: item, Path: Target(root, item.Parts))).ToArray();
        var reserved = files.Union(directories, StringComparer.OrdinalIgnoreCase).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool capture = !createTarget || options.ExpectedPreviewRevision is not null;
        var reviews = new Dictionary<string, TargetReview>(StringComparer.OrdinalIgnoreCase);
        string? blocked = null;
        long bytesToWrite = bytesExpected;
        foreach (var item in planned)
        {
            token.ThrowIfCancellationRequested();
            var path = item.Path;
            if (path.Equals(source, StringComparison.OrdinalIgnoreCase) || volumePaths?.Contains(path, StringComparer.OrdinalIgnoreCase) == true)
                throw new IOException(I18n.Diagnostic("The archive would overwrite itself or a part of the archive.", "1d0d9396820a"));
            EnsureDirectory(Path.GetDirectoryName(path)!, create: false);
            var attributes = Existing(path);
            var member = item.Item.Member;
            var action = ConflictAction(member, attributes, options);
            string? output = path;
            switch (action)
            {
                case TargetAction.Blocked:
                    blocked ??= path;
                    output = null;
                    bytesToWrite -= member.Length;
                    break;
                case TargetAction.Verify:
                    if (new FileInfo(path).Length != member.Length) throw DifferentOutput(path);
                    bytesToWrite -= member.Length;
                    break;
                case TargetAction.Skip:
                    output = null;
                    bytesToWrite -= member.Length;
                    break;
                case TargetAction.Rename when capture:
                    output = NextFreeName(path, reserved, root);
                    reserved.Add(Path.GetRelativePath(root, output).Replace('\\', '/'));
                    break;
            }
            if (capture) reviews.Add(path, new(ReadTarget(path, attributes), output, action));
        }

        bool fits = new DriveInfo(Path.GetPathRoot(root)!).AvailableFreeSpace >= bytesToWrite;
        var targets = planned.ToDictionary(item => item.Item.Index, item => item.Path);
        VolumeReview[] volumes = capture ? (volumePaths ?? [source]).Select(path => new VolumeReview(path,
            ReadTarget(path, Existing(path)) ?? throw new ArchivePreviewChangedException())).ToArray() : [];
        var revision = capture ? ArchiveRevision(source, root, volumes, options, entries, targets, reviews, token) : null;
        if (options.ExpectedPreviewRevision is { } expected && !string.Equals(revision, expected, StringComparison.OrdinalIgnoreCase))
            throw new ArchivePreviewChangedException(revision);
        if (createTarget)
        {
            if (blocked is not null) throw new IOException($"{I18n.Diagnostic("The unpacking goal already exists:", "3c77934275f7")} {blocked}");
            if (!fits) throw new IOException(I18n.Diagnostic("There is too little free space on the target drive.", "df2169e05075"));
            EnsureDirectory(root, create: true);
        }
        return new(root, targets, reserved, files.Count, directories.Count, excluded, bytesExpected, bytesToWrite, fits, revision, reviews, volumes);
    }

    private static TargetAction ConflictAction(Member member, FileAttributes? attributes, ArchiveExtractOptions options)
    {
        if (attributes is null) return TargetAction.Create;
        if (attributes.Value.HasFlag(FileAttributes.Directory) != member.Folder) return TargetAction.Blocked;
        if (member.Folder) return TargetAction.Keep;
        if (options.VerifyExistingFiles) return TargetAction.Verify;
        return options.OnConflict switch
        {
            ArchiveConflict.Skip => TargetAction.Skip,
            ArchiveConflict.Rename => TargetAction.Rename,
            ArchiveConflict.Replace => TargetAction.Replace,
            _ => TargetAction.Blocked
        };
    }

    private static TargetState? ReadTarget(string path, FileAttributes? attributes)
    {
        if (attributes is null) return null;
        // Sibling directory changes must not invalidate an otherwise unchanged extraction plan.
        if (attributes.Value.HasFlag(FileAttributes.Directory)) return new(attributes.Value, 0, 0, 0);
        var info = new FileInfo(path);
        return new(attributes.Value, info.Length, info.LastWriteTimeUtc.Ticks, info.CreationTimeUtc.Ticks);
    }

    private static string ArchiveRevision(string source, string root, IReadOnlyList<VolumeReview> volumes, ArchiveExtractOptions options,
        IReadOnlyList<Member> entries, Dictionary<int, string> targets, IReadOnlyDictionary<string, TargetReview> reviews, CancellationToken token)
    {
        using var sha = SHA256.Create();
        using var digest = new CryptoStream(Stream.Null, sha, CryptoStreamMode.Write);
        using var writer = new BinaryWriter(digest, Encoding.UTF8, leaveOpen: true);
        writer.Write("archive-preview-v1");
        writer.Write(source);
        writer.Write(root);
        writer.Write(options.PreserveTime);
        writer.Write(options.ExtractNestedZip);
        writer.Write(options.MaxBytes);
        writer.Write((int)options.OnConflict);
        writer.Write((int)volumes.Count);
        foreach (var volume in volumes)
        {
            writer.Write(volume.Path);
            WriteTarget(volume.State);
        }
        writer.Write(entries.Count);
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            writer.Write(entry.Name);
            writer.Write(entry.Length);
            writer.Write(entry.Folder);
            writer.Write(entry.Modified.UtcTicks);
            writer.Write(entry.Crc32 is not null);
            if (entry.Crc32 is uint crc) writer.Write(crc);
            writer.Write(entry.Blake2Sp?.Length ?? 0);
            if (entry.Blake2Sp is { } hash) writer.Write(hash);
        }
        writer.Write(targets.Count);
        foreach (var (index, target) in targets)
        {
            token.ThrowIfCancellationRequested();
            var review = reviews[target];
            writer.Write(index);
            writer.Write(target);
            writer.Write((int)review.Action);
            writer.Write(review.Output ?? "");
            WriteTarget(review.Existing);
        }
        writer.Flush();
        digest.FlushFinalBlock();
        return Convert.ToHexStringLower(sha.Hash!);

        void WriteTarget(TargetState? file)
        {
            writer.Write(file is not null);
            if (file is null) return;
            writer.Write((int)file.Attributes);
            writer.Write(file.Length);
            writer.Write(file.Modified);
            writer.Write(file.Created);
        }
    }

    private sealed class ExtractWriter(Plan plan, ArchiveExtractOptions options, IProgress<(int Files, long Bytes)>? progress)
    {
        private readonly byte[] buffer = new byte[65536];
        private int written;
        private int skipped;
        private int verifiedExisting;
        private byte[]? comparison;
        private long bytes;
        private readonly List<string> nestedZip = [];

        public ArchiveExtractResult Result => new(plan.Root, written, plan.Folders, plan.Excluded, skipped, bytes)
        {
            VerifiedExistingFiles = verifiedExisting, DeclaredBytes = plan.PlannedBytes,
            NestedZipInputs = nestedZip.Where(file => !File.Exists(Path.ChangeExtension(file, ".z01"))).ToArray()
        };

        public async Task Write(Member item, string target, Func<Stream> open, CancellationToken token, bool leaveInputOpen = false)
        {
            token.ThrowIfCancellationRequested();
            var reviewed = plan.Reviews.GetValueOrDefault(target);
            if (reviewed is not null) VerifyTarget(target, reviewed);
            if (item.Folder) { EnsureDirectory(target, create: true); return; }
            if (reviewed?.Action == TargetAction.Skip) { skipped++; return; }
            if (reviewed?.Action == TargetAction.Verify)
            {
                await VerifyExisting(item, target, open, token, leaveInputOpen);
                verifiedExisting++;
                TrackNestedZip(target);
                return;
            }
            EnsureDirectory(Path.GetDirectoryName(target)!, create: true);
            var path = reviewed?.Output ?? target;
            if (reviewed is null && Existing(path) is FileAttributes attributes)
            {
                if (attributes.HasFlag(FileAttributes.Directory))
                    throw new IOException($"{I18n.Diagnostic("The unpacking goal already exists:", "3c77934275f7")} {path}");
                if (options.VerifyExistingFiles)
                {
                    await VerifyExisting(item, path, open, token, leaveInputOpen);
                    verifiedExisting++;
                    TrackNestedZip(path);
                    return;
                }
                if (options.OnConflict == ArchiveConflict.Stop) throw new IOException($"{I18n.Diagnostic("The unpacking goal already exists:", "3c77934275f7")} {path}");
                if (options.OnConflict == ArchiveConflict.Skip) { skipped++; return; }
                if (options.OnConflict == ArchiveConflict.Rename) path = NextFreeName(path, plan.ReservedNames, plan.Root);
            }
            var temporary = Path.Combine(Path.GetDirectoryName(path)!, ".dna-unzip-" + Guid.NewGuid().ToString("N"));
            try
            {
                var input = open();
                await using var ownership = leaveInputOpen ? null : input;
                using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
                {
                    long count = 0;
                    var checksum = item.Crc32.HasValue ? new Crc32Accumulator() : null;
                    var digest = item.Blake2Sp is not null ? new Blake2Sp() : null;
                    int size;
                    while ((size = await input.ReadAsync(buffer, token)) > 0)
                    {
                        count += size;
                        if (count > item.Length) throw new IOException(I18n.Diagnostic("The unpacked file is larger than specified in the archive.", "3f97f70a9880"));
                        checksum?.Append(buffer.AsSpan(0, size));
                        digest?.Append(buffer.AsSpan(0, size));
                        await output.WriteAsync(buffer.AsMemory(0, size), token);
                    }
                    if (count != item.Length) throw new IOException(I18n.Diagnostic("The unpacked file is incomplete.", "1ce363cb9873"));
                    VerifyChecksum(item, checksum, digest);
                }
                if (options.PreserveTime) File.SetLastWriteTimeUtc(temporary, item.Modified.UtcDateTime);
                token.ThrowIfCancellationRequested();
                EnsureDirectory(Path.GetDirectoryName(path)!, create: false);
                if (reviewed is not null) VerifyTarget(target, reviewed);
                else _ = Existing(path);
                try { File.Move(temporary, path, reviewed is null ? options.OnConflict == ArchiveConflict.Replace : reviewed.Action == TargetAction.Replace); }
                catch (IOException) when (reviewed is not null)
                {
                    VerifyTarget(target, reviewed);
                    throw;
                }
                bytes += item.Length;
                written++;
                TrackNestedZip(path);
                progress?.Report((written, bytes));
            }
            finally { File.Delete(temporary); }
        }

        private static void VerifyTarget(string target, TargetReview review)
        {
            if (ReadTarget(target, Existing(target)) != review.Existing ||
                review.Action == TargetAction.Rename && Existing(review.Output!) is not null)
                throw new ArchivePreviewChangedException();
        }

        private void TrackNestedZip(string path)
        {
            if (options.ExtractNestedZip && path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) nestedZip.Add(path);
        }

        private async Task VerifyExisting(Member item, string target, Func<Stream> open, CancellationToken token, bool leaveInputOpen)
        {
            await using var existing = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read, buffer.Length, true);
            if (existing.Length != item.Length) throw DifferentOutput(target);
            var input = open();
            await using var ownership = leaveInputOpen ? null : input;
            var expected = comparison ??= new byte[buffer.Length];
            var checksum = item.Crc32.HasValue ? new Crc32Accumulator() : null;
            var digest = item.Blake2Sp is not null ? new Blake2Sp() : null;
            long count = 0;
            int size;
            while ((size = await input.ReadAsync(buffer, token)) > 0)
            {
                count += size;
                if (count > item.Length) throw new IOException(I18n.Diagnostic("The unpacked file is larger than specified in the archive.", "3f97f70a9880"));
                await existing.ReadExactlyAsync(expected.AsMemory(0, size), token);
                if (!buffer.AsSpan(0, size).SequenceEqual(expected.AsSpan(0, size))) throw DifferentOutput(target);
                checksum?.Append(buffer.AsSpan(0, size));
                digest?.Append(buffer.AsSpan(0, size));
            }
            if (count != item.Length) throw new IOException(I18n.Diagnostic("The unpacked file is incomplete.", "1ce363cb9873"));
            VerifyChecksum(item, checksum, digest);
        }

        private static void VerifyChecksum(Member item, Crc32Accumulator? checksum, Blake2Sp? digest)
        {
            if (checksum?.Value != item.Crc32)
                throw new IOException(I18n.Diagnostic("The CRC32 checksum of the archive entry is not correct.", "123a6b17651c"));
            if (digest is not null && !digest.Finish().AsSpan().SequenceEqual(item.Blake2Sp))
                throw new IOException(I18n.Diagnostic("The BLAKE2sp checksum of the archive entry is not correct.", "f2d3f876744d"));
        }
    }

    private static IOException DifferentOutput(string path) =>
        new($"The existing file differs from the archive and has been retained: {path}");

    private static string NextFreeName(string path, HashSet<string> archiveNames, string root)
    {
        var directory = Path.GetDirectoryName(path)!;
        var name = Path.GetFileNameWithoutExtension(path);
        var extension = Path.GetExtension(path);
        for (int index = 2; index <= 10000; index++)
        {
            var candidate = Path.Combine(directory, $"{name} ({index}){extension}");
            if (Existing(candidate) is null && !archiveNames.Contains(Path.GetRelativePath(root, candidate).Replace('\\', '/')))
                return candidate;
        }
        throw new IOException(I18n.Diagnostic("No free name could be found for the unpacked file.", "ca7d8435624c"));
    }

    private static string Target(string root, string[] parts)
    {
        var path = Path.GetFullPath(Path.Combine(root, Path.Combine(parts)));
        var prefix = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
        if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new IOException(I18n.Diagnostic("An archive entry is outside the unpacking target.", "bd333ccefb65"));
        return path;
    }

    private static void ValidateName(string part)
    {
        if (!IsSafeFileName(part))
            throw new IOException(I18n.Diagnostic("The archive contains an invalid Windows filename.", "451131d6e78e"));
    }

    internal static bool IsSafeFileName(string name) =>
        name.Length is > 0 and <= 255 && name is not ("." or "..") && !name.EndsWith('.') && !name.EndsWith(' ') &&
        !name.Any(char.IsControl) && name.IndexOfAny([':', '*', '?', '"', '<', '>', '|', '/', '\\']) < 0 &&
        !Reserved.Contains(name.Split('.', 2)[0].TrimEnd(), StringComparer.OrdinalIgnoreCase);

    private static FileAttributes? Existing(string path)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            if (attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException(I18n.Diagnostic("The unpacking path contains a file system link.", "5d842da1b64c"));
            return attributes;
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }

    private static void EnsureDirectory(string path, bool create)
    {
        if (Directory.GetParent(path) is { } parent) EnsureDirectory(parent.FullName, create);
        var existing = Existing(path);
        if (existing is null)
        {
            if (create) Directory.CreateDirectory(path);
        }
        else if (!existing.Value.HasFlag(FileAttributes.Directory))
            throw new IOException($"{I18n.Diagnostic("Part of the destination folder is already a file:", "280e00aa4a10")} {path}");
    }
}
