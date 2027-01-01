using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record OpenNapHit(string File, string Nick, long Size, string Hash, string? Server = null,
    int Bitrate = 0, int Frequency = 0, int Seconds = 0)
{
    public string? ListenerId { get; init; }
    public string Category => ContentCategories.Classify(File, null);
    public SearchMedia MediaDetails() => SearchMedia.FromRelease(File, key => key == "bitratekbps" && Bitrate > 0
        ? Bitrate.ToString(CultureInfo.InvariantCulture) : "");
}
public sealed class OpenNapChecksumException(string algorithm, string expected, string actual) : IOException(
    algorithm == "sha256" ? "The expected SHA-256 checksum of the OpenNap download is not correct." : "The full OpenNap checksum is not correct.")
{
    public string Algorithm { get; } = algorithm;
    public string Expected { get; } = expected;
    public string Actual { get; } = actual;
}
public sealed record OpenNapDownload(string File, long Size, string FullMd5, bool FullHashVerified)
{
    public string? Sha256 { get; init; }
    public bool ExpectedSha256Verified { get; init; }
    public RouteServiceChoice? Route { get; init; }
    public string? PeerEndpoint { get; init; }
    public string? ReceiptId { get; init; }
}
public sealed record OpenNapBrowse(string User, bool Online, OpenNapHit[] Files);
public sealed record OpenNapPresence(string User, string Status, int? LinkSpeed = null);
public sealed record OpenNapRoom(string Name, int Members, string Topic);

public sealed class OpenNapUploadLimitException(string user, int slots)
    : IOException($"{I18n.Diagnostic("The OpenNap source", "5d2d11e30ddf")} {user} {I18n.Diagnostic("has your upload limit of", "1adc746f8c70")} {slots} erreicht.")
{
    public int Slots { get; } = slots;
}

internal static class OpenNapClient
{
    internal delegate Task<Stream> Connect(IPEndPoint endpoint, CancellationToken token);

    internal static async Task Login(Stream stream, string nick, string password, CancellationToken token)
    {
        if (!OpenNapWire.Atom(nick) || (password.Length > 0 && !OpenNapWire.Atom(password)))
            throw new FormatException(I18n.Diagnostic("A valid OpenNap name and, if applicable, an access code are required.", "107b60c1ea4b"));
        await OpenNapWire.Write(stream, 2, $"{nick} {(password.Length == 0 ? "guest" : password)} 0 \"MultiTunnelDL\" 5", token);
        for (int i = 0; i < 10; i++)
        {
            var frame = await OpenNapWire.Read(stream, token);
            if (frame.Code == 3) return;
            if (frame.Code is 0 or 148 or 404) throw new IOException(I18n.Diagnostic("OpenNap registration rejected.", "caa63c53aa65"));
        }
        throw new IOException(I18n.Diagnostic("The server did not confirm the OpenNap login.", "5b959010d137"));
    }

