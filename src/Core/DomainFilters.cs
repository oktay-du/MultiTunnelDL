using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MultiTunnelDL.Core;

[Flags]
public enum DomainFilterUse
{
    None = 0, Web = 1, Torrent = 2, News = 4, Browser = 8, Tor = 16, DesktopApps = 32,
    All = Web | Torrent | News | Browser | Tor | DesktopApps
}

public sealed record DomainFilterOptions(bool Enabled = true, DomainFilterUse Uses = DomainFilterUse.All & ~DomainFilterUse.Tor,
    Dictionary<string, bool>? Overrides = null)
{
    public bool IncludeRegionalLists { get; init; } = true;
}

public sealed record DomainFilterList(string Id, string Name, string Region, bool DefaultEnabled, string Source)
{
    public string? Homepage { get; init; }
}

[JsonConverter(typeof(JsonStringEnumConverter<DomainFilterDecision>))]
public enum DomainFilterDecision { Inactive, NoMatch, Allowed, Blocked }

public sealed record DomainFilterCheck(string Host, DomainFilterDecision Decision);

internal sealed class DomainBlockedException(string host) : IOException($"{I18n.Diagnostic("DNS filter blocked", "779404f3dfd0")} {host}.");

public static class DomainFilterCatalog
{
    private static readonly string InstalledPackage = Path.Combine(AppContext.BaseDirectory, "dns-filters.zip");
    private static readonly Lazy<DomainFilterList[]> Catalog = new(() => ReadCatalog(InstalledPackage));
    private static readonly AsyncLocal<FixturePackage?> Fixture = new();

    private static string Package => Fixture.Value?.Path ?? InstalledPackage;
    public static IReadOnlyList<DomainFilterList> Lists => Fixture.Value?.Lists ?? Catalog.Value;

    internal static IDisposable UseFixturePackage(string path)
    {
        var previous = Fixture.Value;
        Fixture.Value = new(path, ReadCatalog(path));
        return new FixtureScope(previous);
    }

    private sealed record FixturePackage(string Path, DomainFilterList[] Lists);

    private sealed class FixtureScope(FixturePackage? previous) : IDisposable
    {
        public void Dispose() => Fixture.Value = previous;
    }

    public static string FilterRegion(string region, bool confirmed) =>
        (confirmed && !string.IsNullOrWhiteSpace(region) && region != "other"
            ? region : RegionInfo.CurrentRegion.TwoLetterISORegionName).ToLowerInvariant();

    public static bool Enabled(DomainFilterList list, DomainFilterOptions settings, string region)
    {
        if (settings.Overrides?.TryGetValue(list.Id, out bool enabled) == true) return enabled;
        if (list.Region.Length == 0) return list.DefaultEnabled;
        return settings.IncludeRegionalLists && list.Region switch
        {
            "en" => region is "en" or "au" or "ca" or "gb" or "ie" or "nz" or "us",
            "es-pt" => region is "es" or "pt" or "br" or "mx" or "ar" or "cl" or "co" or "pe" or "uy",
            _ => list.Region == region
        };
    }

    public static bool Enabled(DomainFilterList list, DomainFilterOptions settings, string region, bool confirmed) =>
        Enabled(list, settings, FilterRegion(region, confirmed));

    private static DomainFilterList[] ReadCatalog(string path)
    {
        if (!File.Exists(path)) return [];
        using var archive = ZipFile.OpenRead(path);
        using var manifest = archive.GetEntry("manifest.json")!.Open();
        return JsonSerializer.Deserialize<DomainFilterList[]>(manifest) ?? [];
    }

    public static void Export(string destination, string? id = null)
    {
        if (id is null)
        {
            File.Copy(Package, destination, overwrite: true);
            return;
        }
        if (!Lists.Any(list => list.Id == id)) throw new ArgumentException(I18n.Diagnostic("Unknown DNS filter list.", "66f30668a75d"), nameof(id));
        using var archive = ZipFile.OpenRead(Package);
        archive.GetEntry(id + ".txt")!.ExtractToFile(destination, overwrite: true);
    }

    public static int ExportGitHubSources(string destination)
    {
        var urls = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var list in Lists)
        {
            Add(list.Source);
            Add(list.Homepage);
        }

