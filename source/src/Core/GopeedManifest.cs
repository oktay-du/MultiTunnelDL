using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record GopeedManifestScript(string Event, string Entry, string[] Urls, string[] Labels, bool EntryPresent)
{
    public string? ContentHash { get; init; }
}
public sealed record GopeedManifestSetting(string Name, string Type, bool Required, string[] Choices)
{
    [System.Text.Json.Serialization.JsonIgnore]
    internal JsonElement? DefaultValue { get; init; }
    public JsonElement[] OptionValues { get; init; } = [];
    public string Title { get; init; } = "";
    [System.Text.Json.Serialization.JsonIgnore]
    public bool CanEdit => Type is "string" or "number" or "boolean" && Name is not ("" or "get") &&
        !new[] { "password", "cookie", "token", "apikey", "secret", "authorization", "credential" }
            .Any(part => string.Concat(Name.Where(char.IsLetterOrDigit)).Contains(part, StringComparison.OrdinalIgnoreCase));

    internal bool Accepts(JsonElement value) => CanEdit && (Type switch
    {
        "string" => value.ValueKind == JsonValueKind.String && value.GetString()!.Length <= 2048 &&
            (!Required || !string.IsNullOrWhiteSpace(value.GetString())),
        "number" => value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) && double.IsFinite(number),
        "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
        _ => false
    }) && (OptionValues.Length == 0 || OptionValues.Any(option => JsonElement.DeepEquals(option, value)));
}
public sealed record GopeedManifest(string Id, string Title, string Version, string Description, string? Repository,
    string Sha256, GopeedManifestScript[] Scripts, GopeedManifestSetting[] Settings, bool Enabled = true)
{
    public string? PackageKey { get; init; }
    public string? StoreDirectory { get; init; }
    public string? SourceCommit { get; init; }

    internal static async Task<GopeedManifest[]> Read(string path, CancellationToken token,
        Dictionary<string, byte[]>? packages = null)
    {
        using var stream = File.OpenRead(path);
        if (!Path.GetExtension(path).Equals(".zip", StringComparison.OrdinalIgnoreCase))
            return [await ReadOne(stream, entry => File.Exists(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, entry)), token)];
        return await ReadArchive(stream, token, packages);
    }

    internal static async Task<GopeedManifest[]> ReadArchive(Stream stream, CancellationToken token,
        Dictionary<string, byte[]>? packages, string? exactManifest = null)
    {
        if (stream.Length > 64 * 1024 * 1024) throw new IOException(I18n.Diagnostic("An extension archive can be up to 64 MiB in size.", "c72548cd08b7"));
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        if (zip.Entries.Count > 10000) throw new IOException(I18n.Diagnostic("Extension archive contains too many entries.", "1df15ccaa517"));
        var manifests = zip.Entries.Where(entry => entry.Name.Equals("manifest.json", StringComparison.OrdinalIgnoreCase) &&
            (exactManifest is null || entry.FullName == exactManifest) &&
            !entry.FullName.Split('/').Any(part => part is "node_modules" or "dist" or ".git")).Take(33).ToArray();
        if (manifests.Length is < 1 or > 32) throw new FormatException(I18n.Diagnostic("The archive needs 1 to 32 plugin manifestos.", "9ffb8b2f54e5"));
        List<GopeedManifest> result = [];
        long scriptBytes = 0;
        var entries = zip.Entries.ToLookup(entry => entry.FullName, StringComparer.Ordinal);
        foreach (var manifest in manifests)
        {
            using var input = manifest.Open();
            var prefix = manifest.FullName[..^manifest.Name.Length];
            var metadata = await Torrent.ReadBounded(input, 256 * 1024, token);
            using var metadataStream = new MemoryStream(metadata, writable: false);
            var profile = await ReadOne(metadataStream, entry => entries.Contains(prefix + entry), token);
            var scripts = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            for (int i = 0; i < profile.Scripts.Length; i++)
            {
                var script = profile.Scripts[i];
                if (script.Event is not ("onResolve" or "onStart" or "onDone" or "onError")) continue;
                var candidates = entries[prefix + script.Entry].Take(2).ToArray();
                if (candidates.Length != 1 || candidates[0].Length is < 1 or > GopeedResolver.MaxScriptBytes) continue;
                if (!scripts.TryGetValue(script.Entry, out var contents))
                {
                    scriptBytes += candidates[0].Length;
                    if (scriptBytes > 16 * 1024 * 1024) throw new FormatException(I18n.Diagnostic("The ZIP contains too much executable plugin data.", "2e031623632a"));
                    using var scriptStream = candidates[0].Open();
                    contents = await Torrent.ReadBounded(scriptStream, GopeedResolver.MaxScriptBytes, token);
                    scripts.Add(script.Entry, contents);
                }
                profile.Scripts[i] = script with { ContentHash = Convert.ToHexString(SHA256.HashData(contents)) };
            }
            if (packages is not null && scripts.Count > 0)
            {
                using var output = new MemoryStream();
                using (var installed = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
                {
                    await WriteEntry("manifest.json", metadata);
                    foreach (var (name, contents) in scripts.OrderBy(pair => pair.Key, StringComparer.Ordinal))
                        await WriteEntry(name, contents);

                    async Task WriteEntry(string name, byte[] contents)
                    {
                        var cached = installed.CreateEntry(name, CompressionLevel.Fastest);
                        cached.LastWriteTime = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
                        using var destination = cached.Open();
                        await destination.WriteAsync(contents, token);
                    }
                }
                var package = output.ToArray();
                var packageKey = Convert.ToHexString(SHA256.HashData(package));
                packages.TryAdd(packageKey, package);
                profile = profile with { PackageKey = packageKey };
            }
            result.Add(profile);
        }
        if (result.Select(item => item.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() != result.Count)
            throw new FormatException(I18n.Diagnostic("The plugin archive contains duplicate extension identifiers.", "beabd5730854"));
        return result.ToArray();
    }

    internal static async Task<GopeedManifest> ReadOne(Stream input, Func<string, bool> exists, CancellationToken token)
    {
        var bytes = await Torrent.ReadBounded(input, 256 * 1024, token);
        var text = System.Text.Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
        using var document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 16 });
        var root = document.RootElement;
        var name = Text(root, "name", 90);
        var author = Text(root, "author", 90);
        var title = Text(root, "title", 160);
        var version = Text(root, "version", 48);
        if (name.Length == 0 || title.Length == 0 || version.Length == 0)
            throw new FormatException(I18n.Diagnostic("A plugin manifesto requires name, title and version.", "265871e7d69d"));
        var flags = Array(root, "scripts", 48).Select(script =>
        {
            var entry = Text(script, "entry", 256).Replace('\\', '/');
            if (entry.Length == 0 || entry.Contains(':') ||
                entry.Split('/').Any(part => part is "" or ".." or "."))
                throw new FormatException(I18n.Diagnostic("The plugin script entry needs a path in the extension folder.", "1ff5ec770d4c"));
            var match = Property(script, "match");
            return new GopeedManifestScript(Text(script, "event", 60), entry, Strings(match, "urls", 100),
                Strings(match, "labels", 100), exists(entry));
        }).ToArray();
        var settings = Array(root, "settings", 64).Select(setting =>
        {
            var options = Array(setting, "options", 100)
                .Select(option => (Label: Text(option, "label", 140), Value: Scalar(Property(option, "value"))))
                .Where(option => option.Label.Length > 0 && option.Value.HasValue).ToArray();
            return new GopeedManifestSetting(Text(setting, "name", 128), Text(setting, "type", 24),
                Property(setting, "required").ValueKind == JsonValueKind.True, options.Select(option => option.Label).ToArray())
            {
                Title = Text(setting, "title", 140), DefaultValue = Scalar(Property(setting, "value")),
                OptionValues = options.Select(option => option.Value!.Value).ToArray()
            };
        }).DistinctBy(setting => setting.Name, StringComparer.Ordinal).ToArray();
        var repository = Text(Property(root, "repository"), "url", 500);
        return new(author.Length == 0 ? name : author + "@" + name, title, version, Text(root, "description", 1000),
            Uri.TryCreate(repository, UriKind.Absolute, out var uri) && uri.Scheme == "https" && uri.UserInfo.Length == 0
                ? uri.GetLeftPart(UriPartial.Path) : null, Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), flags, settings);
    }

    internal static bool Match(string pattern, Uri address)
    {
        if (pattern.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
            return address.Scheme == "magnet" && Glob(pattern[7..], address.OriginalString[7..]);
        int separator = pattern.IndexOf("://", StringComparison.Ordinal);
        if (separator < 1) return false;
        var protocol = pattern[..separator];
        if (protocol != "*" && !protocol.Equals(address.Scheme, StringComparison.OrdinalIgnoreCase)) return false;
        var target = pattern[(separator + 3)..].Split('/', 2);
        var host = target[0];
        if (host != "*" && (host.StartsWith("*.", StringComparison.Ordinal) ?
            !address.IdnHost.EndsWith(host[1..], StringComparison.OrdinalIgnoreCase) :
            !address.IdnHost.Equals(host, StringComparison.OrdinalIgnoreCase))) return false;
        var path = target.Length == 1 ? "/" : "/" + target[1];
        return Glob(path.EndsWith('*') ? path : path.TrimEnd('/') + "/", address.AbsolutePath.TrimEnd('/') + "/");
    }

    private static bool Glob(string pattern, string value)
    {
        int position = 0, target = 0, star = -1, restore = 0;
        while (target < value.Length)
        {
            if (position < pattern.Length && pattern[position] == '*') { star = position++; restore = target; }
            else if (position < pattern.Length && pattern[position] == value[target]) { position++; target++; }
            else if (star != -1) { position = star + 1; target = ++restore; }
            else return false;
        }
        while (position < pattern.Length && pattern[position] == '*') position++;
        return position == pattern.Length;
    }

    private static JsonElement Property(JsonElement element, string key) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(key, out var value) ? value : default;
    private static JsonElement? Scalar(JsonElement value) =>
        value.ValueKind is JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False &&
        value.GetRawText().Length <= 4096 ? value.Clone() : null;
    private static string Text(JsonElement element, string key, int limit)
    {
        var field = Property(element, key);
        if (field.ValueKind != JsonValueKind.String) return "";
        var value = field.GetString()!.Trim();
        if (value.Length > limit) value = value[..limit];
        return string.Concat(value.Where(character => !char.IsControl(character)));
    }

    private static JsonElement[] Array(JsonElement element, string key, int limit)
    {
        var field = Property(element, key);
        return field.ValueKind == JsonValueKind.Array ? field.EnumerateArray().Take(limit).ToArray() : [];
    }

    private static string[] Strings(JsonElement element, string key, int limit) => Array(element, key, limit)
        .Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!)
        .Where(item => item.Length is > 0 and <= 512 && !item.Any(char.IsControl)).Distinct(StringComparer.Ordinal).ToArray();
}

