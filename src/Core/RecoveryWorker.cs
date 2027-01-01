using System.Diagnostics;
using System.Net;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public static class RecoveryWorker
{
    internal sealed record Request(Profile Profile, string Core, string Adapter, Dictionary<string, string> Endpoints, bool ByeDpi = false,
        bool AppBootstrap = false, string DnsAddress = "1.1.1.1", string DnsName = "");
    internal sealed record Reply(int Port, string? Password, string? Error = null);

    public static async Task<int> Run(TextReader input, TextWriter output, CancellationToken token)
    {
        using var startup = CancellationTokenSource.CreateLinkedTokenSource(token);
        startup.CancelAfter(TimeSpan.FromSeconds(14));
        try
        {
            var line = await input.ReadLineAsync(startup.Token);
            if (line is not { Length: > 0 and <= 1024 * 1024 })
                throw new FormatException(I18n.Diagnostic("Invalid start order.", "bc86b6699d1a"));
            var request = JsonSerializer.Deserialize<Request>(line, Storage.Json) ?? throw new FormatException(I18n.Diagnostic("Start order is missing.", "c8f5c3066d3e"));
            if (!(request.AppBootstrap ? Transport.CanBootstrapAppVpn(request.Profile) : Transport.CanRecover(request.Profile)) ||
                !Engine.IsLauncherProtocol(request.Profile))
                throw new FormatException(I18n.Diagnostic("This profile is not a supported encrypted launch tunnel.", "56a03ee9ec63"));
            using var tunnel = request.AppBootstrap
                ? await Transport.OpenAppBootstrap(request.Profile, request.Core, request.Adapter, request.Endpoints,
                    request.DnsAddress, request.DnsName, token, startup.Token)
                : await Transport.OpenRecovery(request.Profile, request.Core, request.Adapter,
                    request.Endpoints, token, startup.Token, request.ByeDpi);
            var (port, password) = tunnel.RecoveryPort();
            await Send(new(port, password));
            // Parent holds stdin open only while it owns this authenticated loopback proxy.
            _ = await input.ReadAsync(new char[1], token);
            return 0;
        }
        catch (Exception error) when (error is IOException or FormatException or JsonException or
            System.Net.Sockets.SocketException or System.ComponentModel.Win32Exception or HttpRequestException or
            OperationCanceledException or InvalidOperationException)
        {
            if (!token.IsCancellationRequested) await Send(new(0, null, error is IOException or FormatException ?
                error.Message : "The bound launch tunnel could not be opened."));
            return 1;
        }

        async Task Send(Reply reply)
        {
            await output.WriteLineAsync(JsonSerializer.Serialize(reply, Storage.Json));
            await output.FlushAsync();
        }
    }
}

internal sealed partial class Transport
{
    internal (int Port, string Password) RecoveryPort() =>
        proxyIp is not null && IPAddress.IsLoopback(proxyIp) && proxy?.Scheme == "http" && credential?.UserName == "dna"
            ? (proxy.Port, credential.Password) : throw new IOException(I18n.Diagnostic("The launch tunnel did not report a valid local proxy.", "e1ef353cb56b"));

    internal static async Task<Transport> OpenRecoveryWorker(Profile profile, string core, string adapter,
        Dictionary<string, string> endpoints, CancellationToken start, bool byeDpi = false,
        bool appBootstrap = false, string dnsAddress = "1.1.1.1", string dnsName = "")
    {
        var executable = Path.Combine(AppContext.BaseDirectory, "multitunneldl-recovery.exe");
        if (!File.Exists(executable)) throw new IOException("multitunneldl-recovery.exe is missing in the Windows package.");
        var info = new ProcessStartInfo(executable)
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            UseShellExecute = false, CreateNoWindow = true
        };
        var worker = ManagedHelperProcess.Start(info, "Connection fixer could not be started.");
        worker.ErrorDataReceived += (_, _) => { };
        worker.BeginErrorReadLine();
        try
        {
            string request = JsonSerializer.Serialize(new RecoveryWorker.Request(profile, core, adapter, endpoints, byeDpi,
                appBootstrap, dnsAddress, dnsName), Storage.Json);
            await worker.StandardInput.WriteLineAsync(request.AsMemory(), start);
            await worker.StandardInput.FlushAsync(start);
            var line = await worker.StandardOutput.ReadLineAsync(start);
            if (line is not { Length: > 0 and <= 4096 })
                throw new IOException(I18n.Diagnostic("The connection fixer did not report a local tunnel.", "c4cae7a70a5c"));
            var reply = JsonSerializer.Deserialize<RecoveryWorker.Reply>(line, Storage.Json);
            if (reply is null || reply.Error is not null || reply.Port is < 1 or > 65535 || reply.Password is not { Length: 48 })
                throw new IOException(reply?.Error ?? I18n.Diagnostic("The local connection of the connection fixer is invalid.", "c167cb4a8e06"));
            var uri = new Uri($"http://127.0.0.1:{reply.Port}");
            var login = new NetworkCredential("dna", reply.Password);
            return new Transport(Http(uri, login, IPAddress.Loopback), worker, uri, IPAddress.Loopback, login)
                { AppBootstrapAdapter = appBootstrap ? adapter : null, nativeDatagramStream = appBootstrap && NativeDatagramsAllowed(profile) };
        }
        catch { Stop(worker); throw; }
    }
}
