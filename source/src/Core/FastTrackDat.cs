using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record FastTrackDatPreview(string SourceFile, string? FileName, long Size, string[] Hashes,
    int SourceCount, int ChunkCount, int MetadataBytes)
{
    public string? MetadataSha256 { get; init; }
    public string[] DownloadLinks => Hashes.Select(hash => FastTrackSource.LinkForPreview(hash, Size, FileName)).OfType<string>().ToArray();
}

public static class FastTrackDat
{
    internal const int FooterSize = 10;
    private const int SourceFixedSize = 139;
    private static readonly Encoding Ansi = CodePagesEncodingProvider.Instance.GetEncoding(1252) ?? Encoding.Latin1;

    public static async Task<FastTrackDatPreview> PreviewFile(string path, CancellationToken token)
    {
        if (!Path.GetExtension(path).Equals(".dat", StringComparison.OrdinalIgnoreCase))
            throw new FormatException(I18n.Diagnostic("Select a local KaZaA file with the .dat extension.", "db45cc252b53"));
        await using var stream = LocalShareFiles.Open(path, randomAccess: true);
        return await Preview(stream, Path.GetFileName(path), token);
    }

    internal static async Task<FastTrackDatPreview> Preview(Stream stream, string name, CancellationToken token)
    {
        if (stream.Length < FooterSize) throw Invalid();
        byte[] footer = new byte[FooterSize];
        stream.Seek(-FooterSize, SeekOrigin.End);
        await stream.ReadExactlyAsync(footer, token);
        if (!footer.AsSpan(0, 4).SequenceEqual("KAZA"u8)) throw Invalid();
        int length = BinaryPrimitives.ReadUInt16LittleEndian(footer.AsSpan(4));
        if (length < 46 || length > stream.Length - FooterSize) throw Invalid();
        byte[] metadata = new byte[length];
        stream.Seek(-FooterSize - length, SeekOrigin.End);
        await stream.ReadExactlyAsync(metadata, token);
        var crc = new Crc32Accumulator();
        crc.Append(metadata);
        // KaZaA stores the uncomplemented remainder of the metadata block.
        if (~crc.Value != BinaryPrimitives.ReadUInt32LittleEndian(footer.AsSpan(6)))
            throw new FormatException(I18n.Diagnostic("The KaZaA-DAT checksum for the metadata block is not correct.", "05c219f64df9"));
        using var fingerprint = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        fingerprint.AppendData(metadata);
        fingerprint.AppendData(footer);
        return ReadMetadata(name, metadata) with { MetadataSha256 = Convert.ToHexStringLower(fingerprint.GetHashAndReset()) };
    }

    private static FastTrackDatPreview ReadMetadata(string name, ReadOnlySpan<byte> metadata)
    {
        var reader = new FooterReader(metadata);
        reader.Take(4); // Transfer state.
        int sources = reader.Count(SourceFixedSize + 2);
        HashSet<string> hashes = new(StringComparer.Ordinal);
        string? remoteName = null;
        for (int i = 0; i < sources; i++)
        {
            string? sourceName = DisplayName(reader.Text(511));
            remoteName ??= sourceName;
            reader.Text(511); // Historical URL, never opened or exported.
            ReadOnlySpan<byte> source = reader.Take(SourceFixedSize);
            AddHash(hashes, source.Slice(4, 20));
        }
        int tags = reader.Count(8);
        for (int i = 0; i < tags; i++)
        {
            uint id = reader.UInt32();
            uint tagLength = reader.UInt32();
            if (tagLength > reader.Remaining) throw Invalid();
            var value = reader.Take((int)tagLength);
            if (id == 3 && value.Length == 20) AddHash(hashes, value);
        }
        reader.Take(12); // Timestamp and historical fields.
        string? filename = DisplayName(reader.Text(511));
        reader.Take(8);
        int chunks = reader.Count(8);
        reader.Take(chunks * 8); // Recorded ranges, not verified payload.
        reader.UInt32(); // Start of full range.
        long size = reader.UInt32();
        reader.Take(1); // Range shift.
        if (reader.Remaining % sizeof(uint) != 0) throw Invalid();
        return new(name, filename ?? remoteName, size, [.. hashes.Order(StringComparer.Ordinal)], sources, chunks, metadata.Length);
    }

    private static string? DisplayName(ReadOnlySpan<byte> value)
    {
        int separator = value.LastIndexOfAny((byte)'\\', (byte)'/');
        value = value[(separator + 1)..];
        if (value.IsEmpty || value.Length > 255) return null;
        string text = Ansi.GetString(value);
        return text is "." or ".." || text.Any(char.IsControl) ? null : text;
    }

    private static void AddHash(HashSet<string> hashes, ReadOnlySpan<byte> value)
    {
        if (value.ContainsAnyExcept((byte)0)) hashes.Add(Convert.ToHexStringLower(value));
    }

    private static FormatException Invalid() => new("The file does not have a complete KaZaA-DAT metadata block.");

    private ref struct FooterReader(ReadOnlySpan<byte> remaining)
    {
        private ReadOnlySpan<byte> remaining = remaining;
        internal int Remaining => remaining.Length;

        internal ReadOnlySpan<byte> Take(int count)
        {
            if (count < 0 || count > remaining.Length) throw Invalid();
            var result = remaining[..count];
            remaining = remaining[count..];
            return result;
        }

        internal uint UInt32() => BinaryPrimitives.ReadUInt32LittleEndian(Take(sizeof(uint)));

        internal int Count(int minimumItemBytes)
        {
            uint count = UInt32();
            if (count > Remaining / minimumItemBytes) throw Invalid();
            return (int)count;
        }

        internal ReadOnlySpan<byte> Text(int maximumBytes)
        {
            int end = remaining.IndexOf((byte)0);
            if (end < 0 || end > maximumBytes) throw Invalid();
            return Take(end + 1)[..end];
        }
    }
}
