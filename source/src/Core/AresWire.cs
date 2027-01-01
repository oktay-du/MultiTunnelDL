using System.Buffers.Binary;

namespace MultiTunnelDL.Core;

internal sealed class AresWire(Stream stream, int maximumFrame)
{
    private readonly byte[] header = new byte[3];

    internal async Task Write(byte type, byte[] payload, CancellationToken token)
    {
        var frame = new byte[3 + payload.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(frame, checked((ushort)payload.Length));
        frame[2] = type;
        payload.CopyTo(frame, 3);
        await stream.WriteAsync(frame, token);
    }

    internal async Task<(byte Type, byte[] Payload)> Read(CancellationToken token)
    {
        await stream.ReadExactlyAsync(header, token);
        int length = BinaryPrimitives.ReadUInt16LittleEndian(header);
        if (length > maximumFrame) throw new InvalidDataException(I18n.Diagnostic("The Ares data packet exceeds the size limit.", "549e5cd2e882"));
        var payload = new byte[length];
        await stream.ReadExactlyAsync(payload, token);
        return (header[2], payload);
    }
}
