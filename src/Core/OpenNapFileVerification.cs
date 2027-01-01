using System.Buffers;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

internal sealed class OpenNapFileVerification(string md5, int blockSize, byte[][] hashes)
{
    internal string Md5 { get; } = md5;
    internal int BlockSize { get; } = blockSize;

    internal bool Check(long offset, ReadOnlySpan<byte> bytes)
    {
        int index = checked((int)(offset / BlockSize));
        Span<byte> digest = stackalloc byte[32];
        SHA256.HashData(bytes, digest);
        return CryptographicOperations.FixedTimeEquals(hashes[index], digest);
    }

    internal static async Task<OpenNapFileVerification> Read(FileStream input, CancellationToken token)
    {
        int length = (int)Math.Clamp(1 + input.Length / 4096, 64 * 1024, 4 * 1024 * 1024);
        byte[] page = ArrayPool<byte>.Shared.Rent(length);
        using var fileHash = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        List<byte[]> blocks = [];
        try
        {
            long remaining = input.Length;
            while (remaining > 0)
            {
                int count = (int)Math.Min(remaining, length);
                await input.ReadExactlyAsync(page.AsMemory(0, count), token);
                fileHash.AppendData(page, 0, count);
                blocks.Add(SHA256.HashData(page.AsSpan(0, count)));
                remaining -= count;
            }
            return new(Convert.ToHexStringLower(fileHash.GetHashAndReset()), length, [.. blocks]);
        }
        finally { ArrayPool<byte>.Shared.Return(page, clearArray: true); }
    }
}
