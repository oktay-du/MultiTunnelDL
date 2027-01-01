using System.Text.Json;
using System.Text.RegularExpressions;

namespace MultiTunnelDL.Core;

public sealed record GopeedStoreEntry(string Id, string Title, string Version, string Description, string Repository,
    string Directory, string Commit, long InstallCount, long Stars)
{
    public DateTimeOffset? UpdatedAt { get; init; }
    public bool IsCommunity => !Id.StartsWith("gopeed@", StringComparison.OrdinalIgnoreCase) &&
        !Repository.StartsWith("GopeedLab/", StringComparison.OrdinalIgnoreCase);
}

public sealed record PluginCatalogOptions(string GopeedUrl, string QbitUrl, bool IncludePreviews)
{
    public static PluginCatalogOptions Defaults { get; } = new("https://gopeed.com/api/extensions",
        "https://raw.githubusercontent.com/qbittorrent/search-plugins/master/wiki/Unofficial-search-plugins.mediawiki", false);
}

public sealed record BundledPluginSource(string Repository, string Directory, string Commit, string Version);

public sealed partial class Engine
{
    public PluginCatalogOptions GetPluginCatalogOptions()
    {
        lock (gate) return state.PluginCatalog ?? PluginCatalogOptions.Defaults;
    }

    public void SetPluginCatalogOptions(PluginCatalogOptions options)
    {
        var validated = options with
        {
            GopeedUrl = PluginCatalogAddress(options.GopeedUrl).AbsoluteUri,
            QbitUrl = PluginCatalogAddress(options.QbitUrl).AbsoluteUri
        };
        lock (gate)
        {
            var previous = state.PluginCatalog;
            state.PluginCatalog = validated == PluginCatalogOptions.Defaults ? null : validated;
            try { Storage.Save(state); }
            catch { state.PluginCatalog = previous; throw; }
        }
    }

    public void SetBundledPluginSource(string id, BundledPluginSource? source)
    {
        var bundled = BundledCommunityStore().FirstOrDefault(entry => entry.Id == id)
            ?? throw new FormatException(I18n.Diagnostic("This extension is not part of the supplied catalogue.", "8147fa454bf9"));
        if (source is not null)
        {
            source = source with { Repository = PluginRepository(source.Repository), Commit = source.Commit.ToLowerInvariant() };
            if (!GitObjectId(source.Commit) || !StoreDirectory(source.Directory) || PluginVersion.Parse(source.Version) is null)
                throw new FormatException(I18n.Diagnostic("Check GitHub repository, directory, 40-digit commit and plugin version.", "ee73b6564936"));
            if (source == new BundledPluginSource(bundled.Repository, bundled.Directory, bundled.Commit, bundled.Version))
                source = null;
        }
        lock (gate)
        {
            var previous = state.BundledPluginSources;
            state.BundledPluginSources = new(previous, StringComparer.OrdinalIgnoreCase);
            if (source is null) state.BundledPluginSources.Remove(id);
            else state.BundledPluginSources[id] = source;
            try { Storage.Save(state); }
            catch { state.BundledPluginSources = previous; throw; }
        }
    }

