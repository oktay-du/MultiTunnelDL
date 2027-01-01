using System.Text.Json;
using System.Text.Json.Serialization;

namespace MultiTunnelDL.Core;

public sealed record PackageRule(string Name, string? HostSuffix = null, string? Extension = null, string? SourceContains = null,
    DownloadBatchOptions? Apply = null, bool Enabled = true, string? FileNameContains = null, string? PackageContains = null,
    long? MinimumBytes = null, long? MaximumBytes = null, string? Availability = null, bool ContinueMatching = false)
{
    public string? Category { get; init; }
    public string? Protocol { get; init; }
    public string? SearchProvider { get; init; }
    public string[]? RequiredTags { get; init; }
}
public sealed record PackageRulePreviewInput(string? Link, string? Category = null, string? SearchProvider = null, string[]? Tags = null);
public sealed record PackageRuleMatch(string? Rule, DownloadBatchOptions Options)
{
    public string[] MatchedRules { get; init; } = [];
}

public sealed partial class Engine
{
    private static readonly JsonSerializerOptions PackageRuleJson = new(Storage.Json)
    { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };

    public PackageRule[] ParsePackageRules(string json) => ParsePackageRules(json, GetSettings().Folder);

    internal static PackageRule[] ParseSavedPackageRules(string json) => ParsePackageRules(json, Storage.Read().Settings.Folder);

    private static PackageRule[] ParsePackageRules(string json, string defaultFolder)
    {
        if (json.Length > 262144) throw new FormatException(I18n.Diagnostic("Package rules may comprise up to 256 KiB text together.", "43cd4377b257"));
        try
        {
            return ValidatePackageRules(JsonSerializer.Deserialize<PackageRule[]>(json, PackageRuleJson) ??
                throw new FormatException(I18n.Diagnostic("A JSON list of package rules is required.", "358d13ec7592")), defaultFolder);
        }
        catch (JsonException error) { throw new FormatException(I18n.Diagnostic("The JSON list contains an invalid packet rule.", "3c33416ef524"), error); }
    }

    public PackageRule[] ReplacePackageRules(string json)
    {
        var rules = ParsePackageRules(json);
        SetPackageRules(rules);
        return rules;
    }

    public Task<PackageRuleMatch> PreviewPackageRuleForLink(string url, string? category, CancellationToken token) =>
        PreviewPackageRuleForLink(new(url, category), token);

    public async Task<PackageRuleMatch> PreviewPackageRuleForLink(PackageRulePreviewInput input, CancellationToken token,
        IEnumerable<PackageRule>? proposed = null)
    {
        var draft = await PreparePackageRuleDraft(input, token);
        return proposed is null ? PreviewPackageRule(draft, new()) : PreviewPackageRules(proposed, draft);
    }

    internal static async Task<PackageRuleMatch> PreviewSavedPackageRule(PackageRulePreviewInput input, CancellationToken token)
    {
        var draft = await PreparePackageRuleDraft(input, token);
        var saved = Storage.Read();
        return ResolvePackageRule(draft, new(), null, saved.PackageRules, saved.Settings.Folder);
    }

    private static async Task<DownloadDraft> PreparePackageRuleDraft(PackageRulePreviewInput input, CancellationToken token)
    {
        var draft = await PrepareDownload(new(input.Link ?? throw new FormatException(I18n.Diagnostic("Provide a download link for the preview.", "9e8bb0d27016"))), token);
        if (input.Category is not null || input.Tags is not null)
            draft.SetClassification(input.Category, input.Tags);
        draft.Job.SearchSource = RuleText(input.SearchProvider, "Search providers");
        return draft;
    }

    public PackageRule[] PackageRules()
    {
        lock (gate) return state.PackageRules.Select(rule => rule with { RequiredTags = rule.RequiredTags?.ToArray() }).ToArray();
    }

    public void SetPackageRules(IEnumerable<PackageRule> file)
    {
        var clean = ValidatePackageRules(file);
        lock (gate)
        {
            var previous = state.PackageRules;
            state.PackageRules = [.. clean];
            try { Storage.Save(state); }
            catch { state.PackageRules = previous; throw; }
        }
    }

    public PackageRule[] ValidatePackageRules(IEnumerable<PackageRule> file) => ValidatePackageRules(file, GetSettings().Folder);

