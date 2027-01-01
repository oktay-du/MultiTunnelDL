using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

internal sealed class TorControlSession(Stream network, IDisposable connection) : IDisposable
{
    private readonly byte[] buffer = new byte[4096];
    private int offset;
    private int length;
    private readonly List<string> earlyEvents = [];
    private static ReadOnlySpan<byte> ServerKey => "Tor safe cookie authentication server-to-controller hash"u8;
    private static ReadOnlySpan<byte> ClientKey => "Tor safe cookie authentication controller-to-server hash"u8;

    internal static async Task<TorControlSession> Open(string endpoint, string cookie, CancellationToken token)
    {
        int port;
        using (var file = LocalShareFiles.Open(endpoint))
        {
            if (file.Length is < 1 or > 128) throw new IOException(I18n.Diagnostic("The local Tor control port is invalid.", "fb652cc38622"));
            byte[] content = new byte[(int)file.Length];
            await file.ReadExactlyAsync(content, token);
            const string prefix = "PORT=127.0.0.1:";
            string address = Encoding.ASCII.GetString(content).TrimEnd('\r', '\n');
            if (!address.StartsWith(prefix, StringComparison.Ordinal) ||
                !int.TryParse(address.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out port) ||
                port is < 1 or > 65535)
                throw new IOException(I18n.Diagnostic("The Tor control port must be on the local loopback adapter.", "c0b4e6c1d88d"));
        }

        using var authentication = LocalShareFiles.Open(cookie);
        if (authentication.Length != 32) throw new IOException(I18n.Diagnostic("The Tor control key is incomplete.", "a52db8d77bde"));
        var seed = new byte[32];
        try
        {
            await authentication.ReadExactlyAsync(seed, token);
            OfflineTestGuard.RequireLive();
            var tcp = new TcpClient(AddressFamily.InterNetwork);
            try
            {
                await tcp.ConnectAsync(IPAddress.Loopback, port, token);
                var control = new TorControlSession(tcp.GetStream(), tcp);
                await control.Authenticate(seed, token);
                return control;
            }
            catch { tcp.Dispose(); throw; }
        }
        finally { CryptographicOperations.ZeroMemory(seed); }
    }

    internal async Task Authenticate(byte[] cookie, CancellationToken token)
    {
        byte[] nonce = RandomNumberGenerator.GetBytes(32);
        string[] lines = await Command("AUTHCHALLENGE SAFECOOKIE " + Convert.ToHexString(nonce), token);
        var challenge = lines.SingleOrDefault(line => line.StartsWith("AUTHCHALLENGE ", StringComparison.Ordinal));
        var serverHash = HexField(challenge, "SERVERHASH=");
        var serverNonce = HexField(challenge, "SERVERNONCE=");
        var material = new byte[96];
        cookie.CopyTo(material, 0);
        nonce.CopyTo(material, 32);
        serverNonce.CopyTo(material, 64);
        try
        {
            var expected = HMACSHA256.HashData(ServerKey, material);
            if (!CryptographicOperations.FixedTimeEquals(serverHash, expected))
                throw new IOException(I18n.Diagnostic("The Tor control link could not confirm its identity.", "f21fa7f14466"));
            byte[] proof = HMACSHA256.HashData(ClientKey, material);
            try { await Command("AUTHENTICATE " + Convert.ToHexString(proof), token); }
            finally { CryptographicOperations.ZeroMemory(proof); }
        }
        finally { CryptographicOperations.ZeroMemory(material); }
    }

    internal async Task<string> Publish(int port, CancellationToken token)
    {
        if (port is < 1 or > 65535) throw new ArgumentOutOfRangeException(nameof(port));
        await Command("SETEVENTS HS_DESC", token);
        string target = port.ToString(CultureInfo.InvariantCulture);
        string[] result = await Command($"ADD_ONION NEW:ED25519-V3 Flags=DiscardPK MaxStreams=4 Port=80,127.0.0.1:{target}", token);
        const string prefix = "ServiceID=";
        var id = result.SingleOrDefault(line => line.StartsWith(prefix, StringComparison.Ordinal))?[prefix.Length..];
        return id is { Length: 56 } && id.All(character => character is >= 'a' and <= 'z' or >= '2' and <= '7')
            ? id : throw new IOException(I18n.Diagnostic("Tor does not report a valid release address.", "41322ad689e4"));
    }

    internal async Task Watch(string id, Action published, CancellationToken token)
    {
        string prefix = "650 HS_DESC UPLOADED " + id + " ";
        if (earlyEvents.Any(line => line.StartsWith(prefix, StringComparison.Ordinal))) published();
        earlyEvents.Clear();
        while (true)
        {
            string line = await ReadLine(token);
            if (line.StartsWith(prefix, StringComparison.Ordinal)) published();
        }
    }

    private async Task<string[]> Command(string command, CancellationToken token)
    {
        await network.WriteAsync(Encoding.ASCII.GetBytes(command + "\r\n"), token);
        List<string> results = [];
        for (int count = 0; count < 64; count++)
        {
            string line = await ReadLine(token);
            if (line.StartsWith("650 ", StringComparison.Ordinal))
            {
                if (earlyEvents.Count < 32) earlyEvents.Add(line);
                continue;
            }
            if (line.Length < 4 || !line.StartsWith("250", StringComparison.Ordinal) || line[3] is not ('-' or ' '))
                throw new IOException(I18n.Diagnostic("Tor has rejected the local control request.", "e451a6e9e599"));
            results.Add(line[4..]);
            if (line[3] == ' ') return [.. results];
        }
        throw new IOException(I18n.Diagnostic("The Tor control response is too extensive.", "0e517bcb3bf6"));
    }

    private async Task<string> ReadLine(CancellationToken token)
    {
        var line = new byte[8192];
        int count = 0;
        while (count < line.Length)
        {
            if (offset == length)
            {
                length = await network.ReadAsync(buffer, token);
                offset = 0;
                if (length == 0) throw new EndOfStreamException(I18n.Diagnostic("The gate control connection was closed.", "ab06112461d7"));
            }
            byte value = buffer[offset++];
            if (value == (byte)'\n')
            {
                if (count == 0 || line[count - 1] != (byte)'\r') throw new IOException(I18n.Diagnostic("Invalid Tor control response.", "093d58002491"));
                return Encoding.ASCII.GetString(line, 0, count - 1);
            }
            line[count++] = value;
        }
        throw new IOException(I18n.Diagnostic("A Tor control line is too long.", "a4c0730b3ce7"));
    }

    private static byte[] HexField(string? line, string key)
    {
        var value = line?.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault(field => field.StartsWith(key, StringComparison.Ordinal))?[key.Length..];
        return value is { Length: 64 } && value.All(Uri.IsHexDigit) ? Convert.FromHexString(value) :
            throw new IOException(I18n.Diagnostic("Tor did not provide valid SAFECOOKIE proof.", "300ab94674f8"));
    }

    public void Dispose() => connection.Dispose();
}
