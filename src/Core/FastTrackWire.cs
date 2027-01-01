using System.Buffers.Binary;
using System.Net;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record FastTrackPeerFile(string Name, long Size, string Hash, string? Endpoint, string? Nickname,
    string? Title = null, string? Language = null, int? Height = null, int? Year = null, int? BitrateKbps = null, string? Link = null)
{
    public string? FileType { get; init; }
    public string? CategoryTag { get; init; }

    public string? ContentCategory => FastTrackWire.Category(CategoryTag) ?? FastTrackWire.Category(FileType);
}
public sealed record FastTrackNodeOffer(string Endpoint, string ReportedBy, int MinutesAgo, int LoadPercent);

internal static class FastTrackWire
{
    internal const ushort NodeList = 0, NodeInfo = 2, Query = 6, QueryReply = 7, QueryEnd = 8;
    internal const byte Message = 0x4b, Ping = 0x50, Pong = 0x52;
    internal const int ResultLimit = 200;
    internal const uint InitialHeaderState = 0x51;
    private static readonly Encoding QueryEncoding = CodePagesEncodingProvider.Instance.GetEncoding(
        1252, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback) ?? Encoding.UTF8;

    internal static bool NicknameValid(string name) => name.Length is > 0 and <= 32 &&
        name.All(letter => char.IsAsciiLetterOrDigit(letter) || letter is '_' or '-');

    internal static byte[] Header(uint state, ushort type, ushort length)
    {
        byte typeLow = (byte)type, typeHigh = (byte)(type >> 8);
        byte lengthLow = (byte)length, lengthHigh = (byte)(length >> 8);
        return (state % 3) switch
        {
            0 => [Message, typeLow, typeHigh, lengthHigh, lengthLow],
            1 => [Message, typeHigh, lengthHigh, typeLow, lengthLow],
            _ => [Message, typeHigh, lengthLow, lengthHigh, typeLow]
        };
    }

    internal static (ushort Type, ushort Length) HeaderFields(uint state, ReadOnlySpan<byte> body)
    {
        if (body.Length != 4) throw Invalid();
        return (state % 3) switch
        {
            0 => (BinaryPrimitives.ReadUInt16LittleEndian(body), BinaryPrimitives.ReadUInt16BigEndian(body[2..])),
            1 => (Word(body[0], body[2]), Word(body[1], body[3])),
            _ => (Word(body[0], body[3]), Word(body[2], body[1]))
        };

        static ushort Word(byte high, byte low) => (ushort)((high << 8) | low);
    }

    internal static uint Advance(uint state, ushort type, ushort length) => state ^ ~((uint)type + length);

    internal static byte[] SearchText(string input, ushort id, string? realm)
    {
        string query = input.Trim();
        if (query.Length is < 1 or > 200 || query.Any(char.IsControl))
            throw new FormatException(I18n.Diagnostic("A FastTrack search term must be 1 to 200 characters long.", "5574a493d829"));
        byte[] bytes;
        try { bytes = QueryEncoding.GetBytes(query); }
        catch (EncoderFallbackException) { bytes = Encoding.UTF8.GetBytes(query); }
        return QueryBody(id, Realm(realm), comparison: 5, tag: 0, bytes);
    }

    internal static byte[] Locate(string hash, ushort id)
    {
        if (hash.Length != 40 || !hash.All(Uri.IsHexDigit))
            throw new FormatException(I18n.Diagnostic("Enter a FastTrack identifier with 40 hex characters.", "0541ecb8b79f"));
        return QueryBody(id, Realm(null), comparison: 0, tag: 3, Convert.FromHexString(hash));
    }

    private static byte Realm(string? realm) => realm?.Trim().ToLowerInvariant() switch
    {
        null or "" or "all" => 0xbf,
        "audio" => 0xa1,
        "video" => 0xa2,
        "images" => 0xa3,
        "documents" => 0xa4,
        "software" => 0xa5,
        _ => throw new FormatException(I18n.Diagnostic("Select for FastTrack all, audio, video, images, documents or software.", "264509801d95"))
    };

