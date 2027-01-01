using System.Collections.Immutable;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record AppReferenceSource(string Label, string Url);
public sealed record AppReferenceExtension(string Name, string Module, string Status, string Detail);
public sealed record AppReference(int Id, string Name, string Group, string Title, string Scope, string Observation,
    string Available, string Next, string Check, ImmutableArray<string> Modules, ImmutableArray<AppReferenceSource> Sources,
    string Connection, ImmutableArray<string> Functions, ImmutableArray<AppReferenceExtension> Extensions);

// Project information only. No lookup of installed applications, profiles, endpoints or browser history.
public static class AppReferenceCatalog
{
    private sealed record Entry(AppReference Item, string Terms);
    private static readonly Lazy<Entry[]> Items = new(Load);

    private static Entry[] Load()
    {
        using var stream = typeof(AppReferenceCatalog).Assembly.GetManifestResourceStream("AppReferences.json")
            ?? throw new InvalidDataException(I18n.Diagnostic("The app comparison is missing.", "a9e381d1470e"));
        var rows = JsonSerializer.Deserialize<AppReference[]>(stream)
            ?? throw new InvalidDataException(I18n.Diagnostic("The app comparison is empty.", "c7007b853dc6"));
        return rows.Select(r => new Entry(r, Normalize(string.Join(" ", r.Name, r.Title, r.Group, r.Scope,
            r.Observation, r.Available, r.Next, r.Check, r.Connection, string.Join(" ", r.Functions), string.Join(" ", r.Modules),
            string.Join(" ", r.Extensions.Select(e => $"{e.Name} {e.Module} {e.Status} {e.Detail}")),
            string.Join(" ", r.Sources.Select(s => s.Label)))))).ToArray();
    }

    private static string Normalize(string text) => text.Replace('µ', 'u').Replace('μ', 'u')
        .Replace("Metallink", "Metalink", StringComparison.OrdinalIgnoreCase)
        .Replace('-', ' ').Replace('_', ' ').Trim();

    public static AppReference[] Find(string? query = null)
    {
        var term = Normalize(query ?? "");
        if (term.Length == 0) return Items.Value.Select(x => x.Item).ToArray();
        if (int.TryParse(term.TrimStart('#'), out var id))
            return Items.Value.Where(x => x.Item.Id == id).Select(x => x.Item).ToArray();
        var words = term.Split(' ', StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return Items.Value.Where(x => words.All(w => x.Terms.Contains(w, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(x => Normalize(x.Item.Name).Equals(term, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(x => Normalize(x.Item.Name).Contains(term, StringComparison.OrdinalIgnoreCase))
            .Select(x => x.Item).ToArray();
    }
}
