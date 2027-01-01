using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed class ExtensionPackageChangedException : IOException
{
    internal ExtensionPackageChangedException() : base(I18n.Diagnostic("The checksum of the confirmed extension package differs.", "3b403d475b88")) { }
}

public sealed record ExtensionPackageProof(string Id, string Version, string ManifestSha256, string? ExpectedPackageSha256,
    string Outcome, DateTimeOffset CheckedAt, long? Bytes = null, string? ObservedPackageSha256 = null)
{
    public string? ObservedManifestSha256 { get; init; }
    public string[] VerifiedHooks { get; init; } = [];
}

public sealed record RetiredPluginVersion(GopeedManifest Manifest, Dictionary<string, JsonElement> Settings);

public sealed partial class Engine
{
    private static string PluginPackageDirectory => Path.Combine(Storage.Root, "extensions");

    private static string? PluginPackagePath(string? key) =>
        key is { Length: 64 } && key.All(char.IsAsciiHexDigit)
            ? Path.Combine(PluginPackageDirectory, key + ".zip")
            : null;

    internal static string? ManagedPluginArchiveSha256(string archive, string packageDirectory)
    {
        var path = Path.GetFullPath(archive);
        var key = Path.GetFileNameWithoutExtension(path);
        return key is { Length: 64 } && key.All(char.IsAsciiHexDigit) &&
            Path.GetExtension(path).Equals(".zip", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(Path.GetDirectoryName(path), Path.GetFullPath(packageDirectory), StringComparison.OrdinalIgnoreCase) ? key : null;
    }

    public string? InstalledPluginPackage(string id)
    {
        lock (gate)
        {
            var path = PluginPackagePath(state.GopeedManifests.FirstOrDefault(item => item.Id == id)?.PackageKey);
            return File.Exists(path) ? path : null;
        }
    }

    public async Task<ExtensionPackageProof> VerifyExtensionPackage(string id, CancellationToken token)
    {
        GopeedManifest manifest;
        lock (gate) manifest = InstalledPackageManifest(state, id);
        var result = await VerifyExtensionPackage(manifest, token);
        lock (gate)
        {
            var current = state.GopeedManifests.FirstOrDefault(item => item.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            return current?.PackageKey == manifest.PackageKey && current?.Sha256 == manifest.Sha256
                ? result : result with { Outcome = "selection-changed" };
        }
    }

    internal static Task<ExtensionPackageProof> VerifySavedExtensionPackage(string id, CancellationToken token) =>
        VerifyExtensionPackage(InstalledPackageManifest(Storage.Read(), id), token);

    private static GopeedManifest InstalledPackageManifest(State saved, string id) =>
        saved.GopeedManifests.FirstOrDefault(item => item.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) ??
            throw new FileNotFoundException(I18n.Diagnostic("The extension is not installed.", "c4005f1b4717"));

    internal static async Task<ExtensionPackageProof> VerifyExtensionPackage(GopeedManifest manifest, CancellationToken token)
    {
        var result = new ExtensionPackageProof(manifest.Id, manifest.Version, manifest.Sha256, manifest.PackageKey,
            "manifest-only", DateTimeOffset.UtcNow);
        string? package = PluginPackagePath(manifest.PackageKey);
        if (package is null) return result;
        try
        {
            await using var contents = LocalShareFiles.Open(package);
            result = result with { Bytes = contents.Length };
            if (contents.Length > 64L * 1024 * 1024) return result with { Outcome = "too-large" };
            string digest = await GopeedResolver.PackageSha256(contents, token);
            result = result with { ObservedPackageSha256 = digest };
            if (!string.Equals(manifest.PackageKey, digest, StringComparison.OrdinalIgnoreCase))
                return result with { Outcome = "package-mismatch" };
            var manifests = await GopeedManifest.ReadArchive(contents, token, packages: null);
            if (manifests is not [var actual] || actual.Id != manifest.Id || actual.Sha256 != manifest.Sha256)
                return result with { Outcome = "manifest-mismatch", ObservedManifestSha256 = manifests.Length == 1 ? manifests[0].Sha256 : null };
            var verified = manifest.Scripts.Where(script => script.ContentHash is not null && actual.Scripts.Any(candidate =>
                candidate.Event == script.Event && candidate.Entry == script.Entry && candidate.ContentHash == script.ContentHash)).ToArray();
            return result with
            {
                Outcome = verified.Length == manifest.Scripts.Count(script => script.ContentHash is not null) ? "verified" : "script-mismatch",
                ObservedManifestSha256 = actual.Sha256, VerifiedHooks = verified.Select(script => script.Event).Distinct().ToArray()
            };
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return result with { Outcome = "missing" }; }
        catch (Exception error) when (error is FormatException or InvalidDataException or JsonException) { return result with { Outcome = "invalid-package" }; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return result with { Outcome = "unreadable" }; }
    }

    private static void SaveInstalledPluginPackage(string key, byte[] contents)
    {
        var path = PluginPackagePath(key)!;
        Directory.CreateDirectory(PluginPackageDirectory);
        var temporary = path + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, contents);
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    private void CleanInstalledPluginPackages()
    {
        if (!Directory.Exists(PluginPackageDirectory)) return;
        var used = state.GopeedManifests.Concat(state.RetiredPluginVersions.Select(item => item.Manifest))
            .Select(item => item.PackageKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var name in Directory.EnumerateFiles(PluginPackageDirectory, "*.zip").Select(Path.GetFileNameWithoutExtension))
            {
                if (!used.Contains(name) && PluginPackagePath(name) is { } path)
                {
                    try { File.Delete(path); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private static bool MatchesPluginVersion(GopeedManifest manifest, PluginJobBinding binding) =>
        manifest.Id == binding.PluginId && manifest.Sha256 == binding.ManifestHash &&
        (binding.PackageKey is null || manifest.PackageKey == binding.PackageKey);

    private bool HasPendingPluginJobs(GopeedManifest manifest) =>
        state.Jobs.Any(job => job.Status != "Finished" &&
            job.Plugin is { } binding && MatchesPluginVersion(manifest, binding));

    private RetiredPluginVersion? PluginVersionForJob(PluginJobBinding binding)
    {
        var current = state.GopeedManifests.FirstOrDefault(item => MatchesPluginVersion(item, binding));
        if (current is not null) return new(current, SavedGopeedSettings(current));
        return state.RetiredPluginVersions.FirstOrDefault(item => MatchesPluginVersion(item.Manifest, binding));
    }

    private void SaveAfterPluginJobChange()
    {
        var original = state.RetiredPluginVersions;
        var retained = original.Where(item => HasPendingPluginJobs(item.Manifest)).ToList();
        if (retained.Count == original.Count)
        {
            Storage.Save(state);
            return;
        }
        state.RetiredPluginVersions = retained;
        try { Storage.Save(state); }
        catch { state.RetiredPluginVersions = original; throw; }
        CleanInstalledPluginPackages();
    }
}
