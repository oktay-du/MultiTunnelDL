using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MultiTunnelDL.Core;

public sealed record HosterCatalogEntry(string Provider, string Domain);
public sealed record HosterCatalogFile(int Schema, int Version, string Source, HosterCatalogEntry[] Entries);
public sealed record HosterCatalogRow(string Provider, string Domain, string[] Sources, string? LocalRule, int? LocalLimit);
public sealed record HosterCatalogView(int? Version, int? PreviousVersion, string? Source, HosterCatalogRow[] Rows);
public sealed record HosterCatalogUpdate(string? Path, string? ExpectedRevision);
public sealed record HosterCatalogChange(string Provider, string Domain, string Action, string[] OtherSources, string? LocalRule, int? LocalLimit);
public sealed record HosterCatalogReview(int? CurrentVersion, int ProposedVersion, string Source, string Sha256, string Revision,
    bool CanImport, int Added, int Removed, int Kept, HosterCatalogChange[] Changes);
public sealed class HosterCatalogReviewChangedException(string currentRevision) : IOException(
    "The file or current hoster catalog has changed, and first open the new preview.")
{
    public string CurrentRevision { get; } = currentRevision;
}
public sealed record HosterRulesFile(int Schema, HosterRuleView[] Rules);
public sealed record HosterRulesImport(int Added, int Skipped, int PreservedLimits);

public sealed partial class Engine
{
    private const int MaxHosterDocument = 256 * 1024;
    private static readonly JsonSerializerOptions StrictHosterJson = new(Storage.Json)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public HosterCatalogView HosterCatalog()
    {
        lock (gate)
        {
            var current = state.HosterCatalog;
            var builtin = AccountProviders.Names.SelectMany(provider => AccountProviders.NativeDomains(provider)
                .Select(domain => (Provider: provider, Domain: domain, Source: "Consignee")));
            var discovered = state.Accounts.Where(account => VerifiedAccount(account))
                .SelectMany(account => account.DetectedDomains.Select(domain => (account.Provider, Domain: domain, Source: "Account verification")));
            var imported = (current?.Entries ?? []).Select(entry => (entry.Provider, entry.Domain, Source: $"File · v{current!.Version}"));
            var rows = builtin.Concat(discovered).Concat(imported).GroupBy(row => (row.Provider, row.Domain))
                .OrderBy(group => group.Key.Domain).ThenBy(group => group.Key.Provider)
                .Select(group =>
                {
                    var (domain, cap) = Rule(group.Key.Domain);
                    return new HosterCatalogRow(group.Key.Provider, group.Key.Domain, group.Select(row => row.Source).Distinct().ToArray(),
                        HosterRuleFor(group.Key.Domain)?.Domain, state.Settings.HostLimits.ContainsKey(domain) ? cap : null);
                }).ToArray();
            return new(current?.Version, current is null ? null : state.PreviousHosterCatalog?.Version ?? 0, current?.Source, rows);
        }
    }

    public HosterCatalogFile HosterCatalogTemplate()
    {
        lock (gate)
        {
            var current = state.HosterCatalog;
            if (current?.Version == int.MaxValue) throw new FormatException(I18n.Diagnostic("The catalogue version cannot be increased further.", "a01cd06d70e3"));
            var entries = current?.Entries ?? AccountProviders.Names.SelectMany(provider => AccountProviders.NativeDomains(provider)
                .Select(domain => new HosterCatalogEntry(provider, domain))).ToArray();
            return new(1, (current?.Version ?? 0) + 1, current?.Source ?? "MultiTunnelDL · Template", [.. entries]);
        }
    }

    public async Task<HosterCatalogReview> ReviewHosterCatalog(string path, CancellationToken token)
    {
        await using var stream = LocalShareFiles.Open(path);
        return await ReviewHosterCatalog(stream, token);
    }

    public async Task<HosterCatalogReview> ReviewHosterCatalog(Stream stream, CancellationToken token)
    {
        var (catalog, digest) = await ReadHosterCatalog(stream, token);
        lock (gate) return DescribeHosterCatalogReview(catalog, digest);
    }

