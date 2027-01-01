using System.Collections.Concurrent;
using System.Net;
using System.Text;

internal sealed class OfflineHttpScript : IDisposable
{
    private readonly ConcurrentDictionary<int, (string Request, string Status, string Body)> pending = new();
    private readonly ConcurrentQueue<(string Expected, MemoryStream Captured)> requests = new();
    private int unexpected;

    internal void Expect(int port, string request, string body, string status = "200 OK")
    {
        if (!pending.TryAdd(port, (request, status, body)))
            throw new InvalidOperationException("The previous HTTP fixture response was not used.");
    }

    internal ValueTask<Stream> Connect(IPEndPoint endpoint, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!endpoint.Address.Equals(IPAddress.Loopback) || !pending.TryRemove(endpoint.Port, out var response))
        {
            Interlocked.Increment(ref unexpected);
            throw new InvalidOperationException("Unplanned in-memory HTTP request.");
        }
        byte[] body = Encoding.UTF8.GetBytes(response.Body);
        byte[] reply = [.. Encoding.ASCII.GetBytes($"HTTP/1.1 {response.Status}\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n"), .. body];
        var captured = new MemoryStream();
        requests.Enqueue((response.Request, captured));
        return ValueTask.FromResult<Stream>(new FeatureBatchChecks.DuplexFixture(
            new MemoryStream(reply, writable: false), captured, ownsInput: true));
    }

    internal void Verify()
    {
        if (unexpected != 0 || !pending.IsEmpty)
            throw new InvalidOperationException("The workflow sent an unplanned HTTP request or skipped a scripted response.");
        while (requests.TryDequeue(out var exchange))
        {
            using var captured = exchange.Captured;
            var request = Encoding.ASCII.GetString(captured.ToArray());
            if (!request.StartsWith(exchange.Expected + "\r\n", StringComparison.Ordinal))
                throw new InvalidOperationException("The in-memory HTTP server received an unexpected request.");
        }
    }

    public void Dispose()
    {
        while (requests.TryDequeue(out var exchange)) exchange.Captured.Dispose();
    }
}
