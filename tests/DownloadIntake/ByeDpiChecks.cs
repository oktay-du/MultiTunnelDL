using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using MultiTunnelDL.Core;

internal static class ByeDpiChecks
{
    internal static async Task Run(string executable)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=example.test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var generated = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddMinutes(10));
        // Windows Schannel requires an imported key for the server handshake.
        var pfx = generated.Export(X509ContentType.Pfx);
        using var certificate = X509CertificateLoader.LoadPkcs12(pfx, null, X509KeyStorageFlags.UserKeySet);
        CryptographicOperations.ZeroMemory(pfx);
        var fixturePayload = RandomNumberGenerator.GetBytes(32);

        var helper = await Transport.OpenByeDpi(executable, IPAddress.Loopback, deadline.Token);
        try
        {
            var service = Serve();
            await using (var socket = await helper.OpenTarget("127.0.0.1", port, deadline.Token))
            // This loopback fixture checks the relayed payload even when endpoint security inspects TLS.
            await using (var tls = new SslStream(socket, leaveInnerStreamOpen: false, (_, remote, _, _) => remote is not null))
            {
                await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = "example.test" }, deadline.Token);
                var response = new byte[fixturePayload.Length];
                await tls.ReadExactlyAsync(response, deadline.Token);
                if (!response.AsSpan().SequenceEqual(fixturePayload)) throw new IOException("Invalid TLS payload.");
            }
            await service;
            try
            {
                await using var unexpected = await helper.OpenTarget("localhost", port, deadline.Token);
                throw new InvalidOperationException("The native proxy accepted a SOCKS domain.");
            }
            catch (IOException) { }
        }
        finally { helper.Dispose(); }

        try
        {
            await using var unexpected = await helper.OpenTarget("127.0.0.1", port, deadline.Token);
            throw new InvalidOperationException("The native proxy still accepts connections after shutdown.");
        }
        catch (SocketException error) when (error.SocketErrorCode == SocketError.ConnectionRefused) { }
        Console.WriteLine("ByeDPI relayed TLS, rejected SOCKS domains and closed its listener on shutdown.");

        VerifyEligibility();
        await VerifyRecoveryRecords(executable, deadline.Token);

        async Task Serve()
        {
            using var client = await listener.AcceptTcpClientAsync(deadline.Token);
            await using var tls = new SslStream(client.GetStream());
            await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = certificate }, deadline.Token);
            await tls.WriteAsync(fixturePayload, deadline.Token);
        }
    }

    private static void VerifyEligibility()
    {
        foreach (var (type, network, security, expected) in new[]
        {
            ("xray/vless", "tcp", "tls", true),
            ("xray/trojan", "raw", "tls", true),
            ("xray/vmess", "ws", "tls", true),
            ("xray/vless", "quic", "tls", false),
            ("xray/vless", "tcp", "reality", false),
            ("xray/vmess", "tcp", "none", false),
            ("sing-box/wireguard", "tcp", "tls", false)
        })
        {
            var data = System.Text.Json.JsonSerializer.Serialize(new { streamSettings = new { network, security } });
            var profile = new Profile("test", "Test", type, data);
            if (Transport.CanRecoverWithByeDpi(profile) != expected)
                throw new IOException($"Unexpected ByeDPI eligibility for {type}/{network}/{security}.");
        }
    }

    private static async Task VerifyRecoveryRecords(string executable, CancellationToken token)
    {
        using var origin = new TcpListener(IPAddress.Loopback, 0);
        origin.Start();
        var target = (IPEndPoint)origin.LocalEndpoint;

        using var direct = new Transport.RecoveryBridge(Transport.OpenWindowsAdapter("", allowLoopback: true),
            target.Address, target.Port, token);
        if (await SplitClientHello(direct.Port))
            throw new IOException("The standard recovery bridge unexpectedly changed the TLS record.");

        using var retry = await Transport.OpenByeDpiRecoveryBridge(executable,
            Transport.OpenWindowsAdapter("", allowLoopback: true), target.Address, target.Port, token, token);
        if (!await SplitClientHello(retry.Port))
            throw new IOException("The ByeDPI recovery bridge did not split the TLS record before the server.");

        Console.WriteLine("The recovery bridge preserved one ClientHello record on the first attempt and split it on the ByeDPI retry.");

        async Task<bool> SplitClientHello(int port)
        {
            var observe = ReadAtOrigin();
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, port, token);
            // Replay a minimal TLS ClientHello, with TLS padding, to observe the records as bytes.
            byte[] hello = [22, 3, 1, 0, 100, 1, 0, 0, 96, 3, 3, .. new byte[32],
                0, 0, 2, 0xc0, 0x2f, 1, 0, 0, 53, 0, 21, 0, 49, .. new byte[49]];
            await client.GetStream().WriteAsync(hello, token);
            return await observe;
        }

        async Task<bool> ReadAtOrigin()
        {
            using var accepted = await origin.AcceptTcpClientAsync(token);
            using var input = accepted.GetStream();
            var first = await ReadRecord();
            if (first.Length < 4 || first[0] != 1) throw new IOException("The fixture expected a ClientHello.");
            int helloLength = 4 + (first[1] << 16 | first[2] << 8 | first[3]);
            if (first.Length >= helloLength) return false;
            var second = await ReadRecord();
            return first.Length + second.Length >= helloLength;

            async Task<byte[]> ReadRecord()
            {
                var header = new byte[5];
                await input.ReadExactlyAsync(header, token);
                if (header[0] != 22) throw new IOException("The fixture expected a TLS handshake record.");
                var contents = new byte[header[3] << 8 | header[4]];
                await input.ReadExactlyAsync(contents, token);
                return contents;
            }
        }
    }
}