    private static byte[] QueryBody(ushort id, byte realm, byte comparison, byte tag, byte[] value)
    {
        byte[] query = [0, 1, 0, 0, 0, 0, 1, realm, 1, comparison, tag, .. EncodeNumber((uint)value.Length), .. value];
        BinaryPrimitives.WriteUInt16BigEndian(query.AsSpan(2), ResultLimit);
        BinaryPrimitives.WriteUInt16BigEndian(query.AsSpan(4), id);
        return query;
    }

    private static byte[] EncodeNumber(uint value)
    {
        Span<byte> buffer = stackalloc byte[5];
        int start = buffer.Length - 1;
        buffer[start] = (byte)(value & 127);
        for (value >>= 7; value > 0; value >>= 7)
            buffer[--start] = (byte)(128 | (value & 127));
        return buffer[start..].ToArray();
    }

    internal static FastTrackPeerFile[] ReadSearchReply(ReadOnlySpan<byte> data, ushort id)
    {
        var packet = new Reader(data);
        packet.Take(6); // Reporting node, kept with the session receipt.
        if (packet.Word() != id) return [];
        int count = packet.Word();
        if (count > ResultLimit) throw Invalid();
        List<FastTrackPeerFile> files = [];
        Dictionary<IPEndPoint, string?> nicknames = [];
        for (int index = 0; index < count; index++)
        {
            IPEndPoint endpoint = packet.Endpoint();
            packet.Byte(); // Advertised link speed.
            string? nickname;
            if (packet.Next == 2)
            {
                packet.Byte();
                nicknames.TryGetValue(endpoint, out nickname);
            }
            else
            {
                nickname = Text(packet.Terminated(1, 96), 96);
                packet.Terminated(0, 32); // Remote network name.
                nicknames[endpoint] = nickname;
            }
            var hash = packet.Take(20);
            packet.Number(); // Historical file ID.
            long size = packet.Number();
            uint tags = packet.Number();
            if (tags > 64) throw Invalid();
            string? name = null, title = null, language = null, category = null, fileType = null;
            int? height = null, year = null, bitrate = null;
            for (int tagIndex = 0; tagIndex < tags; tagIndex++)
            {
                uint tag = packet.Number();
                uint length = packet.Number();
                if (length > 8192) throw Invalid();
                var value = packet.Take((int)length);
                switch (tag)
                {
                    case 0x01: year = MetadataNumber(value, 1000, 2999); break;
                    case 0x02: name = Text(value, 255); break;
                    case 0x04: title = Text(value, 256); break;
                    case 0x0a: language = Text(value, 48); break;
                    case 0x0d:
                        var dimensions = new Reader(value);
                        if (dimensions.TryNumber(out _) && dimensions.TryNumber(out uint vertical) && vertical is > 0 and <= 16384)
                            height = (int)vertical;
                        break;
                    case 0x0e: category = Text(value, 64); break;
                    case 0x12: fileType = Text(value, 64); break;
                    case 0x15: bitrate = MetadataNumber(value, 1, 100000); break;
                }
            }
            if (name is null || !ArchiveExtraction.IsSafeFileName(name) || !hash.ContainsAnyExcept((byte)0)) continue;
            string? peer = Gnutella.PublicPeer(endpoint.Address, endpoint.Port) ? endpoint.ToString() : null;
            var file = new FastTrackPeerFile(name, size, Convert.ToHexStringLower(hash), peer, nickname, title, language, height, year, bitrate)
            {
                CategoryTag = category,
                FileType = fileType
            };
            files.Add(file with { Link = FastTrackSource.ForHit(file).Link });
        }
        return [.. files];
    }

