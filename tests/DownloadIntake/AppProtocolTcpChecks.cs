using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
using MultiTunnelDL.Core;

internal static class AppProtocolTcpChecks
{
    internal static async Task Run(string directory, string singBox)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        string password = Convert.ToHexString(RandomNumberGenerator.GetBytes(18));
        string uuid = Guid.NewGuid().ToString();
        var (cert, privateKey, _) = await FixtureCertificate(directory, limit.Token);

        using var origin = new TcpListener(IPAddress.Loopback, 0);
        origin.Start(4);
        int originPort = ((IPEndPoint)origin.LocalEndpoint).Port;
        using var udpOrigin = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        int udpPort = ((IPEndPoint)udpOrigin.Client.LocalEndPoint!).Port;
        using (var direct = await Transport.Open(null, singBox, new Dictionary<string, string>(), limit.Token))
        {
            try
            {
                using var channel = await direct.OpenAppDatagrams("127.0.0.1", udpPort, limit.Token);
                throw new InvalidOperationException("The app UDP transport opened a direct route.");
            }
            catch (IOException) { }
        }
        using var hy = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        using var tuic = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        using var any = new TcpListener(IPAddress.Loopback, 0);
        any.Start();
        var cases = new[] { (Type: "hysteria2", Port: ((IPEndPoint)hy.Client.LocalEndPoint!).Port),
            (Type: "tuic", Port: ((IPEndPoint)tuic.Client.LocalEndPoint!).Port),
            (Type: "anytls", Port: ((IPEndPoint)any.LocalEndpoint).Port) };
        var config = new JsonObject
        {
            ["log"] = new JsonObject { ["level"] = "warn" },
            ["inbounds"] = new JsonArray(cases.Select(test => new JsonObject
            {
                ["type"] = test.Type,
                ["listen"] = "127.0.0.1",
                ["listen_port"] = test.Port,
                ["users"] = new JsonArray(User(test.Type)),
                ["tls"] = new JsonObject { ["enabled"] = true, ["certificate_path"] = cert, ["key_path"] = privateKey }
            }).ToArray()),
            ["outbounds"] = new JsonArray(new JsonObject { ["type"] = "direct", ["tag"] = "fixture" }),
            ["route"] = new JsonObject
            {
                ["rules"] = new JsonArray(
                    new JsonObject { ["ip_cidr"] = new JsonArray("127.0.0.1/32"), ["port"] = new JsonArray(originPort, udpPort), ["outbound"] = "fixture" },
                    new JsonObject { ["action"] = "reject" })
            }
        };
        var file = Path.Combine(directory, "protocol-fixture-server.json");
        await File.WriteAllTextAsync(file, config.ToJsonString(), limit.Token);
        using var server = StartServer();
        var stderr = server.StandardError.ReadToEndAsync();
        try
        {
            await WaitForServer(server, cases[2].Port, limit.Token);
            foreach (var test in cases)
            {
                var outbound = new JsonObject
                {
                    ["type"] = test.Type,
                    ["tag"] = "tunnel",
                    ["server"] = "127.0.0.1",
                    ["server_port"] = test.Port,
                    ["password"] = password,
                    ["tls"] = new JsonObject { ["enabled"] = true, ["server_name"] = "protocol-fixture.example.net",
                        ["certificate_path"] = cert }
                };
                if (test.Type == "tuic") outbound["uuid"] = uuid;
                var profile = new Profile(test.Type, test.Type, "sing-box/" + test.Type, outbound.ToJsonString());
                using var transport = await Transport.OpenLoopbackFixture(profile, singBox, limit.Token);
                await using var proxy = await transport.OpenTarget(IPAddress.Loopback.ToString(), originPort, limit.Token);
                using var target = await origin.AcceptTcpClientAsync(limit.Token);
                await using var local = target.GetStream();
                await VerifyBytes(proxy, local, limit.Token);
                await VerifyBytes(local, proxy, limit.Token);
                Console.WriteLine($"{test.Type}: the app transport carried TCP in both directions over the real local protocol peer.");
                var auth = new NetworkCredential("fixture", password);
                await using var appProxy = new AppGateway(0, (host, destinationPort, token) => transport.OpenTarget(host, destinationPort, token),
                    transport.OpenAppDatagrams,
                    () => true, limit.Token, auth);
                using var packets = await Transport.OpenLocalSocksDatagrams(IPAddress.Loopback, appProxy.Port, auth,
                    "127.0.0.1", udpPort, limit.Token);
                var payload = RandomNumberGenerator.GetBytes(32);
                var returning = packets.Exchange(payload, null, limit.Token);
                var datagram = await udpOrigin.ReceiveAsync(limit.Token);
                if (!datagram.Buffer.AsSpan().SequenceEqual(payload)) throw new IOException("The fixture got different UDP bytes.");
                await udpOrigin.SendAsync(datagram.Buffer, datagram.RemoteEndPoint, limit.Token);
                if (!(await returning).AsSpan().SequenceEqual(payload)) throw new IOException("The app transport lost the UDP reply.");
                var second = RandomNumberGenerator.GetBytes(32);
                await udpOrigin.SendAsync(second, datagram.RemoteEndPoint, limit.Token);
                if (!(await packets.ReceivePacket(limit.Token)).AsSpan().SequenceEqual(second))
                    throw new IOException("The app SOCKS relay lost a second response.");
                Console.WriteLine($"{test.Type}: the app SOCKS5 relay returned both UDP replies over the local protocol peer.");
            }
        }
        finally
        {
            if (!server.HasExited) server.Kill();
            await server.WaitForExitAsync();
            var log = await stderr;
            if (!string.IsNullOrWhiteSpace(log)) Console.Error.WriteLine(log.Trim());
        }

