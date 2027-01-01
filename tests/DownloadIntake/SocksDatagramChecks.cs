using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using MultiTunnelDL.Core;

internal static class SocksDatagramChecks
{
    private const uint Transaction = 0xdeadbeef;
    private static readonly NetworkCredential Auth = new("fixture", "udp-secret");
    private static readonly IPAddress Loopback = IPAddress.Loopback;

    internal static async Task Run(string directory)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        await CheckFixture(false, timeout.Token);
        await CheckFixture(true, timeout.Token);
        if (Environment.GetEnvironmentVariable("MULTITUNNELDL_TEST_SHADOWQUIC") is { Length: > 0 } core)
        {
            await CheckShadowQuic(core, directory, timeout.Token);
            await CheckShadowQuicTunnel(core, directory);
        }
        if (Environment.GetEnvironmentVariable("MULTITUNNELDL_TEST_AWG_FIXTURE") is { Length: > 0 } fixture &&
            Environment.GetEnvironmentVariable("MULTITUNNELDL_TEST_PROTOCOL_TOOLS") is { Length: > 0 } tools)
            await CheckAmneziaWg(fixture, tools);
    }

    private static async Task CheckFixture(bool remoteRelay, CancellationToken token)
    {
        using var listener = new TcpListener(Loopback, 0);
        using var relay = new UdpClient(new IPEndPoint(Loopback, 0));
        listener.Start();
        int relayPort = ((IPEndPoint)relay.Client.LocalEndPoint!).Port;
        var server = Task.Run(async () =>
        {
            using var tcp = await listener.AcceptTcpClientAsync(token);
            var stream = tcp.GetStream();
            var bytes = new byte[10];
            await stream.ReadExactlyAsync(bytes.AsMemory(0, 3), token);
            if (!bytes.AsSpan(0, 3).SequenceEqual(new byte[] { 5, 1, 2 })) throw new IOException("Expected SOCKS authentication.");
            await stream.WriteAsync(new byte[] { 5, 2 }, token);
            await stream.ReadExactlyAsync(bytes.AsMemory(0, 2), token);
            await stream.ReadExactlyAsync(new byte[bytes[1]], token);
            var passwordLength = new byte[1];
            await stream.ReadExactlyAsync(passwordLength, token);
            await stream.ReadExactlyAsync(new byte[passwordLength[0]], token);
            await stream.WriteAsync(new byte[] { 1, 0 }, token);
            await stream.ReadExactlyAsync(bytes, token);
            if (bytes[1] != 3) throw new IOException("Expected UDP ASSOCIATE.");
            byte[] boundAddress = remoteRelay ? [203, 0, 113, 1] : [0, 0, 0, 0];
            byte[] hello = [5, 0, 0, 1, .. boundAddress, (byte)(relayPort >> 8), (byte)relayPort];
            await stream.WriteAsync(hello, token);
            if (remoteRelay) return;
            var packet = await relay.ReceiveAsync(token);
            if (!packet.Buffer.AsSpan(0, 10).SequenceEqual(new byte[] { 0, 0, 0, 1, 127, 0, 0, 1, 0x1a, 0xe1 }))
                throw new IOException("Unexpected SOCKS datagram framing.");
            byte[] wrong = [.. packet.Buffer];
            wrong[^1] ^= 1;
            await relay.SendAsync(wrong, packet.RemoteEndPoint, token);
            wrong = [.. packet.Buffer];
            wrong[2] = 1;
            await relay.SendAsync(wrong, packet.RemoteEndPoint, token);
            await relay.SendAsync(packet.Buffer, packet.RemoteEndPoint, token);
        }, token);
        try
        {
            using var datagram = await Transport.OpenLocalSocksDatagrams(Loopback, ((IPEndPoint)listener.LocalEndpoint).Port, Auth,
                "127.0.0.1", 6881, token);
            if (remoteRelay) throw new InvalidOperationException("Non-local UDP relay was accepted.");
            var response = await datagram.Exchange(Payload(), Transaction, token);
            if (!response.SequenceEqual(Payload())) throw new IOException("Unexpected SOCKS datagram payload.");
        }
        catch (IOException error) when (remoteRelay && error.Message.Contains("No local UDP relay", StringComparison.Ordinal)) { }
        await server;
    }

    private static async Task CheckShadowQuic(string core, string directory, CancellationToken token)
    {
        using var reservation = new TcpListener(Loopback, 0);
        using var echo = new UdpClient(new IPEndPoint(Loopback, 0));
        reservation.Start();
        int port = ((IPEndPoint)reservation.LocalEndpoint).Port;
        reservation.Stop();
        var config = Path.Combine(directory, "shadowquic-socks-fixture.json");
        await File.WriteAllTextAsync(config, JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["log-level"] = "trace",
            ["inbounds"] = new[] { new Dictionary<string, object>
            {
                ["type"] = "socks", ["tag"] = "local", ["bind-addr"] = $"127.0.0.1:{port}", ["default-outbound"] = "echo",
                ["users"] = new[] { new { username = Auth.UserName, password = Auth.Password } }
            } },
            ["outbounds"] = new[] { new { tag = "echo", type = "direct" } }
        }), token);
        var info = new ProcessStartInfo(core) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
        info.ArgumentList.Add("-c");
        info.ArgumentList.Add(config);
        using var process = Process.Start(info) ?? throw new IOException("ShadowQUIC test process did not start.");
        var logs = Task.WhenAll(process.StandardError.ReadToEndAsync(), process.StandardOutput.ReadToEndAsync());
        try
        {
            var receive = Task.Run(async () =>
            {
                var packet = await echo.ReceiveAsync(token);
                await echo.SendAsync(packet.Buffer, packet.RemoteEndPoint, token);
            }, token);
            var destination = ((IPEndPoint)echo.Client.LocalEndPoint!).Port;
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    using var datagrams = await Transport.OpenLocalSocksDatagrams(Loopback, port, Auth, "127.0.0.1", destination, token);
                    if (!(await datagrams.Exchange(Payload(), Transaction, token)).SequenceEqual(Payload()))
                        throw new IOException("ShadowQUIC SOCKS inbound did not carry the test packet.");
                    break;
                }
                catch (SocketException) when (!process.HasExited && attempt < 20) { await Task.Delay(100, token); }
            }
            await receive;
            Console.WriteLine("Official ShadowQUIC UDP ASSOCIATE and loopback echo verified.");
        }
        catch (Exception error)
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            throw new IOException(string.Join(Environment.NewLine, await logs), error);
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(CancellationToken.None);
            await logs;
        }
    }

    private static byte[] Payload()
    {
        var bytes = new byte[8];
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(4), Transaction);
        return bytes;
    }

    private static async Task CheckShadowQuicTunnel(string client, string directory)
    {
        using var echo = new UdpClient(new IPEndPoint(Loopback, 0));
        int port;
        using (var reserve = new UdpClient(new IPEndPoint(Loopback, 0)))
            port = ((IPEndPoint)reserve.Client.LocalEndPoint!).Port;
        var config = Path.Combine(directory, "shadowquic-server.json");
        var user = new { username = "local-user", password = Guid.NewGuid().ToString("N") };
        await File.WriteAllTextAsync(config, JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["log-level"] = "error",
            ["inbounds"] = new[] { new Dictionary<string, object>
            {
                ["type"] = "shadowquic", ["tag"] = "local", ["bind-addr"] = $"127.0.0.1:{port}", ["default-outbound"] = "echo",
                ["users"] = new[] { user }, ["jls-upstream"] = new { addr = "localhost:9" }, ["alpn"] = new[] { "h3" },
                ["zero-rtt"] = true
            } },
            ["outbounds"] = new[] { new { tag = "echo", type = "direct" } }
        }));
        var start = new ProcessStartInfo(client) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardError = true, RedirectStandardOutput = true };
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add(config);
        using var server = Process.Start(start) ?? throw new IOException("ShadowQUIC server failed to start.");
        var logs = Task.WhenAll(server.StandardError.ReadToEndAsync(), server.StandardOutput.ReadToEndAsync());
        try
        {
            await Task.Delay(450);
            foreach (var streaming in new[] { false, true })
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
                var options = JsonSerializer.Serialize(new
                {
                    type = "shadowquic", tag = "local-profile", server = "127.0.0.1", server_port = port,
                    user.username, user.password, server_name = "localhost", alpn = new[] { "h3" }, udp_over_stream = streaming,
                    zero_rtt_handshake = true
                });
                using var transport = await Transport.OpenLoopbackFixture(new Profile("sq-local", "Local ShadowQUIC peer", "upstream/shadowquic", options),
                    Path.GetDirectoryName(client)!, deadline.Token);
                var receive = Task.Run(async () =>
                {
                    var packet = await echo.ReceiveAsync(deadline.Token);
                    await echo.SendAsync(packet.Buffer, packet.RemoteEndPoint, deadline.Token);
                });
                var destination = ((IPEndPoint)echo.Client.LocalEndPoint!).Port;
                using var datagrams = await transport.OpenTrackerDatagrams("127.0.0.1", destination, deadline.Token);
                if (!(await datagrams.Exchange(Payload(), Transaction, deadline.Token)).SequenceEqual(Payload()))
                    throw new IOException("ShadowQUIC encrypted tunnel did not return UDP.");
                await receive;
                Console.WriteLine($"ShadowQUIC client and server passed local UDP over {(streaming ? "QUIC stream" : "QUIC datagram")}.");
            }
        }
        catch (Exception error)
        {
            if (!server.HasExited) server.Kill(entireProcessTree: true);
            throw new IOException(string.Join(Environment.NewLine, await logs), error);
        }
        finally
        {
            if (!server.HasExited) server.Kill(entireProcessTree: true);
            await server.WaitForExitAsync(CancellationToken.None);
            await logs;
        }
    }

    internal static async Task CheckAmneziaWg(string fixture, string tools)
    {
        var start = new ProcessStartInfo(fixture) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
            RedirectStandardError = true };
        using var process = Process.Start(start) ?? throw new IOException("AmneziaWG local peer failed to start.");
        var errors = process.StandardError.ReadToEndAsync();
        try
        {
            using var ready = new CancellationTokenSource(TimeSpan.FromSeconds(14));
            var data = await process.StandardOutput.ReadLineAsync(ready.Token) ?? throw new IOException(await errors);
            using var config = JsonDocument.Parse(data);
            var root = config.RootElement;
            var input = JsonSerializer.Serialize(new
            {
                type = "awg", tag = "tunnel", address = new[] { "10.77.0.2/32" }, system = false, mtu = 1420,
                private_key = root.GetProperty("clientPrivate").GetString(),
                peers = new[]
                {
                    new { address = "127.0.0.1", port = root.GetProperty("port").GetInt32(),
                        public_key = root.GetProperty("serverPublic").GetString(), allowed_ips = new[] { "10.77.0.1/32" } }
                },
                awg = new { jc = 2, jmin = 45, jmax = 80, s1 = 10, s2 = 15, h1 = "7777", h2 = "8888", h3 = "9999", h4 = "12345" }
            });
            var profile = new Profile("awg-loopback", "Local AmneziaWG fixture", "upstream/awg", input);
            foreach (var name in new[] { "", "cloudflare-dns.com" })
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(14));
                using var transport = await Transport.OpenLoopbackFixture(profile, tools, deadline.Token, tunnelDnsName: name);
                using var datagrams = await transport.OpenTrackerDatagrams("10.77.0.1", 48123, deadline.Token);
                if (!(await datagrams.Exchange(Payload(), Transaction, deadline.Token)).SequenceEqual(Payload()))
                    throw new IOException("AmneziaWG user-space peer did not return the datagram.");
                Console.WriteLine(name.Length == 0 ? "AmneziaWG over Mihomo passed a datagram through the local encrypted tunnel." :
                    "AmneziaWG over sing-box-lx passed a datagram through the local encrypted tunnel.");
            }
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(CancellationToken.None);
            var stderr = await errors;
            if (stderr.Length > 0) Console.WriteLine(stderr);
        }
    }
}
