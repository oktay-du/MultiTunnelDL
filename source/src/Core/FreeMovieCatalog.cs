using System.Text;
using System.Text.Json;

namespace MultiTunnelDL.Core;

internal enum MovieAccess { Selection, Mixed, Channel, Inactive, Film, Result }
internal sealed record FreeMovieMedia(string Quality,string Address,string Kind)
{
    public override string ToString()=>Quality+" · "+Kind.ToUpperInvariant();
}

internal sealed record FreeMovieLink(string Name,string Language,string Regions,string Address,string Note,
    string Search="",MovieAccess Access=MovieAccess.Selection,string Title="",FreeMovieMedia[]? Media=null,int? Seconds=null)
{
    internal bool InCatalog=>Access!=MovieAccess.Inactive;
    internal string[] Markets {get;}=Regions=="International"?[]:Regions.Split(' ',StringSplitOptions.RemoveEmptyEntries);
    internal string RegionLabel=>!InCatalog?"–":Markets.Length>4?$"{Markets.Length} Markets":Regions;
    internal bool IsTitle=>Access is MovieAccess.Film or MovieAccess.Result;
    internal string AccessText=>Access switch{
        MovieAccess.Film=>"Film page", MovieAccess.Result=>"Media library", MovieAccess.Channel=>"TV programme",
        MovieAccess.Mixed=>"Mixed offer", MovieAccess.Inactive=>"Inactive", _=>"Free choice"};
    internal string Target(string query)
    {
        if(!InCatalog)throw new FormatException(I18n.Diagnostic("No active reference.", "adb5663dbd8a"));
        query=query.Trim();
        if(query.Length>180 || query.Any(char.IsControl))throw new FormatException(I18n.Diagnostic("Check out movie titles.", "e1588d7e2c30"));
        var url=Search!="" && query!="" && query is not ("." or "..")?Search.Replace("{q}",Uri.EscapeDataString(query)):Address;
        if(!Uri.TryCreate(url,UriKind.Absolute,out var uri) || uri.Scheme!="https" || !uri.IsDefaultPort || uri.UserInfo!="")
            throw new FormatException(I18n.Diagnostic("No valid movie site.", "0d8845a99d9c"));
        return uri.AbsoluteUri;
    }
}

