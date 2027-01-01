using System.Buffers.Binary;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;

namespace MultiTunnelDL.Core;

internal interface IWfpRelayWriteShutdown
{
    Task<bool> ShutdownWriteAsync(CancellationToken token);
}

internal sealed record WfpRedirect(IPEndPoint Destination, byte[] Records)
{
    // Winsock mstcpip.h: _WSAIOW(IOC_VENDOR, 220 .. 222).
    private const int QueryRecords = unchecked((int)0x980000dc);
    private const int QueryContext = unchecked((int)0x980000dd);
    private const int SetRecords = unchecked((int)0x980000de);
    private const int ContextSize = 136;

    internal static WfpRedirect Read(Socket socket)
    {
        var context = new byte[ContextSize];
        int size = socket.IOControl(QueryContext, null, context);
        var destination = DecodeDestination(context.AsSpan(0, size));
        var records = new byte[32768];
        int recordSize = socket.IOControl(QueryRecords, null, records);
        if (recordSize <= 0) throw new IOException(I18n.Diagnostic("Windows did not provide WFP forwarding data.", "cf6fbea25f2c"));
        Array.Resize(ref records, recordSize);
        return new(destination, records);
    }

    internal static IPEndPoint DecodeDestination(ReadOnlySpan<byte> context)
    {
        if (context.Length != ContextSize || BinaryPrimitives.ReadUInt32LittleEndian(context) != 0x4c44544d ||
            BinaryPrimitives.ReadUInt32LittleEndian(context[4..]) != 1)
            throw new IOException(I18n.Diagnostic("Unknown Windows forwarding context.", "e7530e6f7bf8"));
        var address = context[8..];
        int port = BinaryPrimitives.ReadUInt16BigEndian(address[2..]);
        var ip = BinaryPrimitives.ReadUInt16LittleEndian(address) switch
        {
            2 => new IPAddress(address.Slice(4, 4)),
            23 => new IPAddress(address.Slice(8, 16), BinaryPrimitives.ReadUInt32LittleEndian(address[24..])),
            _ => throw new IOException(I18n.Diagnostic("Unknown IP family in Windows forwarding context.", "09fd78156a28"))
        };
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (port == 0 || !Engine.IsPublicTrackerAddress(ip))
            throw new IOException(I18n.Diagnostic("Windows forwarding requires a public target.", "cf8c29a28e92"));
        return new(ip, port);
    }

    internal void Apply(Socket socket) => socket.IOControl(SetRecords, Records, null);
}

internal sealed class WfpAppRelay : IAsyncDisposable
{
    private readonly CancellationTokenSource lifetime;
    private readonly TcpListener ipv4;
    private readonly TcpListener ipv6;
    private readonly Task loop;
    private readonly Func<Socket, WfpRedirect> readRedirect;
    private readonly Func<WfpRedirect, CancellationToken, Task<Stream>> forward;
    internal int Port { get; }

    internal WfpAppRelay(Func<WfpRedirect, CancellationToken, Task<Stream>> forward,
        CancellationToken owner, Func<Socket, WfpRedirect>? readRedirect = null, int port = 0)
    {
        this.forward = forward;
        this.readRedirect = readRedirect ?? WfpRedirect.Read;
        OfflineTestGuard.RequireLive();
        ipv4 = new(IPAddress.Loopback, port);
        ipv4.Server.ExclusiveAddressUse = true;
        ipv4.Start(32);
        Port = ((IPEndPoint)ipv4.LocalEndpoint).Port;
        OfflineTestGuard.RequireLive();
        ipv6 = new(IPAddress.IPv6Loopback, Port);
        try
        {
            ipv6.Server.ExclusiveAddressUse = true;
            ipv6.Server.DualMode = false;
            ipv6.Start(32);
        }
        catch
        {
            ipv4.Stop();
            ipv6.Stop();
            throw;
        }
        lifetime = CancellationTokenSource.CreateLinkedTokenSource(owner);
        loop = Task.WhenAll(Listen(ipv4, lifetime.Token), Listen(ipv6, lifetime.Token));
    }

    private async Task Listen(TcpListener listener, CancellationToken token)
    {
        List<Task> connections = [];
        try
        {
            while (!token.IsCancellationRequested)
            {
                connections.RemoveAll(connection => connection.IsCompletedSuccessfully);
                if (connections.Count >= 32)
                    await await Task.WhenAny(connections).WaitAsync(token);
                else
                    connections.Add(Forward(await listener.AcceptTcpClientAsync(token), token));
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (SocketException) when (token.IsCancellationRequested) { }
        finally { await Task.WhenAll(connections); }
    }

    private async Task Forward(TcpClient client, CancellationToken owner)
    {
        using (client)
        using (var session = CancellationTokenSource.CreateLinkedTokenSource(owner))
        {
            try
            {
                var redirect = readRedirect(client.Client);
                using var start = CancellationTokenSource.CreateLinkedTokenSource(session.Token);
                start.CancelAfter(TimeSpan.FromSeconds(15));
                await using var target = await forward(redirect, start.Token);
                var local = client.GetStream();
                await Task.WhenAll(Pump(local, target), Pump(target, local));

                async Task Pump(Stream input, Stream output)
                {
                    try
                    {
                        await input.CopyToAsync(output, session.Token);
                        if (!await ShutdownWrite(output, session.Token))
                            await session.CancelAsync();
                    }
                    catch
                    {
                        await session.CancelAsync();
                        throw;
                    }
                }
            }
            catch (Exception error) when (error is IOException or SocketException or OperationCanceledException or
                ObjectDisposedException or HttpRequestException or System.Security.Authentication.AuthenticationException) { }
        }
    }

    internal static async Task<bool> ShutdownWrite(Stream stream, CancellationToken token)
    {
        switch (stream)
        {
            case IWfpRelayWriteShutdown leased:
                return await leased.ShutdownWriteAsync(token);
            case NetworkStream network:
                network.Socket.Shutdown(SocketShutdown.Send);
                return true;
            case SslStream tls:
                await tls.ShutdownAsync().WaitAsync(token);
                return true;
            default:
                return false;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await lifetime.CancelAsync();
        ipv4.Stop();
        ipv6.Stop();
        try { await loop; }
        finally { lifetime.Dispose(); }
    }
}
