using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record TorShareInput(string? JobId, string? RelativeFile = null, int Minutes = 15, string? ExpectedRevision = null);
public sealed record TorSharePreview(string JobId, string FileName, string? RelativeFile, long Size, DateTimeOffset ModifiedAt,
    int Minutes, string Revision)
{
    public string? UpstreamRouteId { get; init; }
    public string? UpstreamRouteLabel { get; init; }
}
public sealed class TorSharePreviewChangedException() : IOException(I18n.Diagnostic("File, duration or Tor access deviate from the share preview.", "bf3f00988e47"));
public sealed record TorShareStatus(string State, string? JobId = null, string? FileName = null, long? Size = null,
    string? Url = null, DateTimeOffset? ExpiresAt = null, int Downloads = 0, long SentBytes = 0, string? Detail = null,
    DateTimeOffset? PublishedAt = null, int ActiveTransfers = 0, int CompletedRanges = 0, string? EndReason = null, string? Revision = null)
{
    public string? RunId { get; init; }
    public DateTimeOffset? StartedAt { get; init; }
    public DateTimeOffset? FinishedAt { get; init; }
    public long? CompletedPayloadBytes { get; init; }
    public long? InterruptedPayloadBytes { get; init; }
    public int? InterruptedTransfers { get; init; }
    public string? UpstreamRouteId { get; init; }
    public string? UpstreamRouteLabel { get; init; }
    public string? ObservedUnderlay { get; init; }
    public TorShareCoverage? Coverage { get; init; }
}

public sealed record TorShareCoverage(long DistinctBytes, int Intervals, bool FullyCovered, bool LowerBound);

