using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record SourceEdition(string Id, int App, string Role, string Source, string Version, string Date,
    long Bytes, string FileHash, string ContentHash, string[] Values, string? ETag = null, string? LastSuccess = null);
public sealed record SourceChoice(string Address, int Lists, int AvailableIn, bool Usable);
public sealed record SourceComparison(int Lists, int Total, int Distinct, int IdenticalLists, SourceChoice[] Entries);

/// <summary>Local values, separate from public application resources. Loading is read-only and never resolves a host.</summary>
public sealed class LocalSourceLibrary
{
    public const string FileName = "Quellen-v1.json";
    public static readonly string[] NativeRoles = ["eD2k-Server","Kad · Contact","Tracker","Mainline DHT",
        "Azureus DHT","Ares · Supernode","Tracker · Listenverweis",Engine.WinMxCacheRole,
        Engine.AresDhtRole,"Plugin · URL-Literal","Source","Set host"];
    public static bool IsHostList(string role) => role is "Plugin · URL-Literal" or "Source" or "Set host";
    public SourceEdition[] Editions { get; }
    private LocalSourceLibrary(SourceEdition[] lists) => Editions = lists;

    public static async Task<LocalSourceLibrary> Open(CancellationToken token = default)
    {
        var path = Path.Combine(Storage.Root,FileName);
        if (!File.Exists(path)) return new([]);
        return Parse(await Engine.ReadLocalSourceBytes(path,token,4*1024*1024).ConfigureAwait(false));
    }

    internal static LocalSourceLibrary Parse(byte[] data)
    {
        SourceEdition[]? lists;
        try { lists = JsonSerializer.Deserialize<SourceEdition[]>(data,new JsonSerializerOptions { MaxDepth = 8 }); }
        catch (JsonException) { throw new FormatException(I18n.Diagnostic("Invalid local source library.", "3626bb5d9e39")); }
        if (lists == null || lists.Length > 4096) throw new FormatException(I18n.Diagnostic("Invalid number of lists.", "d6493788866a"));
        var ids = new HashSet<string>();
        var apps = AppReferenceCatalog.Find().Select(a => a.Id).ToHashSet();
        int total = 0;
        static bool Valid(string? value,int size) => value is { Length: > 0 } && value.Length <= size && !value.Any(char.IsControl);
        static bool Hex(string? value,int size) => value != null && value.Length == size && value.All(char.IsAsciiHexDigit);
        foreach (var e in lists)
        {
            if (e == null || !Hex(e.Id,20) || !ids.Add(e.Id) || !apps.Contains(e.App) || !Valid(e.Role,80) ||
                !Valid(e.Source,1024) || !Valid(e.Version,80) || e.Date == null || (e.Date != "" && !Valid(e.Date,64)) ||
                (e.ETag is { Length: > 0 } && !ValidETag(e.ETag)) ||
                (e.LastSuccess is { Length: > 0 } && !Valid(e.LastSuccess,64)) ||
                e.Bytes < 0 || !Hex(e.ContentHash,64) || (e.FileHash != "" && !Hex(e.FileHash,64)) ||
                e.Values == null || (total += e.Values.Length) > 60000 || e.Values.Any(v => !Valid(v,2048)) ||
                e.Values.Distinct(StringComparer.Ordinal).Count() != e.Values.Length ||
                Hash(string.Join("\n", e.Values)) != e.ContentHash ||
                Hash($"{e.App}|{e.Role}|{e.Source}|{e.ContentHash}")[..20] != e.Id)
                throw new FormatException(I18n.Diagnostic("List or content checksum invalid. Nothing has been adopted.", "a74818f5af3d"));
        }
        return new(lists);
    }

    internal static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    internal static bool ValidETag(string? value) => value is { Length: > 0 and <= 256 } && !value.Any(char.IsControl);

    public SourceComparison Compare(string[] ids)
    {
        var wanted = ids.ToHashSet(StringComparer.Ordinal);
        var lists = Editions.Where(e => wanted.Contains(e.Id)).ToArray();
        if (lists.Length == 0 || lists.Length != ids.Length || lists.Any(e => e.Role != lists[0].Role))
            throw new FormatException(I18n.Diagnostic("Select one or more different lists of the same type.", "9fd5b198db2e"));
        string role = lists[0].Role;
        var inventory = Editions.Where(e => e.Role == role).SelectMany(e => e.Values)
            .CountBy(v => v,StringComparer.Ordinal).ToDictionary(k => k.Key,k => k.Value,StringComparer.Ordinal);
        var included = lists.SelectMany(e => e.Values).CountBy(v => v,StringComparer.Ordinal)
            .Select(x => new SourceChoice(x.Key,x.Value,inventory[x.Key],CanApply(role,x.Key)))
            .OrderByDescending(x => x.Usable).ThenByDescending(x => x.Lists).ThenBy(x => x.Address,StringComparer.Ordinal).ToArray();
        return new(lists.Length,lists.Sum(x => x.Values.Length),included.Length,
            lists.Length - lists.Select(x => x.ContentHash).Distinct().Count(),included);
    }

