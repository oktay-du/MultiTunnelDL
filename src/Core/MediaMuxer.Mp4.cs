using System.Buffers.Binary;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

internal static partial class MediaMuxer
{
    internal sealed record Mp4TrackSignature(uint Timescale, string SampleDescription);
    private const int MaximumMovieHeader = 2 * 1024 * 1024;

    internal static async Task<Mp4TrackSignature> ReadMp4Signature(string path, bool video, CancellationToken token)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous);
        var prefix = new byte[16];
        for (int box = 0; box < 64 && stream.Position < stream.Length; box++)
        {
            long start = stream.Position;
            await stream.ReadExactlyAsync(prefix.AsMemory(0, 8), token);
            if (BinaryPrimitives.ReadUInt32BigEndian(prefix) == 1)
                await stream.ReadExactlyAsync(prefix.AsMemory(8), token);
            long size = Mp4BoxLength(prefix, stream.Length - start, out int header);
            if (prefix.AsSpan(4, 4).SequenceEqual("moov"u8))
            {
                long payload = size - header;
                if (payload is < 1 or > MaximumMovieHeader) throw InvalidMp4();
                var movie = new byte[(int)payload];
                await stream.ReadExactlyAsync(movie, token);
                return ParseSignature(movie, video);
            }
            stream.Position = start + size;
        }
        throw InvalidMp4();
    }

    private static Mp4TrackSignature ParseSignature(ReadOnlySpan<byte> movie, bool video)
    {
        var media = Mp4Box(Mp4Box(movie, "trak"u8), "mdia"u8);
        var handler = Mp4Box(media, "hdlr"u8);
        if (handler.Length < 12 || !handler.Slice(8, 4).SequenceEqual(video ? "vide"u8 : "soun"u8))
            throw InvalidMp4();
        var header = Mp4Box(media, "mdhd"u8);
        int offset = header[0] switch { 0 => 12, 1 => 20, _ => throw InvalidMp4() };
        if (header.Length < offset + 4) throw InvalidMp4();
        uint timescale = BinaryPrimitives.ReadUInt32BigEndian(header[offset..]);
        var sample = Mp4Box(Mp4Box(Mp4Box(media, "minf"u8), "stbl"u8), "stsd"u8);
        if (timescale == 0 || sample.Length < 16 || BinaryPrimitives.ReadUInt32BigEndian(sample[4..]) != 1)
            throw InvalidMp4();
        var entry = sample[8..];
        if (Mp4BoxLength(entry, entry.Length, out _) != entry.Length ||
            entry.Slice(4, 4).SequenceEqual("encv"u8) || entry.Slice(4, 4).SequenceEqual("enca"u8))
            throw InvalidMp4();
        return new(timescale, Convert.ToHexStringLower(SHA256.HashData(entry)));
    }

    private static ReadOnlySpan<byte> Mp4Box(ReadOnlySpan<byte> container, ReadOnlySpan<byte> type)
    {
        ReadOnlySpan<byte> result = default;
        while (!container.IsEmpty)
        {
            int size = (int)Mp4BoxLength(container, container.Length, out int header);
            if (container.Slice(4, 4).SequenceEqual(type))
            {
                if (!result.IsEmpty || size == header) throw InvalidMp4();
                result = container.Slice(header, size - header);
            }
            container = container[size..];
        }
        return result.IsEmpty ? throw InvalidMp4() : result;
    }

    private static long Mp4BoxLength(ReadOnlySpan<byte> bytes, long available, out int header)
    {
        if (bytes.Length < 8) throw InvalidMp4();
        ulong size = BinaryPrimitives.ReadUInt32BigEndian(bytes);
        header = 8;
        if (size == 1)
        {
            if (bytes.Length < 16) throw InvalidMp4();
            size = BinaryPrimitives.ReadUInt64BigEndian(bytes[8..]);
            header = 16;
        }
        if (size == 0) size = (ulong)available;
        if (size < (ulong)header || size > (ulong)available) throw InvalidMp4();
        return (long)size;
    }

    private static FormatException InvalidMp4() =>
        new("The DASH complete output requires a full unencrypted MP4 track per section.");
}
