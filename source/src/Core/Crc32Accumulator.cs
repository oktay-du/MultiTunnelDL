namespace MultiTunnelDL.Core;

internal sealed class Crc32Accumulator
{
    private const uint Polynomial = 0xEDB88320;
    private static readonly uint[] Table = Enumerable.Range(0, 256).Select(index =>
    {
        uint remainder = (uint)index;
        for (int bit = 0; bit < 8; bit++)
            remainder = (remainder >> 1) ^ ((remainder & 1) == 0 ? 0 : Polynomial);
        return remainder;
    }).ToArray();
    private uint state = uint.MaxValue;

    public uint Value => ~state;

    public void Append(ReadOnlySpan<byte> bytes)
    {
        foreach (byte value in bytes) state = (state >> 8) ^ Table[(state ^ value) & 255];
    }
}
