using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using MultiTunnelDL.Core;

internal static partial class LocalTaskApiChecks
{
    private sealed record ApiRequestProbe(int? Status, string Phase, string? ErrorCode, double ElapsedMs);

    internal static async Task<int> RunLoopback(string directory)
    {
        Storage.Save(new State
        {
            TorrentTrackerDefaultsSeeded = true,
            TorrentTrackerExtraSourcesSeeded = true,
            ProbeScheduleMigrated = true,
            Settings = new() { ProbeIntervalMinutes = 0, SpeedProbeIntervalMinutes = 0, TorrentDhtMaintenance = false }
        });
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var credentialFile = Path.Combine(directory, "api-fixture-token");
        await File.WriteAllTextAsync(credentialFile, token);
        using var reserve = new TcpListener(IPAddress.Loopback, 0);
        reserve.Start(1);
        int port = ((IPEndPoint)reserve.LocalEndpoint).Port;
        reserve.Stop();

        var cli = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "multitunneldl-api.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
            WorkingDirectory = AppContext.BaseDirectory,
            ArgumentList = { port.ToString(System.Globalization.CultureInfo.InvariantCulture), credentialFile }
        };
        cli.Environment["MULTITUNNELDL_DATA"] = directory;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        using var process = new Process { StartInfo = cli };
        var stage = "start";
        bool started = false;
        ApiRequestProbe? unauthenticated = null, authenticated = null;
        long startedAt = Stopwatch.GetTimestamp();
        double? readinessMs = null;
        string? errorCode = null;
        try
        {
            started = process.Start();
            if (!started) throw new IOException();
            stage = "ready";
            using var readiness = JsonDocument.Parse(await process.StandardOutput.ReadLineAsync(deadline.Token) ?? "{}");
            if (!readiness.RootElement.TryGetProperty("ok", out var ready) || !ready.GetBoolean() ||
                !readiness.RootElement.TryGetProperty("result", out var details) ||
                !details.TryGetProperty("address", out var address) ||
                !Uri.TryCreate(address.GetString(), UriKind.Absolute, out var bound) ||
                !bound.Equals(new Uri($"http://127.0.0.1:{port}/")))
                throw new IOException("The test API did not announce the selected loopback address.");
            readinessMs = Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds;
            var endpoint = new Uri(bound, "api/v1/tasks");
            using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false });

            stage = "unauthorized";
            unauthenticated = await Probe(client, endpoint, null);
            stage = "authenticated";
            authenticated = await Probe(client, endpoint, token);
            if (unauthenticated.ErrorCode is not null) stage = "unauthorized";
            else if (authenticated.ErrorCode is null) stage = "finished";
            errorCode = unauthenticated.ErrorCode ?? authenticated.ErrorCode;
        }
        catch (OperationCanceledException) { errorCode = "timeout"; }
        catch (Exception error) when (error is IOException or InvalidOperationException or HttpRequestException or
            JsonException or System.ComponentModel.Win32Exception)
        { errorCode = "probe_failed"; }
        finally
        {
            if (started && !process.HasExited)
            {
                try { process.Kill(); }
                catch (InvalidOperationException) when (process.HasExited) { }
                using var exitDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                try { await process.WaitForExitAsync(exitDeadline.Token); }
                catch (OperationCanceledException) when (exitDeadline.IsCancellationRequested) { errorCode ??= "fixture_exit_timeout"; }
            }
        }

        bool ok = stage == "finished" && errorCode is null;
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            ok, stage, rejected = unauthenticated?.Status, authorized = authenticated?.Status, errorCode,
            readinessMs, unauthenticated, authenticated
        }, Storage.Json));
        return ok ? 0 : 1;
    }

    private static async Task<ApiRequestProbe> Probe(HttpClient client, Uri endpoint, string? token)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        long started = Stopwatch.GetTimestamp();
        var phase = "response-headers";
        int? status = null;
        string? errorCode = null;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
            if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var reply = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            status = (int)reply.StatusCode;
            if (token is null)
            {
                phase = "bearer-challenge";
                if (reply.StatusCode != HttpStatusCode.Unauthorized || !reply.Headers.WwwAuthenticate.Any(challenge => challenge.Scheme == "Bearer"))
                    errorCode = "missing_bearer_challenge";
            }
            else
            {
                phase = "response-body";
                if (reply.StatusCode != HttpStatusCode.OK || await reply.Content.ReadAsStringAsync(limit.Token) != "[]")
                    errorCode = "unexpected_queue_response";
            }
            if (errorCode is null) phase = "finished";
        }
        catch (OperationCanceledException) when (limit.IsCancellationRequested) { errorCode = "timeout"; }
        catch (Exception error) when (error is IOException or HttpRequestException) { errorCode = "http_error"; }
        return new(status, phase, errorCode, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
    }
}
