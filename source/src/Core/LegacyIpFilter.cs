using System.Globalization;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record LegacyIpRange(int Line, string Format, string Start, string End, byte? AccessLevel, string? Label);
public sealed record LegacyIpFilterIssue(int Line, string Reason);
public sealed record LegacyIpFilterPreview(string File, int RangeCount, LegacyIpRange[] Ranges, int IssueCount,
    LegacyIpFilterIssue[] Issues);

public static class LegacyIpFilter
{
    private const int MaxBytes = 24 * 1024 * 1024;
    private const int MaxShownRanges = 500;
    private const int MaxShownIssues = 100;

    public static async Task<LegacyIpFilterPreview> PreviewFile(string path, CancellationToken token)
    {
        if (Path.GetExtension(path).ToLowerInvariant() is not (".dat" or ".p2p" or ".txt"))
            throw new FormatException(I18n.Diagnostic("Select a local IP list with the ending .dat, .p2p or .txt.", "3cac2d48db66"));
        await using var input = LocalShareFiles.Open(path);
        if (input.Length > MaxBytes) throw new FormatException(I18n.Diagnostic("The IP list can be up to 24 MiB in size.", "7858c75e1200"));
        var bytes = await Torrent.ReadBounded(input, MaxBytes, token);
        return Preview(Path.GetFileName(path), LegacyText.Decode(bytes, Encoding.Latin1), token);
    }

    internal static LegacyIpFilterPreview Preview(string name, string content, CancellationToken token)
    {
        if (content.Contains('\0')) throw new FormatException("An IP list in text format is expected.");
        List<LegacyIpRange> ranges = [];
        List<LegacyIpFilterIssue> issues = [];
        int found = 0, invalid = 0, lineNumber = 0;
        using var reader = new StringReader(content);
        while (reader.ReadLine() is { } line)
        {
            token.ThrowIfCancellationRequested();
            lineNumber++;
            var text = line.AsSpan().Trim();
            if (text.IsEmpty || text[0] is '#' or ';' || text.StartsWith("//", StringComparison.Ordinal)) continue;
            var range = text.Length <= 4096 ? ReadRange(lineNumber, text) : null;
            if (range is null)
            {
                invalid++;
                if (issues.Count < MaxShownIssues) issues.Add(new(lineNumber, "Invalid IPv4 range or filter value."));
                continue;
            }
            found++;
            if (ranges.Count < MaxShownRanges) ranges.Add(range);
        }
        return new(name, found, [.. ranges], invalid, [.. issues]);
    }

    private static LegacyIpRange? ReadRange(int line, ReadOnlySpan<char> text)
    {
        if (TryAddresses(text, out uint start, out uint end))
            return new(line, "range", Show(start), Show(end), null, null);

        if (TryFilterColumns(text, out start, out end, out var remainder))
        {
            int description = remainder.IndexOf(',');
            var level = description < 0 ? remainder : remainder[..description].Trim();
            if (!byte.TryParse(level, NumberStyles.None, CultureInfo.InvariantCulture, out byte access)) return null;
            return new(line, "ipfilter.dat", Show(start), Show(end), access,
                description < 0 ? null : Label(remainder[(description + 1)..]));
        }

        int colon = text.LastIndexOf(':');
        if (colon < 0 || !TryAddresses(text[(colon + 1)..], out start, out end)) return null;
        return new(line, "peerguardian", Show(start), Show(end), null, Label(text[..colon]));
    }

    private static bool TryFilterColumns(ReadOnlySpan<char> text, out uint first, out uint last, out ReadOnlySpan<char> columns)
    {
        first = last = 0;
        columns = default;
        int comma = text.IndexOf(',');
        if (comma < 0) return false;
        var range = text[..comma];
        columns = text[(comma + 1)..].Trim();
        if (TryAddresses(range, out first, out last)) return true;
        int secondComma = columns.IndexOf(',');
        if (secondComma < 0 || !TryIpv4(range.Trim(), out first) ||
            !TryIpv4(columns[..secondComma].Trim(), out last) || first > last) return false;
        columns = columns[(secondComma + 1)..].Trim();
        return true;
    }

    private static bool TryAddresses(ReadOnlySpan<char> range, out uint first, out uint last)
    {
        first = last = 0;
        int separator = range.IndexOf('-');
        return separator >= 0 && TryIpv4(range[..separator].Trim(), out first) &&
            TryIpv4(range[(separator + 1)..].Trim(), out last) && first <= last;
    }

    private static bool TryIpv4(ReadOnlySpan<char> text, out uint number)
    {
        number = 0;
        Span<Range> parts = stackalloc Range[4];
        if (text.Split(parts, '.') != 4) return false;
        foreach (var part in parts)
        {
            var digits = text[part];
            if (digits.Length is < 1 or > 3 ||
                !byte.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out byte octet)) return false;
            number = (number << 8) | octet;
        }
        return true;
    }

    private static string Show(uint address) =>
        FormattableString.Invariant($"{address >> 24}.{(address >> 16) & 255}.{(address >> 8) & 255}.{address & 255}");

    private static string? Label(ReadOnlySpan<char> source)
    {
        source = source.Trim();
        if (source.IsEmpty) return null;
        string label = source[..Math.Min(240, source.Length)].ToString();
        return new string(label.Select(character => char.IsControl(character) ? ' ' : character).ToArray());
    }
}