    private static PackageRule[] ValidatePackageRules(IEnumerable<PackageRule> file, string defaultFolder)
    {
        var rules = file.Take(101).ToArray();
        if (rules.Length > 100) throw new FormatException(I18n.Diagnostic("A maximum of 100 package rules are possible.", "ec6c3bc8c8e7"));
        var clean = rules.Select(rule => Clean(rule, defaultFolder)).ToArray();
        if (clean.Select(rule => rule.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != clean.Length)
            throw new FormatException(I18n.Diagnostic("Each package rule needs its own name.", "5edf4520a9b5"));
        return clean;
    }

    public PackageRuleMatch PreviewPackageRule(DownloadDraft draft, DownloadBatchOptions options, string? routeId = null)
    {
        lock (gate) return ResolvePackageRule(draft, options, routeId);
    }

    public PackageRuleMatch PreviewPackageRules(IEnumerable<PackageRule> proposed, DownloadDraft draft)
    {
        var rules = ValidatePackageRules(proposed);
        lock (gate) return ResolvePackageRule(draft, new(), null, rules);
    }

    private static PackageRule Clean(PackageRule rule, string defaultFolder)
    {
        if (rule?.Name?.Trim() is not { Length: > 0 and <= 100 } name || name.Any(char.IsControl) || rule.Apply is null)
            throw new FormatException(I18n.Diagnostic("Package rules need a name and at least one action.", "ed036b7761d1"));
        string? host = NullIfBlank(rule.HostSuffix)?.TrimStart('.');
        if (host is not null && Uri.CheckHostName(host) == UriHostNameType.Unknown)
            throw new FormatException($"{I18n.Diagnostic("Invalid hoster in package rule", "544f91dd066e")} {name}.");
        if (host is not null && Uri.TryCreate("https://" + host, UriKind.Absolute, out var domain))
            host = domain.IdnHost;
        var extension = NullIfBlank(rule.Extension);
        if (extension is not null)
        {
            extension = "." + extension.TrimStart('.');
            if (extension.Length is < 2 or > 16 || extension.AsSpan(1).ToArray().Any(character => !char.IsAsciiLetterOrDigit(character)))
                throw new FormatException($"{I18n.Diagnostic("Invalid file extension in package rule", "9e433e813d21")} {name}.");
        }
        var source = Condition(rule.SourceContains);
        var filename = Condition(rule.FileNameContains);
        var package = Condition(rule.PackageContains);
        var provider = RuleText(rule.SearchProvider, "Search providers");
        var tags = rule.RequiredTags is { } required ? ContentCategories.NormalizeTags(required) : [];
        var category = NullIfBlank(rule.Category);
        if (category is not null) category = ContentCategories.NormalizeCategory(category);
        var protocol = NullIfBlank(rule.Protocol)?.ToLowerInvariant();
        if (protocol is not (null or "http" or "hls" or "dash" or "ftp" or "torrent" or "usenet" or "nzb" or "ed2k" or "gnutella" or "youtube" or I2pTorrentKind or "ares" or "fasttrack"))
            throw new FormatException($"{I18n.Diagnostic("Unknown protocol in packet rule", "64bea73851f8")} {name}.");
        string? availability = NullIfBlank(rule.Availability);
        if (rule.MinimumBytes is < 0 || rule.MaximumBytes is < 0 || rule.MinimumBytes > rule.MaximumBytes)
            throw new FormatException($"{I18n.Diagnostic("Invalid size limit in package rule", "f5eac250451d")} {name}.");
        if (availability is not (null or "available" or "unavailable" or "authentication" or "password" or "unknown"))
            throw new FormatException($"{I18n.Diagnostic("Unknown File Status in Package Rule", "2325876fd3bc")} {name}.");
        var basic = ValidateBatchOptions(rule.Apply with { PackageFolder = false }, defaultFolder);
        var action = basic with { PackageFolder = rule.Apply.PackageFolder, UseRules = false };
        _ = ValidateBatchOptions(action, defaultFolder);
        if (action is { Package: null, Folder: null, NamePattern: null, Comment: null, Priority: 0, StartPaused: false,
            AutoExtractZip: null, HlsMaximumHeight: null, DownloadLimitKiB: null, DestinationPolicy: null, NotBefore: null,
            HttpConnections: null, UsenetPar2Repair: null, AutoExtractAdditionalFormats: null, AutoExtractSplitZip: null,
            ArchiveFolder: null })
            throw new FormatException($"Paketregel {name} {I18n.Diagnostic("It has no action.", "f5362b21c713")}");
        return new(name, host, extension, source, action, rule.Enabled, filename, package,
            rule.MinimumBytes, rule.MaximumBytes, availability, rule.ContinueMatching)
        {
            Category = category, Protocol = protocol, SearchProvider = provider, RequiredTags = tags.Length == 0 ? null : tags
        };

        string? Condition(string? text)
        {
            var value = NullIfBlank(text);
            if (value?.Length > 256 || value?.Any(char.IsControl) == true) throw new FormatException($"{I18n.Diagnostic("Invalid Condition in Package Rule", "308f6fbea49b")} {name}.");
            return value;
        }
    }

    private PackageRuleMatch ResolvePackageRule(DownloadDraft draft, DownloadBatchOptions options, string? routeId,
        IEnumerable<PackageRule>? proposed = null) => ResolvePackageRule(draft, options, routeId,
            proposed ?? state.PackageRules, state.Settings.Folder);

    private static PackageRuleMatch ResolvePackageRule(DownloadDraft draft, DownloadBatchOptions options, string? routeId,
        IEnumerable<PackageRule> rules, string defaultFolder)
    {
        var imported = draft.ImportedOptions ?? new();
        if (!options.UseRules) return new(null, ValidateBatchOptions(OverlayBatch(imported, options), defaultFolder));
        var facts = draft.PreviewFacts is { } candidate && candidate.RouteId == routeId ? candidate : null;
        DownloadBatchOptions action = imported;
        List<string> names = [];
        foreach (var rule in rules)
        {
            if (!rule.Enabled || rule.Apply is not { } next ||
                !Matches(rule, draft, facts, NullIfBlank(options.Package) ?? action.Package)) continue;
            names.Add(rule.Name);
            action = OverlayBatch(action, next);
            if (!rule.ContinueMatching) break;
        }
        if (draft.ImportedOptionsOverrideRules) action = OverlayBatch(action, imported);
        return new(names.Count == 0 ? null : string.Join(", ", names), ValidateBatchOptions(OverlayBatch(action, options), defaultFolder))
        { MatchedRules = [.. names] };
    }

    private static DownloadBatchOptions OverlayBatch(DownloadBatchOptions previous, DownloadBatchOptions next) =>
        next with
        {
            Package = NullIfBlank(next.Package) ?? previous.Package,
            Folder = NullIfBlank(next.Folder) ?? previous.Folder,
            PackageFolder = next.PackageFolder || previous.PackageFolder,
            NamePattern = NullIfBlank(next.NamePattern) ?? previous.NamePattern,
            Comment = NullIfBlank(next.Comment) ?? previous.Comment,
            Priority = next.Priority == 0 ? previous.Priority : next.Priority,
            StartPaused = next.StartPaused || previous.StartPaused,
            AutoExtractZip = next.AutoExtractZip ?? previous.AutoExtractZip,
            AutoExtractAdditionalFormats = next.AutoExtractAdditionalFormats ?? previous.AutoExtractAdditionalFormats,
            AutoExtractSplitZip = next.AutoExtractSplitZip ?? previous.AutoExtractSplitZip,
            ArchiveFolder = NullIfBlank(next.ArchiveFolder) ?? previous.ArchiveFolder,
            UsenetPar2Repair = next.UsenetPar2Repair ?? previous.UsenetPar2Repair,
            HlsMaximumHeight = next.HlsMaximumHeight ?? previous.HlsMaximumHeight,
            DownloadLimitKiB = next.DownloadLimitKiB ?? previous.DownloadLimitKiB,
            HttpConnections = next.HttpConnections ?? previous.HttpConnections,
            DestinationPolicy = next.DestinationPolicy ?? previous.DestinationPolicy,
            NotBefore = next.NotBefore ?? previous.NotBefore
        };

    private static bool Matches(PackageRule rule, DownloadDraft draft, DownloadPreviewFacts? facts, string? package)
    {
        var name = facts?.Name ?? draft.FileName;
        var category = draft.Job.ContentCategory ?? ContentCategories.FromFileName(name);
        return (rule.Category is null || rule.Category.Equals(category, StringComparison.OrdinalIgnoreCase)) &&
            (rule.Protocol is null || draft.Kind == rule.Protocol || (rule.Protocol == "nzb" && draft.Kind == "usenet")) &&
            (rule.SearchProvider is null || rule.SearchProvider.Equals(draft.Job.SearchSource, StringComparison.OrdinalIgnoreCase)) &&
            (rule.RequiredTags is null || rule.RequiredTags.All(tag => (draft.Job.ContentTags ?? []).Contains(tag, StringComparer.OrdinalIgnoreCase))) &&
            (rule.HostSuffix is null || draft.Job.Host.Equals(rule.HostSuffix, StringComparison.OrdinalIgnoreCase) ||
            draft.Job.Host.EndsWith("." + rule.HostSuffix, StringComparison.OrdinalIgnoreCase)) &&
            (rule.Extension is null || Path.GetExtension(name).Equals(rule.Extension, StringComparison.OrdinalIgnoreCase)) &&
            Contains(draft.Link, rule.SourceContains) && Contains(name, rule.FileNameContains) && Contains(package, rule.PackageContains) &&
            (rule.MinimumBytes is null || facts?.Length is long minimum && minimum >= rule.MinimumBytes) &&
            (rule.MaximumBytes is null || facts?.Length is long maximum && maximum <= rule.MaximumBytes) &&
            (rule.Availability is null || facts?.Status == rule.Availability);

        static bool Contains(string? value, string? term) => term is null || value?.Contains(term, StringComparison.OrdinalIgnoreCase) == true;
    }

    private static string? RuleText(string? value, string label)
    {
        var text = NullIfBlank(value);
        if (text is { Length: > 100 } || text?.Any(char.IsControl) == true)
            throw new FormatException($"{label} {I18n.Diagnostic("may contain up to 100 characters without line breaks.", "2e8909bad376")}");
        return text;
    }

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
