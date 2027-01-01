using System.Globalization;
using System.Text.RegularExpressions;

namespace MultiTunnelDL.Core;

public sealed record SearchTextRequest(string? Text);
public sealed record SearchTextFilter(string Field, string Value, string MatchedText);
public sealed record SearchTextPreview(SearchQuery Request, SearchTextFilter[] Filters);

public static class SearchText
{
    private const RegexOptions IgnoreCase = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const string NetworkNames = "usenet|bittorrent|torrent|ed2k|kad|opennap|gnutella(?: classic)?|winmx(?: wpn)?|ares(?: galaxy)?|fasttrack";
    private static readonly Regex Parts = new(@"""(?<title>[^""]*)""|„(?<title>[^“]*)“|(?<plain>[^""„“]+)", IgnoreCase);
    private static readonly Regex Whitespace = new(@"\s+");
    private static readonly Regex LeadIn = new(@"^(?:suche nach|search for|finde|suche|find)\s+", IgnoreCase);
    private static readonly Regex Network = Clause(@"(?:über|per|via|im)\s+(?<value>" + NetworkNames + ")");
    private static readonly Regex Series = Clause(@"s(?<season>[0-9]{1,3})e(?<episode>[0-9]{1,4})(?![-+])");
    private static readonly Regex Season = Clause(@"(?:staffel|season)\s+(?<value>[0-9]{1,3})(?![-+])");
    private static readonly Regex Episode = Clause(@"(?:folge|episode)\s+(?<value>[0-9]{1,4})(?![-+])");
    private static readonly Regex Height = Clause(@"(?:in\s+)?(?<value>[0-9]{3,4}[pi]|4k|8k)");
    private static readonly Regex Language = Clause(@"(?:auf|language|sprache)\s+(?<value>[\p{L}]+)");
    private static readonly Regex Year = Clause(@"(?:aus|from|jahr|year)\s+(?<value>(?:19|20)[0-9]{2})");
    private static readonly Regex Seeders = Clause(@"(?:mindestens|at least|min\.?)\s+(?<value>[0-9]{1,10})\s+(?:seeder|seeds)");
    private static readonly Regex Bitrate = Clause(@"(?:mindestens|at least|min\.?)\s+(?<value>[0-9]{1,6})\s+(?:kbps|kbit/s|kb/s)");
    private static readonly Regex Platform = Clause(@"(?:für|plattform|platform)\s+(?<value>windows|macos|linux|android|ios|freebsd)");
    private static readonly Regex Extension = Clause(@"(?:als|format)\s+\.?(?<value>[a-z0-9]{1,8}(?:\.gz)?)");
    private static readonly Regex Category = Clause(@"(?:kategorie|category)\s+(?<value>" + string.Join("|", ContentCategories.BuiltIn
        .OrderByDescending(value => value.Length).Select(Regex.Escape)) + ")");

    public static SearchTextPreview Preview(string? text)
    {
        var input = text?.Trim();
        if (input is not { Length: > 0 and <= 400 } || input.Any(char.IsControl))
            throw new FormatException(I18n.Diagnostic("Enter a search text with a maximum of 400 characters.", "c9ce9e064f96"));

        var parts = Parts.Matches(input).Cast<Match>().ToArray();
        if (parts.Sum(part => part.Length) != input.Length)
            throw new FormatException(I18n.Diagnostic("Close the quotation marks in the search text.", "5eb201d72684"));
        Dictionary<string, SearchTextFilter> filters = new(StringComparer.Ordinal);
        List<string> terms = [];
        foreach (var part in parts)
        {
            if (part.Groups["title"].Success) terms.Add(part.Groups["title"].Value);
            else terms.Add(Parse(part.Index == 0 ? LeadIn.Replace(part.Value, "") : part.Value));
        }
        var query = Whitespace.Replace(string.Join(" ", terms), " ").Trim(' ', ',', ';');
        if (query is not { Length: > 0 and <= 200 })
            throw new FormatException(I18n.Diagnostic("After the evaluation, the search text must contain a search term with 1 to 200 characters.", "46fd2d108c71"));
        var media = new SearchMediaFilter(Value("language"), Integer("height"), Integer("season"), Integer("episode"),
            Integer("year"), Platform: Value("platform"), Extension: Value("extension")) { MinimumBitrateKbps = Integer("minimumBitrateKbps") };
        media = media.Normalize();
        var request = new SearchQuery(query, Category: Value("category"), Media: media.Count > 0 ? media : null,
            MinimumSeeders: Integer("minimumSeeders") ?? 0) { Network = Value("network") };
        return new(request, filters.Values.ToArray());

        string? Value(string field) => filters.GetValueOrDefault(field)?.Value;
        int? Integer(string field) => Value(field) is { } number ? int.Parse(number, CultureInfo.InvariantCulture) : null;

        string Save(string field, string value, Match match)
        {
            if (filters.TryGetValue(field, out var previous) && previous.Value != value)
                throw new FormatException($"{I18n.Diagnostic("The search text contains conflicting information in", "6cc62b7d1fed")} {field}.");
            filters.TryAdd(field, new(field, value, match.Value));
            return " ";
        }

        string Parse(string literal)
        {
            literal = Network.Replace(literal, match => Save("network", NetworkLabel(Matched(match)), match));
            literal = Series.Replace(literal, match =>
            {
                _ = Save("season", Number(match.Groups["season"].Value), match);
                return Save("episode", Number(match.Groups["episode"].Value), match);
            });
            literal = Season.Replace(literal, match => Save("season", Number(Matched(match)), match));
            literal = Episode.Replace(literal, match => Save("episode", Number(Matched(match)), match));
            literal = Height.Replace(literal, match => Save("height", Matched(match).ToLowerInvariant() switch
            {
                "4k" => "2160", "8k" => "4320", var value => Number(value[..^1])
            }, match));
            literal = Language.Replace(literal, match => SearchMedia.KnownLanguage(Matched(match)) is { } value
                ? Save("language", value, match) : match.Value);
            literal = Year.Replace(literal, match => Save("year", Matched(match), match));
            literal = Seeders.Replace(literal, match => Save("minimumSeeders", Number(Matched(match)), match));
            literal = Bitrate.Replace(literal, match => Save("minimumBitrateKbps", Number(Matched(match)), match));
            literal = Platform.Replace(literal, match => Save("platform", (new SearchMediaFilter(Platform: Matched(match))).Normalize().Platform!, match));
            literal = Extension.Replace(literal, match => SearchMedia.FileExtension("media." + Matched(match)) is { } value
                ? Save("extension", value, match) : match.Value);
            return Category.Replace(literal, match => Save("category", ContentCategories.NormalizeCategory(Matched(match)), match));
        }
    }

    private static string Matched(Match match) => match.Groups["value"].Value;
    private static Regex Clause(string pattern) => new(@"(?<![\p{L}\p{N}])(?:" + pattern + @")(?![\p{L}\p{N}])", IgnoreCase);
    private static string Number(string text) => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
        ? number.ToString(CultureInfo.InvariantCulture) : throw new FormatException(I18n.Diagnostic("A number in the search text is too large.", "ecb2a7e95ae4"));

    private static string NetworkLabel(string value) => value.ToLowerInvariant() switch
    {
        "usenet" => "Usenet",
        "bittorrent" or "torrent" => "BitTorrent",
        "ed2k" or "kad" => "eD2k / Kad",
        "opennap" => "OpenNap",
        "gnutella" or "gnutella classic" => "Gnutella Classic",
        "winmx" or "winmx wpn" => "WinMX WPN",
        "ares" or "ares galaxy" => "Ares Galaxy",
        "fasttrack" => "FastTrack",
        _ => throw new FormatException(I18n.Diagnostic("Unknown search network.", "bcd0deb46fb2"))
    };
}
