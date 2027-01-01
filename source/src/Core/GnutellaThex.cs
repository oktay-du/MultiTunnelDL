using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace MultiTunnelDL.Core;

internal sealed record GnutellaThex(long Size, long RangeBytes, byte[][] Levels)
{
    internal const string MediaType = "application/dime";
    internal const string TreeType = "http://open-content.net/spec/thex/breadthfirst";
    private const string DigestType = "http://open-content.net/spec/digest/tiger";
    internal const int SegmentBytes = 1024;
    internal const int MaximumMessageBytes = 2 * 1024 * 1024;
    private const int DigestBytes = Tiger192.DigestBytes;
    private const int MaximumDepth = 15;
    private const int OfferDepth = 10;

    internal string Root => Gnutella.EncodeTigerRoot(Levels[0]);
    internal GnutellaThexTreeReceipt? Receipt { get; init; }

    internal GnutellaThexTreeReceipt DescribeMessage(byte[] message, string source, string rootEvidence) => new(
        Root, source, rootEvidence, message.Length, Convert.ToHexString(SHA256.HashData(message)),
        RangeBytes, Levels[^1].Length / DigestBytes, Levels.Length - 1);

    internal bool Matches(int index, ReadOnlySpan<byte> hash) =>
        hash.SequenceEqual(Levels[^1].AsSpan(index * DigestBytes, DigestBytes));

    internal static async Task<GnutellaThex> Build(Stream file, long size, CancellationToken token, IncrementalHash? sha1 = null)
    {
        int depth = Math.Min(OfferDepth, FullDepth(size));
        long range = RangeSize(size, depth);
        var levels = new byte[depth + 1][];
        levels[depth] = new byte[CountRanges(size, range) * DigestBytes];
        long remaining = size;
        for (int offset = 0; offset < levels[depth].Length; offset += DigestBytes)
        {
            long bytes = Math.Min(remaining, range);
            byte[] hash = await HashRegion(file, bytes, token, sha1).ConfigureAwait(false);
            hash.CopyTo(levels[depth], offset);
            remaining -= bytes;
        }
        for (int level = depth - 1; level >= 0; level--)
            levels[level] = Parents(levels[level + 1]);
        return new(size, range, levels);
    }

