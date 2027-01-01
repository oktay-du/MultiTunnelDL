using System.Buffers.Binary;

namespace MultiTunnelDL.Core;

// ZIP disks contain disk-relative directory offsets. Expose a seekable single-disk
// view while keeping the compressed payload in the original, locked volumes.
internal sealed class ClassicZipStream : Stream
{
    private readonly IReadOnlyList<Stream> disks;
    private readonly long[] starts;
    private readonly long directoryStart;
    private readonly byte[] directory;
    private long position;

    public ClassicZipStream(IReadOnlyList<Stream> disks)
    {
        this.disks = disks;
        starts = new long[disks.Count];
        Require(disks.Count >= 2 && disks[0].Length > 4 && disks.All(disk => disk.Length > 0),
            "The ZIP part set contains an empty or missing part.");
        Span<byte> signature = stackalloc byte[4];
        disks[0].Position = 0;
        disks[0].ReadExactly(signature);
        Require(U32(signature) == 0x08074b50, "In the first ZIP part, the spanning signature is missing.");
        for (var index = 1; index < disks.Count; index++)
            starts[index] = checked(starts[index - 1] + disks[index - 1].Length - (index == 1 ? 4 : 0));

        var last = disks[^1];
        int tailLength = (int)Math.Min(last.Length, 65557);
        var tail = new byte[tailLength];
        last.Position = last.Length - tailLength;
        last.ReadExactly(tail);
        int endOffset = tail.Length - 22;
        while (endOffset >= 0 && (U32(tail.AsSpan(endOffset)) != 0x06054b50 ||
            U16(tail.AsSpan(endOffset + 20)) != tail.Length - endOffset - 22))
            endOffset--;
        Require(endOffset >= 0, "In the last ZIP part, the final directory is missing.");
        var end = tail.AsSpan(endOffset);
        int entries = U16(end[10..]);
        long indexSize = U32(end[12..]);
        long indexOffset = U32(end[16..]);
        Require(U16(end[4..]) == disks.Count - 1 && U16(end[6..]) == disks.Count - 1 &&
            U16(end[8..]) == entries && entries <= 50000 && indexSize <= 16 * 1024 * 1024 &&
            indexOffset + indexSize == last.Length - tailLength + endOffset,
            "The ZIP part set is incomplete or uses an extended multipart directory.");
        directoryStart = checked(starts[^1] + indexOffset);
        Require(directoryStart < uint.MaxValue, "For this ZIP subset, ZIP64 is required.");
        directory = new byte[(int)indexSize + end.Length];
        last.Position = indexOffset;
        last.ReadExactly(directory);
        int cursor = 0;
        for (int entry = 0; entry < entries; entry++)
        {
            Require(indexSize - cursor >= 46, "The ZIP directory is incomplete.");
            var header = directory.AsSpan(cursor);
            int disk = U16(header[34..]);
            long local = U32(header[42..]);
            Require(U32(header) == 0x02014b50 && disk < disks.Count && local < disks[disk].Length &&
                (disk != 0 || local >= 4), "A ZIP entry refers to an invalid part.");
            long offset = checked(starts[disk] + local - (disk == 0 ? 4 : 0));
            Require(offset < directoryStart && offset <= uint.MaxValue, "A ZIP entry has an invalid offset.");
            BinaryPrimitives.WriteUInt16LittleEndian(header[34..], 0);
            BinaryPrimitives.WriteUInt32LittleEndian(header[42..], (uint)offset);
            cursor += 46 + U16(header[28..]) + U16(header[30..]) + U16(header[32..]);
        }
        Require(cursor == indexSize, "The zip subset contains an unsupported directory format.");
        var final = directory.AsSpan(cursor);
        BinaryPrimitives.WriteUInt16LittleEndian(final[4..], 0);
        BinaryPrimitives.WriteUInt16LittleEndian(final[6..], 0);
        BinaryPrimitives.WriteUInt32LittleEndian(final[16..], (uint)directoryStart);
    }

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => directoryStart + directory.Length;
    public override long Position
    {
        get => position;
        set => position = value >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        if (buffer.IsEmpty || Position >= Length) return 0;
        int count;
        if (Position >= directoryStart)
        {
            var tail = directory.AsSpan((int)(Position - directoryStart));
            count = Math.Min(tail.Length, buffer.Length);
            tail[..count].CopyTo(buffer);
        }
        else
        {
            int disk = Array.BinarySearch(starts, Position);
            if (disk < 0) disk = ~disk - 1;
            var stream = disks[disk];
            stream.Position = Position - starts[disk] + (disk == 0 ? 4 : 0);
            count = stream.Read(buffer[..(int)Math.Min(buffer.Length, Math.Min(stream.Length - stream.Position, directoryStart - Position))]);
        }
        Position += count;
        return count;
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        Position = checked(offset + (origin switch
        {
            SeekOrigin.Begin => 0,
            SeekOrigin.Current => Position,
            SeekOrigin.End => Length,
            _ => throw new ArgumentOutOfRangeException(nameof(origin))
        }));
        return Position;
    }

    public override void Flush() { }
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();

    private static uint U32(ReadOnlySpan<byte> value) => BinaryPrimitives.ReadUInt32LittleEndian(value);
    private static ushort U16(ReadOnlySpan<byte> value) => BinaryPrimitives.ReadUInt16LittleEndian(value);
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new IOException(message);
    }
}
