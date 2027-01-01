using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;

namespace MultiTunnelDL.Core;

public sealed record FtpDirectoryFile(string Name, long? Length, string Url);
public sealed record FtpChannelIssue(string Code, string Channel, string Stage, int Port);

public sealed class FtpChannelException : IOException
{
    internal FtpChannelException(FtpChannelIssue issue, string message, Exception cause) : base(message, cause) => Issue = issue;

    public FtpChannelIssue Issue { get; }
}

internal static partial class Ftp
{
    internal static Task<FtpDirectoryFile[]> ListDirectory(Transport route, Uri uri,
        CancellationToken token, FtpLogin? credentials = null) =>
        ListDirectory(route.OpenFtpTarget, uri, token, credentials, route.FtpControlAddress);

    internal static async Task<FtpDirectoryFile[]> ListDirectory(Func<string, int, CancellationToken, Task<Stream>> open,
        Uri uri, CancellationToken token, FtpLogin? credentials = null, Func<Stream, IPAddress?>? controlAddress = null)
    {
        string directory = FilePath(uri);
        bool encrypted = uri.Scheme != "ftp";
        int controlPort = Port(uri);
        await using var plain = await OpenChannel(open, uri.IdnHost, controlPort, "control", token);
        await using var control = await Start(plain, uri.IdnHost, controlPort, uri.Scheme, credentials?.CertificatePin, token);
        var login = await Login(control, token, credentials);
        if (login.Code is 530 or 532)
            throw new ProviderFailureException(new("authentication", I18n.Diagnostic("FTPS access required or registration refused.", "621a741adfed"), login.Code));
        Require(login, 230);
        if (encrypted)
        {
            await Command(control, "PBSZ 0", 200, token);
            await Command(control, "PROT P", 200, token);
        }
        await Command(control, "TYPE I", 200, token);
        await Command(control, "CWD " + directory, 250, token);
        var dataPort = await PassivePort(control, token);
        byte[] listing;
        await using (var plainData = await OpenPassiveChannel(open, uri.IdnHost, controlAddress?.Invoke(plain), dataPort, token))
        {
            await using var data = await StartPassiveTransfer(control, plainData, uri, controlPort, dataPort, "MLSD",
                credentials?.CertificatePin, token);
            listing = await Torrent.ReadBounded(data, 1024 * 1024, token);
        }
        var completion = await Reply(control, token);
        if (completion.Code != 250) Require(completion, 226);
        return ParseDirectoryListing(uri, listing);
    }

