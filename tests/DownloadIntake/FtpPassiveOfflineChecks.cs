using System.Net;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using MultiTunnelDL.Core;

internal static class FtpPassiveOfflineChecks
{
    private const string Host = "ftps-fixture.invalid";
    private const int DataPort = 50001;
    private enum DataResponse { Success, DifferentCertificate, Stall }

    internal static async Task Run(string fixtureFolder)
    {
        string folder = Path.GetFullPath(fixtureFolder);
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException(folder);

        using var certificate = CreateCertificate();
        using var otherCertificate = CreateCertificate();
        var identity = SslStreamCertificateContext.Create(certificate, null, offline: true);
        var otherIdentity = SslStreamCertificateContext.Create(otherCertificate, null, offline: true);
        var login = new FtpLogin(Host, 21, "explicit", "offline", "fixture", "password",
            Convert.ToHexString(certificate.GetCertHash(HashAlgorithmName.SHA256)));

        async Task CheckListing(DataResponse response, string? expectedFailure)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            using var control = new MemoryDuplex();
            using var data = new MemoryDuplex();
            var peer = IPAddress.Parse("2001:db8::41");
            var open = Opener(control, data, 21, peer.ToString());
            var server = Serve(control.Server, data.Server, identity, otherIdentity, list: true, response, deadline.Token);
            try
            {
                var entries = await Ftp.ListDirectory(open, Ftp.Parse($"ftpes://{Host}/root/", directory: true),
                    deadline.Token, login, stream => ReferenceEquals(stream, control.Client)
                        ? peer : throw new InvalidOperationException("Unexpected control stream."));
                if (expectedFailure is not null || entries is not [{ Name: "test file.bin", Length: 4 }] ||
                    entries[0].Url != $"ftpes://{Host}/root/test%20file.bin")
                    throw new InvalidOperationException("Unexpected FTPS directory listing.");
            }
            catch (FtpChannelException error) when (expectedFailure is not null && error.Issue ==
                new FtpChannelIssue(expectedFailure, "data", expectedFailure["ftp-data-".Length..], DataPort)) { }
            finally { deadline.Cancel(); }
            await server;
        }

        await CheckListing(DataResponse.Success, null);
        Console.WriteLine("Explicit FTPS MLSD over EPSV used the IPv6 control peer and accepted the original DNS name and certificate pin.");

