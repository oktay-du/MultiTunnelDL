using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record AppRoute(string Id, string Name, string Executable, string ProfileId, int Port, bool LaunchAtStartup,
    bool UseRemoteSocksDns = false);
public sealed record AppView(AppRoute Route, string Profile, string Status, double BytesPerSecond, long Bytes);

internal sealed partial class AppGateway : IAsyncDisposable
{
    private readonly TcpListener? listener;
    private readonly CancellationTokenSource lifetime;
    private readonly Func<string, int, CancellationToken, Task<Stream>> forward;
    private readonly Func<string, int, CancellationToken, Task<Transport.IProxyDatagrams>> forwardUdp;
    private readonly Func<bool> udpAvailable;
    private readonly NetworkCredential? socksCredential;
    private readonly Task loop = Task.CompletedTask;
    private readonly HashSet<GatewaySession> sessions = [];
    private readonly object shutdownGate = new();
    private Task? shutdown;
    private long bytes;
    private int connected;
    private string? issue;
    private long measuredBytes;
    private long measuredAt = Stopwatch.GetTimestamp();
    private double speed;
    public int Port => ((IPEndPoint)(listener?.LocalEndpoint ?? throw new InvalidOperationException(I18n.Diagnostic("No local listener.", "565d8d006543")))).Port;

    public AppGateway(int port, Func<string, int, CancellationToken, Task<Stream>> forward,
        Func<string, int, CancellationToken, Task<Transport.IProxyDatagrams>> forwardUdp,
        Func<bool> udpAvailable, CancellationToken owner, NetworkCredential? socksCredential = null)
        : this(forward, forwardUdp, udpAvailable, owner, socksCredential)
    {
        OfflineTestGuard.RequireLive();
        listener = new TcpListener(IPAddress.Loopback, port);
        listener.Server.ExclusiveAddressUse = true;
        try { listener.Start(32); }
        catch { listener.Stop(); lifetime.Dispose(); throw; }
        loop = Listen(listener);
    }

    internal AppGateway(Func<string, int, CancellationToken, Task<Stream>> forward,
        Func<string, int, CancellationToken, Task<Transport.IProxyDatagrams>> forwardUdp,
        Func<bool> udpAvailable, CancellationToken owner, NetworkCredential? socksCredential = null)
    {
        this.forward = forward;
        this.forwardUdp = forwardUdp;
        this.udpAvailable = udpAvailable;
        this.socksCredential = socksCredential;
        lifetime = CancellationTokenSource.CreateLinkedTokenSource(owner);
    }

    public (string Status, long Bytes, double Speed) View()
    {
        var count = Volatile.Read(ref connected);
        var current = Interlocked.Read(ref bytes);
        var now = Stopwatch.GetTimestamp();
        var seconds = Stopwatch.GetElapsedTime(measuredAt, now).TotalSeconds;
        if (seconds >= 1)
        {
            speed = (current - measuredBytes) / seconds;
            measuredBytes = current;
            measuredAt = now;
        }
        return (count > 0 ? "Related" : Volatile.Read(ref issue) ?? "Proxy is ready", current, speed);
    }

    private async Task Listen(TcpListener listener)
    {
        List<Task> clients = [];
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                clients.RemoveAll(task => task.IsCompleted);
                if (clients.Count >= 64)
                {
                    await Task.WhenAny(clients).WaitAsync(lifetime.Token);
                    continue;
                }
                var socket = await listener.AcceptTcpClientAsync(lifetime.Token);
                clients.Add(TrackClient(socket));
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (SocketException) when (lifetime.IsCancellationRequested) { }
        catch (ObjectDisposedException) when (lifetime.IsCancellationRequested) { }
        finally { await Task.WhenAll(clients); }
    }

    internal void CloseConnections() => RevokeConnections();

    private GatewaySession[] RevokeConnections()
    {
        GatewaySession[] current;
        lock (sessions)
        {
            current = sessions.ToArray();
            foreach (var session in current)
                session.Closing ??= session.TokenSource.CancelAsync();
        }
        foreach (var session in current) session.CloseLocal();
        return current;
    }

