using System.Buffers;
using System.Buffers.Binary;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

public sealed record FastTrackFileIdentity(string FileName, long Size, string HashHex, string UuHashBase64, long SampledBytes);

public static class FastTrackIdentity
{
    private const int SampleBytes = 300 * 1024;
    private const long FirstMiddleSample = 1024 * 1024;

    public static async Task<FastTrackFileIdentity> ReadFile(string path, CancellationToken token)
    {
        await using var input = LocalShareFiles.Open(path, randomAccess: true);
        return await Read(input, Path.GetFileName(path), token);
    }

    internal static async Task<FastTrackFileIdentity> Read(Stream input, string name, CancellationToken token, bool includeBoundarySample = false)
    {
        long size = input.Length;
        int prefixSize = (int)Math.Min(SampleBytes, size);
        long sampled = prefixSize;
        var buffer = ArrayPool<byte>.Shared.Rent(SampleBytes);
        try
        {
            input.Position = 0;
            await input.ReadExactlyAsync(buffer.AsMemory(0, prefixSize), token);
            byte[] identity = new byte[20];
            MD5.HashData(buffer.AsSpan(0, prefixSize), identity);
            var smallHash = new Crc32Accumulator();
            if (size > SampleBytes)
            {
                long lastSampleEnd = SampleBytes;
                long lastMiddleStart = size - 2L * SampleBytes - (includeBoundarySample ? 0 : 1);
                for (long position = FirstMiddleSample; position <= lastMiddleStart; position *= 2)
                {
                    await Sample(position, SampleBytes);
                    lastSampleEnd = position + SampleBytes;
                    if (position > lastMiddleStart / 2) break;
                }
                int tailSize = (int)Math.Min(SampleBytes, size - lastSampleEnd);
                await Sample(size - tailSize, tailSize);
            }
            token.ThrowIfCancellationRequested();
            BinaryPrimitives.WriteUInt32LittleEndian(identity.AsSpan(16), ~smallHash.Value ^ unchecked((uint)size));
            return new(name, size, Convert.ToHexStringLower(identity), Convert.ToBase64String(identity), sampled);

            async Task Sample(long position, int length)
            {
                input.Position = position;
                await input.ReadExactlyAsync(buffer.AsMemory(0, length), token);
                smallHash.Append(buffer.AsSpan(0, length));
                sampled += length;
            }
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    internal static bool CanIncludeBoundarySample(long size)
    {
        long position = size - 2L * SampleBytes;
        return position >= FirstMiddleSample && System.Numerics.BitOperations.IsPow2(position);
    }
}
