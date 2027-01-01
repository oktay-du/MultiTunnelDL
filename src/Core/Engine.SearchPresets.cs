namespace MultiTunnelDL.Core;

public sealed record SearchPreset(string Id, string Name, SearchQuery Query)
{
    public string Revision { get; init; } = "";
}
public sealed record SearchPresetUpdate(string? Name, SearchQuery? Query, string? Id = null, string? ExpectedRevision = null);
public sealed record SearchPresetStart(string? Query = null, string? ExpectedRevision = null);

public sealed class SearchPresetRevisionException(string currentRevision) : IOException(
    "The search template has been changed since it was opened.")
{
    public string CurrentRevision { get; } = currentRevision;
}

public sealed partial class Engine
{
    public SearchPreset[] SearchPresets()
    {
        lock (gate) return DescribeSearchPresets(state);
    }

    internal static SearchPreset[] SavedSearchPresets() => DescribeSearchPresets(Storage.Read());

    public SearchPreset SaveSearchPreset(SearchPresetUpdate update)
    {
        lock (gate) return SaveSearchPreset(state, update);
    }

    internal static SearchPreset SaveStoredSearchPreset(SearchPresetUpdate update) => SaveSearchPreset(Storage.Read(), update);

    public SearchPreset RemoveSearchPreset(string id, string? revision = null)
    {
        lock (gate) return RemoveSearchPreset(state, id, revision);
    }

    internal static SearchPreset RemoveStoredSearchPreset(string id, string? revision) => RemoveSearchPreset(Storage.Read(), id, revision);

    public SearchRunStatus StartSearchPreset(string id, SearchPresetStart input)
    {
        SearchQuery query;
        lock (gate)
        {
            var preset = RequireSearchPreset(state, id);
            RequireSearchPresetRevision(preset, input.ExpectedRevision);
            query = input.Query is null ? preset.Query : preset.Query with { Query = input.Query };
        }
        return StartSearchRun(query);
    }

    private static SearchPreset[] DescribeSearchPresets(State saved) => saved.SearchPresets
        .OrderBy(preset => preset.Name, StringComparer.OrdinalIgnoreCase).Select(DescribeSearchPreset).ToArray();

    private static SearchPreset DescribeSearchPreset(SearchPreset preset) =>
        preset with { Revision = SearchSourceRevision(new { preset.Id, preset.Name, preset.Query }) };

    private static SearchPreset RequireSearchPreset(State saved, string id) =>
        saved.SearchPresets.FirstOrDefault(preset => preset.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) ??
        throw new FileNotFoundException(I18n.Diagnostic("The search template was not found.", "4310ec4e1278"));

    private static void RequireSearchPresetRevision(SearchPreset preset, string? expected)
    {
        if (expected is null) return;
        if (expected.Length != 64 || !expected.All(char.IsAsciiHexDigit))
            throw new FormatException(I18n.Diagnostic("Enter the version of the search template.", "d95779efb44d"));
        string current = DescribeSearchPreset(preset).Revision;
        if (!string.Equals(current, expected, StringComparison.OrdinalIgnoreCase)) throw new SearchPresetRevisionException(current);
    }

    private static SearchPreset SaveSearchPreset(State saved, SearchPresetUpdate update)
    {
        string? name = update.Name?.Trim();
        if (name is not { Length: > 0 and <= 80 } || name.Any(char.IsControl))
            throw new FormatException(I18n.Diagnostic("The name of a search template must be 1 to 80 characters.", "64378a8f25db"));
        var query = NormalizeSearchQuery(update.Query ?? throw new FormatException(I18n.Diagnostic("Enter the search filters of the template.", "bc81015759f6")), allowBlankTerm: true);
        var previous = update.Id is { } id ? RequireSearchPreset(saved, id) : null;
        if (previous is not null) RequireSearchPresetRevision(previous, update.ExpectedRevision);
        else if (update.ExpectedRevision is not null) throw new FormatException(I18n.Diagnostic("A version belongs to an existing search template.", "25f1303eecd1"));
        if (saved.SearchPresets.Any(preset => preset.Id != previous?.Id && preset.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            throw new FormatException(I18n.Diagnostic("A search template with this name already exists.", "9b29e0a82022"));
        if (previous is null && saved.SearchPresets.Count >= 100)
            throw new FormatException(I18n.Diagnostic("Up to 100 stored search templates are possible.", "a5f92620cbc2"));
        var item = new SearchPreset(previous?.Id ?? Guid.NewGuid().ToString("N"), name, query);
        SaveSearchPresets(saved, [.. saved.SearchPresets.Where(preset => preset.Id != item.Id), item]);
        return DescribeSearchPreset(item);
    }

    private static SearchPreset RemoveSearchPreset(State saved, string id, string? expected)
    {
        var preset = RequireSearchPreset(saved, id);
        RequireSearchPresetRevision(preset, expected);
        SaveSearchPresets(saved, saved.SearchPresets.Where(item => item.Id != preset.Id).ToList());
        return DescribeSearchPreset(preset);
    }

    private static void SaveSearchPresets(State saved, List<SearchPreset> next)
    {
        var previous = saved.SearchPresets;
        saved.SearchPresets = next;
        try { Storage.Save(saved); }
        catch { saved.SearchPresets = previous; throw; }
    }
}
