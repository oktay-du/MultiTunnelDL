using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Text;

namespace MultiTunnelDL.Core;

internal sealed record LegacyRoomFrame(string Kind, string Name = "", string Text = "");

internal interface ILegacyRoomChannel
{
    Task<LegacyRoomFrame?> Read(CancellationToken token);
    Task Send(byte[] message, CancellationToken token);
}

// WPN chat frames verified against the WPN plugin for Gaim and the WinPy key derivation.
internal sealed class WinMxChatWire(WinMxWpnWire wire) : ILegacyRoomChannel
{
    private const ushort Identify = 0x13ed, Join = 0x0064, Accepted = 0x0066, ServerCapabilities = 0x0068;
    private const ushort SendText = 0x00c8;

    internal static IPEndPoint RoomEndpoint(string room)
    {
        int suffix = room.Length - 13;
        if (room.Length > 180 || suffix < 1 || room[suffix] != '_' ||
            room.Any(c => char.IsControl(c) || c > byte.MaxValue) ||
            !uint.TryParse(room.AsSpan(suffix + 1, 8), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint ip) ||
            !ushort.TryParse(room.AsSpan(suffix + 9, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ushort port))
            throw new FormatException(I18n.Diagnostic("Select a full WPN channel name with address identifier.", "0a5268c12897"));
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, ip);
        var address = new IPAddress(bytes);
        if (!Gnutella.PublicPeer(address, port))
            throw new FormatException(I18n.Diagnostic("The WPN channel requires a public IPv4 address and a TCP port.", "38a46347d3f1"));
        return new(address, port);
    }

    internal static async Task<WinMxChatWire> Connect(Stream stream, string room, string nickname, CancellationToken token)
    {
        var greeting = new byte[1];
        await stream.ReadExactlyAsync(greeting, token);
        if (greeting[0] != 0x31) throw new InvalidDataException(I18n.Diagnostic("The server did not send a WPN chat greeting.", "3d21b5135c09"));
        await stream.WriteAsync(WinMxWpnCipher.KeyBlock(0x57), token);
        var key = new byte[16];
        await stream.ReadExactlyAsync(key, token);
        if (!WinMxWpnCipher.ReadChatServerKeys(key, out uint send, out uint receive))
            throw new InvalidDataException(I18n.Diagnostic("The WPN chat server sent an invalid key block.", "787093d1ae19"));
        var wire = new WinMxWpnWire(stream, new(send), new(receive));
        await wire.Write(Identify, [0x31], token);
        await wire.Write(Join, JoinBody(room, nickname), token);
        for (int count = 0; count < 8; count++)
        {
            var (type, body) = await wire.Read(token);
            if (type == Accepted && body.Length == 1) return new(wire);
            if (type != ServerCapabilities) break;
        }
        throw new IOException(I18n.Diagnostic("The WPN chat server did not confirm room entry.", "2332b16de78b"));
    }

    internal static byte[] JoinBody(string room, string nickname) =>
        [
            .. Encoding.Latin1.GetBytes(room), 0,
            0, 0, // Connection class unspecified.
            255, 255, 255, 255, 255, 255, // No primary endpoint is advertised.
            0, 0, 0, 0, // This session offers no shared files.
            .. Encoding.ASCII.GetBytes(nickname), 0
        ];

    public async Task<LegacyRoomFrame?> Read(CancellationToken token)
    {
        var (type, body) = await wire.Read(token);
        return Interpret(type, body);
    }

    public Task Send(byte[] message, CancellationToken token) => wire.Write(SendText, message, token);

    internal static byte[] MessageBody(string message)
    {
        message = message.Trim();
        if (message.Length is < 1 or > 512 || message[0] == '/' ||
            message.Any(c => char.IsControl(c) || c > byte.MaxValue))
            throw new FormatException(I18n.Diagnostic("Enter a normal chat message with up to 512 Latin-1 characters.", "0b78ed0f2655"));
        return [.. Encoding.Latin1.GetBytes(message), 0];
    }

    internal static LegacyRoomFrame? Interpret(ushort type, ReadOnlySpan<byte> body)
    {
        switch (type)
        {
            case 0x006e or 0x006f or 0x0071 or 0x0072 or 0x0075:
                return TakeText(ref body, 80) is { Length: > 0 } arrived && body.Length >= 12 ? new("participant", arrived) : null;
            case 0x0070 or 0x0074:
                string? old = TakeText(ref body, 80);
                if (old is not { Length: > 0 } || body.Length < 7) return null;
                body = body[6..];
                return TakeText(ref body, 80) is { Length: > 0 } alias ? new("rename", old, alias) : null;
            case 0x0073:
                return TakeText(ref body, 80) is { Length: > 0 } left && body.Length >= 6 ? new("leave", left) : null;
            case 0x00c9 or 0x00cb:
                string? sender = TakeText(ref body, 80);
                string? message = TakeText(ref body, 2048, multiline: true);
                return sender is { Length: > 0 } && message is { Length: > 0 }
                    ? new(type == 0x00cb ? "action" : "message", sender, message) : null;
            case 0x012c or 0x0078 or 0x00d2 or 0x00d3:
                if (TakeText(ref body, 2048, multiline: true) is not string text) return null;
                return new(type == 0x012c ? "topic" : "notice", Text: text);
            default:
                return null;
        }
    }

    private static string? TakeText(ref ReadOnlySpan<byte> bytes, int limit, bool multiline = false)
    {
        int end = bytes.IndexOf((byte)0);
        if (end < 0 || end > limit) return null;
        string value = Encoding.Latin1.GetString(bytes[..end]);
        bytes = bytes[(end + 1)..];
        if (!multiline) return value.Any(char.IsControl) ? null : value;
        return new string([.. value.Where(c => !char.IsControl(c) || c is '\r' or '\n' or '\t')]);
    }
}