        JsonObject User(string type) => type == "tuic" ? new() { ["uuid"] = uuid, ["password"] = password }
            : new() { ["name"] = "fixture", ["password"] = password };

        Process StartServer()
        {
            var info = new ProcessStartInfo(singBox)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true
            };
            foreach (var arg in new[] { "run", "-c", file }) info.ArgumentList.Add(arg);
            any.Stop();
            hy.Dispose();
            tuic.Dispose();
            return ManagedHelperProcess.Start(info, "Could not start the local protocol fixture.");
        }

    }

    internal static async Task RunMasque(string directory, string xray)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        var (cert, privateKey, pin) = await FixtureCertificate(directory, limit.Token);
        const string user = "local-protocol-fixture";
        string password = Convert.ToHexString(RandomNumberGenerator.GetBytes(18));
        using var origin = new TcpListener(IPAddress.Loopback, 0);
        origin.Start(4);
        int originPort = ((IPEndPoint)origin.LocalEndpoint).Port;
        using var inbound = new TcpListener(IPAddress.Loopback, 0);
        inbound.Start();
        int port = ((IPEndPoint)inbound.LocalEndpoint).Port;
        var config = new JsonObject
        {
            ["log"] = new JsonObject { ["loglevel"] = "warning" },
            ["inbounds"] = new JsonArray(new JsonObject
            {
                ["protocol"] = "masque", ["listen"] = "127.0.0.1", ["port"] = port,
                ["settings"] = new JsonObject
                {
                    ["users"] = new JsonArray(new JsonObject { ["email"] = user, ["pass"] = password }),
                    ["address"] = new JsonArray("10.253.253.1/24")
                },
                ["streamSettings"] = Settings(new JsonObject
                {
                    ["alpn"] = new JsonArray("h2", "h3"),
                    ["certificates"] = new JsonArray(new JsonObject { ["certificateFile"] = cert, ["keyFile"] = privateKey })
                }, new())
            }),
            ["outbounds"] = new JsonArray(new JsonObject
            {
                ["protocol"] = "freedom",
                ["settings"] = new JsonObject
                {
                    ["redirect"] = $"127.0.0.1:{originPort}",
                    ["finalRules"] = new JsonArray(new JsonObject { ["action"] = "allow", ["network"] = "tcp",
                        ["ip"] = new JsonArray("127.0.0.1/32"), ["port"] = originPort },
                        new JsonObject { ["action"] = "block" })
                }
            })
        };
        var file = Path.Combine(directory, "masque-fixture-server.json");
        await File.WriteAllTextAsync(file, config.ToJsonString(), limit.Token);
        var info = new ProcessStartInfo(xray) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (var arg in new[] { "run", "-c", file }) info.ArgumentList.Add(arg);
        inbound.Stop();
        using var server = ManagedHelperProcess.Start(info, "Could not start the MASQUE fixture.");
        var stderr = server.StandardError.ReadToEndAsync();
        try
        {
            await WaitForServer(server, port, limit.Token);
            foreach (var alpn in new[] { "h2", "h3" })
            {
                var outbound = new JsonObject
                {
                    ["protocol"] = "masque",
                    ["settings"] = new JsonObject { ["address"] = "127.0.0.1", ["port"] = port },
                    ["streamSettings"] = Settings(new JsonObject
                    {
                        ["serverName"] = "protocol-fixture.example.net", ["alpn"] = new JsonArray(alpn), ["pinnedPeerCertSha256"] = pin
                    }, new() { ["user"] = user, ["pass"] = password })
                };
                var profile = new Profile(alpn, alpn, "xray/masque", outbound.ToJsonString());
                using var transport = await Transport.OpenLoopbackFixture(profile, xray, limit.Token);
                await using var proxy = await transport.OpenTarget("203.0.113.47", originPort, limit.Token);
                // Initiate a write to bring up the CONNECT-IP data path before accepting on the fixture.
                var upload = proxy.WriteAsync("MT"u8.ToArray(), limit.Token);
                using var target = await origin.AcceptTcpClientAsync(limit.Token);
                await upload;
                await using var local = target.GetStream();
                var marker = new byte[2];
                await local.ReadExactlyAsync(marker, limit.Token);
                if (!marker.AsSpan().SequenceEqual("MT"u8)) throw new IOException("The MASQUE fixture lost its trigger bytes.");
                await VerifyBytes(proxy, local, limit.Token);
                await VerifyBytes(local, proxy, limit.Token);
                Console.WriteLine($"MASQUE/{alpn}: the app transport carried TCP in both directions over the real local protocol peer.");
            }
        }
        finally
        {
            if (!server.HasExited) server.Kill();
            await server.WaitForExitAsync();
            var log = await stderr;
            if (!string.IsNullOrWhiteSpace(log)) Console.Error.WriteLine(log.Trim());
        }

        static JsonObject Settings(JsonObject tls, JsonObject masque) =>
            new() { ["network"] = "masque", ["security"] = "tls", ["tlsSettings"] = tls, ["masqueSettings"] = masque };
    }

    private static async Task<(string Certificate, string Key, string Pin)> FixtureCertificate(string directory, CancellationToken token)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=protocol-fixture.example.net", key, HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("protocol-fixture.example.net");
        request.CertificateExtensions.Add(names.Build());
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddMinutes(30));
        string cert = Path.Combine(directory, "protocol-fixture.crt");
        string privateKey = Path.Combine(directory, "protocol-fixture.key");
        await File.WriteAllTextAsync(cert, certificate.ExportCertificatePem(), token);
        await File.WriteAllTextAsync(privateKey, key.ExportPkcs8PrivateKeyPem(), token);
        return (cert, privateKey, certificate.GetCertHashString(HashAlgorithmName.SHA256));
    }

    private static async Task WaitForServer(Process server, int port, CancellationToken token)
    {
        while (!server.HasExited)
        {
            if (IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners()
                .Any(listener => listener.Address.Equals(IPAddress.Loopback) && listener.Port == port)) return;
            await Task.Delay(50, token);
        }
        throw new IOException("The local protocol fixture did not start.");
    }

    private static async Task VerifyBytes(Stream sender, Stream receiver, CancellationToken token)
    {
        var expected = RandomNumberGenerator.GetBytes(32);
        var received = new byte[expected.Length];
        await sender.WriteAsync(expected, token);
        await receiver.ReadExactlyAsync(received, token);
        if (!received.AsSpan().SequenceEqual(expected)) throw new IOException("The protocol fixture received different bytes.");
    }
}
