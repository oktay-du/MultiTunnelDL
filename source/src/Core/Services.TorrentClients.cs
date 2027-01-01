using System.Net.Http.Json;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record TorrentPluginCategory(string Id, string Name);
public sealed record TorrentClientPlugin(string Id, string Name, string Version, bool Enabled, TorrentPluginCategory[] Categories,
    string Scope = "qBittorrent");
public sealed record QbitPluginState(string Id, bool Enabled);
public sealed record QbitPluginStateResult(TorrentClientPlugin[] Plugins, string[] Changed, string[] Missing, string[] Unconfirmed);

internal static partial class Services
{
    internal static bool TorrentClient(string kind) => kind is "qbittorrent" or "deluge";

    internal static async Task<TorrentClientPlugin[]> TorrentPlugins(Service service, CancellationToken token)
    {
        var uri = Url(service.Url);
        if (!Local(uri)) throw new FormatException(I18n.Diagnostic("The torrent WebUI must run on a loopback IP.", "d2d68015f602"));
        if (service.Kind == "qbittorrent")
        {
            using var client = await QbitClient(service, uri, token);
            return await QbitPlugins(client, uri, token);
        }
        if (service.Kind != "deluge") throw new FormatException(I18n.Diagnostic("qBittorrent or Deluge.", "8a1e32e982c1"));
        using var deluge = await DelugeClient(service, uri, token);
        return await DelugePlugins(deluge, uri, token);
    }

    private static async Task<TorrentClientPlugin[]> DelugePlugins(HttpClient deluge, Uri uri, CancellationToken token)
    {
        var result = await DelugeCall(deluge, uri, "web.get_plugins", [], token);
        var plugins = Describe(Names(result, "available_plugins"), Names(result, "enabled_plugins"), "WebUI").ToList();
        if ((await DelugeCall(deluge, uri, "web.connected", [], token)).ValueKind == JsonValueKind.True)
        {
            var available = await DelugeCall(deluge, uri, "core.get_available_plugins", [], token);
            var enabled = await DelugeCall(deluge, uri, "core.get_enabled_plugins", [], token);
            plugins.AddRange(Describe(Names(available), Names(enabled), "Daemon"));
        }
        return plugins.ToArray();

        static IEnumerable<TorrentClientPlugin> Describe(IEnumerable<string> available, IEnumerable<string> enabled, string scope)
        {
            var active = enabled.ToHashSet(StringComparer.OrdinalIgnoreCase);
            return available.Concat(active).Distinct(StringComparer.OrdinalIgnoreCase).Take(200)
                .Select(name => new TorrentClientPlugin(name, name, "", active.Contains(name), [], scope));
        }
    }

    private static IEnumerable<string> Names(JsonElement result, string field) =>
        result.ValueKind == JsonValueKind.Object && result.TryGetProperty(field, out var items) ? Names(items) : [];

