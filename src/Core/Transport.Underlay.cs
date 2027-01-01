using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace MultiTunnelDL.Core;

internal sealed partial class Transport
{
    private sealed record JuicityDatagramRoute(string Executable, string Server, string ServerName,
        string Uuid, string Password, string? Pin);

    private JuicityDatagramRoute? juicityDatagramRoute;
    private bool nativeDatagramStream;
    private bool localSocksDatagrams;
    public bool SupportsTrackerUdp => direct || juicityDatagramRoute is not null || nativeDatagramStream || localSocksDatagrams;
    internal bool SupportsProtectedPeerUdp => windowsVpn is not null || juicityDatagramRoute is not null ||
        nativeDatagramStream || localSocksDatagrams;

    internal static bool ProfileSupportsTrackerUdp(Profile profile) =>
        (JuicityUnderlayRequested(profile) && File.Exists(JuicityUnderlayPath)) || NativeDatagramsAllowed(profile) ||
        UpstreamSocksDatagrams(profile);

    internal static string JuicityUnderlayPath => Path.Combine(AppContext.BaseDirectory, "Protocols", "juicity-underlay.exe");

    internal static bool JuicityUnderlayRequested(Profile profile) =>
        profile.Type == "upstream/juicity" && (profile.JuicityUnderlayOverride ??
            System.Text.Json.Nodes.JsonNode.Parse(profile.Data)?["underlay"]?.GetValue<bool>() ?? true);

    internal async Task<ITrackerDatagrams> OpenTrackerDatagrams(string host, int port, CancellationToken token)
    {
        Engine.CheckFilteredDomain(host);
        if (Engine.IsI2p(host)) throw new IOException(I18n.Diagnostic("I2P trackers require an I2P BitTorrent client.", "7e210a50ebe2"));
        if (nativeDatagramStream) return await OpenNativeDatagramStream(host, port, token);
        if (localSocksDatagrams) return await OpenSocksDatagrams(host, port, token);
        if (!direct) return await OpenDatagrams(host, port, token);
        if (Engine.IsOnion(host)) throw new IOException(I18n.Diagnostic("Onion addresses need Tor.", "911278b64140"));
        OfflineTestGuard.RequireLive();
        var addresses = windowsVpn is null ? await Dns.GetHostAddressesAsync(host.Trim('[', ']'), token) :
            await windowsVpn.Resolve(host, token, useSelectedAdapterDns: true);
        var address = addresses.FirstOrDefault(ip => ip.AddressFamily == AddressFamily.InterNetwork) ?? addresses.FirstOrDefault()
            ?? throw new SocketException((int)SocketError.HostNotFound);
        OfflineTestGuard.RequireLive();
        var socket = new Socket(address.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            windowsVpn?.Bind(socket, address);
            await socket.ConnectAsync(new IPEndPoint(address, port), token);
            return new DirectTrackerDatagrams(socket);
        }
        catch { socket.Dispose(); throw; }
    }

    internal async Task<IProxyDatagrams> OpenAppDatagrams(string host, int port, CancellationToken token)
    {
        if (Engine.IsI2p(host)) throw new IOException(I18n.Diagnostic("I2P addresses are limited to the local I2P HTTP proxy.", "a2cc53ec968d"));
        if (nativeDatagramStream) return await OpenNativeDatagramStream(host, port, token);
        if (localSocksDatagrams) return await OpenSocksDatagrams(host, port, token);
        return await OpenDatagrams(host, port, token, streaming: true);
    }

    internal async Task<IProxyDatagrams> OpenProtectedPeerDatagrams(IPEndPoint peer, CancellationToken token)
    {
        if (!SupportsProtectedPeerUdp || !Engine.IsPublicTrackerAddress(peer.Address) || peer.Port == 0)
            throw new IOException(I18n.Diagnostic("The connection requires a protected UDP output and a public peer.", "17d99f498bd6"));
        string host = peer.Address.ToString();
        Engine.CheckFilteredDomain(host);
        if (windowsVpn is not null)
            return (IProxyDatagrams)await OpenTrackerDatagrams(host, peer.Port, token);
        return await OpenAppDatagrams(host, peer.Port, token);
    }