        using var archive = ZipFile.OpenRead(Package);
        if (archive.GetEntry("browser/github-sources.txt") is { } sources)
        {
            using var reader = new StreamReader(sources.Open());
            while (reader.ReadLine() is { } line) Add(line);
        }
        if (archive.GetEntry("brave/catalog.json") is { } catalog)
        {
            using var stream = catalog.Open();
            using var document = JsonDocument.Parse(stream);
            if (document.RootElement.TryGetProperty("source", out var catalogSource))
                Add(catalogSource.GetString());
            if (document.RootElement.TryGetProperty("lists", out var lists))
                foreach (var list in lists.EnumerateArray())
                    foreach (var source in list.GetProperty("sources").EnumerateArray())
                        if (source.TryGetProperty("url", out var url)) Add(url.GetString());
        }

        File.WriteAllLines(destination, urls);
        return urls.Count;

        void Add(string? source)
        {
            if (!Uri.TryCreate(source, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps) return;
            if (url.Host is "github.com" or "gist.github.com" or "raw.githubusercontent.com" or "gist.githubusercontent.com"
                || url.Host.EndsWith(".github.io", StringComparison.OrdinalIgnoreCase)
                || url.Host == "cdn.jsdelivr.net" && url.AbsolutePath.StartsWith("/gh/", StringComparison.Ordinal))
                urls.Add(url.AbsoluteUri);
        }
    }

    internal static DomainFilterRules Load(IEnumerable<string> ids)
    {
        var rules = new DomainFilterRules();
        if (!File.Exists(Package)) return rules;
        using var archive = ZipFile.OpenRead(Package);
        foreach (var id in ids)
        {
            using var reader = new StreamReader(archive.GetEntry(id + ".txt")!.Open());
            while (reader.ReadLine() is { } line) rules.Add(line);
        }
        return rules;
    }
}

internal sealed class DomainFilterRules
{
    private readonly HashSet<string> blocked = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> exact = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> allowed = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> exactAllowed = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> importantBlocked = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> importantAllowed = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> exactImportantAllowed = new(StringComparer.OrdinalIgnoreCase);

    internal void Add(string rule)
    {
        rule = rule.Trim();
        const string importantModifier = "$important";
        bool important = rule.EndsWith(importantModifier, StringComparison.OrdinalIgnoreCase);
        if (important) rule = rule[..^importantModifier.Length];
        if (rule.StartsWith("@@||") && rule.EndsWith('^')) AddHost(important ? importantAllowed : allowed, rule[4..^1]);
        else if (rule.StartsWith("@@|") && rule.EndsWith('|') && rule.Length > 4)
            AddHost(important ? exactImportantAllowed : exactAllowed, rule[3..^1]);
        else if (rule.StartsWith("||") && rule.EndsWith('^')) AddHost(important ? importantBlocked : blocked, rule[2..^1]);
        else if (important) return;
        else if (rule.Length > 0 && char.IsAsciiLetterOrDigit(rule[0]))
        {
            var fields = rule.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length == 1) AddHost(blocked, fields[0]);
            else if (fields[0] is "0.0.0.0" or "127.0.0.1" or "::")
                foreach (string field in fields.Skip(1).TakeWhile(value => !value.StartsWith('#'))) AddHost(exact, field);
        }
        else if (rule.StartsWith(":: "))
            foreach (string field in rule.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Skip(1)
                         .TakeWhile(value => !value.StartsWith('#'))) AddHost(exact, field);
    }

    internal static string? Domain(string host)
    {
        host = host.TrimEnd('.');
        if (host.Length == 0 || IPAddress.TryParse(host.Trim('[', ']'), out _)) return null;
        if (host.Any(ch => ch > 127))
        {
            try { host = new IdnMapping().GetAscii(host); }
            catch (ArgumentException) { return null; }
        }
        return Uri.CheckHostName(host) == UriHostNameType.Dns ? host : null;
    }

    private static void AddHost(HashSet<string> target, string value)
    {
        if (Domain(value) is { } host) target.Add(host);
    }

    internal DomainFilterDecision Evaluate(string host)
    {
        if (Domain(host) is not { } domain) return DomainFilterDecision.NoMatch;
        if (exactImportantAllowed.Contains(domain)) return DomainFilterDecision.Allowed;
        bool matches = exact.Contains(domain);
        bool exception = exactAllowed.Contains(domain);
        bool priorityMatch = false;
        for (;;)
        {
            if (importantAllowed.Contains(domain)) return DomainFilterDecision.Allowed;
            priorityMatch |= importantBlocked.Contains(domain);
            exception |= allowed.Contains(domain);
            matches |= blocked.Contains(domain);
            var dot = domain.IndexOf('.');
            if (dot < 0)
            {
                if (priorityMatch) return DomainFilterDecision.Blocked;
                if (exception) return DomainFilterDecision.Allowed;
                return matches ? DomainFilterDecision.Blocked : DomainFilterDecision.NoMatch;
            }
            domain = domain[(dot + 1)..];
        }
    }
}