internal sealed class TorShareSession
{
    private readonly object gate = new();
    private readonly FileStream file;
    private readonly CancellationTokenSource stop;
    private readonly string path = "/download/" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));
    private readonly string entityTag = "\"" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)) + "\"";
    private readonly CancellationTokenSource expiry = new();
    private readonly CancellationToken lifetime;
    private readonly TimeSpan duration;
    private readonly CoverageCounter coverage = new();
    private bool manuallyStopped;
    private TorShareStatus status;

    internal readonly record struct ByteSelection(long Offset, long Length, bool Partial = false, bool Unsatisfiable = false);

    internal sealed class CoverageCounter
    {
        private const int MaximumIntervals = 128;
        private readonly List<(long Start, long End)> intervals = [];
        private bool lowerBound;

        public TorShareCoverage Add(long offset, long count, long size)
        {
            if (count == 0) return Describe(size);
            long end = offset + count;
            int position = 0;
            while (position < intervals.Count && intervals[position].End < offset) position++;
            int merged = position;
            while (merged < intervals.Count && intervals[merged].Start <= end)
            {
                var existing = intervals[merged++];
                offset = Math.Min(offset, existing.Start);
                end = Math.Max(end, existing.End);
            }
            if (merged == position && intervals.Count == MaximumIntervals) lowerBound = true;
            else
            {
                intervals.RemoveRange(position, merged - position);
                intervals.Insert(position, (offset, end));
            }
            return Describe(size);
        }

        public TorShareCoverage Describe(long size)
        {
            long distinct = intervals.Sum(interval => interval.End - interval.Start);
            bool full = distinct == size;
            if (full) lowerBound = false;
            return new(distinct, intervals.Count, full, lowerBound);
        }
    }
    private sealed class ShareEndedException(string reason, string message) : IOException(message)
    {
        public string Reason { get; } = reason;
    }

    internal TorShareSession(TorSharePreview preview, FileStream opened, CancellationToken lifetime, string? observedUnderlay = null)
    {
        file = opened;
        this.lifetime = lifetime;
        duration = TimeSpan.FromMinutes(preview.Minutes);
        stop = CancellationTokenSource.CreateLinkedTokenSource(lifetime, expiry.Token);
        status = new("starting", preview.JobId, preview.FileName, preview.Size, Revision: preview.Revision)
        {
            RunId = Guid.NewGuid().ToString("N"), StartedAt = DateTimeOffset.UtcNow,
            CompletedPayloadBytes = 0, InterruptedPayloadBytes = 0, InterruptedTransfers = 0,
            Coverage = new(0, 0, false, false),
            UpstreamRouteId = preview.UpstreamRouteId, UpstreamRouteLabel = preview.UpstreamRouteLabel, ObservedUnderlay = observedUnderlay
        };
    }

    internal Task Work { get; private set; } = Task.CompletedTask;

    internal TorShareStatus View()
    {
        lock (gate) return status;
    }

    internal void Start(string endpoint, string cookie, Func<bool> protectedRoute, Action<TorShareStatus> completed)
    {
        Work = Task.Run(async () =>
        {
            await Run(endpoint, cookie, protectedRoute);
            completed(View());
        });
    }

    internal void Stop()
    {
        lock (gate)
        {
            if (status.State is not ("starting" or "publishing" or "active")) return;
            if (expiry.IsCancellationRequested) return;
            manuallyStopped = true;
            expiry.CancelAfter(Timeout.InfiniteTimeSpan);
            status = status with { State = "stopping", Url = null };
            stop.Cancel();
        }
    }

    private async Task Run(string endpoint, string cookie, Func<bool> protectedRoute)
    {
        string? failure = null, reason = null;
        OfflineTestGuard.RequireLive();
        var listener = new TcpListener(IPAddress.Loopback, 0);
        var token = stop.Token;
        TorControlSession? control = null;
        Task[] workers = [];
        try
        {
            token.ThrowIfCancellationRequested();
            if (!protectedRoute()) throw RouteLost();
            using var setup = CancellationTokenSource.CreateLinkedTokenSource(token);
            setup.CancelAfter(TimeSpan.FromSeconds(10));
            control = await TorControlSession.Open(endpoint, cookie, setup.Token);
            listener.Start(backlog: 4);
            string id = await control.Publish(((IPEndPoint)listener.LocalEndpoint).Port, setup.Token);
            string host = id + ".onion";
            lock (gate)
            {
                token.ThrowIfCancellationRequested();
                status = status with { State = "publishing" };
            }
            var publication = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var witness = control.Watch(id, () =>
            {
                if (!protectedRoute()) return;
                lock (gate)
                {
                    if (token.IsCancellationRequested || status.State != "publishing") return;
                    var published = DateTimeOffset.UtcNow;
                    expiry.CancelAfter(duration);
                    status = status with { State = "active", Url = "http://" + host + path, PublishedAt = published, ExpiresAt = published + duration };
                }
                publication.TrySetResult();
            }, token);
            workers = [witness, Serve(listener, host, protectedRoute, token), WaitForProtectedRoute(protectedRoute, token)];
            var ended = Task.WhenAny(workers);
            await Task.WhenAny(publication.Task, ended).WaitAsync(TimeSpan.FromSeconds(75), token);
            await await ended;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (TimeoutException)
        {
            reason = "publication-unconfirmed";
            failure = "Tor did not confirm the release within 75 seconds.";
        }
        catch (Exception error) when (error is IOException or SocketException or FormatException or InvalidOperationException or
            UnauthorizedAccessException or OperationCanceledException)
        {
            reason = error is ShareEndedException ended ? ended.Reason : "control-error";
            failure = error is IOException ? error.Message : "The protected Tor release could not be maintained.";
        }
        finally
        {
            lock (gate)
            {
                expiry.CancelAfter(Timeout.InfiniteTimeSpan);
                status = status with { State = "stopping", Url = null };
            }
            await stop.CancelAsync();
            listener.Stop();
            // A non-detached ADD_ONION service ends with its authenticated control connection.
            control?.Dispose();
            await Task.WhenAll(workers).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            await file.DisposeAsync();
            lock (gate)
            {
                var state = failure is not null ? "failed" : !manuallyStopped && expiry.IsCancellationRequested ? "expired" : "stopped";
                var end = reason ?? (manuallyStopped ? "manual-stop" : lifetime.IsCancellationRequested ? "shutdown" : state);
                status = status with { State = state, Url = null, Detail = failure, EndReason = end, FinishedAt = DateTimeOffset.UtcNow };
                stop.Dispose();
                expiry.Dispose();
            }
        }
    }

    private static async Task WaitForProtectedRoute(Func<bool> check, CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (await timer.WaitForNextTickAsync(token))
            if (!check()) throw RouteLost();
    }

    private static ShareEndedException RouteLost() =>
        new("route-lost", "The protected connection has been removed. The release has ended.");

    private async Task Serve(TcpListener listener, string host, Func<bool> protectedRoute, CancellationToken token)
    {
        List<Task> clients = [];
        using var requests = CancellationTokenSource.CreateLinkedTokenSource(token);
        try
        {
            while (!token.IsCancellationRequested)
            {
                foreach (var completed in clients.Where(client => client.IsCompleted).ToArray())
                {
                    clients.Remove(completed);
                    await completed;
                }
                if (clients.Count >= 4)
                {
                    await await Task.WhenAny(clients);
                    continue;
                }
                var connection = await listener.AcceptTcpClientAsync(token);
                clients.Add(Send(connection, host, protectedRoute, requests.Token));
            }
        }
        finally
        {
            await requests.CancelAsync();
            await Task.WhenAll(clients).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private async Task Send(TcpClient client, string host, Func<bool> protectedRoute, CancellationToken token)
    {
        using var connection = client;
        using var headerTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        headerTimeout.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            using var network = client.GetStream();
            var first = new byte[1];
            await network.ReadExactlyAsync(first, headerTimeout.Token);
            string header = await AppGateway.ReadHeader(network, first[0], headerTimeout.Token);
            bool get = AllowsRequest(header, host, path, out bool head);
            if (!get && !head)
            {
                await network.WriteAsync("HTTP/1.1 404 Not Found\r\nConnection: close\r\nContent-Length: 0\r\n\r\n"u8.ToArray(), token);
                return;
            }
            if (!protectedRoute() || View().State != "active") return;
            long length = file.Length;
            var bytes = SelectBytes(header, length, entityTag, head);
            string suffix = "\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nReferrer-Policy: no-referrer\r\n\r\n";
            string entity = FormattableString.Invariant($"Accept-Ranges: bytes\r\nETag: {entityTag}\r\nContent-Length: {bytes.Length}");
            if (bytes.Unsatisfiable)
            {
                string rejected = FormattableString.Invariant($"HTTP/1.1 416 Range Not Satisfiable\r\nConnection: close\r\nContent-Range: bytes */{length}\r\n{entity}{suffix}");
                await network.WriteAsync(Encoding.ASCII.GetBytes(rejected), headerTimeout.Token);
                return;
            }
            string name = Uri.EscapeDataString(View().FileName!);
            string replyStatus = bytes.Partial ? "206 Partial Content" : "200 OK";
            string range = bytes.Partial
                ? FormattableString.Invariant($"\r\nContent-Range: bytes {bytes.Offset}-{bytes.Offset + bytes.Length - 1}/{length}") : "";
            string response = $"HTTP/1.1 {replyStatus}\r\nConnection: close\r\nContent-Type: application/octet-stream\r\n{entity}{range}\r\n" +
                $"Content-Disposition: attachment; filename*=UTF-8''{name}{suffix}";
            await network.WriteAsync(Encoding.ASCII.GetBytes(response), headerTimeout.Token);
            if (!get) return;
            await SendPayload(network, bytes, length, token);
        }
        catch (Exception error) when (error is IOException or SocketException or OperationCanceledException or FormatException) { }
    }

    internal async Task SendPayload(Stream network, ByteSelection bytes, long length, CancellationToken token)
    {
        lock (gate) status = status with { ActiveTransfers = status.ActiveTransfers + 1 };
        long sent = 0;
        bool completed = false;
        try
        {
            using var idle = CancellationTokenSource.CreateLinkedTokenSource(token);
            byte[] buffer = new byte[65536];
            while (sent < bytes.Length)
            {
                idle.CancelAfter(TimeSpan.FromSeconds(25));
                var requested = buffer.AsMemory(0, (int)Math.Min(buffer.Length, bytes.Length - sent));
                int read = await RandomAccess.ReadAsync(file.SafeFileHandle, requested, bytes.Offset + sent, idle.Token);
                if (read == 0) throw new EndOfStreamException();
                await network.WriteAsync(buffer.AsMemory(0, read), idle.Token);
                sent += read;
                lock (gate) status = status with { SentBytes = status.SentBytes + read };
            }
            completed = true;
        }
        finally
        {
            lock (gate)
            {
                status = completed ? status with
                {
                    Downloads = status.Downloads + (bytes.Length == length ? 1 : 0),
                    CompletedRanges = status.CompletedRanges + (bytes.Length == length ? 0 : 1),
                    CompletedPayloadBytes = status.CompletedPayloadBytes + sent, ActiveTransfers = status.ActiveTransfers - 1,
                    Coverage = coverage.Add(bytes.Offset, sent, length)
                } : status with
                {
                    InterruptedTransfers = status.InterruptedTransfers + 1,
                    InterruptedPayloadBytes = status.InterruptedPayloadBytes + sent, ActiveTransfers = status.ActiveTransfers - 1
                };
            }
        }
    }

    internal static ByteSelection SelectBytes(string header, long length, string tag, bool head)
    {
        var entire = new ByteSelection(0, length);
        if (head || length == 0) return entire;
        var lines = header.Split("\r\n", StringSplitOptions.None).Skip(1).TakeWhile(line => line.Length != 0).ToArray();
        var range = HeaderFields(lines, "Range");
        if (range is not [var value] || !RangeHeaderValue.TryParse(value, out var selection) ||
            !selection.Unit.Equals("bytes", StringComparison.OrdinalIgnoreCase) || selection.Ranges.Count != 1)
            return entire;
        var condition = HeaderFields(lines, "If-Range");
        if (condition.Length != 0 && (condition is not [var match] || !string.Equals(match, tag, StringComparison.Ordinal)))
            return entire;
        var item = selection.Ranges.Single();
        if (item.From is long first)
        {
            if (first >= length) return new(0, 0, Unsatisfiable: true);
            long last = Math.Min(item.To ?? (length - 1), length - 1);
            return new(first, last - first + 1, Partial: true);
        }
        long count = Math.Min(item.To ?? 0, length);
        return count == 0 ? new(0, 0, Unsatisfiable: true) : new(length - count, count, Partial: true);
    }

    private static string[] HeaderFields(IEnumerable<string> lines, string name)
    {
        string field = name + ":";
        return lines.Where(line => line.StartsWith(field, StringComparison.OrdinalIgnoreCase))
            .Select(line => line[field.Length..].Trim()).Take(2).ToArray();
    }

    internal static bool AllowsRequest(string header, string host, string expectedPath, out bool head)
    {
        head = false;
        var lines = header.Split("\r\n", StringSplitOptions.None);
        var request = lines[0].Split(' ', StringSplitOptions.None);
        if (request is not [("GET" or "HEAD"), var target, ("HTTP/1.1" or "HTTP/1.0")] ||
            !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(target), Encoding.UTF8.GetBytes(expectedPath)))
            return false;
        var hosts = HeaderFields(lines.Skip(1).TakeWhile(line => line.Length != 0), "Host");
        if (hosts is not [var address] || !address.Equals(host, StringComparison.OrdinalIgnoreCase) &&
            !address.Equals(host + ":80", StringComparison.OrdinalIgnoreCase)) return false;
        head = request[0] == "HEAD";
        return !head;
    }
}
