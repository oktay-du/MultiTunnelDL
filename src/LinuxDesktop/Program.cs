using MultiTunnelDL.Core;
using System.Diagnostics;
using System.Net;
using System.Text.Json;

// Private child of the GTK window. A single transfer gets a private pipe, not a listening port.
// URLs never appear in process arguments, error output or a history file.
return await Transfer.Run();

internal sealed record Request(string Url, string Folder, string Route, string? Proxy, int Limit, int Connections);

internal static class Transfer
{
    static readonly CancellationTokenSource Stop = new();
    static readonly ManualResetEventSlim Active = new(true);
    static readonly object Output = new();

    static void Send(object value)
    {
        lock (Output) Console.WriteLine(JsonSerializer.Serialize(value, Storage.Json));
    }

    static void Listen()
    {
        try
        {
            while (Console.ReadLine() is string command)
            {
                if (command == "pause") Active.Reset();
                else if (command == "resume") Active.Set();
                else break;
            }
        }
        finally { Stop.Cancel(); }
    }

    static HttpClient Connect(Request job)
    {
        if (job.Route == "direct" && string.IsNullOrEmpty(job.Proxy)) return Transport.Http();
        if (job.Route != "proxy" || !Uri.TryCreate(job.Proxy, UriKind.Absolute, out var proxy) ||
            proxy.Scheme is not ("http" or "socks5") || proxy.Port is < 1 or > 65535 ||
            proxy.AbsolutePath is not ("" or "/") || proxy.UserInfo != "" || proxy.Fragment != "" ||
            proxy.Query != "" || !IPAddress.TryParse(proxy.IdnHost, out var address))
            throw new FormatException();
        // The shared handler rejects a socket to any endpoint other than this explicit proxy.
        return Transport.Http(proxy, numericProxy: address);
    }

    internal static async Task<int> Run()
    {
        if (!OperatingSystem.IsLinux() || !Console.IsInputRedirected) return 2;
        try
        {
            var raw = Console.ReadLine();
            if (raw is null || raw.Length > 65536) throw new FormatException();
            var job = JsonSerializer.Deserialize<Request>(raw, Storage.Json) ?? throw new FormatException();
            if (string.IsNullOrWhiteSpace(job.Url) || job.Url.Length > 8192 ||
                !Path.IsPathFullyQualified(job.Folder) || job.Limit is < 0 or > 1000000 ||
                job.Connections is < 1 or > 8) throw new FormatException();
            var uri = Engine.WebUrl(job.Url);
            using var http = Connect(job);
            using var pacer = new DownloadPacer();
            pacer.Set(job.Limit);
            Directory.CreateDirectory(job.Folder);
            _ = Task.Run(Listen);
            await Download(job, uri, http, pacer, Stop.Token);
            return 0;
        }
        catch (OperationCanceledException) { Send(new { state = Stop.IsCancellationRequested ? "cancelled" : "timeout" }); }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            string reason = e switch
            {
                FormatException or JsonException or ArgumentException => "invalid",
                UnauthorizedAccessException => "folder",
                HttpRequestException => "network",
                _ => "failed"
            };
            Send(new { state = reason, status = (int?) (e as HttpRequestException)?.StatusCode });
        }
        return 1;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    static async Task Download(Request job, Uri uri, HttpClient http, DownloadPacer pacer, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(45000);
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.AcceptEncoding.ParseAdd("identity");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        timeout.CancelAfter(Timeout.Infinite);
        if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentRange != null ||
            response.Content.Headers.ContentEncoding.Count != 0)
            throw new HttpRequestException("Invalid download response", null, response.StatusCode);
        var final = response.RequestMessage?.RequestUri ?? uri;
        var headers = response.Content.Headers;
        string name = headers.ContentDisposition?.FileNameStar ?? headers.ContentDisposition?.FileName?.Trim('"')
            ?? Uri.UnescapeDataString(final.Segments.LastOrDefault() ?? "");
        name = Engine.SanitizeFileName(new string(name.Where(c => !char.IsControl(c) && c != '\\' &&
            char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format).ToArray()).TrimStart('.'));
        if (name.StartsWith('-') || name.EndsWith(".desktop", StringComparison.OrdinalIgnoreCase)) name = "download-" + name + ".bin";
        while (System.Text.Encoding.UTF8.GetByteCount(name) > 235) name = name[..^1];
        long? total = headers.ContentLength;
        long latest = 0;
        var clock = Stopwatch.StartNew();
        void Progress(long count)
        {
            Active.Wait(token);
            lock (Output)
            {
                if (count < latest || clock.ElapsedMilliseconds < 120 && count != total) return;
                latest = count;
                clock.Restart();
                Send(new { state = "running", bytes = count, total });
            }
        }

        Send(new { state = "running", name, bytes = 0, total });
        // Stage in a fresh private subdirectory on the target filesystem. Never overwrite user files.
        var stage = Directory.CreateDirectory(Path.Combine(job.Folder, ".mtdl-" + Guid.NewGuid().ToString("N")), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        string temp = Path.Combine(stage.FullName, "transfer.part");
        try
        {
            bool segmented = job.Connections > 1 && total is >= 4194304 &&
                response.Headers.AcceptRanges.Contains("bytes") && response.Headers.ETag is { IsWeak:false } tag &&
                await HttpRanges.TrySave(http, final, temp, total.Value, tag, job.Connections, "",
                    pacer, Progress, token);
            if (!segmented)
            {
                latest = 0;
                using var input = await response.Content.ReadAsStreamAsync(token);
                await using var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                    65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
                var buffer = new byte[65536];
                long received = 0;
                while (true)
                {
                    Active.Wait(token);
                    timeout.CancelAfter(45000);
                    int n = await input.ReadAsync(buffer.AsMemory(0, pacer.ReadSize(buffer.Length)), timeout.Token);
                    timeout.CancelAfter(Timeout.Infinite);
                    if (n == 0) break;
                    await pacer.Pace(n, token);
                    await output.WriteAsync(buffer.AsMemory(0, n), token);
                    Progress(received += n);
                }
                if (total is long expected && expected != received) throw new IOException();
            }
            Active.Wait(token);
            var bytes = new FileInfo(temp).Length;
            for (int i = 0; i < 10000; i++)
            {
                token.ThrowIfCancellationRequested();
                string candidate = i == 0 ? name : $"{Path.GetFileNameWithoutExtension(name)} ({i}){Path.GetExtension(name)}";
                string dest = Path.Combine(job.Folder, candidate);
                try { File.Move(temp, dest, false); }
                catch (IOException) when (Path.Exists(dest)) { continue; }
                Send(new { state = "finished", name = candidate, bytes, total = bytes });
                return;
            }
            throw new IOException();
        }
        finally
        {
            File.Delete(temp);
            stage.Delete();
        }
    }
}
