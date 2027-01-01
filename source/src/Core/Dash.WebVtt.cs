using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MultiTunnelDL.Core;

internal static partial class Dash
{
    private static readonly UTF8Encoding WebVttUtf8 = new(false, true);
    private const string WebVttTimestamp = @"(?:[0-9]{2,}:)?[0-9]{2}:[0-9]{2}\.[0-9]{3}";
    private static readonly Regex WebVttTiming = new(@"\A(?<start>" + WebVttTimestamp + @")[ \t]+-->[ \t]+(?<end>" +
        WebVttTimestamp + @")(?<settings>[ \t].*)?\z", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex WebVttInlineTime = new("<(" + WebVttTimestamp + ")>",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private static async Task SaveJoinedWebVtt(Presentation plan, string output,
        Func<int, Track, Stream, CancellationToken, Task> download, CancellationToken token)
    {
        var result = new StringBuilder("WEBVTT\n\n");
        var identifiers = new HashSet<string>(StringComparer.Ordinal);
        string[]? definitions = null;
        int outputBytes = result.Length;
        for (int index = 0; index < plan.Sections.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            using var buffer = new MemoryStream();
            await download(index, plan.Sections[index].Subtitle!, buffer, token);
            var (style, cues) = ReadWebVttSection(buffer.GetBuffer().AsSpan(0, (int)buffer.Length), plan.Periods[index], identifiers);
            if (definitions is null)
            {
                definitions = style;
                foreach (string item in style) Append(item);
            }
            else if (!definitions.SequenceEqual(style, StringComparer.Ordinal))
                throw new FormatException(I18n.Diagnostic("WebVTT styles or ranges alternate between the DASH sections.", "8cc7df07a628"));
            foreach (string cue in cues) Append(cue);
        }
        await File.WriteAllTextAsync(output, result.ToString(), WebVttUtf8, token);

        void Append(string block)
        {
            outputBytes += WebVttUtf8.GetByteCount(block) + 2;
            if (outputBytes > MaximumManifestBytes) throw new IOException(I18n.Diagnostic("The common WebVTT file is too large.", "bc2250793302"));
            result.Append(block).Append("\n\n");
        }
    }

    private static (string[] Definitions, string[] Cues) ReadWebVttSection(ReadOnlySpan<byte> bytes, DashPeriodInfo period,
        HashSet<string> identifiers)
    {
        try
        {
            string text = WebVttUtf8.GetString(bytes).TrimStart('\uFEFF').Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
            string[] blocks = text.Split("\n\n", StringSplitOptions.RemoveEmptyEntries);
            if (blocks.Length == 0 || blocks[0].Contains('\n') || !IsWebVttBlock(blocks[0], "WEBVTT")) throw InvalidWebVttSection();
            List<string> definitions = [];
            List<string> cues = [];
            TimeSpan previousStart = TimeSpan.Zero;
            foreach (string block in blocks.Skip(1))
            {
                var cleaned = block.Trim('\n');
                if (cleaned.Length == 0) continue;
                string[] lines = cleaned.Split('\n');
                if (IsWebVttBlock(lines[0], "NOTE")) continue;
                if (lines[0] is "STYLE" or "REGION" && cues.Count == 0)
                {
                    definitions.Add(cleaned);
                    continue;
                }
                int timingRow = lines[0].Contains("-->", StringComparison.Ordinal) ? 0 : 1;
                if (timingRow >= lines.Length) throw InvalidWebVttSection();
                if (timingRow > 0 && !identifiers.Add(lines[0]))
                    throw new FormatException(I18n.Diagnostic("A WebVTT identifier appears in several DASH subtitle blocks.", "0236f05fd8ca"));
                var timing = WebVttTiming.Match(lines[timingRow]);
                if (!timing.Success) throw InvalidWebVttSection();
                var start = ParseWebVttTime(timing.Groups["start"].Value);
                var end = ParseWebVttTime(timing.Groups["end"].Value);
                if (start < previousStart || end <= start || end > period.Duration)
                    throw new FormatException(I18n.Diagnostic("A WebVTT time is outside the DASH section or is incorrectly sorted.", "8f0908e9cb1d"));
                previousStart = start;
                lines[timingRow] = FormatWebVttTime(period.Start + start) + " --> " + FormatWebVttTime(period.Start + end) +
                    timing.Groups["settings"].Value;
                var last = start;
                for (int line = timingRow + 1; line < lines.Length; line++)
                    lines[line] = WebVttInlineTime.Replace(lines[line], match =>
                    {
                        var cueTime = ParseWebVttTime(match.Groups[1].Value);
                        if (cueTime <= last || cueTime >= end) throw InvalidWebVttSection();
                        last = cueTime;
                        return "<" + FormatWebVttTime(period.Start + cueTime) + ">";
                    });
                cues.Add(string.Join('\n', lines));
            }
            return ([.. definitions], [.. cues]);
        }
        catch (Exception error) when (error is OverflowException or DecoderFallbackException)
        { throw new FormatException(I18n.Diagnostic("The WebVTT time or UTF-8 encoding is invalid.", "0ca837fd15d8"), error); }
    }

    private static bool IsWebVttBlock(string line, string label) => line == label ||
        line.StartsWith(label, StringComparison.Ordinal) && line.Length > label.Length && line[label.Length] is ' ' or '\t';

    private static TimeSpan ParseWebVttTime(string text)
    {
        var parts = text.Split(':');
        long hour = parts.Length == 3 ? Number(parts[0], 0) : 0;
        long minute = Number(parts[^2], 0, 0, 59);
        long second = Number(parts[^1][..2], 0, 0, 59);
        long part = Number(parts[^1][3..], 0, 0, 999);
        return new(checked(hour * TimeSpan.TicksPerHour + minute * TimeSpan.TicksPerMinute +
            second * TimeSpan.TicksPerSecond + part * TimeSpan.TicksPerMillisecond));
    }

    private static string FormatWebVttTime(TimeSpan time) => FormattableString.Invariant(
        $"{time.Ticks / TimeSpan.TicksPerHour:D2}:{time.Minutes:D2}:{time.Seconds:D2}.{time.Milliseconds:D3}");

    private static FormatException InvalidWebVttSection() =>
        new("The DASH complete output requires valid WebVTT blocks with section-related time specifications.");
}
