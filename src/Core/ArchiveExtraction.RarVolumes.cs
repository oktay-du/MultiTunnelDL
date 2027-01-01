using System.Buffers.Binary;

namespace MultiTunnelDL.Core;

public static partial class ArchiveExtraction
{
    private const ulong Rar5SplitBefore = 0x08;
    private const ulong Rar5SplitAfter = 0x10;
    private const ulong Rar5SplitFlags = Rar5SplitBefore | Rar5SplitAfter;

    private readonly record struct Rar5Span(Stream Source, long Offset, long Length);
    private sealed record Rar5VolumeBlock(int Volume, ulong Type, ulong Flags, int ExtraSize,
        ReadOnlyMemory<byte> Body, Rar5File? File, Rar5Span Packed);

    // A split member is one encrypted stream. A volume can end in the middle of an AES block.
    // Present a single header and the original packed bytes to SharpCompress for each member.
    private static Rar5Span[] JoinRar5Volumes(List<Rar5VolumeBlock> blocks, int volumeCount, CancellationToken token)
    {
        var volumes = blocks.GroupBy(block => block.Volume).ToArray();
        if (volumes.Length != volumeCount) throw InvalidRarHeader();
        var joined = new List<Rar5Span>();
        var packed = new List<Rar5Span>();
        Rar5VolumeBlock? previousPart = null;
        long packedSize = 0;
        ulong archiveSolid = 0;
        AddHeader("Rar!\u001a\u0007\u0001\u0000"u8.ToArray());
        for (int index = 0; index < volumes.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var entries = volumes[index].ToArray();
            var main = entries[0];
            var end = entries[^1];
            if (main.Type != 1 || end.Type != 5 || main.Volume != index) throw InvalidRarHeader();
            var fields = new RarHeaderFields(main.Body.Span);
            ulong flags = fields.Variable();
            ulong volume = (flags & 2) != 0 ? fields.Variable() : 0;
            var endFields = new RarHeaderFields(end.Body.Span);
            if ((flags & 1) == 0 || volume != (ulong)index ||
                ((endFields.Variable() & 1) != 0) != (index < volumes.Length - 1))
                throw InvalidRarHeader();
            if (index == 0)
            {
                archiveSolid = flags & 4;
                AddHeader(EncodeRar5Block(1, 0, 0, 0, [(byte)archiveSolid]));
            }
            else if ((flags & 4) != archiveSolid) throw InvalidRarHeader();

            foreach (var block in entries.AsSpan(1, entries.Length - 2))
            {
                token.ThrowIfCancellationRequested();
                if (block.File is not { } file) throw InvalidRarHeader();
                bool continuation = (block.Flags & Rar5SplitBefore) != 0;
                bool more = (block.Flags & Rar5SplitAfter) != 0;
                if (continuation != (previousPart is not null) ||
                    previousPart is { File: { } prior } &&
                    (block.Volume != previousPart.Volume + 1 || file.Name != prior.Name ||
                     file.Compression != prior.Compression || file.Attributes != prior.Attributes ||
                     file.HostOs != prior.HostOs || file.Redirected != prior.Redirected ||
                     !file.CipherParameters.AsSpan().SequenceEqual(prior.CipherParameters.AsSpan())) ||
                    (continuation || more) && file.Proof is null)
                    throw InvalidRarHeader();
                if (block.Packed.Length > 0) packed.Add(block.Packed);
                if (block.Packed.Length > long.MaxValue - packedSize) throw InvalidRarHeader();
                packedSize += block.Packed.Length;
                if (more)
                {
                    previousPart = block;
                    continue;
                }
                if (file.CipherParameters is not null && packedSize % Rar5CipherBlock != 0) throw InvalidRarHeader();
                AddHeader(EncodeRar5Block(2, block.Flags & ~Rar5SplitFlags, block.ExtraSize, packedSize, block.Body.Span));
                joined.AddRange(packed);
                packed.Clear();
                packedSize = 0;
                previousPart = null;
            }
        }
        if (previousPart is not null) throw InvalidRarHeader();
        AddHeader(EncodeRar5Block(5, 0, 0, 0, [0]));
        return joined.ToArray();

        void AddHeader(byte[] bytes) => joined.Add(new(new MemoryStream(bytes, writable: false), 0, bytes.Length));
    }

    private static byte[] EncodeRar5Block(ulong type, ulong flags, int extraSize, long packedSize, ReadOnlySpan<byte> body)
    {
        using var header = new MemoryStream();
        using var headerWriter = new BinaryWriter(header);
        headerWriter.Write7BitEncodedInt64((long)type);
        headerWriter.Write7BitEncodedInt64(unchecked((long)flags));
        if ((flags & 1) != 0) headerWriter.Write7BitEncodedInt(extraSize);
        if ((flags & 2) != 0) headerWriter.Write7BitEncodedInt64(packedSize);
        else if (packedSize != 0) throw InvalidRarHeader();
        headerWriter.Write(body);
        if (header.Length > Rar5MaximumHeader) throw InvalidRarHeader();

        using var block = new MemoryStream();
        using var writer = new BinaryWriter(block);
        writer.Write(0u);
        writer.Write7BitEncodedInt((int)header.Length);
        writer.Write(header.GetBuffer().AsSpan(0, (int)header.Length));
        var result = block.ToArray();
        var crc = new Crc32Accumulator();
        crc.Append(result.AsSpan(4));
        BinaryPrimitives.WriteUInt32LittleEndian(result, crc.Value);
        return result;
    }

    private sealed class Rar5JoinedStream : Stream
    {
        private readonly Rar5Span[] spans;
        private readonly long[] ends;
        private long position;

        internal Rar5JoinedStream(Rar5Span[] spans)
        {
            this.spans = spans;
            ends = new long[spans.Length];
            long end = 0;
            for (int index = 0; index < spans.Length; index++)
            {
                if (spans[index].Length > long.MaxValue - end) throw InvalidRarHeader();
                ends[index] = end += spans[index].Length;
            }
        }

        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => ends[^1];
        public override long Position { get => position; set => Seek(value, SeekOrigin.Begin); }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            if (buffer.IsEmpty || position >= Length) return 0;
            int index = Array.BinarySearch(ends, position + 1);
            if (index < 0) index = ~index;
            int read = 0;
            while (read < buffer.Length && index < spans.Length)
            {
                var span = spans[index];
                long remaining = ends[index] - position;
                int count = (int)Math.Min(remaining, buffer.Length - read);
                span.Source.Position = span.Offset + span.Length - remaining;
                span.Source.ReadExactly(buffer.Slice(read, count));
                read += count;
                position += count;
                index++;
            }
            return read;
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            long next = checked(offset + (origin switch
            {
                SeekOrigin.Begin => 0,
                SeekOrigin.Current => position,
                SeekOrigin.End => Length,
                _ => throw new ArgumentOutOfRangeException(nameof(origin))
            }));
            if (next < 0) throw new IOException(I18n.Diagnostic("The RAR5 reading position is before the data start.", "2b5681f0df3e"));
            return position = next;
        }

        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
