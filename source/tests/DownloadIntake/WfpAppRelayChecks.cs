using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using MultiTunnelDL.Core;

internal static class WfpAppRelayChecks
{
    internal static async Task RunKernelFixture(string readyPath)
    {
        using var lifetime = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        using var destination = new TcpListener(IPAddress.Loopback, 0);
        destination.Start();
        int fixturePort = ((IPEndPoint)destination.LocalEndpoint).Port;
        var responses = Echo();
        await using var relay = new WfpAppRelay(async (redirect, token) =>
        {
            var ip = redirect.Destination.Address.ToString();
            if (redirect.Destination.Port != 30444 || ip is not ("203.0.113.47" or "2001:db8::47"))
                throw new IOException("Unexpected kernel fixture target.");
            var uplink = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                redirect.Apply(uplink);
                await uplink.ConnectAsync(IPAddress.Loopback, fixturePort, token);
                return new NetworkStream(uplink, ownsSocket: true);
            }
            catch { uplink.Dispose(); throw; }
        }, lifetime.Token);
        await File.WriteAllTextAsync(readyPath, relay.Port.ToString(System.Globalization.CultureInfo.InvariantCulture), lifetime.Token);
        await responses;

        async Task Echo()
        {
            try
            {
                while (!lifetime.IsCancellationRequested)
                {
                    using var client = await destination.AcceptTcpClientAsync(lifetime.Token);
                    await using var stream = client.GetStream();
                    var message = new byte[2];
                    await stream.ReadExactlyAsync(message, lifetime.Token);
                    if (!message.AsSpan().SequenceEqual("MT"u8)) throw new IOException("Unexpected kernel fixture payload.");
                    await stream.WriteAsync(message, lifetime.Token);
                    var eof = await stream.ReadAsync(message, lifetime.Token);
                    if (eof != 0) throw new IOException("Unexpected trailing kernel fixture payload.");
                }
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        }
    }

    internal static async Task Run()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var shutdown = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
        var ipv4 = IPAddress.Parse("203.0.113.21");
        var ipv6 = IPAddress.Parse("2001:db8::21");
        const int expectedPort = 6347;
        VerifyRejected(Context(IPAddress.Loopback, expectedPort));
        VerifyRejected(Context(ipv6, 0));
        var otherDriver = Context(ipv4, expectedPort);
        otherDriver[0] = 0;
        VerifyRejected(otherDriver);
        VerifyRejected(Context(ipv4, expectedPort)[..32]);

        int unexpectedCalls = 0;
        await using (var relay = new WfpAppRelay((_, _) =>
        {
            Interlocked.Increment(ref unexpectedCalls);
            throw new InvalidOperationException("The listener accepted a client without a Windows redirect.");
        }, deadline.Token))
        {
            using var unredirected = await Connect(relay.Port, IPAddress.Loopback);
            await VerifyClosed(unredirected.GetStream(), deadline.Token);
        }
        if (unexpectedCalls != 0) throw new IOException("A connection without a kernel context reached the upstream connector.");

        using var origin = new TcpListener(IPAddress.Loopback, 0);
        origin.Start();
        int originPort = ((IPEndPoint)origin.LocalEndpoint).Port;
        var unavailable = false;
        await using var test = new WfpAppRelay(async (redirect, token) =>
        {
            var destination = redirect.Destination;
            if (destination.Port != expectedPort || !destination.Address.Equals(ipv4) && !destination.Address.Equals(ipv6) ||
                !redirect.Records.AsSpan().SequenceEqual(new byte[] { 1, 2, 3 }))
                throw new InvalidOperationException("The relay changed the destination or records.");
            if (unavailable) throw new IOException("The fixture route is down.");
            var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                await socket.ConnectAsync(IPAddress.Loopback, originPort, token);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch { socket.Dispose(); throw; }
        }, shutdown.Token, client =>
        {
            var ip = client.AddressFamily == AddressFamily.InterNetwork ? ipv4 : ipv6;
            return new(WfpRedirect.DecodeDestination(Context(ip, expectedPort)), [1, 2, 3]);
        });