public sealed partial class Engine
{
    private static readonly AsyncLocal<DomainFilterRules?> ActiveDomainFilter = new();
    private readonly object domainFilterGate = new();
    private string? domainFilterKey;
    private DomainFilterRules? domainFilterRules;

    public DomainFilterOptions ReadDomainFilters()
    {
        lock (gate) return state.DomainFilters with
        {
            Overrides = state.DomainFilters.Overrides is { } overrides ? new(overrides) : null
        };
    }

    public void SaveDomainFilters(DomainFilterOptions options)
    {
        lock (gate)
        {
            var previous = state.DomainFilters;
            state.DomainFilters = options with { Overrides = options.Overrides is { } overrides ? new(overrides) : null };
            try { Storage.Save(state); }
            catch { state.DomainFilters = previous; throw; }
        }
    }

    public DomainFilterCheck CheckDomainFilter(string address, DomainFilterUse use, DomainFilterOptions? preview = null)
    {
        var host = address.Trim();
        if (Uri.TryCreate(host, UriKind.Absolute, out var url) &&
            url.Scheme is "http" or "https" or "ftp" or "ftps")
            host = url.IdnHost;
        host = DomainFilterRules.Domain(host)?.ToLowerInvariant()
            ?? throw new FormatException(I18n.Diagnostic("Enter a domain name or a full HTTP(S) or FTP(S) address.", "4ba1560638b3"));
        var rules = GetDomainFilter(use, preview);
        return new(host, rules?.Evaluate(host) ?? DomainFilterDecision.Inactive);
    }

    internal IDisposable UseDomainFilter(DomainFilterUse use)
    {
        var previous = ActiveDomainFilter.Value;
        ActiveDomainFilter.Value = GetDomainFilter(use);
        return new FilterScope(previous);
    }

    private DomainFilterRules? GetDomainFilter(DomainFilterUse use, DomainFilterOptions? preview = null)
    {
        DomainFilterOptions options;
        string region;
        bool confirmed;
        lock (gate)
        {
            options = preview ?? state.DomainFilters;
            region = state.Settings.RoutingRegion;
            confirmed = state.Settings.RoutingRegionConfirmed;
        }
        if (options.Enabled && (options.Uses & use) == use)
        {
            var filterRegion = DomainFilterCatalog.FilterRegion(region, confirmed);
            var ids = DomainFilterCatalog.Lists.Where(list => DomainFilterCatalog.Enabled(list, options, filterRegion))
                .Select(list => list.Id).ToArray();
            var key = string.Join('|', ids);
            lock (domainFilterGate)
            {
                if (domainFilterKey != key)
                {
                    domainFilterRules = DomainFilterCatalog.Load(ids);
                    domainFilterKey = key;
                }
                return domainFilterRules;
            }
        }
        return null;
    }

    private sealed class FilterScope(DomainFilterRules? previous) : IDisposable
    {
        public void Dispose() => ActiveDomainFilter.Value = previous;
    }

    internal static void CheckFilteredDomain(string host)
    {
        if (ActiveDomainFilter.Value?.Evaluate(host) == DomainFilterDecision.Blocked)
            throw new DomainBlockedException(host);
    }
}
