using System.Buffers;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

internal static class FastTrackMd5Tree
{
    private const int BlockBytes = 32768;

    internal static async Task<string> Root(Stream source, CancellationToken token, IncrementalHash? wholeFileHash = null)
    {
        source.Position = 0;
        long remaining = source.Length;
        if (remaining == 0) return Convert.ToHexStringLower(MD5.HashData([]));
        byte[] buffer = ArrayPool<byte>.Shared.Rent(BlockBytes);
        byte[]?[] branches = new byte[64][];
        ulong blocks = 0;
        try
        {
            while (remaining > 0)
            {
                int length = (int)Math.Min(BlockBytes, remaining);
                await source.ReadExactlyAsync(buffer.AsMemory(0, length), token);
                wholeFileHash?.AppendData(buffer, 0, length);
                byte[] node = MD5.HashData(buffer.AsSpan(0, length));
                int height = 0;
                while (branches[height] is { } left)
                {
                    node = Join(left, node);
                    branches[height++] = null;
                }
                branches[height] = node;
                remaining -= length;
                blocks++;
            }
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }

        token.ThrowIfCancellationRequested();
        int rootHeight = System.Numerics.BitOperations.TrailingZeroCount(blocks);
        byte[] root = branches[rootHeight]!;
        if (blocks == 1) return Convert.ToHexStringLower(MD5.HashData(root));
        for (int height = rootHeight + 1; height < branches.Length; height++)
        {
            if (branches[height] is not { } left) continue;
            while (rootHeight < height)
            {
                root = MD5.HashData(root);
                rootHeight++;
            }
            root = Join(left, root);
            rootHeight = height + 1;
        }
        return Convert.ToHexStringLower(root);
    }

    private static byte[] Join(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right)
    {
        Span<byte> pair = stackalloc byte[32];
        left.CopyTo(pair);
        right.CopyTo(pair[16..]);
        return MD5.HashData(pair);
    }
}
