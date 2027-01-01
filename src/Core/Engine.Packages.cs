using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MultiTunnelDL.Core;

public sealed record DownloadBatchOptions(string? Package = null, string? Folder = null, bool PackageFolder = false,
    string? NamePattern = null, string? Comment = null, int Priority = 0, bool StartPaused = false, bool? AutoExtractZip = null,
    bool UseRules = true, int? HlsMaximumHeight = null, int? DownloadLimitKiB = null, string? DestinationPolicy = null,
    DateTimeOffset? NotBefore = null, int? HttpConnections = null)
{
    public bool? UsenetPar2Repair { get; init; }
    public bool? AutoExtractAdditionalFormats { get; init; }
    public bool? AutoExtractSplitZip { get; init; }
    public string? ArchiveFolder { get; init; }
}
public sealed record DownloadImportIssue(int Position, string Reason, int? Group = null);
public sealed record CrawlImportEntry(string Name, string Protocol, string Host, string? Package, string? Folder,
    string? NamePattern, int? Connections, bool StartsPaused, bool HasArchivePasswords, bool HasFilePassword, int? Group = null);
public sealed record CrawlImportSelection(string? Revision, int[]? Groups = null, string? ExpectedPlanRevision = null, string? Route = null);
public sealed record CrawlImportPreview(CrawlImportEntry[] Entries, DownloadImportIssue[] Issues, int UninspectedPages)
{
    public string Revision { get; init; } = "";
    public int[] Groups { get; init; } = [];
    public DownloadQueuePreview? Queue { get; init; }
    public string? PlanRevision { get; init; }
}
public sealed record DownloadImportAnalysis(DownloadDraft[] Downloads, DownloadImportIssue[] Issues)
{
    internal CrawlPageRequest[] CrawlPages { get; init; } = [];
    public int UninspectedPageCount => CrawlPages.Length;
}

internal sealed record CrawlPageRequest(int Position, DownloadInput Link, CrawlJob Job);

