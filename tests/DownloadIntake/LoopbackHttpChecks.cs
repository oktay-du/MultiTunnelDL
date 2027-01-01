using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using MultiTunnelDL.Core;

internal static class LoopbackHttpChecks
{
    private sealed record TcpCounters(ulong BytesOut, ulong BytesIn, uint BytesInFlight, uint BytesRetransmitted);
    private sealed record ProbeResult(bool Connected, bool Accepted, int ListenerPort, int? ClientPort,
        int BytesWritten, int RequestBytes, bool ExactReply, string? ErrorCode, TcpCounters? ClientTcp, TcpCounters? ServerTcp)
{
        public string ClientPhase { get; init; } = "connect";
        public string ServerPhase { get; init; } = "accept";
        public string? ServerErrorCode { get; init; }
        public int ReplyBytesWritten { get; init; }
        public int ReplyBytesRead { get; init; }
        public double ElapsedMs { get; init; }
    }

    internal static async Task<int> Run(bool ipv6 = false)
    {
        var address = ipv6 ? IPAddress.IPv6Loopback : IPAddress.Loopback;
        var host = ipv6 ? "[::1]" : "127.0.0.1";
        var tcp = await Probe(address, "local payload"u8.ToArray(), "received"u8.ToArray());
        var http = await Probe(address, Encoding.ASCII.GetBytes($"GET /health HTTP/1.1\r\nHost: {host}\r\nConnection: close\r\n\r\n"),
            "HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nOK"u8.ToArray());
        bool ok = tcp.ExactReply && http.ExactReply;
        Console.WriteLine(JsonSerializer.Serialize(new { ok, address = address.ToString(), tcp, http }, Storage.Json));
        return ok ? 0 : 1;
    }

    private static async Task<ProbeResult> Probe(IPAddress address, byte[] request, byte[] reply)
    {
        long begin = Stopwatch.GetTimestamp();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(2.5));
        using var listener = new TcpListener(address, 0);
        listener.Start(1);
        var endpoint = (IPEndPoint)listener.LocalEndpoint;
        using var client = new TcpClient(address.AddressFamily);
        bool accepted = false, connected = false, exactReply = false;
        int? clientPort = null;
        int received = 0, written = 0, replyWritten = 0, replyRead = 0;
        string clientPhase = "connect", serverPhase = "accept";
        string? errorCode = null, serverError = null;
        TcpCounters? clientTcp = null, serverTcp = null;
        await Task.WhenAll(Serve(), Query());
        return new(connected, accepted, endpoint.Port, clientPort, written, received, exactReply,
            errorCode ?? (exactReply ? null : "reply_mismatch"), clientTcp, serverTcp)
        {
            ClientPhase = clientPhase, ServerPhase = serverPhase, ServerErrorCode = serverError,
            ReplyBytesWritten = replyWritten, ReplyBytesRead = replyRead, ElapsedMs = Stopwatch.GetElapsedTime(begin).TotalMilliseconds
        };

        async Task Serve()
        {
            try
            {
                using var peer = await listener.AcceptTcpClientAsync(stop.Token);
                accepted = true;
                serverPhase = "read-request";
                try
                {
                    var stream = peer.GetStream();
                    var input = new byte[request.Length];
                    while (received < input.Length)
                    {
                        int read = await stream.ReadAsync(input.AsMemory(received), stop.Token);
                        if (read == 0) { serverError = "request_eof"; return; }
                        received += read;
                    }
                    if (!input.AsSpan().SequenceEqual(request)) { serverError = "request_mismatch"; return; }
                    serverPhase = "write-reply";
                    await stream.WriteAsync(reply, stop.Token);
                    replyWritten = reply.Length;
                    serverPhase = "finished";
                }
                finally
                {
                    serverTcp = ReadTcpCounters(peer.Client);
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { serverError = "timeout"; }
            catch (Exception error) when (error is IOException or SocketException) { serverError = "socket_error"; }
        }

        async Task Query()
        {
            try
            {
                await client.ConnectAsync(endpoint, stop.Token);
                connected = true;
                clientPort = (client.Client.LocalEndPoint as IPEndPoint)?.Port;
                var stream = client.GetStream();
                clientPhase = "write-request";
                await stream.WriteAsync(request, stop.Token);
                written = request.Length;
                clientPhase = "read-reply";
                var output = new byte[reply.Length];
                while (replyRead < output.Length)
                {
                    int read = await stream.ReadAsync(output.AsMemory(replyRead), stop.Token);
                    if (read == 0) { errorCode = "reply_eof"; return; }
                    replyRead += read;
                }
                exactReply = output.AsSpan().SequenceEqual(reply);
                clientPhase = exactReply ? "finished" : "verify-reply";
            }
            catch (OperationCanceledException) { errorCode = "timeout"; }
            catch (Exception error) when (error is IOException or SocketException) { errorCode = "socket_error"; }
            finally
            {
                if (connected) clientTcp = ReadTcpCounters(client.Client);
                client.Close();
            }
        }
    }

    private static TcpCounters? ReadTcpCounters(Socket socket)
    {
        if (!OperatingSystem.IsWindows()) return null;
        const int tcpInfoControlCode = unchecked((int)0xD8000027); // SIO_TCP_INFO from mstcpip.h
        var version = new byte[sizeof(uint)]; // TCP_INFO_v0
        var info = new byte[88];
        try
        {
            if (socket.IOControl(tcpInfoControlCode, version, info) < info.Length) return null;
            // Offsets of the counters in TCP_INFO_v0 from the Windows SDK.
            return new(BinaryPrimitives.ReadUInt64LittleEndian(info.AsSpan(48)),
                BinaryPrimitives.ReadUInt64LittleEndian(info.AsSpan(56)),
                BinaryPrimitives.ReadUInt32LittleEndian(info.AsSpan(28)),
                BinaryPrimitives.ReadUInt32LittleEndian(info.AsSpan(68)));
        }
        catch (Exception error) when (error is SocketException or ObjectDisposedException) { return null; }
    }
}
