using System.Buffers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MultiTunnelDL.Core;

public sealed record LibraryQuery(string? Search = null, string? Category = null, string? Protocol = null,
    string? Tag = null, SearchMediaFilter? Media = null, int Offset = 0, int Limit = 200, string? GroupBy = null,
    string? ExpectedRevision = null, string? SearchProvider = null, bool OnlyWithoutSearchProvider = false)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Order { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LibraryConstraints? Constraints { get; init; }
}
public sealed record LibraryConstraints(string[]? Tags = null, string? TagMatch = null, bool OnlyWithoutTags = false,
    string? Folder = null, DateTimeOffset? CompletedFrom = null, DateTimeOffset? CompletedBefore = null,
    long? MinBytes = null, long? MaxBytes = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? FileType { get; init; }
}
public sealed record LibraryGroup(string Kind, string Name);
public sealed record LibraryGroupCount(LibraryGroup Group, int Count);
public sealed record LibraryDownload(TaskOverview Task, string Output, string? ExtractedFolder)
{
    public string[] ExtractedFolders { get; init; } = [];
    public LibraryGroup? Group { get; init; }
}
public sealed record LibraryFacet(string Value, int Count);
public sealed record LibraryFacets(LibraryFacet[] Categories, LibraryFacet[] Protocols, LibraryFacet[] SearchProviders, int WithoutSearchProvider)
{
    public LibraryFacet[] Tags { get; init; } = [];
    public int WithoutTags { get; init; }
}
public sealed record LibraryResult(LibraryDownload[] Items, int Total, int Offset, int Limit)
{
    public string? Revision { get; init; }
    public int? NextOffset { get; init; }
    public LibraryFacets Facets { get; init; } = new([], [], [], 0);
    public LibraryGroupCount[] Groups { get; init; } = [];
}
public sealed record LibraryView(string Id, string Name, LibraryQuery Query)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Revision { get; init; }
}
public sealed record LibraryViewUpdate(string? Name, LibraryQuery? Query, string? Id = null, string? ExpectedRevision = null);
public sealed record LibraryViewPage(int Offset = 0, int Limit = 200, string? ExpectedRevision = null);

public sealed class LibraryViewRevisionException(string scope, string currentRevision) : IOException(
    scope == "view" ? "The library view has been changed since it opened." :
    "The library has changed since it was retrieved. Retrieve the first page.")
{
    public string Scope { get; } = scope;
    public string CurrentRevision { get; } = currentRevision;
}
public sealed record LibraryClassificationUpdate(string[]? Ids, string? Category = null, string[]? Tags = null,
    string TagMode = "add", bool Preview = false, string? ExpectedRevision = null);
public sealed record LibraryClassificationChange(string Id, string Name, string PreviousCategory, string Category,
    string[] PreviousTags, string[] Tags)
{
    public string? PreviousCategoryBasis { get; init; }
    public string? CategoryBasis { get; init; }
}
public sealed record LibraryClassificationResult(int Selected, LibraryClassificationChange[] Changes, bool Preview, string Revision);
public sealed class LibraryClassificationConflictException(string? currentRevision = null, string? missingId = null) : IOException(
    "The selected downloads or the change have changed since the preview.")
{
    public string? CurrentRevision { get; } = currentRevision;
    public string? MissingId { get; } = missingId;
}

public sealed partial class Engine
{
    public static bool IsLibraryDownload(DownloadItem job) => job.Status == "Finished" && job.File.Length > 0 &&
        UsenetTaskPhase(job) is null or "finished";

    public static string[] TaskExtractionFolders(DownloadItem job) => job.Archive switch
    {
        { OutputFolders: { Length: > 0 } paths } => [.. paths],
        { Status: "finished", Folder: { } path } => [path],
        _ => []
    };