    public static int Limit(string role) => role switch
    {
        "eD2k-Server" or "Kad · Contact" => 16, "Tracker" => 3000, "Mainline DHT" => 32,
        "Azureus DHT" or "Ares · Supernode" => 1,
        "Tracker · Listenverweis" => 16,
        Engine.WinMxCacheRole => 64,
        Engine.AresDhtRole => AresDht.MaxSaved,
        _ when IsHostList(role) => 128,
        _ => 0
    };

    internal static bool CanApply(string role,string value)
    {
        if (role == Engine.WinMxCacheRole) return WinMxPeerCache.ValidName(value);
        if (IsHostList(role))
            return !value.Contains('…') && Uri.TryCreate(value,UriKind.Absolute,out var source) &&
                source.Query=="" && source.Fragment=="" && source.UserInfo=="" && Engine.PublicPluginUrl(source) &&
                source.IdnHost.Contains('.') && Uri.CheckHostName(source.IdnHost)==UriHostNameType.Dns;
        if (role == "Tracker") return !value.Contains('…') && Engine.TrackerFromText(value) != null;
        if (role == "Tracker · Listenverweis")
            return !value.Contains('…') && Uri.TryCreate(value,UriKind.Absolute,out var url) &&
                url.Query == "" && url.Fragment == "" && Engine.PublicPluginUrl(url) &&
                url.AbsolutePath.EndsWith(".txt", StringComparison.OrdinalIgnoreCase);
        if (Limit(role) == 0 || !IPEndPoint.TryParse(value,out var ep) ||
            ep.ToString() != value || ep.AddressFamily != AddressFamily.InterNetwork || ep.Port is 0 or 53 ||
            !Engine.IsPublicTrackerAddress(ep.Address)) return false;
        return role is not ("Ares · Supernode" or Engine.AresDhtRole) || Gnutella.PublicPeer(ep.Address,ep.Port);
    }

    public string[] Select(string role,string[] ids,string[] selected)
    {
        var review = Compare(ids);
        var allowed = review.Entries.Where(e => e.Usable).Select(e => e.Address).ToHashSet(StringComparer.Ordinal);
        if (!Editions.Any(e => e.Id == ids[0] && e.Role == role) || selected.Length < 1 || selected.Length > Limit(role) ||
            !selected.All(allowed.Remove))
            throw new FormatException(I18n.Diagnostic("Invalid or duplicate selection. Select only usable entries up to the specified limit.", "e7b288e8d88c"));
        if (IsHostList(role)) return selected.Select(v=>new Uri(v).IdnHost).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return role == "Tracker" ? selected.Select(v => Engine.TrackerFromText(v)!).Distinct(StringComparer.Ordinal).ToArray() : selected.ToArray();
    }
}

public sealed partial class Engine
{
    public void ClearLocalDhtSources(bool mainline)
    {
        lock (gate)
        {
            var s = state.Settings;
            var old = (s.LocalMainlineSeeds,s.LocalAzureusNode);
            if (mainline) s.LocalMainlineSeeds = "";
            else s.LocalAzureusNode = "";
            try { Storage.Save(state); }
            catch { (s.LocalMainlineSeeds,s.LocalAzureusNode) = old; throw; }
        }
    }

    internal static Dictionary<string,int> AddedHostRules(Dictionary<string,int> current,string[] domains,int cap)
    {
        if(cap is <1 or >32) throw new FormatException(I18n.Diagnostic("Please select 1 to 32 downloads per host.", "b3ee484df8fc"));
        var changed=new Dictionary<string,int>(current,StringComparer.OrdinalIgnoreCase);
        foreach(var domain in domains)
        {
            if(Uri.CheckHostName(domain)!=UriHostNameType.Dns || !domain.Contains('.'))
                throw new FormatException(I18n.Diagnostic("Invalid domain for host rule.", "66ef3552a9ff"));
            changed.TryAdd(domain,cap);
        }
        return changed;
    }

