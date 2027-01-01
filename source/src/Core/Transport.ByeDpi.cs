using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

internal sealed partial class Transport
{
    internal static string ByeDpiBinary => Path.Combine(AppContext.BaseDirectory, "Protocols", "ciadpi.exe");

    internal static async Task VerifyByeDpiBinary(string executable, CancellationToken token)
    {
        await using var file = File.OpenRead(executable);
        var hash = Convert.ToHexString(await SHA256.HashDataAsync(file, token));
        if (hash != "EB53CEEEB981CC6735AC24BB1E51E725280B86630E80FDF19DDC4EE4A5B54EF4")
            throw new IOException(I18n.Diagnostic("The ByeDPI file does not match the tested version of Windows.", "4914c651f477"));
    }

    internal static async Task<Transport> OpenByeDpi(string executable, IPAddress source, CancellationToken token,
        bool splitBeforeExtensions = false)
    {
        await VerifyByeDpiBinary(executable, token);

        OfflineTestGuard.RequireLive();
        var reservation = new TcpListener(IPAddress.Loopback, 0);
        reservation.Start();
        int port = ((IPEndPoint)reservation.LocalEndpoint).Port;
        reservation.Stop();
        var info = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var argument in new[] { "--ip", "127.0.0.1", "--port", port.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "--conn-ip", source.ToString(), "--no-domain", "--no-udp", "--tlsrec", splitBeforeExtensions ? "32" : "1+s" })
            info.ArgumentList.Add(argument);
        token.ThrowIfCancellationRequested();
        var process = ManagedHelperProcess.Start(info, "ByeDPI could not be started.");
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            while (!process.HasExited)
            {
                try
                {
                    await using var stream = await Dial(IPAddress.Loopback, port, timeout.Token);
                    await AuthenticateSocks(stream, new byte[2], null, timeout.Token);
                    if (process.HasExited) break;
                    var proxy = new Uri($"socks5://127.0.0.1:{port}");
                    return new Transport(Http(proxy, numericProxy: IPAddress.Loopback), process, proxy, IPAddress.Loopback);
                }
                catch (Exception error) when (error is SocketException or IOException)
                {
                    await Task.Delay(75, timeout.Token);
                }
            }
            throw new IOException($"{I18n.Diagnostic("ByeDPI was terminated before the launch of the local proxy (", "c5a886aa5152")}{process.ExitCode}).");
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            Stop(process);
            throw new IOException(I18n.Diagnostic("ByeDPI did not open the local proxy in time.", "70f08956c22d"));
        }
        catch
        {
            Stop(process);
            throw;
        }
    }

    internal Task<IPAddress[]> ResolveOnWindowsAdapter(string host, CancellationToken token) =>
        (windowsVpn ?? throw new InvalidOperationException(I18n.Diagnostic("Windows adapter is missing.", "46cd6f9a18b9"))).Resolve(host, token);
}
