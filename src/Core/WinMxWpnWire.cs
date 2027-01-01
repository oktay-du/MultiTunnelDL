using System.Buffers.Binary;

namespace MultiTunnelDL.Core;

internal sealed class WinMxWpnWire(Stream stream, WinMxWpnCipher outgoing, WinMxWpnCipher incoming)
{
    private const int HeaderBytes = 4;
    private readonly byte[] header = new byte[HeaderBytes];

    internal async Task Write(ushort type, byte[] body, CancellationToken token)
    {
        byte[] frame = new byte[HeaderBytes + body.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(frame, type);
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(2), checked((ushort)body.Length));
        body.CopyTo(frame, HeaderBytes);
        outgoing.Encode(frame);
        await stream.WriteAsync(frame, token);
    }

    internal async Task<(ushort Type, byte[] Body)> Read(CancellationToken token)
    {
        await stream.ReadExactlyAsync(header, token);
        incoming.Decode(header);
        ushort type = BinaryPrimitives.ReadUInt16LittleEndian(header);
        int length = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(2));
        if (length > 16384) throw new InvalidDataException(I18n.Diagnostic("The WPN data packet exceeds the size limit.", "7d37bafb0468"));
        var body = new byte[length];
        await stream.ReadExactlyAsync(body, token);
        incoming.Decode(body);
        return (type, body);
    }
}
