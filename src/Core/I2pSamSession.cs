using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

internal sealed class I2pSamSession : II2pSeedSession, II2pDownloadSession
{
    private const int MaxLine = 4096;
    private readonly NetworkStream control;
    private readonly CancellationTokenSource stopping = new();
    private readonly int port;
    private readonly string id;
    private int ready = 1, disposed;

    public bool Ready => Volatile.Read(ref ready) == 1;
    public string Version { get; }
    public int SamPort => port;
    public int? SamUdpPort { get; }
    internal string LocalDestination { get; }
    public string LocalHash { get; }
    public I2pDht? Dht { get; }
    public string DhtState => Dht is null ? dhtState : Dht.Ready ? "ready" : "datagrams-closed";
    private readonly string dhtState;

    private I2pSamSession(int port, string id, NetworkStream control, string version, string localDestination,
        I2pDht? dht, string dhtState, int? samUdpPort)
    {
        this.control = control;
        this.port = port;
        this.id = id;
        Version = version;
        Dht = dht;
        SamUdpPort = dht is null ? null : samUdpPort;
        this.dhtState = dhtState;
        Dht?.Start();
        LocalDestination = localDestination;
        LocalHash = HashDestination(SHA256.HashData(DestinationBytes(localDestination)!));
        _ = Monitor(stopping.Token);
    }

    internal static async Task<I2pSamSession> Open(int port, CancellationToken token, int? udpPort = null,
        I2pDhtWire.Contact[]? bootstrap = null)
    {
        if (udpPort is null) return await OpenSession(port, null, [], "disabled", token);
        try { return await OpenSession(port, udpPort, bootstrap ?? [], "unsupported", token); }
        catch (I2pDatagramsUnavailable) when (!token.IsCancellationRequested)
        {
            return await OpenSession(port, null, [], "unavailable", token);
        }
    }

    private static async Task<I2pSamSession> OpenSession(int port, int? udpPort, I2pDhtWire.Contact[] bootstrap,
        string dhtState, CancellationToken token)
    {
        NetworkStream stream;
        string version;
        try { (stream, version) = await Hello(port, token, udpPort.HasValue); }
        catch (IOException error) when (udpPort.HasValue && !token.IsCancellationRequested)
        { throw new I2pDatagramsUnavailable(error); }
        bool primary = udpPort.HasValue && version == "3.3";
        I2pDht? dht = null;
        try
        {
            string id = "mtdl-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromMinutes(3));
            string local = await CreateSession(stream, id, primary, deadline.Token);
            string streamId = id;
            if (primary)
            {
                streamId += "-stream";
                try
                {
                    dht = new(id, local, udpPort!.Value, bootstrap);
                    await AddDatagramSubsessions(stream, id, dht, deadline.Token);
                }
                catch (Exception error) when (error is IOException or SocketException && !deadline.IsCancellationRequested)
                { throw new I2pDatagramsUnavailable(error); }
            }
            return new(port, streamId, stream, version, local, dht, dhtState, udpPort);
        }
        catch
        {
            dht?.Dispose();
            await stream.DisposeAsync();
            throw;
        }
    }

    private sealed class I2pDatagramsUnavailable(Exception? inner = null) :
        IOException(I18n.Diagnostic("The local SAM router did not accept I2P datagrams.", "5747a93f1589"), inner);

    internal static async Task AddDatagramSubsessions(Stream stream, string id, I2pDht dht, CancellationToken token)
    {
        await Add($"SESSION ADD STYLE=STREAM ID={id}-stream", id + "-stream");
        await Add(dht.SignedOptions, id + "-q");
        await Add(dht.RawOptions, id + "-r");

        async Task Add(string command, string sessionId)
        {
            await Send(stream, command, token);
            string reply = await ReadReply(stream, token);
            Require(reply, "SESSION STATUS ", "SAM could not open the I2P part-session.");
            if (Field(reply, "ID") != sessionId)
                throw new IOException(I18n.Diagnostic("The SAM response confirms another part-session.", "30c16f30f4b5"));
        }
    }

    internal static async Task<string> CreateSession(Stream stream, string id, bool primary, CancellationToken token)
    {
        string style = primary ? "PRIMARY" : "STREAM";
        await Send(stream, $"SESSION CREATE STYLE={style} ID={id} DESTINATION=TRANSIENT SIGNATURE_TYPE=7 " +
            "i2cp.leaseSetEncType=4,0 inbound.quantity=2 outbound.quantity=2", token);
        string created = await ReadReply(stream, token);
        if (primary && (Field(created, "RESULT") is "I2P_ERROR" or "NOVERSION" || !created.StartsWith("SESSION STATUS ", StringComparison.Ordinal)))
            throw new I2pDatagramsUnavailable();
        Require(created, "SESSION STATUS ", "SAM could not build an I2P session.");
        await Send(stream, "NAMING LOOKUP NAME=ME", token);
        string named = await ReadReply(stream, token);
        Require(named, "NAMING REPLY ", "SAM did not provide a public destination for the meeting.");
        string? local = Field(named, "VALUE");
        if (Field(named, "NAME") != "ME" || local is null || DestinationBytes(local) is null)
            throw new IOException(I18n.Diagnostic("SAM has delivered an invalid public destination.", "4cdbb225b949"));
        return local;
    }

