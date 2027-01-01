using System.Buffers.Binary;
using System.IO.Compression;
using System.Net;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record AresLinkPreview(string Kind, string Name, string Format, long? Size = null, string? Sha1 = null,
    string? Endpoint = null, string? AlternateEndpoint = null, string? Topic = null, string? Artist = null,
    string? Album = null, string? Genre = null, string? Date = null, string? Language = null, string[]? Sources = null,
    string? LegacyMd5 = null);

public static class AresLink
{
    private const string Scheme = "arlnk:";
    private const int MaxLink = 16384;
    private const int MaxPayload = 16384;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public static bool IsLink(string value) => value.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase);

    internal static string EncodeFile(string name, long size, ReadOnlySpan<byte> sha1, IEnumerable<IPEndPoint> peers)
    {
        using var payload = new MemoryStream();
        using var fields = new BinaryWriter(payload);
        fields.Write("0000000000000000"u8);
        fields.Write((uint)size);
        fields.Write(Encoding.UTF8.GetBytes(name));
        fields.Write((byte)0);
        foreach (var peer in peers)
        {
            fields.Write((byte)7);
            fields.Write(peer.Address.GetAddressBytes());
            fields.Write((ushort)peer.Port);
        }
        fields.Write((byte)8);
        fields.Write(sha1);
        if (size > int.MaxValue)
        {
            fields.Write((byte)9);
            fields.Write(size);
        }
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
            zlib.Write(payload.GetBuffer(), 0, (int)payload.Length);
        byte[] encoded = compressed.ToArray();
        Transform(encoded, encode: true);
        return "arlnk://" + Convert.ToBase64String(encoded);
    }

    public static AresLinkPreview Preview(string link)
    {
        link = link.Trim();
        if (link.Length > MaxLink || !IsLink(link) || link.Any(char.IsControl))
            throw new FormatException(I18n.Diagnostic("Add a valid Ares link with Arlnk:.", "12d0a2db05c7"));
        string value = link[Scheme.Length..];
        if (value.StartsWith("//", StringComparison.Ordinal)) value = value[2..];
        if (value.StartsWith("chatroom:", StringComparison.OrdinalIgnoreCase)) return ReadPlainRoom(value[9..]);
        if (value.StartsWith("dchat:", StringComparison.OrdinalIgnoreCase) || value.StartsWith("radio:", StringComparison.OrdinalIgnoreCase))
            throw new FormatException(I18n.Diagnostic("This Ares link is a private chat or radio link, and the preview reads files and rooms.", "9575ada38537"));
        byte[] payload = Unpack(value);
        if (payload.Length < 21) throw BadData();
        var legacyMd5 = payload.AsSpan(0, 16);
        long size = BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(16));
        ReadOnlySpan<byte> fields = payload.AsSpan(20);
        string name = TakeText(ref fields, 1024);
        if (size == 0 && name == "CHATCHANNEL") return ReadBinaryRoom(fields);
        if (size == 0 && name is ("CACHEADDR" or "DIRECTCONNECT"))
            throw new FormatException(I18n.Diagnostic("This Ares link contains a cache entry or a private chat invitation.", "d30744fe8fb4"));
        if (!ArchiveExtraction.IsSafeFileName(name)) throw BadData();
        return ReadFile(name, size, legacyMd5, fields);
    }

    private static AresLinkPreview ReadPlainRoom(string value)
    {
        int separator = value.IndexOf('|');
        if (separator < 1 || !OpenNapEndpoint.TryParse(value[..separator], 0, out var endpoint)) throw BadData();
        string name = Uri.UnescapeDataString(value[(separator + 1)..].TrimEnd('/'));
        if (name.Length is < 1 or > 512 || name.Any(char.IsControl)) throw BadData();
        return new("chatroom", name, "plain", Endpoint: endpoint.Text);
    }

    private static AresLinkPreview ReadBinaryRoom(ReadOnlySpan<byte> fields)
    {
        var primary = Take(ref fields, 6);
        var address = new IPAddress(primary[..4]);
        int port = BinaryPrimitives.ReadUInt16LittleEndian(primary[4..]);
        var alternate = new IPAddress(Take(ref fields, 4));
        string name = TakeText(ref fields, 1024);
        string topic = fields.IsEmpty ? "" : TakeText(ref fields, 4096);
        if (port == 0 || address.Equals(IPAddress.Any) || name.Length == 0 || !fields.IsEmpty) throw BadData();
        return new("chatroom", name, "binary", Endpoint: new IPEndPoint(address, port).ToString(),
            AlternateEndpoint: alternate.Equals(IPAddress.Any) ? null : new IPEndPoint(alternate, port).ToString(),
            Topic: topic.Length == 0 ? null : topic);
    }

    private static AresLinkPreview ReadFile(string name, long size, ReadOnlySpan<byte> legacyMd5, ReadOnlySpan<byte> fields)
    {
        HashSet<string> sources = new(StringComparer.Ordinal);
        string?[] metadata = new string?[5];
        string? sha1 = null;
        long? extendedSize = null;
        for (int field = 0; !fields.IsEmpty; field++)
        {
            if (field >= 128) throw BadData();
            byte tag = Take(ref fields, 1)[0];
            switch (tag)
            {
                case 0 when fields.IsEmpty:
                    break;
                case >= 2 and <= 6:
                    metadata[tag - 2] = TakeText(ref fields, 1024);
                    break;
                case 7:
                    var source = Take(ref fields, 6);
                    var address = new IPAddress(source[..4]);
                    int port = BinaryPrimitives.ReadUInt16LittleEndian(source[4..]);
                    if (port != 0 && !address.Equals(IPAddress.Any))
                        sources.Add(new IPEndPoint(address, port).ToString());
                    break;
                case 8:
                    var digest = Take(ref fields, 20);
                    if (digest.IndexOfAnyExcept((byte)0) < 0) throw BadData();
                    string encoded = Convert.ToHexStringLower(digest);
                    if (sha1 is not null && encoded != sha1) throw BadData();
                    sha1 = encoded;
                    break;
                case 9:
                    long extended = BinaryPrimitives.ReadInt64LittleEndian(Take(ref fields, 8));
                    if (extended < 0 || extendedSize is long previous && extended != previous) throw BadData();
                    extendedSize = extended;
                    break;
                default:
                    throw BadData();
            }
        }
        string? md5 = legacyMd5.IndexOfAnyExcept((byte)0) < 0 || legacyMd5.SequenceEqual("0000000000000000"u8)
            ? null : Convert.ToHexStringLower(legacyMd5);
        if (sha1 is null && md5 is null) throw new FormatException("The checksum is missing in the Ares file link.");
        return new("file", name, "binary", extendedSize ?? size, sha1, Artist: metadata[0], Album: metadata[1],
            Genre: metadata[2], Date: metadata[3], Language: metadata[4], Sources: [.. sources], LegacyMd5: md5);
    }

    private static byte[] Unpack(string value)
    {
        var base64 = Uri.UnescapeDataString(value);
        if (base64.Length is < 4 or > MaxLink || base64.Any(char.IsWhiteSpace)) throw BadData();
        byte[] compressed = Convert.FromBase64String(base64);
        if (compressed.Length < 6) throw BadData();
        Transform(compressed, encode: false);
        var buffer = new byte[MaxPayload + 1];
        using var input = new MemoryStream(compressed, writable: false);
        using var zlib = new ZLibStream(input, CompressionMode.Decompress);
        int count;
        try { count = zlib.ReadAtLeast(buffer, buffer.Length, false); }
        catch (InvalidDataException error) { throw new FormatException(I18n.Diagnostic("The Ares link does not contain a valid zlib data block.", "b5626db4592e"), error); }
        if (count > MaxPayload || Adler32(buffer.AsSpan(0, count)) != BinaryPrimitives.ReadUInt32BigEndian(compressed.AsSpan()[^4..]))
            throw BadData();
        return buffer[..count];
    }

    private static void Transform(Span<byte> bytes, bool encode)
    {
        ushort state = 28435;
        for (int index = 0; index < bytes.Length; index++)
        {
            byte before = bytes[index];
            bytes[index] ^= (byte)(state >> 8);
            byte cipher = encode ? bytes[index] : before;
            state = unchecked((ushort)((cipher + state) * 23219 + 36126));
        }
    }

    private static uint Adler32(ReadOnlySpan<byte> data)
    {
        const uint modulus = 65521;
        uint a = 1, b = 0;
        foreach (byte value in data)
        {
            a = (a + value) % modulus;
            b = (b + a) % modulus;
        }
        return (b << 16) | a;
    }

    internal static string TakeText(ref ReadOnlySpan<byte> fields, int maximum)
    {
        int end = fields.IndexOf((byte)0);
        if (end < 0 || end > maximum) throw BadData();
        var textBytes = Take(ref fields, end + 1)[..^1];
        string decoded;
        try { decoded = StrictUtf8.GetString(textBytes); }
        catch (DecoderFallbackException) { decoded = Encoding.Latin1.GetString(textBytes); }
        if (decoded.Any(char.IsControl)) throw BadData();
        return decoded;
    }

    private static ReadOnlySpan<byte> Take(ref ReadOnlySpan<byte> fields, int count)
    {
        if (count > fields.Length) throw BadData();
        var buffer = fields[..count];
        fields = fields[count..];
        return buffer;
    }

    private static FormatException BadData() => new("The Ares link contains invalid or incomplete data.");
}