    private static IEnumerable<string> Names(JsonElement items) => items.ValueKind == JsonValueKind.Array
        ? items.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!)
            .Where(item => item.Length is > 0 and <= 130 && !item.Any(char.IsControl)) : [];

    internal static async Task<TorrentClientPlugin[]> ConfigureQbitPlugin(Service service, string id, bool enabled, CancellationToken token)
    {
        if (service.Kind != "qbittorrent" || !PluginId(id)) throw new FormatException(I18n.Diagnostic("Select an installed qBittorrent plugin.", "8edeb13505e6"));
        var uri = Url(service.Url);
        using var http = await QbitClient(service, uri, token);
        return await ConfigureQbitPlugin(http, uri, id, enabled, token);
    }

    internal static async Task<TorrentClientPlugin[]> ConfigureQbitPlugin(HttpClient http, Uri uri, string id,
        bool enabled, CancellationToken token)
    {
        var installed = await QbitPlugins(http, uri, token);
        var current = installed.FirstOrDefault(plugin => plugin.Id == id);
        if (current is null)
            throw new FormatException(I18n.Diagnostic("The search plugin is no longer installed in qBittorrent.", "19a1b313bb77"));
        if (current.Enabled == enabled) return installed;
        await SetQbitEnabled(http, uri, id, enabled, token);
        var updated = await ConfirmQbitStates(http, uri, [new(id, enabled)], token);
        if (!updated.Any(plugin => plugin.Id == id && plugin.Enabled == enabled))
            throw new IOException(I18n.Diagnostic("qBittorrent did not confirm the expected plugin status.", "27d4bf488122"));
        return updated;
    }

    internal static async Task<QbitPluginStateResult> ConfigureQbitStates(Service service, QbitPluginState[] states,
        CancellationToken token)
    {
        if (service.Kind != "qbittorrent") throw new FormatException(I18n.Diagnostic("Select a qBittorrent client.", "d0956d2574d4"));
        var uri = Url(service.Url);
        using var http = await QbitClient(service, uri, token);
        return await ConfigureQbitStates(http, uri, states, token);
    }

    internal static async Task<QbitPluginStateResult> ConfigureQbitStates(HttpClient http, Uri uri, QbitPluginState[] states,
        CancellationToken token)
    {
        ValidateQbitStates(states);
        var installed = (await QbitPlugins(http, uri, token)).ToDictionary(plugin => plugin.Id, StringComparer.Ordinal);
        var missing = states.Where(state => !installed.ContainsKey(state.Id)).Select(state => state.Id).ToArray();
        var updates = states.Where(state => installed.TryGetValue(state.Id, out var item) && item.Enabled != state.Enabled).ToArray();
        List<string> accepted = [], failed = [];
        foreach (var update in updates)
        {
            try { await SetQbitEnabled(http, uri, update.Id, update.Enabled, token); accepted.Add(update.Id); }
            catch (Exception error) when (!token.IsCancellationRequested && error is IOException or HttpRequestException)
            { failed.Add(update.Id); }
        }
        var pending = updates.Where(state => accepted.Contains(state.Id, StringComparer.Ordinal)).ToArray();
        var plugins = updates.Length > 0 ? await ConfirmQbitStates(http, uri, pending, token) : installed.Values.ToArray();
        var current = plugins.ToDictionary(plugin => plugin.Id, StringComparer.Ordinal);
        var confirmed = updates.Where(state => accepted.Contains(state.Id, StringComparer.Ordinal) &&
            current.TryGetValue(state.Id, out var item) && item.Enabled == state.Enabled).Select(state => state.Id).ToArray();
        failed.AddRange(accepted.Except(confirmed, StringComparer.Ordinal));
        return new(plugins, confirmed, missing, [.. failed]);
    }

    private static async Task<TorrentClientPlugin[]> ConfirmQbitStates(HttpClient http, Uri uri, QbitPluginState[] expected,
        CancellationToken token)
    {
        var plugins = await QbitPlugins(http, uri, token);
        for (int attempt = 0; attempt < 4 && expected.Any(state =>
            !plugins.Any(plugin => plugin.Id == state.Id && plugin.Enabled == state.Enabled)); attempt++)
        {
            await Task.Delay(300, token);
            plugins = await QbitPlugins(http, uri, token);
        }
        return plugins;
    }

    internal static void ValidateQbitStates(QbitPluginState[] states)
    {
        if (states.Length is < 1 or > 200 || states.Any(state => state?.Id is not { } id || !PluginId(id)) ||
            states.DistinctBy(state => state.Id, StringComparer.Ordinal).Count() != states.Length)
            throw new FormatException(I18n.Diagnostic("The file needs 1 to 200 unique qBittorrent plugin IDs with their activation status.", "6be21b2c8184"));
    }

    private static async Task SetQbitEnabled(HttpClient http, Uri uri, string id, bool enabled, CancellationToken token)
    {
        using var response = await PostForm(http, Child(uri, "api/v2/search/enablePlugin"), token,
            ("names", id), ("enable", enabled ? "true" : "false"));
        response.EnsureSuccessStatusCode();
    }

    internal static async Task<TorrentClientPlugin> InstallQbitPlugin(Service service, Uri source, CancellationToken token)
    {
        if (service.Kind != "qbittorrent") throw new FormatException(I18n.Diagnostic("Select a qBittorrent client.", "d0956d2574d4"));
        var uri = Url(service.Url);
        var expected = Path.GetFileNameWithoutExtension(source.AbsolutePath);
        if (!PluginId(expected)) throw new FormatException(I18n.Diagnostic("Invalid plugin filename.", "ad91d532925a"));
        using var http = await QbitClient(service, uri, token);
        return await InstallQbitPlugin(http, uri, expected, source.AbsoluteUri, token);
    }

    internal static async Task<QbitPackageImportResult> InstallQbitPackage(Service service, QbitPythonPackage package, CancellationToken token)
    {
        if (service.Kind != "qbittorrent") throw new FormatException(I18n.Diagnostic("Select a qBittorrent client.", "d0956d2574d4"));
        var uri = Url(service.Url);
        using var http = await QbitClient(service, uri, token);
        return await InstallQbitPackage(http, uri, package, token);
    }

    internal static async Task<QbitPackageImportResult> InstallQbitPackage(HttpClient http, Uri uri, QbitPythonPackage package,
        CancellationToken token)
    {
        List<TorrentClientPlugin> results = [];
        List<string> issues = [];
        bool verified = package.Preview.ExpectedHashMatched == true;
        foreach (var path in package.Files)
        {
            string expected = Path.GetFileNameWithoutExtension(path);
            try { results.Add(await InstallQbitPlugin(http, uri, expected, path, token, requireNew: verified)); }
            catch (Exception error) when (!token.IsCancellationRequested && error is IOException or HttpRequestException or JsonException)
            { issues.Add(expected + " · " + error.Message); }
        }
        return new([.. results], [.. issues]) { VerifiedPackageSha256 = verified ? package.Preview.Sha256 : null };
    }

    private static async Task<TorrentClientPlugin> InstallQbitPlugin(HttpClient http, Uri uri, string expected, string source,
        CancellationToken token, bool requireNew = false)
    {
        var installed = await QbitPlugins(http, uri, token);
        if (installed.FirstOrDefault(plugin => plugin.Id == expected) is { } current)
        {
            if (requireNew) throw new IOException(I18n.Diagnostic("The ID is already installed. qBittorrent does not provide a checksum for this version.", "4f0d368754fe"));
            return current;
        }
        using var response = await PostForm(http, Child(uri, "api/v2/search/installPlugin"), token, ("sources", source));
        response.EnsureSuccessStatusCode();
        for (int attempt = 0; attempt < 5; attempt++)
        {
            if (attempt > 0) await Task.Delay(TimeSpan.FromMilliseconds(400), token);
            var updated = await QbitPlugins(http, uri, token);
            if (updated.FirstOrDefault(plugin => plugin.Id == expected) is { } added) return added;
        }
        throw new IOException(I18n.Diagnostic("qBittorrent did not confirm the installation of the plugin.", "b80739eb0ceb"));
    }

    private static async Task<TorrentClientPlugin[]> QbitPlugins(HttpClient http, Uri uri, CancellationToken token)
    {
        using var json = JsonDocument.Parse(await Get(http, Child(uri, "api/v2/search/plugins"), token));
        if (json.RootElement.ValueKind != JsonValueKind.Array) throw new IOException(I18n.Diagnostic("qBittorrent did not provide a plugin list.", "91e4503a0cc8"));
        return json.RootElement.EnumerateArray().Take(200).Select(row =>
        {
            var id = String(row, "name");
            var name = String(row, "fullName");
            var enabled = row.TryGetProperty("enabled", out var flag) && flag.ValueKind == JsonValueKind.True;
            var categories = row.TryGetProperty("supportedCategories", out var data) && data.ValueKind == JsonValueKind.Array
                ? data.EnumerateArray().Take(50).Select(item => new TorrentPluginCategory(String(item, "id"), String(item, "name")))
                    .Where(item => PluginId(item.Id)).ToArray() : [];
            return new TorrentClientPlugin(id, name.Length == 0 ? id : name, String(row, "version"), enabled, categories);
        }).Where(item => PluginId(item.Id)).DistinctBy(item => item.Id, StringComparer.Ordinal).ToArray();
    }

    private static bool PluginId(string id) => id.Length is > 0 and <= 128 &&
        id.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-' or '.');

    internal static async Task<TorrentClientPlugin[]> ConfigureDelugePlugin(Service service, string id, bool enabled, CancellationToken token)
    {
        if (service.Kind != "deluge" || id.Length is < 1 or > 130 || id.Any(char.IsControl))
            throw new FormatException(I18n.Diagnostic("Select an installed Deluge daemon plugin.", "9e6a097a122a"));
        var uri = Url(service.Url);
        using var http = await DelugeClient(service, uri, token);
        return await ConfigureDelugePlugin(http, uri, id, enabled, token);
    }

    internal static async Task<TorrentClientPlugin[]> ConfigureDelugePlugin(HttpClient http, Uri uri, string id,
        bool enabled, CancellationToken token)
    {
        var plugins = await DelugePlugins(http, uri, token);
        var previous = plugins.FirstOrDefault(plugin => plugin.Scope == "Daemon" && plugin.Id == id)
            ?? throw new FormatException(I18n.Diagnostic("This plugin is not installed in the connected Deluge daemon.", "5955dc5b3f1f"));
        if (previous.Enabled == enabled) return plugins;

        await DelugeCall(http, uri, enabled ? "core.enable_plugin" : "core.disable_plugin", [id], token);
        var updated = await DelugePlugins(http, uri, token);
        if (!updated.Any(plugin => plugin.Scope == "Daemon" && plugin.Id == id && plugin.Enabled == enabled))
            throw new IOException(I18n.Diagnostic("The Deluge daemon did not confirm the expected plugin status.", "c05337c22bbd"));
        return updated;
    }

    internal static async Task<TorrentClientPlugin> InstallDelugePlugin(Service service, string path, CancellationToken token)
    {
        if (service.Kind != "deluge") throw new FormatException(I18n.Diagnostic("Select a Deluge client.", "04497e05cf02"));
        var name = Path.GetFileName(path);
        if (!name.EndsWith(".egg", StringComparison.OrdinalIgnoreCase) || name.Length is < 5 or > 120 ||
            name.Any(character => !(char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.')))
            throw new FormatException(I18n.Diagnostic("Choose a Deluge Python package with the ending .egg.", "70ab63bc90e2"));
        await using var source = File.OpenRead(path);
        var bytes = await Torrent.ReadBounded(source, 4 * 1024 * 1024, token);
        if (bytes.Length < 4 || !bytes.AsSpan(0, 4).SequenceEqual("PK\u0003\u0004"u8))
            throw new FormatException(I18n.Diagnostic("The Deluge package is not a readable Python archive.", "84b853c8b568"));
        var uri = Url(service.Url);
        using var http = await DelugeClient(service, uri, token);
        if ((await DelugeCall(http, uri, "web.connected", [], token)).ValueKind != JsonValueKind.True)
            throw new IOException(I18n.Diagnostic("The Deluge WebUI is not yet connected to the Daemon.", "3b55edda1472"));
        var before = await DelugePlugins(http, uri, token);
        var package = name[..^4].Split('-')[0].Replace('_', ' ');
        bool Matches(TorrentClientPlugin item) => item.Scope == "Daemon" &&
            (item.Id.Replace('_', ' ').Equals(package, StringComparison.OrdinalIgnoreCase) ||
                item.Name.Replace('_', ' ').Equals(package, StringComparison.OrdinalIgnoreCase));
        if (before.FirstOrDefault(Matches) is { } existing) return existing;
        await DelugeCall(http, uri, "core.upload_plugin", [name, Convert.ToBase64String(bytes)], token);
        var after = await DelugePlugins(http, uri, token);
        return after.FirstOrDefault(Matches) ?? throw new IOException(I18n.Diagnostic("Deluge did not confirm the uploaded plugin in its Daemon list.", "9205dd62bb09"));
    }

    internal static async Task<object> SubmitDelugeMagnet(Service service, string link, bool paused, CancellationToken token)
    {
        if (!link.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase))
            throw new FormatException(I18n.Diagnostic("Select a magnetic link for Deluge transfer.", "3b320338749e"));
        _ = Torrent.MagnetId(link);
        var uri = Url(service.Url);
        using var http = await DelugeClient(service, uri, token);
        if ((await DelugeCall(http, uri, "web.connected", [], token)).ValueKind != JsonValueKind.True)
            throw new IOException(I18n.Diagnostic("The Deluge WebUI is not yet connected to the Daemon.", "3b55edda1472"));
        var outcome = await DelugeCall(http, uri, "web.add_torrents",
            [new[] { new { path = link, options = new { add_paused = paused } } }], token);
        if (outcome.ValueKind != JsonValueKind.Array || outcome.GetArrayLength() != 1 ||
            outcome[0].ValueKind != JsonValueKind.Array || outcome[0].GetArrayLength() != 2 ||
            outcome[0][0].ValueKind != JsonValueKind.True || outcome[0][1].ValueKind != JsonValueKind.String)
            throw new IOException(I18n.Diagnostic("Deluge did not confirm the order.", "4645dc8ae8fd"));
        return new TorrentHandoffReceipt(service.Name, true, paused);
    }

    private static async Task<HttpClient> DelugeClient(Service service, Uri uri, CancellationToken token)
    {
        if (!Local(uri)) throw new FormatException(I18n.Diagnostic("The Deluge WebUI must run locally.", "6811ea19de9a"));
        OfflineTestGuard.RequireLive();
        var client = new HttpClient(new SocketsHttpHandler { UseCookies = true, UseProxy = false, AllowAutoRedirect = false });
        try
        {
            var result = await DelugeCall(client, uri, "auth.login", [service.Secret], token);
            if (result.ValueKind != JsonValueKind.True) throw new IOException(I18n.Diagnostic("The Deluge-WebUI has refused the application.", "b21a5c63316d"));
            return client;
        }
        catch { client.Dispose(); throw; }
    }

    private static async Task<JsonElement> DelugeCall(HttpClient client, Uri uri, string method, object[] arguments, CancellationToken token)
    {
        using var content = JsonContent.Create(new { id = 1, method, @params = arguments });
        using var response = await client.PostAsync(Child(uri, "json"), content, token);
        using var json = JsonDocument.Parse(await Body(response, token));
        if (!json.RootElement.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.Number || id.GetInt32() != 1 ||
            !json.RootElement.TryGetProperty("error", out var error) || error.ValueKind != JsonValueKind.Null ||
            !json.RootElement.TryGetProperty("result", out var result))
            throw new IOException($"{I18n.Diagnostic("Deluge has", "6c4676839b7a")} {method} {I18n.Diagnostic("Not confirmed.", "2f5d6c7b17bc")}");
        return result.Clone();
    }
}
