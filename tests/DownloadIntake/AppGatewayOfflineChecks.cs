using System.Text;
using MultiTunnelDL.Core;

internal static class AppGatewayOfflineChecks
{
    internal static async Task Run()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var token = deadline.Token;
        var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = new TaskCompletionSource<Stream>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken openToken = default;
        await using (var gateway = Offline((host, port, ct) =>
        {
            Check(host == "pending.invalid" && port == 443, "Wrong CONNECT endpoint.");
            openToken = ct;
            opened.SetResult();
            return pending.Task;
        }))
        {
            using var local = new Wire("CONNECT pending.invalid:443 HTTP/1.1\r\n\r\n"u8.ToArray());
            var active = gateway.Track(local);
            await opened.Task.WaitAsync(token);
            gateway.CloseConnections();
            Check(local.Closed.IsCompleted, "Revocation must close the local stream before returning.");
            await active.WaitAsync(token);
            Check(openToken.IsCancellationRequested && !pending.Task.IsCompleted && local.Written.Length == 0,
                "The handler must exit while the remote open is still pending.");
            using var late = new Wire([]);
            pending.SetResult(late);
            await late.Closed.WaitAsync(token);
            Check(late.CloseCount == 1 && late.Written.Length == 0, "A late remote stream must be closed unused.");
        }
        Console.WriteLine("Revocation closed CONNECT promptly and disposed a remote stream that arrived after the handler had finished.");

        using (var httpPeer = new Wire("HTTP-DATA"u8.ToArray()))
        using (var socksPeer = new Wire("SOCKS-DATA"u8.ToArray()))
        await using (var gateway = Offline((host, port, _) => Task.FromResult<Stream>((host, port) switch
        {
            ("http.invalid", 443) => httpPeer,
            ("192.0.2.9", 443) => socksPeer,
            _ => throw new InvalidOperationException("Wrong proxy endpoint.")
        })))
        {
            using var http = new Wire("CONNECT http.invalid:443 HTTP/1.1\r\n\r\nFROM-HTTP"u8.ToArray());
            using var socks = new Wire([5, 1, 0, 5, 1, 0, 1, 192, 0, 2, 9, 1, 187, .. "FROM-SOCKS"u8]);
            using var incomplete = new Wire("CON"u8.ToArray());
            var connections = new[] { gateway.Track(http), gateway.Track(socks), gateway.Track(incomplete) };
            await Task.WhenAll(httpPeer.Waiting, socksPeer.Waiting, incomplete.Waiting).WaitAsync(token);
            Check(http.Written.AsSpan().SequenceEqual("HTTP/1.1 200 Connection Established\r\n\r\nHTTP-DATA"u8) &&
                Encoding.ASCII.GetString(httpPeer.Written) == "FROM-HTTP", "HTTP CONNECT lost bytes before revocation.");
            byte[] expected = [5, 0, 5, 0, 0, 1, 127, 0, 0, 1, 0, 0, .. "SOCKS-DATA"u8];
            Check(socks.Written.AsSpan().SequenceEqual(expected) && Encoding.ASCII.GetString(socksPeer.Written) == "FROM-SOCKS",
                "SOCKS5 CONNECT lost bytes before revocation.");

            gateway.CloseConnections();
            gateway.CloseConnections();
            await Task.WhenAll(connections).WaitAsync(token);
            Check(new[] { http, socks, incomplete, httpPeer, socksPeer }.All(wire => wire.CloseCount == 1) &&
                incomplete.Written.Length == 0, "Revocation must stop both directions and close each stream once.");
        }
        Console.WriteLine("Revocation stopped HTTP and SOCKS5 transfers and an incomplete client handshake with blocked reads.");

        using (var reusable = new Wire("data"u8.ToArray()))
        await using (var gateway = Offline((_, _, _) => Task.FromResult<Stream>(reusable)))
        {
            using var first = new Wire("CO"u8.ToArray());
            var active = gateway.Track(first);
            await first.Waiting.WaitAsync(token);
            gateway.CloseConnections();
            await active.WaitAsync(token);

            using var second = new Wire("CONNECT fresh.invalid:443 HTTP/1.1\r\n\r\n"u8.ToArray());
            var following = gateway.Track(second);
            await reusable.Waiting.WaitAsync(token);
            Check(second.Written.AsSpan().EndsWith("data"u8), "Closing connections must leave the gateway available to fresh clients.");
            var stopped = gateway.DisposeAsync().AsTask();
            Check(ReferenceEquals(stopped, gateway.DisposeAsync().AsTask()), "Disposal must share a single shutdown operation.");
            await Task.WhenAll(stopped, following).WaitAsync(token);
            using var rejected = new Wire("CONNECT fresh.invalid:443 HTTP/1.1\r\n\r\n"u8.ToArray());
            await gateway.Track(rejected).WaitAsync(token);
            Check(second.CloseCount == 1 && reusable.CloseCount == 1 && rejected.CloseCount == 1 && rejected.Written.Length == 0,
                "Full shutdown must close active streams and refuse new ones.");
        }
        Console.WriteLine("A renewed session worked after soft revocation, and repeat shutdown shared the completed cleanup.");

        AppGateway Offline(Func<string, int, CancellationToken, Task<Stream>> forward) =>
            new(forward, (_, _, _) => throw new InvalidOperationException("The offline fixture never opens a UDP socket."),
                () => false, token);
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class Wire(byte[] input) : Stream
    {
        private readonly MemoryStream output = new();
        private readonly TaskCompletionSource waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int position;
        private int closeCount;

        internal int CloseCount => Volatile.Read(ref closeCount);
        internal Task Waiting => waiting.Task;
        internal Task Closed => closed.Task;
        internal byte[] Written { get { lock (output) return output.ToArray(); } }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int count = Math.Min(buffer.Length, input.Length - position);
            if (count > 0)
            {
                input.AsMemory(position, count).CopyTo(buffer);
                position += count;
                return count;
            }
            waiting.TrySetResult();
            // Model an underlying read that only returns when its handle is closed.
            await closed.Task;
            return 0;
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (output)
            {
                ObjectDisposedException.ThrowIf(closed.Task.IsCompleted, this);
                output.Write(buffer.Span);
            }
            return ValueTask.CompletedTask;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Interlocked.Increment(ref closeCount);
                closed.TrySetResult();
                output.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
