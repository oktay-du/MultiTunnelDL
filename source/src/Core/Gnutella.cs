using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

internal static partial class Gnutella
{
    internal const string Source = "Gnutella Classic";
    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
    private const int HeaderSize = 23;
    private const byte Query = 0x80, QueryHit = 0x81, Bye = 0x02, QueryRouting = 0x30;

    internal sealed record FileLink(IPEndPoint? Peer, string Name, long Size, string Sha1, uint? Index = null,
        string? PushId = null, IPEndPoint[]? PushProxies = null, string? TigerRoot = null)
    {
        internal string Identity => PushId ?? Peer!.ToString();
        internal string Link => FormattableString.Invariant(
            $"gnutella://{(PushId is null ? Peer!.ToString() : "push")}/file/{Size}/{Sha1}{(TigerRoot is null ? "" : "." + TigerRoot)}/{Uri.EscapeDataString(Name)}{(Index is uint id ? "/" + id.ToString(CultureInfo.InvariantCulture) : "")}{(PushId is null ? "" : "/" + PushId)}");
        internal string Digest => Convert.ToHexStringLower(DecodeSha1(Sha1));
        internal string Key => FormattableString.Invariant($"gnutella:{Sha1}:{Size}");
        private string HttpAuthority => PushId is null ? Peer!.ToString() : CallbackHost;
        internal Uri DownloadUri => new($"http://{HttpAuthority}/uri-res/N2R?urn:sha1:{Sha1}");
        internal Uri ThexUri => new($"http://{HttpAuthority}/uri-res/N2X?urn:sha1:{Sha1}");
        internal Uri? LegacyDownloadUri => Index is uint id ?
            new(FormattableString.Invariant($"http://{HttpAuthority}/get/{id}/{Uri.EscapeDataString(Name)}")) : null;
    }

    internal static FileLink Parse(string value)
    {
        if (value.Length > 4096 || value.Any(char.IsControl) || !Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            uri.Scheme != "gnutella" || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0)
            throw new FormatException(I18n.Diagnostic("A Gnutella file link with size and SHA-1 is expected.", "0fe12e29d8c3"));
        IPEndPoint? peer = null;
        if (uri.Host != "push" || uri.Port != -1)
        {
            if (!IPAddress.TryParse(uri.Host, out var address) || !PublicPeer(address, uri.Port))
                throw new FormatException(I18n.Diagnostic("The Gnutella file link needs a public IPv4 peer or push identifier.", "383fc4907360"));
            peer = new(address, uri.Port);
        }
        var path = uri.AbsolutePath.Split('/');
        if (!(peer is null ? path.Length == 7 : path.Length is 5 or 6) || path[1] != "file" ||
            !long.TryParse(path[2], NumberStyles.None, CultureInfo.InvariantCulture, out var size) ||
            path[4].Length == 0)
            throw new FormatException(I18n.Diagnostic("The Gnutella file link contains invalid file data.", "3cb8e35d8850"));
        var hashes = path[3].Split('.', 2);
        if (!ValidSha1(hashes[0]) || hashes.Length == 2 && !ValidTigerRoot(hashes[1]))
            throw new FormatException(I18n.Diagnostic("The Gnutella file link contains an invalid SHA-1 or Tiger checksum.", "b4ce0576a4c6"));
        var name = Uri.UnescapeDataString(path[4]);
        if (!ValidName(name)) throw new FormatException(I18n.Diagnostic("The Gnutella filename contains invalid characters.", "f4e7be06d411"));
        uint? index = path.Length == 5 ? null : uint.TryParse(path[5], NumberStyles.None, CultureInfo.InvariantCulture, out var id)
            ? id : throw new FormatException(I18n.Diagnostic("The Gnutella file index is invalid.", "8e07fbb86f82"));
        string? push = null;
        if (peer is null)
        {
            if (!ValidPushId(path[6]) || index == FirewallToFirewallIndex)
                throw new FormatException(I18n.Diagnostic("The Gnutella push identifier or the TCP file index is invalid.", "73d96c6167c8"));
            push = path[6].ToUpperInvariant();
        }
        return new(peer, name, size, hashes[0].ToUpperInvariant(), index, push,
            TigerRoot: hashes.Length == 2 ? hashes[1].ToUpperInvariant() : null);
    }

