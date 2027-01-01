using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

internal sealed partial class AppGateway
{
    private async Task HandleSocks(GatewaySession session, CancellationToken token, CancellationToken sessionToken)
    {
        var local = session.Local;
        var count = new byte[1];
        await local.ReadExactlyAsync(count, token);
        var methods = new byte[count[0]];
        await local.ReadExactlyAsync(methods, token);
        byte method = socksCredential is null ? (byte)0 : (byte)2;
        bool allowed = methods.Contains(method);
        await local.WriteAsync(new byte[] { 5, allowed ? method : (byte)255 }, token);
        if (!allowed) return;
        if (socksCredential is not null && !await AuthenticateSocks(local, socksCredential, token)) return;

        var header = new byte[4];
        await local.ReadExactlyAsync(header, token);
        if (header[0] != 5 || header[2] != 0) return;
        int addressLength = header[3] switch { 1 => 4, 4 => 16, 3 => 0, _ => -1 };
        if (addressLength < 0) { await ReplySocks(local, 8, 0, token); return; }
        if (addressLength == 0)
        {
            await local.ReadExactlyAsync(count, token);
            addressLength = count[0];
        }
        var address = new byte[addressLength + 2];
        await local.ReadExactlyAsync(address, token);
        var host = ReadSocksHost(header[3], address.AsSpan(0, addressLength));
        int port = BinaryPrimitives.ReadUInt16BigEndian(address.AsSpan(addressLength));
        switch (header[1])
        {
            case 1 when host is not null && port > 0:
                Stream upstream;
                token.ThrowIfCancellationRequested();
                try { upstream = await OpenBeforeDeadline(forward(host, port, token), token); }
                catch (Exception error) when (error is IOException or SocketException or HttpRequestException)
                { await ReplySocks(local, 5, 0, token); return; }
                await RelayTcp(session, upstream, sessionToken, () => ReplySocks(local, 0, 0, token).AsTask());
                break;
            case 3 when host is "0.0.0.0" or "127.0.0.1" or "::" or "::1" && udpAvailable():
                OfflineTestGuard.RequireLive();
                using (var relay = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
                using (var pair = CancellationTokenSource.CreateLinkedTokenSource(sessionToken))
                {
                    await ReplySocks(local, 0, ((IPEndPoint)relay.Client.LocalEndPoint!).Port, token);
                    var control = local.ReadAsync(count.AsMemory(), pair.Token).AsTask();
                    var packets = RelaySocksUdp(relay, port, pair.Token);
                    await Task.WhenAny(control, packets);
                    await pair.CancelAsync();
                    await Task.WhenAll(control, packets);
                }
                break;
            default:
                await ReplySocks(local, 7, 0, token);
                break;
        }
    }

    private static async Task<bool> AuthenticateSocks(Stream local, NetworkCredential credential, CancellationToken token)
    {
        var prefix = new byte[2];
        await local.ReadExactlyAsync(prefix, token);
        if (prefix[0] != 1 || prefix[1] == 0) return false;
        var username = new byte[prefix[1]];
        await local.ReadExactlyAsync(username, token);
        await local.ReadExactlyAsync(prefix.AsMemory(0, 1), token);
        if (prefix[0] == 0) return false;
        var password = new byte[prefix[0]];
        await local.ReadExactlyAsync(password, token);
        bool matches = CryptographicOperations.FixedTimeEquals(username, Encoding.ASCII.GetBytes(credential.UserName)) &
            CryptographicOperations.FixedTimeEquals(password, Encoding.ASCII.GetBytes(credential.Password));
        await local.WriteAsync(new byte[] { 1, matches ? (byte)0 : (byte)1 }, token);
        return matches;
    }

    private static ValueTask ReplySocks(Stream stream, byte status, int port, CancellationToken token) =>
        stream.WriteAsync(new byte[] { 5, status, 0, 1, 127, 0, 0, 1, (byte)(port >> 8), (byte)port }, token);

    private sealed record SocksUdpDestination(Transport.IProxyDatagrams Channel, Task Receiver);

    private async Task RelaySocksUdp(UdpClient relay, int clientPort, CancellationToken token)
    {
        Dictionary<(string Host, int Port), SocksUdpDestination> destinations = [];
        try
        {
            while (!token.IsCancellationRequested)
            {
                var packet = await relay.ReceiveAsync(token);
                if (!IPAddress.IsLoopback(packet.RemoteEndPoint.Address) ||
                    (clientPort != 0 && packet.RemoteEndPoint.Port != clientPort) ||
                    !ParseSocksDatagram(packet.Buffer, out var host, out var port, out var offset) || !udpAvailable())
                    continue;
                clientPort = packet.RemoteEndPoint.Port;
                foreach (var expired in destinations.Where(entry => entry.Value.Receiver.IsCompleted).Select(entry => entry.Key).ToArray())
                {
                    await destinations[expired].Receiver;
                    destinations[expired].Channel.Dispose();
                    destinations.Remove(expired);
                }
                if (!destinations.TryGetValue((host, port), out var target))
                {
                    if (destinations.Count >= 8) continue;
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(7));
                    Transport.IProxyDatagrams channel;
                    try { channel = await OpenBeforeDeadline(forwardUdp(host, port, timeout.Token), timeout.Token); }
                    catch (Exception error) when (error is IOException or SocketException or OperationCanceledException or HttpRequestException)
                    { continue; }
                    target = new(channel, ReceiveSocksReplies(relay, packet.RemoteEndPoint, packet.Buffer[..offset], channel, token));
                    destinations.Add((host, port), target);
                }
                try { await target.Channel.SendPacket(packet.Buffer[offset..], token); }
                catch (Exception error) when (error is IOException or ObjectDisposedException or SocketException) { target.Channel.Dispose(); }
            }
        }
        finally
        {
            foreach (var target in destinations.Values) target.Channel.Dispose();
            await Task.WhenAll(destinations.Values.Select(target => target.Receiver));
        }
    }

