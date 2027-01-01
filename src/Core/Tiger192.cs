using System.Buffers.Binary;

namespace MultiTunnelDL.Core;

// Tiger/192 by Ross Anderson and Eli Biham. The published S-box generator
// keeps the four standard tables reproducible without an external dependency.
internal static class Tiger192
{
    internal const int DigestBytes = 24;
    private static readonly ulong[] Tables = GenerateTables();

    internal static void Hash(ReadOnlySpan<byte> input, Span<byte> digest)
    {
        Span<ulong> state = stackalloc ulong[3];
        Initialize(state);
        int bytes = input.Length;
        while (input.Length >= 64)
        {
            Compress(input[..64], state, Tables);
            input = input[64..];
        }
        Span<byte> tail = stackalloc byte[64];
        tail.Clear();
        input.CopyTo(tail);
        tail[input.Length] = 1; // The original Tiger padding used by TTH.
        if (input.Length >= 56)
        {
            Compress(tail, state, Tables);
            tail.Clear();
        }
        BinaryPrimitives.WriteUInt64LittleEndian(tail[56..], (ulong)bytes * 8);
        Compress(tail, state, Tables);
        for (int index = 0; index < state.Length; index++)
            BinaryPrimitives.WriteUInt64LittleEndian(digest[(index * 8)..], state[index]);
    }

    private static void Initialize(Span<ulong> state)
    {
        state[0] = 0x0123456789abcdefUL;
        state[1] = 0xfedcba9876543210UL;
        state[2] = 0xf096a5b4c3b2e187UL;
    }

    private static ulong[] GenerateTables()
    {
        ReadOnlySpan<byte> seed = "Tiger - A Fast New Hash Function, by Ross Anderson and Eli Biham"u8;
        var table = new ulong[1024];
        for (int index = 0; index < table.Length; index++)
            table[index] = 0x0101010101010101UL * (uint)(index & 255);
        Span<ulong> state = stackalloc ulong[3];
        Initialize(state);
        int word = 2;
        for (int pass = 0; pass < 5; pass++)
        {
            for (int index = 0; index < 256; index++)
            {
                for (int box = 0; box < table.Length; box += 256)
                {
                    word = (word + 1) % 3;
                    if (word == 0) Compress(seed, state, table);
                    int entry = box + index;
                    for (int shift = 0; shift < 64; shift += 8)
                    {
                        int other = box + ByteAt(state[word], shift);
                        ulong delta = (table[entry] ^ table[other]) & (255UL << shift);
                        table[entry] ^= delta;
                        table[other] ^= delta;
                    }
                }
            }
        }
        return table;
    }

    private static void Compress(ReadOnlySpan<byte> block, Span<ulong> state, ulong[] table)
    {
        Span<ulong> words = stackalloc ulong[8];
        for (int index = 0; index < words.Length; index++)
            words[index] = BinaryPrimitives.ReadUInt64LittleEndian(block[(index * 8)..]);
        ulong a = state[0], b = state[1], c = state[2];
        Pass(ref a, ref b, ref c, words, table, 5);
        Schedule(words);
        Pass(ref c, ref a, ref b, words, table, 7);
        Schedule(words);
        Pass(ref b, ref c, ref a, words, table, 9);
        state[0] ^= a;
        state[1] = unchecked(b - state[1]);
        state[2] = unchecked(c + state[2]);
    }

    private static void Pass(ref ulong a, ref ulong b, ref ulong c, ReadOnlySpan<ulong> words, ulong[] table, ulong multiplier)
    {
        Round(ref a, ref b, ref c, words[0], table, multiplier);
        Round(ref b, ref c, ref a, words[1], table, multiplier);
        Round(ref c, ref a, ref b, words[2], table, multiplier);
        Round(ref a, ref b, ref c, words[3], table, multiplier);
        Round(ref b, ref c, ref a, words[4], table, multiplier);
        Round(ref c, ref a, ref b, words[5], table, multiplier);
        Round(ref a, ref b, ref c, words[6], table, multiplier);
        Round(ref b, ref c, ref a, words[7], table, multiplier);
    }

    private static void Round(ref ulong a, ref ulong b, ref ulong c, ulong input, ulong[] table, ulong multiplier)
    {
        c ^= input;
        a = unchecked(a - (table[ByteAt(c, 0)] ^ table[256 + ByteAt(c, 16)] ^
            table[512 + ByteAt(c, 32)] ^ table[768 + ByteAt(c, 48)]));
        b = unchecked((b + (table[768 + ByteAt(c, 8)] ^ table[512 + ByteAt(c, 24)] ^
            table[256 + ByteAt(c, 40)] ^ table[ByteAt(c, 56)])) * multiplier);
    }

    private static int ByteAt(ulong value, int shift) => (int)((value >> shift) & 255);

    private static void Schedule(Span<ulong> word)
    {
        unchecked
        {
            word[0] -= word[7] ^ 0xa5a5a5a5a5a5a5a5UL;
            word[1] ^= word[0];
            word[2] += word[1];
            word[3] -= word[2] ^ (~word[1] << 19);
            word[4] ^= word[3];
            word[5] += word[4];
            word[6] -= word[5] ^ (~word[4] >> 23);
            word[7] ^= word[6];
            word[0] += word[7];
            word[1] -= word[0] ^ (~word[7] << 19);
            word[2] ^= word[1];
            word[3] += word[2];
            word[4] -= word[3] ^ (~word[2] >> 23);
            word[5] ^= word[4];
            word[6] += word[5];
            word[7] -= word[6] ^ 0x0123456789abcdefUL;
        }
    }
}
