namespace MultiTunnelDL.Core;

public sealed record RelocationMember(string Name, long Bytes, bool CrossVolume, string? Conflict, string? Dependency);
public sealed record RelocationPreview(string PackageKey, long RequiredBytes, long AvailableBytes, bool SpaceSufficient,
    bool CanStage, RelocationMember[] Members, string[] RollbackOrder, string[] Notes)
{
    public RollbackSimulation[] Simulations { get; init; } = [];
}

// Read-only planning. No target is opened for writing. A plan is not a receipt for any copy.
internal static class ContentRelocation
{
    private static readonly StringComparer Comparer = StringComparer.OrdinalIgnoreCase;

    internal static bool Covers(string candidate, string path)
    {
        if (string.IsNullOrEmpty(candidate)) return false;
        var root = Path.TrimEndingDirectorySeparator(candidate.Replace('/', '\\'));
        var file = path.Replace('/', '\\');
        return Comparer.Equals(root, file) || file.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase);
    }

    private static void Segment(string value)
    {
        if (value.Length is 0 or > 255 || value.EndsWith(' ') || value.EndsWith('.') ||
            value.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new FormatException(I18n.Diagnostic("Invalid file name in the destination path.", "73e035bda616"));
        var stem = value.Split('.')[0].TrimEnd().ToUpperInvariant();
        if (stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) ||
                stem.StartsWith("LPT", StringComparison.Ordinal)) && "0123456789¹²³".Contains(stem[3]))
            throw new FormatException(I18n.Diagnostic("Reserved Windows device name in the destination path.", "7f660e1c8118"));
    }

    // Validate from the root down. Never follow a junction just to check a descendant.
    internal static string Destination(string? input)
    {
        if(OperatingSystem.IsLinux() && OfflineTestGuard.IsSealed && input is {Length: >1 and <=32000} && input[0]=='/')
        {
            string dir="/";
            foreach(string segment in Path.TrimEndingDirectorySeparator(input)[1..].Split('/'))
            {
                Segment(segment);
                dir=Path.Combine(dir,segment);
                if((File.GetAttributes(dir) & (FileAttributes.Directory|FileAttributes.ReparsePoint))!=FileAttributes.Directory)
                    throw new IOException(I18n.Diagnostic("Select existing local folders without redirection.", "f82136868e78"));
            }
            return LocalShareFiles.ValidateVolumePath(dir);
        }
        if (string.IsNullOrWhiteSpace(input) || input.Length > 32000 || input.Length < 4 ||
            !char.IsAsciiLetter(input[0]) || input[1] != ':' || input[2] is not ('\\' or '/'))
            throw new FormatException(I18n.Diagnostic("Select an existing local subfolder with drive letters.", "8fb55c188632"));
        string path = Path.TrimEndingDirectorySeparator(input.Replace('/', '\\'));
        var parts = path[3..].Split('\\');
        foreach (string part in parts) Segment(part);
        string current = path[..3];
        if (new DriveInfo(current).DriveType is not (DriveType.Fixed or DriveType.Removable))
            throw new IOException(I18n.Diagnostic("Only local hard drives and removable data carriers are allowed.", "052e22b44c04"));
        foreach (string part in parts)
        {
            current = Path.Combine(current, part);
            var flags = File.GetAttributes(current);
            if ((flags & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                throw new IOException(I18n.Diagnostic("The destination must be an existing folder without any links.", "913dd69e9018"));
        }
        return current;
    }

    private static string? Collision(string root, string name)
    {
        string path = root;
        var parts = name.Split('/');
        foreach (string part in parts) Segment(part);
        if (root.Length + name.Length + 1 > 32000) return "Target path too long";
        for (int i = 0; i < parts.Length; i++)
        {
            path = Path.Combine(path, parts[i]);
            FileAttributes flags;
            try { flags = File.GetAttributes(path); }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return null; }
            if ((flags & FileAttributes.ReparsePoint) != 0) return "Target contains a link";
            if (i == parts.Length - 1) return "The goal is already taken";
            if ((flags & FileAttributes.Directory) == 0) return "File blocks a subfolder";
        }
        return null;
    }

    internal static RelocationPreview Inspect(string destination, ContentIdentity package,
        IReadOnlyDictionary<string, string> sources, IReadOnlyDictionary<string, string> dependencies,
        string[] protectedRoots, CancellationToken token)
    {
        var folder = Destination(destination);
        if (protectedRoots.Any(p => Covers(p, folder)))
            throw new IOException(I18n.Diagnostic("The upload folder is located within an occupied package or unpacking folder.", "4102920e931d"));
        var drive = new DriveInfo(Path.GetPathRoot(folder)!);
        bool fat32 = drive.DriveFormat.Equals("FAT32", StringComparison.OrdinalIgnoreCase);
        var entries = new List<RelocationMember>();
        foreach (var file in package.Files)
        {
            token.ThrowIfCancellationRequested();
            var source = sources[file.Name];
            var info = new FileInfo(LocalShareFiles.ValidatePath(source));
            if (info.Length != file.Length || info.LastWriteTimeUtc != file.ModifiedUtc)
                throw new IOException(I18n.Diagnostic("Package file was changed during the preview.", "2a906da72011"));
            string target = Path.Combine(folder, file.Name.Replace('/', Path.DirectorySeparatorChar));
            string? conflict = Comparer.Equals(source, target) ? "Source and destination are identical" :
                protectedRoots.Any(p => Covers(p, target) || Covers(target, p)) ? "The destination path is occupied for a job" :
                fat32 && file.Length > uint.MaxValue ? "File exceeds the FAT32 limit" : Collision(folder, file.Name);
            entries.Add(new(file.Name, file.Length, !Comparer.Equals(Path.GetPathRoot(source), drive.Name),
                conflict, dependencies.GetValueOrDefault(file.Name)));
        }
        var result = Summarize(package.Key, entries.ToArray(), drive.AvailableFreeSpace);
        return result.CanStage ? result with { Simulations = RelocationSimulation.Run(package, token) } : result;
    }

    internal static RelocationPreview Summarize(string key, RelocationMember[] members, long available)
    {
        long bytes = members.Sum(f => f.Bytes);
        bool enough = available >= bytes;
        bool ready = members.Length > 0 && enough && members.All(m => m.Conflict == null && m.Dependency == null);
        string[] notes = [
            "Preview only. Space required for a full copy without file system allowances. Write privileges remain unchecked.",
            "External libraries and other programs may need the original paths.",
            "Copy first, compare each SHA-256 checksum and then switch to references. Keep originals.",
            "If cancelled, restore earlier references first; only take back your own unchanged copies in reverse order."
        ];
        return new(key, bytes, available, enough, ready, members,
            ready ? members.Reverse().Select(m => m.Name).ToArray() : [], notes);
    }
}
