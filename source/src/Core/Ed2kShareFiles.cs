namespace MultiTunnelDL.Core;

public sealed record Ed2kShare(string Path, string Name, long Size, string Digest)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ShareOrigin? Approval {get;init;}
    [System.Text.Json.Serialization.JsonIgnore]
    public string Link => new Ed2kFileHash(Name, Size, Digest, null, null).Link;
}

public sealed record Ed2kShareVerification(string Name, long ExpectedSize, string ExpectedDigest, long ObservedSize,
    string? ObservedDigest, int? FileParts, bool Matches);

internal sealed record Ed2kPartProof(long Length, DateTime WrittenAt, DateTime CreatedAt, byte[] Hashes)
{
    internal bool Matches(FileStream stream) => stream.Length == Length &&
        File.GetLastWriteTimeUtc(stream.SafeFileHandle) == WrittenAt &&
        File.GetCreationTimeUtc(stream.SafeFileHandle) == CreatedAt;
}

public static class Ed2kShareFiles
{
    internal const int Maximum = 200;

    public static string[] PreviewFolder(string folder)
    {
        string path = LocalShareFiles.ValidatePath(folder);
        return Directory.EnumerateFiles(path, "*", new EnumerationOptions
            { AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System })
            .Take(Maximum + 1).Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    internal static FileStream Open(string file) => LocalShareFiles.Open(file);

    internal static async Task<Ed2kShare> Prepare(string file, CancellationToken token, Action<Ed2kPartProof>? recordParts = null)
    {
        var path = LocalShareFiles.ValidatePath(file);
        await using var stream = Open(path);
        long length = stream.Length;
        if (length is < 1 or > uint.MaxValue)
            throw new FormatException(I18n.Diagnostic("Direct eD2k releases support 1 byte up to just under 4 GiB.", "c679834a5155"));
        var (hash, proof) = await HashParts(stream, token, recordParts is not null);
        if (proof is not null) recordParts!(proof);
        var name = Engine.SanitizeFileName(Path.GetFileName(path));
        var digest = Convert.ToHexStringLower(hash);
        _ = Ed2kFile.Parse(new Ed2kFileHash(name, length, digest, null, null).Link);
        return new(path, name, length, digest);
    }

    internal static async Task<Ed2kShareVerification> Verify(Ed2kShare share, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        await using var stream = Open(share.Path);
        long size = stream.Length;
        if (size != share.Size) return new(share.Name, share.Size, share.Digest, size, null, null, false);
        var (hash, _) = await HashParts(stream, token, retain: false);
        var digest = Convert.ToHexStringLower(hash);
        int parts = (int)((size + Ed2kFile.PartSize - 1) / Ed2kFile.PartSize);
        return new(share.Name, share.Size, share.Digest, size, digest, parts,
            string.Equals(digest, share.Digest, StringComparison.OrdinalIgnoreCase));
    }

    internal static async Task<(byte[] Digest, Ed2kPartProof? Proof)> HashParts(FileStream stream, CancellationToken token, bool retain)
    {
        long length = stream.Length;
        var written = File.GetLastWriteTimeUtc(stream.SafeFileHandle);
        var created = File.GetCreationTimeUtc(stream.SafeFileHandle);
        List<byte[]>? hashes = retain && length >= Ed2kFile.PartSize ? [] : null;
        var (digest, _) = await Ed2kFile.Hash(stream, token, hashes is null ? null : hashes.Add);
        if (stream.Position != length || stream.Length != length || File.GetLastWriteTimeUtc(stream.SafeFileHandle) != written ||
            File.GetCreationTimeUtc(stream.SafeFileHandle) != created)
            throw new IOException(I18n.Diagnostic("The eD2k file has changed during the test.", "96295d6be3bf"));
        return (digest, retain ? new(length, written, created, hashes?.SelectMany(hash => hash).ToArray() ?? []) : null);
    }

}
