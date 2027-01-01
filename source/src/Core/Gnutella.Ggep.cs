using System.IO.Compression;
using System.Text;

namespace MultiTunnelDL.Core;

internal static partial class Gnutella
{
    private static bool ReadGgep(ReadOnlySpan<byte> block, out int consumed, out string? digest, out long? size, out string? tigerRoot)
    {
        int offset = 0;
        consumed = 0;
        digest = null;
        size = null;
        tigerRoot = null;
        for (int entry = 0; entry < 32 && offset < block.Length; entry++)
        {
            if (!ReadGgepEntry(block, ref offset, out byte header, out var id, out var wire)) return false;
            if (id.SequenceEqual("H"u8) || id.SequenceEqual("u"u8))
            {
                var data = DecodeExtension(wire, header);
                string? root = null;
                string? value = id[0] == 'u' ? TextUrn(Encoding.ASCII.GetString(data), out root) : data switch
                {
                    [1, ..] when data.Length == 21 => EncodeSha1(data.AsSpan(1, 20)),
                    [2, ..] when data.Length == 45 => EncodeSha1(data.AsSpan(1, 20)),
                    _ => null
                };
                if (id[0] == 'H' && data is [2, ..] && data.Length == 45)
                    root = EncodeTigerRoot(data.AsSpan(21, 24));
                if (value is not null)
                {
                    if (digest is not null && digest != value) return false;
                    digest = value;
                    if (root is not null)
                    {
                        if (tigerRoot is not null && tigerRoot != root) return false;
                        tigerRoot = root;
                    }
                }
            }
            else if (id.SequenceEqual("LF"u8))
            {
                if ((header & 0x20) != 0) return false;
                byte[] data = DecodeExtension(wire, header);
                if (data.Length == 0 || data[^1] == 0 || ReadSize(data) is not long largeFile ||
                    size is not null && size != largeFile) return false;
                size = largeFile;
            }
            if ((header & 0x80) != 0)
            {
                consumed = offset;
                return true;
            }
        }
        return false;
    }

    internal static long? ReadSize(ReadOnlySpan<byte> data)
    {
        if (data.Length is < 1 or > 8) return null;
        ulong size = 0;
        for (int index = data.Length - 1; index >= 0; index--) size = (size << 8) | data[index];
        return size <= long.MaxValue ? (long)size : null;
    }

    private static bool ReadGgepEntry(ReadOnlySpan<byte> block, ref int offset, out byte header,
        out ReadOnlySpan<byte> id, out ReadOnlySpan<byte> wire)
    {
        id = wire = default;
        header = block[offset++];
        int idLength = header & 15;
        if (idLength == 0 || (header & 0x10) != 0 || idLength >= block.Length - offset) return false;
        id = block.Slice(offset, idLength);
        offset += idLength;
        int length = ReadGgepLength(block, ref offset);
        if (length < 0 || length > block.Length - offset) return false;
        wire = block.Slice(offset, length);
        offset += length;
        return true;
    }

    private static int ReadGgepLength(ReadOnlySpan<byte> block, ref int offset)
    {
        int length = 0;
        for (int group = 0; group < 3 && offset < block.Length; group++)
        {
            byte next = block[offset++];
            length = (length << 6) | (next & 0x3f);
            if ((next & 0xc0) == 0x40) return length;
            if ((next & 0xc0) != 0x80) return -1;
        }
        return -1;
    }

    internal static Dictionary<string, byte[]>? ReadGgepFields(ReadOnlySpan<byte> value, params string[] fields)
    {
        var decoded = ReadGgepFields(value, out int consumed, fields);
        return consumed == value.Length ? decoded : null;
    }

    private static Dictionary<string, byte[]>? ReadGgepFields(ReadOnlySpan<byte> value, out int consumed, params string[] fields)
    {
        consumed = 0;
        if (value.IsEmpty || value[0] != 0xc3) return null;
        var block = value[1..];
        var found = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        int offset = 0;
        for (int entry = 0; entry < 32 && offset < block.Length; entry++)
        {
            if (!ReadGgepEntry(block, ref offset, out byte header, out var id, out var wire)) return null;
            string name = Encoding.ASCII.GetString(id);
            if (fields.Contains(name, StringComparer.Ordinal))
            {
                byte[] data = DecodeExtension(wire, header);
                if ((wire.Length > 0 && data.Length == 0) || !found.TryAdd(name, data)) return null;
            }
            if ((header & 0x80) != 0)
            {
                consumed = offset + 1;
                return found;
            }
        }
        return null;
    }

    private static byte[] DecodeExtension(ReadOnlySpan<byte> wire, byte header)
    {
        if (wire.Length is 0 or > 256) return [];
        var data = (header & 0x40) != 0 ? DecodeCobs(wire) : wire.ToArray();
        if (data.Length == 0 || (header & 0x20) == 0) return data;
        using var input = new MemoryStream(data, writable: false);
        using var zipped = new ZLibStream(input, CompressionMode.Decompress);
        var expanded = new byte[257];
        try
        {
            int length = zipped.ReadAtLeast(expanded, expanded.Length, false);
            return length == expanded.Length ? [] : expanded[..length];
        }
        catch (InvalidDataException) { return []; }
    }

    private static byte[] DecodeCobs(ReadOnlySpan<byte> wire)
    {
        var output = new byte[wire.Length];
        int written = 0;
        while (!wire.IsEmpty)
        {
            int count = wire[0] - 1;
            if (count < 0 || count >= wire.Length || wire.Slice(1, count).Contains((byte)0)) return [];
            wire.Slice(1, count).CopyTo(output.AsSpan(written));
            written += count;
            wire = wire[(count + 1)..];
            if (count < 254 && !wire.IsEmpty) output[written++] = 0;
        }
        return output[..written];
    }

    internal static string EncodeSha1(ReadOnlySpan<byte> raw) => ToBase32(raw);
    internal static string EncodeTigerRoot(ReadOnlySpan<byte> raw) => ToBase32(raw);

    private static string ToBase32(ReadOnlySpan<byte> raw)
    {
        Span<char> text = stackalloc char[(raw.Length * 8 + 4) / 5];
        int value = 0, bits = 0, index = 0;
        foreach (byte octet in raw)
        {
            value = (value << 8) | octet;
            bits += 8;
            while (bits >= 5)
            {
                bits -= 5;
                text[index++] = Alphabet[(value >> bits) & 31];
            }
        }
        if (bits != 0) text[index] = Alphabet[(value << (5 - bits)) & 31];
        return new string(text);
    }
}
