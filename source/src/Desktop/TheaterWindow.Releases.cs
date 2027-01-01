using MultiTunnelDL.Core;
using System.Text.RegularExpressions;
using System.Globalization;

internal sealed partial class TheaterWindow
{
    private readonly Dictionary<string,SearchHit> found=new(StringComparer.Ordinal);
    private readonly Dictionary<string,string> linked=new(StringComparer.Ordinal);
    private readonly Dictionary<string,byte[]> coverCache=[];
    private readonly HashSet<string> excludedCatalogSources=new(StringComparer.OrdinalIgnoreCase);
    private Button catalogSources=null!;
    private readonly ComboBox inventory=Picker(I18n.Get("Collection", "d18619c0e1f7"),150,I18n.Get("All entries", "d5a9ae17c387"),I18n.Get("Own titles", "d29a266b4369"),I18n.Get("Search results", "275e2cb46bd9"));
    private int searchSeq;
    private static Regex Tail=>TheaterRelease.Tail;
    private static string ReleaseName(Entry entry)=>entry.Hit?.Title??(entry.Ready?Path.GetFileName(entry.Job.File):
        entry.Broadcast!=null?entry.Title:Engine.TaskName(entry.Job));
    private sealed record Edition(Entry Item,string Family,string Name,string Version,string VersionKey,string Audio,string Network,string Source);
    private static string NetworkName(string kind)=>kind switch{
        "torrent" or "torrent-i2p"=>"BitTorrent","usenet" or "nzb"=>"Usenet · NZB","hls" or "dash"=>"Stream · "+kind.ToUpperInvariant(),
        "tv"=>"Live-TV","ed2k"=>"eMule / Kad","gnutella"=>"Gnutella","opennap"=>"OpenNap","winmx-wpn"=>"WinMX",
        "ares"=>"Ares Galaxy","fasttrack"=>"FastTrack","metadata"=>"Titelinformationen",TheaterCatalog.LocalKind=>I18n.Get("Local", "f69c25b51b80"),_=>kind.ToUpperInvariant()};
    private static Edition Release(Entry entry)
    {
        string name=ReleaseName(entry);
        var release=TheaterRelease.Describe(name,entry.Title,entry.Section,entry.Kind,entry.Format,entry.Card.ProductVersion);
        return new(entry,release.Family,name,release.Version,release.VersionKey,release.Audio,entry.Job.Recording is {RadioClip:true}?
            I18n.Get("Radio · Excerpt", "89256c7df276"):entry.Job.Recording is {Radio:true}?I18n.Get("Radio · Recording", "0f7b6379032a"):entry.Job.Recording!=null?I18n.Get("Live TV · Recording", "5832670486e2"):NetworkName(entry.Job.Kind),
            entry.Hit?.Source??entry.Card.Credit??entry.Job.SearchSource??(entry.Local?I18n.Get("Own file", "5e47640615ea"):entry.Job.Host));
    }
    private static string Measure(long? bytes)=>bytes is not >0?"–":bytes>=1073741824?$"{bytes/1073741824d:0.##} GiB":
        bytes>=1048576?$"{bytes/1048576d:0.##} MiB":$"{bytes/1024d:0.#} KiB";
    private static string Swarm(Edition r,int? count)=>r.Network=="BitTorrent"?count?.ToString("N0")??"?":"–";
    private static string PictureSize(Entry e)=>e.Format.Height switch{2160=>"4K · 2160p",4320=>"8K · 4320p",_=>e.Resolution};
    private static int RankLanguage(Entry e,TvPolicy p)=>(e.Format.Languages??[]).Select(x=>p.LanguageRank(TvLibrary.Code(x))).DefaultIfEmpty(p.Languages.Length+1).Min();
    private static Edition[] Ranked(IEnumerable<Edition> sources,TvPolicy p)=>sources
        .OrderBy(x=>x.Item.Hit?.Kind=="metadata")
        .ThenByDescending(x=>x.VersionKey,StringComparer.Ordinal)
        .ThenBy(x=>RankLanguage(x.Item,p)).ThenByDescending(x=>x.Item.Format.Height??0)
        .ThenByDescending(x=>Regex.IsMatch(x.Audio,"ATMOS|TRUEHD|DTS.HD"))
        .ThenByDescending(x=>x.Audio.Length!=0).ThenByDescending(x=>x.Item.Ready)
        .ThenByDescending(x=>x.Item.Hit?.Seeders??-1).ThenBy(x=>x.Name).ToArray();

