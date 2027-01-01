using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Pipes;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using MultiTunnelDL.Core;

internal static class WindowsApplicationDnsLab
{
    private const string Resolver = "198.19.199.53";
    private static readonly IPAddress TestAddress = IPAddress.Parse("192.0.2.27");

    [DllImport("dnsapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint DnsQuery_W(string name, ushort type, uint flags, nint extra, out nint records, nint reserved);

    [DllImport("dnsapi.dll", ExactSpelling = true)]
    private static extern void DnsFree(nint data, int freeType);

    internal static async Task ProbeUdp()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(14));
        using var server = new UdpClient(new IPEndPoint(IPAddress.Loopback, 53));
        WindowsApplicationDns.UseExclusiveIpv4Resolver(IPAddress.Loopback);
        if (!WindowsApplicationDns.HasExclusiveResolver()) throw new IOException("Windows did not report exclusive per-process DNS.");
        int questions = 0;
        var serving = Serve();
        try
        {
            string label = Guid.NewGuid().ToString("N") + ".example.net.";
            var native = Task.Run(() =>
            {
                WindowsApplicationDns.UseExclusiveIpv4Resolver(IPAddress.Loopback);
                uint status = DnsQuery_W("native-" + label, 1, 0x48, 0, out nint records, 0);
                try
                {
                    if (status != 0 || records == 0) return $"Windows DNS status {status}";
                    byte[] address = new byte[4];
                    Marshal.Copy(records + 32, address, 0, 4);
                    return new IPAddress(address).Equals(TestAddress) ? "fixture answer" : "different answer";
                }
                finally { if (records != 0) DnsFree(records, 1); }
            });
            var winsock = Task.Run(() => Lookup("winsock-" + label));
            Console.WriteLine("DnsQuery_W: " + await Observe(native));
            Console.WriteLine("GetAddrInfo via .NET: " + await Observe(winsock));
            Console.WriteLine($"Requests received by the exclusive UDP fixture: {Volatile.Read(ref questions)}");
        }
        finally
        {
            await limit.CancelAsync();
            await serving;
        }

        static string Lookup(string name)
        {
            try
            {
                WindowsApplicationDns.UseExclusiveIpv4Resolver(IPAddress.Loopback);
                var addresses = Dns.GetHostAddresses(name, AddressFamily.InterNetwork);
                return addresses.SequenceEqual([TestAddress]) ? "fixture answer" : "different answer";
            }
            catch (SocketException error) { return $"Windows socket DNS error {error.SocketErrorCode}"; }
        }

        async Task<string> Observe(Task<string> lookup)
        {
            try { return await lookup.WaitAsync(limit.Token); }
            catch (OperationCanceledException) when (limit.IsCancellationRequested) { return "no answer before timeout"; }
        }

        async Task Serve()
        {
            try
            {
                while (!limit.IsCancellationRequested)
                {
                    var query = await server.ReceiveAsync(limit.Token);
                    Interlocked.Increment(ref questions);
                    await server.SendAsync(FixtureAnswer(query.Buffer), query.RemoteEndPoint, limit.Token);
                }
            }
            catch (OperationCanceledException) when (limit.IsCancellationRequested) { }
        }
    }


