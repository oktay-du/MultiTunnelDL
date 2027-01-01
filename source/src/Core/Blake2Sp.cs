using System.Buffers.Binary;
using System.Numerics;

namespace MultiTunnelDL.Core;

// RFC 7693 compression with the eight-leaf BLAKE2sp tree used by RAR5.
internal sealed class Blake2Sp
{
    private const int BlockSize = 64;
    private const int DigestSize = 32;
    private const int LeafCount = 8;
    private readonly State[] leaves = Enumerable.Range(0, LeafCount)
        .Select(index => new State(index, 0, index == LeafCount - 1)).ToArray();
    private int leafIndex;
    private int stripeLength;
    private bool finished;

    public void Append(ReadOnlySpan<byte> data)
    {
        if (finished) throw new InvalidOperationException("The BLAKE2sp digest has already been finalized.");
        while (!data.IsEmpty)
        {
            int size = Math.Min(data.Length, BlockSize - stripeLength);
            leaves[leafIndex].Append(data[..size]);
            data = data[size..];
            stripeLength += size;
            if (stripeLength == BlockSize)
            {
                leafIndex = (leafIndex + 1) % LeafCount;
                stripeLength = 0;
            }
        }
    }

    public byte[] Finish()
    {
        if (finished) throw new InvalidOperationException("The BLAKE2sp digest has already been finalized.");
        finished = true;
        var root = new State(0, 1, lastNode: true);
        Span<byte> digest = stackalloc byte[DigestSize];
        foreach (var leaf in leaves)
        {
            leaf.Finish(digest);
            root.Append(digest);
        }
        var result = new byte[DigestSize];
        root.Finish(result);
        return result;
    }

    private sealed class State
    {
        private static ReadOnlySpan<uint> Initial =>
        [
            0x6a09e667, 0xbb67ae85, 0x3c6ef372, 0xa54ff53a, 0x510e527f, 0x9b05688c, 0x1f83d9ab, 0x5be0cd19
        ];

        private static ReadOnlySpan<byte> Permutations =>
        [
             0,  1,  2,  3,  4,  5,  6,  7,  8,  9, 10, 11, 12, 13, 14, 15,
            14, 10,  4,  8,  9, 15, 13,  6,  1, 12,  0,  2, 11,  7,  5,  3,
            11,  8, 12,  0,  5,  2, 15, 13, 10, 14,  3,  6,  7,  1,  9,  4,
             7,  9,  3,  1, 13, 12, 11, 14,  2,  6,  5, 10,  4,  0, 15,  8,
             9,  0,  5,  7,  2,  4, 10, 15, 14,  1, 11, 12,  6,  8,  3, 13,
             2, 12,  6, 10,  0, 11,  8,  3,  4, 13,  7,  5, 15, 14,  1,  9,
            12,  5,  1, 15, 14, 13,  4, 10,  0,  7,  6,  3,  9,  2,  8, 11,
            13, 11,  7, 14, 12,  1,  3,  9,  5,  0, 15,  4,  8,  6,  2, 10,
             6, 15, 14,  9, 11,  3,  0,  8, 12,  2, 13,  7,  1,  4, 10,  5,
            10,  2,  8,  4,  7,  6,  1,  5, 15, 11,  9, 14,  3, 12, 13,  0
        ];

        private readonly uint[] hash = Initial.ToArray();
        private readonly byte[] block = new byte[BlockSize];
        private readonly bool lastNode;
        private int length;
        private ulong consumed;

        public State(int offset, uint depth, bool lastNode)
        {
            this.lastNode = lastNode;
            // Parameter bytes are little-endian. The inner and final digest lengths are both 32.
            hash[0] ^= DigestSize | LeafCount << 16 | 2u << 24;
            hash[2] ^= (uint)offset;
            hash[3] ^= depth << 16 | (uint)DigestSize << 24;
        }

        public void Append(ReadOnlySpan<byte> data)
        {
            while (!data.IsEmpty)
            {
                if (length == BlockSize)
                {
                    Compress(final: false);
                    length = 0;
                }
                int size = Math.Min(data.Length, BlockSize - length);
                data[..size].CopyTo(block.AsSpan(length));
                data = data[size..];
                length += size;
            }
        }

        public void Finish(Span<byte> digest)
        {
            block.AsSpan(length).Clear();
            Compress(final: true);
            for (int index = 0; index < hash.Length; index++)
                BinaryPrimitives.WriteUInt32LittleEndian(digest[(index * sizeof(uint))..], hash[index]);
        }

        private void Compress(bool final)
        {
            consumed += (uint)length;
            Span<uint> v = stackalloc uint[16];
            Span<uint> message = stackalloc uint[16];
            hash.CopyTo(v);
            Initial.CopyTo(v[8..]);
            for (int index = 0; index < message.Length; index++)
                message[index] = BinaryPrimitives.ReadUInt32LittleEndian(block.AsSpan(index * sizeof(uint)));
            v[12] ^= (uint)consumed;
            v[13] ^= (uint)(consumed >> 32);
            if (final)
            {
                v[14] = ~v[14];
                if (lastNode) v[15] = ~v[15];
            }
            var order = Permutations;
            for (int round = 0; round < 10; round++)
            {
                var s = order.Slice(round * 16, 16);
                Mix(v, 0, 4,  8, 12, message[s[0]],  message[s[1]]);
                Mix(v, 1, 5,  9, 13, message[s[2]],  message[s[3]]);
                Mix(v, 2, 6, 10, 14, message[s[4]],  message[s[5]]);
                Mix(v, 3, 7, 11, 15, message[s[6]],  message[s[7]]);
                Mix(v, 0, 5, 10, 15, message[s[8]],  message[s[9]]);
                Mix(v, 1, 6, 11, 12, message[s[10]], message[s[11]]);
                Mix(v, 2, 7,  8, 13, message[s[12]], message[s[13]]);
                Mix(v, 3, 4,  9, 14, message[s[14]], message[s[15]]);
            }
            for (int index = 0; index < hash.Length; index++)
                hash[index] ^= v[index] ^ v[index + 8];
        }

        private static void Mix(Span<uint> v, int a, int b, int c, int d, uint x, uint y)
        {
            v[a] = unchecked(v[a] + v[b] + x);
            v[d] = BitOperations.RotateRight(v[d] ^ v[a], 16);
            v[c] = unchecked(v[c] + v[d]);
            v[b] = BitOperations.RotateRight(v[b] ^ v[c], 12);
            v[a] = unchecked(v[a] + v[b] + y);
            v[d] = BitOperations.RotateRight(v[d] ^ v[a], 8);
            v[c] = unchecked(v[c] + v[d]);
            v[b] = BitOperations.RotateRight(v[b] ^ v[c], 7);
        }
    }
}