    internal static async Task<byte[]> HashRegion(Stream source, long bytes, CancellationToken token, IncrementalHash? sha1 = null)
    {
        var tree = new TreeAccumulator();
        var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            if (bytes == 0) tree.Add(ReadOnlySpan<byte>.Empty);
            while (bytes > 0)
            {
                int count = (int)Math.Min(bytes, 64 * 1024);
                await source.ReadExactlyAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
                sha1?.AppendData(buffer, 0, count);
                for (int offset = 0; offset < count; offset += SegmentBytes)
                    tree.Add(buffer.AsSpan(offset, Math.Min(count - offset, SegmentBytes)));
                bytes -= count;
            }
            token.ThrowIfCancellationRequested();
            return tree.Root();
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    internal byte[] WriteDime()
    {
        string uri = $"uuid:{Guid.NewGuid():D}";
        string xml = FormattableString.Invariant($"<hashtree><file size='{Size}' segmentsize='{SegmentBytes}'/><digest algorithm='{DigestType}' outputsize='{DigestBytes}'/><serializedtree depth='{Levels.Length - 1}' type='{TreeType}' uri='{uri}'/></hashtree>");
        using var output = new MemoryStream();
        using var tree = new MemoryStream();
        foreach (var row in Levels) tree.Write(row);
        WriteRecord(output, 4, 1, "", "text/xml", Encoding.UTF8.GetBytes(xml));
        WriteRecord(output, 2, 2, uri, TreeType, tree.GetBuffer().AsSpan(0, (int)tree.Length));
        return output.ToArray();
    }

    internal static GnutellaThex ReadDime(byte[] message, long size, string expectedRoot)
    {
        if (message.Length > MaximumMessageBytes || !Gnutella.ValidTigerRoot(expectedRoot))
            throw new InvalidDataException(I18n.Diagnostic("The THEX hash tree is too large or the Tiger checksum is invalid.", "5096bed8f4ca"));
        var dime = new DimeReader(message);
        var description = dime.ReadRecord(4, 1);
        var serialized = dime.ReadRecord(2, 2);
        if (!dime.AtEnd || description.Type is not ("text/xml" or "application/xml") ||
            description.Data.Length > 8192 || serialized.Type != TreeType)
            throw new InvalidDataException(I18n.Diagnostic("The DIME message structure for THEX is invalid.", "435fec84db2b"));
        using var metadata = new MemoryStream(description.Data, writable: false);
        using var reader = XmlReader.Create(metadata, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, MaxCharactersInDocument = 8192
        });
        var header = XElement.Load(reader);
        var file = header.Element("file");
        var digest = header.Element("digest");
        var tree = header.Element("serializedtree");
        if (header.Name != "hashtree" || (string?)file?.Attribute("segmentsize") != "1024" ||
            !long.TryParse((string?)file?.Attribute("size"), NumberStyles.None, CultureInfo.InvariantCulture, out long reported) || reported != size ||
            (string?)digest?.Attribute("algorithm") != DigestType || (string?)digest?.Attribute("outputsize") != "24" ||
            (string?)tree?.Attribute("type") != TreeType || serialized.Id.Length == 0 ||
            (string?)tree?.Attribute("uri") != serialized.Id ||
            !int.TryParse((string?)tree?.Attribute("depth"), NumberStyles.None, CultureInfo.InvariantCulture, out int depth))
            throw new InvalidDataException(I18n.Diagnostic("THEX metadata does not match the file or tiger tree.", "dec5ada9ad8f"));

        var payload = serialized.Data.AsSpan();
        int fullDepth = FullDepth(size);
        List<byte[]> rows = [];
        long range = 0;
        for (int level = 0; !payload.IsEmpty; level++)
        {
            if (level > MaximumDepth || level > fullDepth)
                throw new InvalidDataException(I18n.Diagnostic("The THEX hash tree exceeds the expected depth.", "5fb534d47c20"));
            range = RangeSize(size, level);
            int length = CountRanges(size, range) * DigestBytes;
            if (payload.Length < length) throw new InvalidDataException(I18n.Diagnostic("One line in the THEX hash tree is incomplete.", "b40579e9979d"));
            var row = payload[..length].ToArray();
            payload = payload[length..];
            if (level == 0 && !Gnutella.EncodeTigerRoot(row).Equals(expectedRoot, StringComparison.OrdinalIgnoreCase) ||
                level > 0 && !Parents(row).AsSpan().SequenceEqual(rows[^1]))
                throw new InvalidDataException(I18n.Diagnostic("The THEX tree does not match the Tiger checksum.", "90a12ec28876"));
            rows.Add(row);
        }
        // The draft counts levels, while deployed LimeWire clients count depth from zero.
        if (rows.Count == 0 || depth != rows.Count - 1 && depth != rows.Count)
            throw new InvalidDataException(I18n.Diagnostic("The THEX depth does not match the delivered tree lines.", "b5f21052fb1d"));
        return new(size, range, [.. rows]);
    }

    private static long RangeSize(long size, int depth) => depth == 0 ? Math.Max(size, 1) :
        1L << (10 + FullDepth(size) - depth);

    private static int FullDepth(long size)
    {
        if (size <= SegmentBytes) return 0;
        ulong lastSegment = (ulong)(size - 1) / SegmentBytes;
        return BitOperations.Log2(lastSegment) + 1;
    }

    private static int CountRanges(long size, long range) => size == 0 ? 1 : (int)(1 + (size - 1) / range);

    private static byte[] Parents(ReadOnlySpan<byte> leafRow)
    {
        int count = leafRow.Length / DigestBytes;
        var parents = new byte[((count + 1) / 2) * DigestBytes];
        for (int index = 0; index < count; index += 2)
        {
            var left = leafRow.Slice(index * DigestBytes, DigestBytes);
            var parent = parents.AsSpan(index / 2 * DigestBytes, DigestBytes);
            if (index + 1 == count) left.CopyTo(parent);
            else Join(left, leafRow.Slice((index + 1) * DigestBytes, DigestBytes), parent);
        }
        return parents;
    }

