using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

internal static class LocalShareFiles
{
    internal static string ValidateVolumePath(string selected)
    {
        if (!Path.IsPathFullyQualified(selected) ||
            selected.StartsWith(@"\\", StringComparison.Ordinal) || selected.StartsWith("//", StringComparison.Ordinal))
            throw new FormatException(I18n.Diagnostic("Choose a full path on a local disk.", "22ba6ee55774"));
        string path = Path.GetFullPath(selected);
        string volume = Path.GetPathRoot(path)!;
        if (OperatingSystem.IsLinux())
        {
            // Inspect the most specific mount, including binds below the root mount.
            var drive = DriveInfo.GetDrives()
                .Where(d => d.Name == "/" || path == d.Name || path.StartsWith(d.Name.TrimEnd('/') + "/", StringComparison.Ordinal))
                .MaxBy(d => d.Name.Length);
            if (drive?.DriveType != DriveType.Fixed || path.Contains(':') || path.Contains('\\'))
                throw new FormatException(I18n.Diagnostic("Choose a path on a local data carrier.", "f720a165f654"));
            return path;
        }
        if (volume.Length != 3 || volume[1] != ':' ||
            new DriveInfo(volume).DriveType == DriveType.Network || path[volume.Length..].Contains(':'))
            throw new FormatException(I18n.Diagnostic("Network drives and alternative data streams are blocked.", "be07c0b5b51c"));
        return path;
    }

    internal static string ValidatePath(string selected)
    {
        string path = ValidateVolumePath(selected);
        for (string? item = path; item is not null; item = Path.GetDirectoryName(item))
            if ((File.GetAttributes(item) & FileAttributes.ReparsePoint) != 0)
                throw new IOException(I18n.Diagnostic("The release path contains a symbolic link or redirection point.", "284d29c1feae"));
        return path;
    }

    internal static string ValidateLocalOutputDirectory(string selected)
    {
        string path = ValidateVolumePath(selected);
        for (string? item = path; item is not null; item = Path.GetDirectoryName(item))
        {
            FileAttributes attributes;
            try { attributes = File.GetAttributes(item); }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { continue; }
            if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                throw new IOException(I18n.Diagnostic("The extension folder contains a file or file system redirection.", "d28de8da2019"));
        }
        return path;
    }

    internal static string SampleSha256(FileStream input)
    {
        const int window = 1024;
        Span<byte> bytes = stackalloc byte[window];
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long length = input.Length;
        long originalPosition = input.Position;
        if (length > 0)
        {
            long end = Math.Max(0, length - window);
            foreach (long start in new[] { 0L, end / 2, end }.Distinct())
            {
                input.Position = start;
                var sample = bytes[..(int)Math.Min(window, length - start)];
                input.ReadExactly(sample);
                digest.AppendData(sample);
            }
        }
        input.Position = originalPosition;
        return Convert.ToHexStringLower(digest.GetHashAndReset());
    }

    internal static FileStream Open(string file, bool randomAccess = false)
    {
        string path = ValidatePath(file);
        if ((File.GetAttributes(path) & FileAttributes.Directory) != 0)
            throw new IOException(I18n.Diagnostic("Select a single local file for sharing.", "d4c4c19e86c3"));
        return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536,
            FileOptions.Asynchronous | (randomAccess ? FileOptions.RandomAccess : FileOptions.SequentialScan));
    }
}
