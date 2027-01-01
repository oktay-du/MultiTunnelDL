using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace MultiTunnelDL.Core;

public sealed record AresConnectReceipt(string Supernode, string Nickname);
public sealed record AresSearchFile(string Name, long Size, string Sha1, string Link, string? Peer, string Nickname,
    string? Language = null, int? Width = null, int? Height = null)
{
    public string? Artist { get; init; }
}

internal sealed class AresSupernode(AresWire wire, IPEndPoint server)
{
    private const byte Prelogin = 90, PlainSession = 60, Busy = 59, Login = 0, LoginAccepted = 1, AssignedNickname = 5;
    private const byte SearchRequest = 9, StopSearch = 12, SearchHit = 18, SearchFinished = 19;
    internal AresConnectReceipt Receipt { get; private set; } = null!;

    internal static async Task<AresSupernode> Connect(Stream stream, IPEndPoint server, string nickname, CancellationToken token)
    {
        var wire = new AresWire(stream, 16 * 1024);
        var connection = new AresSupernode(wire, server);
        await wire.Write(Prelogin, [6, 6, 5], token);
        var (prelogin, payload) = await wire.Read(token);
        if (prelogin == Busy) throw new IOException(I18n.Diagnostic("The Ares supernode reports a busy registration.", "c0ba684657b9"));
        if (prelogin != PlainSession || payload.Length is < 21 or > 2048)
            throw new IOException(I18n.Diagnostic("The Ares supernode did not confirm the supported login mode.", "1d10f663789f"));
        await wire.Write(Login, LoginBytes(nickname), token);
        var (accepted, _) = await wire.Read(token);
        if (accepted != LoginAccepted) throw new IOException(I18n.Diagnostic("The Ares supernode has refused to sign up.", "e3b70a6efeff"));
        connection.Receipt = new(server.ToString(), nickname);
        return connection;
    }

    internal static byte[] LoginBytes(string nickname) =>
        [
            .. "00000000000000000000"u8,
            0, 0, 0, 0, 0, 0, 0, 0,
            .. Encoding.ASCII.GetBytes(nickname), 0,
            .. RandomNumberGenerator.GetBytes(16), 0, 0,
            .. "MultiTunnelDL\0"u8,
            0, 0, 0, 0
        ];

    internal static byte[] QueryBytes(string query, ushort identity)
    {
        if (query.Length is < 1 or > 230 || query.Any(char.IsControl))
            throw new FormatException(I18n.Diagnostic("Enter a Ares search term with up to 230 characters.", "e8c6b803b4c1"));
        string folded = new([.. query.ToLowerInvariant().Normalize(NormalizationForm.FormD)
            .Where(c => char.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)]);
        var words = Regex.Matches(folded, "[a-z0-9][a-z0-9'&-]*")
            .Select(word => word.Value.Length > 20 ? word.Value[..20] : word.Value)
            .Where(word => word.Length >= 2).Distinct(StringComparer.Ordinal).Take(8).ToArray();
        if (words.Length == 0) throw new FormatException(I18n.Diagnostic("The Ares search requires a word with at least two letters or digits.", "ea4d3421207d"));
        using var message = new MemoryStream(200);
        using var writer = new BinaryWriter(message);
        writer.Write((byte)0);
        writer.Write((byte)15);
        writer.Write(identity);
        foreach (string word in words)
        {
            byte[] bytes = Encoding.ASCII.GetBytes(word);
            writer.Write((byte)20);
            writer.Write((byte)bytes.Length);
            writer.Write(KeywordHash(bytes));
            writer.Write(bytes);
        }
        return message.ToArray();
    }

    private static ushort KeywordHash(ReadOnlySpan<byte> word)
    {
        uint slots = 0;
        for (int index = 0; index < word.Length; index++) slots ^= (uint)word[index] << (8 * (index % 4));
        return (ushort)(unchecked(slots * 0x4f1bbcdcu) >> 16);
    }

