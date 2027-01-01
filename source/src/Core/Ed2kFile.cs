using System.Buffers;
using System.Globalization;

namespace MultiTunnelDL.Core;

public sealed record Ed2kFileLink(string Name, long Size, string Digest);
public sealed record Ed2kFileHash(string Name, long Size, string Digest, string? AlternateDigest, bool? Matches)
{
    public string Link => $"ed2k://|file|{Uri.EscapeDataString(Name)}|{Size.ToString(CultureInfo.InvariantCulture)}|{Digest}|/";
}

public static class Ed2kFile
{
    internal const int PartSize = 9_728_000;

    public static Ed2kFileLink Parse(string link)
    {
        var value = link.Trim();
        if (value.Length > 16384 || value.Any(char.IsControl))
            throw new FormatException(I18n.Diagnostic("The eD2k link is too long or contains control characters.", "da4d56978d82"));
        var parts = value.Split('|');
        if (parts.Length < 6 || !parts[0].Equals("ed2k://", StringComparison.OrdinalIgnoreCase) ||
            !parts[1].Equals("file", StringComparison.OrdinalIgnoreCase) ||
            !long.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out var size) ||
            parts[4].Length != 32 || !parts[4].All(char.IsAsciiHexDigit) || !parts.Skip(5).Contains("/"))
            throw new FormatException(I18n.Diagnostic("Enter a full eD2k file link.", "334974baf6f0"));
        var name = Uri.UnescapeDataString(parts[2]);
        if (name.Length is < 1 or > 255 || name is "." or ".." || name.Any(char.IsControl) ||
            name.IndexOfAny(['/', '\\', ':', '|']) >= 0)
            throw new FormatException(I18n.Diagnostic("The eD2k filename is invalid.", "204258f87db9"));
        return new(name, size, parts[4].ToLowerInvariant());
    }

    public static async Task<Ed2kFileHash> Read(string file, string? expectedLink, CancellationToken token)
    {
        if (!Path.IsPathFullyQualified(file) || Path.GetFullPath(file).StartsWith(@"\\", StringComparison.Ordinal) ||
            new DriveInfo(Path.GetPathRoot(file)!).DriveType == DriveType.Network)
            throw new FormatException(I18n.Diagnostic("Select a local file.", "8edcbf26a37d"));
        var expected = string.IsNullOrWhiteSpace(expectedLink) ? null : Parse(expectedLink);
        await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 65536,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        long length = stream.Length;
        var (raw, alternate) = await Hash(stream, token);
        if (stream.Position != length) throw new IOException(I18n.Diagnostic("The file size has changed during the check.", "abaacb7746cc"));
        string digest = Convert.ToHexStringLower(raw);
        string? legacy = alternate is null ? null : Convert.ToHexStringLower(alternate);
        bool? matches = expected is null ? null : expected.Size == length && (expected.Digest == digest || expected.Digest == legacy);
        return new(Path.GetFileName(file), length, digest, legacy, matches);
    }

    internal static async Task<(byte[] Digest, byte[]? Alternate)> Hash(Stream stream, CancellationToken token, Action<byte[]>? partFound = null,
        Action<ReadOnlyMemory<byte>>? observed = null)
    {
        var parts = new Md4();
        var legacyParts = new Md4();
        var buffer = ArrayPool<byte>.Shared.Rent(65536);
        int partCount = 0;
        byte[] last = [];
        try
        {
            while (true)
            {
                var block = new Md4();
                int size = 0;
                while (size < PartSize)
                {
                    int read = await stream.ReadAsync(buffer.AsMemory(0, Math.Min(65536, PartSize - size)), token);
                    if (read == 0) break;
                    observed?.Invoke(buffer.AsMemory(0, read));
                    block.Append(buffer.AsSpan(0, read));
                    size += read;
                }
                var hash = block.Finish();
                partFound?.Invoke(hash);
                if (size == 0 && partCount > 0)
                {
                    parts.Append(hash);
                    return (parts.Finish(), partCount == 1 ? last : legacyParts.Finish());
                }
                if (partCount == 0 && size < PartSize) return (hash, null);
                partCount++;
                last = hash;
                parts.Append(hash);
                legacyParts.Append(hash);
                if (size < PartSize) return (parts.Finish(), null);
            }
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }
}
