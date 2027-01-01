namespace MultiTunnelDL.Core;

public sealed record ContentFileType(string Code, string Label);

public static class ContentFileTypes
{
    private sealed record Definition(ContentFileType Type, HashSet<string> Extensions);

    private static readonly Definition[] Definitions =
    [
        Type("audio", "Audio", [".mp3", ".flac", ".wav", ".m4a", ".m4b", ".ogg", ".opus", ".aac", ".wma", ".aiff", ".ape", ".alac"]),
        Type("video", "Video", [".mp4", ".mkv", ".avi", ".webm", ".mov", ".m4v", ".wmv", ".mpg", ".mpeg", ".ts", ".m2ts", ".mts", ".flv"]),
        Type("images", "Images", [".jpg", ".jpeg", ".png", ".gif", ".webp", ".avif", ".bmp", ".heic", ".tif", ".tiff", ".svg", ".psd", ".xcf"]),
        Type("documents", "Documents", [".pdf", ".epub", ".txt", ".md", ".doc", ".docx", ".docm", ".dotx", ".dotm",
            ".odt", ".ott", ".html", ".htm", ".xhtml", ".rtf", ".xls", ".xlsx", ".xlsm", ".xltx", ".xltm", ".ods", ".ots",
            ".ppt", ".pptx", ".pptm", ".ppsx", ".ppsm", ".potx", ".potm", ".odp", ".otp"]),
        Type("archives", "Archives", [".zip", ".7z", ".rar", ".tar", ".tar.gz", ".tgz", ".gz", ".xz", ".iso", ".bz2", ".tar.bz2", ".tar.xz", ".zst"]),
        Type("software", "Programme", [".exe", ".msi", ".msix", ".apk", ".appx", ".deb", ".rpm", ".dmg", ".pkg", ".appimage"]),
        Type("books", "Books and comics", [".epub", ".mobi", ".azw", ".azw3", ".djvu", ".cbr", ".cbz", ".cb7"]),
        Type("datasets", "Data sets", [".csv", ".tsv", ".jsonl", ".ndjson", ".parquet", ".feather", ".arrow", ".geojson"]),
        Type("subtitles", "Subtitles", [".srt", ".vtt", ".ass", ".ssa", ".sub", ".sup", ".ttml"]),
        Type("code", "Source code", [".cs", ".c", ".h", ".cpp", ".hpp", ".rs", ".go", ".java", ".kt", ".swift", ".py", ".rb", ".js", ".ts",
            ".tsx", ".jsx", ".php", ".lua", ".sh", ".ps1", ".sql"])
    ];

    private static readonly HashSet<string> KnownExtensions = Definitions.SelectMany(definition => definition.Extensions)
        .ToHashSet(StringComparer.OrdinalIgnoreCase);
    private static readonly string[] CompoundExtensions = KnownExtensions.Where(extension => extension.LastIndexOf('.') > 0)
        .OrderByDescending(extension => extension.Length).ToArray();

    internal static string? ExtensionOf(string filename)
    {
        string value = filename.Trim();
        foreach (var compound in CompoundExtensions)
            if (value.EndsWith(compound, StringComparison.OrdinalIgnoreCase)) return compound;
        var extension = Path.GetExtension(value);
        return KnownExtensions.Contains(extension) ? extension.ToLowerInvariant() : null;
    }

    public static ContentFileType[] Options() => Definitions.Select(definition => definition.Type).ToArray();

    public static string? Normalize(string? value)
    {
        var code = value?.Trim().ToLowerInvariant();
        if (code is null or "" or "all") return null;
        if (!Definitions.Any(definition => definition.Type.Code == code))
            throw new FormatException(I18n.Diagnostic("Unknown file type.", "75c1d7f669fa"));
        return code;
    }

    public static bool Matches(string? extension, string? code)
    {
        if (code is null) return true;
        return Definitions.FirstOrDefault(definition => definition.Type.Code == code) is { } selected &&
            extension is not null && selected.Extensions.Contains(extension);
    }

    private static Definition Type(string code, string label, string[] extensions) =>
        new(new(code, label), new(extensions, StringComparer.OrdinalIgnoreCase));
}
