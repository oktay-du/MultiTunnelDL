using System.Text.Json;
using System.Xml.Linq;
using System.Net;
using System.Text.RegularExpressions;

namespace MultiTunnelDL.Core;

internal static partial class TheaterCatalog
{
    internal static string Clean(string? value,int limit=1800)
    {
        if(string.IsNullOrEmpty(value))return "";
        var s=WebUtility.HtmlDecode(value[..Math.Min(24000,value.Length)]);
        s=Regex.Replace(s,@"<[^>]*>|(?:https?|magnet|ftp):\S+"," ",RegexOptions.IgnoreCase|RegexOptions.NonBacktracking);
        return TvLibrary.Title(Regex.Replace(s,@"\s+"," "),limit);
    }
    internal static string Field(JsonElement row,string key,int limit=180)
    {
        if(row.ValueKind!=JsonValueKind.Object || !row.TryGetProperty(key,out var element))return "";
        if(element.ValueKind==JsonValueKind.Array)
            return Clean(string.Join(", ",element.EnumerateArray().Where(x=>x.ValueKind==JsonValueKind.String).Take(18).Select(x=>x.GetString())),limit);
        return element.ValueKind is JsonValueKind.String or JsonValueKind.Number?Clean(element.ToString(),limit):"";
    }
    internal static FilmCard FromFeed(XElement row,string source)
    {
        string Value(params string[] names)=>Clean(row.Elements().FirstOrDefault(x=>names.Contains(x.Name.LocalName))?.Value);
        return new(Genre:Clean(Value("genre","subject"),180),Plot:Value("description","summary","content"),
            Cast:Clean(Value("creator","author","artist","cast"),520),Credit:source,
            Director:Clean(Value("director"),180),Studio:Clean(Value("studio","developer"),180),
            Publisher:Clean(Value("publisher"),180),Platform:Clean(Value("platform","system"),120),
            ProductVersion:Clean(Value("version","releaseVersion","edition"),100),
            Collection:Clean(Value("series","collection"),180),Identifier:Clean(Value("isbn","issn","doi"),120));
    }
    internal static FilmCard Archive(JsonElement item,string identifier)
    {
        var genre=Field(item,"subject");
        string? section=Field(item,"mediatype") switch{
            "texts"=>ContentCategories.Books,"movies"=>ContentCategories.Movies,"audio"=>ContentCategories.Music,
            "software"=>Regex.IsMatch(genre,@"(?i)\b(game|games|videogames|gaming|spiele)\b")?ContentCategories.Games:ContentCategories.Software,
            "image"=>ContentCategories.Images,_=>null};
        return new(Year:Field(item,"year",4),Genre:genre,Plot:Field(item,"description",1800),
            Cast:Field(item,"creator",520),Section:section,Credit:"Internet Archive",Thumbnail:identifier,
            Publisher:Field(item,"publisher"),Platform:Field(item,"emulator"),Collection:Field(item,"collection"),
            ProductVersion:Field(item,"version",100),Identifier:Field(item,"isbn",120));
    }
    internal static string HitKey(SearchHit hit)=>TvLibrary.Hash(hit.Kind+"\n"+hit.Source+"\n"+
        (string.IsNullOrWhiteSpace(hit.InfoHash)?hit.OriginalSourceLink??hit.Link:hit.InfoHash.ToLowerInvariant())+
        (hit.OpenNapPeer is {} nap?"\n"+nap.Nick+"\n"+nap.ListenerId+"\n"+nap.File:"")+
        (hit.WinMxPeer is {} wpn?"\n"+wpn.UserId+"\n"+wpn.Nickname+"\n"+wpn.RemotePath:""));
    internal static void BindSource(string id,FilmCard card)
    {
        lock(Gate)
        {
            var data=Read();
            var old=data.Cards.GetValueOrDefault(id);
            if(old!=null)
            {
                if(old.SourceKey!=null)return;
                card=old with{SourceKey=card.SourceKey,Credit=old.Credit??card.Credit,Thumbnail=old.Thumbnail??card.Thumbnail,
                    Plot=old.Plot==""?card.Plot:old.Plot,Title=old.Title==""?card.Title:old.Title,
                    Section=ContentCategories.Restriction(card.Section,old.Section,[])??old.Section??card.Section,
                    Director=old.Director==""?card.Director:old.Director,Studio=old.Studio==""?card.Studio:old.Studio,
                    Publisher=old.Publisher==""?card.Publisher:old.Publisher,Platform=old.Platform==""?card.Platform:old.Platform,
                    ProductVersion=old.ProductVersion==""?card.ProductVersion:old.ProductVersion,
                    Collection=old.Collection==""?card.Collection:old.Collection,Identifier=old.Identifier==""?card.Identifier:old.Identifier,
                    People=old.People??card.People,RemotePoster=old.RemotePoster??card.RemotePoster,
                    RemoteBackdrop=old.RemoteBackdrop??card.RemoteBackdrop};
            }
            data.Cards[id]=card;
            Save(data);
        }
    }
    internal static string? GalleryImage(JsonElement row,string key)
    {
        if(row.ValueKind!=JsonValueKind.Object || !row.TryGetProperty(key,out var field) || field.ValueKind!=JsonValueKind.String)
            return null;
        return GalleryImageAddress(field.GetString(),out var address)?address.AbsoluteUri:null;
    }
    internal static bool GalleryImageAddress(string? value,out Uri address)
    {
        address=null!;
        if(value==null || value.Length>2048 || !TvLibrary.Public(value,out var uri) || uri.Query!="" ||
            uri.IdnHost is not ("images.metahub.space" or "image.tmdb.org" or "m.media-amazon.com" or "ia.media-imdb.com" or
                "coverartarchive.org" or "assets.fanart.tv" or "images-na.ssl-images-amazon.com" or "images.gr-assets.com" or "i.gr-assets.com" or "archive.org") &&
            !uri.IdnHost.EndsWith(".archive.org",StringComparison.Ordinal))
            return false;
        address=uri;return true;
    }
}
public sealed partial class Engine
{
    internal IReadOnlyDictionary<string,DownloadItem> TheaterProgress()
    {
        lock(gate)return state.Jobs.ToDictionary(job=>job.Id,job=>new DownloadItem(job.Id,"",""){
            File=job.File,Status=job.Status,Total=job.Total,Bytes=job.Bytes,ContentCategory=job.ContentCategory,Kind=job.Kind});
    }

