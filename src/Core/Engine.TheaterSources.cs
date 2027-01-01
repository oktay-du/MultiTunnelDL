using System.Text.Json;
using System.Text.RegularExpressions;

namespace MultiTunnelDL.Core;
public sealed partial class Engine
{
    // Provider addresses from BATorrent's public discovery catalogue. No third-party code is loaded.
    private static readonly (string Key,string Label,string Url,string Mode)[] GalleryServices=[
        ("a0","Cinemeta","https://v3-cinemeta.strem.io","meta"),
        ("a1","Torrentio","https://torrentio.strem.fun","addon"),
        ("a2","TorrentsDB","https://torrentsdb.com","addon"),
        ("a3","Peerflix","https://peerflix.mov","addon"),
        ("a4","Brazuca Torrents","https://94c8cb9f702d-brazuca-torrents.baby-beamup.club","addon"),
        ("a5","Anime Kitsu","https://anime-kitsu.strem.fun","meta"),
        ("a6","Torrentio · Anime","https://torrentio.strem.fun/providers=nyaasi,tokyotosho,anidex,horriblesubs,nekobt","addon"),
        ("a7","Torrentio · Portuguese","https://torrentio.strem.fun/providers=comando,bludv,micoleaodublado,yts,eztv,rarbg,1337x|language=portuguese","addon"),
        ("a8","Torrentio · Spanish","https://torrentio.strem.fun/providers=cinecalidad,mejortorrent,wolfmax4k,bludv,comando,yts,eztv,rarbg,1337x|language=spanish","addon"),
        ("a9","Torrentio · Russian","https://torrentio.strem.fun/providers=rutor,rutracker,yts,eztv,rarbg,1337x,thepiratebay|language=russian","addon"),
        ("a10","Torrentio · Chinese","https://torrentio.strem.fun/language=chinese","addon"),
        ("a11","Torrentio · Japanese","https://torrentio.strem.fun/language=japanese","addon"),
        ("a12","Torrentio · German","https://torrentio.strem.fun/language=german","addon"),
        ("a13","Torrentio · Turkish","https://torrentio.strem.fun/language=turkish","addon"),
        ("a14","Torrentio · Ukrainian","https://torrentio.strem.fun/language=ukrainian","addon"),
        ("bay","The Pirate Bay · APIBay","https://apibay.org/q.php?q={query}&cat=0","search"),
        ("nyaa","Nyaa","https://nyaa.si/api/v2?q={query}&limit=50","search"),
        ("csv","Torrents-CSV","https://torrents-csv.com/service/search?q={query}&size=50","search"),
        ("bit","BitSearch","https://bitsearch.eu/api/v1/search?q={query}&limit=50","search"),
        ("rutor","RuTor","https://torapi.vercel.app/api/search/title/rutor?query={query}","search"),
        ("ru","RuTracker · own TorAPI server","https://torapi.vercel.app/","config"),
        ("ara","Aradeb","https://aradeb.518878.xyz/configure","config"),
        ("custom","Torrentio · own profile","https://torrentio.strem.fun/configure","config"),
        ("jack","Jacket · locally","http://127.0.0.1:9117/","config"),
        ("idx","Torrent indexer · local","http://127.0.0.1:7006/","config")
    ];
    private static IEnumerable<TorrentSearchProvider> GalleryProviders(State state)
    {
        foreach(var item in GalleryServices)
        {
            string key="catalog:bat:"+item.Key;
            yield return new(key,"BA · "+item.Label,item.Mode switch{
                "meta"=>"Metadata","addon"=>"Film and Series ID","config"=>"Configuration",_=>"JSON search"},
                item.Url,state.TorrentSearchPreferences.GetValueOrDefault(key,false)){
                    Origin="BATorrent",Requirement=item.Mode switch{
                        "meta"=>"Optional title matching for activated movie and series sources.",
                        "addon"=>"IMDb ID or title search with Cinemeta enabled. No external scripts.",
                        "config"=>"Configure your own address and access in the services. No automatic call.",
                        _=>"Title search via the app connection. Quality and availability according to provider."}};
        }
    }

