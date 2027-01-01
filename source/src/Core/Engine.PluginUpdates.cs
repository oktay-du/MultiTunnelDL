using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MultiTunnelDL.Core;

public sealed record PluginUpdateCheck(string PluginId, string InstalledVersion, string? Version, string? Tag, string? Commit,
    bool Prerelease, string Changelog, string Source, string ManifestHash, string? PackageKey, GopeedStoreEntry? StoreEntry = null);

public sealed partial class Engine
{
    public async Task<PluginUpdateCheck> CheckPluginUpdate(string id, string route, bool includePreviews, CancellationToken token)
    {
        var installed = InstalledUpdateProfile(id);
        var repository = PluginRepository(installed.Repository);
        var current = PluginVersion.Parse(installed.Version) ?? throw new FormatException(I18n.Diagnostic("The installed version number is not comparable.", "bcad505973fa"));
        if (installed.StoreDirectory is { } directory)
        {
            var available = (await GopeedStore(route, token)).FirstOrDefault(entry => entry.Id == installed.Id &&
                entry.Repository.Equals(repository, StringComparison.OrdinalIgnoreCase) && entry.Directory == directory);
            if (available is null)
                throw new IOException(I18n.Diagnostic("The catalog does not currently contain the installed extension on the stored source path.", "cfd92655c6eb"));
            var offered = PluginVersion.Parse(available.Version)!;
            bool preview = offered.Pre.Length > 0;
            string source = GetPluginCatalogOptions().GopeedUrl;
            if (offered.CompareTo(current) <= 0 || preview && !includePreviews)
                return new(id, installed.Version, null, null, null, false, "", source, installed.Sha256, installed.PackageKey);
            return new(id, installed.Version, available.Version, null, available.Commit, preview,
                available.Description, source, installed.Sha256, installed.PackageKey, available);
        }
        var api = "https://api.github.com/repos/" + repository;
        var releases = await UpdateJson(api + "/releases?per_page=20", route, token);
        var excluded = releases.EnumerateArray().Where(item => item.GetProperty("draft").GetBoolean() ||
            !includePreviews && item.GetProperty("prerelease").GetBoolean())
            .Select(item => item.GetProperty("tag_name").GetString()).ToHashSet(StringComparer.Ordinal);
        var candidates = releases.EnumerateArray().Where(item => !item.GetProperty("draft").GetBoolean())
            .Select(item => new
            {
                Tag = item.GetProperty("tag_name").GetString()!,
                Preview = item.GetProperty("prerelease").GetBoolean(),
                Notes = item.GetProperty("body").GetString()
            })
            .Select(item => (item.Tag, item.Preview, item.Notes, Version: PluginVersion.Parse(item.Tag)))
            .Where(item => item.Version is not null && item.Version.CompareTo(current) > 0 &&
                (includePreviews || !item.Preview && item.Version.Pre.Length == 0))
            .OrderByDescending(item => item.Version).ToArray();
        var selected = candidates.FirstOrDefault();
        if (selected.Version is null)
        {
            var tags = await UpdateJson(api + "/tags?per_page=30", route, token);
            var tagged = tags.EnumerateArray().Select(item => item.GetProperty("name").GetString()!)
                .Select(tag => (Tag: tag, Version: PluginVersion.Parse(tag)))
                .Where(item => !excluded.Contains(item.Tag) && item.Version is not null && item.Version.CompareTo(current) > 0 &&
                    (includePreviews || item.Version.Pre.Length == 0))
                .OrderByDescending(item => item.Version).FirstOrDefault();
            if (tagged.Version is null)
                return new(id, installed.Version, null, null, null, false, "", "https://github.com/" + repository,
                    installed.Sha256, installed.PackageKey);
            selected = (tagged.Tag, tagged.Version.Pre.Length > 0, null, tagged.Version);
        }
        var commit = await ResolvePluginTag(api, selected.Tag, route, token);
        var notes = string.Join("\n\n", candidates.Where(item => !string.IsNullOrWhiteSpace(item.Notes))
            .Take(8).Select(item => $"{item.Tag}\n{item.Notes}"));
        if (notes.Length == 0)
        {
            var raw = await ReadUpdateSource($"https://raw.githubusercontent.com/{repository}/{commit}/CHANGELOG.md",
                route, 256 * 1024, token, optional: true);
            if (raw is not null) notes = Encoding.UTF8.GetString(raw).Trim();
        }
        notes = notes.Length > 16000 ? notes[..16000] + "\n…" : notes;
        return new(id, installed.Version, selected.Tag.TrimStart('v', 'V'), selected.Tag, commit,
            selected.Preview || selected.Version.Pre.Length > 0, notes,
            $"https://github.com/{repository}/releases/tag/{Uri.EscapeDataString(selected.Tag)}",
            installed.Sha256, installed.PackageKey);
    }