        using var sourceV4 = await Connect(test.Port, IPAddress.Loopback);
        using var sinkV4 = await origin.AcceptTcpClientAsync(deadline.Token);
        await VerifyPipe(sourceV4.GetStream(), sinkV4.GetStream(), deadline.Token);
        using var sourceV6 = await Connect(test.Port, IPAddress.IPv6Loopback);
        using var sinkV6 = await origin.AcceptTcpClientAsync(deadline.Token);
        await VerifyPipe(sourceV6.GetStream(), sinkV6.GetStream(), deadline.Token);

        using (var halfClosed = await Connect(test.Port, IPAddress.Loopback))
        using (var waitingForFin = await origin.AcceptTcpClientAsync(deadline.Token))
        {
            var source = halfClosed.GetStream();
            var sink = waitingForFin.GetStream();
            await source.WriteAsync("request"u8.ToArray(), deadline.Token);
            halfClosed.Client.Shutdown(SocketShutdown.Send);
            var request = new byte[7];
            await sink.ReadExactlyAsync(request, deadline.Token);
            if (!request.AsSpan().SequenceEqual("request"u8)) throw new IOException("Half-close request was not forwarded.");
            await VerifyClosed(sink, deadline.Token);
            await sink.WriteAsync("reply"u8.ToArray(), deadline.Token);
            await source.ReadExactlyAsync(request.AsMemory(0, 5), deadline.Token);
            if (!request.AsSpan(0, 5).SequenceEqual("reply"u8)) throw new IOException("The relay lost the response after TCP FIN.");
        }

        unavailable = true;
        using var failed = await Connect(test.Port, IPAddress.IPv6Loopback);
        await VerifyClosed(failed.GetStream(), deadline.Token);
        if (origin.Pending()) throw new IOException("The down route opened another upstream connection.");
        await shutdown.CancelAsync();
        await VerifyClosed(sourceV4.GetStream(), deadline.Token);
        await VerifyClosed(sourceV6.GetStream(), deadline.Token);
        Console.WriteLine("WFP relay rejected raw callers, validated IPv4/IPv6 destinations, preserved TCP half-close and closed sessions on stop.");

        async Task<TcpClient> Connect(int port, IPAddress host)
        {
            var client = new TcpClient(host.AddressFamily);
            try
            {
                await client.ConnectAsync(host, port, deadline.Token);
                return client;
            }
            catch { client.Dispose(); throw; }
        }
    }

    private static byte[] Context(IPAddress ip, ushort port)
    {
        var data = new byte[136];
        BinaryPrimitives.WriteUInt32LittleEndian(data, 0x4c44544d);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), 1);
        bool v4 = ip.AddressFamily == AddressFamily.InterNetwork;
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(8), v4 ? (ushort)2 : (ushort)23);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(10), port);
        ip.GetAddressBytes().CopyTo(data, v4 ? 12 : 16);
        return data;
    }

    private static void VerifyRejected(byte[] context)
    {
        try { WfpRedirect.DecodeDestination(context); }
        catch (IOException) { return; }
        throw new IOException("An invalid context was accepted.");
    }

    private static async Task VerifyPipe(Stream source, Stream sink, CancellationToken token)
    {
        await source.WriteAsync("request"u8.ToArray(), token);
        var data = new byte[7];
        await sink.ReadExactlyAsync(data, token);
        if (!data.AsSpan().SequenceEqual("request"u8)) throw new IOException("Relay upload did not reach the tunnel.");
        await sink.WriteAsync("reply"u8.ToArray(), token);
        await source.ReadExactlyAsync(data.AsMemory(0, 5), token);
        if (!data.AsSpan(0, 5).SequenceEqual("reply"u8)) throw new IOException("Relay download did not reach the application.");
    }

    private static async Task VerifyClosed(Stream stream, CancellationToken token)
    {
        try
        {
            if (await stream.ReadAsync(new byte[1], token) == 0) return;
        }
        catch (IOException error) when (error.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionReset }) { return; }
        throw new IOException("A blocked relay connection remained open.");
    }
}
