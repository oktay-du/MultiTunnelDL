using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record CreatedTorrent(string Path, string InfoHash, int Files, long Bytes);

public sealed partial class Engine
{
    public static async Task<CreatedTorrent> CreateTorrent(string source, string output, string[] trackers,
        bool privateTorrent, CancellationToken token) =>
        await CreateTorrent(source, output, trackers, privateTorrent, token, null).ConfigureAwait(false);

    private static async Task<CreatedTorrent> CreateTorrent(string source, string output, string[] trackers,
        bool privateTorrent, CancellationToken token, string[]? expectedFiles)
    {
        source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
        output = Path.GetFullPath(output);
        if (!output.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase))
            throw new FormatException(I18n.Diagnostic("Select a .torrent file as the target file.", "a2f1ffb0257e"));
        if (File.Exists(output)) throw new IOException("The torrent target file already exists.");
        bool folder = Directory.Exists(source);
        if (folder && Path.GetRelativePath(source, output) is var relative &&
            !Path.IsPathRooted(relative) && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) && relative != "..")
            throw new IOException(I18n.Diagnostic("Save the .torrent file outside of the folder to be shared.", "f1da1f0d0e98"));
        if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0)
            throw new IOException(I18n.Diagnostic("Select a file or folder without symbolic linking.", "d00a12061722"));
        var entries = (folder ? new DirectoryInfo(source).EnumerateFiles("*", new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System
        }) : [new FileInfo(source)]).Take(2001).OrderBy(file => file.FullName, StringComparer.Ordinal).ToArray();
        if (expectedFiles != null && (entries.Length != expectedFiles.Length ||
            !entries.Select(f => f.FullName).ToHashSet(StringComparer.Ordinal).SetEquals(expectedFiles)))
            throw new IOException(I18n.Diagnostic("The package has changed or contains hidden files.", "2c5bae1e877a"));
        if (entries.Length is 0 or > 2000) throw new FormatException(I18n.Diagnostic("The torrent must contain 1 to 2000 files.", "c00e2a8220cf"));
        var name = Path.GetFileName(source);
        if (name.Length == 0) throw new FormatException(I18n.Diagnostic("A drive cannot be created as a torrent.", "039d9bb8cce3"));
        var parsed = Torrent.ValidateAdditionalTrackers(trackers);
        if (privateTorrent && parsed.Length == 0) throw new FormatException(I18n.Diagnostic("A private torrent requires at least one tracker.", "97dfe33f97f6"));
        var files = entries.Select(file => (File: file, Length: file.Length, Changed: file.LastWriteTimeUtc)).ToArray();
        long total = files.Sum(item => item.Length);
        int pieceLength = 256 * 1024;
        while (pieceLength < 16 * 1024 * 1024 && total / pieceLength > 4096) pieceLength *= 2;
        if (total / pieceLength > 250000) throw new IOException(I18n.Diagnostic("The folder is too large for a single torrent file.", "141417f1f1bc"));
        using var hashes = new MemoryStream();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        int inPiece = 0;
        var buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
        try
        {
            foreach (var entry in files)
            {
                token.ThrowIfCancellationRequested();
                await using var input = new FileStream(entry.File.FullName, FileMode.Open, FileAccess.Read,
                    FileShare.Read, bufferSize: 128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
                long size = 0;
                int read;
                while ((read = await input.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, pieceLength - inPiece)), token)) > 0)
                {
                    hash.AppendData(buffer, 0, read);
                    inPiece += read;
                    size += read;
                    if (inPiece != pieceLength) continue;
                    hashes.Write(hash.GetHashAndReset());
                    inPiece = 0;
                }
                entry.File.Refresh();
                if (size != entry.Length || entry.File.LastWriteTimeUtc != entry.Changed)
                    throw new IOException(I18n.Diagnostic("A source file has been changed while reading.", "3dc526ba9c76"));
            }
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
        if (inPiece != 0) hashes.Write(hash.GetHashAndReset());

        using var info = new MemoryStream();
        info.WriteByte((byte)'d');
        if (folder)
        {
            Atom(info, "files"); info.WriteByte((byte)'l');
            foreach (var file in files)
            {
                info.WriteByte((byte)'d');
                Atom(info, "length"); Number(info, file.Length);
                Atom(info, "path"); info.WriteByte((byte)'l');
                foreach (var part in Path.GetRelativePath(source, file.File.FullName).Split(Path.DirectorySeparatorChar)) Atom(info, part);
                info.Write("ee"u8);
            }
            info.WriteByte((byte)'e');
        }
        else { Atom(info, "length"); Number(info, total); }
        Atom(info, "name"); Atom(info, name);
        Atom(info, "piece length"); Number(info, pieceLength);
        Atom(info, "pieces"); Bytes(info, hashes.GetBuffer().AsSpan(0, (int)hashes.Length));
        if (privateTorrent) { Atom(info, "private"); Number(info, 1); }
        info.WriteByte((byte)'e');
        var metadata = info.ToArray();
        var temp = output + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.WriteByte((byte)'d');
                if (parsed.Length > 0)
                {
                    Atom(file, "announce"); Atom(file, parsed[0].AbsoluteUri);
                    Atom(file, "announce-list"); file.WriteByte((byte)'l');
                    foreach (var tracker in parsed)
                    {
                        file.WriteByte((byte)'l'); Atom(file, tracker.AbsoluteUri); file.WriteByte((byte)'e');
                    }
                    file.WriteByte((byte)'e');
                }
                Atom(file, "info");
                await file.WriteAsync(metadata, token);
                file.WriteByte((byte)'e');
            }
            token.ThrowIfCancellationRequested();
            File.Move(temp, output);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        return new(output, Convert.ToHexString(SHA1.HashData(metadata)).ToLowerInvariant(), files.Length, total);

        static void Atom(Stream stream, string value) => Bytes(stream, Encoding.UTF8.GetBytes(value));
        static void Number(Stream stream, long value) => stream.Write(Encoding.ASCII.GetBytes(FormattableString.Invariant($"i{value}e")));
        static void Bytes(Stream stream, ReadOnlySpan<byte> value)
        {
            stream.Write(Encoding.ASCII.GetBytes(value.Length.ToString(CultureInfo.InvariantCulture) + ":"));
            stream.Write(value);
        }
    }
}