    public async Task<GopeedManifest> InstallPluginUpdate(PluginUpdateCheck offer, string route, CancellationToken token)
    {
        var installed = InstalledUpdateProfile(offer.PluginId);
        var repository = PluginRepository(installed.Repository);
        if (offer.StoreEntry is { } store)
        {
            if (store.Id != installed.Id || installed.StoreDirectory != store.Directory || offer.Commit != store.Commit ||
                !store.Repository.Equals(repository, StringComparison.OrdinalIgnoreCase))
                throw new FormatException(I18n.Diagnostic("The catalog update is not part of the installed extension.", "f95a2f3eb6fb"));
            return await InstallGopeedStoreEntry(store, route, token, offer);
        }
        if (installed.StoreDirectory is not null)
            throw new FormatException(I18n.Diagnostic("The installed extension requires a new update check in the Gopeed catalogue.", "58868b26341b"));
        var version = PluginVersion.Parse(offer.Tag);
        var current = PluginVersion.Parse(installed.Version);
        if (version is null || current is null || version.CompareTo(current) <= 0 || !GitObjectId(offer.Commit) ||
            installed.Sha256 != offer.ManifestHash || installed.PackageKey != offer.PackageKey)
            throw new FormatException(I18n.Diagnostic("The updates are outdated. Check for updates again.", "5d9f87fad781"));
        var commit = await ResolvePluginTag("https://api.github.com/repos/" + repository, offer.Tag!, route, token);
        if (!commit.Equals(offer.Commit, StringComparison.OrdinalIgnoreCase))
            throw new IOException(I18n.Diagnostic("The published tag has been changed since the exam. Check for updates again.", "00a08cbd9a68"));
        var bytes = await ReadUpdateSource($"https://codeload.github.com/{repository}/zip/{commit}", route,
            16 * 1024 * 1024, token) ?? throw new IOException(I18n.Diagnostic("Update package is missing.", "c054473319ae"));
        using var stream = new MemoryStream(bytes, writable: false);
        var packages = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var profiles = await GopeedManifest.ReadArchive(stream, token, packages);
        var candidate = profiles.SingleOrDefault(item => item.Id == installed.Id);
        if (candidate?.PackageKey is not { } key || !PluginRepository(candidate.Repository).Equals(repository, StringComparison.OrdinalIgnoreCase) ||
            PluginVersion.Parse(candidate.Version)?.CompareTo(version) != 0 || !candidate.Scripts.Any(item => item.ContentHash is not null))
            throw new IOException(I18n.Diagnostic("Identifier, source, version or executable scripts of the update package do not fit for verification.", "5b2bc122e64b"));
        lock (gate)
        {
            token.ThrowIfCancellationRequested();
            var active = InstalledUpdateProfile(offer.PluginId);
            if (active.Sha256 != offer.ManifestHash || active.PackageKey != offer.PackageKey)
                throw new IOException(I18n.Diagnostic("The installed extension has changed since the test.", "f96b8785eb64"));
            return SavePluginImport([candidate with { Repository = installed.Repository, SourceCommit = commit.ToLowerInvariant() }], new(StringComparer.Ordinal)
            {
                [key] = packages[key]
            }).Single();
        }
    }

    private GopeedManifest InstalledUpdateProfile(string id)
    {
        lock (gate) return state.GopeedManifests.FirstOrDefault(item => item.Id == id)
            ?? throw new FormatException(I18n.Diagnostic("The extension is not installed.", "c4005f1b4717"));
    }

    private static string PluginRepository(string? repository)
    {
        if (Uri.TryCreate(repository, UriKind.Absolute, out var uri) && uri.Scheme == "https" &&
            uri.IdnHost == "github.com" && uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
            uri.Query.Length == 0 && uri.Fragment.Length == 0)
        {
            var path = uri.AbsolutePath.Trim('/');
            if (path.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) path = path[..^4];
            if (Regex.IsMatch(path, @"\A[A-Za-z0-9][A-Za-z0-9-]{0,99}/[A-Za-z0-9_.-]{1,100}\z") &&
                path.Split('/')[1] is not ("." or ".."))
                return path;
        }
        throw new FormatException(I18n.Diagnostic("The update check requires a public GitHub repository in the plugin manifesto.", "c1e6098c37ad"));
    }

