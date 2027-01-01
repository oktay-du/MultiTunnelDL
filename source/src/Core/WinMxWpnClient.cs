using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record WinMxWpnPeer(string Primary, string Nickname, ushort ClientId);
public sealed record WinMxWpnHit(string Name, string RemotePath, string Nickname, string UserId, string Hash,
    long Size, string Queue, string Primary)
{
    public string Category => ContentCategories.Classify(Name, null);

    internal string? GroupableHash => Size > 16 && Hash.Length == 40 && Hash.All(char.IsAsciiHexDigit) &&
        Hash.AsSpan(0, 32).IndexOfAnyExcept('0') >= 0 ? Hash.ToLowerInvariant() : null;

    [System.Text.Json.Serialization.JsonIgnore]
    public string GroupKey => GroupableHash is string digest ? $"winmx-wpn:{digest}:{Size}" : $"winmx-wpn|{Primary}|{UserId}|{Nickname}|{RemotePath}";
}
public sealed record WinMxWpnSearchGroup(string Id, string Name, long Size, string? MxHash, WinMxWpnHit[] Sources);
public sealed record WinMxWpnRoom(string Name, string Topic, uint Users, uint Limit);

internal sealed class WinMxWpnClient(WinMxWpnWire wire)
{
    private const ushort Login = 0x03e9, LoginAccepted = 0x0460, Rename = 0x038d, QueueStatus = 0x0384;
    private const ushort Query = 0x1771, QueryStop = 0x1775, QueryHit = 0x177a;
    private const ushort RequestRooms = 0x238d, RoomInfo = 0x238e;
    private const ushort RequestFile = 0x1f41, FileReady = 0x1fc2, FileQueued = 0x1fcc, FileRejected = 0x1fa4;
    private const int MaxFrames = 576;

    internal WinMxWpnPeer Peer { get; private set; } = null!;

    internal static bool ValidNickname(string name) =>
        name.Length is > 0 and <= 32 && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');

    internal static async Task<WinMxWpnClient> Connect(Stream stream, IPEndPoint primary, string nickname, CancellationToken token)
    {
        if (!ValidNickname(nickname)) throw new FormatException(I18n.Diagnostic("For WPN, select a name with up to 32 ASCII characters.", "ece3b287be7e"));
        var greeting = new byte[1];
        await stream.ReadExactlyAsync(greeting, token);
        if (greeting[0] != 0x31) throw new InvalidDataException(I18n.Diagnostic("The chosen primary did not send a WPN greeting.", "ff303d8a936d"));
        await stream.WriteAsync(WinMxWpnCipher.KeyBlock(0x52), token);
        var key = new byte[16];
        await stream.ReadExactlyAsync(key, token);
        if (!WinMxWpnCipher.ReadSecondaryServerKeys(key, out uint send, out uint receive))
            throw new InvalidDataException(I18n.Diagnostic("The WPN primary sent an invalid key block.", "da95c4997bfb"));
        var wire = new WinMxWpnWire(stream, new(send), new(receive));
        var session = new WinMxWpnClient(wire);
        byte[] login = [.. Text(nickname), 0, 0, 0, 0, 0];
        await wire.Write(Login, login, token);
        var (type, response) = await wire.Read(token);
        if (type != LoginAccepted || response.Length != 2)
            throw new IOException(I18n.Diagnostic("The WPN primary has rejected the secondary application.", "b2e10edc1a16"));
        ushort id = BinaryPrimitives.ReadUInt16LittleEndian(response);
        string assigned = FormattableString.Invariant($"{nickname}_{id:D5}");
        session.Peer = new(primary.ToString(), assigned, id);
        await wire.Write(QueueStatus, "9000 0 in queue (0 of 0 available)\0"u8.ToArray(), token);
        await wire.Write(Rename, [.. Text(assigned), 0], token);
        return session;
    }