    public async Task<Stream> Connect(string destination, int remotePort, CancellationToken token)
    {
        if (!Ready) throw new IOException(I18n.Diagnostic("The local I2P session is over.", "1c554357552a"));
        if (DestinationBytes(destination) is null && !IsOverlayName(destination))
            throw new FormatException(I18n.Diagnostic("Provide a valid I2P destination or .i2p name.", "b1e132f7bff8"));
        var (stream, version) = await Hello(port, token, Version == "3.3");
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(80));
            await ConnectStream(stream, id, version, destination, remotePort, deadline.Token);
            return stream;
        }
        catch { await stream.DisposeAsync(); throw; }
    }

    internal static async Task ConnectStream(Stream stream, string id, string version, string destination,
        int remotePort, CancellationToken token)
    {
        string targetPort = remotePort != 0 && version is ("3.2" or "3.3") ? FormattableString.Invariant($" TO_PORT={remotePort}") : "";
        if (remotePort != 0 && targetPort.Length == 0)
            throw new IOException(I18n.Diagnostic("For this I2P port, SAM 3.2 is required.", "987d29c1a740"));
        await Send(stream, $"STREAM CONNECT ID={id} DESTINATION={destination} SILENT=false" + targetPort, token);
        Require(await ReadReply(stream, token), "STREAM STATUS ", "SAM could not connect the I2P counterpart.");
    }

    public async Task<Stream> Listen(CancellationToken token)
    {
        if (!Ready) throw new IOException(I18n.Diagnostic("The local I2P session is over.", "1c554357552a"));
        var (stream, _) = await Hello(port, token, Version == "3.3");
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(12));
            await Send(stream, $"STREAM ACCEPT ID={id} SILENT=false", deadline.Token);
            Require(await ReadReply(stream, deadline.Token), "STREAM STATUS ", "SAM could not open the I2P input.");
            return stream;
        }
        catch { await stream.DisposeAsync(); throw; }
    }

    Task<I2pTorrentTracker.Response> II2pSeedSession.AnnounceSeed(Uri tracker, byte[] hash, byte[] peerId,
        string phase, long uploaded, CancellationToken token) =>
        I2pTorrentTracker.Announce(this, tracker, hash, peerId, 0, 0, phase, token, uploaded, seed: true);

    Task<I2pTorrentTracker.Response> II2pDownloadSession.AnnounceDownload(Uri tracker, byte[] hash, byte[] peerId,
        long left, long downloaded, string phase, CancellationToken token) =>
        I2pTorrentTracker.Announce(this, tracker, hash, peerId, left, downloaded, phase, token);

    internal static async Task<string> IncomingDestination(Stream stream, CancellationToken token)
    {
        string line = await ReadReply(stream, token);
        int space = line.IndexOf(' ');
        string destination = space < 0 ? line : line[..space];
        if (DestinationBytes(destination) is null)
            throw new IOException(I18n.Diagnostic("SAM did not report a valid I2P counterpart at the entrance.", "5b131ae5be81"));
        return destination;
    }

    private static async Task<(NetworkStream Stream, string Version)> Hello(int port, CancellationToken token, bool datagrams)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        OfflineTestGuard.RequireLive();
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(IPAddress.Loopback, port, deadline.Token);
            var stream = new NetworkStream(socket, ownsSocket: true);
            return (stream, await NegotiateVersion(stream, datagrams, deadline.Token));
        }
        catch { socket.Dispose(); throw; }
    }

    internal static async Task<string> NegotiateVersion(Stream stream, bool datagrams, CancellationToken token)
    {
        await Send(stream, "HELLO VERSION MIN=3.1 MAX=" + (datagrams ? "3.3" : "3.2"), token);
        string greeting = await ReadReply(stream, token);
        Require(greeting, "HELLO REPLY ", "No compatible SAM at the local port.");
        string? version = Field(greeting, "VERSION");
        if (version is not ("3.1" or "3.2" or "3.3") || version == "3.3" && !datagrams)
            throw new IOException(I18n.Diagnostic("The router does not report a supported SAM version.", "40bb4c17f5d1"));
        return version;
    }

    private async Task Monitor(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                string line = await ReadLine(control, token);
                if (Ping(line)) await Send(control, "PONG" + line[4..], token);
                else if (line.StartsWith("SESSION STATUS ", StringComparison.Ordinal) && Field(line, "RESULT") != "OK")
                    break;
            }
        }
        catch (Exception error) when (error is IOException or SocketException or OperationCanceledException or ObjectDisposedException) { }
        finally
        {
            Interlocked.Exchange(ref ready, 0);
            Dht?.Dispose();
            control.Dispose();
        }
    }

    internal static async Task<string> ReadReply(Stream stream, CancellationToken token)
    {
        for (int count = 0; count < 8; count++)
        {
            string line = await ReadLine(stream, token);
            if (!Ping(line)) return line;
            await Send(stream, "PONG" + line[4..], token);
        }
        throw new IOException(I18n.Diagnostic("SAM did not provide an answer to the current command.", "fc41294845c7"));
    }

    private static bool Ping(string line) => line == "PING" || line.StartsWith("PING ", StringComparison.Ordinal);

    private static async Task<string> ReadLine(Stream stream, CancellationToken token)
    {
        // Reading only the status line leaves the following binary stream untouched.
        byte[] line = new byte[MaxLine];
        for (int position = 0; position < line.Length; position++)
        {
            if (await stream.ReadAsync(line.AsMemory(position, 1), token) == 0)
                throw new EndOfStreamException(I18n.Diagnostic("The local SAM connection was closed.", "704390102ebf"));
            if (line[position] == (byte)'\n')
            {
                int length = position > 0 && line[position - 1] == '\r' ? position - 1 : position;
                return Encoding.ASCII.GetString(line.AsSpan(0, length));
            }
            if (line[position] != '\r' && line[position] is < 32 or > 126 ||
                position > 0 && line[position - 1] == '\r') throw new IOException(I18n.Diagnostic("SAM has provided an invalid answer.", "006a445b6b5d"));
        }
        throw new IOException(I18n.Diagnostic("The SAM response exceeds the permitted length.", "225c47a9183c"));
    }

    private static Task Send(Stream stream, string line, CancellationToken token) =>
        stream.WriteAsync(Encoding.ASCII.GetBytes(line + "\n").AsMemory(), token).AsTask();

    private static void Require(string response, string prefix, string error)
    {
        string? result = response.StartsWith(prefix, StringComparison.Ordinal) ? Field(response, "RESULT") : null;
        if (result == "OK") return;
        if (result is { Length: <= 32 } && result.All(letter => char.IsAsciiLetterUpper(letter) || letter == '_'))
            error += $" SAM reports {result}.";
        throw new IOException(error);
    }

    internal static string? Field(string line, string key)
    {
        string? found = null;
        for (int start = 0; start < line.Length;)
        {
            if (line[start] == ' ') { start++; continue; }
            int end = line.IndexOf(' ', start);
            if (end < 0) end = line.Length;
            int equals = line.IndexOf('=', start, end - start);
            if (equals >= 0)
            {
                int value = equals + 1;
                bool quoted = value < line.Length && line[value] == '"';
                if (quoted)
                {
                    end = value + 1;
                    while (end < line.Length && line[end] != '"')
                        end += line[end] == '\\' && end + 1 < line.Length ? 2 : 1;
                    if (end == line.Length || end + 1 < line.Length && line[end + 1] != ' ') return null;
                }
                if (line.AsSpan(start, equals - start).SequenceEqual(key))
                {
                    if (found is not null) return null;
                    found = quoted ? line[(value + 1)..end] : line[value..end];
                }
                if (quoted) end++;
            }
            start = end + 1;
        }
        return found;
    }

    internal static bool IsOverlayName(string value) => value.Length is > 4 and <= 253 &&
        value.EndsWith(".i2p", StringComparison.OrdinalIgnoreCase) &&
        value.Split('.').All(label => label.Length is > 0 and <= 63 && label[0] != '-' && label[^1] != '-' &&
            label.All(letter => char.IsAsciiLetterOrDigit(letter) || letter == '-'));

    internal static byte[]? DestinationBytes(string value)
    {
        if (value.Length is < 516 or > 684 || !value.All(letter => char.IsAsciiLetterOrDigit(letter) || letter is '-' or '~' or '='))
            return null;
        byte[] bytes = new byte[(value.Length + 3) / 4 * 3];
        string standard = value.Replace('-', '+').Replace('~', '/');
        standard = standard.PadRight((standard.Length + 3) / 4 * 4, '=');
        if (!Convert.TryFromBase64String(standard, bytes, out int written) || written is < 387 or > 512 ||
            387 + BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(385, 2)) != written) return null;
        return bytes.AsSpan(0, written).ToArray();
    }

    internal static string HashDestination(ReadOnlySpan<byte> hash)
    {
        const string alphabet = "abcdefghijklmnopqrstuvwxyz234567";
        var output = new StringBuilder((hash.Length * 8 + 4) / 5 + 8);
        uint pending = 0;
        int bits = 0;
        foreach (byte item in hash)
        {
            pending = (pending << 8) | item;
            bits += 8;
            while (bits >= 5)
            {
                bits -= 5;
                output.Append(alphabet[(int)((pending >> bits) & 31)]);
            }
        }
        if (bits > 0) output.Append(alphabet[(int)((pending << (5 - bits)) & 31)]);
        return output.Append(".b32.i2p").ToString();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        Interlocked.Exchange(ref ready, 0);
        stopping.Cancel();
        Dht?.Dispose();
        control.Dispose();
        stopping.Dispose();
    }
}