    public string ApplyLocalSources(LocalSourceLibrary library,string role,string[] ids,string[] values,int hostLimit=0)
    {
        var selected = library.Select(role,ids,values);
        if (role is WinMxCacheRole or AresDhtRole) return SaveDiscoverySeeds(role,selected);
        if (role == "Tracker")
            return $"{KeepLocalTrackerCandidates(selected)} new trackers in the manual list.";
        if (role == "Tracker · Listenverweis")
        {
            lock(gate)
            {
                var feeds=state.TorrentTrackerSources;
                var existing=feeds.Select(s=>s.Address).ToHashSet(StringComparer.Ordinal);
                var additions=selected.Select(v=>Services.Url(v).AbsoluteUri).Where(existing.Add)
                    .Select(uri=>new TorrentTrackerSource(Guid.NewGuid().ToString("N")[..12],uri,null,false,[])).ToArray();
                if(additions.Length==0) return "All the list addresses were already stored.";
                if(feeds.Count+additions.Length>16)
                    throw new FormatException($"Still {Math.Max(0,16-feeds.Count)} {I18n.Diagnostic("Places for new tracker lists. Nothing changed.", "55634c5f9bba")}");
                feeds.AddRange(additions);
                try { Storage.Save(state); }
                catch { feeds.RemoveRange(feeds.Count-additions.Length,additions.Length);throw; }
                return $"{additions.Length} new tracker lists are stored without automatic retrieval; existing sources remain unchanged.";
            }
        }
        lock (gate)
        {
            if (LocalSourceLibrary.IsHostList(role))
            {
                var previous=state.Settings.HostLimits;
                var updated=AddedHostRules(previous,selected,hostLimit);
                if(updated.Count==previous.Count)return "All selected domains already have their own limits.";
                state.Settings.HostLimits=updated;
                try { Storage.Save(state); }
                catch { state.Settings.HostLimits=previous;throw; }
                return $"{updated.Count-previous.Count} new host rules. Edit in Settings → Downloads.";
            }
            if (role == "Ares · Supernode")
            {
                SetAresSettings(state.Settings.Ares?.Enabled ?? false,selected.Single());
                return "Supernode is stored. Ares' activation state is maintained.";
            }
            var entries = string.Join("\n",selected);
            if (role is "eD2k-Server" or "Kad · Contact") _ = Ed2kDiscovery.Endpoints(entries,role);
            var s = state.Settings;
            var old = (s.Ed2kServers,s.Ed2kKadNodes,s.LocalMainlineSeeds,s.LocalAzureusNode);
            switch (role)
            {
                case "eD2k-Server": s.Ed2kServers = entries; break;
                case "Kad · Contact": s.Ed2kKadNodes = entries; break;
                case "Mainline DHT": s.LocalMainlineSeeds = entries; break;
                case "Azureus DHT": s.LocalAzureusNode = entries; break;
                default: throw new FormatException(I18n.Diagnostic("For this list, a suitable protocol adapter is missing.", "4114c7f9e7c8"));
            }
            try { Storage.Save(state); }
            catch { (s.Ed2kServers,s.Ed2kKadNodes,s.LocalMainlineSeeds,s.LocalAzureusNode) = old; throw; }
        }
        return $"{selected.Length} Objectives for: {role} No connection attempt.";
    }

    internal static Torrent.DhtNode[] WithMainlineSeeds(Torrent.DhtNode[] recent, string? seeds)
    {
        if (string.IsNullOrWhiteSpace(seeds)) return recent;
        var fromLists = seeds.Split('\n').Take(32).Where(v => LocalSourceLibrary.CanApply("Mainline DHT",v))
            .Select(IPEndPoint.Parse).Select(p => new Torrent.DhtNode(p.Address.ToString(),p.Port));
        return recent.Concat(fromLists).DistinctBy(p => (p.Host,p.Port)).ToArray();
    }
}



/// <summary>Erweiterungsmethoden und Hilfsfunktionen für SourceEdition.</summary>
public static class SourceEditionEx
{
    /// <summary>Prüft, ob dieser SourceEdition-Eintrag einen gültigen LastSuccess-Wert hat.</summary>
    public static bool HasValidLastSuccess(this SourceEdition edition) =>
        !string.IsNullOrEmpty(edition.LastSuccess) && edition.LastSuccess.Length <= 64 && !edition.LastSuccess.Any(char.IsControl);

    /// <summary>Gibt den LastSuccess-Wert als formatierten Timestamp zurück.</summary>
    public static string GetLastSuccessDisplay(this SourceEdition edition) =>
        edition.HasValidLastSuccess() ? edition.LastSuccess! : "N/A";

    /// <summary>Vergleich zwei SourceEdition-Einträge auf Gleichheit (außer LastSuccess).</summary>
    public static bool EqualsExceptLastSuccess(this SourceEdition a, SourceEdition b) =>
        a.Id == b.Id && a.App == b.App && a.Role == b.Role && a.Source == b.Source &&
        a.Version == b.Version && a.ETag == b.ETag && a.Bytes == b.Bytes &&
        a.FileHash == b.FileHash && a.ContentHash == b.ContentHash &&
        a.Values.SequenceEqual(b.Values, StringComparer.Ordinal);

    /// <summary>Zählt, wie viele SourceEdition-Einträge denselben LastSuccess-Wert haben.</summary>
    public static int CountWithSameLastSuccess(this SourceEdition[] editions, string targetLastSuccess) =>
        editions?.Count(e => e.HasValidLastSuccess() && e.LastSuccess == targetLastSuccess) ?? 0;

    /// <summary>Filtere SourceEdition-Einträge nach gültigem LastSuccess.</summary>
    public static SourceEdition[] FilterByValidLastSuccess(this SourceEdition[] editions) =>
        editions?.Where(e => e.HasValidLastSuccess()).ToArray() ?? Array.Empty<SourceEdition>();
}