// Editorial links and title lookups are distinct from search results and download sources.
internal static class FreeMovieCatalog
{
    private static FreeMovieLink Channel(string name,string language,string channel,string note)=>
        new(name,language,"International","https://www.youtube.com/channel/"+channel,note,
            "https://www.youtube.com/channel/"+channel+"/search?query={q}");
    internal static readonly FreeMovieLink SearchPortal=new("MediathekViewWeb","German","International","https://mediathekviewweb.de/","Mediathekensuche");
    internal static readonly FreeMovieLink[] Providers=[
        new("Netzkino","German","DE AT CH","https://www.netzkino.de/","Advertising-financed films in the German catalogue."),
        Channel("Netzkino · YouTube","German","UCGkHFrwE8KEuOHPVsIOskAg","Film search on the official channel."),
        new("ARD Mediathek","German","DE","https://www.ardmediathek.de/filme","Availability is limited in time.","https://www.ardmediathek.de/suche/{q}"),
        new("ZDF","German","DE","https://www.zdf.de/filme","Films and documentaries.","https://www.zdf.de/suche?q={q}"),
        new("ARTE","German","DE FR","https://www.arte.tv/de/videos/kino/","Cinema and documentaries, partly in the original tone.","https://www.arte.tv/de/search/?q={q}"),
        new("Joyn","German","DE","https://www.joyn.de/filme","Pay attention to free titles. PLUS is paid.",Access:MovieAccess.Mixed),
        new("Joyn · Anime","German","DE","https://www.joyn.de/serien/genre/anime","Anime series and movies. Access depending on the title.",Access:MovieAccess.Mixed),
        new("filmfriend","German","DE AT CH","https://www.filmfriend.de/de/home","Access via a participating library, temporarily also available on EU travel.",Access:MovieAccess.Mixed),
        new("wedotv · Watch4 / W4Free","German","DE AT CH GB IT US BE NL LU DK NO SE","https://www.wedotv.com/","Selection of known markets. The program varies regionally."),
        new("Pluto TV","German","DE","https://pluto.tv/de/on-demand","German selection on demand and live TV."),
        new("Plex","Multilingualism","International","https://www.plex.tv/watch-free/","Also references to paid partners. Watch for free playback.","https://watch.plex.tv/search?q={q}"),
        Channel("Arzu Film · Yeşilçam","Türkisch","UCUALYmnkEmx8vlxIbpr2gmw","Turkish classics in the canal of the production company."),
        new("TRT · tabii","Türkisch","TR DE US AT AZ BH BE AE BG DZ CZ DK ID EE MA FI FR IN NL HR GB IE ES SE IT IS CA QA KW CO LV LT LI LB LU HU MY MT MX EG NO PK PL PT RO SA SK SI TN OM JO GR","https://www.tabii.com/","Additionally, tabii mentions North Cyprus. Registration and subscription may be required.",Access:MovieAccess.Mixed),
        new("IMVBox · Free Films","Persian","International","https://www.imvbox.com/fa/tags/10-great-iranian-films-you-can-stream-for-free","Persian selection. The rest of the library may require a subscription."),
        Channel("Iran Film Studio","Persian","UCwGBY91aOzKdKi_WvyetPXw","Persian-language films and clips on YouTube."),
        Channel("IMVBox · YouTube","Persian","UCBSjOb37Sw9zRT9TaKz8xUg","Channel with movies and clippings."),
        Channel("Korean Classic Film","Korean","UCvH6u_Qzn5RQdz9W198umDw","Classics from the Korean Film Archive."),
        new("Rakuten Viki · K-Drama","Korean","DZ AO BJ BW BF BI CM CV CF TD KM CG CI CD GQ ER SZ ET GA GM GH GN LR LY MA MG ML MR MZ NA NG RW SC SO RE ST SN SL ZA SH TZ TG TN UG EH ZM AF AM AZ BH BD BT BN KH CN CY TL GE HK IN ID IQ IL JP JO KZ KW KG LB MO MK MV MV MN NP PS OM PG GG JE TW TJ TH TR TM AE UZ VN YE AL AD AT BE BG GG JE EE FO FI DE GI GR VA HU IE IM IT LV LT LU MT MD MC ME MK NL NO PL PT RO MK NL SK SK SI SE CH CU DO","https://www.viki.com/collections/3686343l-free-kdramas","Selection of Korean series. Viki Pass and regional restrictions.","https://www.viki.com/search?q={q}",MovieAccess.Mixed),
        new("Adult Swim","English","US","https://www.adultswim.com/videos","Animated series. Single episodes require TV access.",Access:MovieAccess.Mixed),
        new("CHARGE!","English","US","https://watchcharge.com/","Program and reception possibilities for action series.",Access:MovieAccess.Channel),
        new("COMET","English","US","https://comettv.com/","Program and reception facilities for science fiction.",Access:MovieAccess.Channel),
        new("The CW · CW Seed","English","US PR GU AS MP VI","https://www.cwtv.com/","US offer, availability in outdoor areas may vary."),
        new("Fawesome","English","US CA","https://fawesome.tv/","Secured markets, partly via TV apps. Browser access may differ."),
        Channel("FilmRise Movies","English","UC8IHAQMuiJdY6ALuhG7iU8Q","Feature films on the official YouTube channel."),
        new("BBC iPlayer","English","GB","https://www.bbc.co.uk/iplayer","British TV license and registration required.","https://www.bbc.co.uk/iplayer/search?q={q}",MovieAccess.Mixed),
        new("Prime Video - Formerly Freevee","Multilingualism","International","https://www.primevideo.com/","International service. Offer varies by country, including subscription and loan.","https://www.primevideo.com/search?phrase={q}",MovieAccess.Mixed),
        new("Kidoodle.TV","English","International","https://www.kidoodle.tv/watch-now/","Children's program, also as an app."),
        new("PBS","English","US CA","https://www.pbs.org/video/","PBS can refuse VPN access, partly with PBS Passport.","https://www.pbs.org/search/?q={q}",MovieAccess.Mixed),
        new("Peacock","English","US AS GU MP PR VI","https://www.peacocktv.com/stream/movies","Mostly paid, not provided free access.",Access:MovieAccess.Mixed),
        new("SBS On Demand","English","AU","https://www.sbs.com.au/ondemand/","Australian media library with registration."),
        new("Sling Freestream","English","US PR","https://www.sling.com/freestream","Free section of Sling TV."),
        new("STIRR","English","US","https://stirr.com/","U.S. offer. Current web access unconfirmed."),
        new("Tubi","English","US CA AU MX PR CR EC SV GT PA GB","https://tubitv.com/","Regionally different selection with advertising.","https://tubitv.com/search/{q}"),
        new("Fandango at Home · Vudu","English","US","https://athome.fandango.com/content/browse/free","Free area, other titles to borrow or purchase."),
        new("Xumo Play","English","US","https://play.xumo.com/","Canada and the UK have different equipment offerings."),
        new("YouTube","Multilingualism","International","https://www.youtube.com/feed/storefront","Prefer official channels. Searches can include trailers and purchase offers.","https://www.youtube.com/results?search_query={q}",MovieAccess.Mixed),
        new("CONtv","English","US","","No reliable current access confirmed.",Access:MovieAccess.Inactive),
        new("Crackle","English","US","","No reliable current access confirmed.",Access:MovieAccess.Inactive),
        new("Popcornflix","English","US","","No reliable current access confirmed.",Access:MovieAccess.Inactive)
    ];

