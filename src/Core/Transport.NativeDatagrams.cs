using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MultiTunnelDL.Core;

internal sealed partial class Transport
{
    internal static bool NativeDatagramsAllowed(Profile profile)
    {
        if (profile.Type != ChainProfileType) return NativeUdpOutbound(profile);
        try
        {
            // A packet-based hop needs UDP from the preceding hop. A TCP-based UDP relay can reintroduce it.
            bool udp = true;
            foreach (var stage in ReadChain(profile))
                udp = NativeUdpOutbound(stage) && (udp || !NativeUdpNeedsDatagramUnderlay(stage));
            return udp;
        }
        catch (Exception error) when (error is FormatException or JsonException) { return false; }
    }

    private static bool NativeUdpNeedsDatagramUnderlay(Profile profile)
    {
        if (profile.Type != "sing-box/shadowsocks") return NeedsUdpUnderlay(profile);
        var setting = JsonNode.Parse(profile.Data)?["udp_over_tcp"];
        return setting is JsonObject obj ? obj["enabled"]?.ToString() != "true" :
            setting?.ToString() != "true";
    }

    private static bool NativeUdpOutbound(Profile profile)
    {
        if (profile.Type is "sing-box/wireguard" or "sing-box/openvpn-client") return true;
        if (profile.Type is not ("sing-box/vless" or "sing-box/vmess" or "sing-box/shadowsocks" or "sing-box/trojan" or
            "sing-box/hysteria" or "sing-box/hysteria2" or "sing-box/tuic" or "sing-box/anytls")) return false;
        try
        {
            var outbound = JsonNode.Parse(profile.Data)?.AsObject();
            return outbound is not null && outbound["network"]?.ToString() != "tcp";
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException) { return false; }
    }

    private static byte[] EncodeSocksAddress(string host)
    {
        if (IPAddress.TryParse(host.Trim('[', ']'), out var ip))
        {
            if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
            var bytes = ip.GetAddressBytes();
            return [(bytes.Length == 4 ? (byte)1 : (byte)4), .. bytes];
        }
        var name = Encoding.ASCII.GetBytes(new IdnMapping().GetAscii(host));
        if (name.Length is 0 or > 255) throw new IOException(I18n.Diagnostic("Invalid proxy hostname.", "5377cc79d519"));
        return [3, (byte)name.Length, .. name];
    }

    private async Task<IProxyDatagrams> OpenNativeDatagramStream(string host, int port, CancellationToken token)
    {
        if (proxy is null || proxyIp is null || !IPAddress.IsLoopback(proxyIp) || credential is null ||
            port is < 1 or > 65535 || Engine.IsOnion(host))
            throw new IOException(I18n.Diagnostic("No authenticated local UDP tunnel for this target.", "df45e06aadf2"));
        var address = EncodeSocksAddress(host);
        var stream = await Dial(proxyIp, proxy.Port, token);
        try
        {
            // sing-box turns the authenticated local TCP stream into connected UDP through the selected outbound.
            await SocksPeer(stream, "sp.v2.udp-over-tcp.arpa", 0, token);
            byte[] request = [1, .. address, (byte)(port >> 8), (byte)port];
            await stream.WriteAsync(request, token);
            return new NativeTrackerDatagrams(stream);
        }
        catch { await stream.DisposeAsync(); throw; }
    }

    private sealed class NativeTrackerDatagrams(Stream stream) : IProxyDatagrams
    {
        public async Task<byte[]> Exchange(byte[] packet, uint? transaction, CancellationToken token)
        {
            await SendPacket(packet, token);
            while (true)
            {
                var reply = await ReceivePacket(token);
                if (transaction is null || reply.Length >= 8 && BinaryPrimitives.ReadUInt32BigEndian(reply.AsSpan(4)) == transaction)
                    return reply;
            }
        }

        public async Task SendPacket(byte[] packet, CancellationToken token)
        {
            if (packet.Length is < 1 or > 4096) throw new IOException(I18n.Diagnostic("Invalid UDP packet size.", "c115154e4f0e"));
            var header = new byte[2];
            BinaryPrimitives.WriteUInt16BigEndian(header, (ushort)packet.Length);
            await stream.WriteAsync(header, token);
            await stream.WriteAsync(packet, token);
        }

        public async Task<byte[]> ReceivePacket(CancellationToken token)
        {
            var header = new byte[2];
            await stream.ReadExactlyAsync(header, token);
            int size = BinaryPrimitives.ReadUInt16BigEndian(header);
            if (size is < 1 or > 4096) throw new IOException(I18n.Diagnostic("The tunnel provided an invalid UDP packet size.", "5e9875929653"));
            var reply = new byte[size];
            await stream.ReadExactlyAsync(reply, token);
            return reply;
        }

        public void Dispose() => stream.Dispose();
    }
}