    public async Task<TrackerDatagrams> OpenDatagrams(string host, int port, CancellationToken token, bool streaming = false)
    {
        var route = juicityDatagramRoute ?? throw new IOException(I18n.Diagnostic("No protected UDP route is active for this destination.", "0631ade696b6"));
        var info = new ProcessStartInfo(route.Executable)
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            UseShellExecute = false, CreateNoWindow = true
        };
        var process = ManagedHelperProcess.Start(info, "Juicity-Underlay could not be started.");
        try
        {
            process.ErrorDataReceived += (_, _) => { };
            process.BeginErrorReadLine();
            var session = new TrackerDatagrams(process);
            await session.Send(new
            {
                route.Server, route.ServerName, route.Uuid, route.Password, route.Pin,
                destination = Profiles.HostPort(host, port), streaming
            }, token);
            if (!(await session.Receive(token)).Ready)
                throw new IOException(I18n.Diagnostic("Juicity-Underlay could not open the UDP session.", "ab8ef1eaaed6"));
            return session;
        }
        catch
        {
            Stop(process);
            throw;
        }
    }

    internal interface ITrackerDatagrams : IDisposable
    {
        Task<byte[]> Exchange(byte[] packet, uint? transaction, CancellationToken token);
    }

    internal interface IProxyDatagrams : ITrackerDatagrams
    {
        Task SendPacket(byte[] packet, CancellationToken token);
        Task<byte[]> ReceivePacket(CancellationToken token);
    }

    private sealed class DirectTrackerDatagrams(Socket socket) : IProxyDatagrams
    {
        public async Task<byte[]> Exchange(byte[] packet, uint? transaction, CancellationToken token)
        {
            await SendPacket(packet, token);
            while (true)
            {
                var buffer = await ReceivePacket(token);
                if (transaction is null || buffer.Length >= 8 &&
                    System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(buffer.AsSpan(4, 4)) == transaction)
                    return buffer;
            }
        }

        public async Task SendPacket(byte[] packet, CancellationToken token) => await socket.SendAsync(packet, SocketFlags.None, token);

        public async Task<byte[]> ReceivePacket(CancellationToken token)
        {
            var buffer = new byte[4096];
            int length = await socket.ReceiveAsync(buffer, SocketFlags.None, token);
            return buffer[..length];
        }

        public void Dispose() => socket.Dispose();
    }

    internal sealed class TrackerDatagrams(Process process) : IProxyDatagrams
    {
        private int disposed;
        internal sealed record Reply(bool Ready, byte[]? Packet, string? Error);

        internal async Task Send(object packet, CancellationToken token)
        {
            await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(packet, Storage.Json).AsMemory(), token);
            await process.StandardInput.FlushAsync(token);
        }

        internal async Task<Reply> Receive(CancellationToken token)
        {
            var line = await process.StandardOutput.ReadLineAsync(token);
            if (line is null || line.Length > 4096)
                throw new IOException(I18n.Diagnostic("The Juicity UDP session was terminated.", "7dc41bc7f27a"));
            try
            {
                var reply = JsonSerializer.Deserialize<Reply>(line, Storage.Json);
                if (reply is not null && reply.Error is null) return reply;
            }
            catch (JsonException) { }
            throw new IOException(I18n.Diagnostic("Juicity-Underlay did not provide a valid UDP response.", "9dfd17d27269"));
        }

        public async Task<byte[]> Exchange(byte[] packet, uint? transaction, CancellationToken token)
        {
            await Send(new { packet, transaction }, token);
            return (await Receive(token)).Packet ?? throw new IOException(I18n.Diagnostic("Juicity-Underlay did not deliver a UDP package.", "9bd668ee5375"));
        }

        public Task SendPacket(byte[] packet, CancellationToken token) => Send(new { packet }, token);

        public async Task<byte[]> ReceivePacket(CancellationToken token) =>
            (await Receive(token)).Packet ?? throw new IOException(I18n.Diagnostic("Juicity-Underlay did not deliver a UDP package.", "9bd668ee5375"));

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            Stop(process);
        }
    }
}