    private async Task<JsonElement> UpdateJson(string address, string route, CancellationToken token)
    {
        var bytes = await ReadUpdateSource(address, route, 512 * 1024, token) ??
            throw new IOException(I18n.Diagnostic("The update source did not provide any data.", "c05708a3db14"));
        using var document = JsonDocument.Parse(bytes);
        return document.RootElement.Clone();
    }

    private async Task<string> ResolvePluginTag(string api, string tag, string route, CancellationToken token)
    {
        var reference = await UpdateJson(api + "/git/ref/tags/" + Uri.EscapeDataString(tag), route, token);
        var target = reference.GetProperty("object");
        for (int depth = 0; depth <= 3; depth++)
        {
            var hash = target.GetProperty("sha").GetString();
            var type = target.GetProperty("type").GetString();
            if (!GitObjectId(hash)) break;
            if (type == "commit") return hash!;
            if (type != "tag") break;
            target = (await UpdateJson(api + "/git/tags/" + hash, route, token)).GetProperty("object");
        }
        throw new IOException(I18n.Diagnostic("The published tag does not refer to a valid commit.", "e84941902fb6"));
    }

    private static bool GitObjectId(string? hash) => hash is { Length: 40 } && hash.All(char.IsAsciiHexDigit);

    private Task<byte[]?> ReadUpdateSource(string address, string route, int limit, CancellationToken token, bool optional = false)
    {
        var uri = new Uri(address);
        lock (gate)
        {
            if (!AppServiceUnderlayReady() ||
                !Candidates().OfType<Profile>().Any(item => item.Id == route && IsGopeedRoute(item)))
                throw new IOException(I18n.Diagnostic("The update check requires a protected app route.", "cac3fa127395"));
        }
        return ThroughService<byte[]?>(uri, async (http, _, ct) =>
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Options.Set(Transport.NoRedirect, true);
            if (uri.IdnHost == "api.github.com") request.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (optional && response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
            if (!response.IsSuccessStatusCode)
                throw new IOException($"{I18n.Diagnostic("The Update Source", "ee679cf28bc4")} {uri.IdnHost} {I18n.Diagnostic("Replies with HTTP", "bf9b913e618f")} {(int)response.StatusCode}.");
            if (response.Content.Headers.ContentLength > limit) throw new IOException(I18n.Diagnostic("The update response is too big.", "9a7815159d0e"));
            await using var input = await response.Content.ReadAsStreamAsync(ct);
            return await Torrent.ReadBounded(input, limit, ct);
        }, token, requiredRoute: route, timeLimit: TimeSpan.FromSeconds(25));
    }

    private sealed record PluginVersion(Version Core, string[] Pre) : IComparable<PluginVersion>
    {
        internal static PluginVersion? Parse(string? text)
        {
            if (text is null || text.Length > 100) return null;
            var match = Regex.Match(text, @"\A[vV]?(0|[1-9][0-9]{0,8})\.(0|[1-9][0-9]{0,8})\.(0|[1-9][0-9]{0,8})(?:-([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?\z");
            if (!match.Success) return null;
            string[] pre = match.Groups[4].Success ? match.Groups[4].Value.Split('.') : [];
            if (pre.Any(item => item.Length > 1 && item[0] == '0' && item.All(char.IsAsciiDigit))) return null;
            return new(new Version(int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture),
                int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture),
                int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture)), pre);
        }

        public int CompareTo(PluginVersion? other)
        {
            if (other is null) return 1;
            int core = Core.CompareTo(other.Core);
            if (core != 0) return core;
            if (Pre.Length == 0 || other.Pre.Length == 0) return other.Pre.Length.CompareTo(Pre.Length);
            for (int index = 0; index < Math.Min(Pre.Length, other.Pre.Length); index++)
            {
                var value = Pre[index];
                var against = other.Pre[index];
                bool numeric = value.All(char.IsAsciiDigit), otherNumeric = against.All(char.IsAsciiDigit);
                if (numeric != otherNumeric) return numeric ? -1 : 1;
                int result = numeric ? value.Length.CompareTo(against.Length) : 0;
                if (result != 0) return result;
                result = string.CompareOrdinal(value, against);
                if (result != 0) return result;
            }
            return Pre.Length.CompareTo(other.Pre.Length);
        }
    }
}