    private static Uri PluginCatalogAddress(string address)
    {
        if (!Uri.TryCreate(address.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != "https" || !uri.IsDefaultPort ||
            uri.HostNameType != UriHostNameType.Dns || !uri.IdnHost.Contains('.') || uri.IdnHost.EndsWith(".local") ||
            uri.IsLoopback || IsOnion(uri.IdnHost) || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 || uri.AbsoluteUri.Length > 2048)
            throw new FormatException(I18n.Diagnostic("Enter a public HTTPS catalogue address without access data or fragment.", "322563694c07"));
        return uri;
    }

    public GopeedStoreEntry[] LocalPluginCatalog() => WithBundledPluginSources(BundledCommunityStore(), false);

    public GopeedStoreEntry[] MergePluginCatalog(IEnumerable<GopeedStoreEntry> online) =>
        WithBundledPluginSources(online, true);

    private GopeedStoreEntry[] WithBundledPluginSources(IEnumerable<GopeedStoreEntry> entries, bool addBundled)
    {
        Dictionary<string, BundledPluginSource> sources;
        lock (gate) sources = state.BundledPluginSources;
        return WithBundledPluginSources(entries, addBundled, sources);
    }

    private static GopeedStoreEntry[] WithBundledPluginSources(IEnumerable<GopeedStoreEntry> entries, bool addBundled,
        IReadOnlyDictionary<string, BundledPluginSource> sources)
    {
        var catalog = entries.ToDictionary(entry => entry.Id, StringComparer.OrdinalIgnoreCase);
        var bundled = addBundled ? BundledCommunityStore() : catalog.Values.ToArray();
        foreach (var entry in bundled)
        {
            if (sources.TryGetValue(entry.Id, out var source))
                catalog[entry.Id] = entry with { Repository = source.Repository, Directory = source.Directory,
                    Commit = source.Commit, Version = source.Version };
            else if (addBundled) catalog.TryAdd(entry.Id, entry);
        }
        return catalog.Values.ToArray();
    }

    public static GopeedStoreEntry[] BundledCommunityStore()
    {
        using var source = typeof(Engine).Assembly.GetManifestResourceStream("GopeedCommunityCatalog.json")!;
        using var buffer = new MemoryStream();
        source.CopyTo(buffer);
        return ParseGopeedStore(buffer.ToArray()).Entries.Where(entry => entry.IsCommunity).ToArray();
    }

    public async Task<GopeedStoreEntry[]> GopeedStore(string route, CancellationToken token)
    {
        var source = new Uri(GetPluginCatalogOptions().GopeedUrl);
        var catalog = new Dictionary<string, GopeedStoreEntry>(StringComparer.OrdinalIgnoreCase);
        for (int page = 1; page <= 5; page++)
        {
            var query = source.Query.TrimStart('?');
            var address = new UriBuilder(source) { Query = (query.Length == 0 ? "" : query + "&") +
                $"view=summary&limit=100&sort=stars&order=desc&page={page}" };
            var data = await ReadUpdateSource(address.Uri.AbsoluteUri, route,
                2 * 1024 * 1024, token) ?? throw new IOException(I18n.Diagnostic("The Gopeed catalogue is empty.", "f25cde8d330d"));
            var (entries, more) = ParseGopeedStore(data);
            foreach (var item in entries) catalog.TryAdd(item.Id, item);
            if (!more) break;
        }
        return catalog.Values.ToArray();
    }

    public Task<GopeedManifest> InstallGopeedStoreEntry(GopeedStoreEntry entry, string route, CancellationToken token) =>
        InstallGopeedStoreEntry(entry, route, token, null);

    private async Task<GopeedManifest> InstallGopeedStoreEntry(GopeedStoreEntry entry, string route, CancellationToken token,
        PluginUpdateCheck? checkedUpdate)
    {
        var repository = StoreRepository(entry.Repository);
        if (!GitObjectId(entry.Commit) || !StoreDirectory(entry.Directory) || PluginVersion.Parse(entry.Version) is null)
            throw new FormatException(I18n.Diagnostic("The extension has no valid source status.", "96454d7ec881"));
        var bytes = await ReadUpdateSource($"https://codeload.github.com/{repository}/zip/{entry.Commit.ToLowerInvariant()}",
            route, 16 * 1024 * 1024, token) ?? throw new IOException(I18n.Diagnostic("The store package is empty.", "4d98c4d798f4"));
        var (candidate, contents) = await ReadStorePackage(entry, bytes, token);
        lock (gate)
        {
            token.ThrowIfCancellationRequested();
            var installed = state.GopeedManifests.FirstOrDefault(item => item.Id.Equals(candidate.Id, StringComparison.OrdinalIgnoreCase));
            if (checkedUpdate is not null && (installed is null || installed.Sha256 != checkedUpdate.ManifestHash ||
                installed.PackageKey != checkedUpdate.PackageKey || installed.StoreDirectory != entry.Directory))
                throw new IOException(I18n.Diagnostic("The installed extension has changed since the test.", "f96b8785eb64"));
            if (installed is not null)
            {
                var previousVersion = PluginVersion.Parse(installed.Version);
                var offeredVersion = PluginVersion.Parse(candidate.Version)!;
                if (previousVersion is null || offeredVersion.CompareTo(previousVersion) <= 0)
                    throw new FormatException(I18n.Diagnostic("This version is already installed or older than the installed version.", "31ec81f6c3c0"));
                if (!PluginRepository(installed.Repository).Equals(repository, StringComparison.OrdinalIgnoreCase))
                    throw new FormatException(I18n.Diagnostic("The installed extension comes from another repository.", "97dda3c181ce"));
                candidate = candidate with { Repository = installed.Repository };
            }
            return SavePluginImport([candidate], new(StringComparer.Ordinal) { [candidate.PackageKey!] = contents }).Single();
        }
    }

    internal static async Task<(GopeedManifest Manifest, byte[] Contents)> ReadStorePackage(
        GopeedStoreEntry entry, byte[] bytes, CancellationToken token)
    {
        var repository = StoreRepository(entry.Repository);
        if (!GitObjectId(entry.Commit) || !StoreDirectory(entry.Directory))
            throw new FormatException(I18n.Diagnostic("The extension has no valid source status.", "96454d7ec881"));
        var root = repository.Split('/')[1] + "-" + entry.Commit.ToLowerInvariant();
        var manifestPath = root + "/" + (entry.Directory.Length == 0 ? "" : entry.Directory + "/") + "manifest.json";
        using var stream = new MemoryStream(bytes, writable: false);
        var packages = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var items = await GopeedManifest.ReadArchive(stream, token, packages, manifestPath);
        if (items is not [var candidate] ||
            candidate.Id != entry.Id || PluginVersion.Parse(candidate.Version) is not { } version ||
            version.CompareTo(PluginVersion.Parse(entry.Version)) != 0 ||
            candidate.Repository is not null && !PluginRepository(candidate.Repository).Equals(repository, StringComparison.OrdinalIgnoreCase))
            throw new IOException(I18n.Diagnostic("Source directory, identifier or version do not fit the store entry.", "1f83dfb827d4"));
        if (candidate.PackageKey is not { } key)
            throw new IOException(I18n.Diagnostic("The Store package does not contain a matching script up to 1 MiB for a supported event.", "571841e26c51"));
        return (candidate with { Repository = "https://github.com/" + repository, StoreDirectory = entry.Directory,
            SourceCommit = entry.Commit.ToLowerInvariant(), Enabled = false },
            packages[key]);
    }

    internal static (GopeedStoreEntry[] Entries, bool More) ParseGopeedStore(byte[] bytes)
    {
        using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 20 });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("data", out var array) ||
            array.ValueKind != JsonValueKind.Array || array.GetArrayLength() > 100)
            throw new FormatException(I18n.Diagnostic("The Gopeed catalogue has an unknown format.", "9e48aa9c2c96"));
        List<GopeedStoreEntry> results = [];
        foreach (var row in array.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object) continue;
            string id = Get(row, "id", 182), title = Get(row, "title", 160), version = Get(row, "version", 48);
            string repository = Get(row, "repoFullName", 205);
            string? directory = !row.TryGetProperty("directory", out var path) || path.ValueKind == JsonValueKind.Null
                ? "" : path.ValueKind == JsonValueKind.String ? path.GetString() : null;
            string commit = Get(row, "commitSha", 40);
            if (id.Length == 0 || title.Length == 0 || PluginVersion.Parse(version) is null || !GitObjectId(commit) ||
                directory is null || !StoreDirectory(directory)) continue;
            try { repository = StoreRepository(repository); }
            catch (FormatException) { continue; }
            results.Add(new GopeedStoreEntry(id, title, version, Get(row, "description", 1500), repository, directory,
                commit.ToLowerInvariant(), Count(row, "installCount"), Count(row, "stars"))
            {
                UpdatedAt = row.TryGetProperty("updatedAt", out var date) && date.ValueKind == JsonValueKind.String &&
                    date.TryGetDateTimeOffset(out var updated) ? updated : null
            });
        }
        bool more = root.TryGetProperty("pagination", out var pagination) && pagination.ValueKind == JsonValueKind.Object &&
            pagination.TryGetProperty("hasNext", out var next) && next.ValueKind == JsonValueKind.True;
        return ([.. results], more);

        static string Get(JsonElement row, string property, int limit) =>
            row.TryGetProperty(property, out var item) && item.ValueKind == JsonValueKind.String &&
            item.GetString() is { } text && text.Length <= limit && !text.Any(char.IsControl) ? text : "";
        static long Count(JsonElement row, string property) =>
            row.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Number &&
            value.TryGetInt64(out long count) && count > 0 ? count : 0;
    }

    private static string StoreRepository(string reference)
    {
        var repo = PluginRepository("https://github.com/" + reference);
        if (repo != reference) throw new FormatException(I18n.Diagnostic("GitHub repository in the Gopeed catalogue is invalid.", "554a066e9d2d"));
        return repo;
    }

    private static bool StoreDirectory(string value) => value.Length <= 250 &&
        (value.Length == 0 || value.Split('/').All(part => part is not ("." or "..") &&
            Regex.IsMatch(part, @"\A[A-Za-z0-9._-]{1,120}\z")));
}
