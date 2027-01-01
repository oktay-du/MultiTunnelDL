using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record ContentMember(string Name, long Length, DateTime ModifiedUtc, string Sha256, string Sha1,
    string Ed2k, string? LegacyEd2k, string Md5);

public sealed record ContentIdentity(string Key, long Length, bool Package, ContentMember[] Files);
internal sealed record ContentRecord(string Path, ContentIdentity Identity, DateTimeOffset CheckedAt,
    ContentDiscovery? Discovery = null, ContentTorrent? Torrent = null);
internal sealed record ContentTorrent(string Path, string InfoHash, byte[]? Stored = null);

// Only the final output of the selected job is eligible. A package label by itself never
// authorizes reading adjacent files in a shared downloads directory.
internal static class ContentFiles
{
    internal static string Hex(byte[] hash) => Convert.ToHexStringLower(hash);

    internal static async Task<ContentMember> Read(string name, FileStream input, CancellationToken token)
    {
        var stamp = File.GetLastWriteTimeUtc(input.SafeFileHandle);
        long length = input.Length;
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var sha1 = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        var result = await Ed2kFile.Hash(input, token, observed: part =>
        {
            sha.AppendData(part.Span);
            sha1.AppendData(part.Span);
            md5.AppendData(part.Span);
        }).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (input.Position != length || input.Length != length || stamp != File.GetLastWriteTimeUtc(input.SafeFileHandle))
            throw new IOException(I18n.Diagnostic("The file was changed during the check.", "3d36ca045811"));
        return new(name, length, stamp, Hex(sha.GetHashAndReset()), Hex(sha1.GetHashAndReset()),
            Hex(result.Digest), result.Alternate is { } other ? Hex(other) : null, Hex(md5.GetHashAndReset()));
    }

    internal static ContentIdentity Manifest(IEnumerable<ContentMember> items, bool package)
    {
        var files = items.OrderBy(f => f.Name, StringComparer.Ordinal).ToArray();
        if (files.Length is 0 or > 2000 || !package && files.Length != 1 ||
            files.DistinctBy(f => f.Name, StringComparer.OrdinalIgnoreCase).Count() != files.Length)
            throw new IOException(I18n.Diagnostic("The package is empty, too large or contains ambiguous paths.", "881b3f43cbb4"));
        if (!package) return new("sha256:" + files[0].Sha256, files[0].Length, false, files);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData("MultiTunnelDL/package/1\0"u8);
        Span<byte> size = stackalloc byte[8];
        foreach (var item in files)
        {
            var path = Encoding.UTF8.GetBytes(item.Name);
            BinaryPrimitives.WriteInt64BigEndian(size, path.Length);
            hash.AppendData(size);
            hash.AppendData(path);
            BinaryPrimitives.WriteInt64BigEndian(size, item.Length);
            hash.AppendData(size);
            hash.AppendData(Convert.FromHexString(item.Sha256));
        }
        return new("package-sha256:" + Hex(hash.GetHashAndReset()), files.Sum(f => f.Length), true, files);
    }

    internal static string[] Members(string root, CancellationToken token)
    {
        var queue = new Queue<string>();
        queue.Enqueue(root);
        var paths = new List<string>();
        int entries = 0;
        while (queue.TryDequeue(out var directory))
        {
            foreach (string entry in Directory.EnumerateFileSystemEntries(LocalShareFiles.ValidatePath(directory)))
            {
                token.ThrowIfCancellationRequested();
                if (++entries > 4096) throw new IOException(I18n.Diagnostic("Too many entries in the package.", "361490540238"));
                var path = LocalShareFiles.ValidatePath(entry);
                if ((File.GetAttributes(path) & FileAttributes.Directory) != 0) queue.Enqueue(path);
                else paths.Add(Path.GetRelativePath(root, path).Replace('\\', '/'));
            }
        }
        return paths.Order(StringComparer.Ordinal).ToArray();
    }

    internal static async Task<ContentIdentity> Identify(DownloadItem job, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string path = Path.TrimEndingDirectorySeparator(LocalShareFiles.ValidatePath(job.File));
        if (!Directory.Exists(path))
        {
            await using var stream = LocalShareFiles.Open(path);
            return Manifest([await Read(Path.GetFileName(path), stream, token).ConfigureAwait(false)], false);
        }
        if (!job.OwnedOutput || path.Length <= 3 || job.Kind is not ("torrent" or "torrent-i2p" or "usenet"))
            throw new IOException(I18n.Diagnostic("Only a separate, complete output folder is allowed as a package.", "f0ce9d9ca648"));
        var members = Members(path, token);
        if (members.Length is 0 or > 2000) throw new IOException(I18n.Diagnostic("A package must contain 1 to 2000 files.", "50222454fc15"));
        if (job.Kind == "usenet")
        {
            if (job.UsenetMetrics?.Files != members.Length)
                throw new IOException(I18n.Diagnostic("The folder does not correspond to the number of files in the NZB order.", "d62d5f88b790"));
        }
        else
        {
            if (job.TorrentData is not { } data) throw new IOException(I18n.Diagnostic("Torrent file list is missing.", "45d5b9ba2abf"));
            var expected = Torrent.LocalMetadata(Convert.FromBase64String(data), job.TorrentPreferV2).FileList.Files
                .Where(f => job.TorrentSelection is null || job.TorrentSelection.Indices.Contains(f.Index))
                .Select(f => f.Path.Replace('\\', '/')).Order(StringComparer.Ordinal);
            if (!members.SequenceEqual(expected)) throw new IOException(I18n.Diagnostic("Folder and torrent file list differ from each other.", "99798dd7c194"));
        }
        var records = new List<ContentMember>();
        foreach (string name in members)
        {
            await using var input = LocalShareFiles.Open(Path.Combine(path, name));
            records.Add(await Read(name, input, token).ConfigureAwait(false));
        }
        if (!Members(path, token).SequenceEqual(members) || records.Any(f =>
            new FileInfo(LocalShareFiles.ValidatePath(Path.Combine(path, f.Name))) is var file &&
            (file.Length != f.Length || file.LastWriteTimeUtc != f.ModifiedUtc)))
            throw new IOException(I18n.Diagnostic("The package was changed during the audit.", "412682bdb65d"));
        return Manifest(records, true);
    }
}
