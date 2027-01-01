using System.Buffers.Binary;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Authentication;
using System.Text;
using MultiTunnelDL.Core;

internal static class FtpChecks
{
    private sealed class CancelledRead(CancellationTokenSource cancel) : MemoryStream
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancel.Cancel();
            return ValueTask.FromCanceled<int>(cancellationToken);
        }
    }

    internal static async Task Run()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var token = stop.Token;
        foreach (string channel in new[] { "control", "data" })
        {
            try
            {
                await Ftp.OpenChannel((_, _, _) => throw new IOException("private socket detail"), "fixture.invalid", 1234, channel, token);
                throw new InvalidOperationException("A failed channel appeared open.");
            }
            catch (FtpChannelException error)
            {
                Check(error.Issue == new FtpChannelIssue($"ftp-{channel}-connect", channel, "connect", 1234) &&
                    !error.Message.Contains("private socket detail", StringComparison.Ordinal));
            }
        }
        using (var idle = new CancellationTokenSource())
        using (var stalled = new CancelledRead(idle))
        {
            try
            {
                await Ftp.ReadTransferData(stalled, new byte[16], 1234, idle, token);
                throw new InvalidOperationException("A stalled passive channel returned data.");
            }
            catch (FtpChannelException error)
            { Check(error.Issue == new FtpChannelIssue("ftp-data-read-timeout", "data", "read-timeout", 1234)); }
        }
        using (var pause = new CancellationTokenSource())
        using (var idle = CancellationTokenSource.CreateLinkedTokenSource(pause.Token))
        using (var stopped = new CancelledRead(pause))
        {
            try
            {
                await Ftp.ReadTransferData(stopped, new byte[16], 1234, idle, pause.Token);
                throw new InvalidOperationException("A paused transfer returned data.");
            }
            catch (OperationCanceledException) when (pause.IsCancellationRequested) { }
        }
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN=MultiTunnelDL FTPS {Guid.NewGuid():N}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddIpAddress(IPAddress.Loopback);
        names.AddDnsName("localhost");
        request.CertificateExtensions.Add(names.Build());
        using var generated = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddMinutes(30));
        using var certificate = X509CertificateLoader.LoadPkcs12(generated.Export(X509ContentType.Pkcs12), null,
            X509KeyStorageFlags.UserKeySet);
        var serverCertificate = SslStreamCertificateContext.Create(certificate, null, offline: true);
        var pin = Convert.ToHexString(certificate.GetCertHash(HashAlgorithmName.SHA256));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        string explicitLink = $"ftpes://127.0.0.1:{port}/file.bin";
        string implicitLink = $"ftpsi://127.0.0.1:{port}/file.bin";
        const string fixtureRoute = "ftps-fixture";
        bool direct = Environment.GetEnvironmentVariable("MULTITUNNELDL_TEST_DIRECT_FTPS") == "1";
        using var proxy = direct ? null : new TcpListener(IPAddress.Loopback, 0);
        proxy?.Start();
        var route = proxy is null ? null : new Profile(fixtureRoute, "FTPS SOCKS5 fixture",
            "socks5", $"socks5://{proxy.LocalEndpoint}");
        var state = Storage.Read();
        state.Profiles.Add(route ?? new(fixtureRoute, "FTPS fixture", "socks5", "socks5://127.0.0.1:1"));
        Storage.Save(state);
        await using var engine = new Engine(false, allowLocalTestProxy: true, offlineFixture: true);
        engine.SaveFtpLogin(explicitLink, fixtureRoute, "fixture", "password", pin);
        engine.SaveFtpLogin(implicitLink, fixtureRoute, "fixture", "password", pin);
        var explicitLogin = engine.FtpCredentials(explicitLink, fixtureRoute)!;
        var implicitLogin = engine.FtpCredentials(implicitLink, fixtureRoute)!;
        Check(explicitLogin.Mode == "explicit" && explicitLogin.Secret == "password" && implicitLogin.Mode == "implicit");
        Check(engine.FtpCredentials($"ftps://127.0.0.1:{port}/file.bin", fixtureRoute) == explicitLogin &&
            engine.FtpCredentials(explicitLink, "route-2") is null &&
            engine.FtpCredentials($"ftp://127.0.0.1:{port}/file.bin", fixtureRoute) is null);
        Check(Ftp.Port(Ftp.Parse("ftpsi://localhost/file.bin")) == 990 && Ftp.Port(Ftp.Parse("ftpes://localhost/file.bin")) == 21);
        using var transport = await Transport.Open(route, "", new Dictionary<string, string>(), token);
        var first = Serve();
        var probe = await Ftp.Check(transport, explicitLink, token, explicitLogin);
        Check(probe is { Status: "available", Length: 4, Name: "file.bin" });
        await first;
        Console.WriteLine($"FTPS explicit metadata verified {(direct ? "directly" : "over SOCKS5")} with route-bound credentials and a pinned local certificate.");
        using (var directoryData = new TcpListener(IPAddress.Loopback, 0))
        {
            directoryData.Start();
            var server = Serve(passive: directoryData, directory: true);
            var listing = Ftp.ListDirectory(transport, Ftp.Parse($"ftpes://127.0.0.1:{port}/root/", directory: true),
                token, explicitLogin);
            await Task.WhenAll(listing, server);
            var entries = await listing;
            Check(entries is [{ Name: "A #%.zip", Length: 4 }, { Name: "Z .txt", Length: null }] &&
                entries[0].Url.EndsWith("/root/A%20%23%25.zip") && entries.All(entry => Ftp.Parse(entry.Url).Port == port));
            Console.WriteLine("FTPS directory listing verified over protected passive data with file names, lengths and escaped links.");
        }
        if (Environment.GetEnvironmentVariable("MULTITUNNELDL_TEST_IMPLICIT_FTPS") != "1") return;
        using var passiveListener = new TcpListener(IPAddress.Loopback, 0);
        passiveListener.Start();
        var path = Path.Combine(Storage.Root, "implicit-ftps-test.bin");
        var progress = (Bytes: 0L, Total: (long?)null);
        using var implicitControl = new TcpListener(IPAddress.Loopback, 0);
        implicitControl.Start();
        var implicitPort = ((IPEndPoint)implicitControl.LocalEndpoint).Port;
        implicitLink = $"ftpsi://127.0.0.1:{implicitPort}/file.bin";
        engine.SaveFtpLogin(implicitLink, fixtureRoute, "fixture", "password", pin);
        implicitLogin = engine.FtpCredentials(implicitLink, fixtureRoute)!;
        var implicitServer = Serve(implicitControl, implicitTls: true, passiveListener);
        var name = await Ftp.Save(transport, implicitLink, path, (bytes, total) => progress = (bytes, total), token, implicitLogin);
        await implicitServer;
        Check(name == "file.bin" && progress == (4L, 4L) && File.ReadAllBytes(path).AsSpan().SequenceEqual("FTPS"u8));
        Console.WriteLine("FTPS implicit control and EPSV data TLS, pinned certificate, final reply and exact payload verified.");

        async Task Serve(TcpListener? control = null, bool implicitTls = false, TcpListener? passive = null, bool directory = false)
        {
            using var client = await Accept(control ?? listener);
            await using var plain = client.GetStream();
            if (!implicitTls)
            {
                await Send(plain, "220 Fixture");
                Check(await Read(plain) == "AUTH TLS");
                await Send(plain, "234 Go");
            }
            await using var tls = new SslStream(plain, leaveInnerStreamOpen: true);
            await tls.AuthenticateAsServerAsync(ServerTls(), token);
            if (implicitTls) await Send(tls, "220 Fixture");
            Check(await Read(tls) == "USER fixture");
            await Send(tls, "331 Password required");
            Check(await Read(tls) == "PASS password");
            await Send(tls, "230 Welcome");
            if (passive is not null)
            {
                Check(await Read(tls) == "PBSZ 0");
                await Send(tls, "200 Buffer ready");
                Check(await Read(tls) == "PROT P");
                await Send(tls, "200 Private data");
            }
            Check(await Read(tls) == "TYPE I");
            await Send(tls, "200 OK");
            Check(await Read(tls) == (directory ? "CWD /root/" : "SIZE /file.bin"));
            await Send(tls, directory ? "250 Directory changed" : "213 4");
            if (passive is null) return;
            Check(await Read(tls) == "EPSV");
            await Send(tls, $"229 Entering Extended Passive Mode (|||{((IPEndPoint)passive.LocalEndpoint).Port}|)");
            using (var dataClient = await Accept(passive))
            {
                Check(await Read(tls) == (directory ? "MLSD" : "RETR /file.bin"));
                await Send(tls, "150 Opening protected stream");
                await using var data = new SslStream(dataClient.GetStream());
                await data.AuthenticateAsServerAsync(ServerTls(), token);
                var payload = directory ? "type=dir; elsewhere\r\ntype=file;Size=4; A #%.zip\r\n" +
                    "type=file; ../outside\r\ntype=file;Size=-1; Z .txt\r\ntype=file; Z .txt\r\n" : "FTPS";
                await data.WriteAsync(Encoding.UTF8.GetBytes(payload), token);
                await data.ShutdownAsync();
            }
            await Send(tls, "226 Transfer complete");
        }

        async Task<TcpClient> Accept(TcpListener destination)
        {
            var connection = await (proxy ?? destination).AcceptTcpClientAsync(token);
            if (proxy is null) return connection;
            try
            {
                var stream = connection.GetStream();
                var greeting = new byte[3];
                await stream.ReadExactlyAsync(greeting, token);
                Check(greeting is [5, 1, 0]);
                await stream.WriteAsync(new byte[] { 5, 0 }, token);

                var connect = new byte[10];
                await stream.ReadExactlyAsync(connect, token);
                Check(connect.AsSpan(0, 8).SequenceEqual(new byte[] { 5, 1, 0, 1, 127, 0, 0, 1 }) &&
                    BinaryPrimitives.ReadUInt16BigEndian(connect.AsSpan(8)) == ((IPEndPoint)destination.LocalEndpoint).Port);
                await stream.WriteAsync(new byte[] { 5, 0, 0, 1, 127, 0, 0, 1, 0, 0 }, token);
                return connection;
            }
            catch
            {
                connection.Dispose();
                throw;
            }
        }

        async Task<string?> Read(Stream stream)
        {
            using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
            return await reader.ReadLineAsync(token);
        }

        ValueTask Send(Stream stream, string line) => stream.WriteAsync(Encoding.ASCII.GetBytes(line + "\r\n"), token);

        SslServerAuthenticationOptions ServerTls() => new()
        {
            ServerCertificateContext = serverCertificate, AllowTlsResume = false, EnabledSslProtocols = SslProtocols.Tls12
        };
    }

    private static void Check(bool condition)
    {
        if (!condition) throw new InvalidOperationException("FTPS fixture assertion failed.");
    }
}
