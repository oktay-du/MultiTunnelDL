using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using MultiTunnelDL.Core;

internal static class RoutedWebhookChecks
{
    public static async Task Run()
    {
        if (Environment.UserName != "WDAGUtilityAccount")
            throw new InvalidOperationException("The temporary fixture trust root is for Windows Sandbox only.");
        const string host = "webhook.fixture.invalid";
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(16));
        var token = timeout.Token;
        using var caKey = RSA.Create(2048);
        var caRequest = new CertificateRequest("CN=MultiTunnelDL Sandbox fixture", caKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        caRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        caRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, critical: true));
        var now = DateTimeOffset.UtcNow;
        using var ca = caRequest.CreateSelfSigned(now.AddHours(-1), now.AddHours(1));
        using var leafKey = RSA.Create(2048);
        var request = new CertificateRequest("CN=" + host, leafKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(host);
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new("1.3.6.1.5.5.7.3.1") }, critical: false));
        using var noKey = request.Create(ca, now.AddMinutes(-30), now.AddMinutes(30), RandomNumberGenerator.GetBytes(16));
        using var issued = noKey.CopyWithPrivateKey(leafKey);
        using var leaf = X509CertificateLoader.LoadPkcs12(issued.Export(X509ContentType.Pkcs12), null, X509KeyStorageFlags.UserKeySet);
        using var root = new X509Store(StoreName.Root, StoreLocation.LocalMachine);
        root.Open(OpenFlags.ReadWrite);
        using var publicCa = X509CertificateLoader.LoadCertificate(ca.RawData);
        root.Add(publicCa);
        var before = Storage.Read();
        try
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var state = Storage.Read();
            state.Profiles.Add(new("webhook-fixture", "Sandbox test", "http", $"http://127.0.0.1:{port}"));
            Storage.Save(state);
            await using var engine = new Engine(false, allowLocalTestProxy: true);
            byte[] payload = """{"kind":"synthetic"}"""u8.ToArray();
            byte[] signingKey = RandomNumberGenerator.GetBytes(32);
            byte[] signed = [.. "12345."u8, .. payload];
            var signature = Convert.ToHexStringLower(HMACSHA256.HashData(signingKey, signed));
            await Task.WhenAll(Accept(), engine.SendTaskWebhook($"https://{host}/receive", "webhook-fixture",
                "finished", 1, "12345", signature, payload, token));
            Console.WriteLine("Routed HTTPS webhook verified against a synthetic CONNECT destination, including body and signature headers.");

            async Task Accept()
            {
                using var tcp = await listener.AcceptTcpClientAsync(token);
                await using var plain = tcp.GetStream();
                var tunnel = await ReadHeaders(plain, token);
                if (!tunnel.StartsWith($"CONNECT {host}:443 HTTP/", StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Unexpected CONNECT authority: " + tunnel.Split('\r')[0]);
                await plain.WriteAsync("HTTP/1.1 200 Connection Established\r\n\r\n"u8.ToArray(), token);
                await using var tls = new SslStream(plain, leaveInnerStreamOpen: true);
                await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                {
                    ServerCertificateContext = SslStreamCertificateContext.Create(leaf, null, offline: true),
                    EnabledSslProtocols = SslProtocols.Tls12, AllowTlsResume = false
                }, token);
                var headers = await ReadHeaders(tls, token);
                Check(headers.StartsWith("POST /receive HTTP/", StringComparison.Ordinal) &&
                    headers.Contains("X-MultiTunnelDL-Event: finished", StringComparison.OrdinalIgnoreCase) &&
                    headers.Contains("X-MultiTunnelDL-Signature: sha256=" + signature, StringComparison.OrdinalIgnoreCase));
                var received = new byte[payload.Length];
                await tls.ReadExactlyAsync(received, token);
                Check(received.AsSpan().SequenceEqual(payload));
                await tls.WriteAsync("HTTP/1.1 204 No Content\r\nConnection: close\r\n\r\n"u8.ToArray(), token);
            }
        }
        finally
        {
            root.Remove(publicCa);
            Storage.Save(before);
        }
    }

    private static async Task<string> ReadHeaders(Stream stream, CancellationToken token)
    {
        var bytes = new byte[8192];
        for (int index = 0; index < bytes.Length; index++)
        {
            await stream.ReadExactlyAsync(bytes.AsMemory(index, 1), token);
            if (index >= 3 && bytes.AsSpan(index - 3, 4).SequenceEqual("\r\n\r\n"u8))
                return Encoding.ASCII.GetString(bytes, 0, index + 1);
        }
        throw new IOException("Test HTTP headers exceed the fixture limit.");
    }

    private static void Check(bool condition)
    {
        if (!condition) throw new InvalidOperationException("Unexpected webhook fixture request.");
    }
}