public sealed partial class Engine
{
    private static readonly Regex NameField = new(@"\{(name|ext|type|host|index|package)\}", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex PastedLink = new(@"(?:https?://|ftp(?:s|es|si)?://|magnet:\?|multitunneldl://|gopeed:///|ed2k://|gnutella://|fasttrack://|arlnk:(?://)?)[^\s<>""'\x00-\x1F]+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    public static DownloadInput[] ParseIntakeText(string text, bool supportedOnly = false)
    {
        if (text.Length > 512 * 1024) throw new FormatException(I18n.Diagnostic("The inserted text is larger than 512 KiB.", "40d3c5146ddc"));
        if (LooksLikePlaylist(text))
        {
            if (supportedOnly) return [];
            throw new FormatException(I18n.Diagnostic("Open the playlist in the channel list preview.", "c36b19c50a47"));
        }
        return text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).SelectMany(line =>
        {
            if (AresLink.IsLink(line) || FastTrackLink.IsPreviewLink(line)) return ExpandPastedLink(line, supportedOnly);
            var matches = PastedLink.Matches(line);
            if (matches.Count == 0) return supportedOnly ? [] : new[] { new DownloadInput(line) };
            return matches.SelectMany(match => ExpandPastedLink(match.Index > 0 && line[match.Index - 1] == '(' &&
                match.Value.EndsWith(')') ? match.Value[..^1] : match.Value, supportedOnly));
        }).Take(supportedOnly ? 500 : 501).ToArray();
    }

    private static DownloadInput[] ExpandPastedLink(string value, bool supportedOnly)
    {
        if (value.StartsWith("gopeed:///", StringComparison.OrdinalIgnoreCase) ||
            value.StartsWith("multitunneldl://", StringComparison.OrdinalIgnoreCase))
        {
            try { return ParseDownloadUri(value); }
            catch (FormatException) { return supportedOnly ? [] : [new(value)]; }
        }
        if (supportedOnly)
        {
            try { ValidateExternalDownload(new(value)); }
            catch (FormatException) { return []; }
        }
        return [new(value)];
    }

    private sealed record CrawlImportSource(CrawlJob[] Jobs, DownloadImportIssue[] Issues, string Revision);

    public Task<CrawlImportPreview> PreviewCrawlImport(string path, CancellationToken token) =>
        PreviewCrawlImport(path, null, token);

    public async Task<CrawlImportPreview> PreviewCrawlImport(string path, CrawlImportSelection? selection, CancellationToken token)
    {
        var (source, analysis) = await ReadCrawlImport(path, selection, token);
        lock (gate)
        {
            var (routes, queue, planRevision) = PlanCrawlQueue(source, analysis.Downloads, selection?.Route);
            var entries = analysis.Downloads.Select((draft, index) =>
            {
                var options = ResolvePackageRule(draft, new(StartPaused: true), routes[index]).Options;
                string name = ApplyNamePattern(draft.FileName, draft.Job with
                { OutputNamePattern = options.NamePattern, Package = options.Package, PackageIndex = index + 1 });
                return new CrawlImportEntry(name, draft.Kind, draft.Hoster, options.Package,
                    options.Folder ?? state.Settings.Folder, options.NamePattern, draft.Kind == "http" ? options.HttpConnections : null,
                    options.StartPaused, draft.ImportedArchivePasswords.Length > 0, draft.HasImportedFilePassword, draft.ImportedGroup);
            }).ToArray();
            return new(entries, analysis.Issues, analysis.UninspectedPageCount)
            { Revision = source.Revision, Groups = source.Jobs.Select(job => job.Group).ToArray(), Queue = queue, PlanRevision = planRevision };
        }
    }

    public Task<object> QueueCrawlImport(string path, string? route, CancellationToken token) =>
        QueueCrawlImport(path, route, null, token);

    public async Task<object> QueueCrawlImport(string path, string? route, CrawlImportSelection? selection, CancellationToken token)
    {
        string? expected = selection?.ExpectedPlanRevision;
        if (expected is not null && (expected.Length != 64 || !expected.All(char.IsAsciiHexDigit) || selection?.Revision is null))
            throw new FormatException(I18n.Diagnostic("Enter the file and plan version from the Crawljob preview.", "69361d951791"));
        route ??= selection?.Route;
        var (source, analysis) = await ReadCrawlImport(path, selection, token);
        var drafts = analysis.Downloads;
        object queue = new { added = Array.Empty<string>(), duplicates = 0 };
        lock (gate)
        {
            token.ThrowIfCancellationRequested();
            if (expected is not null)
            {
                var (routes, _, revision) = PlanCrawlQueue(source, drafts, route);
                if (!string.Equals(revision, expected, StringComparison.OrdinalIgnoreCase))
                    throw new DownloadQueueRevisionException(revision);
                queue = QueuePreparedDownloads(drafts, routes, new(StartPaused: true));
            }
            else if (drafts.Length > 0)
            {
                var routes = PlannedCrawlRoutes(drafts, route);
                if (routes.Contains(DirectRoute)) throw new FormatException("Select a protected order route.");
                queue = QueuePreparedDownloads(drafts, routes, new(StartPaused: true));
            }
        }
        return new { queue, source.Revision, Groups = source.Jobs.Select(job => job.Group).ToArray(), analysis.Issues, analysis.UninspectedPageCount };
    }

    private (string?[] Routes, DownloadQueuePreview? Queue, string? Revision) PlanCrawlQueue(
        CrawlImportSource source, DownloadDraft[] drafts, string? requestedRoute)
    {
        if (drafts.Length == 0) return ([], null, null);
        var routes = PlannedCrawlRoutes(drafts, requestedRoute);
        var queue = PreviewPreparedQueue(drafts, routes, new(StartPaused: true));
        if (routes.Contains(DirectRoute))
        {
            var blocked = queue.Items.Select((item, index) => routes[index] == DirectRoute ? new DownloadQueuePreviewItem(item.Input,
                "blocked", item.Protocol, DirectRoute, Code: "protected-route-required", Detail: "Select a protected order route.") : item).ToArray();
            return (routes, new(blocked), null);
        }
        string? revision = queue.Revision is { } plan ? Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        { Source = source.Revision, Groups = source.Jobs.Select(job => job.Group).ToArray(), Plan = plan }, Storage.Json))) : null;
        return (routes, queue, revision);
    }

    private string?[] PlannedCrawlRoutes(DownloadDraft[] drafts, string? route) =>
        route is null or "auto" ? PlanDownloads(drafts).Select(row => row.SuggestedRoute).ToArray() :
            Enumerable.Repeat<string?>(route, drafts.Length).ToArray();

    private async Task<(CrawlImportSource Source, DownloadImportAnalysis Analysis)> ReadCrawlImport(
        string path, CrawlImportSelection? selection, CancellationToken token)
    {
        if (!path.EndsWith(".crawljob", StringComparison.OrdinalIgnoreCase)) throw new FormatException("Select a .crawljob file.");
        path = LocalShareFiles.ValidatePath(path);
        try
        {
            var source = await ReadCrawlSource(path, selection, token);
            var analysis = await AnalyzeDownloadInputs([new(path, Local: true)], token, allowDlcKeyLookup: false, preparedCrawl: source);
            return (source, analysis);
        }
        catch (Exception error) when (selection is null && error is IOException or FormatException or ArgumentException or
            UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            DownloadImportIssue[] issues = [new(1, error is FormatException ? error.Message : "Invalid or unreadable metadata file.")];
            return (new([], issues, ""), new([], issues));
        }
    }

    private static async Task<CrawlImportSource> ReadCrawlSource(string path, CrawlImportSelection? selection, CancellationToken token)
    {
        using var input = LocalShareFiles.Open(path);
        var bytes = await Torrent.ReadBounded(input, 256 * 1024, token);
        string digest = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var at = DateTimeOffset.Now;
        if (selection is { Revision: not null } || selection?.Groups is not null)
        {
            string[] parts = selection.Revision is { Length: <= 112 } revision ? revision.Split('|', 2) : [];
            if (parts.Length != 2 || !DateTimeOffset.TryParseExact(parts[0], "O", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out at) || !parts[1].Equals(digest, StringComparison.OrdinalIgnoreCase))
                throw new FormatException(I18n.Diagnostic("The crawljob preview does not fit the current file.", "5247e30e3f67"));
            if (selection.Groups is { } groups &&
                (groups.Length is < 1 or > 100 || groups.Any(group => group is < 1 or > 100) || groups.Distinct().Count() != groups.Length))
                throw new FormatException(I18n.Diagnostic("Provide a list of unique crawljob group numbers between 1 and 100.", "6e672d7acaa0"));
        }
        List<DownloadImportIssue> issues = [];
        var jobs = CrawlJob.Read(bytes, at, (group, reason) => issues.Add(new(1, reason, group)));
        if (selection?.Groups is { } selected)
        {
            var chosen = selected.ToHashSet();
            jobs = jobs.Where(job => chosen.Contains(job.Group)).ToArray();
            if (jobs.Length != chosen.Count) throw new FormatException(I18n.Diagnostic("At least one selected crawljob group is missing or invalid.", "2b362fb54204"));
            issues.RemoveAll(issue => issue.Group is int group && !chosen.Contains(group));
        }
        return new(jobs, [.. issues], FormattableString.Invariant($"{at:O}|{digest}"));
    }

    public Task<DownloadImportAnalysis> AnalyzeDownloads(IEnumerable<DownloadInput> inputs, CancellationToken token,
        bool allowDlcKeyLookup = false) => AnalyzeDownloadInputs(inputs, token, allowDlcKeyLookup);

    private async Task<DownloadImportAnalysis> AnalyzeDownloadInputs(IEnumerable<DownloadInput> inputs, CancellationToken token,
        bool allowDlcKeyLookup, CrawlImportSource? preparedCrawl = null)
    {
        var items = inputs.Take(501).ToArray();
        if (items.Length is < 1 or > 500) throw new FormatException(I18n.Diagnostic("A stack can contain 1 to 500 entries.", "1480d8b70b7a"));
        DownloadLinkFilter[] filters;
        HashSet<string> known;
        lock (gate)
        {
            filters = state.DownloadLinkFilters;
            known = state.Jobs.Select(JobInputKey).ToHashSet(StringComparer.Ordinal);
        }
        HashSet<string> seen = new(StringComparer.Ordinal);
        List<DownloadDraft> drafts = [];
        List<DownloadImportIssue> issues = [];
        List<CrawlPageRequest> pages = [];
        for (var index = 0; index < items.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var input = items[index];
                if (!input.Local && CaptureLinks.Classify(input.Value)?.Kind == "YouTube" && !GetYouTubeOptions().Enabled)
                {
                    issues.Add(new(index + 1, "The YouTube download is disabled under Settings → Plugins."));
                    continue;
                }
                var extension = input.Local ? Path.GetExtension(input.Value).ToLowerInvariant() : "";
                if (extension == ".dlc")
                {
                    if (!allowDlcKeyLookup) throw new FormatException(I18n.Diagnostic("DLC key retrieval was not confirmed.", "5ee053be065d"));
                    foreach (var draft in await ReadDlc(input.Value, token)) Append(draft, index + 1);
                }
                else if (extension is ".metalink" or ".meta4")
                {
                    foreach (var draft in await ReadMetalink(input.Value, token)) Append(draft, index + 1);
                }
                else if (extension == ".emulecollection")
                {
                    await using var file = File.OpenRead(input.Value);
                    var links = Ed2kCollection.Read(await Torrent.ReadBounded(file, 1024 * 1024, token));
                    foreach (var link in links)
                    {
                        try { Append(await PrepareDownload(link, token), index + 1); }
                        catch (FormatException error) { issues.Add(new(index + 1, error.Message)); }
                    }
                }
                else if (extension == ".crawljob")
                {
                    var source = preparedCrawl ?? await ReadCrawlSource(input.Value, null, token);
                    issues.AddRange(source.Issues.Select(issue => issue with { Position = index + 1 }));
                    foreach (var job in source.Jobs)
                    {
                        token.ThrowIfCancellationRequested();
                        if (drafts.Count == 500)
                        {
                            issues.Add(new(index + 1, "The pile is full.", job.Group));
                            break;
                        }
                        try { _ = ValidateBatchOptions(job.Options); }
                        catch (Exception error) when (error is FormatException or ArgumentException or IOException)
                        {
                            issues.Add(new(index + 1, error is FormatException ? error.Message : "Invalid Crawljob Target Options.", job.Group));
                            continue;
                        }
                        if (job.Notice is not null) issues.Add(new(index + 1, job.Notice, job.Group));
                        foreach (var link in job.Links)
                        {
                            token.ThrowIfCancellationRequested();
                            if (drafts.Count == 500)
                            {
                                issues.Add(new(index + 1, "The pile is full.", job.Group));
                                break;
                            }
                            if (job.DeepAnalysis && CaptureLinks.Classify(link.Value) is null &&
                                Uri.TryCreate(link.Value, UriKind.Absolute, out var page) && page.Scheme is "http" or "https")
                            {
                                if (pages.Count < 8 && IsPublicHttpsAddress(page)) pages.Add(new(index + 1, link, job));
                                else issues.Add(new(index + 1, "The Crawljob page search supports up to eight public HTTPS pages per stack.", job.Group));
                                continue;
                            }
                            try { Append(ApplyCrawlOptions(await PrepareDownload(link, token), job, multipleResults: false), index + 1); }
                            catch (Exception error) when (error is FormatException or IOException or ArgumentException or UnauthorizedAccessException)
                            { issues.Add(new(index + 1, "The crawljob link could not be prepared as a download.", job.Group)); }
                        }
                    }
                }
                else Append(await PrepareDownload(input, token), index + 1);
            }
            catch (Exception error) when (error is IOException or FormatException or ArgumentException or UnauthorizedAccessException or
                System.Xml.XmlException or System.Text.Json.JsonException)
            {
                bool detailedError = items[index].Local &&
                    (items[index].Value.EndsWith(".dlc", StringComparison.OrdinalIgnoreCase) && error is IOException or FormatException ||
                     items[index].Value.EndsWith(".crawljob", StringComparison.OrdinalIgnoreCase) && error is FormatException);
                issues.Add(new(index + 1, detailedError ? error.Message : items[index].Local ? "Invalid or unreadable metadata file." :
                    "The entry is not a supported download link."));
            }
        }
        return new([.. drafts], [.. issues.OrderBy(issue => issue.Position).ThenBy(issue => issue.Group)]) { CrawlPages = [.. pages] };

        void Append(DownloadDraft draft, int position)
        {
            if (MatchingDownloadLinkFilter(filters, draft.Job.Host, draft.Link, draft.FileName) is { Allow: false })
                issues.Add(new(position, "Excluded by a link filter.", draft.ImportedGroup));
            else if (known.Contains(draft.Key)) issues.Add(new(position, "Already in the download list.", draft.ImportedGroup));
            else if (!seen.Add(draft.Key)) issues.Add(new(position, "Double entry in stack.", draft.ImportedGroup));
            else if (drafts.Count == 500) issues.Add(new(position, "The pile is full.", draft.ImportedGroup));
            else drafts.Add(draft);
        }
    }

    public Task<DownloadImportAnalysis> InspectCrawlPages(DownloadImportAnalysis analysis, CancellationToken token) =>
        InspectCrawlPages(analysis, DiscoverPageLinks, token);

    internal async Task<DownloadImportAnalysis> InspectCrawlPages(DownloadImportAnalysis analysis,
        Func<string, CancellationToken, Task<PageLinks>> discover, CancellationToken token)
    {
        if (analysis.CrawlPages.Length == 0) return analysis;
        List<DownloadDraft> drafts = [.. analysis.Downloads];
        List<DownloadImportIssue> issues = [.. analysis.Issues];
        var seen = drafts.Select(draft => draft.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var page in analysis.CrawlPages)
        {
            token.ThrowIfCancellationRequested();
            if (drafts.Count >= 500)
            {
                issues.Add(new(page.Position, "The pile is full.", page.Job.Group));
                break;
            }
            try
            {
                var found = await discover(page.Link.Value, token);
                if (found.Truncated) issues.Add(new(page.Position, "Only the first part of the crawljob page was evaluated.", page.Job.Group));
                if (found.Links.Length == 0) issues.Add(new(page.Position, "No download links were found on the Crawljob page.", page.Job.Group));
                else
                {
                    var expanded = await AnalyzeDownloads(found.Links.Select(link => new DownloadInput(link.Url)), token);
                    issues.AddRange(expanded.Issues.Select(issue => issue with { Position = page.Position, Group = page.Job.Group }));
                    foreach (var draft in expanded.Downloads)
                    {
                        if (!seen.Add(draft.Key)) continue;
                        if (drafts.Count == 500) { issues.Add(new(page.Position, "The pile is full.", page.Job.Group)); break; }
                        drafts.Add(ApplyCrawlOptions(draft, page.Job, multipleResults: found.Links.Length != 1));
                    }
                }
            }
            catch (Exception error) when (error is IOException or FormatException or HttpRequestException)
            { issues.Add(new(page.Position, error is FormatException ? error.Message : "The crawljob page could not be read via the selected connection.", page.Job.Group)); }
        }
        return new([.. drafts], [.. issues]);
    }

    private static DownloadDraft ApplyCrawlOptions(DownloadDraft draft, CrawlJob job, bool multipleResults)
    {
        draft.ImportedGroup = job.Group;
        draft.ImportedOptions = multipleResults ? job.Options with { NamePattern = null } : job.Options;
        draft.ImportedOptionsOverrideRules = job.OverrideRules;
        draft.ImportedArchivePasswords = job.ArchivePasswords;
        draft.ImportedFilePassword = job.FilePassword;
        return draft;
    }

    private DownloadBatchOptions ValidateBatchOptions(DownloadBatchOptions options) => ValidateBatchOptions(options, GetSettings().Folder);

    private static DownloadBatchOptions ValidateBatchOptions(DownloadBatchOptions options, string defaultFolder)
    {
        var package = options.Package?.Trim();
        var pattern = options.NamePattern?.Trim();
        var comment = options.Comment?.Trim();
        var folder = options.Folder?.Trim();
        var archiveFolder = NullIfBlank(options.ArchiveFolder);
        if (archiveFolder is not null)
        {
            _ = ArchiveExtraction.Validate(new(Folder: archiveFolder));
            archiveFolder = Path.GetFullPath(archiveFolder);
        }
        if (package?.Length > 100 || comment?.Length > 500 || options.Priority is < -3 or > 3 ||
            package?.Any(char.IsControl) == true || comment?.Any(char.IsControl) == true)
            throw new FormatException(I18n.Diagnostic("Package, comment or priority are invalid.", "f3d85f8487f8"));
        if (options.HlsMaximumHeight is < 0 or > 8640)
            throw new FormatException(I18n.Diagnostic("The HLS resolution limit shall be between 0 and 8640 pixels.", "6eb0327d42d8"));
        ValidateDownloadLimit(options.DownloadLimitKiB);
        if (options.HttpConnections is < 1 or > 8) throw new FormatException(I18n.Diagnostic("For HTTP, 1 to 8 connections are possible.", "81ff473c2382"));
        ValidateDestinationPolicy(options.DestinationPolicy);
        if (!string.IsNullOrEmpty(pattern) && (pattern.Length > 180 || pattern.Any(char.IsControl) ||
            NameField.Replace(pattern, "").IndexOfAny(['{', '}']) >= 0))
            throw new FormatException(I18n.Diagnostic("Use {name}, {ext}, {type}, {host}, {index} or {package} in the file name template.", "7f818a2659c9"));
        if (string.IsNullOrEmpty(folder)) folder = null;
        else if (!Path.IsPathFullyQualified(folder)) throw new FormatException("Select an absolute destination folder.");
        else folder = Path.GetFullPath(folder);
        if (options.PackageFolder)
        {
            if (string.IsNullOrEmpty(package)) throw new FormatException(I18n.Diagnostic("Enter a package name for the package subfolder.", "c69dda531c40"));
            folder = Path.Combine(folder ?? defaultFolder, SanitizeFileName(package));
        }
        return options with { Package = string.IsNullOrEmpty(package) ? null : package, Folder = folder, ArchiveFolder = archiveFolder,
            NamePattern = string.IsNullOrEmpty(pattern) ? null : pattern, Comment = string.IsNullOrEmpty(comment) ? null : comment,
            NotBefore = options.NotBefore?.ToUniversalTime() };
    }

    public string PreviewDownloadName(DownloadDraft draft, string? sourceName, DownloadBatchOptions options, int index, string? routeId = null)
    {
        DownloadBatchOptions batch;
        lock (gate) batch = ResolvePackageRule(draft, options, routeId).Options;
        return ApplyNamePattern(sourceName ?? draft.FileName, draft.Job with
        {
            OutputNamePattern = batch.NamePattern, Package = batch.Package, PackageIndex = index
        });
    }

    private static string ApplyNamePattern(string original, DownloadItem job)
    {
        if (job.OutputNamePattern is not string pattern) return original;
        var baseName = SanitizeFileName(original);
        var result = NameField.Replace(pattern, match => match.Groups[1].Value switch
        {
            "name" => Path.GetFileNameWithoutExtension(baseName),
            "ext" => Path.GetExtension(baseName),
            "type" => Path.GetExtension(baseName).TrimStart('.'),
            "host" => job.Host,
            "index" => job.PackageIndex.ToString("D2", CultureInfo.InvariantCulture),
            "package" => job.Package ?? "",
            _ => ""
        });
        return SanitizeFileName(result);
    }
}