    internal const int MaximumSavedAlternates = 8;

    internal static FileLink[] FileAlternates(FileLink selected, IEnumerable<string> links, bool requireMatch)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal) { selected.Identity };
        var results = new List<FileLink>(MaximumSavedAlternates);
        foreach (var link in links.Take(MaximumSavedAlternates))
        {
            FileLink candidate;
            if (string.IsNullOrWhiteSpace(link))
            {
                if (requireMatch) throw new FormatException(I18n.Diagnostic("A Gnutella replacement source does not contain a file link.", "8d96e3ea12d0"));
                continue;
            }
            try { candidate = Parse(link); }
            catch (FormatException) when (!requireMatch) { continue; }
            if (!SameContent(selected, candidate))
            {
                if (requireMatch) throw new FormatException(I18n.Diagnostic("A Gnutella replacement source reports a different file size or conflicting checksums.", "35923e9e61fb"));
                continue;
            }
            if (seen.Add(candidate.Identity)) results.Add(candidate);
        }
        return [.. results];
    }

    internal static bool SameContent(FileLink left, FileLink right) => left.Size == right.Size && left.Sha1 == right.Sha1 &&
        (left.TigerRoot is null || right.TigerRoot is null || left.TigerRoot == right.TigerRoot);

    internal static Task<FileLink[]> Search(Stream stream, string term, CancellationToken token, OobQuery? oob = null)
    {
        byte[] query = Encoding.UTF8.GetBytes(term);
        if (query.Length > 230 || term.Any(char.IsControl) || string.IsNullOrWhiteSpace(term))
            throw new FormatException(I18n.Diagnostic("The Gnutella search term may contain up to 230 UTF-8 bytes.", "28f2faeaede7"));
        // Mark, firewalled, leaf-guided, binary hash support and OOB. The low byte limits replies.
        return Search(stream, oob is null ? [0, 0, .. query, 0] :
            [0xdc, 64, .. query, 0, 0xc3, 0x82, (byte)'S', (byte)'O', 0x40], token, oob: oob);
    }

    internal static async Task<FileLink[]> SearchByHash(Stream stream, FileLink file, CancellationToken token,
        bool exactPushSource = false)
    {
        byte[] urns = Encoding.ASCII.GetBytes($"urn:sha1:{file.Sha1}\u001curn:sha1:");
        return await Search(stream, [0, 0, (byte)'\\', 0, .. urns], token, peer =>
            SameContent(peer, file) && (!exactPushSource || peer.PushId == file.PushId),
            firstMatch: exactPushSource);
    }

    private static async Task<FileLink[]> Search(Stream stream, byte[] query, CancellationToken token,
        Func<FileLink, bool>? match = null, bool firstMatch = false, OobQuery? oob = null)
    {
        using var handshake = CancellationTokenSource.CreateLinkedTokenSource(token);
        handshake.CancelAfter(TimeSpan.FromSeconds(12));
        await ConnectLeaf(stream, handshake.Token, vendorMessages: oob is not null);
        byte[] id = oob?.Id ?? RandomNumberGenerator.GetBytes(16);
        if (oob is not null) await stream.WriteAsync(OobSupportedMessages(), handshake.Token);
        await stream.WriteAsync(Frame(id, Query, 2, query), handshake.Token);
        oob?.MarkSent();
        using var results = CancellationTokenSource.CreateLinkedTokenSource(token);
        results.CancelAfter(TimeSpan.FromSeconds(10));
        var hits = new Dictionary<string, FileLink>(StringComparer.Ordinal);
        var header = new byte[HeaderSize];
        try
        {
            for (int packet = 0; packet < 256 && hits.Count < 200; packet++)
            {
                await stream.ReadExactlyAsync(header, results.Token);
                uint length = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(19));
                if (length > 64 * 1024) throw new InvalidDataException(I18n.Diagnostic("Gnutella message exceeds the size limit.", "7ca6e9b3dae9"));
                byte[] body = new byte[length];
                await stream.ReadExactlyAsync(body, results.Token);
                if (header[16] == Bye) break;
                if (!header.AsSpan(0, 16).SequenceEqual(id)) continue;
                if (oob is not null && IsVendorMessage(header[16]) && IsVendorBody(body, "BEAR"u8, 11, 1))
                {
                    await stream.WriteAsync(OobSearchStatus(id, (ushort)Math.Min(oob.KeptHits, 0xfffe)), results.Token);
                    continue;
                }
                if (header[16] != QueryHit) continue;
                var files = ReadHits(body, includePush: true);
                oob?.RecordHits(files);
                foreach (var hit in files)
                {
                    if (match is not null && !match(hit)) continue;
                    if (firstMatch) return [hit];
                    hits.TryAdd(hit.Key + "|" + hit.Identity, hit);
                    if (hits.Count == 200) break;
                }
            }
        }
        catch (EndOfStreamException) { token.ThrowIfCancellationRequested(); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && results.IsCancellationRequested) { }
        if (oob is not null && !token.IsCancellationRequested)
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
            stop.CancelAfter(TimeSpan.FromMilliseconds(500));
            try { await stream.WriteAsync(OobSearchStatus(id, ushort.MaxValue), stop.Token); }
            catch (Exception error) when (error is IOException or SocketException or OperationCanceledException)
            { token.ThrowIfCancellationRequested(); }
        }
        return hits.Values.ToArray();
    }

    internal static async Task<bool?> ConnectLeaf(Stream stream, CancellationToken token, byte[]? routingPatch = null,
        bool vendorMessages = false)
    {
        var greeting = Encoding.ASCII.GetBytes("GNUTELLA CONNECT/0.6\r\nUser-Agent: MultiTunnelDL\r\nX-Ultrapeer: False\r\n" +
            "Accept: application/x-gnutella-packets\r\nX-Query-Routing: 0.1\r\n" +
            (vendorMessages ? "Vendor-Message: 0.2\r\n" : "") + "\r\n");
        await stream.WriteAsync(greeting, token);
        var response = await ReadHeaders(stream, token);
        var status = response[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (status.Length < 2 || status[0] != "GNUTELLA/0.6" || status[1] != "200" ||
            response.Skip(1).Any(line => line.StartsWith("Content-Type:", StringComparison.OrdinalIgnoreCase) &&
                line.Contains("gnutella2", StringComparison.OrdinalIgnoreCase)) ||
            response.Skip(1).Any(line => line.StartsWith("Content-Encoding:", StringComparison.OrdinalIgnoreCase) &&
                !line["Content-Encoding:".Length..].Trim().Equals("identity", StringComparison.OrdinalIgnoreCase)))
            throw new IOException(I18n.Diagnostic("The Gnutella peer has rejected the uncompressed 0.6 connection.", "2175626edc43"));
        const string roleHeader = "X-Ultrapeer:";
        var role = response.Skip(1).FirstOrDefault(line => line.StartsWith(roleHeader, StringComparison.OrdinalIgnoreCase));
        bool? ultrapeerRole = role is not null && bool.TryParse(role[roleHeader.Length..].Trim(), out bool ultrapeer) ? ultrapeer : null;
        if (routingPatch is not null && ultrapeerRole == false)
            throw new IOException(I18n.Diagnostic("The configured counterpart is not a Gnutella ultrapeer.", "d17d78b5e616"));
        await stream.WriteAsync("GNUTELLA/0.6 200 OK\r\nX-Ultrapeer: False\r\n\r\n"u8.ToArray(), token);
        if (response.Skip(1).Any(line => line.StartsWith("X-Query-Routing:", StringComparison.OrdinalIgnoreCase)))
            await AnnounceRoutingTable(stream, routingPatch, token);
        else if (routingPatch is not null)
            throw new IOException(I18n.Diagnostic("The Ultrapeer did not negotiate the publication on Gnutella-QRP.", "bbec1849a15d"));
        return ultrapeerRole;
    }

    private static byte[] Frame(byte[] id, byte type, byte ttl, byte[] body)
    {
        var frame = new byte[HeaderSize + body.Length];
        id.CopyTo(frame, 0);
        frame[16] = type;
        frame[17] = ttl;
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(19), body.Length);
        body.CopyTo(frame, HeaderSize);
        return frame;
    }

    private const int RoutingBits = 14;
    private const int RoutingSlots = 1 << RoutingBits;

    private static async Task AnnounceRoutingTable(Stream stream, byte[]? entries, CancellationToken token)
    {
        byte[] reset = [0, 0, 0, 0, 0, 7];
        BinaryPrimitives.WriteInt32LittleEndian(reset.AsSpan(1), RoutingSlots);
        await stream.WriteAsync(Frame(RandomNumberGenerator.GetBytes(16), QueryRouting, 1, reset), token);
        var patch = new byte[5 + RoutingSlots / 2];
        patch[0] = 1;
        patch[1] = patch[2] = 1;
        patch[4] = 4;
        entries?.CopyTo(patch, 5);
        await stream.WriteAsync(Frame(RandomNumberGenerator.GetBytes(16), QueryRouting, 1, patch), token);
    }

    private static async Task<string[]> ReadHeaders(Stream stream, CancellationToken token)
    {
        var bytes = new byte[8192];
        for (int end = 1; end <= bytes.Length; end++)
        {
            await stream.ReadExactlyAsync(bytes.AsMemory(end - 1, 1), token);
            if (end >= 4 && bytes.AsSpan(end - 4, 4).SequenceEqual("\r\n\r\n"u8))
                return Encoding.ASCII.GetString(bytes, 0, end - 4).Split("\r\n");
        }
        throw new IOException(I18n.Diagnostic("Gnutella handshake is too long.", "77161894c768"));
    }

    internal static FileLink[] ReadHits(ReadOnlySpan<byte> payload, bool includePush = false, byte[]? requiredOobToken = null)
    {
        if (payload.Length < 27) return [];
        int count = payload[0];
        int port = BinaryPrimitives.ReadUInt16LittleEndian(payload[1..]);
        var address = new IPAddress(payload.Slice(3, 4));
        var peer = PublicPeer(address, port) ? new IPEndPoint(address, port) : null;
        if (peer is null && !includePush) return [];
        var records = payload[11..^16];
        List<FileLink> hits = [];
        for (int row = 0; row < count; row++)
        {
            if (records.Length < 10) return [];
            uint index = BinaryPrimitives.ReadUInt32LittleEndian(records);
            uint legacySize = BinaryPrimitives.ReadUInt32LittleEndian(records[4..]);
            records = records[8..];
            int nameEnd = records.IndexOf((byte)0);
            if (nameEnd < 0) return [];
            var nameBytes = records[..nameEnd];
            records = records[(nameEnd + 1)..];
            int extEnd = records.IndexOf((byte)0);
            if (extEnd < 0) return [];
            var sha1 = ReadUrn(records[..extEnd], out long? extendedSize, out string? tigerRoot);
            records = records[(extEnd + 1)..];
            if (sha1 is null || legacySize == uint.MaxValue && extendedSize is null || nameBytes.Length is 0 or > 512) continue;
            var name = Encoding.UTF8.GetString(nameBytes);
            if (ValidName(name)) hits.Add(new(peer, name, extendedSize ?? legacySize, sha1, index, TigerRoot: tigerRoot));
        }
        if (requiredOobToken is not null && !HasOobToken(records, requiredOobToken)) return [];
        bool pushOnly = records.Length >= 7 && records[4] >= 2 && (records[5] & records[6] & 1) != 0;
        bool direct = !pushOnly && peer is not null;
        if (!includePush || records.Length < 7 || records[4] < 2 || records[4] > records.Length - 5)
            return direct ? [.. hits] : [];
        string client = Convert.ToHexString(payload[^16..]);
        if (!ValidPushId(client)) return direct ? [.. hits] : [];
        var proxies = ReadPushProxies(records);
        if (!pushOnly && proxies.Length == 0) return direct ? [.. hits] : [];
        var pushed = hits.Where(hit => hit.Index != FirewallToFirewallIndex)
            .Select(hit => hit with { Peer = null, PushId = client, PushProxies = proxies }).ToArray();
        return direct ? [.. hits, .. pushed] : pushed;
    }

    private static string? ReadUrn(ReadOnlySpan<byte> extensions, out long? size, out string? tigerRoot)
    {
        string? digest = null;
        size = null;
        tigerRoot = null;
        while (!extensions.IsEmpty)
        {
            string? value;
            string? root;
            if (extensions[0] == 0xc3)
            {
                if (!ReadGgep(extensions[1..], out var consumed, out value, out var largeFile, out root)) return null;
                if (largeFile is not null)
                {
                    if (size is not null && size != largeFile) return null;
                    size = largeFile;
                }
                extensions = extensions[(consumed + 1)..];
            }
            else
            {
                int separator = extensions.IndexOf((byte)0x1c);
                value = TextUrn(Encoding.ASCII.GetString(separator < 0 ? extensions : extensions[..separator]), out root);
                extensions = separator < 0 ? [] : extensions[(separator + 1)..];
            }
            if (value is null) continue;
            if (digest is not null && !digest.Equals(value, StringComparison.OrdinalIgnoreCase)) return null;
            digest = value;
            if (root is not null)
            {
                if (tigerRoot is not null && tigerRoot != root) return null;
                tigerRoot = root;
            }
        }
        return digest;
    }

    private static string? TextUrn(string entry) => TextUrn(entry, out _);

    private static string? TextUrn(string entry, out string? tigerRoot)
    {
        tigerRoot = null;
        if (entry.StartsWith("urn:", StringComparison.OrdinalIgnoreCase)) entry = entry[4..];
        string? hash = null;
        if (entry.StartsWith("sha1:", StringComparison.OrdinalIgnoreCase)) hash = entry[5..];
        if (entry.StartsWith("bitprint:", StringComparison.OrdinalIgnoreCase))
        {
            var values = entry[9..].Split('.', 2);
            if (values.Length != 2 || !ValidSha1(values[0]) || !ValidTigerRoot(values[1])) return null;
            tigerRoot = values[1].ToUpperInvariant();
            return values[0].ToUpperInvariant();
        }
        return hash is not null && ValidSha1(hash) ? hash.ToUpperInvariant() : null;
    }

    internal static bool PublicPeer(IPAddress address, int port) => address.AddressFamily == AddressFamily.InterNetwork &&
        port is > 0 and <= ushort.MaxValue and not 53 && Engine.IsPublicTrackerAddress(address);

    internal static bool ValidName(string name) => name.Length is > 0 and <= 260 && name is not ("." or "..") &&
        !name.Any(char.IsControl) && !name.Contains('/') && !name.Contains('\\');

    private static bool ValidSha1(string value) => value.Length == 32 && value.All(c => Alphabet.Contains(char.ToUpperInvariant(c)));

    internal static bool ValidTigerRoot(string value) => value.Length == 39 &&
        value.All(c => Alphabet.Contains(char.ToUpperInvariant(c))) && (Alphabet.IndexOf(char.ToUpperInvariant(value[^1])) & 7) == 0;

    internal static byte[] Sha1Bytes(string value)
    {
        value = value.Trim();
        if (value.Length == 40 && value.All(Uri.IsHexDigit)) return Convert.FromHexString(value);
        if (ValidSha1(value)) return DecodeSha1(value.ToUpperInvariant());
        if (TextUrn(value) is string urn) return DecodeSha1(urn);
        throw new FormatException(I18n.Diagnostic("Specify a SHA-1 URN, 32 Base32 characters or 40 Hex characters.", "b74f17289382"));
    }

    private static byte[] DecodeSha1(string text)
    {
        var hash = new byte[20];
        int index = 0, bits = 0, value = 0;
        foreach (char character in text)
        {
            value = (value << 5) | Alphabet.IndexOf(character);
            bits += 5;
            if (bits >= 8)
            {
                bits -= 8;
                hash[index++] = (byte)(value >> bits);
            }
        }
        return hash;
    }
}