    internal static readonly FreeMovieLink[] Picks=[
        new("Netzkino","German","DE AT CH","https://www.netzkino.de/details/the-fourth-musketeer","An adventure about d’Artagnan and the Musketeers in Paris.",Access:MovieAccess.Film,Title:"The Fourth Musketeer"),
        new("Arzu Film","Türkisch","International","https://www.youtube.com/watch?v=guqpuNWQDhc","Comedy by Kartal Tibet, 1976 with Kemal Sunal, two families wrangling over a coveted property.",Access:MovieAccess.Film,Title:"Tosun Paşa"),
        new("IMVBox","Persian","International","https://www.imvbox.com/fa/movies/shamsi-pahlevan-1966","Iranischer Filmklassiker von 1966. Originaltitel „شمسی پهلوون“. Sprachfassungen und Untertitel beim Anbieter prüfen.",Access:MovieAccess.Film,Title:"Shamsi Pahlevan"),
        new("Netzkino","German","DE AT CH","https://www.netzkino.de/details/buakaw-boxer-legend-legacy","Sports documentary about Sombat Banchamek and his way to the world's top of Muay Thai.",Access:MovieAccess.Film,Title:"Buakaw: Boxer Legend Legacy"),
        new("Arzu Film","Türkisch","International","https://www.youtube.com/watch?v=Fl6zBwNWpsc","Türkische Schulkomödie aus der Hababam-Sınıfı-Reihe, im offiziellen Kanal von Arzu Film.",Access:MovieAccess.Film,Title:"Hababam Sınıfı Güle Güle"),
        new("IMVBox","Persian","International","https://www.imvbox.com/fa/movies/khane-khaneh-be-dooshan","Originaltitel „خانه به دوشان“. Persische Filmseite bei IMVBox.",Access:MovieAccess.Film,Title:"Khane Be Dooshan"),
        new("Netzkino","German","DE AT CH","https://www.netzkino.de/details/the-christmas-cabin","Christmas romance about an unexpected encounter in a remote hut.",Access:MovieAccess.Film,Title:"Christmas Happiness – Love is the most beautiful gift")
    ];
}

public sealed partial class Engine
{
    private static readonly Dictionary<string,string> PublicMovieSites=new(StringComparer.OrdinalIgnoreCase){
        ["ardmediathek.de"]="ARD",["zdf.de"]="ZDF",["arte.tv"]="ARTE",["3sat.de"]="3sat",["phoenix.de"]="phoenix",
        ["kika.de"]="KiKA",["ndr.de"]="NDR",["br.de"]="BR",["swr.de"]="SPR",["mdr.de"]="MDR",["wdr.de"]="WDR",
        ["rbb-online.de"]="rbb",["orf.at"]="ORF",["srf.ch"]="SRF"};