    private static bool GallerySource(SearchSourceOption source)=>source.QueryMode is "text" or "metadata";
    private Task DiscoverTitles()=>DiscoverTitles(true);
    private async Task DiscoverTitles(bool includeMetadata)
    {
        var query=titleSearch.Text.Trim();
        if(query.Length is <1 or >200)throw new FormatException(I18n.Get("Enter a search term with 1 to 200 characters.", "ce4c87760581"));
        int scope=shelfFilter.SelectedIndex;
        int request=++searchSeq;
        string[] ids=engine.SearchSources().Where(s=>GallerySource(s) && (includeMetadata || s.QueryMode=="text") &&
                !excludedCatalogSources.Contains(s.Id))
            .Select(s=>s.Id).ToArray();
        if(ids.Length==0)throw new FormatException(I18n.Get("Activate search providers first.", "43329007cabe"));
        Tell($"{I18n.Get("Search in", "d9dde143a7c1")} {ids.Length} {I18n.Get("established sources …", "31fe0115d969")}");
        var results=await engine.SearchSelectedSources(query,ids,lifetime.Token,limit:400);
        if(IsDisposed || request!=searchSeq || scope!=shelfFilter.SelectedIndex || titleSearch.Text.Trim()!=query)return;
        found.Clear();
        foreach(var hit in results.Hits.SelectMany(CatalogHitSources).Where(x=>x.Kind is "torrent" or "torrent-i2p" or "nzb" or "http" or
            "ed2k" or "gnutella" or "opennap" or "winmx-wpn" or "ares" or "fasttrack" or "metadata").Take(1000))
        {
            string? section=hit.Category;
            if(hit.Kind=="metadata" && scope is (9 or 22) && !ContentCategories.Restricted(section))continue;
            if(ContentCategories.Restricted(section) && scope is not (9 or 22))continue;
            if(scope==22)
            {
                if(section!=ContentCategories.Hentai && !ContentCategories.Subjects(query).Contains(ContentCategories.Hentai)
                    && section is not (null or "" or ContentCategories.Unknown or ContentCategories.Other))continue;
                section=ContentCategories.Hentai;
            }
            else if(scope==9)
            {
                if(section==ContentCategories.Hentai)continue;
                section=ContentCategories.Adult;
            }
            else if(SubjectFor(scope) is {} subject)
            {
                var topics=ContentCategories.Subjects(hit.Title+" "+hit.CatalogDetails?.Genre);
                if(ContentCategories.Restriction(section,hit.CatalogDetails?.Section,topics)!=null)continue;
                if(section!=subject && !topics.Contains(subject))
                {
                    bool compatible=section is null or "" or ContentCategories.Unknown or ContentCategories.Other ||
                        ContentCategories.Illustrated(subject) && section is ContentCategories.Books or ContentCategories.Comics or ContentCategories.Documents ||
                        subject is ContentCategories.Anime or ContentCategories.KDrama && section is ContentCategories.Television or ContentCategories.Movies ||
                        subject==ContentCategories.BoysLove && (Book(section) || section is ContentCategories.Television or ContentCategories.Movies or ContentCategories.Documents);
                    if(!compatible || section is not (null or "" or ContentCategories.Unknown or ContentCategories.Other) &&
                        !ContentCategories.Subjects(query).Contains(subject))continue;
                    section=subject;
                }
            }
            if(scope==13 && section==ContentCategories.Software && hit.Source=="Internet Archive")section=ContentCategories.Games;
            if(section is null or "" or ContentCategories.Unknown)
                section=scope switch{2=>ContentCategories.Movies,3=>ContentCategories.Television,4=>ContentCategories.Music,
                    14=>ContentCategories.Books,15=>ContentCategories.Software,13=>ContentCategories.Games,_=>hit.Category};
            found.TryAdd(TheaterCatalog.HitKey(hit),hit with{ContentCategory=section});
        }
        titleSearch.Clear();titleDelay.Stop();if(scope is 18 or 19 or 20)shelfFilter.SelectedIndex=0;inventory.SelectedIndex=2;page=0;LoadShelf();
        Tell($"{found.Count} {I18n.Get("Sources of ‘", "7d3f64e05019")}{query}“ · {results.Errors.Length} {I18n.Get("Provider with errors · A cover opens the details.", "5d0f3d895abf")}");
    }
    private static IEnumerable<SearchHit> CatalogHitSources(SearchHit group)
    {
        var sources=Engine.IndividualSearchSources(group).ToArray();
        foreach(var source in sources)
        {
            var alternatives=source.Kind is "gnutella" or "ares" or "fasttrack"?
                sources.Where(x=>x.Kind==source.Kind && x.SourceKey!=source.SourceKey).ToArray():null;
            yield return source with{OtherSources=alternatives};
        }
    }
    private void UpdateCatalogSources()
    {
        var all=engine.SearchSources().Where(GallerySource).ToArray();
        int active=all.Count(s=>!excludedCatalogSources.Contains(s.Id));
        catalogSources.Text=active==all.Length?$"{I18n.Get("Sources · All (", "9c70aecbc9e9")}{active})":$"{I18n.Get("Sources ·", "a5a93887cef7")} {active}/{all.Length}";
        catalogSources.AccessibleName=$"{active} von {all.Length} {I18n.Get("Search sources selected", "96aca451840e")}";
    }
    private void ChooseCatalogSources()=>_ = Configure(ChooseCatalogSourcesAsync);
    private async Task ChooseCatalogSourcesAsync()
    {
        var publicSites=engine.PublicNzbIndexers().ToDictionary(s=>"service:"+s.Name,StringComparer.OrdinalIgnoreCase);
        var available=engine.SearchSources().Where(GallerySource).Concat(publicSites.Where(p=>!p.Value.Enabled)
            .Select(p=>new SearchSourceOption(p.Key,p.Value.Name,"Usenet"))).OrderBy(s=>s.Network).ThenBy(s=>s.Name).ToArray();
        using var dialog=new SourcePickerWindow(available,publicSites,s=>!excludedCatalogSources.Contains(s.Id));
        if(await SettingsNavigator.Edit(this,dialog,I18n.Get("Search services", "e5d50297f928"))!=DialogResult.OK)return;
        if(dialog.Changes.Count>0)engine.SetPublicNzbIndexers(dialog.Changes);
        foreach(var source in available)
        {
            if(dialog.Includes(source.Id))excludedCatalogSources.Remove(source.Id);
            else if(publicSites.TryGetValue(source.Id,out var site) &&
                !dialog.Changes.GetValueOrDefault(site.Id,site.Enabled))excludedCatalogSources.Remove(source.Id);
            else excludedCatalogSources.Add(source.Id);
        }
        UpdateCatalogSources();
    }
    private void IncludeHits(List<Entry> items)
    {
        foreach(var (key,hit) in found.Where(pair=>pair.Value.Kind!="metadata"))
        {
            int known=items.FindIndex(item=>(item.Restricted?item.Section==hit.ContentCategory:!ContentCategories.Restricted(hit.ContentCategory)) &&
                (item.Card.SourceKey==key || linked.GetValueOrDefault(key)==item.Job.Id ||
                item.Hit==null && item.Job.Url.Length!=0 && item.Job.Url==hit.Link && item.Job.SearchSource==hit.Source));
            if(known>=0 && items[known].Hit==null){items[known]=items[known] with{Hit=hit};continue;}
            AddHit(key,hit,items);
        }
        var metadata=found.Where(pair=>pair.Value.Kind=="metadata" && pair.Value.CatalogDetails is {Title.Length:>0})
            .GroupBy(pair=>Canon(pair.Value.CatalogDetails!.Title)).ToDictionary(group=>group.Key,group=>group.ToArray(),StringComparer.Ordinal);
        var linkedMetadata=new HashSet<string>(StringComparer.Ordinal);
        for(int index=0;index<items.Count;index++)
        {
            var item=items[index];
            if(item.Broadcast!=null || item.Restricted || !metadata.TryGetValue(Canon(BaseTitle(item)),out var candidates))continue;
            var matches=candidates.Where(pair=>MetadataMatches(item,pair.Value)).ToArray();
            if(matches.Length==0)continue;
            // Do not combine records when one provider's stable ID contradicts another.
            if(matches.Select(pair=>pair.Value.MediaIdentity?.Imdb).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Skip(1).Any() ||
                matches.Select(pair=>pair.Value.MediaIdentity?.Tmdb).OfType<long>().Distinct().Skip(1).Any() ||
                matches.Select(pair=>pair.Value.MediaIdentity?.Tvdb).OfType<long>().Distinct().Skip(1).Any())continue;
            var card=item.Card;
            foreach(var (key,hit) in matches.OrderByDescending(pair=>pair.Value.CatalogDetails!.Plot.Length))
            {
                card=MergeMetadata(card,hit.CatalogDetails!);
                linkedMetadata.Add(key);
            }
            items[index]=item with{Card=card,Title=item.Remote && card.Title!=""?card.Title:item.Title};
        }
        foreach(var (key,hit) in found.Where(pair=>pair.Value.Kind=="metadata" && !linkedMetadata.Contains(pair.Key)))
            AddHit(key,hit,items);
    }

    private static bool MetadataMatches(Entry item,SearchHit metadata)
    {
        string title=metadata.CatalogDetails?.Title??metadata.MediaIdentity?.Title??"";
        if(title.Length==0 || Canon(BaseTitle(item))!=Canon(title))return false;
        string? year=metadata.CatalogDetails?.Year;
        string actual=item.Year!=""?item.Year:item.Format.Year?.ToString(CultureInfo.InvariantCulture)??"";
        if(!string.IsNullOrEmpty(year) && actual!="" && actual!=year)return false;
        if(item.Section==metadata.Category)return true;
        return item.Section is ContentCategories.Anime or ContentCategories.KDrama &&
            (item.Kind=="episode" && metadata.Category==ContentCategories.Television ||
             item.Kind=="movie" && metadata.Category==ContentCategories.Movies);
    }

    private static FilmCard MergeMetadata(FilmCard original,FilmCard metadata)=>original with
    {
        Title=original.Title==""?metadata.Title:original.Title,
        Year=original.Year==""?metadata.Year:original.Year,
        Genre=original.Genre==""?metadata.Genre:original.Genre,
        Plot=original.Plot==""?metadata.Plot:original.Plot,
        Cast=original.Cast==""?metadata.Cast:original.Cast,
        Director=original.Director==""?metadata.Director:original.Director,
        Studio=original.Studio==""?metadata.Studio:original.Studio,
        Publisher=original.Publisher==""?metadata.Publisher:original.Publisher,
        Collection=original.Collection==""?metadata.Collection:original.Collection,
        Identifier=original.Identifier==""?metadata.Identifier:original.Identifier,
        Duration=original.Duration==0?metadata.Duration:original.Duration,
        People=original.People??metadata.People,
        RemotePoster=original.RemotePoster??metadata.RemotePoster,
        RemoteBackdrop=original.RemoteBackdrop??metadata.RemoteBackdrop,
        Credit=original.Credit??metadata.Credit
    };

    private static void AddHit(string key,SearchHit hit,List<Entry> items)
    {
            var media=hit.MediaDetails();
            var job=new DownloadItem("hit-"+key,"",""){ContentCategory=hit.ContentCategory,Status="Available",Kind=hit.Kind,
                SearchDetails=media,Total=hit.Bytes,SearchSource=hit.Source};
            if(hit.Kind=="metadata")job=job with{Status="Titelinformationen"};
            var kind=hit.ContentCategory switch{ContentCategories.Movies=>"movie",ContentCategories.Television or ContentCategories.KDrama=>"episode",
                ContentCategories.Anime=>media.Season!=null?"episode":media.Height!=null?"movie":Engine.MediaType(job with{File=hit.Title})??"other",
                ContentCategories.Music=>"music",ContentCategories.Audiobooks=>"audiobook",ContentCategories.Podcasts=>"podcast",_=>Engine.MediaType(job with{File=hit.Title})??"other"};
            var card=(hit.CatalogDetails??new()) with{Section=hit.ContentCategory};
            if(kind=="other" && hit.ContentCategory is null or ContentCategories.Unknown or ContentCategories.BoysLove or ContentCategories.Hentai)
            {
                if(media.Season!=null)kind="episode";else if(media.Height!=null)kind="movie";
            }
            items.Add(new Entry(job,kind,card.Title!=""?card.Title:TvLibrary.Title(hit.Title,220),null,card){Hit=hit});
    }
}