    internal async Task<AresSearchFile[]> Search(byte[] query, CancellationToken token)
    {
        ushort id = BinaryPrimitives.ReadUInt16LittleEndian(query.AsSpan(2));
        await wire.Write(SearchRequest, query, token);
        var found = new Dictionary<(string Sha1, long Size, string Source), AresSearchFile>();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            for (int count = 0; count < 512 && found.Count < 200; count++)
            {
                var (type, body) = await wire.Read(deadline.Token);
                if (type == SearchHit && DecodeHit(body, id) is { } hit)
                    found.TryAdd((hit.Sha1, hit.Size, hit.Peer ?? hit.Nickname), hit);
                if (type == SearchFinished && body.Length >= 3 && BinaryPrimitives.ReadUInt16LittleEndian(body) == id) break;
                if (type == AssignedNickname) ReadNickname(body);
            }
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !token.IsCancellationRequested) { }
        catch (EndOfStreamException) when (found.Count != 0) { token.ThrowIfCancellationRequested(); }
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        stop.CancelAfter(TimeSpan.FromMilliseconds(700));
        try { await wire.Write(StopSearch, query.AsSpan(2, 2).ToArray(), stop.Token); }
        catch (Exception error) when (error is IOException or System.Net.Sockets.SocketException or OperationCanceledException)
        { token.ThrowIfCancellationRequested(); }
        return [.. found.Values];
    }

    internal static AresSearchFile? DecodeHit(ReadOnlySpan<byte> body, ushort id)
    {
        if (body.Length < 49 || body[0] != 0 || BinaryPrimitives.ReadUInt16LittleEndian(body[1..]) != id) return null;
        var address = new IPAddress(body[9..13]);
        int port = BinaryPrimitives.ReadUInt16LittleEndian(body[13..]);
        IPEndPoint? peer = Gnutella.PublicPeer(address, port) ? new(address, port) : null;
        var fields = body[16..];
        try
        {
            string nick = AresLink.TakeText(ref fields, 128);
            if (fields.Length < 32 || nick.Length == 0) return null;
            byte mime = fields[5];
            long size = BinaryPrimitives.ReadUInt32LittleEndian(fields[6..]);
            var hash = fields[10..30];
            if (hash.IndexOfAnyExcept((byte)0) < 0) return null;
            fields = fields[30..];
            string extension = AresLink.TakeText(ref fields, 16);
            if (extension.Length < 2 || extension[0] != '.' || extension.Skip(1).Any(c => !char.IsAsciiLetterOrDigit(c))) return null;
            string title = "", artist = "";
            if (!fields.IsEmpty && fields[0] == 1) { fields = fields[1..]; title = AresLink.TakeText(ref fields, 512); }
            if (!fields.IsEmpty && fields[0] == 2) { fields = fields[1..]; artist = AresLink.TakeText(ref fields, 512); }
            if (!fields.IsEmpty && fields[0] == 3) { fields = fields[1..]; _ = AresLink.TakeText(ref fields, 512); }
            int? width = null, height = null;
            string? name = null, language = null;
            if (!fields.IsEmpty && fields[0] == 4)
            {
                int skip = mime switch { 1 => 7, 5 or 7 => 9, _ => 1 };
                if (fields.Length < skip) return null;
                if (skip == 9)
                {
                    width = BinaryPrimitives.ReadUInt16LittleEndian(fields[1..]);
                    height = BinaryPrimitives.ReadUInt16LittleEndian(fields[3..]);
                }
                fields = fields[skip..];
                for (int item = 0; fields.Length > 1 && item < 40; item++)
                {
                    byte tag = fields[0];
                    fields = fields[1..];
                    string value = AresLink.TakeText(ref fields, 1024);
                    switch (tag)
                    {
                        case 4: language = value; break;
                        case 16: name = value; break;
                        case 18 when long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long extended):
                            size = extended;
                            break;
                    }
                }
            }
            if (name is null && title.Length != 0) name = (artist.Length == 0 ? title : artist + " - " + title) + extension;
            if (size <= 0 || name is null || !ArchiveExtraction.IsSafeFileName(name)) return null;
            return new(name, size, Convert.ToHexStringLower(hash), AresLink.EncodeFile(name, size, hash, peer is null ? [] : [peer]),
                peer?.ToString(), nick, language, width, height) { Artist = artist.Length == 0 ? null : artist };
        }
        catch (FormatException) { return null; }
    }

    private void ReadNickname(ReadOnlySpan<byte> fields)
    {
        try
        {
            string name = AresLink.TakeText(ref fields, 80);
            if (name.Length > 0) Receipt = new(server.ToString(), name);
        }
        catch (FormatException) { }
    }

}