    internal static FtpDirectoryFile[] ParseDirectoryListing(Uri directory, byte[] listing)
    {
        string text;
        try { text = new UTF8Encoding(false, true).GetString(listing); }
        catch (DecoderFallbackException error) { throw new IOException(I18n.Diagnostic("The FTP file list is not a valid UTF-8.", "e1a2645d66c7"), error); }
        var files = new Dictionary<string, FtpDirectoryFile>(StringComparer.Ordinal);
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var separator = line.IndexOf(' ');
            if (separator <= 0) continue;
            var name = line[(separator + 1)..];
            if (name.Length is < 1 or > 255 || name is "." or ".." || name.Any(char.IsControl) ||
                name.Contains('/') || name.Contains('\\')) continue;
            string? type = null;
            long? size = null;
            foreach (var fact in line[..separator].Split(';'))
            {
                if (fact.StartsWith("type=", StringComparison.OrdinalIgnoreCase)) type = fact[5..];
                if (fact.StartsWith("size=", StringComparison.OrdinalIgnoreCase) && long.TryParse(fact.AsSpan(5),
                    System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var length))
                    size = length;
            }
            if (!string.Equals(type, "file", StringComparison.OrdinalIgnoreCase)) continue;
            files.TryAdd(name, new(name, size, directory.AbsoluteUri + Uri.EscapeDataString(name)));
            if (files.Count > 5000) throw new IOException(I18n.Diagnostic("The FTP directory contains more than 5000 files.", "6df7a96977af"));
        }
        return files.Values.OrderBy(file => file.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal static async Task<(string Status, string Name, long? Length, string? Reason)> Check(
        Transport route, string input, CancellationToken token, FtpLogin? credentials = null)
    {
        var uri = Parse(input);
        string file = FilePath(uri);
        string name = Engine.SanitizeFileName(Path.GetFileName(file));
        int controlPort = Port(uri);
        await using var plain = await OpenChannel(route.OpenFtpTarget, uri.IdnHost, controlPort, "control", token);
        await using var control = await Start(plain, uri.IdnHost, controlPort, uri.Scheme, credentials?.CertificatePin, token);
        var login = await Login(control, token, credentials);
        if (login.Code != 230)
            return (login.Code is 530 or 532 ? "authentication" : "unknown", name, null, $"FTP {login.Code}");
        await Command(control, "TYPE I", 200, token);
        await Send(control, "SIZE " + file, token);
        var size = await Reply(control, token);
        return size.Code == 213 && long.TryParse(size.Line.AsSpan(4), NumberStyles.None, CultureInfo.InvariantCulture, out var length)
            ? ("available", name, length, null) : ("unknown", name, null, $"FTP {size.Code} · Size or access not confirmed.");
    }

    public static Uri Parse(string input, bool directory = false)
    {
        if (!Uri.TryCreate(input, UriKind.Absolute, out var uri) || !Protocol(uri.Scheme) ||
            uri.Host.Length == 0 || uri.UserInfo.Length != 0 || uri.Query.Length != 0 ||
            uri.AbsolutePath.EndsWith('/') != directory || directory && uri.Fragment.Length != 0)
            throw new FormatException(directory ? I18n.Diagnostic("FTP/FTPS requires a folder link with a final slash without access data.", "825ae0ca5f61")
                : "FTP/FTPS requires a direct file link without access data.");
        return uri;
    }

    internal static bool Protocol(string scheme) => scheme is "ftp" or "ftps" or "ftpes" or "ftpsi";
    internal static int Port(Uri uri) => uri.IsDefaultPort || uri.Port < 1 ? uri.Scheme == "ftpsi" ? 990 : 21 : uri.Port;

    public static Task<string> Save(Transport route, string input, string staging, Action<long, long?> progress,
        CancellationToken token, FtpLogin? credentials = null, DownloadPacer? pacer = null,
        string? previousStamp = null, Action<string?>? saveStamp = null) =>
        Save(route.OpenFtpTarget, input, staging, progress, token, credentials,
            pacer, previousStamp, saveStamp, route.FtpControlAddress);

    internal static async Task<string> Save(Func<string, int, CancellationToken, Task<Stream>> open, string input,
        string staging, Action<long, long?> progress, CancellationToken token, FtpLogin? credentials = null,
        DownloadPacer? pacer = null, string? previousStamp = null, Action<string?>? saveStamp = null, Func<Stream, IPAddress?>? controlAddress = null)
    {
        var uri = Parse(input);
        var encrypted = uri.Scheme != "ftp";
        using var handshake = CancellationTokenSource.CreateLinkedTokenSource(token);
        handshake.CancelAfter(TimeSpan.FromSeconds(30));
        var file = FilePath(uri);
        if (File.Exists(staging) && (File.GetAttributes(staging) & FileAttributes.ReparsePoint) != 0)
            throw new IOException(I18n.Diagnostic("The FTP subfile shall not be a symbolic link.", "aabb51b6ed4e"));
        int controlPort = Port(uri);
        await using var plainControl = await OpenChannel(open, uri.IdnHost, controlPort, "control", handshake.Token);
        await using var control = await Start(plainControl, uri.IdnHost, controlPort, uri.Scheme, credentials?.CertificatePin, handshake.Token);
        var login = await Login(control, handshake.Token, credentials);
        if (login.Code is 530 or 532)
            throw new ProviderFailureException(new("authentication", I18n.Diagnostic("FTPS access required or registration refused.", "621a741adfed"), login.Code));
        Require(login, 230);
        if (encrypted)
        {
            await Command(control, "PBSZ 0", 200, handshake.Token);
            await Command(control, "PROT P", 200, handshake.Token);
        }
        await Command(control, "TYPE I", 200, handshake.Token);
        await Send(control, "SIZE " + file, handshake.Token);
        var size = await Reply(control, handshake.Token);
        long? total = size.Code == 213 && long.TryParse(size.Line.AsSpan(4), NumberStyles.None, CultureInfo.InvariantCulture, out var length)
            ? length : null;
        string? stamp = null;
        string? lastModified = null;
        long offset = 0;
        if (saveStamp is not null && total is > 0)
        {
            await Send(control, "MDTM " + file, handshake.Token);
            var modified = await Reply(control, handshake.Token);
            if (modified.Code == 213 && IsModificationTime(modified.Line[4..]))
            {
                lastModified = modified.Line[4..];
                var identity = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                    string.Join('\n', uri.AbsoluteUri, credentials?.User ?? "anonymous", credentials?.CertificatePin ?? ""))))[..24];
                stamp = FormattableString.Invariant($"ftp:{total}:{lastModified}:{identity}");
                if (string.Equals(stamp, previousStamp, StringComparison.Ordinal) && File.Exists(staging))
                {
                    long available = new FileInfo(staging).Length;
                    if (available > 0 && available < total) offset = available;
                }
            }
        }
        int dataPort = await PassivePort(control, handshake.Token);
        await using (var plainData = await OpenPassiveChannel(open, uri.IdnHost, controlAddress?.Invoke(plainControl), dataPort, handshake.Token))
        {
            if (offset > 0)
            {
                await Send(control, FormattableString.Invariant($"REST {offset}"), handshake.Token);
                if ((await Reply(control, handshake.Token)).Code != 350) offset = 0;
            }
            await using var data = await StartPassiveTransfer(control, plainData, uri, controlPort, dataPort, "RETR " + file,
                credentials?.CertificatePin, token);
            using var idle = CancellationTokenSource.CreateLinkedTokenSource(token);
            var mode = offset > 0 ? FileMode.Append : saveStamp is not null || previousStamp is not null ? FileMode.Create : FileMode.CreateNew;
            await using var output = new FileStream(staging, mode, FileAccess.Write, FileShare.None, 1, FileOptions.Asynchronous);
            if (output.Length != offset) throw new IOException(I18n.Diagnostic("The FTP part file has changed since the check.", "7e83ece15792"));
            saveStamp?.Invoke(stamp);
            var buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(65536);
            try
            {
                long bytes = offset;
                progress(bytes, total);
                var tick = System.Diagnostics.Stopwatch.StartNew();
                while (true)
                {
                    var count = await ReadTransferData(data, buffer.AsMemory(0, pacer?.ReadSize(65536) ?? 65536), dataPort, idle, token);
                    if (count == 0) break;
                    if (total is long expectedLength && count > expectedLength - bytes)
                    {
                        output.SetLength(offset);
                        throw new IOException(I18n.Diagnostic("The FTP server delivered more bytes than expected for this file.", "30fbe9dd2a6d"));
                    }
                    if (pacer is not null) await pacer.Pace(count, token);
                    await output.WriteAsync(buffer.AsMemory(0, count), token);
                    bytes += count;
                    if (tick.ElapsedMilliseconds >= 180) { progress(bytes, total); tick.Restart(); }
                }
                if (total is long expected && bytes != expected) throw new IOException(I18n.Diagnostic("FTP file is incomplete.", "0f4b4f4ad326"));
                progress(bytes, total);
                await output.FlushAsync(token);
            }
            finally { System.Buffers.ArrayPool<byte>.Shared.Return(buffer); }
        }
        using var finish = CancellationTokenSource.CreateLinkedTokenSource(token);
        finish.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            var complete = await Reply(control, finish.Token);
            if (complete.Code != 250) Require(complete, 226);
        }
        catch (OperationCanceledException error) when (finish.IsCancellationRequested && !token.IsCancellationRequested)
        { throw ChannelFailure("control", "completion-timeout", controlPort, "The server did not confirm the conclusion.", error); }
        if (offset > 0 && lastModified is not null)
        {
            await Send(control, "MDTM " + file, finish.Token);
            var modified = await Reply(control, finish.Token);
            if (modified.Code != 213 || modified.Line[4..] != lastModified)
            {
                saveStamp?.Invoke(null);
                throw new IOException(I18n.Diagnostic("The FTP file was changed during the resumption.", "c83420a8661d"));
            }
        }
        return Engine.SanitizeFileName(Path.GetFileName(file));
    }

    private static async Task<Stream> OpenPassiveChannel(Func<string, int, CancellationToken, Task<Stream>> open,
        string host, IPAddress? controlAddress, int port, CancellationToken token)
    {
        // EPSV supplies only a port. Keep the control connection's peer for a direct data connection.
        Engine.CheckFilteredDomain(host);
        string peer = controlAddress?.ToString() ?? host;
        return await PassiveDeadline("data", "connect-timeout", port, "The passive TCP connection setup has reached the time limit.",
            ct => OpenChannel(open, peer, port, "data", ct), token);
    }

    private static async Task<Stream> StartPassiveTransfer(Stream control, Stream plainData, Uri uri, int controlPort,
        int dataPort, string command, string? pin, CancellationToken token)
    {
        var reply = await PassiveDeadline("control", "transfer-start-timeout", controlPort,
            "The server did not confirm the start of the passive transmission.", async ct =>
            {
                await Send(control, command, ct);
                return await Reply(control, ct);
            }, token);
        if (command == "MLSD" && reply.Code is 500 or 501 or 502 or 504)
            throw new IOException(I18n.Diagnostic("The FTP server does not offer a machine-readable directory list (MLSD).", "f1c7d8ba834f"));
        if (reply.Code != 125) Require(reply, 150);

        return uri.Scheme == "ftp" ? plainData :
            await PassiveDeadline("data", "tls-timeout", dataPort, "The TLS negotiation on the passive data port has reached the time limit.",
                ct => Tls(plainData, uri.IdnHost, dataPort, "data", pin, ct), token);
    }

    private static async Task<T> PassiveDeadline<T>(string channel, string stage, int port, string detail,
        Func<CancellationToken, Task<T>> operation, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(12));
        try { return await operation(deadline.Token); }
        catch (Exception error) when (deadline.IsCancellationRequested && !token.IsCancellationRequested &&
            error is OperationCanceledException or IOException or SocketException or AuthenticationException)
        {
            throw ChannelFailure(channel, stage, port, detail, error);
        }
    }

    internal static async ValueTask<int> ReadTransferData(Stream data, Memory<byte> buffer, int dataPort,
        CancellationTokenSource idle, CancellationToken transferToken)
    {
        idle.CancelAfter(TimeSpan.FromSeconds(45));
        try { return await data.ReadAsync(buffer, idle.Token); }
        catch (OperationCanceledException error) when (idle.IsCancellationRequested && !transferToken.IsCancellationRequested)
        { throw ChannelFailure("data", "read-timeout", dataPort, "The server did not provide any further file data.", error); }
        catch (Exception error) when (!transferToken.IsCancellationRequested && error is IOException or SocketException or AuthenticationException)
        { throw ChannelFailure("data", "read", dataPort, "The file data stream was interrupted.", error); }
        finally { idle.CancelAfter(Timeout.InfiniteTimeSpan); }
    }

    internal static bool CanResume(string? stamp, long bytes) =>
        stamp?.Split(':') is ["ftp", var total, var modified, { Length: 24 } identifier] &&
        identifier.All(char.IsAsciiHexDigit) && IsModificationTime(modified) &&
        long.TryParse(total, NumberStyles.None, CultureInfo.InvariantCulture, out var size) && bytes > 0 && bytes < size;

    private static bool IsModificationTime(string value)
    {
        if (value.Length is < 14 or > 24) return false;
        if (!DateTime.TryParseExact(value.AsSpan(0, 14), "yyyyMMddHHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            return false;
        return value.Length == 14 || value.Length >= 16 && value[14] == '.' && value[15..].All(char.IsAsciiDigit);
    }

    internal static async Task<int> PassivePort(Stream control, CancellationToken token)
    {
        await Send(control, "EPSV", token);
        var passive = await Reply(control, token);
        int port;
        if (passive.Code == 229)
        {
            var epsv = Regex.Match(passive.Line, @"\((.)(?:\1){2}(\d{1,5})\1\)");
            if (!epsv.Success || !int.TryParse(epsv.Groups[2].Value, out port)) throw new IOException(I18n.Diagnostic("Invalid EPSV port.", "57ed6f58c780"));
        }
        else
        {
            await Send(control, "PASV", token);
            var pasv = await Reply(control, token);
            Require(pasv, 227);
            var values = Regex.Match(pasv.Line, @"\((?:\d{1,3},){4}(\d{1,3}),(\d{1,3})\)");
            if (!values.Success || !byte.TryParse(values.Groups[1].Value, out var high) ||
                !byte.TryParse(values.Groups[2].Value, out var low)) throw new IOException(I18n.Diagnostic("Invalid PASV port.", "19194bfe1613"));
            port = high * 256 + low;
        }
        if (port is < 1 or > 65535) throw new IOException(I18n.Diagnostic("Invalid passive FTP port.", "f150d78be1ea"));
        return port;
    }

    internal static async Task<Stream> OpenChannel(Func<string, int, CancellationToken, Task<Stream>> open,
        string host, int port, string channel, CancellationToken token)
    {
        try { return await open(host, port, token); }
        catch (Exception error) when (!token.IsCancellationRequested && error is not DomainBlockedException &&
            error is IOException or SocketException or HttpRequestException)
        { throw ChannelFailure(channel, "connect", port, "The FTP connection could not be established.", error); }
    }

    private static async Task<Stream> Start(Stream plain, string host, int port, string scheme, string? pin, CancellationToken token)
    {
        if (scheme == "ftpsi")
        {
            var tls = await Tls(plain, host, port, "control", pin, token);
            try { Require(await Reply(tls, token), 220); return tls; }
            catch { await tls.DisposeAsync(); throw; }
        }
        Require(await Reply(plain, token), 220);
        if (scheme == "ftp") return plain;
        await Command(plain, "AUTH TLS", 234, token);
        return await Tls(plain, host, port, "control", pin, token);
    }

    private static string FilePath(Uri uri)
    {
        var file = Uri.UnescapeDataString(uri.AbsolutePath);
        if (file.Any(char.IsControl)) throw new FormatException(I18n.Diagnostic("FTP file path contains control characters.", "077408934340"));
        return file;
    }

    private static async Task<(int Code, string Line)> Login(Stream control, CancellationToken token, FtpLogin? credentials)
    {
        await Send(control, "USER " + (credentials?.User ?? "anonymous"), token);
        var reply = await Reply(control, token);
        if (reply.Code != 331) return reply;
        await Send(control, "PASS " + (credentials?.Secret ?? "anonymous@"), token);
        return await Reply(control, token);
    }

    internal static string? PinnedIdentityError(ReadOnlySpan<byte> expected, ReadOnlySpan<byte> actual,
        DateTime validFrom, DateTime validTo, DateTime now)
    {
        if (validFrom > now || validTo < now)
            return "The FTPS certificate is outside its validity period.";
        return expected.Length == 32 && CryptographicOperations.FixedTimeEquals(expected, actual)
            ? null : "The FTPS certificate fingerprint does not match the stored value.";
    }

    private static async Task<Stream> Tls(Stream stream, string host, int port, string channel, string? pin, CancellationToken token)
    {
        var tls = new SslStream(stream, leaveInnerStreamOpen: true);
        string? identityError = null;
        try
        {
            var options = Transport.TlsOptions(host);
            if (pin is not null)
            {
                var expected = Convert.FromHexString(pin);
                options.AllowTlsResume = false;
                options.RemoteCertificateValidationCallback = (_, certificate, _, errors) =>
                {
                    if (certificate is null) identityError = "The FTPS server did not provide a certificate.";
                    else if ((errors & SslPolicyErrors.RemoteCertificateNameMismatch) != 0)
                        identityError = "The FTPS certificate name does not match the server.";
                    else
                    {
                        using var leaf = X509CertificateLoader.LoadCertificate(certificate.GetRawCertData());
                        identityError = PinnedIdentityError(expected, leaf.GetCertHash(HashAlgorithmName.SHA256),
                            leaf.NotBefore.ToUniversalTime(), leaf.NotAfter.ToUniversalTime(), DateTime.UtcNow);
                    }
                    return identityError is null;
                };
            }
            await tls.AuthenticateAsClientAsync(options, token);
            return tls;
        }
        catch (Exception error) when (!token.IsCancellationRequested && error is AuthenticationException or IOException)
        {
            await tls.DisposeAsync();
            throw ChannelFailure(channel, identityError is not null ? "identity" : "tls", port,
                identityError ?? "The TLS negotiations failed.", error);
        }
        catch { await tls.DisposeAsync(); throw; }
    }

    private static FtpChannelException ChannelFailure(string channel, string stage, int port, string detail, Exception error)
    {
        string label = channel == "data" ? "FTP-Datenkanal" : "FTP-Steuerkanal";
        return new(new($"ftp-{channel}-{stage}", channel, stage, port), FormattableString.Invariant($"{label} · Port {port} · {detail}"), error);
    }

    private static ValueTask Send(Stream stream, string command, CancellationToken token) =>
        stream.WriteAsync(Encoding.UTF8.GetBytes(command + "\r\n"), token);

    private static async Task Command(Stream stream, string command, int expected, CancellationToken token)
    {
        await Send(stream, command, token);
        Require(await Reply(stream, token), expected);
    }

    private static void Require((int Code, string Line) reply, int expected)
    {
        if (reply.Code != expected) throw new IOException($"{I18n.Diagnostic("FTP server responded with", "64cc708617c8")} {reply.Code} instead of {expected}.");
    }

    private static async Task<(int Code, string Line)> Reply(Stream stream, CancellationToken token)
    {
        var first = await Line(stream, token);
        if (first.Length < 4 || !int.TryParse(first.AsSpan(0, 3), out var code))
            throw new IOException(I18n.Diagnostic("Invalid FTP response code.", "cfe28ed6fb91"));
        if (first[3] == ' ') return (code, first);
        if (first[3] != '-') throw new IOException(I18n.Diagnostic("Invalid FTP response.", "87e188be5039"));
        for (int index = 0; index < 100; index++)
        {
            var line = await Line(stream, token);
            if (line.StartsWith(first[..3] + " ", StringComparison.Ordinal)) return (code, line);
        }
        throw new IOException(I18n.Diagnostic("FTP response is too long.", "fcc9366e4351"));
    }

    private static async Task<string> Line(Stream stream, CancellationToken token)
    {
        var bytes = new byte[4096];
        int size = 0;
        while (size < bytes.Length)
        {
            await stream.ReadExactlyAsync(bytes.AsMemory(size, 1), token);
            if (bytes[size++] == '\n') return Encoding.UTF8.GetString(bytes, 0, size).TrimEnd('\r', '\n');
        }
        throw new IOException(I18n.Diagnostic("FTP response line is too long.", "b93901e85b39"));
    }
}
