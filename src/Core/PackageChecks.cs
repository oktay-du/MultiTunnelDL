using System.Text.RegularExpressions;

namespace MultiTunnelDL.Core;

public sealed record PackageFinding(string Name, string Category, string? SortGroup, string? CompanionOf,
    string? DuplicateOf, bool SampleName, bool SmallRelativeToVideo, bool Caution, bool Protected, string[] Reasons);
public sealed record PackageReview(PackageFinding[] Files, int NamedSamples, int IdenticalCopies, int CautionCount,
    int CompanionCount, int UnmatchedCompanions);

/// <summary>Pure analysis of a verified manifest. No directory enumeration, process launch, or change to the input.</summary>
public static class PackageChecks
{
    private static readonly HashSet<string> Video = new(StringComparer.OrdinalIgnoreCase)
        { ".mkv", ".avi", ".mp4", ".mov", ".wmv", ".m4v", ".mpg", ".mpeg", ".ts", ".m2ts", ".webm", ".vob", ".flv" };
    private static readonly HashSet<string> Companions = new(StringComparer.OrdinalIgnoreCase)
        { ".sub", ".idx", ".srt", ".ssa", ".ass", ".nfo", ".vtt", ".sup", ".smi" };
    private static readonly HashSet<string> Care = new(StringComparer.OrdinalIgnoreCase)
        { ".url", ".lnk", ".exe", ".msi", ".cmd", ".bat", ".ps1", ".scr", ".vbs", ".js", ".hta", ".com", ".reg" };
    private static readonly Regex Sample = new(@"(?:^|[._ \-])samples?(?:[._ \-]|$)",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);
    private static readonly Regex SubtitleSuffix = new(@"^(?:\.(?:[a-z]{2,3}|forced|default|sdh|signs|foreign|hearingimpaired)){0,4}$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);
    private static readonly Regex Episode = new(@"(?:^|[ ._\-])s([0-9]{1,2})e([0-9]{1,3})(?:[ ._\-]|$|e[0-9])",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);

    public static PackageReview Inspect(ContentIdentity manifest)
    {
        if (manifest.Files.Length is 0 or > 200) throw new FormatException(I18n.Diagnostic("Select 1 to 200 package files for the check.", "eea28b2ed4fd"));
        var files = manifest.Files.OrderBy(f => f.Name,StringComparer.Ordinal).ToArray();
        var media = files.Where(f => Video.Contains(Path.GetExtension(f.Name))).ToArray();
        var largest = media.Select(f => f.Length).DefaultIfEmpty().Max();
        var protectedFolders = files.Where(f => Path.GetFileName(f.Name).ToLowerInvariant() is ".notidy" or ".tidysafe")
            .Select(f => Path.GetDirectoryName(f.Name) ?? "").ToHashSet(StringComparer.OrdinalIgnoreCase);
        var contents = new Dictionary<(long, string),string>();
        var result = new List<PackageFinding>();
        int unmatched = 0;
        foreach (var f in files)
        {
            var name = f.Name;
            var file = Path.GetFileName(name);
            var extension = Path.GetExtension(file);
            var stem = Path.GetFileNameWithoutExtension(file);
            var folder = Path.GetDirectoryName(name) ?? "";
            bool video = Video.Contains(extension);
            var category = ContentCategories.FromFileName(file);
            bool companion = Companions.Contains(extension);
            bool protect = companion || file.Equals("poster.jpg",StringComparison.OrdinalIgnoreCase) ||
                file.Equals("folder.jpg",StringComparison.OrdinalIgnoreCase) ||
                folder.Split(['/', '\\']).Any(x => x.Equals("subs", StringComparison.OrdinalIgnoreCase)) ||
                protectedFolders.Any(p => p.Length == 0 || p.Equals(folder,StringComparison.OrdinalIgnoreCase) ||
                    folder.StartsWith(p + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
            var reasons = new List<string>();
            string? duplicate = null, owner = null, group = null;
            var token = (f.Length, f.Sha256.ToUpperInvariant());
            if (token.Item2.Length == 64 && token.Item2.All(Uri.IsHexDigit) && !contents.TryAdd(token,name))
            {
                duplicate = contents[token];
                reasons.Add("Size and SHA-256 agree with “" + duplicate + "“Agreement”.");
            }
            if (protect) reasons.Add("Protection rule for accompanying file, cover, subtitle folder or protective marker.");
            if (companion)
            {
                var folderForMatch = Path.GetFileName(folder).Equals("subs", StringComparison.OrdinalIgnoreCase)
                    ? Path.GetDirectoryName(folder) ?? "" : folder;
                var candidates = media.Where(m =>
                {
                    if (!string.Equals(Path.GetDirectoryName(m.Name) ?? "", folderForMatch, StringComparison.OrdinalIgnoreCase))
                        return false;
                    var baseName = Path.GetFileNameWithoutExtension(m.Name);
                    return baseName.Length > 0 && stem.StartsWith(baseName, StringComparison.OrdinalIgnoreCase) &&
                        SubtitleSuffix.IsMatch(stem[baseName.Length..]);
                }).OrderByDescending(m => Path.GetFileNameWithoutExtension(m.Name).Length).ToArray();
                if (candidates.Length > 0 && (candidates.Length == 1 ||
                    Path.GetFileNameWithoutExtension(candidates[0].Name).Length >
                    Path.GetFileNameWithoutExtension(candidates[1].Name).Length))
                {
                    owner = candidates[0].Name;
                    reasons.Add("Appropriate video in the selection · " + owner);
                }
                else
                {
                    unmatched++;
                    reasons.Add("No clear video in this selection.");
                }
                category = "Begleitdateien";
            }
            if (video)
            {
                var episode = Episode.Match(stem);
                category = episode.Success ? ContentCategories.Television : "Video";
                if (episode.Success) group = "Series and TV / Season " + episode.Groups[1].Value.PadLeft(2, '0');
                else group = "Video";
            }
            else if (!companion && category != ContentCategories.Unknown) group = category;
            bool sample = !protect && (video || category == ContentCategories.Music) &&
                (Sample.IsMatch(stem) || folder.Split(['/', '\\']).Any(k => k.ToLowerInvariant() is "samples" or "sample"));
            if (sample) reasons.Add("Stand-alone sample pattern in name or folder. Check content manually.");
            bool small = !protect && video && media.Length > 1 && largest > 0 && f.Length < largest &&
                f.Length < 150L * 1024 * 1024 && f.Length * 100m < largest * 8m;
            if (small) reasons.Add("Less than 150 MiB and less than 8% of the largest video.");
            bool caution = Care.Contains(extension);
            if (caution) reasons.Add("Executable file, script or link. Type by extension, no security rating.");
            if (reasons.Count == 0) reasons.Add("No noticeable thing according to these package rules.");
            result.Add(new(name, category, group, owner, duplicate, sample, small, caution, protect, reasons.ToArray()));
        }
        return new(result.ToArray(), result.Count(f => f.SampleName), result.Count(f => f.DuplicateOf != null),
            result.Count(f => f.Caution), result.Count(f => f.CompanionOf != null), unmatched);
    }

    public static string Describe(PackageReview review) =>
        $"Package checking · {review.Files.Length} Files · no file change{Environment.NewLine}" +
        $"{review.NamedSamples} Sample names · {review.IdenticalCopies} Content-like copies · {review.CautionCount} special file types{Environment.NewLine}" +
        $"{review.CompanionCount} associated accompanying files · {review.UnmatchedCompanions} Without a clear allocation{Environment.NewLine}" +
        "Only the selected files are compared. The groups are suggestions." + Environment.NewLine +
        string.Concat(review.Files.Select(f => Environment.NewLine + f.Name + "   ·   " + (f.SortGroup ?? f.Category) +
            Environment.NewLine + string.Join(Environment.NewLine, f.Reasons.Select(t => "    " + t)) + Environment.NewLine));
}