    private async Task TrackClient(TcpClient socket)
    {
        using (socket) await Track(socket.GetStream());
    }

    internal async Task Track(Stream local)
    {
        GatewaySession? session;
        lock (sessions)
        {
            session = lifetime.IsCancellationRequested ? null : new(local, CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token));
            if (session is not null) sessions.Add(session);
        }
        if (session is null)
        {
            local.Dispose();
            return;
        }

        try { await Handle(session, session.TokenSource.Token); }
        finally
        {
            try
            {
                session.CloseLocal();
                Task? closing;
                lock (sessions)
                {
                    sessions.Remove(session);
                    closing = session.Closing;
                }
                if (closing is not null) await closing;
            }
            finally
            {
                session.TokenSource.Dispose();
                session.Finished.TrySetResult();
            }
        }
    }

    private sealed class GatewaySession(Stream local, CancellationTokenSource tokenSource)
    {
        private int localClosed;
        public Stream Local { get; } = local;
        public CancellationTokenSource TokenSource { get; } = tokenSource;
        public TaskCompletionSource Finished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task? Closing { get; set; }

        public void CloseLocal()
        {
            if (Interlocked.Exchange(ref localClosed, 1) != 0) return;
            try { Local.Dispose(); }
            catch (Exception error) when (error is IOException or SocketException or ObjectDisposedException) { }
        }
    }

    private async Task Handle(GatewaySession session, CancellationToken sessionToken)
    {
        Stream local = session.Local;
        {
            bool opened = false;
            try
            {
                using var initial = CancellationTokenSource.CreateLinkedTokenSource(sessionToken);
                initial.CancelAfter(TimeSpan.FromSeconds(20));
                var prefix = new byte[1];
                await local.ReadExactlyAsync(prefix, initial.Token);
                if (prefix[0] == 5)
                {
                    opened = true;
                    Interlocked.Increment(ref connected);
                    await HandleSocks(session, initial.Token, sessionToken);
                    return;
                }
                if (socksCredential is not null) return;
                var header = await ReadHeader(local, prefix[0], initial.Token);
                var rows = header.Split("\r\n", StringSplitOptions.None);
                var request = rows[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (request.Length != 3 || request[2] is not ("HTTP/1.1" or "HTTP/1.0"))
                    throw new IOException(I18n.Diagnostic("An invalid HTTP proxy request.", "8a475a703588"));
                bool connect = request[0] == "CONNECT";
                Uri destination = connect ? Engine.WebUrl("http://" + request[1]) : Engine.WebUrl(request[1]);
                if (connect && (destination.AbsolutePath != "/" || destination.Query.Length > 0 || destination.Fragment.Length > 0) ||
                    !connect && (destination.Scheme != "http" || request[0] is not ("GET" or "HEAD" or "POST" or "PUT" or "PATCH" or "DELETE" or "OPTIONS")))
                    throw new IOException(I18n.Diagnostic("The local proxy supports HTTP and HTTPS via CONNECT.", "e85e21fb041d"));
                initial.Token.ThrowIfCancellationRequested();
                var upstream = await OpenBeforeDeadline(forward(destination.IdnHost, destination.Port, initial.Token), initial.Token);
                Interlocked.Increment(ref connected);
                opened = true;
                Volatile.Write(ref issue, null);
                await RelayTcp(session, upstream, sessionToken, async () =>
                {
                    if (connect)
                    {
                        await local.WriteAsync("HTTP/1.1 200 Connection Established\r\n\r\n"u8.ToArray(), initial.Token);
                        return;
                    }

                    var payload = new StringBuilder($"{request[0]} {destination.PathAndQuery} HTTP/1.1\r\n");
                    payload.Append("Host: ").Append(destination.Authority).Append("\r\nConnection: close\r\n");
                    foreach (var line in rows.Skip(1).Where(line => line.Length > 0))
                    {
                        var colon = line.IndexOf(':');
                        if (colon <= 0) throw new IOException(I18n.Diagnostic("Invalid HTTP header.", "b244d4cd6ea2"));
                        var key = line[..colon].ToLowerInvariant();
                        if (key is not ("host" or "connection" or "proxy-connection" or "proxy-authorization" or "upgrade"))
                            payload.Append(line).Append("\r\n");
                    }
                    payload.Append("\r\n");
                    await upstream.WriteAsync(Encoding.Latin1.GetBytes(payload.ToString()), initial.Token);
                });
            }
            catch (Exception error) when (error is IOException or SocketException or OperationCanceledException or
                FormatException or HttpRequestException or System.Security.Authentication.AuthenticationException or ObjectDisposedException)
            {
                if (!opened && !sessionToken.IsCancellationRequested)
                {
                    Volatile.Write(ref issue, "Route not reachable");
                    try { await local.WriteAsync("HTTP/1.1 502 Bad Gateway\r\nConnection: close\r\nContent-Length: 0\r\n\r\n"u8.ToArray(), sessionToken); }
                    catch (Exception replyError) when (replyError is IOException or OperationCanceledException or ObjectDisposedException) { }
                }
            }
            finally { if (opened) Interlocked.Decrement(ref connected); }
        }
    }

    private static async Task<T> OpenBeforeDeadline<T>(Task<T> pending, CancellationToken token) where T : IDisposable
    {
        try
        {
            var resource = await pending.WaitAsync(token);
            token.ThrowIfCancellationRequested();
            return resource;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            _ = DisposeLateOpen(pending);
            throw;
        }
    }

    private static async Task DisposeLateOpen<T>(Task<T> pending) where T : IDisposable
    {
        try { (await pending).Dispose(); }
        catch (Exception error) { Debug.WriteLine(error); }
    }

    private async Task RelayTcp(GatewaySession session, Stream upstream, CancellationToken token, Func<Task> acknowledge)
    {
        using var pair = CancellationTokenSource.CreateLinkedTokenSource(token);
        Task up = Task.CompletedTask, down = Task.CompletedTask;
        try
        {
            token.ThrowIfCancellationRequested();
            await acknowledge();
            up = Copy(session.Local, upstream, false, pair.Token);
            down = Copy(upstream, session.Local, true, pair.Token);
            await Task.WhenAny(up, down).WaitAsync(token);
        }
        finally
        {
            var closing = pair.CancelAsync();
            try { upstream.Dispose(); }
            finally
            {
                session.CloseLocal();
                await Task.WhenAll(up, down, closing);
            }
        }
    }

    private async Task Copy(Stream source, Stream target, bool measure, CancellationToken token)
    {
        var buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(32768);
        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                var count = await source.ReadAsync(buffer.AsMemory(0, 32768), token);
                if (count == 0) return;
                token.ThrowIfCancellationRequested();
                await target.WriteAsync(buffer.AsMemory(0, count), token);
                if (measure) Interlocked.Add(ref bytes, count);
            }
        }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(buffer); }
    }

    internal static async Task<string> ReadHeader(Stream stream, byte first, CancellationToken token)
    {
        var bytes = new byte[16384];
        bytes[0] = first;
        int end = 1;
        do
        {
            if (end == bytes.Length) throw new IOException(I18n.Diagnostic("HTTP header is too long.", "41ccffc9f517"));
            await stream.ReadExactlyAsync(bytes.AsMemory(end++, 1), token);
        } while (end < 4 || !bytes.AsSpan(end - 4, 4).SequenceEqual("\r\n\r\n"u8));
        return Encoding.Latin1.GetString(bytes, 0, end);
    }

    public ValueTask DisposeAsync()
    {
        lock (shutdownGate)
        {
            if (shutdown is not null) return new(shutdown);
            var cancellation = lifetime.CancelAsync();
            listener?.Stop();
            shutdown = FinishShutdown(cancellation, RevokeConnections());
            return new(shutdown);
        }
    }

    private async Task FinishShutdown(Task cancellation, GatewaySession[] closing)
    {
        try { await Task.WhenAll([cancellation, loop, .. closing.Select(session => session.Finished.Task)]); }
        finally { lifetime.Dispose(); }
    }
}
