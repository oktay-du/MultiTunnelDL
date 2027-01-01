using System.Text;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record PluginStorageData(Guid Revision, Dictionary<string, JsonElement> Values);

internal sealed record PluginStorageSession(Dictionary<string, JsonElement> Values, Action<string> Commit, string? PackageKey);

public sealed partial class Engine
{
    private PluginStorageSession? OpenPluginStorage(GopeedManifest manifest, string entry, string contentHash) =>
        OpenPluginStorage(manifest, entry, contentHash, null);

    private PluginStorageSession? OpenPluginStorage(GopeedManifest manifest, string entry, string contentHash, PluginJobBinding? binding)
    {
        lock (gate)
        {
            GopeedManifest? RegisteredVersion() => binding is null
                ? state.GopeedManifests.FirstOrDefault(item => item.Id == manifest.Id && item.Sha256 == manifest.Sha256)
                : PluginVersionForJob(binding)?.Manifest;
            var installed = RegisteredVersion();
            if (installed is null || installed.Id != manifest.Id || installed.Sha256 != manifest.Sha256 ||
                !installed.Scripts.Any(script =>
                script.Entry == entry && script.ContentHash == contentHash))
                return null;
            var previous = state.PluginStorage.GetValueOrDefault(manifest.Id);
            return new(previous?.Values ?? new(StringComparer.Ordinal), json =>
            {
                if (Encoding.UTF8.GetByteCount(json) > 64 * 1024)
                    throw new FormatException(I18n.Diagnostic("The permanent plugin memory is limited to 64 KiB.", "4c068281511e"));
                var values = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json,
                    new JsonSerializerOptions { MaxDepth = 24 }) ?? throw new FormatException(I18n.Diagnostic("Invalid plugin data.", "c18f4233acd0"));
                if (values.Count > 128 || values.Any(pair => pair.Key.Length is < 1 or > 128 ||
                    pair.Key.Any(char.IsControl) || Encoding.UTF8.GetByteCount(pair.Value.GetRawText()) > 8192))
                    throw new FormatException(I18n.Diagnostic("The plugin memory allows up to 128 entries with a maximum of 8 KiB each.", "791133304aa7"));
                lock (gate)
                {
                    if (RegisteredVersion()?.Equals(installed) != true ||
                        state.PluginStorage.GetValueOrDefault(manifest.Id)?.Revision != previous?.Revision)
                        throw new IOException(I18n.Diagnostic("The plugin or its memory has since been changed.", "1afd63a1818f"));
                    var original = state.PluginStorage;
                    state.PluginStorage = new(original, StringComparer.Ordinal)
                    {
                        [manifest.Id] = new(Guid.NewGuid(), values)
                    };
                    try { Storage.Save(state); }
                    catch { state.PluginStorage = original; throw; }
                }
            }, installed.PackageKey);
        }
    }
}
