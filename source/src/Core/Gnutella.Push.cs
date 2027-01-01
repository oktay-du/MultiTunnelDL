using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

internal static partial class Gnutella
{
    internal const string CallbackHost = "gnutella-callback.invalid";
    private const byte Push = 0x40;
    private const uint FirewallToFirewallIndex = 0x7ffffffd;
    private const int MaxPushProxies = 4;
    internal sealed record GivReply(uint Index, string? LegacyName);

    internal static bool ValidPushId(string value) =>
        value.Length == 32 && value.All(Uri.IsHexDigit) && value.Any(character => character != '0');

    private static ReadOnlySpan<byte> QueryHitGgep(ReadOnlySpan<byte> descriptor)
    {
        const int ggepFlag = 0x20;
        if (descriptor.Length < 7 || descriptor[4] < 2 || descriptor[4] > descriptor.Length - 5 ||
            (descriptor[5] & descriptor[6] & ggepFlag) == 0) return [];
        var extensions = descriptor[(5 + descriptor[4])..];
        if (descriptor[4] >= 4)
        {
            int xmlLength = BinaryPrimitives.ReadUInt16LittleEndian(descriptor[7..]);
            if (xmlLength > extensions.Length) return [];
            if (xmlLength > 1 || xmlLength == 1 && extensions[^1] == 0)
                extensions = extensions[..^xmlLength];
        }
        int magic = extensions.IndexOf((byte)0xc3);
        return magic is < 0 or > 8 ? [] : extensions[magic..];
    }

    private static IPEndPoint[] ReadPushProxies(ReadOnlySpan<byte> descriptor)
    {
        var ggep = QueryHitGgep(descriptor);
        if (ggep.IsEmpty) return [];
        var block = ggep[1..];
        int offset = 0;
        HashSet<IPEndPoint> proxies = [];
        for (int entry = 0; entry < 32 && offset < block.Length; entry++)
        {
            if (!ReadGgepEntry(block, ref offset, out byte header, out var id, out var wire)) return [];
            if (id.SequenceEqual("PUSH"u8))
            {
                var data = DecodeExtension(wire, header);
                if (data.Length % 6 != 0) return [];
                for (int position = 0; position < data.Length && proxies.Count < MaxPushProxies; position += 6)
                {
                    var address = new IPAddress(data.AsSpan(position, 4));
                    int port = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(position + 4, 2));
                    if (PublicPeer(address, port)) proxies.Add(new(address, port));
                }
            }
            if ((header & 0x80) != 0) return [.. proxies];
        }
        return [];
    }

    internal static byte[] PushFrame(string clientId, uint index, IPEndPoint callback, byte[] messageId)
    {
        if (!ValidPushId(clientId) || !PublicPeer(callback.Address, callback.Port) || messageId.Length != 16 ||
            index == FirewallToFirewallIndex)
            throw new FormatException(I18n.Diagnostic("Gnutella Push requires a client ID and a public IPv4 back connection.", "c18067a3ffd4"));
        var payload = new byte[26];
        Convert.FromHexString(clientId).CopyTo(payload, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(16), index);
        callback.Address.GetAddressBytes().CopyTo(payload, 20);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(24), (ushort)callback.Port);
        return Frame(messageId, Push, 5, payload);
    }

    internal static Task SendPush(Stream stream, string clientId, uint index, IPEndPoint callback, CancellationToken token) =>
        stream.WriteAsync(PushFrame(clientId, index, callback, RandomNumberGenerator.GetBytes(16)), token).AsTask();

    internal static HttpRequestMessage PushProxyRequest(IPEndPoint proxy, string clientId, IPEndPoint callback,
        bool legacy = false, uint index = 0)
    {
        if (!ValidPushId(clientId) || !PublicPeer(proxy.Address, proxy.Port) || !PublicPeer(callback.Address, callback.Port) ||
            index == FirewallToFirewallIndex)
            throw new FormatException(I18n.Diagnostic("The Gnutella Push Proxy requires public IPv4 endpoints and a client ID.", "3a245f49b402"));
        string resource = legacy ? "/gnet/push-proxy?guid=" + clientId :
            "/gnutella/push-proxy?ServerId=" + ToBase32(Convert.FromHexString(clientId));
        if (legacy && index != 0) resource += "&file=" + index.ToString(CultureInfo.InvariantCulture);
        var request = new HttpRequestMessage(legacy ? HttpMethod.Get : HttpMethod.Head, $"http://{proxy}{resource}");
        request.Options.Set(Transport.NoRedirect, true);
        request.Headers.Add("X-Node", callback.ToString());
        request.Headers.CacheControl = new() { NoCache = true };
        request.Headers.ConnectionClose = true;
        return request;
    }

    internal static bool ProxyAccepted(HttpStatusCode status) =>
        status is HttpStatusCode.OK or HttpStatusCode.Accepted or HttpStatusCode.NonAuthoritativeInformation;

    internal static async Task<GivReply?> ReadGiv(Stream stream, string clientId, uint index, CancellationToken token)
    {
        var buffer = new byte[2048];
        for (int length = 0; length < buffer.Length; length++)
        {
            await stream.ReadExactlyAsync(buffer.AsMemory(length, 1), token);
            if (buffer[length] != '\n') continue;
            int end = length > 0 && buffer[length - 1] == '\r' ? length - 1 : length;
            var reply = ParseGiv(Encoding.UTF8.GetString(buffer, 0, end), clientId, index);
            if (reply is null) return null;
            await stream.ReadExactlyAsync(buffer.AsMemory(0, 1), token);
            if (buffer[0] == '\n') return reply;
            if (buffer[0] != '\r') return null;
            await stream.ReadExactlyAsync(buffer.AsMemory(0, 1), token);
            return buffer[0] == '\n' ? reply : null;
        }
        return null;
    }

    private static GivReply? ParseGiv(string line, string clientId, uint index)
    {
        int colon = line.IndexOf(':');
        int slash = line.IndexOf('/');
        if (!line.StartsWith("GIV ", StringComparison.Ordinal) || colon <= 4 || slash != colon + 33 ||
            line.Length <= slash + 1 || line.Any(char.IsControl) ||
            !uint.TryParse(line.AsSpan(4, colon - 4), NumberStyles.None, CultureInfo.InvariantCulture, out uint actualIndex) ||
            actualIndex != index && actualIndex != 0 ||
            !line.AsSpan(colon + 1, 32).Equals(clientId, StringComparison.OrdinalIgnoreCase)) return null;
        var name = Uri.UnescapeDataString(line[(slash + 1)..]);
        // Some newer senders use a literal "/file" and expect an /N2R request.
        return new(actualIndex, actualIndex != 0 && name != "file" && ValidName(name) ? name : null);
    }
}
