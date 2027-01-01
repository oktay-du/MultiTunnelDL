using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MultiTunnelDL.Core;

// Standalone Windows Sandbox fixture, excluded from the offline runner. No upstream, no external DNS.
internal static class SandboxNzbWorkflow
{
    private const string Host = "news.fixture.invalid";
    private const string Out = @"C:\LabOut\workflow.txt";
    private static void Log(string line) => File.AppendAllText(Out, line + Environment.NewLine);
    private static void Require(bool ok, string why)
    {
        if (!ok) throw new InvalidOperationException(why);
    }

    public static async Task<int> Main()
    {
        if (!OperatingSystem.IsWindows() || Environment.MachineName != "57E5E855-8630-4" ||
            Environment.GetEnvironmentVariable("USERNAME") != Environment.MachineName + "$" || !File.Exists(@"C:\LabOut\guest.txt") ||
            !File.Exists(@"C:\LabIn\workflow-only.txt") || File.Exists(@"C:\LabIn\sealed.bin") ||
            NetworkInterface.GetAllNetworkInterfaces().Any(n => n.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                n.OperationalStatus == OperationalStatus.Up)) return 97;
        File.WriteAllText(Out, "Sandbox with networking disabled. Test-only NNTP responder." + Environment.NewLine);
        string root = Directory.CreateTempSubdirectory("mt-nzb-").FullName;
        Environment.SetEnvironmentVariable("MULTITUNNELDL_DATA", root);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        try
        {
            using var key = RSA.Create(2048);
            var request = new CertificateRequest("CN=" + Host, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, true));
            var names = new SubjectAlternativeNameBuilder();
            names.AddDnsName(Host);
            request.CertificateExtensions.Add(names.Build());
            using var generated = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddMinutes(5));
            using var cert = X509CertificateLoader.LoadPkcs12(generated.Export(X509ContentType.Pkcs12), null, X509KeyStorageFlags.UserKeySet);
            using var leaf = X509CertificateLoader.LoadCertificate(cert.RawData);
            GuestTest.Leaf = leaf;
            try { await Run(root, cert, timeout.Token); }
            finally { GuestTest.Leaf = null; }
            Log("PASS single NZB workflow");
            return 0;
        }
        catch (Exception e) { Log(e.ToString()); return 1; }
    }

    private static async Task Run(string root, X509Certificate2 cert, CancellationToken ct)
    {
        byte[] content = Encoding.UTF8.GetBytes("Controlled test file. Native MultiTunnelDL NZB workflow.");
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
        {
            using var entry = zip.CreateEntry("proof.txt", CompressionLevel.NoCompression).Open();
            entry.Write(content);
        }
        byte[] bytes = stream.ToArray();
        int slice = (bytes.Length + 7) / 8 * 4;
        byte[] parity = Parity(bytes, slice);
        var prefix = Article("demo.zip", bytes[..slice], " part=1 total=2", $"=ypart begin=1 end={slice}\r\n", bytes.Length);
        var recovery = Article("index.par2", parity, "", "", parity.Length);
        var target = Directory.CreateDirectory(Path.Combine(root, "TV")).FullName;
        string nzb = Path.Combine(root, "diagnostic.nzb");
        await File.WriteAllTextAsync(nzb, """
            <nzb><head><meta type="category">TV</meta></head>
            <file subject="&quot;demo.zip&quot; yEnc"><segments>
            <segment number="1">first@test.invalid</segment><segment number="2">lost@test.invalid</segment></segments></file>
            <file subject="&quot;index.par2&quot; yEnc"><segments><segment number="1">parity@test.invalid</segment></segments></file>
            </nzb>
            """, ct);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start(2);
        var profile = new Profile("guest", "Guest", "http", $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}")
        { ExitAddress = "198.51.100.5", ExitCheckedAt = DateTimeOffset.UtcNow };
        Storage.Save(new State
        {
            TorrentTrackerDefaultsSeeded = true, TorrentTrackerExtraSourcesSeeded = true, ProbeScheduleMigrated = true,
            Settings = new() { Folder = Path.Combine(root, "fallback"), UsenetConnections = 1, Parallel = 1,
                ProbeIntervalMinutes = 0, SpeedProbeIntervalMinutes = 0, IdleServiceProbeMinutes = 0, TorrentDhtMaintenance = false },
            NewsServer = new(Host, 563, "test", "test", profile.Id), Profiles = [profile]
        });
        using var end = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var cut = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool decline = true;
        var calls = new ConcurrentQueue<string>();
        var server = Serve(end.Token);
        try
        {
            string id;
            await using (var engine = new Engine(false, allowLocalTestProxy: true))
            {
                engine.SetPackageRules([new("Test-TV", Apply: new(Folder: target, AutoExtractZip: true)
                    { UsenetPar2Repair = true }) { Category = ContentCategories.Television, Protocol = "usenet" }]);
                var manifest = await Engine.PreviewLocalNzb(nzb, ct);
                await engine.AddLocalNzb(nzb, ct, manifest.ContentSha256);
                var job = Storage.Read().Jobs.Single();
                id = job.Id;
                Log($"Initial {job.Id} {job.Status} category={job.ContentCategory} folder={job.OutputFolder} repair={job.UsenetPar2Repair} extract={job.AutoExtractZip}");
                Require(job.OutputFolder == target && job.ContentCategory == ContentCategories.Television &&
                    job.UsenetPar2Repair == true && job.AutoExtractZip == true, "Category rules");
                await engine.RunUntilIdle(ct);
                var refused = Storage.Read().Jobs.Single();
                Log($"Rejected {refused.Status} {refused.Error} code={refused.UsenetAttempts?.LastOrDefault()?.FailureCode}");
                Require(refused.Status == "Error" && refused.UsenetAttempts?.LastOrDefault()?.FailureCode == "nntp-authentication", "Login not classified");
                engine.JobAction(job.Id, "retry");
                engine.Queue(true);
                await Task.WhenAny(cut.Task, server, Task.Delay(8000, ct));
                if (server.IsFaulted) await server;
                if (!cut.Task.IsCompleted)
                {
                    var current = Storage.Read().Jobs.Single();
                    throw new InvalidOperationException($"No checkpoint {current.Status} {current.Error}");
                }
                engine.JobAction(job.Id, "pause");
                while (engine.TaskDetails(job.Id).Task.Status != "paused") await Task.Delay(70, ct);
                Log("Paused on second article");
                engine.JobAction(job.Id, "resume");
                Log("Resumed");
                await engine.RunUntilIdle(ct);
            }
            var saved = Storage.Read().Jobs.Single();
            var m = saved.UsenetMetrics;
            Log($"Final {saved.Id} {saved.Status} {saved.Error} archive={saved.Archive?.Status} reused={m?.ResumedArticles} repaired={m?.RepairedFiles} missing={m?.MissingOnPrimary} attempts={saved.UsenetAttempts?.Length}");
            Log("BODY " + string.Join(", ", calls));
            Log($"Output={saved.File} folders={string.Join(',',saved.Archive?.OutputFolders ?? [])}");
            Require(saved.Id == id && saved.Status == "Finished" && saved.UsenetAttempts?.Length == 3 &&
                m is { ResumedArticles: 1, MissingOnPrimary: 1, RepairedFiles: 1, Par2.Outcome: "finished" } &&
                calls.Count(x => x.StartsWith("first")) == 1 && calls.Count(x => x.StartsWith("lost")) == 2, "Transfer evidence");
            File.WriteAllText(@"C:\mt\dist\Windows\test-task.json", JsonSerializer.Serialize(Storage.Read(), Storage.Json));
            await using var reopened = new Engine(false, false, offlineFixture: true);
            var details = reopened.TaskDetails(id);
            string folder = details.Output!;
            string unpack = details.Archive!.OutputFolders!.Single();
            string file = Path.Combine(unpack, "proof.txt");
            Require(Path.GetFullPath(file).StartsWith(target + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
                File.ReadAllBytes(file).SequenceEqual(content) && File.ReadAllBytes(Path.Combine(folder, "demo.zip")).SequenceEqual(bytes) &&
                reopened.LibraryDownloads(new(Search: Path.GetFileName(folder))).Items.Any(i => i.ExtractedFolders.Contains(unpack)), "Archive or library");
            Log($"Reopened {Path.GetRelativePath(root, file)} SHA256={Convert.ToHexString(SHA256.HashData(content))}");
        }
        finally
        {
            end.Cancel();
            try { await server; } catch (OperationCanceledException) { }
        }

        async Task Serve(CancellationToken token)
        {
            while (true)
            {
                using var client = await listener.AcceptTcpClientAsync(token);
                using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, true);
                string? line = await reader.ReadLineAsync(token);
                Require(line == $"CONNECT {Host}:563 HTTP/1.1", "Unexpected CONNECT");
                while (await reader.ReadLineAsync(token) is { Length: > 0 }) { }
                await stream.WriteAsync("HTTP/1.1 200 OK\r\n\r\n"u8.ToArray(), token);
                using var tls = new SslStream(stream, false);
                await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = cert }, token);
                using var input = new StreamReader(tls, Encoding.ASCII, false, 1024, true);
                Task Reply(string s) => tls.WriteAsync(Encoding.ASCII.GetBytes(s + "\r\n"), token).AsTask();
                await Reply("200 Guest NNTP");
                while (await input.ReadLineAsync(token) is { } command)
                {
                    if (command == "AUTHINFO USER test") await Reply("381 Password required");
                    else if (command == "AUTHINFO PASS test")
                    {
                        if (decline) { decline = false; await Reply("481 Rejected"); break; }
                        await Reply("281 OK");
                    }
                    else if (command == "QUIT") break;
                    else
                    {
                        Require(command.StartsWith("BODY <") && command.EndsWith(">"), "Unexpected NNTP command");
                        string article = command[6..^1];
                        calls.Enqueue(article);
                        Log($"BODY {article}");
                        if (article == "first@test.invalid") await tls.WriteAsync(prefix, token);
                        else if (article == "parity@test.invalid") await tls.WriteAsync(recovery, token);
                        else if (article == "lost@test.invalid")
                        {
                            if (cut.TrySetResult())
                            {
                                try { await input.ReadLineAsync(token); } catch (IOException) { }
                                break;
                            }
                            await Reply("430 Missing");
                        }
                        else throw new InvalidOperationException("Unexpected test article");
                    }
                }
            }
        }
    }

    private static byte[] Parity(byte[] data, int n)
    {
        var padded = new byte[2 * n];
        data.CopyTo(padded, 0);
        byte[] id = MD5.HashData("demo.zip"u8);
        byte[] main = [.. BitConverter.GetBytes(n), 0,0,0,0,1,0,0,0, .. id];
        byte[] set = MD5.HashData(main);
        byte[] checks = [.. id, .. MD5.HashData(padded.AsSpan(0,n)), 0,0,0,0, .. MD5.HashData(padded.AsSpan(n)), 0,0,0,0];
        byte[] xor = [0,0,0,0, .. Enumerable.Range(0,n).Select(i => (byte)(padded[i] ^ padded[i+n]))];
        return [.. Packet("PAR 2.0\0Main\0\0\0\0"u8, main),
            .. Packet("PAR 2.0\0FileDesc"u8, [.. id, .. MD5.HashData(data), .. MD5.HashData(data),
                .. BitConverter.GetBytes((long)data.Length), .. "demo.zip"u8]),
            .. Packet("PAR 2.0\0IFSC\0\0\0\0"u8, checks), .. Packet("PAR 2.0\0RecvSlic"u8, xor)];

        byte[] Packet(ReadOnlySpan<byte> type, byte[] body)
        {
            var packet = new byte[64 + body.Length];
            "PAR2\0PKT"u8.CopyTo(packet);
            BinaryPrimitives.WriteInt64LittleEndian(packet.AsSpan(8), packet.Length);
            set.CopyTo(packet, 32);
            type.CopyTo(packet.AsSpan(48));
            body.CopyTo(packet, 64);
            MD5.HashData(packet.AsSpan(32)).CopyTo(packet, 16);
            return packet;
        }
    }

    private static byte[] Article(string name, byte[] data, string extra, string part, int total)
    {
        using var output = new MemoryStream();
        output.Write(Encoding.ASCII.GetBytes($"222 article\r\n=ybegin{extra} line=128 size={total} name={name}\r\n{part}"));
        int len = 0;
        foreach (byte value in data)
        {
            if (len >= 128) { output.Write("\r\n"u8); len = 0; }
            byte b = unchecked((byte)(value + 42));
            if (len == 0 && b == '.') output.WriteByte((byte)'.');
            if (b is 0 or 10 or 13 or (byte)'=') { output.WriteByte((byte)'='); len++; b = unchecked((byte)(b + 64)); }
            output.WriteByte(b);
            len++;
        }
        output.Write(Encoding.ASCII.GetBytes($"\r\n=yend size={data.Length}\r\n.\r\n"));
        return output.ToArray();
    }
}