    private async Task ReceiveSocksReplies(UdpClient relay, IPEndPoint local, byte[] header,
        Transport.IProxyDatagrams channel, CancellationToken token)
    {
        try
        {
            while (true)
            {
                using var idle = CancellationTokenSource.CreateLinkedTokenSource(token);
                idle.CancelAfter(TimeSpan.FromSeconds(60));
                var payload = await channel.ReceivePacket(idle.Token);
                if (!udpAvailable()) return;
                byte[] framed = [.. header, .. payload];
                await relay.SendAsync(framed, local, token);
                Interlocked.Add(ref bytes, payload.Length);
            }
        }
        catch (Exception error) when (error is IOException or SocketException or ObjectDisposedException or OperationCanceledException) { }
        finally { channel.Dispose(); }
    }

    private static bool ParseSocksDatagram(byte[] packet, out string host, out int port, out int offset)
    {
        host = "";
        port = offset = 0;
        if (packet.Length < 7 || packet[0] != 0 || packet[1] != 0 || packet[2] != 0) return false;
        int start = packet[3] == 3 ? 5 : 4;
        int length = packet[3] switch { 1 => 4, 4 => 16, 3 => packet[4], _ => 0 };
        offset = start + length + 2;
        if (length == 0 || offset > packet.Length || packet.Length - offset > 1472 ||
            ReadSocksHost(packet[3], packet.AsSpan(start, length)) is not string target)
            return false;
        host = target;
        port = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(offset - 2));
        return port > 0;
    }

    private static string? ReadSocksHost(byte kind, ReadOnlySpan<byte> value)
    {
        if (kind is 1 or 4) return new IPAddress(value).ToString();
        var name = Encoding.ASCII.GetString(value);
        return Uri.CheckHostName(name) == UriHostNameType.Dns ? name : null;
    }
}
