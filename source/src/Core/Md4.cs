using System.Buffers.Binary;
using System.Numerics;

namespace MultiTunnelDL.Core;

internal sealed class Md4
{
    private static readonly int[] SecondRound = [0, 4, 8, 12, 1, 5, 9, 13, 2, 6, 10, 14, 3, 7, 11, 15];
    private static readonly int[] ThirdRound = [0, 8, 4, 12, 2, 10, 6, 14, 1, 9, 5, 13, 3, 11, 7, 15];
    private static readonly int[] FirstShifts = [3, 7, 11, 19];
    private static readonly int[] SecondShifts = [3, 5, 9, 13];
    private static readonly int[] ThirdShifts = [3, 9, 11, 15];
    private readonly byte[] tail = new byte[64];
    private int buffered;
    private ulong bytes;
    private uint a = 0x67452301, b = 0xefcdab89, c = 0x98badcfe, d = 0x10325476;

    internal void Append(ReadOnlySpan<byte> input)
    {
        bytes += (ulong)input.Length;
        if (buffered > 0)
        {
            int count = Math.Min(tail.Length - buffered, input.Length);
            input[..count].CopyTo(tail.AsSpan(buffered));
            input = input[count..];
            buffered += count;
            if (buffered < tail.Length) return;
            Compress(tail);
        }
        while (input.Length >= 64)
        {
            Compress(input[..64]);
            input = input[64..];
        }
        input.CopyTo(tail);
        buffered = input.Length;
    }

    internal byte[] Finish()
    {
        ulong bits = bytes * 8;
        Span<byte> padding = stackalloc byte[72];
        padding.Clear();
        padding[0] = 128;
        int count = buffered < 56 ? 64 - buffered : 128 - buffered;
        BinaryPrimitives.WriteUInt64LittleEndian(padding.Slice(count - 8, 8), bits);
        Append(padding[..count]);
        var result = new byte[16];
        BinaryPrimitives.WriteUInt32LittleEndian(result, a);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4), b);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(8), c);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(12), d);
        return result;
    }

    private void Compress(ReadOnlySpan<byte> block)
    {
        Span<uint> words = stackalloc uint[16];
        for (int i = 0; i < 16; i++) words[i] = BinaryPrimitives.ReadUInt32LittleEndian(block.Slice(i * 4, 4));
        uint w = a, x = b, y = c, z = d;
        for (int i = 0; i < 16; i++)
            (w, x, y, z) = (z, BitOperations.RotateLeft(unchecked(w + ((x & y) | (~x & z)) + words[i]), FirstShifts[i % 4]), x, y);
        for (int i = 0; i < 16; i++)
            (w, x, y, z) = (z, BitOperations.RotateLeft(unchecked(w + ((x & y) | (x & z) | (y & z)) + words[SecondRound[i]] + 0x5a827999),
                SecondShifts[i % 4]), x, y);
        for (int i = 0; i < 16; i++)
            (w, x, y, z) = (z, BitOperations.RotateLeft(unchecked(w + (x ^ y ^ z) + words[ThirdRound[i]] + 0x6ed9eba1),
                ThirdShifts[i % 4]), x, y);
        a = unchecked(a + w);
        b = unchecked(b + x);
        c = unchecked(c + y);
        d = unchecked(d + z);
    }
}
