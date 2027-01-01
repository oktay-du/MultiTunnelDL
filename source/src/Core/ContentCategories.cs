namespace MultiTunnelDL.Core;

public static class ContentCategories
{
    public const string All = "All files";
    public const string Unknown = "Unknown";
    internal const string Movies = "Movies", Television = "Series and TV", Anime = "Anime", Music = "Music",
        Audiobooks = "Audiobooks", Podcasts = "Podcasts", Documents = "Documents", Books = "Books", Comics = "Comics",
        BoysLove = "BL (Boys’ Love)", Manhwa = "Manhwa", Manhua = "Manhua", Webtoon = "Webtoon",
        KDrama = "K-Drama", Hentai = "Hentai (18+)",
        Manga = "Manga", Software = "Programme", SourceCode = "Source code", Games = "Games", Mods = "Mods",
        Images = "Images", Adult = "Eroticism / Pornography (18+)", Data = "Data sets", Other = "Other";

    public static IReadOnlyList<string> BuiltIn { get; } = Array.AsReadOnly(
        new[] { Movies, Television, Anime, Music, Audiobooks, Podcasts, Documents, Books, Comics, Manga, Software,
            SourceCode, Games, Mods, Images, Adult, Data, Other, Manhwa, Manhua, Webtoon, BoysLove, KDrama, Hentai, Unknown });

    internal static bool Restricted(string? section) => section is Adult or Hentai;
    internal static bool Illustrated(string? section) => section is Manga or Manhwa or Manhua or Webtoon;
    internal static bool Special(string? section) => Illustrated(section) || section is Anime or BoysLove or KDrama or Hentai;

