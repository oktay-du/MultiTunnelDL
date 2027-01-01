using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace MultiTunnelDL.Core;

public sealed record FastTrackLinkPreview(string Format, string? FileName, long? Size, string HashKind, string HashHex)
{
    public string? DownloadLink => FastTrackSource.LinkForPreview(HashHex, Size, FileName);
}
public sealed record FastTrackPreviewIssue(int Line, string Message);
public sealed record FastTrackPreviewExport(FastTrackLinkPreview[] Entries, FastTrackPreviewIssue[] Issues)
{
    public string? Sha256 { get; init; }
    public int? FileBytes { get; init; }
}

public static class FastTrackLink
{
    private const string Sig2DatPrefix = "sig2dat://";
    private const string MagnetPrefix = "magnet:?";
    private const string KazaaHashPrefix = "urn:kzhash:";
    private const int MaxLength = 16384;
    private const int MaxEntries = 500;
    private const int MaxExportBytes = 512 * 1024;
    private static readonly Regex ExportedLink = new(
        """\bhref\s*=\s*(?:"(?<url>sig2dat://[^"\r\n<>]+)"|'(?<url>sig2dat://[^'\r\n<>]+)')|\[url\s*=\s*(?<url>sig2dat://[^\]\r\n]+)\]""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    public static bool IsPreviewLink(string input)
    {
        if (input.StartsWith(Sig2DatPrefix, StringComparison.OrdinalIgnoreCase)) return true;
        if (input.Length > MaxLength || !input.StartsWith(MagnetPrefix, StringComparison.OrdinalIgnoreCase)) return false;
        var topics = MagnetFields(input).Where(field => field.Name == "xt").Select(field => field.Value).ToArray();
        return topics.Any(IsFastTrackTopic) && !topics.Any(topic =>
            topic.StartsWith("urn:btih:", StringComparison.OrdinalIgnoreCase) ||
            topic.StartsWith("urn:btmh:", StringComparison.OrdinalIgnoreCase));
    }

    public static FastTrackLinkPreview Preview(string input)
    {
        var entries = PreviewEntries(input);
        if (entries.Length != 1) throw new FormatException(I18n.Diagnostic("This link contains several files. Use the preview for K-Sig exports.", "f2081269109b"));
        return entries[0];
    }

    public static async Task<FastTrackPreviewExport> PreviewExportFile(string path, CancellationToken token)
    {
        if (Path.GetExtension(path).ToLowerInvariant() is not (".txt" or ".htm" or ".html"))
            throw new FormatException(I18n.Diagnostic("Select a local K-Sig export as an HTML or text file.", "18f0b5328363"));
        await using var input = LocalShareFiles.Open(path);
        if (input.Length > MaxExportBytes) throw new FormatException(I18n.Diagnostic("The K-Sig export can be up to 512 KiB in size.", "60653dc34767"));
        var bytes = await Torrent.ReadBounded(input, MaxExportBytes, token);
        return PreviewExport(LegacyText.Decode(bytes)) with { Sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes)), FileBytes = bytes.Length };
    }

    public static FastTrackPreviewExport PreviewExport(string text)
    {
        if (text.Length > MaxExportBytes) throw new FormatException(I18n.Diagnostic("The K-Sig export is too long.", "2527d67b757e"));
        if (text.Contains('\0')) throw new FormatException("A K-Sig export in text format is expected.");
        List<FastTrackLinkPreview> results = [];
        List<FastTrackPreviewIssue> issues = [];
        string[] lines = text.ReplaceLineEndings("\n").Split('\n');
        bool exportedMarkup = ExportedLink.IsMatch(text);
        for (int index = 0; index < lines.Length; index++)
        {
            string line = lines[index].Trim();
            if (line.Length == 0) continue;
            int number = index + 1;
            if (exportedMarkup)
            {
                foreach (Match match in ExportedLink.Matches(line))
                    Add(number, WebUtility.HtmlDecode(match.Groups["url"].Value));
                if (IsPreviewLink(line)) Add(number, line);
            }
            else if (line.StartsWith("File:", StringComparison.OrdinalIgnoreCase) && index + 2 < lines.Length &&
                     lines[index + 1].TrimStart().StartsWith("Length:", StringComparison.OrdinalIgnoreCase) &&
                     lines[index + 2].TrimStart().StartsWith("UUHash:", StringComparison.OrdinalIgnoreCase))
            {
                Add(number, Sig2DatPrefix + "|" + string.Join('|', lines[index..(index + 3)]));
                index += 2;
            }
            else
            {
                Add(number, line);
            }
        }
        return new([.. results], [.. issues]);

        void Add(int line, string link)
        {
            FastTrackLinkPreview[] entries;
            try { entries = PreviewEntries(link); }
            catch (FormatException error)
            {
                issues.Add(new(line, error.Message));
                entries = [];
            }
            if (results.Count + issues.Count + entries.Length > MaxEntries)
                throw new FormatException(I18n.Diagnostic("A K-Sig export may contain up to 500 entries.", "6f0d51afb487"));
            results.AddRange(entries);
        }
    }

    private static FastTrackLinkPreview[] PreviewEntries(string input)
    {
        if (input.Length > MaxLength || input.Any(char.IsControl))
            throw new FormatException(I18n.Diagnostic("The FastTrack link is too long or contains control characters.", "c8d0895a449e"));
        string link = input.Trim();
        if (link.StartsWith(Sig2DatPrefix, StringComparison.OrdinalIgnoreCase)) return PreviewSig2Dat(link);
        if (link.StartsWith(MagnetPrefix, StringComparison.OrdinalIgnoreCase)) return [PreviewMagnet(link)];
        throw new FormatException(I18n.Diagnostic("A Sig2Dat or FastTrack magnet link is expected.", "c3157d9641f1"));
    }

    private static FastTrackLinkPreview[] PreviewSig2Dat(string link)
    {
        string payload = link[Sig2DatPrefix.Length..];
        if (payload.StartsWith('/')) payload = payload[1..];
        if (!payload.StartsWith('|')) throw new FormatException("The Sig2Dat link lacks the field separator.");
        string[] fields = payload.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (fields.Length == 0 || fields.Length % 3 != 0 || fields.Length > 3 * MaxEntries)
            throw new FormatException(I18n.Diagnostic("The Sig2Dat link must contain name, size and UUHash per file.", "a181c40d6b47"));
        var entries = new FastTrackLinkPreview[fields.Length / 3];
        for (int i = 0; i < entries.Length; i++)
        {
            int offset = i * 3;
            entries[i] = Sig2DatEntry(Sig2DatField(fields[offset], "File:"),
                Sig2DatField(fields[offset + 1], "Length:"), Sig2DatField(fields[offset + 2], "UUHash:"));
        }
        return entries;
    }

    private static string Sig2DatField(string field, string prefix)
    {
        if (!field.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new FormatException(I18n.Diagnostic("The Sig2Dat link must contain name, size and UUHash per file.", "a181c40d6b47"));
        return Uri.UnescapeDataString(field[prefix.Length..].Trim());
    }

    private static FastTrackLinkPreview Sig2DatEntry(string file, string sizeText, string hash)
    {
        string name = FileName(file)!;
        int bytesEnding = sizeText.IndexOf("Bytes", StringComparison.OrdinalIgnoreCase);
        if (bytesEnding < 1 || bytesEnding + 5 < sizeText.Length && sizeText[bytesEnding + 5] != ',')
            throw new FormatException(I18n.Diagnostic("The Sig2Dat file size must be specified in bytes.", "b1efb920bcd1"));
        long size = ReadSize(sizeText[..bytesEnding].Trim());
        if (hash.StartsWith('=')) hash = hash[1..];
        if (hash.Length == 27) hash += "=";
        Span<byte> decoded = stackalloc byte[20];
        if (hash.Length != 28 || !Convert.TryFromBase64String(hash, decoded, out int count) || count != decoded.Length ||
            !Convert.ToBase64String(decoded).Equals(hash, StringComparison.Ordinal))
            throw new FormatException(I18n.Diagnostic("The Sig2Dat UUHash is invalid.", "aac63d615b0f"));
        return new("sig2dat", name, size, "uuhash", Convert.ToHexStringLower(decoded));
    }

    private static FastTrackLinkPreview PreviewMagnet(string link)
    {
        var fields = MagnetFields(link).ToLookup(field => field.Name, field => field.Value);
        string hash = OneField(fields["xt"].Where(IsFastTrackTopic).Select(topic => topic[KazaaHashPrefix.Length..].ToLowerInvariant()))
            ?? throw new FormatException(I18n.Diagnostic("The Magnet Link lacks the FastTrack identifier urn:kzhash.", "78b1d64a5d80"));
        if (hash.Length is not (40 or 72) || !hash.All(Uri.IsHexDigit))
            throw new FormatException(I18n.Diagnostic("The FastTrack hash in the Magnet Link is invalid.", "11c8aef33959"));
        string? sizeText = OneField(fields["xl"]);
        return new("magnet", FileName(OneField(fields["dn"])), sizeText is null ? null : ReadSize(sizeText), "kzhash", hash);
    }

    private static IEnumerable<(string Name, string Value)> MagnetFields(string input)
    {
        foreach (string part in input[MagnetPrefix.Length..].Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int equals = part.IndexOf('=');
            if (equals > 0) yield return (part[..equals].ToLowerInvariant(), WebUtility.UrlDecode(part[(equals + 1)..]));
        }
    }

    private static bool IsFastTrackTopic(string topic) => topic.StartsWith(KazaaHashPrefix, StringComparison.OrdinalIgnoreCase);

    private static string? OneField(IEnumerable<string> values)
    {
        var distinct = values.Distinct(StringComparer.Ordinal).Take(2).ToArray();
        if (distinct.Length > 1) throw new FormatException(I18n.Diagnostic("The FastTrack link contains conflicting fields.", "ea952f7b1116"));
        return distinct.SingleOrDefault();
    }

    private static long ReadSize(string value)
    {
        if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long size))
            throw new FormatException(I18n.Diagnostic("The file size in the FastTrack link is invalid.", "499ef2199076"));
        return size;
    }

    private static string? FileName(string? value)
    {
        if (value is null) return null;
        if (value.Length is < 1 or > 255 || value is "." or ".." || value.Any(char.IsControl) ||
            value.IndexOfAny(['/', '\\', ':', '<', '>', '|', '"', '?', '*']) >= 0)
            throw new FormatException(I18n.Diagnostic("The filename in the FastTrack link is invalid.", "01673575e3f3"));
        return value;
    }
}