public sealed partial class Engine
{
    public GopeedManifest[] GopeedManifests()
    {
        lock (gate) return state.GopeedManifests.OrderBy(item => item.Title, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    public async Task<GopeedManifest[]> ImportGopeedManifests(string file, CancellationToken token)
    {
        var packages = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var incoming = await GopeedManifest.Read(file, token, packages);
        return SavePluginImport(incoming, packages);
    }

    private GopeedManifest[] SavePluginImport(GopeedManifest[] incoming, Dictionary<string, byte[]> packages)
    {
        lock (gate)
        {
            var merged = state.GopeedManifests.ToDictionary(item => item.Id, StringComparer.OrdinalIgnoreCase);
            var settings = new Dictionary<string, GopeedSettingsOverride>(state.GopeedSettings, StringComparer.Ordinal);
            var retired = state.RetiredPluginVersions.Where(item => HasPendingPluginJobs(item.Manifest)).ToList();
            foreach (var item in incoming)
            {
                var previous = merged.GetValueOrDefault(item.Id);
                if (previous is null)
                {
                    merged[item.Id] = item;
                    continue;
                }
                if (previous.Id != item.Id || !string.Equals(previous.Repository?.TrimEnd('/'), item.Repository?.TrimEnd('/'), StringComparison.Ordinal))
                    throw new FormatException(I18n.Diagnostic("The plugin identifier is already assigned to another source.", "db486d347c82"));
                var previousValues = SavedGopeedSettings(previous);
                var values = CompatibleGopeedSettings(item, previousValues);
                if (values.Count == 0) settings.Remove(item.Id);
                else settings[item.Id] = new(item.Sha256, values);
                var active = item.PackageKey is null && item.Sha256 == previous.Sha256 && previous.PackageKey is not null
                    ? previous : item with { Enabled = previous.Enabled };
                if ((active.Sha256 != previous.Sha256 || active.PackageKey != previous.PackageKey) && HasPendingPluginJobs(previous) &&
                    !retired.Any(version => version.Manifest.Id == previous.Id && version.Manifest.Sha256 == previous.Sha256 &&
                        version.Manifest.PackageKey == previous.PackageKey))
                    retired.Add(new(previous, previousValues));
                retired.RemoveAll(version => version.Manifest.Id == active.Id && version.Manifest.Sha256 == active.Sha256 &&
                    version.Manifest.PackageKey == active.PackageKey);
                merged[item.Id] = active;
            }
            if (merged.Count > 150) throw new FormatException(I18n.Diagnostic("Up to 150 plugin manifest profiles are possible.", "85c9145389a2"));
            var originalSettings = state.GopeedSettings;
            var originalRetired = state.RetiredPluginVersions;
            state.GopeedSettings = settings;
            state.RetiredPluginVersions = retired;
            try
            {
                foreach (var (key, contents) in packages) SaveInstalledPluginPackage(key, contents);
                SaveGopeedManifests([.. merged.Values]);
            }
            catch { state.GopeedSettings = originalSettings; state.RetiredPluginVersions = originalRetired; throw; }
            finally { CleanInstalledPluginPackages(); }
            return incoming.Select(item => merged[item.Id]).ToArray();
        }
    }

    public GopeedManifest[] SetGopeedManifest(string id, bool? enabled)
    {
        lock (gate)
        {
            if (!state.GopeedManifests.Any(item => item.Id == id)) throw new FormatException(I18n.Diagnostic("The plugin manifesto is missing.", "d281c86d9bd4"));
            var items = state.GopeedManifests.Where(item => item.Id != id || enabled is not null)
                .Select(item => item.Id == id && enabled is bool active ? item with { Enabled = active } : item).ToList();
            var previous = state.GopeedSettings;
            var previousStorage = state.PluginStorage;
            var previousRetired = state.RetiredPluginVersions;
            if (enabled is null)
            {
                state.GopeedSettings = new(previous, StringComparer.Ordinal);
                state.GopeedSettings.Remove(id);
                state.PluginStorage = new(previousStorage, StringComparer.Ordinal);
                state.PluginStorage.Remove(id);
                state.RetiredPluginVersions = previousRetired.Where(item => item.Manifest.Id != id).ToList();
            }
            try { SaveGopeedManifests(items); }
            catch
            {
                state.GopeedSettings = previous;
                state.PluginStorage = previousStorage;
                state.RetiredPluginVersions = previousRetired;
                throw;
            }
            if (enabled is null) CleanInstalledPluginPackages();
            return GopeedManifests();
        }
    }

    public GopeedManifest[] MatchGopeedManifests(string link, string? label = null)
    {
        if (!Uri.TryCreate(link, UriKind.Absolute, out var uri) || link.Length > 16384)
            throw new FormatException(I18n.Diagnostic("Enter a valid link for the manifest check.", "07f48758139b"));
        return GopeedManifests().Where(item => item.Enabled && item.Scripts.Any(script =>
            script.Urls.Any(pattern => GopeedManifest.Match(pattern, uri)) || label is not null && script.Labels.Contains(label, StringComparer.Ordinal))).ToArray();
    }

    public Dictionary<string, JsonElement> GopeedSettings(string id)
    {
        lock (gate)
        {
            var manifest = state.GopeedManifests.SingleOrDefault(item => item.Id == id)
                ?? throw new FormatException(I18n.Diagnostic("The plugin manifesto is missing.", "d281c86d9bd4"));
            return SavedGopeedSettings(manifest);
        }
    }

    public Dictionary<string, JsonElement> SetGopeedSettings(string id, Dictionary<string, JsonElement> values)
    {
        lock (gate)
        {
            var manifest = state.GopeedManifests.SingleOrDefault(item => item.Id == id)
                ?? throw new FormatException(I18n.Diagnostic("The plugin manifesto is missing.", "d281c86d9bd4"));
            if (values.Count > 64 || values.Any(pair =>
                !manifest.Settings.Any(setting => setting.Name == pair.Key && setting.Accepts(pair.Value))))
                throw new FormatException(I18n.Diagnostic("At least one plugin setting value is invalid.", "9a4dc106f848"));
            var snapshot = values.ToDictionary(pair => pair.Key, pair => pair.Value.Clone(), StringComparer.Ordinal);
            var previous = state.GopeedSettings;
            state.GopeedSettings = new(previous, StringComparer.Ordinal);
            if (snapshot.Count == 0) state.GopeedSettings.Remove(id);
            else state.GopeedSettings[id] = new(manifest.Sha256, snapshot);
            try { Storage.Save(state); }
            catch { state.GopeedSettings = previous; throw; }
            return new(snapshot, StringComparer.Ordinal);
        }
    }

    internal async Task<Dictionary<string, JsonElement>> SetGopeedSettingsFromFile(string id, string path, CancellationToken token)
    {
        await using var input = File.OpenRead(path);
        var bytes = await Torrent.ReadBounded(input, 256 * 1024, token);
        var values = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(bytes)
            ?? throw new FormatException(I18n.Diagnostic("Select a JSON table with plugin settings.", "d21a50fef27d"));
        return SetGopeedSettings(id, values);
    }

    private Dictionary<string, JsonElement> SavedGopeedSettings(GopeedManifest manifest)
    {
        if (!state.GopeedSettings.TryGetValue(manifest.Id, out var saved) || saved.ManifestHash != manifest.Sha256)
            return new(StringComparer.Ordinal);
        return CompatibleGopeedSettings(manifest, saved.Values);
    }

    private static Dictionary<string, JsonElement> CompatibleGopeedSettings(GopeedManifest manifest,
        Dictionary<string, JsonElement> values) =>
        values.Where(pair => manifest.Settings.Any(setting => setting.Name == pair.Key && setting.Accepts(pair.Value)))
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);

    private void SaveGopeedManifests(List<GopeedManifest> items)
    {
        var previous = state.GopeedManifests;
        state.GopeedManifests = items;
        try { Storage.Save(state); }
        catch { state.GopeedManifests = previous; throw; }
    }
}

public sealed record GopeedSettingsOverride(string ManifestHash, Dictionary<string, JsonElement> Values);