    internal static FreeMovieLink[] ParseMovieListings(byte[] bytes)
    {
        using var doc=JsonDocument.Parse(bytes,new JsonDocumentOptions{MaxDepth=20});
        if(doc.RootElement.ValueKind!=JsonValueKind.Object || !doc.RootElement.TryGetProperty("result",out var data) ||
            data.ValueKind!=JsonValueKind.Object || !data.TryGetProperty("results",out var records) || records.ValueKind!=JsonValueKind.Array)
            throw new IOException(I18n.Diagnostic("The media library did not provide a readable hit list.", "90f547275555"));
        HashSet<string> seen=new(StringComparer.Ordinal);
        List<FreeMovieLink> result=[];
        foreach(var row in records.EnumerateArray().Take(40))
        {
            if(row.ValueKind!=JsonValueKind.Object)continue;
            string Read(string key,int length)=>row.TryGetProperty(key,out var node) && node.ValueKind==JsonValueKind.String
                ?TvLibrary.Title(node.GetString()??"",length):"";
            if(!row.TryGetProperty("url_website",out var site) || site.ValueKind!=JsonValueKind.String ||
               site.GetString() is not {Length:>0 and <=1500} url || url.Any(char.IsControl) ||
               !Uri.TryCreate(url,UriKind.Absolute,out var uri) || uri.Scheme!="https" || uri.UserInfo!="" ||
               !uri.IsDefaultPort || uri.AbsolutePath=="/" || !PublicPluginUrl(uri))continue;
            var root=PublicMovieSites.Keys.FirstOrDefault(x=>uri.IdnHost==x || uri.IdnHost.EndsWith("."+x,StringComparison.OrdinalIgnoreCase));
            if(root==null || !seen.Add(uri.AbsoluteUri))continue;
            var title=Read("title",180);
            var topic=Read("topic",100);
            if(title=="" || ContentCategories.Restriction(null,null,ContentCategories.Subjects(topic+" "+title))!=null)continue;
            int? seconds=row.TryGetProperty("duration",out var time) && time.ValueKind==JsonValueKind.Number &&
                time.TryGetInt32(out int secs) && secs is >0 and <=604800?secs:null;
            string duration=seconds.HasValue?$"{Math.Ceiling(seconds.Value/60d)} Min. · ":"";
            result.Add(new(PublicMovieSites[root],"German",root switch{"orf.at"=>"AT","srf.ch"=>"CH","arte.tv"=>"DE FR","3sat.de"=>"DE AT CH",_=>"DE"},
                uri.AbsoluteUri,duration+(topic!=""?topic+" · ":"")+Read("description",520),
                Access:MovieAccess.Result,Title:title,Media:MovieMedia(row),Seconds:seconds));
        }
        return result.ToArray();
    }
    private static FreeMovieMedia[] MovieMedia(JsonElement row)
    {
        var variants=new List<FreeMovieMedia>();
        foreach(var (field,quality) in new[]{("url_video_hd","High quality"),("url_video","Standard quality"),("url_video_low","Low quality")})
        {
            if(!row.TryGetProperty(field,out var node) || node.ValueKind!=JsonValueKind.String ||
                node.GetString() is not {Length:>0 and <=8192} raw || !TvLibrary.Public(raw,out var address))continue;
            string? kind=Path.GetExtension(address.AbsolutePath).ToLowerInvariant() switch
            {
                ".mp4" or ".m4v" or ".webm" or ".mov"=>"http",".m3u8"=>"hls",".mpd"=>"dash",_=>null
            };
            if(kind!=null && !variants.Any(v=>v.Address==address.AbsoluteUri))variants.Add(new(quality,address.AbsoluteUri,kind));
        }
        return variants.ToArray();
    }