    internal static async Task Run(string directory, string singBox)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var application = Environment.ProcessPath!;
        if (!Path.GetFileName(application).Equals("DownloadIntake.exe", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Den Test über die eigenständige DownloadIntake.exe starten.");
        await using var gateway = new AppGateway(0, OpenFixtureResolver,
            (_, _, _) => throw new IOException("The resolver expects DNS over TCP."), () => false, stop.Token);
        var config = JsonNode.Parse(Engine.BuildWindowsAppTunnel(
            [new("route", "Test", application, "test", gateway.Port, false)]).GetRawText())!.AsObject();
        config["inbounds"]!.AsArray().Clear();
        config["route"]!["rules"]!.AsArray().Clear();
        const string inbound = "windows-application-dns";
        config["inbounds"]!.AsArray().Add(JsonSerializer.SerializeToNode(new
        {
            type = "direct",
            tag = inbound,
            listen = "127.0.0.1",
            listen_port = 53
        }));
        config["route"]!["rules"]!.AsArray().Add(JsonSerializer.SerializeToNode(new { inbound, action = "hijack-dns" }));
        config["dns"] = JsonSerializer.SerializeToNode(new
        {
            servers = new[] { new { type = "tcp", tag = "app-dns", server = Resolver, detour = "app-route" } },
            final = "app-dns",
            disable_cache = true
        });
        var path = Path.Combine(directory, "windows-dns-lab.json");
        await File.WriteAllTextAsync(path, config.ToJsonString(), stop.Token);
        using var core = Start(singBox, "run", "-c", path);
        try
        {
            var listener = new IPEndPoint(IPAddress.Loopback, 53);
            while (!IPGlobalProperties.GetIPGlobalProperties().GetActiveUdpListeners().Contains(listener))
            {
                if (core.HasExited) throw new IOException("sing-box could not start the dedicated DNS listener.");
                await Task.Delay(150, stop.Token);
            }
            WindowsApplicationDns.UseExclusiveIpv4Resolver(IPAddress.Loopback);
            if (!WindowsApplicationDns.HasExclusiveResolver()) throw new IOException("Exclusive DNS setting was not applied.");
            int inheritance = await RunChild("inheritance");
            int active = await RunChild("active");
            core.Kill();
            await core.WaitForExitAsync(stop.Token);
            int failed = await RunChild("failed");
            if (inheritance != 0 || active != 0 || failed != 0)
                throw new IOException($"Windows DNS probe incomplete (inheritance={inheritance}, active={active}, after-stop={failed}).");
        }
        finally
        {
            if (!core.HasExited) core.Kill();
            await core.WaitForExitAsync();
        }

        async Task<int> RunChild(string state)
        {
            using var child = Start(application, "--windows-process-dns-probe", state);
            try { await child.WaitForExitAsync(stop.Token); }
            finally { if (!child.HasExited) child.Kill(); }
            return child.ExitCode;
        }
    }

    internal static async Task Probe(string state)
    {
        if (state == "parameters")
        {
            foreach (var address in new[] { IPAddress.Loopback, IPAddress.Parse("192.0.2.53") })
                foreach (ushort port in new ushort[] { 0, 53 })
                    try
                    {
                        WindowsApplicationDns.UseExclusiveIpv4Resolver(address, port);
                        Console.WriteLine($"{address}:{port} accepted, exclusive = {WindowsApplicationDns.HasExclusiveResolver()}.");
                    }
                    catch (System.ComponentModel.Win32Exception error)
                    { Console.WriteLine($"{address}:{port} rejected with Windows status {error.NativeErrorCode}."); }
            return;
        }
        if (state == "inheritance")
        {
            Console.WriteLine(WindowsApplicationDns.HasExclusiveResolver()
                ? "Child inherited exclusive DNS settings." : "Child did not inherit exclusive DNS settings.");
            return;
        }
        WindowsApplicationDns.UseExclusiveIpv4Resolver(IPAddress.Loopback);
        if (!WindowsApplicationDns.HasExclusiveResolver()) throw new IOException("Exclusive DNS setting was not applied.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(14));
        try
        {
            var name = $"mtdl-{Guid.NewGuid():N}.test.";
            var addresses = await Dns.GetHostAddressesAsync(name, AddressFamily.InterNetwork, timeout.Token);
            if (state != "active" || !addresses.SequenceEqual([TestAddress]))
                throw new IOException("Unexpected WinDNS result.");
            Console.WriteLine("The process resolved its unique name using the DNS resolver on its SOCKS tunnel.");
        }
        catch (SocketException error) when (state == "failed")
        { Console.WriteLine($"Windows DNS returned {error.SocketErrorCode} after the exclusive resolver stopped."); }
        catch (OperationCanceledException) when (state == "failed" && timeout.IsCancellationRequested)
        { Console.WriteLine("Windows DNS returned no answer during the window after the resolver crashed."); }
    }

    private static async Task<Stream> OpenFixtureResolver(string host, int port, CancellationToken token)
    {
        if (host != Resolver || port != 53) throw new IOException("Unexpected DNS destination.");
        var name = "mtdl-dns-" + Guid.NewGuid().ToString("N");
        var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        try
        {
            var waiting = server.WaitForConnectionAsync(token);
            await client.ConnectAsync(token);
            await waiting;
            _ = Reply(server, token);
            return client;
        }
        catch { client.Dispose(); server.Dispose(); throw; }
    }

    private static async Task Reply(Stream stream, CancellationToken token)
    {
        await using (stream)
        {
            try
            {
                var header = new byte[2];
                await stream.ReadExactlyAsync(header, token);
                var question = new byte[BinaryPrimitives.ReadUInt16BigEndian(header)];
                await stream.ReadExactlyAsync(question, token);
                var answer = FixtureAnswer(question);
                BinaryPrimitives.WriteUInt16BigEndian(header, (ushort)answer.Length);
                await stream.WriteAsync(header, token);
                await stream.WriteAsync(answer, token);
                await stream.FlushAsync(token);
            }
            catch (Exception error) when (error is IOException or OperationCanceledException)
            { Console.Error.WriteLine(error.Message); }
        }
    }

    internal static byte[] FixtureAnswer(byte[] question)
    {
        int offset = 12;
        while (offset < question.Length && question[offset] is > 0 and <= 63) offset += question[offset] + 1;
        int end = offset + 5;
        if (end > question.Length || question[offset] != 0 ||
            BinaryPrimitives.ReadUInt16BigEndian(question.AsSpan(offset + 1)) != 1)
            throw new IOException("The fixture only answers a single A question.");
        byte[] answer = [.. question[..end], 0xc0, 0x0c, 0, 1, 0, 1, 0, 0, 0, 60, 0, 4, .. TestAddress.GetAddressBytes()];
        answer[2] = 0x81;
        answer[3] = 0x80;
        answer[7] = 1;
        Array.Clear(answer, 8, 4);
        return answer;
    }

    private static Process Start(string executable, params string[] arguments)
    {
        var info = new ProcessStartInfo(executable) { UseShellExecute = false };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        return Process.Start(info) ?? throw new IOException("The DNS test process did not start.");
    }
}