    internal static string? Category(string? tag) => tag?.Trim().ToLowerInvariant() switch
    {
        "movie" or "movies" or "film" or "films" or "filme" => ContentCategories.Movies,
        "tv" or "tv show" or "tv shows" or "series" or "serie" or "serien" => ContentCategories.Television,
        "anime" => ContentCategories.Anime,
        "music" or "musik" => ContentCategories.Music,
        "audiobook" or "audiobooks" or "hörbuch" => ContentCategories.Audiobooks,
        "podcast" or "podcasts" => ContentCategories.Podcasts,
        "document" or "documents" or "dokument" or "dokumente" => ContentCategories.Documents,
        "book" or "books" or "ebook" or "ebooks" or "buch" or "bücher" => ContentCategories.Books,
        "comic" or "comics" => ContentCategories.Comics,
        "manga" => ContentCategories.Manga,
        "manhwa" or "만화" => ContentCategories.Manhwa,
        "manhua" => ContentCategories.Manhua,
        "webtoon" or "webtoons" or "웹툰" => ContentCategories.Webtoon,
        "bl" or "boys love" or "boys’ love" or "boys' love" => ContentCategories.BoysLove,
        "hentai" => ContentCategories.Hentai,
        "k-drama" or "kdrama" or "korean drama" => ContentCategories.KDrama,
        "software" or "application" or "program" or "programm" => ContentCategories.Software,
        "source code" or "quellcode" => ContentCategories.SourceCode,
        "game" or "games" or "spiel" or "spiele" => ContentCategories.Games,
        "mod" or "mods" => ContentCategories.Mods,
        "image" or "images" or "bild" or "bilder" => ContentCategories.Images,
        "adult" or "xxx" or "porn" or "pornography" or "erotik" or "pornografie" => ContentCategories.Adult,
        "dataset" or "datasets" or "datensatz" => ContentCategories.Data,
        _ => null
    };

    internal static FastTrackNodeOffer[] ReadNodeOffers(ReadOnlySpan<byte> data, string supernode)
    {
        var reader = new Reader(data);
        List<FastTrackNodeOffer> offers = [];
        while (reader.Remaining >= 8 && offers.Count < 128)
        {
            var endpoint = reader.Endpoint();
            int minutes = reader.Byte();
            int load = reader.Byte();
            if (load <= 100 && Gnutella.PublicPeer(endpoint.Address, endpoint.Port))
                offers.Add(new(endpoint.ToString(), supernode, minutes, load));
        }
        return [.. offers.DistinctBy(offer => offer.Endpoint)];
    }

    internal static bool EndsSearch(ReadOnlySpan<byte> data, ushort id) =>
        data.Length >= 2 && BinaryPrimitives.ReadUInt16BigEndian(data) == id;

    private static string? Text(ReadOnlySpan<byte> input, int maximum)
    {
        if (input.IsEmpty || input.Length > maximum * 4) return null;
        string text = LegacyText.Decode(input).TrimEnd('\0').Trim();
        return text.Length is 0 || text.Length > maximum || text.Any(char.IsControl) ? null : text;
    }

    private static int? MetadataNumber(ReadOnlySpan<byte> input, uint min, uint max)
    {
        var reader = new Reader(input);
        return reader.TryNumber(out uint number) && number >= min && number <= max ? (int)number : null;
    }

    private static IOException Invalid() => new("The FastTrack supernode has delivered an invalid package.");

    private ref struct Reader(ReadOnlySpan<byte> data)
    {
        private ReadOnlySpan<byte> remaining = data;
        internal int Remaining => remaining.Length;
        internal byte Next => remaining.IsEmpty ? throw Invalid() : remaining[0];
        internal byte Byte() => Take(1)[0];
        internal ushort Word() => BinaryPrimitives.ReadUInt16BigEndian(Take(2));
        internal IPEndPoint Endpoint() => new(new IPAddress(Take(4)), Word());
        internal uint Number() => TryNumber(out uint result) ? result : throw Invalid();

        internal ReadOnlySpan<byte> Take(int count)
        {
            if (count < 0 || count > remaining.Length) throw Invalid();
            var part = remaining[..count];
            remaining = remaining[count..];
            return part;
        }

        internal bool TryNumber(out uint value)
        {
            value = 0;
            for (int index = 0; index < 5 && !remaining.IsEmpty; index++)
            {
                byte item = Byte();
                if (value > (uint.MaxValue >> 7)) return false;
                value = (value << 7) | (uint)(item & 127);
                if (item < 128) return true;
            }
            return false;
        }

        internal ReadOnlySpan<byte> Terminated(byte marker, int maximum)
        {
            int end = remaining.IndexOf(marker);
            if (end < 0 || end > maximum) throw Invalid();
            return Take(end + 1)[..end];
        }
    }
}
