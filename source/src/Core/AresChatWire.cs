using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

// Classic Ares room framing and public chat are documented in the 1.9.8 client sources.
internal sealed class AresChatWire(AresWire wire) : ILegacyRoomChannel
{
    private const byte Login = 2, LoginAccepted = 3, Redirect = 6, PublicMessage = 10, Emote = 11;
    private const byte UserJoined = 20, UserLeft = 22, UserList = 30, Topic = 31, InitialTopic = 32, Notice = 44;

    internal static async Task<AresChatWire> Connect(Stream stream, string nickname, CancellationToken token)
    {
        var wire = new AresWire(stream, 4096);
        await wire.Write(Login, LoginBytes(nickname), token);
        var (type, _) = await wire.Read(token);
        if (type == Redirect) throw new IOException(I18n.Diagnostic("The Ares chat server reports another room endpoint.", "8304d6b1e21a"));
        if (type != LoginAccepted) throw new IOException(I18n.Diagnostic("The Ares chat server did not confirm room entry.", "fa1a609984e9"));
        return new(wire);
    }

    internal static byte[] LoginBytes(string nickname) =>
        [
            .. RandomNumberGenerator.GetBytes(16),
            .. new byte[15], // Zero shares, port, associated supernode and speed.
            .. Encoding.UTF8.GetBytes(nickname), 0,
            .. "MultiTunnelDL\0"u8,
            .. new byte[12] // Zero local addresses, browse capabilities and queue counts.
        ];

    internal static byte[] MessageBody(string message)
    {
        message = message.Trim();
        if (message.Length == 0 || message[0] is '/' or '!' or '>' || message.Any(char.IsControl) ||
            Encoding.UTF8.GetByteCount(message) > 200)
            throw new FormatException(I18n.Diagnostic("Enter a public Ares chat message with up to 200 UTF-8 bytes.", "c58bb3ec8905"));
        return Encoding.UTF8.GetBytes(message);
    }

    public async Task<LegacyRoomFrame?> Read(CancellationToken token)
    {
        var (type, body) = await wire.Read(token);
        return Interpret(type, body);
    }

    public Task Send(byte[] message, CancellationToken token) => wire.Write(PublicMessage, message, token);

    internal static LegacyRoomFrame? Interpret(byte type, ReadOnlySpan<byte> body)
    {
        try
        {
            switch (type)
            {
                case UserJoined or UserList when body.Length >= 20:
                    body = body[19..];
                    return AresLink.TakeText(ref body, 80) is { Length: > 0 } name ? new("participant", name) : null;
                case UserLeft:
                    return AresLink.TakeText(ref body, 80) is { Length: > 0 } left ? new("leave", left) : null;
                case PublicMessage or Emote:
                    string sender = AresLink.TakeText(ref body, 80);
                    string text = DisplayText(body);
                    return sender.Length > 0 && text.Length > 0
                        ? new(type == Emote ? "action" : "message", sender, text) : null;
                case Topic or InitialTopic or Notice:
                    return new(type == Notice ? "notice" : "topic", Text: DisplayText(body));
                default:
                    return null;
            }
        }
        catch (FormatException) { return null; }
    }

    private static string DisplayText(ReadOnlySpan<byte> body) =>
        new([.. Encoding.UTF8.GetString(body).Where(c => !char.IsControl(c) || c is '\r' or '\n' or '\t')]);
}