    public async Task<HosterCatalogView> ImportReviewedHosterCatalog(HosterCatalogUpdate request, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(request.Path) || request.ExpectedRevision is not { Length: 64 } revision || !revision.All(char.IsAsciiHexDigit))
            throw new FormatException(I18n.Diagnostic("Enter the local catalogue file and its confirmed version.", "088d92473ae8"));
        await using var stream = LocalShareFiles.Open(request.Path);
        return await ImportHosterCatalog(stream, token, revision);
    }

    public async Task<HosterCatalogView> ImportHosterCatalog(Stream stream, CancellationToken token = default, string? expectedRevision = null)
    {
        var (catalog, digest) = await ReadHosterCatalog(stream, token);
        lock (gate)
        {
            token.ThrowIfCancellationRequested();
            if (expectedRevision is not null)
            {
                var review = DescribeHosterCatalogReview(catalog, digest);
                if (!string.Equals(review.Revision, expectedRevision, StringComparison.OrdinalIgnoreCase))
                    throw new HosterCatalogReviewChangedException(review.Revision);
            }
            if (state.HosterCatalog is { } current && catalog.Version <= current.Version)
                throw new FormatException($"{I18n.Diagnostic("The catalogue version must be newer than the version", "26af5c1c2445")} {current.Version} sein.");
            SaveCatalog(catalog, state.HosterCatalog);
            return HosterCatalog();
        }
    }

    private HosterCatalogReview DescribeHosterCatalogReview(HosterCatalogFile catalog, string digest)
    {
        var current = state.HosterCatalog;
        var prior = (current?.Entries ?? []).ToHashSet();
        var proposed = catalog.Entries.ToHashSet();
        var origins = HosterCatalog().Rows.ToDictionary(row => new HosterCatalogEntry(row.Provider, row.Domain));
        var changes = proposed.Union(prior).Select(item =>
        {
            string action = prior.Contains(item) ? proposed.Contains(item) ? "keep" : "remove" : "add";
            var existing = origins.GetValueOrDefault(item);
            var (domain, cap) = Rule(item.Domain);
            return new HosterCatalogChange(item.Provider, item.Domain, action,
                existing?.Sources.Where(source => !source.StartsWith("File ·", StringComparison.Ordinal)).ToArray() ?? [],
                HosterRuleFor(item.Domain)?.Domain, state.Settings.HostLimits.ContainsKey(domain) ? cap : null);
        }).OrderBy(item => item.Action, StringComparer.Ordinal).ThenBy(item => item.Domain, StringComparer.Ordinal)
            .ThenBy(item => item.Provider, StringComparer.Ordinal).ToArray();
        string revision = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        { Sha256 = digest, Old = current?.Version, OldSource = current?.Source, Changes = changes }, Storage.Json)));
        return new(current?.Version, catalog.Version, catalog.Source, digest, revision, catalog.Version > (current?.Version ?? 0),
            changes.Count(item => item.Action == "add"), changes.Count(item => item.Action == "remove"),
            changes.Count(item => item.Action == "keep"), changes);
    }

    private static async Task<(HosterCatalogFile Catalog, string Sha256)> ReadHosterCatalog(Stream stream, CancellationToken token)
    {
        var bytes = await ReadHosterBytes(stream, token);
        using var document = ParseHosterDocument(bytes);
        return (ParseHosterCatalog(document.RootElement), Convert.ToHexStringLower(SHA256.HashData(bytes)));
    }

    private static HosterCatalogFile ParseHosterCatalog(JsonElement root)
    {
        var revision = HosterPayload(root).Deserialize<HosterCatalogFile>(StrictHosterJson);
        if (revision is null || revision.Schema != 1 || revision.Version < 1 || revision.Entries is not { Length: <= 2500 } ||
            string.IsNullOrWhiteSpace(revision.Source) || revision.Source.Length > 240 || revision.Source.Any(char.IsControl))
            throw new FormatException(I18n.Diagnostic("Hoster catalogue requires Scheme 1, a positive version, origin and a maximum of 2500 entries.", "c67f9f030412"));
        var entries = revision.Entries.Select(entry =>
        {
            if (entry is null || entry.Domain is null || !AccountProviders.Names.Contains(entry.Provider) ||
                entry.Provider is "http-basic" or "http-cookie" or "usenet")
                throw new FormatException(I18n.Diagnostic("The catalogue contains an unknown or unsuitable provider.", "f307c75834b1"));
            return entry with { Domain = NormalizeHosterDomain(entry.Domain) };
        }).ToArray();
        if (entries.Distinct().Count() != entries.Length)
            throw new FormatException(I18n.Diagnostic("The catalogue contains duplicate provider domain pairs.", "eb380d77b32c"));
        return revision with { Source = revision.Source.Trim(), Entries = entries };
    }

    public HosterCatalogView RollbackHosterCatalog()
    {
        lock (gate)
        {
            if (state.HosterCatalog is null)
                throw new FormatException(I18n.Diagnostic("No previous catalogue file is stored.", "460e61dba095"));
            SaveCatalog(state.PreviousHosterCatalog, null);
            return HosterCatalog();
        }
    }

    private void SaveCatalog(HosterCatalogFile? current, HosterCatalogFile? previous)
    {
        var oldCurrent = state.HosterCatalog;
        var oldPrevious = state.PreviousHosterCatalog;
        state.HosterCatalog = current;
        state.PreviousHosterCatalog = previous;
        try { Storage.Save(state); }
        catch
        {
            state.HosterCatalog = oldCurrent;
            state.PreviousHosterCatalog = oldPrevious;
            throw;
        }
    }

    public HosterRulesFile ExportHosterRules() => new(1, HosterRules());

    public async Task<HosterRulesImport> ImportHosterRules(Stream stream, CancellationToken token = default)
    {
        using var document = await ReadHosterDocument(stream, token);
        var root = HosterPayload(document.RootElement);
        JsonElement rules;
        JsonElement legacyLimits = default;
        if (root.ValueKind == JsonValueKind.Array) rules = root;
        else if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("schema", out var schema))
        {
            if (schema.ValueKind != JsonValueKind.Number || !schema.TryGetInt32(out var version) || version != 1 ||
                !root.TryGetProperty("rules", out rules)) throw new FormatException(I18n.Diagnostic("Unknown scheme for hoster rules.", "b901cc46a448"));
        }
        else if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("hosterRules", out rules))
        {
            if (root.TryGetProperty("settings", out var settings) && settings.ValueKind == JsonValueKind.Object)
                settings.TryGetProperty("hostLimits", out legacyLimits);
        }
        else throw new FormatException(I18n.Diagnostic("The file does not contain any recognizable hoster rules.", "089858403629"));

        if (rules.ValueKind != JsonValueKind.Array || rules.GetArrayLength() > 1000)
            throw new FormatException(I18n.Diagnostic("A file must contain a maximum of 1000 hosting rules.", "65c8d06c91c5"));
        var input = rules.Deserialize<ImportedHosterRule[]>(StrictHosterJson) ?? [];
        lock (gate)
        {
            var replacement = new List<HosterRule>(state.HosterRules);
            var known = replacement.Select(rule => rule.Domain).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var incoming = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var limits = new Dictionary<string, int>(state.Settings.HostLimits, StringComparer.OrdinalIgnoreCase);
            int added = 0, skipped = 0, preservedLimits = 0;
            foreach (var item in input)
            {
                if (item is null || item.Domain is null || item.Accounts is null || item.Accounts.Any(account => account is null))
                    throw new FormatException(I18n.Diagnostic("Each rule requires a domain and an account list.", "fb93622350b8"));
                string domain = NormalizeHosterDomain(item.Domain);
                if (!incoming.Add(domain)) throw new FormatException($"{I18n.Diagnostic("Double hosting rule for", "b91aeda869dc")} {domain}.");
                if (known.Any(existing => Matches(domain, existing))) { skipped++; continue; }
                var limit = item.ParallelPerRoute;
                if (limit is null && legacyLimits.ValueKind == JsonValueKind.Object && legacyLimits.TryGetProperty(domain, out var oldLimit))
                {
                    if (oldLimit.ValueKind != JsonValueKind.Number || !oldLimit.TryGetInt32(out int value))
                        throw new FormatException($"{I18n.Diagnostic("Invalid hosting limit for", "e053d7dedf9a")} {domain}.");
                    limit = value;
                }
                replacement.Add(ValidateHosterRule(domain, item.Accounts, item.AllowGuest, item.RequireVerified, item.GuestRoute, limit));
                if (limit is int cap)
                {
                    if (state.Settings.HostLimits.Keys.Any(existing => Matches(domain, existing))) preservedLimits++;
                    else limits.Add(domain, cap);
                }
                added++;
            }
            token.ThrowIfCancellationRequested();
            if (added == 0) return new(added, skipped, preservedLimits);
            var previousRules = state.HosterRules;
            var previousLimits = state.Settings.HostLimits;
            state.HosterRules = replacement;
            state.Settings.HostLimits = limits;
            try { Storage.Save(state); }
            catch
            {
                state.HosterRules = previousRules;
                state.Settings.HostLimits = previousLimits;
                throw;
            }
            return new(added, skipped, preservedLimits);
        }
    }

    private sealed record ImportedHosterRule(
        [property: JsonRequired] string Domain, [property: JsonRequired] string[] Accounts,
        [property: JsonRequired] bool AllowGuest, [property: JsonRequired] bool RequireVerified,
        string? GuestRoute, int? ParallelPerRoute);

    private static JsonElement HosterPayload(JsonElement root) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty("ok", out var ok) &&
        ok.ValueKind == JsonValueKind.True && root.TryGetProperty("result", out var result) ? result : root;

    private static async Task<JsonDocument> ReadHosterDocument(Stream stream, CancellationToken token) =>
        ParseHosterDocument(await ReadHosterBytes(stream, token));

    private static async Task<byte[]> ReadHosterBytes(Stream stream, CancellationToken token)
    {
        using var memory = new MemoryStream();
        var buffer = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(buffer, token)) > 0)
        {
            if (memory.Length + read > MaxHosterDocument) throw new FormatException(I18n.Diagnostic("The host file is larger than 256 KiB.", "28376dd8c2d6"));
            memory.Write(buffer, 0, read);
        }
        return memory.ToArray();
    }

    private static JsonDocument ParseHosterDocument(byte[] bytes)
    {
        int bom = bytes.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf }) ? 3 : 0;
        return JsonDocument.Parse(bytes.AsMemory(bom), new JsonDocumentOptions { MaxDepth = 16 });
    }
}