    public static LibraryGroup DescribeLibraryGroup(DownloadItem job, string kind) => kind switch
    {
        "folder" => new(kind, Path.IsPathFullyQualified(job.File) ? Path.GetDirectoryName(job.File) ?? job.File : "Location unknown"),
        "artist" => new(kind, job.SearchDetails?.Artist ?? "Without an interpreter"),
        "album" => new(kind, job.SearchDetails?.Album ?? "Without album"),
        "format" => new(kind, TaskMedia(job).Extension ?? "Without file extension"),
        "protocol" => new(kind, job.Kind switch
        {
            "usenet" => "Usenet", "torrent" => "BitTorrent", I2pTorrentKind => "I2P-Torrent", "ed2k" => "eD2k",
            "gnutella" => "Gnutella", "ares" => "Ares", "fasttrack" => "FastTrack", _ => job.Kind.ToUpperInvariant()
        }),
        "category" => new(kind, TaskCategory(job)),
        "source" => new(kind, job.SearchSource ?? "Without search providers"),
        _ => throw new FormatException(I18n.Diagnostic("Select a group by category, memory folder, artist, album, file type, protocol or search provider.", "b1bcd6ba6d09"))
    };

    public LibraryResult LibraryDownloads(LibraryQuery? query = null)
    {
        lock (gate) return LibraryDownloads(state.Jobs, query);
    }

    public static LibraryResult SavedLibraryDownloads(LibraryQuery? query = null) =>
        LibraryDownloads(Storage.Read().Jobs.Select(DescribeSavedJob), query);

    public LibraryClassificationResult ClassifyLibraryDownloads(LibraryClassificationUpdate update)
    {
        lock (gate) return ClassifyLibraryDownloads(state, update);
    }

    internal static LibraryClassificationResult ClassifySavedLibraryDownloads(LibraryClassificationUpdate update) =>
        ClassifyLibraryDownloads(Storage.Read(), update);