    // A title may belong to several shelves, e.g. a Korean webtoon with a BL tag.
    private static readonly System.Text.RegularExpressions.Regex TagPattern = new(
        @"(?<![\p{L}\p{N}])(?:hentai|(?:xxx|porn\p{L}*|erotik\p{L}*|adult(?![ ._-]+swim)|18\+)|manhwas?|manhuas?|mangas?|web[ ._-]?toons?|anime|k[ ._-]?dramas?|korean[ ._-]+drama|boys?[’']?[ ._-]*love|bl|만화|웹툰|한국드라마)(?![\p{L}\p{N}])",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    internal static string[] Subjects(string text)
    {
        List<string>? tags = null;
        foreach (System.Text.RegularExpressions.Match m in TagPattern.Matches(text))
        {
            var value = m.Value.ToLowerInvariant();
            var category = value switch
            {
                "hentai" => Hentai,
                "manga" or "mangas" => Manga,
                "manhwa" or "manhwas" or "만화" => Manhwa,
                "manhua" or "manhuas" => Manhua,
                "anime" => Anime,
                "웹툰" => Webtoon,
                "한국드라마" => KDrama,
                _ when value.StartsWith("web") => Webtoon,
                _ when value.StartsWith('k') => KDrama,
                _ when value.StartsWith('b') => BoysLove,
                _ => Adult
            };
            tags ??= [];
            if (!tags.Contains(category)) tags.Add(category);
        }
        return tags?.ToArray() ?? [];
    }

    internal static string? Restriction(string? declared, string? card, string[] topics)
    {
        if (declared == Hentai || card == Hentai || topics.Contains(Hentai)) return Hentai;
        return declared == Adult || card == Adult || topics.Contains(Adult) ? Adult : null;
    }

    internal static string? Topic(string[] tags) =>
        tags.FirstOrDefault(Illustrated) ?? tags.FirstOrDefault(t => t is Anime or KDrama) ?? tags.FirstOrDefault(t => t == BoysLove);

    internal static string Classify(string title, string? category)
    {
        var topics = Subjects(title);
        if (Restriction(category, null, topics) is {} restricted) return restricted;
        if (category is null or "" or Unknown or Other or Books or Comics or Documents or Television or Movies)
            return Topic(topics) ?? category ?? FromFileName(title);
        return category;
    }

    internal static bool Matches(SearchHit hit, string? filter) => Matches(hit.Title, hit.ContentCategory, filter);

    internal static bool Matches(string title, string? declared, string? filter)
    {
        var category = Classify(title, declared);
        if (filter is null or All) return !Restricted(category);
        if (category.Equals(filter, StringComparison.OrdinalIgnoreCase)) return true;
        if (Restricted(category) || Restricted(filter)) return false;
        return declared == filter || Special(filter) && Subjects(title).Contains(filter);
    }

    public static string FromFileName(string name) => Path.GetExtension(name.Trim()).ToLowerInvariant() switch
    {
        ".mp3" or ".flac" or ".wav" or ".m4a" or ".ogg" or ".opus" or ".aac" or ".alac" or ".aiff" => Music,
        ".m4b" => Audiobooks,
        ".epub" or ".mobi" or ".azw" or ".azw3" => Books,
        ".cbz" or ".cbr" or ".cb7" => Comics,
        ".jpg" or ".jpeg" or ".png" or ".gif" or ".webp" or ".avif" or ".bmp" or ".tiff" or ".svg" or ".heic" => Images,
        ".pdf" or ".txt" or ".md" or ".doc" or ".docx" or ".docm" or ".dotx" or ".dotm" or ".odt" or ".ott" or
        ".html" or ".htm" or ".xhtml" or ".rtf" or ".xls" or ".xlsx" or ".xlsm" or ".xltx" or ".xltm" or ".ods" or ".ots" or
        ".ppt" or ".pptx" or ".pptm" or ".ppsx" or ".ppsm" or ".potx" or ".potm" or ".odp" or ".otp" => Documents,
        ".exe" or ".msi" or ".msix" or ".appx" or ".apk" or ".deb" or ".rpm" or ".dmg" => Software,
        ".c" or ".h" or ".cpp" or ".cs" or ".go" or ".rs" or ".py" or ".js" or ".java" or ".rb" => SourceCode,
        ".csv" or ".tsv" or ".parquet" or ".feather" or ".arff" or ".jsonl" or ".ndjson" => Data,
        _ => Unknown
    };

    internal static string NormalizeCategory(string category)
    {
        var value = category.Trim();
        if (value.Length == 0) return Unknown;
        if (value.Length > 64 || value.Any(char.IsControl) || value.Equals(All, StringComparison.OrdinalIgnoreCase))
            throw new FormatException(I18n.Diagnostic("A category can have up to 64 characters. “All files” is the view as a whole.", "8e0258b3c2d7"));
        return BuiltIn.FirstOrDefault(known => known.Equals(value, StringComparison.OrdinalIgnoreCase)) ?? value;
    }

    internal static string[] NormalizeTags(IEnumerable<string> tags)
    {
        var values = tags.Select(tag => tag?.Trim() ?? throw new FormatException(I18n.Diagnostic("Tags must be text values.", "62e3d6cc4d1f")))
            .Where(tag => tag.Length > 0).Take(21).ToArray();
        if (values.Length > 20 || values.Any(tag => tag.Length > 40 || tag.Contains(',') || tag.Any(char.IsControl)))
            throw new FormatException(I18n.Diagnostic("Up to 20 tags with a maximum of 40 characters are possible.", "0249b674f17c"));
        return values.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal static string? FromIndexerCodes(IEnumerable<int> codes)
    {
        var values = codes.Distinct().ToArray();
        if (values.Any(code => code is >= 6000 and < 7000)) return Adult;
        var precise = values.Select(code => (Code: code, Category: code switch
        {
            3030 => Audiobooks, 3050 => Podcasts, 4050 => Games, 5070 => Anime, 5080 => Documents, 7030 => Comics,
            _ => null
        })).Where(item => item.Category is not null).ToArray();
        var preciseFamilies = precise.Select(item => item.Code / 1000).ToHashSet();
        var broad = values.Where(code => !preciseFamilies.Contains(code / 1000)).Select(code => code switch
        {
            >= 1000 and < 2000 => Games,
            >= 2000 and < 3000 => Movies,
            3010 or 3020 or 3040 => Music,
            4010 or 4020 or 4030 or 4040 or 4060 or 4070 => Software,
            >= 5000 and < 6000 => Television,
            7000 or 7020 => Books,
            8000 or 8010 => Other,
            _ => null
        });
        var categories = precise.Select(item => item.Category).Concat(broad).OfType<string>().Distinct().ToArray();
        return categories.Length switch { 0 => null, 1 => categories[0], _ => Unknown };
    }
}
