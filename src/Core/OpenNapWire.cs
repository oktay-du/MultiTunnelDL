using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace MultiTunnelDL.Core;

internal static class OpenNapWire
{
    internal sealed record Frame(ushort Code, string Body);
    private static readonly Regex fields = new("\"([^\"\\r\\n]*)\"|([^\\s\"]+)", RegexOptions.NonBacktracking);

    internal static async Task<Frame> Read(Stream stream, CancellationToken token)
    {
        byte[] header = new byte[4];
        await stream.ReadExactlyAsync(header, token);
        int length = BinaryPrimitives.ReadUInt16LittleEndian(header);
        if (length > 4096) throw new InvalidDataException(I18n.Diagnostic("OpenNap message is too big.", "0d4c7646ae4f"));
        byte[] body = new byte[length];
        await stream.ReadExactlyAsync(body, token);
        return new(BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(2)), Encoding.Latin1.GetString(body));
    }

    internal static ValueTask Write(Stream stream, ushort code, string body, CancellationToken token)
    {
        int length = Encoding.Latin1.GetByteCount(body);
        if (length > 4096) throw new InvalidDataException(I18n.Diagnostic("OpenNap message is too big.", "0d4c7646ae4f"));
        byte[] packet = new byte[length + 4];
        BinaryPrimitives.WriteUInt16LittleEndian(packet, (ushort)length);
        BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(2), code);
        Encoding.Latin1.GetBytes(body, packet.AsSpan(4));
        return stream.WriteAsync(packet, token);
    }

    internal static string[] Fields(string body) => fields.Matches(body)
        .Select(match => match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value).ToArray();

    internal static string Quote(string value) => "\"" + value + "\"";

    internal static bool Atom(string text) => text.Length is > 0 and <= 64 &&
        text.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '#' or '.' or '@' or '!');

    internal static bool Name(string text) => text.Length is > 0 and <= 300 &&
        text.All(c => c is >= ' ' and <= 'ÿ' && c != '"' && !char.IsControl(c));

    internal static bool Hash(string text) => text.Length is > 0 and <= 64 &&
        text.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    internal static uint Address(IPAddress address) => BinaryPrimitives.ReadUInt32LittleEndian(address.GetAddressBytes());

    internal static IPAddress Address(uint address)
    {
        byte[] bytes = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, address);
        return new(bytes);
    }

    internal static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);

    internal static int MediaValue(string[] fields, int index) =>
        fields.Length > index && int.TryParse(fields[index], NumberStyles.None, CultureInfo.InvariantCulture, out int value) ? value : 0;
}
