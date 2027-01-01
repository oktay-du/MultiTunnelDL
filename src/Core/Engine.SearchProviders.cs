namespace MultiTunnelDL.Core;

public sealed record TorrentSearchProvider(string Id, string Name, string Format, string Address, bool Enabled)
{
    public BtSearchBinding? BtSearch { get; init; }
    public string Origin { get; init; } = "MultiTunnelDL";
    public string? Requirement { get; init; }
    public string? Plugin { get; init; }
}

public sealed partial class Engine
{
    private static readonly (string Id, Service Service, bool Default)[] BuiltInSearchProviders =
    [
        ("ubuntu", new("Ubuntu 24.04 LTS", "torrent-directory", "https://releases.ubuntu.com/24.04/", "", ""), true),
        ("debian", new("Debian amd64", "torrent-directory", "https://cdimage.debian.org/debian-cd/current/amd64/bt-cd/", "", ""), false),
        ("arch", new("Arch Linux", "torrent-directory", "https://archlinux.org/download/", "", ""), false),
        ("kubuntu", new("Kubuntu 26.04 LTS", "torrent-directory", "https://cdimage.ubuntu.com/cdimage/kubuntu/releases/26.04.1/release/", "", ""), false),
        ("academic", new("Academic Torrents", "torrent-wiki", "https://academictorrents.com/", "", ""), true),
        ("archive", new("Internet Archive", "torrent-wiki", "https://archive.org/", "", ""), true)
    ];

    public TorrentSearchProvider[] TorrentSearchProviders()
    {
        lock (gate)
        {
            var builtIn = BuiltInSearchProviders.Select(entry => new TorrentSearchProvider(entry.Id, entry.Service.Name,
                entry.Service.Kind == "torrent-wiki" ? "App search · qBittorrent catalogue" : "Public torrent directory",
                entry.Service.Url, ProviderEnabled(entry.Id, entry.Default)));
            return builtIn.Concat(state.Services.Where(service => IsTorrentService(service.Kind))
                .Select(service =>
                {
                    var resolved=ResolveProwlarrIndexer(state,service);
                    var id = service.Kind + ":" + service.Name;
                    return new TorrentSearchProvider(id, service.Name, service.Kind switch {
                        "btsearch" => "BTSearch", "torznab" => "Torznab", "torrent-rss" => "Torrent-RSS",
                        "biglybt-json" => "BiglyBT / Vuze", _ => "qBittorrent-Client"
                    },
                        (resolved??service).Url, resolved!=null && ProviderEnabled(id, true)) { BtSearch = service.BtSearch,
                        Origin = service.Prowlarr!=null?"Prowlarr · "+service.Prowlarr.Parent:"My services" };
                })).Concat(AdditionalTorrentProviders(state)).ToArray();
        }
    }

    public TorrentSearchProvider SetTorrentSearchProvider(string id, bool enabled)
    {
        lock (gate)
        {
            var provider = TorrentSearchProviders().FirstOrDefault(item => item.Id == id)
                ?? throw new FormatException(I18n.Diagnostic("Unknown search provider.", "ace040d1e2cf"));
            var previous = state.TorrentSearchPreferences.GetValueOrDefault(id, provider.Enabled);
            bool existed = state.TorrentSearchPreferences.ContainsKey(id);
            state.TorrentSearchPreferences[id] = enabled;
            try { Storage.Save(state); }
            catch
            {
                if (existed) state.TorrentSearchPreferences[id] = previous;
                else state.TorrentSearchPreferences.Remove(id);
                throw;
            }
            return provider with { Enabled = enabled };
        }
    }

    private bool ProviderEnabled(string id, bool defaultValue) => state.TorrentSearchPreferences.GetValueOrDefault(id, defaultValue);

    private Service[] ConfiguredSearchProviders(string? source) => ConfiguredSearchProviders(state, source);

    private static Service[] ConfiguredSearchProviders(State state, string? source)
    {
        bool Enabled(string id, bool defaultValue) => state.TorrentSearchPreferences.GetValueOrDefault(id, defaultValue);
        var configured = state.Services.Where(service => Services.SearchKinds.Contains(service.Kind))
            .Select(service=>ResolveProwlarrIndexer(state,service)).OfType<Service>()
            .Where(service => !IsTorrentService(service.Kind) ||
                Enabled(service.Kind + ":" + service.Name, true)).ToArray();
        return SelectedTorrentCatalog(state, configured).Concat(PublicNzb.Active(state)).Concat(BuiltInSearchProviders.Where(entry => Enabled(entry.Id, entry.Default) &&
                !state.Services.Any(service => service.Name.Equals(entry.Service.Name, StringComparison.OrdinalIgnoreCase)))
            .Select(entry => entry.Service)).Where(service => source is null ||
                service.Name.Equals(source, StringComparison.OrdinalIgnoreCase)).ToArray();
    }

    private async Task<SearchHit[]> SearchBuiltInTorrent(Service service, string term, CancellationToken token)
    {
        await EnsureContainerAppRoute(token);
        string route;
        lock (gate) route = AppWebRoute();
        if(service.Kind=="torrent-wiki" && service.Name.StartsWith("BA · ",StringComparison.Ordinal))
            return await QueryGalleryProvider(service,route,term,token);
        if (service.Kind == "torrent-wiki") return (await SearchQbitWiki(route, service.Url, term, token)).Hits;

        var endpoint = new Uri(service.Url);
        var html = await ReadQbitSearch(endpoint, route, 512 * 1024, token);
        var terms = term.Split((char[]?)null, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return Services.BtSearchLinks(service, endpoint, html).Where(hit =>
            terms.All(value => hit.Title.Contains(value, StringComparison.OrdinalIgnoreCase))).ToArray();
    }

    private string AppWebRoute()
    {
        foreach (var profile in Candidates())
            if (profile is null || IsGopeedRoute(profile)) return profile?.Id ?? DirectRoute;
        throw new IOException(I18n.Diagnostic("The search is waiting for the app VPN or an explicit direct release.", "5dac43ed070d"));
    }
}