    internal async Task<WinMxWpnHit[]> Search(byte[] query, CancellationToken token)
    {
        uint identity = BinaryPrimitives.ReadUInt32LittleEndian(query);
        await wire.Write(Query, query, token);
        var hits = new Dictionary<(string Hash, string User, string RemotePath), WinMxWpnHit>();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(9));
        try
        {
            for (int count = 0; count < MaxFrames && hits.Count < 200; count++)
            {
                var (type, data) = await wire.Read(deadline.Token);
                if (type == QueryHit && DecodeHit(data, identity, Peer.Primary) is { } hit)
                    hits.TryAdd((hit.Hash, hit.Nickname, hit.RemotePath), hit);
            }
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !token.IsCancellationRequested) { }
        catch (EndOfStreamException) when (hits.Count > 0) { token.ThrowIfCancellationRequested(); }
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        stop.CancelAfter(TimeSpan.FromMilliseconds(500));
        try { await wire.Write(QueryStop, query[..4], stop.Token); }
        catch (Exception error) when (error is IOException or OperationCanceledException)
        { token.ThrowIfCancellationRequested(); }
        return [.. hits.Values];
    }

    internal async Task<WinMxWpnRoom[]> Rooms(CancellationToken token)
    {
        await wire.Write(RequestRooms, [0, 0], token);
        var rooms = new Dictionary<string, WinMxWpnRoom>(StringComparer.OrdinalIgnoreCase);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(9));
        try
        {
            for (int count = 0; count < MaxFrames && rooms.Count < 500; count++)
            {
                var (type, data) = await wire.Read(deadline.Token);
                if (type == RoomInfo && DecodeRoom(data) is { } room)
                    rooms.TryAdd(room.Name, room);
            }
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !token.IsCancellationRequested) { }
        catch (EndOfStreamException) when (rooms.Count > 0) { token.ThrowIfCancellationRequested(); }
        return rooms.Values.OrderByDescending(room => room.Users).ThenBy(room => room.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal static byte[] SearchBody(string term)
    {
        term = term.Trim();
        if (term.Length is < 1 or > 128 || term.Any(c => char.IsControl(c) || c > byte.MaxValue))
            throw new FormatException(I18n.Diagnostic("Enter a WPN search term with up to 128 characters in the Latin-1 character set.", "b822327f3506"));
        byte[] query = new byte[10 + term.Length];
        RandomNumberGenerator.Fill(query.AsSpan(0, 4));
        Encoding.Latin1.GetBytes(term, query.AsSpan(8));
        return query;
    }

    internal static WinMxWpnHit? DecodeHit(ReadOnlySpan<byte> body, uint query, string primary)
    {
        if (body.Length < 47 || BinaryPrimitives.ReadUInt32LittleEndian(body) != query) return null;
        uint userAddress = BinaryPrimitives.ReadUInt32LittleEndian(body[4..]);
        ushort userPort = BinaryPrimitives.ReadUInt16LittleEndian(body[8..]);
        string userId = FormattableString.Invariant($"{userAddress:x8}{userPort:x4}");
        var fields = body[15..];
        if (!TakeText(ref fields, 1024, out string remote) || remote.Length == 0 || fields.Length < 25) return null;
        var hash = fields[..20];
        uint size = BinaryPrimitives.ReadUInt32LittleEndian(fields[20..]);
        if (BinaryPrimitives.ReadUInt32LittleEndian(hash[16..]) != size) return null;
        int details = fields[24] == 0x0b ? 16 : 5;
        if (fields.Length < 25 + details) return null;
        fields = fields[(25 + details)..];
        if (!TakeText(ref fields, 80, out string nickname) || nickname.Length == 0 ||
            !TakeText(ref fields, 240, out string queue)) return null;
        string name = remote[(Math.Max(remote.LastIndexOf('\\'), remote.LastIndexOf('/')) + 1)..];
        if (!Gnutella.ValidName(name)) return null;
        return new(name, remote, nickname, userId, Convert.ToHexStringLower(hash), size, queue, primary);
    }

    internal async Task<IPEndPoint> GetFilePeer(WinMxWpnHit hit, CancellationToken token)
    {
        if (!hit.Primary.Equals(Peer.Primary, StringComparison.OrdinalIgnoreCase))
            throw new WinMxWpnTransferException("stale_primary", I18n.Diagnostic("Find the WPN hit again at the currently selected primary.", "cfa3d7f25514"));
        await wire.Write(RequestFile, [.. Text("WinMX " + hit.UserId), 0, .. Text(hit.Nickname), 0, .. Text(hit.RemotePath), 1, 0], token);
        for (int index = 0; index < 128; index++)
        {
            var (type, body) = await wire.Read(token);
            if (type == FileReady && FileEndpoint(body, Peer.Nickname, hit) is { } endpoint) return endpoint;
            ReadOnlySpan<byte> signal = body;
            if (type is FileQueued or FileRejected && TakeMatchingFile(ref signal, hit))
                throw type == FileQueued
                    ? new WinMxWpnTransferException("peer_queued", I18n.Diagnostic("The WPN source has added the call, and a free upload space is still pending.", "2dda55be5b49"))
                    : new WinMxWpnTransferException("peer_rejected", I18n.Diagnostic("The WPN source has rejected the file retrieval.", "f4fc83e65f8d"));
        }
        throw new WinMxWpnTransferException("peer_not_confirmed", I18n.Diagnostic("The WPN primary has not confirmed a suitable file source.", "310dceaa4c4a"));
    }

    internal static IPEndPoint? FileEndpoint(ReadOnlySpan<byte> body, string ourName, WinMxWpnHit hit)
    {
        if (!TakeText(ref body, 80, out var recipient) || !recipient.Equals(ourName, StringComparison.OrdinalIgnoreCase) ||
            !TakeMatchingFile(ref body, hit) || body.Length < 6) return null;
        var address = new IPAddress(body[..4]);
        int port = BinaryPrimitives.ReadUInt16LittleEndian(body[4..]);
        if (port == 0) throw new WinMxWpnTransferException("peer_callback_required", I18n.Diagnostic("The WPN-Peer is only accessible by return connection.", "f54fe2891372"));
        if (!Gnutella.PublicPeer(address, port))
            throw new WinMxWpnTransferException("peer_address_invalid", I18n.Diagnostic("The WPN primary does not report a valid public file peer.", "3fc31458b735"));
        return new(address, port);
    }

    private static bool TakeMatchingFile(ref ReadOnlySpan<byte> body, WinMxWpnHit hit) =>
        TakeText(ref body, 24, out var identity) && (identity.Equals("WinMX " + hit.UserId, StringComparison.OrdinalIgnoreCase) ||
            identity.Equals(hit.UserId, StringComparison.OrdinalIgnoreCase)) &&
        TakeText(ref body, 80, out var nickname) && nickname.Equals(hit.Nickname, StringComparison.OrdinalIgnoreCase) &&
        TakeText(ref body, 1024, out var name) && name == hit.RemotePath;

    internal static WinMxWpnRoom? DecodeRoom(ReadOnlySpan<byte> body)
    {
        if (body.Length < 10) return null;
        uint users = BinaryPrimitives.ReadUInt32LittleEndian(body);
        uint limit = BinaryPrimitives.ReadUInt32LittleEndian(body[4..]);
        body = body[8..];
        if (!TakeText(ref body, 180, out string name) || name.Length == 0 ||
            !TakeText(ref body, 1200, out string topic)) return null;
        return new(name, topic, users, limit);
    }

    private static bool TakeText(ref ReadOnlySpan<byte> fields, int maxBytes, out string value)
    {
        value = "";
        int end = fields.IndexOf((byte)0);
        if (end < 0 || end > maxBytes) return false;
        value = Encoding.Latin1.GetString(fields[..end]);
        fields = fields[(end + 1)..];
        return !value.Any(char.IsControl);
    }

    private static byte[] Text(string value) => Encoding.Latin1.GetBytes(value);

}
