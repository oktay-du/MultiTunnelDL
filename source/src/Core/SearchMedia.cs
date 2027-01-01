using System.Globalization;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace MultiTunnelDL.Core;

public sealed record EpisodeSpan(int From, int To);

public sealed record SearchMedia(string[]? Languages = null, int? Height = null, int? Season = null,
    EpisodeSpan[]? Episodes = null, int? Year = null, string[]? Subtitles = null, bool HasSubtitles = false,
    bool Dubbed = false, bool OriginalAudio = false, bool MultiAudio = false, string? Platform = null,
    string? Architecture = null, string? Extension = null)
{
    public string? Artist { get; init; }
    public string? Album { get; init; }
    public int? BitrateKbps { get; init; }

    private const RegexOptions IgnoreCase = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly Regex SeriesTag = new(
        @"(?<![a-z0-9])(?:S(?<s>\d{1,3})(?:[. _-]?(?<e>E\d{1,4}(?:[.+-]?E\d{1,4}|-\d{1,4})*))?|(?<s>\d{1,3})x(?<e>\d{1,4}(?:-\d{1,4})?)|(?:season|staffel)[. _-]+(?<s>\d{1,3})(?:[. _-]+(?:episode|folge)[. _-]+(?<e>\d{1,4}))?)(?![a-z0-9])", IgnoreCase);
    private static readonly Regex EpisodesTag = new(@"(?<range>-)?(?:E)?(?<n>\d{1,4})(?!\d)", IgnoreCase);
    private static readonly Regex EpisodeList = new(@"^e?\d{1,4}(?:(?:[-+,;]\s*e?|e)\d{1,4})*$", IgnoreCase);
    private static readonly Regex YearTag = new(@"(?<![a-z0-9])(?:19|20)\d{2}(?![a-z0-9])", IgnoreCase);
    private static readonly Regex SizeTag = new(@"(?<![a-z0-9])(?:(?:\d{3,5}[x×])(?<h>\d{3,4})|(?<h>\d{3,4})[pi]|(?<k>[48])k)(?![a-z0-9])", IgnoreCase);
    private static readonly Regex AudioBitrateTag = new(@"(?<![a-z0-9])(?<rate>\d{1,5})[. _-]?kbps(?![a-z0-9])", IgnoreCase);
    private static readonly Regex Words = new(@"\p{L}+", IgnoreCase);
    private static readonly Regex LanguageSuffix = new(@"[._\[](?<name>\p{L}{3,20})\]?$", IgnoreCase);
    private static readonly Regex SubtitleTag = new(@"(?<![a-z0-9])(?<language>\p{L}+)[. _-]?subs?(?![a-z0-9])", IgnoreCase);
    private static readonly Regex PlatformTag = new(
        @"(?<![a-z0-9])(?:windows|win32|win64|macos|osx|darwin|linux|android|ios|freebsd)(?![a-z0-9])", IgnoreCase);
    private static readonly Regex ArchitectureTag = new(
        @"(?<![a-z0-9])(?:x86[_-]64|amd64|x64|win64|i[3-6]86|x86|win32|aarch64|arm64|armv[67]l?|arm)(?![a-z0-9])", IgnoreCase);
    private static readonly Regex DubTag = new(@"(?<![a-z0-9])(?:dubbed|dub|synchronisiert)(?![a-z0-9])", IgnoreCase);
    private static readonly Regex OriginalTag = new(@"(?<![a-z0-9])(?:omu|ov|originalton)(?![a-z0-9])", IgnoreCase);
    private static readonly Regex SubTag = new(@"(?<![a-z0-9])(?:omu|subbed|subtitled)(?![a-z0-9])", IgnoreCase);
    private static readonly Regex MultiTag = new(@"(?<![a-z0-9])(?:multi(?:lingual)?|dual[. _-]?audio)(?![a-z0-9])", IgnoreCase);
    private static readonly (string Label, string[] Codes)[] LanguageNames =
    [
        ("German", ["de", "deu", "ger", "german", "deutsch"]),
        ("English", ["en", "eng", "english", "englisch"]),
        ("Japanese", ["ja", "jpn", "japanese", "japanisch"]),
        ("Französisch", ["fr", "fra", "fre", "french", "français", "französisch"]),
        ("Spanish", ["es", "spa", "spanish", "español", "spanisch", "castellano", "latino"]),
        ("Italian", ["it", "ita", "italian", "italiano", "italienisch"]),
        ("Türkisch", ["tr", "tur", "turkish", "türkisch", "türkçe"]),
        ("Russian", ["ru", "rus", "russian", "russisch", "русский"]),
        ("Portuguese", ["pt", "por", "portuguese", "português", "portugiesisch"]),
        ("Dutch", ["nl", "nld", "dut", "dutch", "nederlands", "Dutch"]),
        ("Polish", ["pl", "pol", "polish", "polnisch", "polski"]),
        ("Korean", ["ko", "kor", "korean", "koreanisch", "한국어"]),
        ("Chinese", ["zh", "zho", "chi", "chinese", "mandarin", "kantonesisch", "chinesisch", "中文"]),
        ("Ukrainian", ["uk", "ukr", "ukrainian", "ukrainisch", "українська"]),
        ("Arabic", ["ar", "ara", "arabic", "arabisch", "العربية"]),
        ("Hindi", ["hi", "hin", "hindi", "हिन्दी"]),
        ("Czech", ["cs", "ces", "cze", "czech", "tschechisch"]),
        ("Swedish", ["sv", "swe", "swedish", "schwedisch"]),
        ("Danish", ["da", "dan", "danish", "Danish"]),
        ("Norwegian", ["no", "nor", "norwegian", "norwegisch"]),
        ("In Finnish", ["fi", "fin", "finnish", "finnisch"])
    ];

    public static IReadOnlyList<string> KnownLanguages { get; } = Array.AsReadOnly(LanguageNames.Select(item => item.Label).ToArray());

    [JsonIgnore]
    public bool HasDetails => Languages is { Length: > 0 } || Height is not null || Season is not null ||
        Episodes is { Length: > 0 } || Year is not null || HasSubtitles || Subtitles is { Length: > 0 } ||
        Dubbed || OriginalAudio || MultiAudio || Platform is not null || Architecture is not null || Extension is not null ||
        Artist is not null || Album is not null || BitrateKbps is not null;

    public SearchMedia Copy() => this with { Languages = Languages?.ToArray(), Episodes = Episodes?.ToArray(), Subtitles = Subtitles?.ToArray() };

    public static string? FileExtension(string name) => ContentFileTypes.ExtensionOf(name);

    internal static SearchMedia FromRelease(string title, Func<string, string>? attr = null)
    {
        var name = title.Length > 1024 ? title[..1024] : title;
        var series = SeriesTag.Match(name);
        var year = YearTag.Matches(name).Cast<Match>().FirstOrDefault(match => match.Index > 0 && name[..match.Index].Any(char.IsLetter));
        var height = SizeTag.Match(name);
        var extension = FileExtension(name);
        var baseName = extension is null ? name : name[..^extension.Length];
        var tail = series.Success || year is not null
            ? name[Math.Min(series.Success ? series.Index : name.Length, year?.Index ?? name.Length)..]
            : height.Success && (name.Contains('.') || name.Contains('[')) ? name : LanguageSuffix.Match(baseName).Groups["name"].Value;

        string Value(string field) => attr?.Invoke(field).Trim() is { Length: > 0 and <= 512 } value ? value : "";

        var sourceSeason = Number(Value("season").TrimStart('S', 's'), 0, 999);
        var titleSeason = Number(series.Groups["s"].Value, 0, 999);
        string sourceEpisodes = Value("episode");
        EpisodeSpan[]? episodes = EpisodeList.IsMatch(sourceEpisodes) ? ReadEpisodes(sourceEpisodes) : null;
        if (episodes is null && (sourceSeason is null || sourceSeason == titleSeason))
            episodes = ReadEpisodes(series.Groups["e"].Value);

        string language = Value("language");
        string subs = Value("subs");
        // Subtitle tags and audio labels are separate, even when they use the same language aliases.
        var languages = language.Length == 0 ? TitleLanguages(SubtitleTag.Replace(tail, " ")) : StructuredLanguages(language);
        var subtitles = subs.Length == 0 ? SubtitleTag.Matches(name).Cast<Match>()
            .Select(match => KnownLanguage(match.Groups["language"].Value)).OfType<string>().Distinct().ToArray()
            : StructuredLanguages(subs);
        bool explicitSubtitles = subs.Length > 0 &&
            !new[] { "none", "no", "0", "false", "unknown", "n/a", "und", "-" }.Contains(subs, StringComparer.OrdinalIgnoreCase);
        return new SearchMedia(
            languages.Length > 0 ? languages : null,
            ReadHeight(Value("resolution")) ?? ReadHeight(height),
            sourceSeason ?? titleSeason,
            episodes,
            Number(Value("year"), 1900, 2099) ?? Number(year?.Value, 1900, 2099),
            subtitles.Length > 0 ? subtitles : null,
            explicitSubtitles || subtitles.Length > 0 || subs.Length == 0 && SubTag.IsMatch(name),
            DubTag.IsMatch(name),
            OriginalTag.IsMatch(name),
            languages.Length > 1 || MultiTag.IsMatch(language.Length > 0 ? language : name),
            ReadPlatform(Value("platform") + " " + name),
            ReadArchitecture(Value("architecture") + " " + name), extension)
        {
            Artist = AudioLabel(Value("artist")),
            Album = AudioLabel(Value("album")),
            BitrateKbps = Number(Value("bitratekbps"), 1, 100000) ??
                (extension is (".aac" or ".flac" or ".m4a" or ".m4b" or ".mp3" or ".ogg" or ".opus" or ".wav")
                    ? Number(AudioBitrateTag.Match(name).Groups["rate"].Value, 1, 100000) : null)
        };
    }

    internal static string? NormalizeAudioFilterText(string? input)
    {
        var text = input?.Trim();
        if (text?.Length > 160 || text?.Any(char.IsControl) == true)
            throw new FormatException(I18n.Diagnostic("The artist and album allow up to 160 characters without line breaks.", "3e74e65c42d7"));
        return string.IsNullOrEmpty(text) ? null : text;
    }

    private static string? AudioLabel(string value) =>
        value.Length is > 0 and <= 160 && !value.Any(char.IsControl) ? value : null;

    private static string[] TitleLanguages(string value) => Words.Matches(value).Cast<Match>()
        .Where(match => match.Length >= 3).Select(match => KnownLanguage(match.Value)).OfType<string>().Distinct().ToArray();

    private static string[] StructuredLanguages(string value) => value.Split([',', ';', '/', '|', '+', ' '],
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(part => KnownLanguage(part.Split('-', '_')[0])).OfType<string>().Distinct().ToArray();

    internal static string? KnownLanguage(string value)
    {
        foreach (var (label, words) in LanguageNames)
            if (words.Contains(value, StringComparer.OrdinalIgnoreCase)) return label;
        return null;
    }

    private static int? Number(string? text, int min, int max) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number >= min && number <= max
            ? number : null;

    private static int? ReadHeight(string value) => Number(value, 144, 8640) ?? ReadHeight(SizeTag.Match(value));

    private static int? ReadHeight(Match tag) => tag.Groups["k"].Value switch
    {
        "4" => 2160, "8" => 4320, _ => Number(tag.Groups["h"].Value, 144, 8640)
    };

    private static EpisodeSpan[]? ReadEpisodes(string value)
    {
        List<EpisodeSpan> spans = [];
        foreach (Match match in EpisodesTag.Matches(value))
        {
            if (Number(match.Groups["n"].Value, 0, 9999) is not int episode) continue;
            if (match.Groups["range"].Success && spans.Count > 0 && episode >= spans[^1].From)
                spans[^1] = spans[^1] with { To = episode };
            else spans.Add(new(episode, episode));
            if (spans.Count == 40) break;
        }
        return spans.Count == 0 ? null : spans.ToArray();
    }

    private static string? ReadPlatform(string value) => PlatformTag.Match(value).Value.ToLowerInvariant() switch
    {
        "windows" or "win32" or "win64" => "Windows",
        "macos" or "osx" or "darwin" => "macOS",
        "linux" => "Linux",
        "android" => "Android",
        "ios" => "iOS",
        "freebsd" => "FreeBSD",
        _ => null
    };

    private static string? ReadArchitecture(string value) => ArchitectureTag.Match(value).Value.ToLowerInvariant() switch
    {
        "amd64" or "x64" or "x86_64" or "x86-64" or "win64" => "x64",
        "i386" or "i486" or "i586" or "i686" or "x86" or "win32" => "x86",
        "aarch64" or "arm64" => "ARM64",
        "arm" or "armv6" or "armv6l" or "armv7" or "armv7l" => "ARM",
        _ => null
    };
}

public sealed record SearchMediaFilter(string? Language = null, int? Height = null, int? Season = null, int? Episode = null,
    int? Year = null, string? Subtitle = null, string? Version = null, string? Platform = null, string? Architecture = null,
    string? Extension = null)
{
    public string? Artist { get; init; }
    public string? Album { get; init; }
    public int? MinimumBitrateKbps { get; init; }

    public const string AnySubtitle = "With subtitles";
    public const string Dubbed = "Synchronised";
    public const string Original = "Original sound";
    public const string OriginalWithSubtitles = "Original sound with subtitles";
    public const string MultiAudio = "Multilingualism";

    internal SearchMediaFilter Normalize()
    {
        if (Height is < 144 or > 8640 || Season is < 0 or > 999 || Episode is < 0 or > 9999 || Year is < 1900 or > 2099)
            throw new FormatException(I18n.Diagnostic("Resolution, squadron, episode or year are outside the valid range.", "c765fa70165a"));
        if (MinimumBitrateKbps is < 1 or > 100000) throw new FormatException(I18n.Diagnostic("The minimum bit rate shall be between 1 and 100000 kb/s.", "c7f10417fc27"));
        var extension = Extension?.Trim();
        if (extension is not null)
            extension = SearchMedia.FileExtension("media." + extension.TrimStart('.')) ??
                throw new FormatException(I18n.Diagnostic("Unknown file extension in the media filter.", "651408ff4abe"));
        return this with
        {
            Language = Language is null ? null : LanguageCode(Language),
            Subtitle = Subtitle is null ? null : Subtitle.Trim().Equals(AnySubtitle, StringComparison.OrdinalIgnoreCase)
                ? AnySubtitle : LanguageCode(Subtitle),
            Version = Label(Version, [Dubbed, Original, OriginalWithSubtitles, MultiAudio], "Tone-capture"),
            Platform = Label(Platform, ["Windows", "macOS", "Linux", "Android", "iOS", "FreeBSD"], "Platform"),
            Architecture = Label(Architecture, ["x86", "x64", "ARM", "ARM64"], "Architecture"),
            Extension = extension,
            Artist = SearchMedia.NormalizeAudioFilterText(Artist), Album = SearchMedia.NormalizeAudioFilterText(Album)
        };

        static string LanguageCode(string value) => SearchMedia.KnownLanguage(value.Trim().Split('-', '_')[0]) ??
            throw new FormatException(I18n.Diagnostic("Unknown language in the media filter.", "b5d500698b72"));

        static string? Label(string? value, string[] choices, string field) => value is null ? null :
            choices.FirstOrDefault(item => item.Equals(value.Trim(), StringComparison.OrdinalIgnoreCase)) ??
            throw new FormatException($"{I18n.Diagnostic("Invalid value for", "b4294045b443")} {field}.");
    }

    public int Count =>
        (Language is null ? 0 : 1) + (Height is null ? 0 : 1) + (Season is null ? 0 : 1) + (Episode is null ? 0 : 1) +
        (Year is null ? 0 : 1) + (Subtitle is null ? 0 : 1) + (Version is null ? 0 : 1) + (Platform is null ? 0 : 1) +
        (Architecture is null ? 0 : 1) + (Extension is null ? 0 : 1) +
        (Artist is null ? 0 : 1) + (Album is null ? 0 : 1) + (MinimumBitrateKbps is null ? 0 : 1);

    public bool Matches(SearchMedia media) =>
        (Language is null || media.Languages?.Contains(Language) == true) &&
        (Height is null || media.Height == Height) && (Season is null || media.Season == Season) &&
        (Episode is null || media.Episodes?.Any(span => Episode >= span.From && Episode <= span.To) == true) &&
        (Year is null || media.Year == Year) &&
        (Subtitle is null || (Subtitle == AnySubtitle ? media.HasSubtitles : media.Subtitles?.Contains(Subtitle) == true)) &&
        (Platform is null || media.Platform == Platform) && (Architecture is null || media.Architecture == Architecture) &&
        (Extension is null || media.Extension == Extension) &&
        (Artist is null || media.Artist?.Contains(Artist, StringComparison.OrdinalIgnoreCase) == true) &&
        (Album is null || media.Album?.Contains(Album, StringComparison.OrdinalIgnoreCase) == true) &&
        (MinimumBitrateKbps is null || media.BitrateKbps >= MinimumBitrateKbps) && (Version switch
        {
            null => true, Dubbed => media.Dubbed, Original => media.OriginalAudio,
            OriginalWithSubtitles => media.OriginalAudio && media.HasSubtitles, MultiAudio => media.MultiAudio, _ => false
        });
}
