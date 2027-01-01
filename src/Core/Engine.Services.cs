
namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    public static IReadOnlyList<string> ServiceKinds => Services.Kinds;

    public async Task<ImportResult> AddFree()
    {
        var result = new ImportResult(0, 0, []);
        foreach (var source in new[] { "thespeedx-http", "stormsia-socks5", "gfpcom-socks5" })
        {
            try
            {
                var imported = await ImportSource(source);
                result.Errors.AddRange(imported.Errors.Take(3).Select(error => source + " · " + error));
                result = result with { Added = result.Added + imported.Added, Duplicates = result.Duplicates + imported.Duplicates };
            }
            catch (Exception e) when (!lifetime.IsCancellationRequested && e is IOException or HttpRequestException or
                FormatException or OperationCanceledException)
            {
                result.Errors.Add(source + " · " + (e is IOException ? e.Message : "Failure of retrieval."));
            }
        }
        return result;
    }

    public ServiceView[] ListServices()
    {
        lock (gate) return ServiceViews(state);
    }

    internal static ServiceView[] SavedServices() => ServiceViews(Storage.Read());

    private static ServiceView[] ServiceViews(State state) => state.Services.Select(raw =>
    {
        var service=ResolveProwlarrIndexer(state,raw);
        var shown=service??raw;
        return new ServiceView(shown.Name,shown.Kind,shown.Kind=="stremio"?new Uri(shown.Url).GetLeftPart(UriPartial.Authority):
            new UriBuilder(shown.Url){Query=""}.Uri.AbsoluteUri,service?.Secret.Length>0,shown.LocalTheater,shown.Prowlarr?.Parent,shown.DlnaInfo,
            shown.AirPlayPairing!=null,shown.TheaterBinding,shown.AirPlaySap!=null,AirPlayFairPlayBridge.SupportsWrapping(shown.AirPlaySap));
    }).ToArray();

    public ServiceView SaveBiglyBtSearchCookie(string name, string cookie)
    {
        cookie = cookie.Trim();
        if (cookie.Length > 4096 || cookie.Any(character => character is < ' ' or > '~') ||
            cookie.Length != 0 && cookie.Split(';').Any(part => !part.Contains('=') || part.TrimStart().StartsWith('=')))
            throw new FormatException(I18n.Diagnostic("The cookie must be specified as a cookie header in the format name=value.", "90ecaf30267c"));
        lock (gate)
        {
            var service = GetService(name);
            if (service.Kind != "biglybt-json" ||
                System.Text.Json.JsonSerializer.Deserialize<BiglyBtTemplate>(service.Secret, Storage.Json) is not { } template ||
                template.Endpoint("origin-check").Scheme != "https")
                throw new FormatException(I18n.Diagnostic("Select an imported BiglyBT template with an HTTPS endpoint.", "e819721543d2"));
            int index = state.Services.IndexOf(service);
            state.Services[index] = service with
            {
                Secret = System.Text.Json.JsonSerializer.Serialize(template with { Cookie = cookie.Length == 0 ? null : cookie }, Storage.Json)
            };
            try { Storage.Save(state); }
            catch { state.Services[index] = service; throw; }
            return new(service.Name, service.Kind, service.Url, cookie.Length != 0);
        }
    }

    public ServiceView SaveService(string name, string kind, string url, string credential, string username,
        DlnaCapabilitySource? dlnaInfo=null,bool clearDlnaInfo=false,LocalTheaterBinding? theaterBinding=null,bool clearTheaterBinding=false)
    {
        lock(gate)return CommitService(PrepareService(name,kind,url,credential,username,dlnaInfo,clearDlnaInfo,theaterBinding,clearTheaterBinding));
    }

    private Service PrepareService(string name,string kind,string url,string credential,string username,
        DlnaCapabilitySource? dlnaInfo=null,bool clearDlnaInfo=false,LocalTheaterBinding? theaterBinding=null,bool clearTheaterBinding=false)
    {
        name = name.Trim();
        kind = kind.ToLowerInvariant();
        if (name.Length is 0 or > 80 || name.Any(char.IsControl) || !Services.Kinds.Contains(kind))
            throw new FormatException(I18n.Diagnostic("Provide a service name and supported type.", "d778057b5b24"));
        if (kind == "biglybt-json") throw new FormatException(I18n.Diagnostic("Add BiglyBT templates via the file import in search.", "b6e5631b6feb"));
        var named=state.Services.FirstOrDefault(service=>service.Name.Equals(name,StringComparison.OrdinalIgnoreCase));
        if(named!=null)name=named.Name;
        if(named?.Prowlarr!=null)throw new FormatException(I18n.Diagnostic("This indexer uses the stored Prowlarr service. change address and access there.", "f3475c3d7eb3"));
        if(named?.BtSearch!=null)throw new FormatException(I18n.Diagnostic("The tested search template is updated via the BTSearch import.", "4993eb12644b"));
        var existing=named?.Kind==kind?named:null;
        if(existing!=null && string.IsNullOrWhiteSpace(url))url=existing.Url;
        if (kind is "real-debrid" or "alldebrid")
            url = kind == "real-debrid" ? "https://api.real-debrid.com/" : "https://api.alldebrid.com/";
        bool localTheater=false;
        Uri uri;
        if(kind=="dlna")uri=DlnaRenderer.ControlUrl(url);
        else if(kind is "airplay" or "raop"){uri=AirPlayRenderer.Address(url);localTheater=true;}
        else if(kind=="cast")
        {
            uri=CastRenderer.Address(url);
            localTheater=true;
        }
        else if(LocalTheaterTransport.SupportedKind(kind) && LocalTheaterTransport.Address(url,out var privateEndpoint))
        {
            uri=privateEndpoint;localTheater=true;
        }
        else uri=Services.Url(url);
        if (Services.TorrentClient(kind) && !Services.Local(uri))
            throw new FormatException(I18n.Diagnostic("The torrent client requires a local WebUI endpoint at 127.0.0.1 or ::1.", "24a407e75a4e"));
        if (uri.Query.Length > 0 || uri.Fragment.Length > 0 || uri.UserInfo.Length>0)
            throw new FormatException(I18n.Diagnostic("The endpoint address must be specified without parameters. Enter API keys separately.", "81ce569836e8"));
        if(named?.Kind=="prowlarr" && (kind!=named.Kind || uri.AbsoluteUri!=named.Url) && ServiceDependencies(named.Name).Length>0)
            throw new FormatException(I18n.Diagnostic("This Prowlarr service has adopted indexers, and for a new server address, first remove their assignment or add another service.", "72b3e183ff73"));
        if(existing!=null)
        {
            if(credential.Length==0 && existing.Secret.Length>0 && existing.Url!=uri.AbsoluteUri)
                throw new FormatException(I18n.Diagnostic("Re-enter the access for the changed service address.", "47a647402de5"));
            if(credential.Length==0)credential=existing.Secret;
            if(username.Length==0)username=existing.User;
        }
        if(credential.Length>64*1024 || username.Length>512 || credential.Any(char.IsControl) || username.Any(char.IsControl))
            throw new FormatException(I18n.Diagnostic("Check the access data of the service.", "f742cb1375aa"));
        if(kind is ("real-debrid" or "alldebrid") && string.IsNullOrWhiteSpace(credential))
            throw new FormatException(I18n.Diagnostic("An API token is required.", "c5b6cef69ef8"));
        if(kind is ("dlna" or "airplay") && (credential.Length!=0 || username.Length!=0))
            throw new FormatException(I18n.Diagnostic("No access data are provided for this manual home network control end point.", "d5889fc5cf5e"));
        if(kind=="cast"){credential=CastRenderer.Pin(credential);username="";}
        if(kind=="raop"&&(credential.Length>512||username.Length>128||username.Any(ch=>ch>126)))
            throw new FormatException(I18n.Diagnostic("Check the RAOP digest access data.", "4441839db9e8"));
        if(dlnaInfo!=null && clearDlnaInfo || kind!="dlna" && (dlnaInfo!=null || clearDlnaInfo))
            throw new FormatException(I18n.Diagnostic("The format query is part of a DLNA service.", "c06e32c9e1ea"));
        if(kind=="dlna" && !clearDlnaInfo)
        {
            if(dlnaInfo==null && existing?.DlnaInfo!=null)
            {
                if(existing.Url!=uri.AbsoluteUri)
                    throw new FormatException(I18n.Diagnostic("For the changed DLNA address, re-enter or remove the format query.", "0b176905d8f7"));
                dlnaInfo=existing.DlnaInfo;
            }
            if(dlnaInfo!=null)dlnaInfo=DlnaRenderer.CapabilitySource(uri,dlnaInfo);
        }
        if(named?.AirPlayPairing!=null && (kind!=named.Kind || uri.AbsoluteUri!=named.Url))
            throw new FormatException(I18n.Diagnostic("Remove the AirPlay pairing first or create a new service for the other device.", "c73d42a3ca23"));
        if(theaterBinding!=null&&clearTheaterBinding)throw new FormatException(I18n.Diagnostic("Home power adapter either select or remove.", "a94a62716d31"));
        if(!clearTheaterBinding&&theaterBinding==null&&existing?.TheaterBinding!=null)
        {
            if(existing.Url!=uri.AbsoluteUri)throw new FormatException(I18n.Diagnostic("Re-select the home network adapter for the new service address.", "2aa54aa7b9aa"));
            theaterBinding=existing.TheaterBinding;
        }
        bool scopedAirPlay=(kind is "airplay" or "raop")&&AirPlayRenderer.Scoped(uri);
        if(scopedAirPlay&&(kind!="airplay"||theaterBinding==null))
            throw new FormatException(I18n.Diagnostic("Select the specific adapter for a local IPv6 AirPlay address.", "ed27e520099a"));
        if(theaterBinding!=null)
        {
            if(!LocalTheaterTransport.CanBind(kind)||!scopedAirPlay&&!LocalTheaterTransport.Address(uri.AbsoluteUri,out _))
                throw new FormatException(I18n.Diagnostic("Provide a private home theater service address for the selected adapter.", "ed3403bda37f"));
            if(existing?.TheaterBinding!=theaterBinding||existing.Url!=uri.AbsoluteUri)
            {
                var path=LocalTheaterTransport.Link(uri,theaterBinding)!;
                theaterBinding=new(path.View.Address,path.View.Id);
            }
        }
        return new(name,kind,uri.AbsoluteUri,credential,username)
        {LocalTheater=localTheater,DlnaInfo=dlnaInfo,AirPlayPairing=existing?.AirPlayPairing,TheaterBinding=theaterBinding,AirPlaySap=existing?.Url==uri.AbsoluteUri?existing.AirPlaySap:null};
    }

    private ServiceView CommitService(Service service)
    {
        var previous=state.Services.ToArray();
        state.Services.RemoveAll(item=>item.Name.Equals(service.Name,StringComparison.OrdinalIgnoreCase));
        state.Services.Add(service);
        try{Storage.Save(state);}
        catch{state.Services=[..previous];throw;}
        return new(service.Name,service.Kind,service.Kind=="stremio"?new Uri(service.Url).GetLeftPart(UriPartial.Authority):
            service.Url,service.Secret.Length>0,service.LocalTheater,DlnaInfo:service.DlnaInfo,AirPlayPaired:service.AirPlayPairing!=null,TheaterBinding:service.TheaterBinding,AirPlaySapEnabled:service.AirPlaySap!=null,AirPlaySapWrapping:AirPlayFairPlayBridge.SupportsWrapping(service.AirPlaySap));
    }

    public object RemoveService(string name,bool removeDependents=false)
    {
        lock (gate)
        {
            var previous=state.Services.ToArray();
            var children=ServiceDependencies(name);
            if(children.Length>0 && !removeDependents)
                throw new FormatException(I18n.Diagnostic("The service has assigned Prowlarr indexers, and confirms the removal of all affected entries in the service management.", "97f77b98dc4d"));
            var removed = state.Services.RemoveAll(service => service.Name.Equals(name, StringComparison.OrdinalIgnoreCase) ||
                removeDependents && service.Prowlarr?.Parent.Equals(name,StringComparison.OrdinalIgnoreCase)==true);
            try{if(removed>0)Storage.Save(state);}
            catch{state.Services=[..previous];throw;}
            return new { removed };
        }
    }

    public async Task<SearchResults> Search(string query, string? source = null, CancellationToken token = default,
        string? plugin = null, string? category = null, string? network = null)
    {
        if (network is not (null or "usenet" or "torrent")) throw new FormatException(I18n.Diagnostic("Unknown search network.", "bcd0deb46fb2"));
        if (query.Trim().Length is < 1 or > 200) throw new FormatException(I18n.Diagnostic("Search term must be 1 to 200 characters long.", "a95c4b1150ce"));
        Service[] indexers;
        string biglyBtJava;
        lock (gate)
        {
            indexers = ConfiguredSearchProviders(source).Where(SearchAllowed).Where(service => network switch
            {
                "usenet" => service.Kind is "newznab" or PublicNzb.Kind,
                "torrent" => service.Kind is "torznab" or "torrent-rss" or "torrent-directory" or "torrent-wiki" or
                    "qbittorrent" or "biglybt-json" or "btsearch",
                _ => true
            }).ToArray();
            biglyBtJava = state.Settings.BiglyBtJavaPath;
        }
        if (indexers.Length == 0) throw new FormatException(I18n.Diagnostic("No search provider is selected or set up for this search network.", "aa09aa60d968"));
        if ((plugin is not null || category is not (null or "all")) &&
            (indexers.Length != 1 || indexers[0].Kind != "qbittorrent" || source is null))
            throw new FormatException(I18n.Diagnostic("Plugin and category belong to a single qBittorrent search service.", "2f9e5edee1b3"));
        return await RunSearchSources(indexers.Select(service => new SearchOperation(service.Name,
            ct => SearchProvider(service, query, plugin, category, biglyBtJava, ct))), 300, token);
    }

    private bool SearchAllowed(Service service) => service.Kind switch {
        "newznab" or PublicNzb.Kind => AllowsNetworkAction("usenet","search"),
        "torznab" or "torrent-rss" or "torrent-directory" or "torrent-wiki" or "qbittorrent" or "biglybt-json" or "btsearch" =>
            AllowsNetworkAction("torrent","search"),
        _ => true
    };

    private async Task<SearchResults> SearchProvider(Service service, string query, string? plugin, string? category,
        string biglyBtJava, CancellationToken token)
    {
        if(!SearchAllowed(service))throw new IOException(I18n.Diagnostic("Search under network functions blocked.", "ef08e65da7bc"));
        if(service.BoundPlugin is { } selected)
        {
            if(plugin is not null && !string.Equals(plugin,selected,StringComparison.Ordinal))
                throw new FormatException(I18n.Diagnostic("The provider is tied to another search plugin.", "de27f2e49a01"));
            plugin=selected;
        }
        if(service.LocalTheater && AutomationKind(service.Kind) && LocalTheaterTransport.Address(service.Url,out var privateAddress))
        {
            if(offlineFixture)throw new IOException(I18n.Diagnostic("Private media services are turned off in offline mode.", "033964476b3e"));
            RequireNetworkAction("https","fetch");
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(25));
            using var client=LocalTheaterTransport.Open(privateAddress,service.TheaterBinding);
            var hits=await Services.Search(service,client,query,timeout.Token).ConfigureAwait(false);
            lock(gate)
                if(GetService(service.Name)!=service)throw new FormatException(I18n.Diagnostic("The media service has been changed.", "f3954c8d208a"));
            return new SearchResults(hits,[]){Connection=new SearchConnection("local-api","local",privateAddress.IdnHost)};
        }
        var endpoint = Services.Url(service.Url);
        if (service.Kind == "qbittorrent" || Services.Local(endpoint))
        {
            lock (gate)
                if (!CanUseHostForApp || LauncherEnabled)
                    throw new IOException(I18n.Diagnostic("Local indexers and external qBittorrent search plugins are locked for app VPN search.", "f32835ab8ddf"));
        }
        using var external = service.Kind == "qbittorrent"
            ? UnmanagedNetworkOperation("qBittorrent search plugins use their own network connection. Select a built-in search service for the fixed launcher VPN.")
            : null;
        if (service.Kind == "btsearch") return await SearchBt(service, endpoint, query, token);
        if (service.Kind is "torrent-wiki" or "torrent-directory")
            return new(await SearchBuiltInTorrent(service, query, token), []);
        return await WithIndexerLimit(service, endpoint, () => ThroughService(endpoint, async (http, route, ct) =>
        {
            RequireCurrentProwlarrIndexer(service);
            var hits = await Services.Search(service, http, query, ct, plugin, category, biglyBtJava);
            RequireCurrentProwlarrIndexer(service);
            var connection = new SearchConnection(
                service.Kind == "qbittorrent" ? "external-unobserved" : route == "local" ? "local-api" : "native-http",
                route, endpoint.IdnHost);
            return new SearchResults(hits, []) { Connection = connection };
        }, token), token);
    }

    public async Task<TorrentClientPlugin[]> TorrentPlugins(string name, CancellationToken token)
    {
        var service = GetService(name);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        return await Services.TorrentPlugins(service, timeout.Token);
    }

    public async Task<TorrentClientPlugin> InstallDelugePlugin(string name, string path, CancellationToken token)
    {
        using var permission = UnmanagedNetworkOperation("The external client needs its own secure connection.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(40));
        return await Services.InstallDelugePlugin(GetService(name), path, timeout.Token);
    }

    public static Task<QbitPackagePreview> PreviewQbitPythonPackage(string path, string? expectedSha256, CancellationToken token) =>
        QbitPythonPackage.Inspect(path, expectedSha256, token);

    public async Task<QbitPackageImportResult> InstallQbitPythonPackage(string name, string path, CancellationToken token,
        string? expectedSha256 = null)
    {
        using var permission = UnmanagedNetworkOperation("The external qBittorrent client needs its own secure connection.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        using var package = await QbitPythonPackage.Open(path, timeout.Token, expectedSha256);
        return await Services.InstallQbitPackage(GetService(name), package, timeout.Token);
    }

    public async Task<TorrentClientPlugin[]> SetQbitPlugin(string name, string id, bool enabled, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, token);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        return await Services.ConfigureQbitPlugin(GetService(name), id, enabled, timeout.Token);
    }

    public static QbitPluginState[] ReadQbitPluginStates(byte[] data)
    {
        if (data.Length > 64 * 1024) throw new FormatException(I18n.Diagnostic("The plugin status file is larger than 64 KiB.", "747893b5a219"));
        var states = System.Text.Json.JsonSerializer.Deserialize<QbitPluginState[]>(data, new System.Text.Json.JsonSerializerOptions(Storage.Json)
        {
            RespectRequiredConstructorParameters = true,
            UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
        }) ?? [];
        Services.ValidateQbitStates(states);
        return states;
    }

    public async Task<QbitPluginStateResult> ApplyQbitPluginStates(string name, QbitPluginState[] states, CancellationToken token)
    {
        Services.ValidateQbitStates(states);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        return await Services.ConfigureQbitStates(GetService(name), states, timeout.Token);
    }

    public async Task<TorrentClientPlugin[]> SetDelugePlugin(string name, string id, bool enabled, CancellationToken token)
    {
        using var permission = UnmanagedNetworkOperation("The external client needs its own secure connection.");
        var service = GetService(name);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, token);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        return await Services.ConfigureDelugePlugin(service, id, enabled, timeout.Token);
    }

    public async Task<ServiceView[]> ImportBiglyBtTemplates(string file, CancellationToken token)
    {
        await using var input = File.OpenRead(file);
        string java;
        lock (gate) java = state.Settings.BiglyBtJavaPath;
        var bytes = await Torrent.ReadBounded(input, 256 * 1024, token);
        var templates = string.IsNullOrEmpty(java) ? BiglyBtTemplate.Read(bytes) : await BiglyBtTemplate.ReadWithJava(bytes, java, token);
        lock (gate)
        {
            token.ThrowIfCancellationRequested();
            if (!string.Equals(java, state.Settings.BiglyBtJavaPath, StringComparison.Ordinal))
                throw new IOException(I18n.Diagnostic("Java RegEx setting changed when imported.", "9e39a4e2bcd5"));
            return CommitBiglyBtTemplates(templates);
        }
    }

    public async Task<string> SaveBiglyBtJavaPath(string? path, CancellationToken token = default)
    {
        var java = BiglyBtJavaRegex.ValidatePath(path);
        if (java.Length > 0) await BiglyBtJavaRegex.Groups(java, ["(a)"], token);
        lock (gate)
        {
            token.ThrowIfCancellationRequested();
            var previous = state.Settings.BiglyBtJavaPath;
            state.Settings.BiglyBtJavaPath = java;
            try { Storage.Save(state); }
            catch { state.Settings.BiglyBtJavaPath = previous; throw; }
        }
        return java;
    }

    private static (string Key, string? Hash) SearchIdentity(SearchHit hit)
    {
        if (hit.OpenNapPeer is { } peer) return ($"opennap|{peer.Server}|{peer.Hash}|{peer.Size}", peer.Hash);
        if (hit.WinMxPeer is { } wpn) return (wpn.GroupKey, wpn.GroupableHash);
        if (hit.Kind == "metadata")
        {
            if (hit.MediaIdentity is { Imdb: { } imdb } identity) return ($"metadata:{identity.Kind}:imdb:{imdb}", null);
            if (hit.MediaIdentity is { Tmdb: long tmdb } media) return ($"metadata:{media.Kind}:tmdb:{tmdb}", null);
            if(hit.Link.StartsWith("musicbrainz:",StringComparison.Ordinal) || hit.Link.StartsWith("book:",StringComparison.Ordinal) ||
                hit.Link.StartsWith("tvdb:",StringComparison.Ordinal))return ("metadata:"+hit.Link,null);
            return ($"metadata:{hit.Source}|{hit.Title}", null);
        }
        if (hit.Kind == "torrent" && hit.Link.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                bool i2p = Torrent.IsI2pMagnet(hit.Link);
                if (i2p)
                {
                    try
                    {
                        var id = Torrent.I2pMagnetId(hit.Link);
                        return ("i2p-bt:" + id, id);
                    }
                    catch (FormatException) { return ("i2p-bt|" + hit.Link, null); }
                }
                var hash = Torrent.MagnetId(hit.Link);
                return ("bt:" + hash, hash);
            }
            catch (FormatException) { }
        }
        if (hit.Kind == "torrent" && DataHash(hit.InfoHash, 40, 64))
        {
            var hash = hit.InfoHash!.ToLowerInvariant();
            return ("bt:" + hash, hash);
        }
        if (hit.Kind == "ed2k" && hit.Bytes is long size && DataHash(hit.InfoHash, 32))
        {
            var hash = hit.InfoHash!.ToLowerInvariant();
            return ($"ed2k:{hash}:{size}", hash);
        }
        if (hit.Kind is "gnutella" or "ares" && hit.Bytes is long length && DataHash(hit.InfoHash, 40))
        {
            var hash = hit.InfoHash!.ToLowerInvariant();
            return ($"{hit.Kind}:{hash}:{length}", hash);
        }
        if (hit.Kind == "fasttrack")
        {
            var file = FastTrackSource.Parse(hit.Link);
            return (file.Key, file.Hash);
        }
        return (hit.Kind + "|" + hit.Link, null);

        static bool DataHash(string? value, int length, int alternate = 0) =>
            value is { Length: > 0 } && (value.Length == length || value.Length == alternate) && value.All(char.IsAsciiHexDigit);
    }

    public object AddVia(string profileId, IEnumerable<string> links)
    {
        lock (gate)
            if (!state.Profiles.Any(profile => profile.Id == profileId))
                throw new FormatException(I18n.Diagnostic("Unknown connection ID.", "ce4844c3f1b8"));
        return Enqueue(links, profileId);
    }

    public async Task<object> AddSearchHit(string kind, string link, string source, CancellationToken token = default,
        bool queueNativeNzb = true)
    {
        link = AutomationSearchLinks.Resolve(link, source, kind);
        if (kind == "fasttrack") return await QueueFastTrack(link, token, source);
        if (kind is "gnutella" or "ed2k")
        {
            if (ParseDownloadLink(link).Kind != kind) throw new FormatException(I18n.Diagnostic("The hit type does not match the file link.", "44242604f6e0"));
            return Enqueue([link], null, searchSource: source);
        }
        if (kind is not ("torrent" or "nzb" or "http")) throw new FormatException(I18n.Diagnostic("The hit is not a download.", "90b0ecc3c9ae"));
        var service = GetService(source);
        if (!Services.SearchKinds.Contains(service.Kind)) throw new FormatException("Service is not a search provider.");
        if (link.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
            return Enqueue([link], null, "torrent", searchSource: service.Name);
        var uri = WebUrl(link);
        if (!Services.Local(uri)) return Enqueue([link], null, kind, searchSource: service.Name);
        RequireLocalSource(uri, service);
        if (kind is not ("torrent" or "nzb"))
            throw new FormatException(I18n.Diagnostic("Local search results must be a torrent or NZB file.", "bcd9fdf59a6a"));
        if (kind == "nzb")
        {
            var (data, metadata) = await AcquireLinkedNzb(uri, service.Name, token);
            var fileName = Usenet.UncompressedName(Path.GetFileName(uri.AbsolutePath));
            if (queueNativeNzb || UsenetStatus().Configured)
                return QueueNativeNzb(data, fileName, service.Name, metadata: metadata);
            Services.CheckNzb(data);
            var output = GetSettings().Folder;
            Directory.CreateDirectory(output);
            var name = SanitizeFileName(Path.GetFileNameWithoutExtension(fileName)) + ".nzb";
            var staging = Path.Combine(output, ".dna-" + Guid.NewGuid().ToString("N")[..12] + ".part");
            try
            {
                await File.WriteAllBytesAsync(staging, data, token);
                return new { file = Finish(staging, output, name) };
            }
            finally { DeletePartial(staging); }
        }
        var torrent = await ThroughService(uri, (http, _, ct) => Services.Get(http, uri, ct), token);
        var draft = PrepareMetadata(torrent, Torrent.Validate(torrent) + ".torrent", torrent: true);
        lock (gate)
        {
            var job = draft.Job with
            {
                SearchSource = service.Name,
                Status = draft.Kind == I2pTorrentKind ? "Paused" : "Waiting"
            };
            if (state.Jobs.Any(existing => JobInputKey(existing) == draft.Key))
            {
                SaveTorrentAwareIntake([], [job]);
                return new { duplicates = 1 };
            }
            SaveTorrentAwareIntake([job], [job]);
            return new { added = job.Id };
        }
    }

    public async Task<object> NzbLink(string client, string link, string? source, CancellationToken token = default)
    {
        var target = NzbClient(client);
        var (data, name, metadata) = await ReadLinkedNzb(link, source, token);
        return target.Length == 0 ? QueueNativeNzb(data, name, source, metadata: metadata) :
            await SendNzb(target, data, name, token, source, metadata);
    }

    private async Task<(byte[] Data, string Name, NzbMetadataAcquisition Metadata)> ReadLinkedNzb(string link, string? source,
        CancellationToken token)
    {
        var uri = WebUrl(AutomationSearchLinks.Resolve(link, source, "nzb"));
        if (Services.Local(uri)) RequireLocalSource(uri, GetService(source ?? ""));
        var (data, metadata) = await AcquireLinkedNzb(uri, source ?? "NZB-URL", token);
        return (data, Usenet.UncompressedName(Path.GetFileName(uri.AbsolutePath)), metadata);
    }

    private async Task<(byte[] Data, NzbMetadataAcquisition Metadata)> AcquireLinkedNzb(Uri uri, string source, CancellationToken token,
        Action<Profile?, string>? captureConfiguration = null)
    {
        DownloadTransportHop[] opened = [];
        string? responseHost = null;
        try
        {
            var (data, route, acquiredAt) = await ThroughService(uri, async (http, selectedRoute, ct) =>
                (await ReadNzb(http, uri, ct, responseAddress: address => responseHost = address.IdnHost),
                 selectedRoute, DateTimeOffset.UtcNow), token, openedPath: path => opened = [.. path],
                captureConfiguration: captureConfiguration);
            token.ThrowIfCancellationRequested();
            return (data, new(source, uri.IdnHost, route, NzbHandoffRouteName(route), acquiredAt)
            {
                OpenedPath = opened,
                ResponseHost = string.Equals(responseHost, uri.IdnHost, StringComparison.OrdinalIgnoreCase) ? null : responseHost
            });
        }
        catch (OperationCanceledException error) when (Services.Local(uri) && !token.IsCancellationRequested &&
            !lifetime.IsCancellationRequested)
        {
            throw new NzbMetadataTimeoutException(responseHost is not null, error);
        }
    }

    public async Task<object> NzbFile(string client, string file, CancellationToken token = default)
    {
        await using var stream = File.OpenRead(file);
        var data = await Usenet.ReadNzbPayload(stream, token);
        var name = Usenet.UncompressedName(Path.GetFileName(file));
        var target = NzbClient(client);
        return target.Length == 0 ? QueueNativeNzb(data, name) : await SendNzb(target, data, name, token);
    }

    private async Task<object> SendNzb(string name, byte[] data, string filename, CancellationToken token, string? searchSource = null,
        NzbMetadataAcquisition? metadata = null)
    {
        var service = BridgeTarget(name) ?? GetService(name);
        if (service.Kind is not ("sabnzbd" or "nzbget")) throw new FormatException(I18n.Diagnostic("Select SABnzbd or NCBGet as the destination.", "420ed1a424f8"));
        Services.CheckNzb(data);
        var file = Services.NzbFileName(filename);
        if (UseNzbBridge(service))
            return await SendBridgedNzb(service, data, file, searchSource, token, null, null, metadata);
        using var external = UnmanagedNetworkOperation("Launcher VPN cannot secure external NCB clients.");
        if (service.Kind == "nzbget") return await SendTrackedNzbGet(service, data, file, searchSource, token, metadata: metadata);
        return await SendTrackedSabNzb(service, data, file, searchSource, token, metadata: metadata);
    }

    public Task<object> Debrid(string name, string link, CancellationToken token = default)
    {
        var service = GetService(name);
        if (service.Kind is not ("real-debrid" or "alldebrid")) throw new FormatException(I18n.Diagnostic("Choose a Debrid service.", "a6782dc81cd2"));
        var target = WebUrl(link);
        if (IsOnion(target.IdnHost) || Services.Local(target)) throw new FormatException(I18n.Diagnostic("Debrid expects a public hoster link.", "b6648db08ccc"));
        return ThroughService<object>(Services.Url(service.Url), async (http, route, ct) =>
        {
            var resolved = await Services.Unrestrict(service, http, target.AbsoluteUri, ct);
            return Enqueue([resolved], route, "http");
        }, token);
    }

    public async Task<object> TorrentHandoff(string name, string link, CancellationToken token = default, bool paused = false)
    {
        using var external = UnmanagedNetworkOperation("The launcher VPN cannot secure an external torrent client.");
        var service = GetService(name);
        if (!Services.TorrentClient(service.Kind)) throw new FormatException(I18n.Diagnostic("Select a local qBittorrent or Deluge client.", "4cadea211d98"));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, token);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        return service.Kind == "deluge" ? await Services.SubmitDelugeMagnet(service, link, paused, timeout.Token) :
            await Services.SubmitTorrent(service, link, timeout.Token, paused);
    }

    private Service GetService(string name)
    {
        lock (gate)
        {
            var service=state.Services.Concat(PublicNzb.Active(state)).Concat(BuiltInSearchProviders.Select(entry => entry.Service))
                .FirstOrDefault(service => service.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                ?? throw new FormatException(I18n.Diagnostic("Unknown service name.", "b077e13cb8e0"));
            return ResolveProwlarrIndexer(state,service)??throw new FormatException(I18n.Diagnostic("The associated Prowlarr service is not available.", "cd00666a0584"));
        }
    }

    private static void RequireLocalSource(Uri link, Service service)
    {
        var uri = Services.Url(service.Url);
        if (!Services.Local(uri) || uri.Authority != link.Authority || uri.Scheme != link.Scheme ||
            !Services.SearchKinds.Contains(service.Kind))
            throw new FormatException(I18n.Diagnostic("The local file must come from the configured search service.", "0b2a51c94386"));
    }

    private async Task<T> ThroughService<T>(Uri endpoint, Func<HttpClient, string, CancellationToken, Task<T>> action,
        CancellationToken token, string? requiredRoute = null, TimeSpan? timeLimit = null, bool jobRoute = false, Action<string>? routeKey = null,
        Action<DownloadTransportHop[]>? openedPath = null, Action<Profile?, string>? captureConfiguration = null,
        NzbFeedRecord? newsFeed = null, Func<Transport,CancellationToken,Task<T>>? protectedOperation=null)
    {
        if(protectedOperation!=null && (Services.Local(endpoint) || string.IsNullOrWhiteSpace(requiredRoute) || requiredRoute==DirectRoute))
            throw new IOException(I18n.Diagnostic("Service requires a permanent protected tunnel.", "0411b8e35a37"));
        if(newsFeed!=null && (!jobRoute || requiredRoute!=newsFeed.Route || Services.Local(endpoint)))
            throw new IOException(I18n.Diagnostic("The NZB feed requires the stored Usenet connection.", "666a04de1996"));
        if (Services.Local(endpoint))
        {
            using var localAccess = UnmanagedNetworkOperation("Local external services are locked in Launcher mode, and use an indexer that can be accessed via the tunnel.");
            using var localTimeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, token);
            localTimeout.CancelAfter(timeLimit ?? TimeSpan.FromSeconds(25));
            using var local = Transport.OpenLoopbackService(endpoint, loopbackFixtureConnect);
            routeKey?.Invoke("local");
            captureConfiguration?.Invoke(null, "local");
            openedPath?.Invoke([new("local", null, "Local service", "loopback")]);
            return await action(local, "local", localTimeout.Token);
        }

        if (loopbackFixtureConnect is not null)
            throw new InvalidOperationException(I18n.Diagnostic("The HTTP test stream supports only local services.", "8014a24e9025"));
        if (!jobRoute) await AwaitLauncherReadiness(token);

        Lease lease;
        string leaseKey;
        string route;
        CancellationTokenSource timeout;
        lock (gate)
        {
            var profiles = (jobRoute ? DownloadCandidates(includeNewsLauncher:newsFeed!=null) : Candidates()).Where(profile => (requiredRoute is null || (profile?.Id ?? "direct") == requiredRoute) &&
                (IsOnion(endpoint.IdnHost) ? profile?.Type == "tor" : profile?.Type != "tor")).ToArray();
            if (profiles.Length == 0) throw new IOException(I18n.Diagnostic("The service is waiting for a permitted connection.", "a341b42fb337"));
            var profile = profiles.FirstOrDefault(profile => profile is not null);
            if(newsFeed!=null)CheckFeedConnection(newsFeed,profile);
            route = profile?.Id ?? "direct";
            var core = CoreFor(profile);
            leaseKey = TransportKey(profile, core);
            captureConfiguration?.Invoke(profile, leaseKey);
            lease = Borrow(leaseKey, profile, core);
            timeout = profile is null ? CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, token, directPermission.Token)
                : CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, token);
        }
        try
        {
            using (timeout)
            {
                timeout.CancelAfter(timeLimit ?? TimeSpan.FromSeconds(25));
                routeKey?.Invoke(leaseKey);
                var transport = await lease.Transport.WaitAsync(timeout.Token);
                openedPath?.Invoke(transport.OpenedPath);
                if(protectedOperation!=null)
                {
                    if(route!=requiredRoute || !transport.HasProtectedPeerTransport)
                        throw new IOException(I18n.Diagnostic("The selected service requires a protected TCP route.", "a64ab9c06df3"));
                    return await protectedOperation(transport,timeout.Token);
                }
                return await action(transport.Client, route, timeout.Token);
            }
        }
        finally { Return(leaseKey, lease); }
    }

    private async Task<string> SaveNzb(HttpClient http, string link, string staging, Action<long, long?> progress, CancellationToken token, DownloadPacer pacer)
    {
        var uri = WebUrl(link);
        var data = await ReadNzb(http, uri, token, progress, pacer);
        Services.CheckNzb(data);
        await File.WriteAllBytesAsync(staging, data, token);
        return SanitizeFileName(Path.GetFileNameWithoutExtension(Usenet.UncompressedName(uri.AbsolutePath))) + ".nzb";
    }

    internal async Task<byte[]> ReadNzb(HttpClient http, Uri uri, CancellationToken token, Action<long, long?>? progress = null,
        DownloadPacer? pacer = null, Action<Uri>? responseAddress = null)
    {
        pacer ??= downloadPacer;
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(token);
        var timeout = TimeSpan.FromSeconds(45);
        idle.CancelAfter(timeout);
        using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, idle.Token);
        response.EnsureSuccessStatusCode();
        long? length = response.Content.Headers.ContentLength;
        if (length > Usenet.MaxNzb) throw new IOException(Usenet.NzbSizeError);
        responseAddress?.Invoke(response.RequestMessage?.RequestUri ?? uri);
        await using var source = await response.Content.ReadAsStreamAsync(idle.Token);
        using var destination = new MemoryStream();
        var buffer = new byte[32768];
        while (true)
        {
            idle.CancelAfter(timeout);
            int bytes = await source.ReadAsync(buffer.AsMemory(0, pacer.ReadSize(buffer.Length)), idle.Token);
            idle.CancelAfter(Timeout.InfiniteTimeSpan);
            if (bytes == 0) break;
            if (destination.Length + bytes > Usenet.MaxNzb) throw new IOException(Usenet.NzbSizeError);
            await pacer.Pace(bytes, token);
            destination.Write(buffer, 0, bytes);
            progress?.Invoke(destination.Length, length);
        }
        return await Usenet.DecodeNzb(destination.ToArray(), token);
    }
}
