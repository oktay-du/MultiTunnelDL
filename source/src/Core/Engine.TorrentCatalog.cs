namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    private static readonly Lazy<QbitWikiPlugin[]> TorrentPluginIndex = new(DefaultQbitPluginCatalog);

    private static bool IsTorrentService(string kind) =>
        kind is "btsearch" or "qbittorrent" or "torznab" or "torrent-rss" or "biglybt-json";

    private static IEnumerable<TorrentSearchProvider> AdditionalTorrentProviders(State saved)
    {
        foreach(var entry in GalleryProviders(saved))yield return entry;
        bool Active(string id) => saved.TorrentSearchPreferences.GetValueOrDefault(id, false);
        bool client = saved.Services.Any(x => x.Kind == "qbittorrent" &&
            saved.TorrentSearchPreferences.GetValueOrDefault("qbittorrent:" + x.Name, true));
        foreach (var original in TorrentPluginIndex.Value)
        {
            var entry = saved.BundledQbitPluginSources.TryGetValue(original.Id, out var link)
                ? original with { Script = link } : original;
            string id = "catalog:qbit:" + entry.Id;
            var plugin = QbitCatalogPluginId(entry);
            if (plugin is "enabled" or "all" || plugin?.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-')) == true)
                plugin = null;
            var origin = entry.Id.StartsWith("official-", StringComparison.Ordinal)
                ? "qBittorrent · Officially" : "qBittorrent · Community";
            string? need = plugin is null ? "Assign a suitable plugin file in the catalog." :
                !client ? "Set up active qBittorrent service." :
                "Requires the activated plugin \"" + plugin + "“ in qBittorrent.";
            yield return new(id, entry.Name, entry.Public ? "Suchplugin" : "Search plugin · Account", entry.Website, Active(id))
            {
                Origin = origin, Plugin = plugin, Requirement = need + (string.IsNullOrWhiteSpace(entry.Author) ? "" : " · " + entry.Author)
            };
        }
        yield return new("catalog:vuze:archive", "Internet Archive", "Metasuche", "https://archive.org/", Active("catalog:vuze:archive"))
        {
            Origin = "BiglyBT / Vuze", Requirement = "Uses the integrated search. Same goals are summarized."
        };
        yield return new("catalog:utorrent:smart", "Smart Search", "Web template", "https://media.adaware.com/torrentscanner/lp/search.php", Active("catalog:utorrent:smart"))
        {
            Origin = "µTorrent", Requirement = "External service from Adaware. Supports directly linked torrents and magnetic links."
        };
    }

    private static IEnumerable<Service> SelectedTorrentCatalog(State saved, Service[] configured)
    {
        if (!saved.TorrentSearchPreferences.Any(x => x.Value && x.Key.StartsWith("catalog:", StringComparison.Ordinal))) return configured;
        var selected = AdditionalTorrentProviders(saved).Where(p => p.Enabled).ToArray();
        var plugins = selected.Where(p => p.Plugin != null).DistinctBy(p => p.Plugin, StringComparer.OrdinalIgnoreCase).ToArray();
        var result = new List<Service>();
        var names = new HashSet<string>(configured.Select(x => x.Name), StringComparer.OrdinalIgnoreCase);
        foreach (var client in configured)
        {
            if (client.Kind != "qbittorrent" || plugins.Length == 0) { result.Add(client); continue; }
            // Never also request "enabled" when specific plugins are selected.
            foreach (var row in plugins)
            {
                string label = client.Name + " · " + row.Name + " [" + row.Plugin + "]";
                if (names.Add(label)) result.Add(client with { Name = label, BoundPlugin = row.Plugin });
            }
        }
        foreach (var row in selected)
        {
            if(row.Id.StartsWith("catalog:bat:",StringComparison.Ordinal) &&
                row.Format is "JSON search" or "Film and Series ID" && names.Add(row.Name))
                result.Add(new(row.Name,"torrent-wiki",row.Address,"",""));
            if (row.Id == "catalog:vuze:archive" && !saved.TorrentSearchPreferences.GetValueOrDefault("archive", true) &&
                names.Add("BiglyBT · Internet Archive"))
                result.Add(new("BiglyBT · Internet Archive", "torrent-wiki", row.Address, "", ""));
            if (row.Id == "catalog:utorrent:smart" && names.Add("µTorrent · Smart Search"))
                result.Add(new("µTorrent · Smart Search", "btsearch", row.Address, "", row.Address + "?p=bt&q={searchTerms}"));
        }
        return result;
    }
}