    private async Task<SearchHit[]> QueryGalleryProvider(Service service,string route,string term,CancellationToken token)
    {
        if(route==DirectRoute)throw new FormatException(I18n.Diagnostic("Select a protected app tunnel for this search source.", "d458b101d8b4"));
        var entry=GalleryServices.Single(x=>x.Url==service.Url && service.Name=="BA · "+x.Label);
        async Task<JsonDocument> ReadGallery(string address)=>JsonDocument.Parse(await ReadQbitSearch(new Uri(address),route,2097152,token));
        string address=entry.Url.Replace("{query}",Uri.EscapeDataString(term));
        FilmCard? details=null;
        if(entry.Mode=="addon")
        {
            var media=SearchMedia.FromRelease(term);
            bool episode=media.Season.HasValue || term.Contains(':');
            string kind=episode?"series":"movie";
            var id=MediaImdbId(term,kind);
            if(id==null)
            {
                bool paired;
                lock(gate)paired=ProviderEnabled("catalog:bat:a0",false);
                if(!paired)throw new FormatException(I18n.Diagnostic("Enter IMDb-ID or activate Cinemeta for titles.", "f3686ae42ff8"));
                string keyword=Regex.Split(term,@"(?i)\bS\d{1,3}E\d+")[0].Trim();
                using var metadata=await ReadGallery("https://v3-cinemeta.strem.io/catalog/"+kind+"/top/search="+Uri.EscapeDataString(keyword)+".json");
                if(!metadata.RootElement.TryGetProperty("metas",out var titles) || titles.ValueKind!=JsonValueKind.Array)return [];
                var title=titles.EnumerateArray().Take(30).FirstOrDefault(x=>
                    TheaterCatalog.Field(x,"name").Equals(keyword,StringComparison.OrdinalIgnoreCase));
                var imdb=TheaterCatalog.Field(title,"id");
                if(!Regex.IsMatch(imdb,@"^tt\d{5,12}$"))return [];
                if(episode && media.Episodes is not {Length:>0})return [];
                id=episode?$"{imdb}:{media.Season}:{media.Episodes![0].From}":imdb;
                details=new(Title:TheaterCatalog.Field(title,"name"),Year:TheaterCatalog.Field(title,"releaseInfo",4),
                    Genre:TheaterCatalog.Field(title,"genres"),Cast:TheaterCatalog.Field(title,"cast",500),
                    Plot:TheaterCatalog.Field(title,"description",1800),Credit:"Cinemeta",Section:episode?ContentCategories.Television:ContentCategories.Movies,
                    Director:TheaterCatalog.Field(title,"director"),Identifier:imdb,RemotePoster:TheaterCatalog.GalleryImage(title,"poster"),
                    RemoteBackdrop:TheaterCatalog.GalleryImage(title,"background"));
            }
            address+="/stream/"+kind+"/"+id+".json";
        }
        using var json=await ReadGallery(address);
        var rows=json.RootElement;
        if(rows.ValueKind==JsonValueKind.Object)
            foreach(string k in new[]{"streams","results","torrents","data","items"})
                if(rows.TryGetProperty(k,out var list) && list.ValueKind==JsonValueKind.Array){rows=list;break;}
        if(rows.ValueKind!=JsonValueKind.Array)return [];
        var results=new List<SearchHit>();
        foreach(var row in rows.EnumerateArray().Take(100))
        {
            string Pick(params string[] keys)=>keys.Select(x=>TheaterCatalog.Field(row,x,450)).FirstOrDefault(x=>x!="")??"";
            long? Count(params string[] keys)=>long.TryParse(Pick(keys),out long n) && n>=0?n:null;
            int? Peers(params string[] keys)=>Count(keys) is long count && count<=int.MaxValue?(int)count:null;
            string hash=Pick("infoHash","infohash","info_hash","hash");
            if(hash=="" && row.ValueKind==JsonValueKind.Object && row.TryGetProperty("magnet",out var magnet))
                hash=Regex.Match(magnet.ToString(),@"(?i)\bbtih:([a-f0-9]{40})").Groups[1].Value;
            if(hash.Length!=40 || !hash.All(char.IsAsciiHexDigit) || hash.All(c=>c=='0'))continue;
            string name=Pick("title","name","filename");
            if(name=="")continue;
            long? size=Count("size_bytes","size","total_size");
            if(row.TryGetProperty("behaviorHints",out var hints))
            {
                if(TheaterCatalog.Field(hints,"filename",270) is {Length:>0} file)name=file;
                if(long.TryParse(TheaterCatalog.Field(hints,"videoSize"),out long bytes) && bytes>0)size=bytes;
            }
            int? seed=Peers("seeders","seeds");
            if(seed==null && int.TryParse(Regex.Match(Pick("title"),@"👤\s*(\d+)").Groups[1].Value,out int count))seed=count;
            string description=TheaterCatalog.Field(row,"description",1800);
            results.Add(new SearchHit(name,service.Name,"torrent","magnet:?xt=urn:btih:"+hash+"&dn="+Uri.EscapeDataString(name),
                size,seed,hash,Peers("leechers","leeches"),details?.Section){
                CatalogDetails=details??new(Plot:description,Credit:service.Name),DirectIntake=true});
        }
        return results.ToArray();
    }
}
