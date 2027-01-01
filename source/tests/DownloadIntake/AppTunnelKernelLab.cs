using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using MultiTunnelDL.Core;

internal static class AppTunnelKernelLab
{
    internal static async Task Run(string directory, string singBox, bool verifyForwarding, string? alternateExecutable = null)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        var application = Environment.ProcessPath ?? throw new IOException("Test-EXE is missing.");
        if (!Path.GetFileName(application).Equals("DownloadIntake.exe", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Den Test über die eigenständige DownloadIntake.exe starten.");
        using var tcp4 = StartListener(IPAddress.Loopback);
        using var tcp6 = StartListener(IPAddress.IPv6Loopback);
        using var udp4 = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        using var udp6 = new UdpClient(new IPEndPoint(IPAddress.IPv6Loopback, 0));
        var policy = Guid.NewGuid();
        var alternatePolicy = Guid.NewGuid();
        var name = "MTDL-Lab-" + policy.ToString("N")[..8];
        var target4 = IPAddress.Parse("198.19.199.21");
        var target6 = IPAddress.Parse("2001:db8:199::21");
        var fixtureResolver = IPAddress.Parse("192.0.2.53");
        int udpFlows = 0;
        int dnsFlows = 0;
        int alternateDnsFlows = 0;
        var udpTargets = new System.Collections.Concurrent.ConcurrentDictionary<IPEndPoint, byte>();
        await using var gateway = new AppGateway(0, (host, port, _) =>
        {
            if (port != 31281 || !IPAddress.TryParse(host, out var address) ||
                (!address.Equals(target4) && !address.Equals(target6)))
                throw new IOException("Unexpected target for the test tunnel.");
            return Task.FromResult<Stream>(new MemoryStream("MTDL"u8.ToArray(), writable: false));
        }, (host, port, _) =>
        {
            if (!IPAddress.TryParse(host, out var address))
                throw new IOException("Unexpected UDP target for the test tunnel.");
            if (port == 53)
            {
                if (!address.Equals(fixtureResolver)) throw new IOException("The DNS request has reached the wrong resolver.");
                Interlocked.Increment(ref dnsFlows);
                return Task.FromResult<Transport.IProxyDatagrams>(new EchoDatagrams(WindowsApplicationDnsLab.FixtureAnswer));
            }
            Interlocked.Increment(ref udpFlows);
            udpTargets.TryAdd(new IPEndPoint(address, port), 0);
            return Task.FromResult<Transport.IProxyDatagrams>(new EchoDatagrams());
        }, () => true, token);
        await using var alternateGateway = alternateExecutable is null ? null : new AppGateway(0,
            (_, _, _) => throw new IOException("The alternate test gateway offers UDP only."), (host, port, _) =>
            {
                if (port != 53 || host != fixtureResolver.ToString())
                    throw new IOException("The alternate EXE reached a mismatched DNS endpoint.");
                Interlocked.Increment(ref alternateDnsFlows);
                return Task.FromResult<Transport.IProxyDatagrams>(new EchoDatagrams(WindowsApplicationDnsLab.FixtureAnswer));
            }, () => true, token);
        AppRoute[] assignments = [new("lab", "Lab", application, "test", gateway.Port, false)];
        if (alternateGateway is not null)
            assignments = [.. assignments, new("lab-alt", "Alternate Lab", alternateExecutable!, "test-alt", alternateGateway.Port, false)];
        var config = JsonNode.Parse(Engine.BuildWindowsAppTunnel(
            assignments, assignments.Select(assignment => assignment.Id).ToHashSet(StringComparer.Ordinal),
            fixtureResolver.ToString()).GetRawText())!;
        config["inbounds"]![0]!["interface_name"] = name;
        if (verifyForwarding)
        {
            config["inbounds"]![0]!["auto_route"] = true;
            // Documentation and benchmark networks only. Individual endpoints are chosen after startup.
            config["inbounds"]![0]!["route_address"] = new JsonArray("198.18.0.0/15", "2001:db8::/32");
        }
        var configFile = Path.Combine(directory, "kernel-lab.json");
        await File.WriteAllTextAsync(configFile, config.ToJsonString(), token);
        using var core = Start(singBox, "run", "-c", configFile);
        try
        {
            NetworkInterface? adapter = null;
            while (adapter is null)
            {
                if (core.HasExited) throw new IOException($"sing-box has been finished at the Wintun start (){core.ExitCode}).");
                adapter = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(item => item.Name == name);
                if (adapter is null) await Task.Delay(200, token);
            }
            await ProbeAll("control");
            try
            {
                HostVpn.ApplyAppTunnelPolicy(policy, Guid.Parse(adapter.Id), application);
                if (alternateExecutable is not null)
                    HostVpn.ApplyAppTunnelPolicy(alternatePolicy, Guid.Parse(adapter.Id), alternateExecutable);
                if (verifyForwarding)
                {
                    await Probe("tcp", new IPEndPoint(target4, 31281), "tunnel");
                    await Probe("tcp", new IPEndPoint(target6, 31281), "tunnel");
                    foreach (var protocol in new[] { "udp", "udp-sendto" })
                    {
                        var ipv4 = IPAddress.Parse($"198.19.{Random.Shared.Next(1, 255)}.{Random.Shared.Next(1, 255)}");
                        var ipv6 = IPAddress.Parse($"2001:db8:{Random.Shared.Next(1, 65536):x}::{Random.Shared.Next(1, 65536):x}");
                        foreach (var address in new[] { ipv4, ipv6 })
                        {
                            var endpoint = new IPEndPoint(address, Random.Shared.Next(1024, 65536));
                            await Probe(protocol, endpoint, "tunnel");
                            if (!udpTargets.ContainsKey(endpoint))
                                throw new IOException("The original UDP destination is missing from the app gateway.");
                        }
                    }
                    await Probe("dns", new IPEndPoint(target4, 53), "tunnel");
                    await Probe("dns", new IPEndPoint(target6, 53), "tunnel");
                    if (Volatile.Read(ref dnsFlows) != 2) throw new IOException("The direct DNS requests did not reach the app resolver.");
                    if (alternateExecutable is not null)
                    {
                        await Probe("dns", new IPEndPoint(target4, 53), "tunnel", alternateExecutable);
                        if (Volatile.Read(ref dnsFlows) != 2 || Volatile.Read(ref alternateDnsFlows) != 1)
                            throw new IOException("The direct DNS request switched to another EXE's gateway.");
                        Console.WriteLine("Two assigned EXEs used their own gateways for the same DNS destination.");
                    }
                    await ProbeAmbiguousUdp();
                }
                core.Kill();
                await core.WaitForExitAsync(token);
                await ProbeAll("blocked");
                if (alternateExecutable is not null)
                {
                    await ProbeDnsDatagram(udp4, "blocked", alternateExecutable);
                    await ProbeDnsDatagram(udp6, "blocked", alternateExecutable);
                }
            }
            finally
            {
                try { HostVpn.RemoveAppTunnelPolicy(policy); }
                finally { if (alternateExecutable is not null) HostVpn.RemoveAppTunnelPolicy(alternatePolicy); }
            }
            await ProbeAll("control");
        }
        finally
        {
            if (!core.HasExited) core.Kill();
            await core.WaitForExitAsync(CancellationToken.None);
        }

        async Task ProbeAll(string expected)
        {
            await Probe("tcp", (IPEndPoint)tcp4.LocalEndpoint, expected);
            await Probe("tcp", (IPEndPoint)tcp6.LocalEndpoint, expected);
            await ProbeDnsDatagram(udp4, expected);
            await ProbeDnsDatagram(udp6, expected);
        }

        async Task ProbeDnsDatagram(UdpClient listener, string expected, string? executable = null)
        {
            var endpoint = (IPEndPoint)listener.Client.LocalEndPoint!;
            await Probe("udp", endpoint, expected, executable);
            using var observation = CancellationTokenSource.CreateLinkedTokenSource(token);
            observation.CancelAfter(TimeSpan.FromSeconds(2));
            try
            {
                var packet = await listener.ReceiveAsync(observation.Token);
                if (expected == "blocked" || packet.Buffer is not [18, 52, ..])
                    throw new IOException($"Unexpected DNS test traffic (){endpoint.AddressFamily}, {expected}).");
            }
            catch (OperationCanceledException) when (expected == "blocked" && !token.IsCancellationRequested) { }
        }

        async Task Probe(string protocol, IPEndPoint endpoint, string expected, string? executable = null)
        {
            using var child = Start(executable ?? application, "--app-tun-network-probe", protocol, endpoint.Address.ToString(),
                endpoint.Port.ToString(System.Globalization.CultureInfo.InvariantCulture), expected);
            try { await child.WaitForExitAsync(token); }
            finally { if (!child.HasExited) child.Kill(); }
            if (child.ExitCode != 0)
                throw new IOException($"Windows WFP test failed (){protocol}, {endpoint.AddressFamily}, {expected}).");
        }

        async Task ProbeAmbiguousUdp()
        {
            using var socket = SharedUdpSocket();
            int port = ((IPEndPoint)socket.LocalEndPoint!).Port;
            var start = new ProcessStartInfo(application) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardInput = true };
            start.ArgumentList.Add("--app-tun-udp-hold");
            start.ArgumentList.Add(port.ToString(System.Globalization.CultureInfo.InvariantCulture));
            using var holder = Process.Start(start) ?? throw new IOException("Could not start the second UDP socket owner.");
            try
            {
                if (await holder.StandardOutput.ReadLineAsync(token) != "ready")
                    throw new IOException("The second process did not bind the same UDP port.");
                int before = Volatile.Read(ref udpFlows);
                await socket.SendToAsync(new byte[] { 1, 2, 3, 4 }, SocketFlags.None, new IPEndPoint(target4, 31281), token);
                using var observe = CancellationTokenSource.CreateLinkedTokenSource(token);
                observe.CancelAfter(TimeSpan.FromMilliseconds(900));
                try
                {
                    await socket.ReceiveFromAsync(new byte[8], SocketFlags.None, new IPEndPoint(IPAddress.Any, 0), observe.Token);
                    throw new IOException("A UDP socket with ambiguous ownership got a reply.");
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
                catch (SocketException error) when (error.SocketErrorCode == SocketError.ConnectionReset) { }
                if (Volatile.Read(ref udpFlows) != before)
                    throw new IOException("An ambiguous UDP socket reached the assigned gateway.");
                Console.WriteLine("Two processes sharing a UDP port could not open a tunnel flow.");
            }
            finally
            {
                if (!holder.HasExited) holder.Kill();
                await holder.WaitForExitAsync();
            }
        }
    }

    internal static async Task HoldSharedUdpPort(int port)
    {
        using var socket = SharedUdpSocket(port);
        Console.WriteLine("ready");
        await Console.In.ReadLineAsync();
    }

    private static Socket SharedUdpSocket(int port = 0)
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            socket.Bind(new IPEndPoint(IPAddress.Any, port));
            return socket;
        }
        catch { socket.Dispose(); throw; }
    }

    internal static async Task Probe(string protocol, IPAddress address, int port, string expected)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        bool udp = protocol is "udp" or "udp-sendto" or "dns";
        using var socket = new Socket(address.AddressFamily, udp ? SocketType.Dgram : SocketType.Stream,
            udp ? ProtocolType.Udp : ProtocolType.Tcp);
        try
        {
            var destination = new IPEndPoint(address, port);
            if (protocol != "udp-sendto") await socket.ConnectAsync(destination, timeout.Token);
            if (expected == "tunnel")
            {
                if (udp)
                {
                    if (protocol == "dns")
                    {
                        var query = DnsTestQuery();
                        await socket.SendAsync(query, SocketFlags.None, timeout.Token);
                        var reply = new byte[512];
                        int count = await socket.ReceiveAsync(reply, SocketFlags.None, timeout.Token);
                        if (!reply.AsSpan(0, count).SequenceEqual(WindowsApplicationDnsLab.FixtureAnswer(query)))
                            throw new IOException("The DNS resolver's response for this EXE is missing.");
                        Console.WriteLine($"Direct DNS/{address.AddressFamily}: assigned resolver reply verified.");
                        return;
                    }
                    var message = Guid.NewGuid().ToByteArray();
                    var response = new byte[message.Length + 1];
                    if (protocol == "udp-sendto")
                    {
                        await socket.SendToAsync(message, SocketFlags.None, destination, timeout.Token);
                        var any = new IPEndPoint(address.AddressFamily == AddressFamily.InterNetwork ? IPAddress.Any : IPAddress.IPv6Any, 0);
                        var packet = await socket.ReceiveFromAsync(response, SocketFlags.None, any, timeout.Token);
                        if (!packet.RemoteEndPoint.Equals(destination) || packet.ReceivedBytes != message.Length)
                            throw new IOException("The UDP response came from the wrong sender.");
                    }
                    else
                    {
                        await socket.SendAsync(message, SocketFlags.None, timeout.Token);
                        if (await socket.ReceiveAsync(response, SocketFlags.None, timeout.Token) != message.Length)
                            throw new IOException("UDP response length is not correct.");
                    }
                    if (!response.AsSpan(0, message.Length).SequenceEqual(message))
                        throw new IOException("UDP response from the test tunnel is missing.");
                    Console.WriteLine($"{protocol}/{address.AddressFamily}: transparent UDP return confirmed.");
                    return;
                }
                using var stream = new NetworkStream(socket);
                var marker = new byte[4];
                await stream.ReadExactlyAsync(marker, timeout.Token);
                if (!marker.AsSpan().SequenceEqual("MTDL"u8)) throw new IOException("Answer from the test tunnel is missing.");
                return;
            }
            if (udp)
            {
                await socket.SendAsync(DnsTestQuery(), SocketFlags.None, timeout.Token);
            }
        }
        catch (SocketException error) when (error.SocketErrorCode == SocketError.AccessDenied && expected == "blocked")
        { return; }
        if (!udp && expected != "control") throw new IOException("Windows did not explicitly reject test traffic.");
    }

    // DNS query for example.invalid. Only the local fixture answers it.
    private static byte[] DnsTestQuery() => [18, 52, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0, 7, 101, 120, 97, 109, 112, 108, 101,
        7, 105, 110, 118, 97, 108, 105, 100, 0, 0, 1, 0, 1];

    private sealed class EchoDatagrams(Func<byte[], byte[]>? reply = null) : Transport.IProxyDatagrams
    {
        private readonly Channel<byte[]> replies = Channel.CreateBounded<byte[]>(4);
        public async Task SendPacket(byte[] packet, CancellationToken token) =>
            await replies.Writer.WriteAsync(reply?.Invoke(packet) ?? packet, token);
        public async Task<byte[]> ReceivePacket(CancellationToken token) => await replies.Reader.ReadAsync(token);
        public Task<byte[]> Exchange(byte[] packet, uint? transaction, CancellationToken token) =>
            throw new NotSupportedException("The UDP echo fixture checks independent sends and replies.");
        public void Dispose() => replies.Writer.TryComplete();
    }

    internal static async Task VerifyRemoteSocksDns()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        using var server = StartListener(IPAddress.Loopback);
        var destination = $"mt-{Guid.NewGuid():N}.invalid";
        var forwarded = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempts = 0;
        await using var gateway = new AppGateway(0, async (host, port, cancellation) =>
        {
            forwarded.TrySetResult(host);
            if (host != destination || port != 80) throw new IOException("Unexpected SOCKS destination");
            if (Interlocked.Increment(ref attempts) > 1) throw new IOException("The assigned test route is down");
            var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                await socket.ConnectAsync(server.LocalEndpoint, cancellation);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch { socket.Dispose(); throw; }
        }, (_, _, _) => throw new IOException("Only TCP is configured"), () => false, token);
        var executable = Path.Combine(Environment.SystemDirectory, "curl.exe");
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, RedirectStandardOutput = true };
        foreach (var argument in new[] { "-q", "--silent", "--show-error", "--fail", "--max-time", "10", $"http://{destination}/" })
            start.ArgumentList.Add(argument);
        Engine.ConfigureAppProxyEnvironment(start, new AppRoute("dns", "curl", executable, "test", gateway.Port, false, true));
        using var client = Process.Start(start) ?? throw new IOException("curl failed to start");
        var body = client.StandardOutput.ReadToEndAsync(token);
        try
        {
            using var peer = await server.AcceptTcpClientAsync(token);
            using var stream = peer.GetStream();
            using var reader = new StreamReader(stream, leaveOpen: true);
            while ((await reader.ReadLineAsync(token)) is { Length: > 0 }) { }
            await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 4\r\nConnection: close\r\n\r\nMTDL"u8.ToArray(), token);
            await client.WaitForExitAsync(token);
            if (client.ExitCode != 0 || await body != "MTDL" || await forwarded.Task.WaitAsync(token) != destination)
                throw new IOException("curl did not hand the unresolved destination name to its assigned SOCKS gateway");
        }
        finally { if (!client.HasExited) client.Kill(); }

        using var retry = Process.Start(start) ?? throw new IOException("curl retry failed to start");
        var retryBody = retry.StandardOutput.ReadToEndAsync(token);
        try
        {
            await retry.WaitForExitAsync(token);
            if (retry.ExitCode == 0 || await retryBody != "" || attempts != 2)
                throw new IOException("curl did not fail on its assigned SOCKS route");
        }
        finally { if (!retry.HasExited) retry.Kill(); }
    }

    private static TcpListener StartListener(IPAddress address)
    {
        var listener = new TcpListener(address, 0);
        listener.Start();
        return listener;
    }

    private static Process Start(string executable, params string[] arguments)
    {
        var start = new ProcessStartInfo(executable) { UseShellExecute = false };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        return Process.Start(start) ?? throw new IOException($"Start Failed: {Path.GetFileName(executable)}");
    }
}