    private static void Join(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right, Span<byte> parent)
    {
        Span<byte> input = stackalloc byte[1 + 2 * DigestBytes];
        input[0] = 1;
        left.CopyTo(input[1..]);
        right.CopyTo(input[(1 + DigestBytes)..]);
        Tiger192.Hash(input, parent);
    }

    private sealed class TreeAccumulator
    {
        private readonly byte[] nodes = new byte[64 * DigestBytes];
        private ulong pending;

        internal void Add(ReadOnlySpan<byte> block)
        {
            Span<byte> input = stackalloc byte[1 + SegmentBytes];
            input[0] = 0;
            block.CopyTo(input[1..]);
            Span<byte> current = stackalloc byte[DigestBytes];
            Tiger192.Hash(input[..(block.Length + 1)], current);
            int level = 0;
            while ((pending & (1UL << level)) != 0)
            {
                Join(nodes.AsSpan(level * DigestBytes, DigestBytes), current, current);
                level++;
            }
            current.CopyTo(nodes.AsSpan(level * DigestBytes, DigestBytes));
            pending++;
        }

        internal byte[] Root()
        {
            int lowest = BitOperations.TrailingZeroCount(pending);
            var root = nodes.AsSpan(lowest * DigestBytes, DigestBytes).ToArray();
            ulong rest = pending & (pending - 1);
            while (rest != 0)
            {
                int level = BitOperations.TrailingZeroCount(rest);
                Join(nodes.AsSpan(level * DigestBytes, DigestBytes), root, root);
                rest &= rest - 1;
            }
            return root;
        }
    }

    private static void WriteRecord(Stream output, byte flag, byte format, string id, string type, ReadOnlySpan<byte> data)
    {
        byte[] idBytes = Encoding.ASCII.GetBytes(id), typeBytes = Encoding.ASCII.GetBytes(type);
        Span<byte> header = stackalloc byte[12];
        header.Clear();
        header[0] = (byte)(8 | flag);
        header[1] = (byte)(format << 4);
        BinaryPrimitives.WriteUInt16BigEndian(header[4..], (ushort)idBytes.Length);
        BinaryPrimitives.WriteUInt16BigEndian(header[6..], (ushort)typeBytes.Length);
        BinaryPrimitives.WriteUInt32BigEndian(header[8..], (uint)data.Length);
        output.Write(header);
        WritePadded(output, idBytes);
        WritePadded(output, typeBytes);
        WritePadded(output, data);
    }

    private static void WritePadded(Stream output, ReadOnlySpan<byte> data)
    {
        output.Write(data);
        for (int padding = Padding(data.Length); padding > 0; padding--) output.WriteByte(0);
    }

    private static int Padding(int length) => (4 - length % 4) % 4;

    private ref struct DimeReader(ReadOnlySpan<byte> data)
    {
        private ReadOnlySpan<byte> remaining = data;
        internal bool AtEnd => remaining.IsEmpty;

        internal (string Id, string Type, byte[] Data) ReadRecord(byte flags, byte format)
        {
            var header = Take(12, padded: false);
            if (header[0] != (8 | flags) || header[1] != (format << 4))
                throw new InvalidDataException(I18n.Diagnostic("The DIME record has unexpected flags or another type.", "74745abb87ae"));
            _ = Take(BinaryPrimitives.ReadUInt16BigEndian(header[2..]));
            var id = Take(BinaryPrimitives.ReadUInt16BigEndian(header[4..]));
            var type = Take(BinaryPrimitives.ReadUInt16BigEndian(header[6..]));
            uint bytes = BinaryPrimitives.ReadUInt32BigEndian(header[8..]);
            if (id.Length > 512 || type.Length > 256 || bytes > MaximumMessageBytes)
                throw new InvalidDataException(I18n.Diagnostic("The DIME record exceeds the size limit.", "efbf19c66a0c"));
            return (Encoding.ASCII.GetString(id), Encoding.ASCII.GetString(type), Take((int)bytes).ToArray());
        }

        private ReadOnlySpan<byte> Take(int length, bool padded = true)
        {
            int skip = length + (padded ? Padding(length) : 0);
            if (skip > remaining.Length) throw new InvalidDataException(I18n.Diagnostic("The DIME record was cut off.", "4f5bb47e2ee0"));
            var part = remaining[..length];
            remaining = remaining[skip..];
            return part;
        }
    }
}