    internal Task<FreeMovieLink[]> FindPublicMovies(string title,MovieRoute selected,CancellationToken token)
    {
        title=title.Trim();
        if(title.Length is <2 or >180 || title.Any(char.IsControl) || ContentCategories.Restriction(null,null,ContentCategories.Subjects(title))!=null)
            throw new FormatException(I18n.Diagnostic("Please specify a general movie title with 2 to 180 characters.", "9c11cfa0607a"));
        var route=selected.Id;
        if(!CanOpenMovie(route,selected.Country))
            throw new IOException(I18n.Diagnostic("Choose an active protected tunnel.", "c25d853096be"));
        var endpoint=new Uri("https://mediathekviewweb.de/api/query");
        var payload=JsonSerializer.Serialize(new{queries=new[]{new{fields=new[]{"title","topic"},query=title}},
            sortBy="timestamp",sortOrder="desc",future=false,offset=0,size=40});
        return ThroughService<FreeMovieLink[]>(endpoint,(_,_,_)=>throw new IOException(),token,route,TimeSpan.FromSeconds(18),jobRoute:true,
            captureConfiguration:(p,_)=>RequireMovieRoute(p,route,selected.Country),
            protectedOperation:async (transport,ct)=>{
                using var req=new HttpRequestMessage(HttpMethod.Post,endpoint){Content=new StringContent(payload,Encoding.UTF8,"text/plain")};
                req.Options.Set(Transport.NoRedirect,true);
                req.Options.Set(Transport.BuiltinDownload,true);
                using var resp=await transport.Client.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,ct).ConfigureAwait(false);
                if(!resp.IsSuccessStatusCode)throw new IOException($"{I18n.Diagnostic("MediathekViewWeb announces HTTP", "7b8f9ba583cd")} {(int)resp.StatusCode}.");
                await using var input=await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                return ParseMovieListings(await Torrent.ReadBounded(input,2*1024*1024,ct).ConfigureAwait(false));
            });
    }
    private Uri ReviewedMovieMedia(FreeMovieLink film,FreeMovieMedia media,MovieRoute selected)
    {
        if(!film.IsTitle || film.Media?.Contains(media)!=true || !TvLibrary.Public(media.Address,out var address) ||
            film.Markets.Length>0 && !film.Markets.Contains(selected.Country) || !CanOpenMovie(selected.Id,selected.Country))
            throw new FormatException(I18n.Diagnostic("The selected media version or the appropriate country of origin is not available.", "cd2907722485"));
        return address;
    }
    internal async Task<string> QueuePublicMovie(FreeMovieLink film,FreeMovieMedia media,MovieRoute selected,CancellationToken token)
    {
        var address=ReviewedMovieMedia(film,media,selected);
        var hit=new SearchHit(film.Title,film.Name,media.Kind,address.AbsoluteUri,ContentCategory:ContentCategories.Movies)
            {DirectIntake=true};
        var card=new FilmCard(Title:film.Title,Plot:film.Note,Duration:film.Seconds.GetValueOrDefault()*1000,
            Section:ContentCategories.Movies,Credit:film.Name);
        return await QueueCatalogHit(hit,selected.Id,card,token,expectedCountry:selected.Country,publicMovie:true).ConfigureAwait(false);
    }
    internal async Task PlayPublicMovie(FreeMovieLink film,FreeMovieMedia media,MovieRoute selected,BroadcastSink output,CancellationToken token)
    {
        try
        {
            var address=ReviewedMovieMedia(film,media,selected);
            string root=Storage.Root;
            if(media.Kind=="dash")throw new FormatException(I18n.Diagnostic("Download this DASH movie first.", "937567c6f14d"));
            RequireNetworkAction(media.Kind=="hls"?"hls":"https","fetch");
            await ThroughService<bool>(address,(_,_,_)=>throw new IOException(),token,selected.Id,TimeSpan.FromHours(8),
                jobRoute:true,captureConfiguration:(profile,_)=>RequireMovieRoute(profile,selected.Id,selected.Country),
                protectedOperation:async (transport,ct)=>{
                    using var http=new StationClient(transport.Client,DateTimeOffset.UtcNow.AddHours(8));
                    if(media.Kind=="http")
                    {
                        void Validate()
                        {
                            TvLibrary.Require(root);
                            RequireNetworkAction("https","fetch");
                            if(!CanOpenMovie(selected.Id,selected.Country))
                                throw new IOException(I18n.Diagnostic("The selected tunnel is no longer available.", "2c9e31e570ac"));
                        }
                        using var seekable=await ProtectedMediaStream.Open(http,address,Validate,ct).ConfigureAwait(false);
                        if(seekable!=null)
                        {
                            output.Ready(seekable);
                            await seekable.Completion.WaitAsync(ct).ConfigureAwait(false);
                            return true;
                        }
                    }
                    using var raw=await http.Prepare(address,ct).ConfigureAwait(false);
                    if(raw!=null)
                    {
                        output.Ready(false);
                        await using var input=await raw.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                        await IcyStream.Copy(input,0,bytes=>output.Video.WriteAsync(bytes,ct),null,ct).ConfigureAwait(false);
                    }
                    else
                    {
                        if(http.IsDash)throw new FormatException(I18n.Diagnostic("Download this DASH version first.", "a91add5311da"));
                        await Hls.Save(http,address.AbsoluteUri,"",(_,_)=>{},ct,maximumHeight:0,segmentRetries:2,
                            liveDuration:TimeSpan.FromHours(8),playback:output,preferredSubtitles:TvLibrary.PreferredCaptionLanguages()).ConfigureAwait(false);
                    }
                    return true;
                }).ConfigureAwait(false);
        }
        catch(Exception e){output.Tracks.TrySetException(e);throw;}
        finally{output.Complete();}
    }
}