    internal static async Task<OpenNapHit[]> Search(Stream stream, string query, CancellationToken token)
    {
        if (!OpenNapWire.Name(query) || string.IsNullOrWhiteSpace(query))
            throw new FormatException(I18n.Diagnostic("Enter an OpenNap search term without quotation marks.", "411a06332170"));
        await OpenNapWire.Write(stream, 200, $"FILENAME CONTAINS {OpenNapWire.Quote(query)} MAX_RESULTS 100", token);
        List<OpenNapHit> results = [];
        for (int i = 0; i < 512; i++)
        {
            var frame = await OpenNapWire.Read(stream, token);
            if (frame.Code == 202) return [.. results];
            if (frame.Code != 201) continue;
            var fields = OpenNapWire.Fields(frame.Body);
            if (fields.Length >= 9 && OpenNapWire.Name(fields[0]) && OpenNapWire.Hash(fields[1]) &&
                OpenNapWire.Atom(fields[6]) && long.TryParse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture, out var size))
                results.Add(new(fields[0], fields[6], size, fields[1], Bitrate: OpenNapWire.MediaValue(fields, 3),
                    Frequency: OpenNapWire.MediaValue(fields, 4), Seconds: OpenNapWire.MediaValue(fields, 5)));
        }
        throw new IOException(I18n.Diagnostic("OpenNap search results exceed the response limit.", "ef8deed6fa34"));
    }

    internal static async Task<OpenNapBrowse> Browse(Stream stream, string user, CancellationToken token)
    {
        if (!OpenNapWire.Atom(user)) throw new FormatException(I18n.Diagnostic("Enter a valid OpenNap name.", "7aa695263b60"));
        await OpenNapWire.Write(stream, 211, user, token);
        List<OpenNapHit> files = [];
        for (int i = 0; i < 2048; i++)
        {
            var frame = await OpenNapWire.Read(stream, token);
            if (frame.Code is not (210 or 212 or 213)) continue;
            var fields = OpenNapWire.Fields(frame.Body);
            if (fields.Length == 0 || !fields[0].Equals(user, StringComparison.OrdinalIgnoreCase)) continue;
            if (frame.Code == 210) return new(user, false, []);
            if (frame.Code == 213) return new(user, true, [.. files]);
            if (fields.Length >= 4 && files.Count < 512 && OpenNapWire.Name(fields[1]) && OpenNapWire.Hash(fields[2]) &&
                long.TryParse(fields[3], NumberStyles.None, CultureInfo.InvariantCulture, out long size))
                files.Add(new(fields[1], fields[0], size, fields[2], Bitrate: OpenNapWire.MediaValue(fields, 4),
                    Frequency: OpenNapWire.MediaValue(fields, 5), Seconds: OpenNapWire.MediaValue(fields, 6)));
        }
        throw new IOException(I18n.Diagnostic("The OpenNap file list exceeds the response limit.", "4a74c37db579"));
    }

    internal static async Task Watch(Stream stream, string[] users, Action<OpenNapPresence> update, CancellationToken token)
    {
        if (users.Length is < 1 or > 20 || users.Any(user => !OpenNapWire.Atom(user)))
            throw new FormatException(I18n.Diagnostic("Enter one to twenty valid OpenNap names.", "5744153c192a"));
        var requested = users.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string user in requested)
            await OpenNapWire.Write(stream, 207, user, token);
        while (true)
        {
            var frame = await OpenNapWire.Read(stream, token);
            if (frame.Code is not (209 or 210 or 301 or 302)) continue;
            var fields = OpenNapWire.Fields(frame.Body);
            if (fields.Length == 0 || !requested.Contains(fields[0])) continue;
            update(frame.Code switch
            {
                209 => new(fields[0], "online", OpenNapWire.MediaValue(fields, 1)),
                210 => new(fields[0], "offline"),
                302 => new(fields[0], "rejected"),
                _ => new(fields[0], "subscribed")
            });
        }
    }

    internal static async Task<OpenNapRoom[]> Rooms(Stream stream, CancellationToken token)
    {
        await OpenNapWire.Write(stream, 617, "", token);
        List<OpenNapRoom> rooms = [];
        for (int i = 0; i < 1024; i++)
        {
            var frame = await OpenNapWire.Read(stream, token);
            if (frame.Code == 617) return [.. rooms];
            if (frame.Code != 618) continue;
            var room = frame.Body.Split(' ', 3, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (room.Length >= 2 && OpenNapWire.Atom(room[0]) &&
                int.TryParse(room[1], NumberStyles.None, CultureInfo.InvariantCulture, out int members))
                rooms.Add(new(room[0], members, room.Length == 3 ? room[2] : ""));
        }
        throw new IOException(I18n.Diagnostic("The OpenNap channel list exceeds the response limit.", "204fa01f84cf"));
    }

    internal static async Task<OpenNapDownload> Download(Stream index, Connect connect, string nick,
        OpenNapHit hit, string destination, CancellationToken token, bool requireFullHash = false, string? expectedSha256 = null,
        Action<string>? peerSelected = null, Action<int>? bytesWritten = null, DownloadPacer? pacer = null)
    {
        if (!OpenNapWire.Atom(hit.Nick) || !OpenNapWire.Name(hit.File) || !OpenNapWire.Hash(hit.Hash) || hit.Size < 0)
            throw new FormatException(I18n.Diagnostic("Invalid OpenNap hit.", "e8f41f9f9111"));
        await OpenNapWire.Write(index, 203, $"{hit.Nick} {OpenNapWire.Quote(hit.File)}", token);
        var endpoint = await FindSource(index, hit, token);
        peerSelected?.Invoke(endpoint.ToString());
        if (endpoint.Port == 0) throw new IOException(I18n.Diagnostic("The source can only be reached via OpenNap push.", "c9907ee37a64"));
        await using var source = await connect(endpoint, token);
        byte[] marker = new byte[1];
        await source.ReadExactlyAsync(marker, token);
        if (marker[0] != (byte)'1') throw new IOException(I18n.Diagnostic("The counterpart has rejected the OpenNap transfer.", "a20843471938"));
        await source.WriteAsync("GET"u8.ToArray(), token);
        await source.WriteAsync(Encoding.Latin1.GetBytes($"{nick} {OpenNapWire.Quote(hit.File)} 0"), token);
        byte[] expectedSize = Encoding.ASCII.GetBytes(OpenNapWire.Number(hit.Size));
        byte[] actualSize = new byte[expectedSize.Length];
        await source.ReadExactlyAsync(actualSize, token);
        if (!actualSize.AsSpan().SequenceEqual(expectedSize)) throw new IOException(I18n.Diagnostic("The file size differs from the search hit.", "945a4b8dfbfe"));

        destination = Path.GetFullPath(destination);
        string partial = destination + "." + Guid.NewGuid().ToString("N") + ".part";
        bool ownsPartial = false;
        try
        {
            using var digest = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
            using var sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var output = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
            {
                ownsPartial = true;
                long remaining = hit.Size;
                byte[] buffer = new byte[65536];
                while (remaining > 0)
                {
                    int count = (int)Math.Min(remaining, pacer?.ReadSize(buffer.Length) ?? buffer.Length);
                    if (pacer != null) await pacer.Pace(count, token);
                    await source.ReadExactlyAsync(buffer.AsMemory(0, count), token);
                    await output.WriteAsync(buffer.AsMemory(0, count), token);
                    bytesWritten?.Invoke(count);
                    digest.AppendData(buffer, 0, count);
                    sha256.AppendData(buffer, 0, count);
                    remaining -= count;
                }
            }
            if (await source.ReadAsync(marker, token) != 0) throw new IOException(I18n.Diagnostic("The source provides more bytes than announced.", "62584696d08b"));
            string hash = Convert.ToHexString(digest.GetHashAndReset()).ToLowerInvariant();
            bool fullHashVerified = hash.Equals(hit.Hash, StringComparison.OrdinalIgnoreCase);
            if ((requireFullHash || hit.Nick == "MultiTunnelDL") && !fullHashVerified)
                throw new OpenNapChecksumException("md5", hit.Hash, hash);
            string strongHash = Convert.ToHexStringLower(sha256.GetHashAndReset());
            if (expectedSha256 is not null && !strongHash.Equals(expectedSha256, StringComparison.OrdinalIgnoreCase))
                throw new OpenNapChecksumException("sha256", expectedSha256, strongHash);
            token.ThrowIfCancellationRequested();
            File.Move(partial, destination, overwrite: false);
            return new(destination, hit.Size, hash, fullHashVerified)
            { Sha256 = strongHash, ExpectedSha256Verified = expectedSha256 is not null, PeerEndpoint = endpoint.ToString() };
        }
        finally
        {
            if (ownsPartial && File.Exists(partial)) File.Delete(partial);
        }
    }

    private static async Task<IPEndPoint> FindSource(Stream stream, OpenNapHit hit, CancellationToken token)
    {
        for (int i = 0; i < 64; i++)
        {
            var frame = await OpenNapWire.Read(stream, token);
            if (frame.Code is 206 or 620)
            {
                var rejected = OpenNapWire.Fields(frame.Body);
                if (rejected.Length < 2 || !rejected[0].Equals(hit.Nick, StringComparison.OrdinalIgnoreCase) ||
                    !rejected[1].Equals(hit.File, StringComparison.OrdinalIgnoreCase)) continue;
                if (frame.Code == 620 && OpenNapWire.MediaValue(rejected, 3) is > 0 and var slots)
                    throw new OpenNapUploadLimitException(hit.Nick, slots);
                break;
            }
            if (frame.Code != 204) continue;
            var fields = OpenNapWire.Fields(frame.Body);
            if (fields.Length >= 5 && fields[0].Equals(hit.Nick, StringComparison.OrdinalIgnoreCase) &&
                fields[3].Equals(hit.File, StringComparison.OrdinalIgnoreCase) &&
                fields[4].Equals(hit.Hash, StringComparison.OrdinalIgnoreCase) &&
                uint.TryParse(fields[1], out uint address) && ushort.TryParse(fields[2], out ushort port))
                return new(OpenNapWire.Address(address), port);
        }
        throw new IOException(I18n.Diagnostic("The OpenNap file source is not available.", "4df2ede7b8df"));
    }

    internal static async Task<Stream> Loopback(IPEndPoint endpoint, CancellationToken token)
    {
        if (!IPAddress.IsLoopback(endpoint.Address)) throw new IOException(I18n.Diagnostic("The local OpenNap path is limited to loopback.", "d0e69afdf237"));
        OfflineTestGuard.RequireLive();
        var client = new TcpClient(AddressFamily.InterNetwork);
        try
        {
            client.NoDelay = true;
            await client.ConnectAsync(endpoint.Address, endpoint.Port, token);
            return new NetworkStream(client.Client, ownsSocket: true);
        }
        catch { client.Dispose(); throw; }
    }
}
