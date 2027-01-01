using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace MultiTunnelDL.Core;

internal sealed partial class Transport
{
    private Task<IProxyDatagrams> OpenSocksDatagrams(string host, int port, CancellationToken token)
    {
        if (proxy?.Scheme != "socks5" || proxyIp is null || credential is null)
            throw new IOException(I18n.Diagnostic("No authenticated local SOCKS5 UDP adapter.", "35a33a5253b1"));
        return OpenLocalSocksDatagrams(proxyIp, proxy.Port, credential, host, port, token);
    }

    internal static async Task<IProxyDatagrams> OpenLocalSocksDatagrams(IPAddress listener, int listenerPort,
        NetworkCredential auth, string destination, int port, CancellationToken token)
    {
        if (!IPAddress.IsLoopback(listener) || Engine.IsOnion(destination) || port is < 1 or > 65535)
            throw new IOException(I18n.Diagnostic("A local SOCKS5 UDP adapter and a valid target are required.", "bdfdd101b043"));

        var endpoint = EncodeSocksAddress(destination);
        var stream = await Dial(listener, listenerPort, token);
        OfflineTestGuard.RequireLive();
        var socket = new Socket(listener.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            socket.Bind(new IPEndPoint(listener, 0));
            // Some SOCKS cores pass this address to their outbound socket.
            var unspecified = listener.AddressFamily == AddressFamily.InterNetwork ? IPAddress.Any : IPAddress.IPv6Any;
            byte[] request = [5, 3, 0, .. EncodeSocksAddress(unspecified.ToString()), 0, 0];
            var response = new byte[4];
            await AuthenticateSocks(stream, response, auth, token);
            await stream.WriteAsync(request, token);
            await stream.ReadExactlyAsync(response, token);
            if (response[0] != 5 || response[1] != 0 || response[2] != 0)
                throw new IOException(I18n.Diagnostic("The local SOCKS5 adapter has rejected UDP ASSOCIATE.", "afd46eedb1a9"));
            var length = response[3] switch { 1 => 4, 4 => 16, _ => throw new IOException(I18n.Diagnostic("The UDP adapter did not provide a numeric loopback address.", "af0d80838dd8")) };
            var relay = new byte[length + 2];
            await stream.ReadExactlyAsync(relay, token);
            var address = new IPAddress(relay.AsSpan(0, length));
            if (address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any)) address = listener;
            var relayPort = BinaryPrimitives.ReadUInt16BigEndian(relay.AsSpan(length));
            if (!IPAddress.IsLoopback(address) || address.AddressFamily != listener.AddressFamily || relayPort == 0)
                throw new IOException(I18n.Diagnostic("The SOCKS5 adapter did not deliver a local UDP relay.", "fffb4dcaae6e"));
            await socket.ConnectAsync(new IPEndPoint(address, relayPort), token);
            byte[] header = [0, 0, 0, .. endpoint, (byte)(port >> 8), (byte)port];
            return new SocksTrackerDatagrams(socket, stream, header, destination, port);
        }
        catch
        {
            socket.Dispose();
            stream.Dispose();
            throw;
        }
    }

    private sealed class SocksTrackerDatagrams(Socket socket, Stream control, byte[] header, string host, int port) : IProxyDatagrams
    {
        public async Task<byte[]> Exchange(byte[] packet, uint? transaction, CancellationToken token)
        {
            await SendPacket(packet, token);
            while (true)
            {
                var payload = await ReceivePacket(token);
                if (transaction is null || payload.Length >= 8 &&
                    BinaryPrimitives.ReadUInt32BigEndian(payload.AsSpan(4)) == transaction) return payload;
            }
        }

        public async Task SendPacket(byte[] packet, CancellationToken token)
        {
            byte[] framed = [.. header, .. packet];
            await socket.SendAsync(framed, SocketFlags.None, token);
        }

        public async Task<byte[]> ReceivePacket(CancellationToken token)
        {
            var buffer = new byte[4096];
            while (true)
            {
                var count = await socket.ReceiveAsync(buffer, SocketFlags.None, token);
                int start = PayloadOffset(buffer.AsSpan(0, count), host, port);
                if (start < 0) continue;
                return buffer[start..count];
            }
        }

        private static int PayloadOffset(ReadOnlySpan<byte> datagram, string host, int expectedPort)
        {
            if (datagram.Length < 7 || datagram[0] != 0 || datagram[1] != 0 || datagram[2] != 0) return -1;
            var length = datagram[3] switch { 1 => 4, 4 => 16, 3 => datagram[4] + 1, _ => 0 };
            int portOffset = 4 + length;
            if (length == 0 || datagram.Length < portOffset + 2 ||
                BinaryPrimitives.ReadUInt16BigEndian(datagram.Slice(portOffset, 2)) != expectedPort) return -1;
            if (IPAddress.TryParse(host.Trim('[', ']'), out var expected))
            {
                if (datagram[3] == 3 || !new IPAddress(datagram.Slice(4, length)).MapToIPv6().Equals(expected.MapToIPv6())) return -1;
            }
            else if (datagram[3] == 3 && !Encoding.ASCII.GetString(datagram.Slice(5, length - 1)).Equals(host, StringComparison.OrdinalIgnoreCase))
                return -1;
            return portOffset + 2;
        }

        public void Dispose()
        {
            socket.Dispose();
            control.Dispose();
        }
    }
}