    internal async Task<string> QueueCatalogHit(SearchHit hit,string route,FilmCard card,CancellationToken token,bool? aresAllowDiscovery=null,
        string? expectedCountry=null,bool publicMovie=false)
    {
        if(hit.Kind is not ("torrent" or "torrent-i2p" or "nzb" or "http" or "hls" or "dash" or "ed2k" or "gnutella" or "ares" or "fasttrack"))
            throw new FormatException(I18n.Diagnostic("Use the respective transfer view for this source.", "a1cdd58fd12d"));
        if(string.IsNullOrWhiteSpace(route) || route==DirectRoute)throw new FormatException(I18n.Diagnostic("Please choose a protected tunnel.", "44a9c876ae26"));
        var root=Storage.Root;
        var drafts=await PrepareSearchHit(hit,token,fromDirectSource:hit.Kind==I2pTorrentKind,aresAllowDiscovery:aresAllowDiscovery).ConfigureAwait(false);
        if(drafts.Length!=1)throw new FormatException(I18n.Diagnostic("Please check a package with several orders in the links collector.", "0a49193aeefb"));
        if(!string.IsNullOrWhiteSpace(expectedCountry))
        {
            if(!CanOpenMovie(route,expectedCountry))throw new IOException(I18n.Diagnostic("The selected country of origin has been changed.", "96e235240f31"));
            drafts[0].Job.MediaRouteCountry=expectedCountry;
        }
        if(publicMovie)
        {
            drafts[0].Job.PublicMovie=true;
            drafts[0].Job.AutoAccountEligible=false;
        }
        token.ThrowIfCancellationRequested();
        TvLibrary.Require(root);
        var result=PlanOrQueueDownloads(drafts,[route],new(StartPaused:false),false,null,preview:false);
        var id=result.Receipts.Single().TaskId;
        TvLibrary.Require(root);
        TheaterCatalog.BindSource(id,card with{SourceKey=TheaterCatalog.HitKey(hit),Credit=hit.Source,
            Title=card.Title==""?TvLibrary.Title(hit.Title,180):card.Title});
        return id;
    }
    internal string RegisterCatalogLegacy(string profile,SearchHit hit,FilmCard card,OpenNapDownload receipt)=>
        RegisterCatalogLegacy(profile,hit,card,receipt.File,receipt.Size,receipt.Route?.Id,receipt.Route?.Name);
    internal string RegisterCatalogLegacy(string profile,SearchHit hit,FilmCard card,WinMxWpnDownload receipt)=>
        RegisterCatalogLegacy(profile,hit,card,receipt.File,receipt.Bytes,receipt.RouteId,null);
    private string RegisterCatalogLegacy(string profile,SearchHit hit,FilmCard card,string file,long bytes,string? route,string? routeName)
    {
        TvLibrary.Require(profile);
        if(hit.Kind is not ("opennap" or "winmx-wpn"))throw new FormatException(I18n.Diagnostic("Invalid legacy retrieval.", "3056273eb30d"));
        using var input=LocalShareFiles.Open(file,true);
        if(input.Length!=bytes || bytes!=hit.Bytes)throw new IOException(I18n.Diagnostic("The stored file does not match the transfer receipt.", "800eed90e10c"));
        string id;
        lock(gate)
        {
            TvLibrary.Require(profile);
            var prior=state.Jobs.FirstOrDefault(j=>j.Status=="Finished" && j.File.Equals(input.Name,StringComparison.OrdinalIgnoreCase));
            if(prior!=null)id=prior.Id;
            else
            {
                id=Guid.NewGuid().ToString("N")[..12];
                var job=new DownloadItem(id,"legacy-completed:"+TheaterCatalog.HitKey(hit),hit.Kind=="opennap"?"OpenNap":"WinMX")
                {
                    Kind=hit.Kind,SearchSource=hit.Source,SearchDetails=hit.MediaDetails(),ContentCategory=hit.Category,Status="Finished",
                    File=input.Name,Bytes=bytes,Total=bytes,OwnedOutput=true,CompletedAt=DateTimeOffset.UtcNow,
                    LastRouteId=route,Route=routeName??""
                };
                var events=state.TaskEvents.ToArray();
                long sequence=state.TaskEventSequence;
                state.Jobs.Add(job);TaskEvent(job,"created");TaskEvent(job,"finished");
                try{Storage.Save(state);}
                catch
                {
                    state.Jobs.Remove(job);state.TaskEvents.Clear();state.TaskEvents.AddRange(events);state.TaskEventSequence=sequence;
                    throw;
                }
            }
        }
        TheaterCatalog.BindSource(id,card with{SourceKey=TheaterCatalog.HitKey(hit),Credit=hit.Source,Title=TvLibrary.Title(hit.Title,180)});
        return id;
    }
    internal async Task<byte[]> ArchiveCover(string identifier,string route,CancellationToken token)
    {
        if(!Regex.IsMatch(identifier,@"\A[A-Za-z0-9_.-]{1,150}\z") || identifier is "." or ".." ||
            route==DirectRoute || string.IsNullOrWhiteSpace(route) || !AllowsNetworkAction("torrent","search"))
            throw new FormatException(I18n.Diagnostic("No shared archive image.", "c2a20a348fee"));
        var endpoint=new Uri("https://archive.org/services/img/"+identifier);
        return await ThroughService<byte[]>(endpoint,(_,_,_)=>throw new IOException(),token,route,TimeSpan.FromSeconds(10),jobRoute:true,
            protectedOperation:async (transport,ct)=>(await BroadcastRead(transport.Client,endpoint,2*1024*1024,ct)).Bytes).ConfigureAwait(false);
    }
    internal async Task<byte[]> GalleryArtwork(string value,string route,CancellationToken token)
    {
        if(!TheaterCatalog.Snapshot().RemoteArtwork || !TheaterCatalog.GalleryImageAddress(value,out var endpoint) ||
            string.IsNullOrWhiteSpace(route) || route==DirectRoute || !AllowsNetworkAction("https","fetch"))
            throw new FormatException(I18n.Diagnostic("Online covers require the activated option and a protected tunnel.", "5c043d123ac7"));
        return await ThroughService<byte[]>(endpoint,(_,_,_)=>throw new IOException(),token,route,TimeSpan.FromSeconds(15),
            jobRoute:true,protectedOperation:async (transport,ct)=>
            {
                Uri address=endpoint;
                for(int hop=0;hop<=2;hop++)
                {
                    if(!TheaterCatalog.Snapshot().RemoteArtwork)throw new OperationCanceledException(I18n.Diagnostic("Online cover deactivated.", "124c90cdb4c7"));
                    using var request=new HttpRequestMessage(HttpMethod.Get,address);
                    request.Options.Set(Transport.NoRedirect,true);
                    request.Options.Set(Transport.BuiltinDownload,true);
                    request.Headers.Accept.ParseAdd("image/jpeg");
                    request.Headers.Accept.ParseAdd("image/png");
                    using var response=await transport.Client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct).ConfigureAwait(false);
                    if((int)response.StatusCode is 301 or 302 or 303 or 307 or 308)
                    {
                        if(response.Headers.Location is not {} next ||
                            !TheaterCatalog.GalleryImageAddress(new Uri(address,next).AbsoluteUri,out address))
                            throw new IOException(I18n.Diagnostic("The cover points to an unestablished image source.", "660a7ba2f3ba"));
                        continue;
                    }
                    if(!response.IsSuccessStatusCode || response.Content.Headers.ContentType?.MediaType is not ("image/jpeg" or "image/png") ||
                        response.Content.Headers.ContentLength>2*1024*1024)
                        throw new IOException(I18n.Diagnostic("Not getting a supported image from the cover source.", "2a01f36dfa4b"));
                    await using var input=await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                    return await Torrent.ReadBounded(input,2*1024*1024,ct).ConfigureAwait(false);
                }
                throw new IOException(I18n.Diagnostic("Too many redirects from the cover source.", "27039d3d5342"));
            }).ConfigureAwait(false);
    }
}
