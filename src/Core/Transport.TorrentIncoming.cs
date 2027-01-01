using System.Buffers.Binary;
using System.Net;

namespace MultiTunnelDL.Core;

internal sealed partial class Transport
{
    internal bool SupportsManagedPeerBind => LauncherTransportAvailable && windowsVpn is null && !tor &&
        proxy?.Scheme == "socks5" && proxyIp is not null && IPAddress.IsLoopback(proxyIp);

    internal sealed record TorrentBinding(Stream Stream, IPEndPoint PublicEndPoint) : IAsyncDisposable
    {
        public async Task<Stream> Accept(CancellationToken token)
        {
            _ = await AcceptPeer(token);
            return Stream;
        }

        public async Task<IPEndPoint> AcceptPeer(CancellationToken token) =>
            await ReadSocksBinding(Stream, token) ?? throw new IOException(I18n.Diagnostic("The SOCKS5 redirect does not report a peer.", "e55ea4025c10"));

        public ValueTask DisposeAsync() => Stream.DisposeAsync();
    }

    internal async Task<TorrentBinding?> BindTorrentPeer(IPAddress expectedExit, CancellationToken token)
    {
        if (tor || proxy?.Scheme != "socks5" || proxyIp is null) return null;
        var stream = relay is null ? await Dial(proxyIp, proxy.Port, token)
            : await relay.OpenPeer(new IPEndPoint(proxyIp, proxy.Port), token);
        try
        {
            await AuthenticateSocks(stream, new byte[4], credential, token);
            byte[] command = [5, 2, 0, .. EncodeSocksAddress(expectedExit.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork
                ? "0.0.0.0" : "::"), 0, 0];
            await stream.WriteAsync(command, token);
            var endpoint = await ReadSocksBinding(stream, token, allowUnsupported: true);
            if (endpoint is null)
            {
                await stream.DisposeAsync();
                return null;
            }
            if (!endpoint.Address.Equals(expectedExit) || !Engine.IsPublicTrackerAddress(endpoint.Address))
                throw new IOException(I18n.Diagnostic("The SOCKS5 forwarding does not confirm a port on the tested VPN output IP.", "5af9dcfa2682"));
            return new(stream, endpoint);
        }
        catch { await stream.DisposeAsync(); throw; }
    }

    private static async Task<IPEndPoint?> ReadSocksBinding(Stream stream, CancellationToken token, bool allowUnsupported = false)
    {
        var header = new byte[4];
        await stream.ReadExactlyAsync(header, token);
        if (header[0] != 5 || header[2] != 0)
            throw new IOException(I18n.Diagnostic("The SOCKS5 service has sent an invalid BIND response.", "13ecc8a1ba12"));
        if (allowUnsupported && header[1] == 7) return null;
        if (header[1] != 0)
            throw new IOException($"{I18n.Diagnostic("The SOCKS5 service has refused the incoming forwarding (status)", "d9ca01ef249f")} {header[1]}).");
        int addressSize = header[3] switch { 1 => 4, 4 => 16, _ => throw new IOException(I18n.Diagnostic("The forwarding does not report an IP address.", "4393e9a5ee05")) };
        var endpoint = new byte[addressSize + 2];
        await stream.ReadExactlyAsync(endpoint, token);
        var address = new IPAddress(endpoint.AsSpan(0, addressSize));
        int port = BinaryPrimitives.ReadUInt16BigEndian(endpoint.AsSpan(addressSize));
        if (port == 0) throw new IOException(I18n.Diagnostic("The forwarding does not report a reachable port.", "ac90c929cde1"));
        return new(address, port);
    }
}