    private static LibraryClassificationResult ClassifyLibraryDownloads(State state, LibraryClassificationUpdate update)
    {
        if (update.Ids is not { Length: > 0 and <= 200 } ids ||
            ids.Any(id => string.IsNullOrWhiteSpace(id) || id.Length > 128 || id.Any(char.IsControl)))
            throw new FormatException(I18n.Diagnostic("Choose 1 to 200 finished downloads based on their order IDs.", "1c3dcea42203"));
        if (update.TagMode is not ("add" or "remove" or "replace"))
            throw new FormatException(I18n.Diagnostic("Use add, remove or replace for the tag change.", "27c06a0f7fd6"));
        if (update.ExpectedRevision is { } expected && (expected.Length != 64 || !expected.All(char.IsAsciiHexDigit)))
            throw new FormatException(I18n.Diagnostic("Provide the version of the classification preview.", "49f704b99329"));
        var category = update.Category is null ? null : ContentCategories.NormalizeCategory(update.Category);
        var tags = update.Tags is null ? null : ContentCategories.NormalizeTags(update.Tags);
        if (category is null && (tags is null || tags.Length == 0 && update.TagMode != "replace"))
            throw new FormatException(I18n.Diagnostic("Select a category or specify a tag change.", "6cb9f79d8961"));

        var unique = ids.Distinct(StringComparer.Ordinal).ToArray();
        var requested = unique.ToHashSet(StringComparer.Ordinal);
        var byId = state.Jobs.Where(job => requested.Contains(job.Id) && IsLibraryDownload(job))
            .ToDictionary(job => job.Id, StringComparer.Ordinal);
        foreach (var id in unique)
        {
            if (byId.ContainsKey(id)) continue;
            if (update.ExpectedRevision is not null) throw new LibraryClassificationConflictException(missingId: id);
            throw new FileNotFoundException($"{I18n.Diagnostic("The finished download", "2ed8db0493a7")} {id} {I18n.Diagnostic("was not found.", "efc9e6c5930f")}");
        }
        string revision = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            Category = category, Tags = tags, update.TagMode,
            Items = byId.Values.OrderBy(job => job.Id, StringComparer.Ordinal)
                .Select(job => new { job.Id, job.File, job.CompletedAt, Category = TaskCategory(job), job.ContentCategory, job.ContentCategoryBasis,
                    Tags = job.ContentTags ?? [] }).ToArray()
        })));
        if (update.ExpectedRevision is { } reviewed && !string.Equals(reviewed, revision, StringComparison.OrdinalIgnoreCase))
            throw new LibraryClassificationConflictException(revision);
        var pending = new List<(DownloadItem Job, string? SavedCategory, string? SavedBasis, string[]? SavedTags,
            LibraryClassificationChange Change)>();
        foreach (var id in unique)
        {
            var job = byId[id];
            var previousCategory = TaskCategory(job);
            var previousBasis = DescribeCategoryBasis(job, previousCategory);
            var previousTags = job.ContentTags ?? [];
            var nextCategory = category ?? previousCategory;
            var nextTags = (tags, update.TagMode) switch
            {
                (null, _) => previousTags,
                (_, "add") => previousTags.Union(tags, StringComparer.OrdinalIgnoreCase).ToArray(),
                (_, "remove") => previousTags.Except(tags, StringComparer.OrdinalIgnoreCase).ToArray(),
                _ => tags
            };
            if (nextTags.Length > 20 && !nextTags.SequenceEqual(previousTags, StringComparer.Ordinal))
                throw new FormatException($"{I18n.Diagnostic("The file ‘", "ef119216043e")}{TaskName(job)}{I18n.Diagnostic("“ would receive more than 20 tags.”", "6ca7c24a03c3")}");
            string nextBasis = category is null ? previousBasis : "manual";
            if (previousCategory == nextCategory && previousBasis == nextBasis && previousTags.SequenceEqual(nextTags, StringComparer.Ordinal)) continue;
            pending.Add((job, job.ContentCategory, job.ContentCategoryBasis, job.ContentTags,
                new(id, TaskName(job), previousCategory, nextCategory, [.. previousTags], [.. nextTags])
                { PreviousCategoryBasis = previousBasis, CategoryBasis = nextBasis }));
        }

        if (!update.Preview && pending.Count > 0)
        {
            foreach (var (job, _, _, _, change) in pending)
            {
                if (category is not null) (job.ContentCategory, job.ContentCategoryBasis) = (change.Category, change.CategoryBasis);
                if (tags is not null) job.ContentTags = [.. change.Tags];
            }
            try { Storage.Save(state); }
            catch
            {
                foreach (var (job, savedCategory, savedBasis, savedTags, _) in pending)
                    (job.ContentCategory, job.ContentCategoryBasis, job.ContentTags) = (savedCategory, savedBasis, savedTags);
                throw;
            }
        }
        return new(unique.Length, pending.Select(item => item.Change).ToArray(), update.Preview, revision);
    }

    public LibraryView[] LibraryViews()
    {
        lock (gate) return OrderedLibraryViews(state);
    }

    internal static LibraryView[] SavedLibraryViews() => OrderedLibraryViews(Storage.Read());

    public LibraryView SaveLibraryView(LibraryViewUpdate update)
    {
        lock (gate) return SaveLibraryView(state, update);
    }

    internal static LibraryView SaveStoredLibraryView(LibraryViewUpdate update) => SaveLibraryView(Storage.Read(), update);

    public LibraryView RemoveLibraryView(string id, string? expectedRevision = null)
    {
        lock (gate) return RemoveLibraryView(state, id, expectedRevision);
    }

    internal static LibraryView RemoveStoredLibraryView(string id, string? expectedRevision = null) =>
        RemoveLibraryView(Storage.Read(), id, expectedRevision);

    public LibraryResult RunLibraryView(string id, LibraryViewPage? page = null)
    {
        lock (gate) return RunLibraryView(state, id, page);
    }

    internal static LibraryResult RunSavedLibraryView(string id, LibraryViewPage? page = null) =>
        RunLibraryView(Storage.Read(), id, page);

    private static LibraryResult RunLibraryView(State state, string id, LibraryViewPage? page)
    {
        var view = RequireLibraryView(state, id);
        return LibraryDownloads(state.Jobs, view.Query with
        {
            Offset = page?.Offset ?? 0, Limit = page?.Limit ?? 200, ExpectedRevision = page?.ExpectedRevision
        }, ViewRevision(view));
    }

    private static LibraryView[] OrderedLibraryViews(State state) => state.LibraryViews
        .OrderBy(view => view.Name, StringComparer.OrdinalIgnoreCase)
        .Select(view => view with { Revision = ViewRevision(view) }).ToArray();

    private static string ViewRevision(LibraryView view) => Convert.ToHexStringLower(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(new { view.Id, view.Name, view.Query }, Storage.Json)));

    private static LibraryView SaveLibraryView(State state, LibraryViewUpdate update)
    {
        var name = update.Name?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > 80 || name.Any(char.IsControl))
            throw new FormatException(I18n.Diagnostic("The name of a library view must be 1 to 80 characters.", "c57af3acb740"));
        var query = NormalizeLibraryQuery(update.Query ?? throw new FormatException(I18n.Diagnostic("Enter the filters of the library view.", "339fb62f14bc")))
            with { Offset = 0, Limit = 200, ExpectedRevision = null };
        var existing = update.Id is { } id ? RequireLibraryView(state, id) : null;
        if (update.ExpectedRevision is not null)
        {
            if (existing is null) throw new FormatException(I18n.Diagnostic("A socket can only be specified for an existing view.", "69c8315f3dca"));
            RequireViewRevision(existing, update.ExpectedRevision);
        }
        if (existing is null && state.LibraryViews.Count >= 100)
            throw new InvalidOperationException(I18n.Diagnostic("The library supports up to 100 saved views.", "51384133d7df"));
        if (state.LibraryViews.Any(view => view.Id != existing?.Id && view.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            throw new FormatException(I18n.Diagnostic("A library view with this name already exists.", "e5f4a0e89d9d"));
        var saved = new LibraryView(existing?.Id ?? Guid.NewGuid().ToString("N"), name, query);
        ChangeLibraryViews(state, [.. state.LibraryViews.Where(view => view.Id != saved.Id), saved]);
        return saved with { Revision = ViewRevision(saved) };
    }

    private static LibraryView RemoveLibraryView(State state, string id, string? expectedRevision)
    {
        var view = RequireLibraryView(state, id);
        if (expectedRevision is not null) RequireViewRevision(view, expectedRevision);
        ChangeLibraryViews(state, state.LibraryViews.Where(item => item.Id != view.Id).ToList());
        return view with { Revision = ViewRevision(view) };
    }

    private static void RequireViewRevision(LibraryView view, string expectedRevision)
    {
        ValidateLibraryRevision(expectedRevision);
        var current = ViewRevision(view);
        if (!expectedRevision.Equals(current, StringComparison.OrdinalIgnoreCase))
            throw new LibraryViewRevisionException("view", current);
    }

    private static void ValidateLibraryRevision(string? revision)
    {
        if (revision is not null && (revision.Length != 64 || !revision.All(char.IsAsciiHexDigit)))
            throw new FormatException(I18n.Diagnostic("The library version shall consist of 64 witches.", "682730ddb397"));
    }

    private static LibraryView RequireLibraryView(State state, string id) =>
        state.LibraryViews.Find(view => view.Id.Equals(id, StringComparison.Ordinal)) ??
        throw new FileNotFoundException(I18n.Diagnostic("The stored library view was not found.", "91c417de9323"));

    private static void ChangeLibraryViews(State state, List<LibraryView> next)
    {
        var previous = state.LibraryViews;
        state.LibraryViews = next;
        try { Storage.Save(state); }
        catch { state.LibraryViews = previous; throw; }
    }

    private static LibraryResult LibraryDownloads(IEnumerable<DownloadItem> jobs, LibraryQuery? query, string? viewRevision = null)
    {
        var normalized = NormalizeLibraryQuery(query ?? new());
        ValidateLibraryRevision(normalized.ExpectedRevision);
        var matches = OrderLibraryDownloads(MatchLibraryDownloads(jobs, normalized), normalized.Order).ToArray();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new ArrayBufferWriter<byte>();
        using var json = new Utf8JsonWriter(buffer);
        var filter = normalized with { Offset = 0, Limit = 200, ExpectedRevision = null };
        Include(new { Filter = filter, ViewRevision = viewRevision });
        var page = new List<LibraryDownload>();
        var categories = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var protocols = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var providers = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var grouped = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var tags = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        int withoutProvider = 0, withoutTags = 0;
        for (int index = 0; index < matches.Length; index++)
        {
            var job = matches[index];
            var folders = TaskExtractionFolders(job);
            var item = new LibraryDownload(TaskSummary(job), job.File, folders.Length == 1 ? folders[0] : null)
            {
                ExtractedFolders = folders, Group = normalized.GroupBy is { } group ? DescribeLibraryGroup(job, group) : null
            };
            Include(item);
            if (item.Group is { } bucket) Add(grouped, bucket.Name);
            Add(categories, item.Task.Category ?? ContentCategories.Unknown);
            Add(protocols, item.Task.Protocol);
            if (item.Task.SearchSource is { Length: > 0 } provider) Add(providers, provider);
            else withoutProvider++;
            if (item.Task.Tags is { Length: > 0 } itemTags)
                foreach (string tag in itemTags.Distinct(StringComparer.OrdinalIgnoreCase)) Add(tags, tag);
            else withoutTags++;
            if (index >= normalized.Offset && index - normalized.Offset < normalized.Limit) page.Add(item);
        }
        string revision = Convert.ToHexStringLower(hash.GetHashAndReset());
        if (normalized.ExpectedRevision is { } expected && !expected.Equals(revision, StringComparison.OrdinalIgnoreCase))
            throw new LibraryViewRevisionException("entries", revision);
        return new([.. page], matches.Length, normalized.Offset, normalized.Limit)
        {
            Revision = revision, NextOffset = normalized.Offset < matches.Length - page.Count ? normalized.Offset + page.Count : null,
            Facets = new(Buckets(categories), Buckets(protocols), Buckets(providers), withoutProvider) { Tags = Buckets(tags), WithoutTags = withoutTags },
            Groups = normalized.GroupBy is { } groupKind ? Buckets(grouped)
                .Select(bucket => new LibraryGroupCount(new(groupKind, bucket.Value), bucket.Count)).ToArray() : []
        };

        static void Add(Dictionary<string, int> counts, string value) => counts[value] = counts.GetValueOrDefault(value) + 1;
        static LibraryFacet[] Buckets(Dictionary<string, int> counts) => counts.OrderByDescending(item => item.Value)
            .ThenBy(item => item.Key, StringComparer.OrdinalIgnoreCase).Select(item => new LibraryFacet(item.Key, item.Value)).ToArray();

        void Include<T>(T value)
        {
            buffer.Clear();
            json.Reset(buffer);
            JsonSerializer.Serialize(json, value, Storage.Json);
            json.Flush();
            hash.AppendData(buffer.WrittenSpan);
            hash.AppendData("\0"u8);
        }
    }

    public static IEnumerable<DownloadItem> FilterLibraryDownloads(IEnumerable<DownloadItem> jobs, LibraryQuery query)
    {
        var normalized = NormalizeLibraryQuery(query);
        return OrderLibraryDownloads(MatchLibraryDownloads(jobs, normalized), normalized.Order);
    }

    private static IEnumerable<DownloadItem> OrderLibraryDownloads(IEnumerable<DownloadItem> matches, string? order) =>
        (order switch
        {
            "oldest" => matches.OrderBy(job => job.CompletedAt ?? DateTimeOffset.MaxValue),
            "name" => matches.OrderBy(TaskName, StringComparer.OrdinalIgnoreCase),
            "size" => matches.OrderByDescending(job => job.Bytes),
            _ => matches.OrderByDescending(job => job.CompletedAt)
        }).ThenBy(job => job.Id, StringComparer.Ordinal);

    private static LibraryQuery NormalizeLibraryQuery(LibraryQuery query)
    {
        if (query.Offset < 0 || query.Limit is < 1 or > 1000)
            throw new FormatException(I18n.Diagnostic("Provide a non-negative start index and a limit of 1 to 1000.", "f1b0ce875913"));
        var term = query.Search?.Trim();
        if (term?.Length > 200 || term?.Any(char.IsControl) == true)
            throw new FormatException(I18n.Diagnostic("The library filter can have up to 200 characters.", "628c54a2e603"));
        var category = query.Category is null ? null : ContentCategories.NormalizeCategory(query.Category);
        var protocol = query.Protocol?.Trim();
        var tag = query.Tag?.Trim();
        var source = query.SearchProvider?.Trim();
        if (protocol?.Length > 24 || protocol?.Any(char.IsControl) == true || tag?.Length > 40 || tag?.Any(char.IsControl) == true)
            throw new FormatException(I18n.Diagnostic("Invalid protocol or tag for the library.", "d1bb3d2e6366"));
        if (query.OnlyWithoutSearchProvider && !string.IsNullOrEmpty(source))
            throw new FormatException(I18n.Diagnostic("Select a search provider or listings without a search provider.", "3066c9c085a6"));
        if (source?.Length > 200 || source?.Any(char.IsControl) == true)
            throw new FormatException(I18n.Diagnostic("Invalid search provider for the library.", "0a59acde10f0"));
        var media = query.Media?.Normalize();
        var group = query.GroupBy?.Trim().ToLowerInvariant();
        var order = query.Order?.Trim().ToLowerInvariant();
        if (order is not (null or "" or "recent" or "oldest" or "name" or "size"))
            throw new FormatException(I18n.Diagnostic("Select recent, oldest, name or size as the library sort.", "d96c75289926"));
        if (group is not (null or "category" or "folder" or "artist" or "album" or "format" or "protocol" or "source"))
            throw new FormatException(I18n.Diagnostic("Unknown library grouping.", "2000e6fe0f05"));

        return query with
        {
            Search = string.IsNullOrEmpty(term) ? null : term, Category = category,
            Protocol = string.IsNullOrEmpty(protocol) ? null : protocol, Tag = string.IsNullOrEmpty(tag) ? null : tag,
            Media = media is { Count: > 0 } ? media : null, GroupBy = group, Order = order is "oldest" or "name" or "size" ? order : null,
            SearchProvider = string.IsNullOrEmpty(source) ? null : source,
            Constraints = NormalizeLibraryConstraints(query.Constraints, tag)
        };
    }

    private static LibraryConstraints? NormalizeLibraryConstraints(LibraryConstraints? constraints, string? tag)
    {
        if (constraints is null) return null;
        string? fileType = ContentFileTypes.Normalize(constraints.FileType);
        var tags = ContentCategories.NormalizeTags(constraints.Tags ?? []).Select(value => value.ToLowerInvariant())
            .Order(StringComparer.Ordinal).ToArray();
        var mode = constraints.TagMatch?.Trim().ToLowerInvariant();
        if (mode is not (null or "" or "all" or "any"))
            throw new FormatException(I18n.Diagnostic("Select all or any of the selected tags.", "110baef5267b"));
        if (constraints.OnlyWithoutTags && (tags.Length > 0 || !string.IsNullOrEmpty(tag)))
            throw new FormatException(I18n.Diagnostic("Select specific tags or downloads without tags.", "470ecaac0d27"));
        var folder = constraints.Folder?.Trim();
        if (!string.IsNullOrEmpty(folder))
        {
            if (!Path.IsPathFullyQualified(folder) || folder.Length > 4096 || folder.Any(char.IsControl))
                throw new FormatException(I18n.Diagnostic("Enter a full memory folder.", "82422e3390ae"));
            try { folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)); }
            catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException)
            { throw new FormatException(I18n.Diagnostic("Invalid storage folder.", "e994b23b4064"), error); }
        }
        else folder = null;
        if (constraints.CompletedFrom >= constraints.CompletedBefore)
            throw new FormatException(I18n.Diagnostic("The end of the period must be after the beginning.", "0f351e0f46c3"));
        if (constraints.MinBytes is < 0 || constraints.MaxBytes is < 0 || constraints.MinBytes > constraints.MaxBytes)
            throw new FormatException(I18n.Diagnostic("Specify a valid size range in bytes.", "213b7e49e373"));
        if (tags.Length == 0 && !constraints.OnlyWithoutTags && folder is null && constraints.CompletedFrom is null &&
            constraints.CompletedBefore is null && constraints.MinBytes is null && constraints.MaxBytes is null && fileType is null) return null;
        return constraints with
        {
            Tags = tags.Length > 0 ? tags : null, TagMatch = tags.Length > 1 && mode == "any" ? mode : null, Folder = folder, FileType = fileType,
            CompletedFrom = constraints.CompletedFrom?.ToUniversalTime(), CompletedBefore = constraints.CompletedBefore?.ToUniversalTime()
        };
    }

    private static bool MatchLibraryConstraints(DownloadItem job, LibraryConstraints filter)
    {
        if (filter.FileType is { } type && !ContentFileTypes.Matches(TaskMedia(job).Extension, type) ||
            filter.OnlyWithoutTags && job.ContentTags is { Length: > 0 } ||
            filter.CompletedFrom is { } from && (job.CompletedAt is null || job.CompletedAt < from) ||
            filter.CompletedBefore is { } before && (job.CompletedAt is null || job.CompletedAt >= before) ||
            filter.MinBytes is { } min && job.Bytes < min || filter.MaxBytes is { } max && job.Bytes > max)
            return false;
        if (filter.Tags is { } tags && !(filter.TagMatch == "any" ? tags.Any(HasTag) : tags.All(HasTag)))
            return false;
        return filter.Folder is not { } folder || IsInFolder(job.File, folder) ||
            TaskExtractionFolders(job).Any(path => IsInFolder(path, folder));

        bool HasTag(string tag) => job.ContentTags?.Contains(tag, StringComparer.OrdinalIgnoreCase) == true;

        static bool IsInFolder(string path, string folder)
        {
            if (!Path.IsPathFullyQualified(path)) return false;
            try { path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)); }
            catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException) { return false; }
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            return path.Equals(folder, comparison) || path.StartsWith(
                Path.EndsInDirectorySeparator(folder) ? folder : folder + Path.DirectorySeparatorChar, comparison);
        }
    }

    private static IEnumerable<DownloadItem> MatchLibraryDownloads(IEnumerable<DownloadItem> jobs, LibraryQuery query)
    {
        return jobs.Where(IsLibraryDownload)
            .Where(job => query.Category is null || TaskCategory(job).Equals(query.Category, StringComparison.OrdinalIgnoreCase))
            .Where(job => string.IsNullOrEmpty(query.Protocol) || job.Kind.Equals(query.Protocol, StringComparison.OrdinalIgnoreCase))
            .Where(job => !query.OnlyWithoutSearchProvider || string.IsNullOrEmpty(job.SearchSource))
            .Where(job => query.SearchProvider is null || string.Equals(job.SearchSource, query.SearchProvider, StringComparison.OrdinalIgnoreCase))
            .Where(job => string.IsNullOrEmpty(query.Tag) || job.ContentTags?.Contains(query.Tag, StringComparer.OrdinalIgnoreCase) == true)
            .Where(job => query.Constraints is not { } constraints || MatchLibraryConstraints(job, constraints))
            .Where(job => string.IsNullOrEmpty(query.Search) || MatchesTerm(job, query.Search))
            .Where(job => query.Media is not { Count: > 0 } media || media.Matches(TaskMedia(job)));

        static bool MatchesTerm(DownloadItem job, string text) =>
            TaskName(job).Contains(text, StringComparison.OrdinalIgnoreCase) ||
            TaskCategory(job).Contains(text, StringComparison.OrdinalIgnoreCase) ||
            job.File.Contains(text, StringComparison.OrdinalIgnoreCase) ||
            TaskExtractionFolders(job).Any(path => path.Contains(text, StringComparison.OrdinalIgnoreCase)) ||
            job.SearchSource?.Contains(text, StringComparison.OrdinalIgnoreCase) == true ||
            job.SearchDetails?.Artist?.Contains(text, StringComparison.OrdinalIgnoreCase) == true ||
            job.SearchDetails?.Album?.Contains(text, StringComparison.OrdinalIgnoreCase) == true ||
            job.ContentTags?.Any(tag => tag.Contains(text, StringComparison.OrdinalIgnoreCase)) == true;
    }
}