        using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25)))
        using (var control = new MemoryDuplex())
        using (var data = new MemoryDuplex())
        {
            var peer = IPAddress.Parse("192.0.2.41");
            var open = Opener(control, data, 990, peer.ToString());
            var server = Serve(control.Server, data.Server, identity, otherIdentity, list: false, DataResponse.Success, deadline.Token);
            string output = Path.Combine(folder, $"mtdl-ftps-passive-{Guid.NewGuid():N}.bin");
            try
            {
                var progress = (Bytes: 0L, Total: (long?)null);
                string name = await Ftp.Save(open, $"ftpsi://{Host}/file.bin", output,
                    (bytes, total) => progress = (bytes, total), deadline.Token, login with { Mode = "implicit", Port = 990 },
                    controlAddress: stream => ReferenceEquals(stream, control.Client)
                        ? peer : throw new InvalidOperationException("Unexpected control stream."));
                var bytes = await File.ReadAllBytesAsync(output, deadline.Token);
                if (name != "file.bin" || progress != (4L, (long?)4) || !bytes.AsSpan().SequenceEqual("test"u8))
                    throw new InvalidOperationException("Unexpected FTPS download or progress.");
            }
            finally
            {
                deadline.Cancel();
                File.Delete(output);
            }
            await server;
        }
        Console.WriteLine("Implicit FTPS RETR fell back to PASV, ignored the advertised address and saved the verified bytes through the IPv4 control peer.");

        await Task.WhenAll(CheckListing(DataResponse.DifferentCertificate, "ftp-data-identity"),
            CheckListing(DataResponse.Stall, "ftp-data-tls-timeout"));
        Console.WriteLine("A different TLS certificate and a stalled passive TLS negotiation produced separate data-channel errors.");
    }

    private static Func<string, int, CancellationToken, Task<Stream>> Opener(MemoryDuplex control, MemoryDuplex data,
        int controlPort, string controlPeer) => (host, port, token) =>
    {
        token.ThrowIfCancellationRequested();
        if (port == controlPort && host == Host) return Task.FromResult<Stream>(control.Client);
        if (port == DataPort && host == controlPeer) return Task.FromResult<Stream>(data.Client);
        throw new InvalidOperationException($"Unexpected FTPS target {host}:{port}.");
    };

    private static async Task Serve(Stream rawControl, Stream rawData, SslStreamCertificateContext certificate,
        SslStreamCertificateContext otherCertificate, bool list, DataResponse response, CancellationToken token)
    {
        if (list)
        {
            await Write(rawControl, "220 Ready", token);
            await Exchange(rawControl, "AUTH TLS", "234 Start TLS", token);
        }

        await using var control = await AcceptTls(rawControl, certificate, token);
        if (!list) await Write(control, "220 Ready", token);
        await Exchange(control, "USER fixture", "331 Password", token);
        await Exchange(control, "PASS password", "230 Logged in", token);
        await Exchange(control, "PBSZ 0", "200 OK", token);
        await Exchange(control, "PROT P", "200 OK", token);
        await Exchange(control, "TYPE I", "200 OK", token);
        if (list)
        {
            await Exchange(control, "CWD /root/", "250 Directory", token);
            await Exchange(control, "EPSV", $"229 Entering Extended Passive Mode (|||{DataPort}|)", token);
            await Exchange(control, "MLSD", "150 Opening data channel", token);
        }
        else
        {
            await Exchange(control, "SIZE /file.bin", "213 4", token);
            await Exchange(control, "EPSV", "500 Unsupported", token);
            await Exchange(control, "PASV", $"227 Entering Passive Mode (203,0,113,8,{DataPort / 256},{DataPort % 256})", token);
            await Exchange(control, "RETR /file.bin", "125 Data connection open", token);
        }

        if (response == DataResponse.Stall)
        {
            try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            return;
        }

        if (response == DataResponse.DifferentCertificate)
        {
            try { await using var rejected = await AcceptTls(rawData, otherCertificate, token); }
            catch (Exception error) when (error is AuthenticationException or IOException or OperationCanceledException) { }
            return;
        }

        await using (rawData)
        await using (var data = await AcceptTls(rawData, certificate, token))
        {
            byte[] payload = list ? "type=file;size=4; test file.bin\r\n"u8.ToArray() : "test"u8.ToArray();
            await data.WriteAsync(payload, token);
            await data.ShutdownAsync().WaitAsync(token);
        }
        await Write(control, "226 Complete", token);
    }

    private static async Task<SslStream> AcceptTls(Stream stream, SslStreamCertificateContext certificate, CancellationToken token)
    {
        var tls = new SslStream(stream, leaveInnerStreamOpen: true);
        try
        {
            await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificateContext = certificate,
                EnabledSslProtocols = SslProtocols.Tls12,
                AllowTlsResume = false
            }, token);
            return tls;
        }
        catch
        {
            await tls.DisposeAsync();
            throw;
        }
    }

    private static async Task Exchange(Stream stream, string expected, string reply, CancellationToken token)
    {
        var bytes = new byte[128];
        for (int i = 0; i < bytes.Length; i++)
        {
            await stream.ReadExactlyAsync(bytes.AsMemory(i, 1), token);
            if (bytes[i] != '\n') continue;
            if (Encoding.ASCII.GetString(bytes, 0, i + 1) != expected + "\r\n")
                throw new InvalidOperationException($"Expected command {expected}.");
            await Write(stream, reply, token);
            return;
        }
        throw new InvalidOperationException("FTP fixture received an oversized command.");
    }

    private static ValueTask Write(Stream stream, string reply, CancellationToken token) =>
        stream.WriteAsync(Encoding.ASCII.GetBytes(reply + "\r\n"), token);

    private static X509Certificate2 CreateCertificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN={Host}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(Host);
        request.CertificateExtensions.Add(names.Build());
        using var generated = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddMinutes(30));
        return X509CertificateLoader.LoadPkcs12(generated.Export(X509ContentType.Pkcs12), null, X509KeyStorageFlags.UserKeySet);
    }

}
