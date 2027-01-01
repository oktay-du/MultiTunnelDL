using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record SubsonicBrowseRequest(string Name,string? Route=null,string View="recent",string? Parent=null,
    string? Query=null,int Offset=0,int Limit=60,bool Confirm=false);
public sealed record SubsonicRow(string Key,string Id,string Title,string Kind,int Ordinal,string? Artist=null,
    string? Album=null,string? Genre=null,int? Year=null,long? DurationSeconds=null,long? Bytes=null,int? Bitrate=null,
    string? Format=null,bool Starred=false,int? Rating=null,bool HasCover=false,string? StreamId=null,string? State=null,
    string? Description=null,string? CoverId=null,long? BookmarkMs=null,string? BookmarkComment=null,string? BookmarkChanged=null);
public sealed record SubsonicPage(string Name,string Revision,string View,string? Parent,string? Query,int Offset,int? NextOffset,
    string? Version,SubsonicRow[] Rows,string? Connection=null,string? Current=null,long? PositionMs=null,
    int? CurrentIndex=null,SubsonicExtension[]? Extensions=null);
public sealed record SubsonicExtension(string Name,int[] Versions);
public sealed record SubsonicActionRequest(string Name,string Revision,string Action,string? Route=null,string[]? Rows=null,
    string? Target=null,string? Title=null,int? Value=null,bool Confirm=false,int? CurrentIndex=null,long? PositionMs=null);
public sealed record SubsonicActionResult(bool Applied,SubsonicPage? Page,string? Issue=null);
public sealed record SubsonicArtworkRequest(string Name,string Revision,string Row,string? Route=null,int Size=512,bool Confirm=false);
public sealed record SubsonicArtworkResult(string Title,string Mime,int Bytes,string Sha256,string? Data=null);
public sealed record SubsonicLyricsRequest(string Name,string Revision,string Row,string? Route=null,bool Confirm=false);
public sealed record SubsonicLyricLine(string Text,long? StartMs=null);
public sealed record SubsonicLyricsTrack(string Language,bool Synchronized,long OffsetMs,string? Title,string? Artist,SubsonicLyricLine[] Lines);
public sealed record SubsonicLyricsResult(string Title,SubsonicLyricsTrack[] Tracks);

public sealed partial class Engine
{
    private sealed record SubsonicEntry(string Profile,Service Service,SubsonicBrowseRequest Request,SubsonicPage Page,DateTimeOffset Until);
    private readonly Dictionary<string,SubsonicEntry> subsonicPages=new(StringComparer.Ordinal);
    private readonly SemaphoreSlim subsonicMutations=new(1,1);
    private static string SubsonicText(string? input,int maximum=256)
    {
        string value=input??"";
        if(value.Length>maximum||value.Any(char.IsControl))throw new FormatException(I18n.Diagnostic("Invalid music server text.", "db9a36f8ecf5"));
        return value;
    }
    private static string SubsonicId(string? id)
    {
        string value=SubsonicText(id);
        if(string.IsNullOrWhiteSpace(value))throw new FormatException(I18n.Diagnostic("Select a music server identifier.", "84fd64ad1157"));
        return value;
    }
    private static SubsonicBrowseRequest SubsonicBrowseOptions(SubsonicBrowseRequest request)
    {
        string view=SubsonicText(request.View,32).Trim().ToLowerInvariant();
        string? parent=string.IsNullOrEmpty(request.Parent)?null:SubsonicId(request.Parent);
        string query=SubsonicText(request.Query,192).Trim();
        if(request.Offset is <0 or >1000000||request.Limit is <1 or >200||
            view is not ("recent" or "albums" or "artists" or "artist" or "album" or "playlists" or "playlist" or "favorites" or
                "queue" or "search" or "random" or "genres" or "genre" or "podcasts" or "podcast" or "bookmarks" or "now-playing"))
            throw new FormatException(I18n.Diagnostic("Check Music Server view and page size.", "c5877f4d5f4c"));
        if(view is ("artist" or "album" or "playlist" or "genre" or "podcast")&&parent==null)
            throw new FormatException(I18n.Diagnostic("Select a library category.", "f88f33d48d16"));
        if(view=="search"&&query.Length==0)throw new FormatException(I18n.Diagnostic("Enter a search term.", "59545d356dc1"));
        return request with{View=view,Parent=parent,Query=query};
    }
    private static TheaterPage SubsonicTheaterPage(SubsonicPage page)=>new([],page.Rows.Where(row=>row.Kind=="audio"||row.Kind=="episode"&&row.StreamId!=null)
        .DistinctBy(row=>row.StreamId??row.Id,StringComparer.Ordinal).Select(row=>new TheaterItem(row.StreamId??row.Id,row.Title,"Audio",
            string.Join(" · ",new[]{row.Artist,row.Album}.Where(value=>!string.IsNullOrEmpty(value))))).ToArray(),"subsonic");
    private SubsonicPage RememberSubsonic(string profile,Service service,SubsonicBrowseRequest request,SubsonicPage page)
    {
        lock(gate)
        {
            var reviewed=RememberTheaterBrowse(profile,service,request.Route,SubsonicTheaterPage(page));
            page=page with{Revision=reviewed.Revision!,Connection=reviewed.Connection};
            var now=DateTimeOffset.UtcNow;
            foreach(string key in subsonicPages.Where(entry=>entry.Value.Until<=now).Select(entry=>entry.Key).ToArray())subsonicPages.Remove(key);
            if(subsonicPages.Count>=24)subsonicPages.Remove(subsonicPages.MinBy(entry=>entry.Value.Until).Key);
            subsonicPages[page.Revision]=new(profile,service,request,page,now.AddMinutes(15));
            return page;
        }
    }
    public async Task<SubsonicPage> BrowseSubsonic(SubsonicBrowseRequest request,CancellationToken token)
    {
        TvLibrary.Require();
        if(offlineFixture||!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the selected music server.", "acf528941631"));
        request=SubsonicBrowseOptions(request);var service=GetService(request.Name);
        if(service.Kind!="subsonic")throw new FormatException(I18n.Diagnostic("Select a Subsonic or OpenSubsonic music server.", "76aa4a9de14d"));
        string profile=Storage.Root;
        var page=await WithCinema(service,request.Route,token,(client,ct)=>client.SubsonicRead(request,ct)).ConfigureAwait(false);
        return RememberSubsonic(profile,service,request,page);
    }
    private SubsonicEntry ReviewedSubsonic(string name,string revision,string? route)
    {
        lock(gate)
        {
            TvLibrary.Require();
            if(!subsonicPages.TryGetValue(revision,out var entry)||entry.Until<=DateTimeOffset.UtcNow||
                entry.Service.Name!=name||entry.Request.Route!=route||GetService(name)!=entry.Service)
                throw new FormatException(I18n.Diagnostic("Music Server view has been changed.", "814d17c3b4fb"));
            TvLibrary.Require(entry.Profile);return entry;
        }
    }
    private static SubsonicRow SubsonicTarget(SubsonicPage page,string? key)=>
        page.Rows.SingleOrDefault(row=>row.Key==key)??throw new FormatException(I18n.Diagnostic("Select a title or library category from the current view.", "ab42c11d4735"));
    public async Task<SubsonicActionResult> ControlSubsonic(SubsonicActionRequest request,CancellationToken token)
    {
        if(!request.Confirm||offlineFixture)throw new FormatException(I18n.Diagnostic("Confirm the specific music server action.", "6f3b27ed10b0"));
        RequireNetworkAction("https","offer");
        await subsonicMutations.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var entry=ReviewedSubsonic(request.Name,request.Revision,request.Route);
            var view=await WithCinema(entry.Service,request.Route,token,async(client,ct)=>
            {
                var current=entry.Request.View=="random"?await client.SubsonicFreshRandom(entry.Page,request.Rows??[],ct).ConfigureAwait(false):
                    await client.SubsonicRead(entry.Request,ct).ConfigureAwait(false);
                lock(gate)
                {
                    _=ReviewedSubsonic(request.Name,request.Revision,request.Route);
                    if(!subsonicPages.Remove(request.Revision))throw new IOException(I18n.Diagnostic("Music server selection has already been used.", "39ce93bc43de"));
                }
                RequireNetworkAction("https","offer");
                await client.SubsonicApply(entry.Page,current,request,ct).ConfigureAwait(false);
                try{return await client.SubsonicRead(entry.Request,ct).ConfigureAwait(false);}
                catch(Exception error)when(error is IOException or OperationCanceledException or HttpRequestException){return null;}
            }).ConfigureAwait(false);
            return view==null?new(true,null,"Reload Music Server View."):
                new(true,RememberSubsonic(entry.Profile,entry.Service,entry.Request,view));
        }
        finally{subsonicMutations.Release();}
    }
    internal async Task<(byte[] Data,string Mime,string Title)> ReadSubsonicArtwork(SubsonicArtworkRequest request,CancellationToken token)
    {
        if(!request.Confirm||offlineFixture||request.Size is <64 or >2048)throw new FormatException(I18n.Diagnostic("Confirm the selected music cover.", "ea7d1241553a"));
        var entry=ReviewedSubsonic(request.Name,request.Revision,request.Route);
        var row=SubsonicTarget(entry.Page,request.Row);
        if(!row.HasCover)throw new FormatException(I18n.Diagnostic("The entry does not report a cover.", "13aee54bcd96"));
        return await WithCinema(entry.Service,request.Route,token,async(client,ct)=>
        {
            var current=entry.Request.View=="random"?await client.SubsonicFreshRandom(entry.Page,[request.Row],ct).ConfigureAwait(false):
                await client.SubsonicRead(entry.Request,ct).ConfigureAwait(false);
            if(!current.Rows.Contains(row))throw new IOException("The selected music entry has been changed.");
            _=ReviewedSubsonic(request.Name,request.Revision,request.Route);
            var result=await client.SubsonicArtwork(row,request.Size,ct).ConfigureAwait(false);return(result.Data,result.Mime,row.Title);
        }).ConfigureAwait(false);
    }
    public async Task<SubsonicArtworkResult> SubsonicArtwork(SubsonicArtworkRequest request,CancellationToken token)
    {
        var result=await ReadSubsonicArtwork(request,token).ConfigureAwait(false);
        // Keep machine-readable results compact and omit raw server identifiers.
        return new(result.Title,result.Mime,result.Data.Length,Convert.ToHexString(SHA256.HashData(result.Data)).ToLowerInvariant(),
            result.Data.Length<=512*1024?Convert.ToBase64String(result.Data):null);
    }
    public async Task<SubsonicLyricsResult> ReadSubsonicLyrics(SubsonicLyricsRequest request,CancellationToken token)
    {
        if(!request.Confirm||offlineFixture)throw new FormatException(I18n.Diagnostic("Confirm the selected music title.", "ce9d00904f8e"));
        var entry=ReviewedSubsonic(request.Name,request.Revision,request.Route);
        var row=SubsonicTarget(entry.Page,request.Row);
        if(row.Kind!="audio")throw new FormatException(I18n.Diagnostic("Select a music track.", "c2bd56fe5a22"));
        return await WithCinema(entry.Service,request.Route,token,async(client,ct)=>
        {
            var current=entry.Request.View=="random"?await client.SubsonicFreshRandom(entry.Page,[request.Row],ct).ConfigureAwait(false):
                await client.SubsonicRead(entry.Request,ct).ConfigureAwait(false);
            if(!current.Rows.Contains(row))throw new IOException("The selected music title has been changed.");
            _=ReviewedSubsonic(request.Name,request.Revision,request.Route);
            return await client.SubsonicLyrics(row,ct).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    private sealed partial class CinemaClient
    {
        private (Uri Address,List<(string Key,string Value)> Fields) SubsonicRequestFields(string endpoint,IEnumerable<(string Key,string Value)> parameters)
        {
            if(Kind!="subsonic"||service.Secret.Length==0)throw new FormatException(I18n.Diagnostic("Store music server access.", "ee99e9f42351"));
            if(!endpoint.All(char.IsAsciiLetterOrDigit))throw new FormatException(I18n.Diagnostic("Invalid Music Server operation.", "d0e175ee6647"));
            string user=SubsonicText(service.User,256);var values=new List<(string Key,string Value)>{("v","1.16.1"),("c","MultiTunnelDL"),("f","json")};
            if(user.Length==0)values.Add(("apiKey",service.Secret));
            else
            {
                string salt=Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
                string digest=Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(service.Secret+salt))).ToLowerInvariant();
                values.AddRange([("u",user),("s",salt),("t",digest)]);
            }
            // Explicit empty query values are retained; escape all IDs and
            // never accept a media URL supplied by the server.
            values.AddRange(parameters);
            return(Services.Child(root,"rest/"+endpoint+".view"),values);
        }
        private Uri SubsonicAddress(string endpoint,IEnumerable<(string Key,string Value)> parameters)
        {
            var fields=SubsonicRequestFields(endpoint,parameters);
            return new UriBuilder(fields.Address){Query=string.Join('&',fields.Fields.Select(value=>Uri.EscapeDataString(value.Key)+"="+Uri.EscapeDataString(value.Value)))}.Uri;
        }
        private Task<JsonElement> SubsonicCall(string endpoint,CancellationToken token,params (string Key,string Value)[] parameters)=>
            SubsonicJsonCall(endpoint,token,false,parameters);
        private sealed class SubsonicApiError(int? code,int? status=null):IOException(
            status.HasValue?$"Music Server Responds with HTTP {status}.":"Music Server rejected the action"+(code.HasValue?" (Code "+code+")":"")+".")
        {
            internal int? Code{get;}=code;
            internal int? Status{get;}=status;
        }
        private async Task<JsonElement> SubsonicJsonCall(string endpoint,CancellationToken token,bool form,(string Key,string Value)[] parameters)
        {
            var fields=SubsonicRequestFields(endpoint,parameters);
            Uri address=form?fields.Address:new UriBuilder(fields.Address){Query=string.Join('&',fields.Fields.Select(value=>
                Uri.EscapeDataString(value.Key)+"="+Uri.EscapeDataString(value.Value)))}.Uri;
            if(!form&&address.AbsoluteUri.Length>16384)throw new FormatException(I18n.Diagnostic("The music selection is too large for a server without form POST.", "e7c178b99986"));
            using var message=new HttpRequestMessage(form?HttpMethod.Post:HttpMethod.Get,address);
            if(form)message.Content=new FormUrlEncodedContent(fields.Fields.Select(value=>new KeyValuePair<string,string>(value.Key,value.Value)));
            message.Options.Set(Transport.NoRedirect,true);
            message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            using var reply=await http.SendAsync(message,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
            return await SubsonicEnvelope(reply,token).ConfigureAwait(false);
        }
        private static async Task<JsonElement> SubsonicEnvelope(HttpResponseMessage reply,CancellationToken token)
        {
            if(!reply.IsSuccessStatusCode)throw new SubsonicApiError(null,(int)reply.StatusCode);
            await using var data=await reply.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            using var document=JsonDocument.Parse(await Torrent.ReadBounded(data,8*1024*1024,token).ConfigureAwait(false),new JsonDocumentOptions{MaxDepth=48});
            var envelope=Field(document.RootElement,"subsonic-response");
            if(Field(envelope,"status").ValueKind!=JsonValueKind.String||Field(envelope,"status").GetString()!="ok")
            {
                string code=Text(Field(envelope,"error"),"code");
                throw new SubsonicApiError(int.TryParse(code,out int number)?number:null);
            }
            return envelope.Clone();
        }
        private SubsonicExtension[]? subsonicExtensions;
        private async Task<SubsonicExtension[]> SubsonicCapabilities(CancellationToken token)
        {
            if(subsonicExtensions!=null)return subsonicExtensions;
            try
            {
                var response=await SubsonicCall("getOpenSubsonicExtensions",token).ConfigureAwait(false);
                var found=new List<SubsonicExtension>();
                foreach(var item in Rows(Field(response,"openSubsonicExtensions")).Take(64))
                {
                    string? name=SubsonicRaw(item,"name");
                    var versions=Rows(Field(item,"versions")).Where(value=>value.ValueKind==JsonValueKind.Number)
                        .Select(value=>value.TryGetInt32(out int version)?version:0).Where(version=>version>0&&version<=1000).Distinct().Order().Take(16).ToArray();
                    if(name!=null&&name.All(char.IsAsciiLetterOrDigit)&&versions.Length>0&&!found.Any(value=>value.Name==name))found.Add(new(name,versions));
                }
                return subsonicExtensions=found.ToArray();
            }
            catch(SubsonicApiError error)when(error.Status is 404 or 405 or 501||error.Code is 0 or 10 or 70)
            {return subsonicExtensions=[];}
        }
        private static bool HasSubsonicExtension(SubsonicExtension[] extensions,string name,int version=1)=>
            extensions.Any(item=>item.Name==name&&item.Versions.Contains(version));
        private static string? SubsonicString(JsonElement row,string name)
        {
            string result=Text(row,name);return result.Length==0?null:result;
        }
        private static long? SubsonicNumber(JsonElement row,string name)
        {
            var value=Field(row,name);
            if(value.ValueKind==JsonValueKind.Number&&value.TryGetInt64(out long number)&&number>=0)return number;
            return value.ValueKind==JsonValueKind.String&&long.TryParse(value.GetString(),NumberStyles.None,CultureInfo.InvariantCulture,out number)&&number>=0?number:null;
        }
        private static int? SubsonicInt(JsonElement row,string name)=>SubsonicNumber(row,name) is long value&&value<=int.MaxValue?(int)value:null;
        private static string? SubsonicRaw(JsonElement node,string name)
        {
            var value=Field(node,name);
            string? result=value.ValueKind==JsonValueKind.String?value.GetString():value.ValueKind==JsonValueKind.Number?value.GetRawText():null;
            if(string.IsNullOrWhiteSpace(result)||result.Length>256||result.Any(char.IsControl))return null;
            return result;
        }
        private static SubsonicRow? SubsonicRowOf(JsonElement node,string kind,int ordinal)
        {
            string? id=SubsonicRaw(node,"id");
            if(kind=="genre")id=SubsonicRaw(node,"value");
            if(id==null)return null;
            string title=SubsonicString(node,"title")??SubsonicString(node,"name")??SubsonicString(node,"value")??id;
            string key=kind+"-"+ordinal.ToString(CultureInfo.InvariantCulture)+"-"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id))).ToLowerInvariant();
            bool starred=Field(node,"starred").ValueKind==JsonValueKind.String&&Field(node,"starred").GetString() is {Length:>0};
            string? cover=SubsonicRaw(node,"coverArt"),episodeState=kind=="episode"?SubsonicString(node,"status"):null;
            string? stream=episodeState=="completed"?SubsonicRaw(node,"streamId"):null;
            return new(key,id,title,kind,ordinal,SubsonicString(node,"artist"),SubsonicString(node,"album"),SubsonicString(node,"genre"),
                SubsonicInt(node,"year"),SubsonicNumber(node,"duration"),SubsonicNumber(node,"size"),SubsonicInt(node,"bitRate"),
                SubsonicString(node,"suffix")??SubsonicString(node,"contentType"),starred,SubsonicInt(node,"userRating"),cover!=null,
                stream,episodeState,kind is "episode" or "podcast"?TvLibrary.Title(Field(node,"description").ToString(),1200):null,cover);
        }
        internal async Task<SubsonicPage> SubsonicRead(SubsonicBrowseRequest request,CancellationToken token)
        {
            string view=request.View;int offset=request.Offset,limit=request.Limit;
            string off=offset.ToString(CultureInfo.InvariantCulture),take=limit.ToString(CultureInfo.InvariantCulture);
            JsonElement answer;var rows=new List<SubsonicRow>();bool more=false;
            string? current=null;long? position=null;int? currentIndex=null;
            var extensions=await SubsonicCapabilities(token).ConfigureAwait(false);
            void Add(IEnumerable<JsonElement> source,string kind,bool paged=false)
            {
                var values=(paged?source:source.Skip(offset)).Take(limit+(paged?0:1)).ToArray();
                if(paged?values.Length==limit:values.Length>limit)more=true;
                for(int index=0;index<Math.Min(limit,values.Length);index++)
                    if(SubsonicRowOf(values[index],kind,offset+index) is {} row)rows.Add(row);
            }
            switch(view)
            {
                case "recent":case "albums":
                    answer=await SubsonicCall("getAlbumList2",token,("type",view=="recent"?"newest":"alphabeticalByName"),("size",take),("offset",off)).ConfigureAwait(false);
                    Add(Rows(Field(Field(answer,"albumList2"),"album")),"album",true);break;
                case "artists":
                    answer=await SubsonicCall("getArtists",token).ConfigureAwait(false);
                    Add(Rows(Field(Field(answer,"artists"),"index")).SelectMany(index=>Rows(Field(index,"artist"))).Take(100000),"artist");break;
                case "artist":
                    answer=await SubsonicCall("getArtist",token,("id",request.Parent!)).ConfigureAwait(false);
                    Add(Rows(Field(Field(answer,"artist"),"album")),"album");break;
                case "album":
                    answer=await SubsonicCall("getAlbum",token,("id",request.Parent!)).ConfigureAwait(false);
                    Add(Rows(Field(Field(answer,"album"),"song")),"audio");break;
                case "playlists":
                    answer=await SubsonicCall("getPlaylists",token).ConfigureAwait(false);
                    Add(Rows(Field(Field(answer,"playlists"),"playlist")),"playlist");break;
                case "playlist":
                    answer=await SubsonicCall("getPlaylist",token,("id",request.Parent!)).ConfigureAwait(false);
                    Add(Rows(Field(Field(answer,"playlist"),"entry")),"audio");break;
                case "favorites":
                    answer=await SubsonicCall("getStarred2",token).ConfigureAwait(false);
                    var favorites=Field(answer,"starred2");
                    Add(Rows(Field(favorites,"artist")),"artist");Add(Rows(Field(favorites,"album")),"album");Add(Rows(Field(favorites,"song")),"audio");break;
                case "queue":
                    bool indexed=HasSubsonicExtension(extensions,"indexBasedQueue");
                    answer=await SubsonicCall(indexed?"getPlayQueueByIndex":"getPlayQueue",token).ConfigureAwait(false);
                    var queue=Field(answer,indexed?"playQueueByIndex":"playQueue");
                    current=SubsonicRaw(queue,"current");currentIndex=indexed?SubsonicInt(queue,"currentIndex"):null;position=SubsonicNumber(queue,"position");
                    if(currentIndex is int selected)
                        current=SubsonicRaw(Rows(Field(queue,"entry")).ElementAtOrDefault(selected),"id");
                    Add(Rows(Field(queue,"entry")),"audio");break;
                case "bookmarks":
                    answer=await SubsonicCall("getBookmarks",token).ConfigureAwait(false);
                    var bookmarks=Rows(Field(Field(answer,"bookmarks"),"bookmark")).Skip(offset).Take(limit+1).ToArray();
                    more=bookmarks.Length>limit;
                    for(int index=0;index<Math.Min(limit,bookmarks.Length);index++)
                    {
                        var mark=bookmarks[index];
                        if(SubsonicRowOf(Field(mark,"entry"),"audio",offset+index) is {} row)
                            rows.Add(row with{BookmarkMs=SubsonicNumber(mark,"position"),BookmarkComment=SubsonicString(mark,"comment"),
                                BookmarkChanged=SubsonicRaw(mark,"changed")});
                    }
                    break;
                case "now-playing":
                    answer=await SubsonicCall("getNowPlaying",token).ConfigureAwait(false);
                    Add(Rows(Field(Field(answer,"nowPlaying"),"entry")),"audio");break;
                case "search":
                    answer=await SubsonicCall("search3",token,("query",request.Query??""),("artistCount",take),("artistOffset",off),
                        ("albumCount",take),("albumOffset",off),("songCount",take),("songOffset",off)).ConfigureAwait(false);
                    var search=Field(answer,"searchResult3");
                    Add(Rows(Field(search,"artist")),"artist",true);Add(Rows(Field(search,"album")),"album",true);Add(Rows(Field(search,"song")),"audio",true);break;
                case "random":
                    answer=await SubsonicCall("getRandomSongs",token,("size",take)).ConfigureAwait(false);
                    Add(Rows(Field(Field(answer,"randomSongs"),"song")),"audio",true);more=false;break;
                case "genres":
                    answer=await SubsonicCall("getGenres",token).ConfigureAwait(false);
                    Add(Rows(Field(Field(answer,"genres"),"genre")),"genre");break;
                case "genre":
                    answer=await SubsonicCall("getSongsByGenre",token,("genre",request.Parent!),("count",take),("offset",off)).ConfigureAwait(false);
                    Add(Rows(Field(Field(answer,"songsByGenre"),"song")),"audio",true);break;
                case "podcasts":
                    answer=await SubsonicCall("getPodcasts",token,("includeEpisodes","false")).ConfigureAwait(false);
                    Add(Rows(Field(Field(answer,"podcasts"),"channel")),"podcast");break;
                case "podcast":
                    answer=await SubsonicCall("getPodcasts",token,("id",request.Parent!),("includeEpisodes","true")).ConfigureAwait(false);
                    Add(Rows(Field(Field(answer,"podcasts"),"channel")).SelectMany(channel=>Rows(Field(channel,"episode"))),"episode");break;
                default:throw new FormatException(I18n.Diagnostic("Unknown Music Server View.", "277afd06e4ad"));
            }
            return new(service.Name,"",view,request.Parent,request.Query,offset,more&&offset+limit<=1000000?offset+limit:null,
                SubsonicString(answer,"serverVersion")??SubsonicString(answer,"version"),rows.ToArray(),Current:current,PositionMs:position,
                CurrentIndex:currentIndex,Extensions:extensions);
        }
        internal async Task SubsonicApply(SubsonicPage reviewed,SubsonicPage current,SubsonicActionRequest request,CancellationToken token)
        {
            string[] selected=request.Rows??[];
            if(selected.Length>200||selected.Distinct(StringComparer.Ordinal).Count()!=selected.Length)
                throw new FormatException(I18n.Diagnostic("The selection contains too many or repeated entries.", "5f9360beb184"));
            var rows=selected.Select(key=>
            {
                var a=SubsonicTarget(reviewed,key);var b=SubsonicTarget(current,key);
                if(a!=b)throw new IOException(I18n.Diagnostic("The selected music server list has been changed.", "7942347a62ac"));
                return b;
            }).ToArray();
            void RequireTracks()
            {
                if(rows.Length==0||rows.Any(row=>row.Kind!="audio"))throw new FormatException(I18n.Diagnostic("Select one or more music tracks.", "b9bed4afd9ae"));
            }
            string endpoint;var arguments=new List<(string Key,string Value)>();
            switch(request.Action)
            {
                case "star":case "unstar":
                    if(rows.Length==0||rows.Any(row=>row.Kind is not ("audio" or "album" or "artist")))throw new FormatException(I18n.Diagnostic("Select music title, album or performer.", "65372b6f1c28"));
                    endpoint=request.Action;
                    arguments.AddRange(rows.Select(row=>(row.Kind=="artist"?"artistId":row.Kind=="album"?"albumId":"id",row.Id)));break;
                case "rate":
                    RequireTracks();if(rows.Length!=1||request.Value is not (>=0 and <=5))throw new FormatException(I18n.Diagnostic("Choose a title and 0–5 stars.", "70b4ba4d4d5a"));
                    endpoint="setRating";arguments.Add(("id",rows[0].Id));arguments.Add(("rating",request.Value.Value.ToString(CultureInfo.InvariantCulture)));break;
                case "save-queue":
                    RequireTracks();
                    int index=request.CurrentIndex??0;
                    if(index<0||index>=rows.Length)throw new FormatException(I18n.Diagnostic("Select the current position in the new queue.", "9828cf81d897"));
                    long position=PlaybackPosition(request.PositionMs,rows[index]);
                    bool indexed=HasSubsonicExtension(await SubsonicCapabilities(token).ConfigureAwait(false),"indexBasedQueue");
                    if(!indexed&&Array.FindIndex(rows,row=>row.Id==rows[index].Id)!=index)
                        throw new FormatException(I18n.Diagnostic("This server cannot distinguish repeated titles in the current queue position.", "807c0baa01af"));
                    endpoint=indexed?"savePlayQueueByIndex":"savePlayQueue";arguments.AddRange(rows.Select(row=>("id",row.Id)));
                    arguments.Add((indexed?"currentIndex":"current",indexed?index.ToString(CultureInfo.InvariantCulture):rows[index].Id));
                    arguments.Add(("position",position.ToString(CultureInfo.InvariantCulture)));break;
                case "bookmark-save":
                    RequireTracks();if(rows.Length!=1||request.PositionMs==null)throw new FormatException(I18n.Diagnostic("Specify a title and bookmark position.", "3a993e3ba1e2"));
                    endpoint="createBookmark";arguments.Add(("id",rows[0].Id));
                    arguments.Add(("position",PlaybackPosition(request.PositionMs,rows[0]).ToString(CultureInfo.InvariantCulture)));
                    arguments.Add(("comment",SubsonicText(request.Title,256)));break;
                case "bookmark-delete":
                    RequireTracks();if(rows.Length!=1||reviewed.View!="bookmarks"||rows[0].BookmarkMs==null)
                        throw new FormatException(I18n.Diagnostic("Select the exact bookmark.", "d95777026bd6"));
                    endpoint="deleteBookmark";arguments.Add(("id",rows[0].Id));break;
                case "create-playlist":
                    RequireTracks();endpoint="createPlaylist";
                    string title=SubsonicText(request.Title,120).Trim();if(title.Length==0)throw new FormatException(I18n.Diagnostic("Enter a name for the playlist.", "3bc91a589909"));
                    arguments.Add(("name",title));arguments.AddRange(rows.Select(row=>("songId",row.Id)));break;
                case "playlist-remove":
                    RequireTracks();if(reviewed.View!="playlist"||reviewed.Parent==null)throw new FormatException(I18n.Diagnostic("Open the playlist to be processed.", "e14bb98a621c"));
                    endpoint="updatePlaylist";arguments.Add(("playlistId",reviewed.Parent));
                    arguments.AddRange(rows.OrderByDescending(row=>row.Ordinal).Select(row=>("songIndexToRemove",row.Ordinal.ToString(CultureInfo.InvariantCulture))));break;
                case "playlist-add":
                {
                    RequireTracks();string id=SubsonicId(request.Target);
                    var response=await SubsonicCall("getPlaylists",token).ConfigureAwait(false);
                    if(!Rows(Field(Field(response,"playlists"),"playlist")).Any(row=>SubsonicRaw(row,"id")==id))
                        throw new FormatException(I18n.Diagnostic("The exact target playlist is missing.", "38a13dc52cec"));
                    endpoint="updatePlaylist";arguments.Add(("playlistId",id));arguments.AddRange(rows.Select(row=>("songIdToAdd",row.Id)));break;
                }
                case "podcast-fetch":
                    if(rows.Length!=1||rows[0].Kind!="episode")throw new FormatException(I18n.Diagnostic("Select a podcast episode.", "cc7a6df4c027"));
                    endpoint="downloadPodcastEpisode";arguments.Add(("id",rows[0].Id));break;
                case "podcast-refresh":
                    if(rows.Length!=0)throw new FormatException(I18n.Diagnostic("Run podcast update without title selection.", "773f94f1e83e"));
                    endpoint="refreshPodcasts";break;
                default:throw new FormatException(I18n.Diagnostic("Unknown music server action.", "bebee42e1278"));
            }
            bool form=HasSubsonicExtension(await SubsonicCapabilities(token).ConfigureAwait(false),"formPost");
            await SubsonicJsonCall(endpoint,token,form,arguments.ToArray()).ConfigureAwait(false);
        }
        private static long PlaybackPosition(long? requested,SubsonicRow row)
        {
            long position=requested??0;
            if(position<0||position>604800000||row.DurationSeconds is long duration&&duration<=604800&&position>duration*1000)
                throw new FormatException(I18n.Diagnostic("The position is outside the music title.", "46ae3775fbfd"));
            return position;
        }
        private static string? LyricText(JsonElement node,string key,int limit)
        {
            var value=Field(node,key);
            if(value.ValueKind!=JsonValueKind.String)return null;
            string? raw=value.GetString();
            if(raw==null||raw.Length>limit)return null;
            return new string(raw.Where(ch=>!char.IsControl(ch)||ch is '\r' or '\n' or '\t').ToArray());
        }
        internal async Task<SubsonicLyricsResult> SubsonicLyrics(SubsonicRow row,CancellationToken token)
        {
            var capabilities=await SubsonicCapabilities(token).ConfigureAwait(false);
            var result=new List<SubsonicLyricsTrack>();
            if(HasSubsonicExtension(capabilities,"songLyrics")||HasSubsonicExtension(capabilities,"songLyrics",2))
            {
                var answer=await SubsonicCall("getLyricsBySongId",token,("id",row.Id)).ConfigureAwait(false);
                foreach(var track in Rows(Field(Field(answer,"lyricsList"),"structuredLyrics")).Take(16))
                {
                    bool synced=Field(track,"synced").ValueKind==JsonValueKind.True;
                    long offset=0;
                    var value=Field(track,"offset");
                    if(value.ValueKind==JsonValueKind.Number&&value.TryGetInt64(out long parsed))offset=Math.Clamp(parsed,-604800000,604800000);
                    var rows=new List<SubsonicLyricLine>();int total=0;
                    foreach(var line in Rows(Field(track,"line")).Take(4096))
                    {
                        string? lyric=LyricText(line,"value",4096);
                        if(lyric==null)continue;
                        long? start=SubsonicNumber(line,"start");
                        if(start>604800000)continue;
                        if(synced&&start==null)continue;
                        if(total+lyric.Length>256*1024)break;
                        rows.Add(new(lyric,start));total+=lyric.Length;
                    }
                    if(rows.Count==0)continue;
                    if(synced)rows=rows.OrderBy(line=>line.StartMs).ToList();
                    result.Add(new(SubsonicString(track,"lang") is string language&&language!="xxx"?language:"und",synced,offset,
                        SubsonicString(track,"displayTitle"),SubsonicString(track,"displayArtist"),rows.ToArray()));
                }
            }
            if(result.Count==0&&row.Artist is {Length:>0} artist)
            {
                try
                {
                    var answer=await SubsonicCall("getLyrics",token,("artist",artist),("title",row.Title)).ConfigureAwait(false);
                    var lyrics=Field(answer,"lyrics");
                    if(LyricText(lyrics,"value",256*1024) is string text&&text.Length>0)
                        result.Add(new("und",false,0,SubsonicString(lyrics,"title"),SubsonicString(lyrics,"artist"),
                            text.Replace("\r\n","\n").Replace('\r','\n').Split('\n').Take(4096).Select(line=>new SubsonicLyricLine(line)).ToArray()));
                }
                catch(SubsonicApiError failure)when(failure.Status is 404 or 405 or 501||failure.Code is 0 or 70){}
            }
            return new(row.Title,result.ToArray());
        }
        internal async Task<bool> PlayLibraryWithSubsonicReport(TheaterItem item,BroadcastSink sink,Action validate,Action validateReport,CancellationToken token,
            string audioFormat="raw",int audioBitrate=0,int startPositionMs=0)
        {
            using var end=CancellationTokenSource.CreateLinkedTokenSource(token);
            Task reporter=SubsonicReportLoop(item,sink,validateReport,end.Token);
            try
            {
                bool played=await PlayLibrary(item,sink,validate,token,audioFormat,audioBitrate,startPositionMs).ConfigureAwait(false);
                // A completed transfer can still have audio queued in the decoder.
                // Publish EOF before waiting for the actual playback to finish.
                sink.Complete();
                await reporter.WaitAsync(token).ConfigureAwait(false);
                return played;
            }
            finally
            {
                await end.CancelAsync().ConfigureAwait(false);
                await reporter.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
        private async Task SubsonicReportLoop(TheaterItem item,BroadcastSink sink,Action validate,CancellationToken token)
        {
            bool reporting=false,form=false;string? prior=null;long sentAt=0;
            string mediaId=SubsonicId(item.Id);
            async Task Report(string state,long position,CancellationToken ct)
            {
                validate();
                using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);deadline.CancelAfter(TimeSpan.FromSeconds(4));
                await SubsonicJsonCall("reportPlayback",deadline.Token,form,[("mediaId",mediaId),("mediaType","song"),
                    ("positionMs",Math.Clamp(position,0,604800000).ToString(CultureInfo.InvariantCulture)),("state",state),
                    ("playbackRate","1")]).ConfigureAwait(false);
            }
            try
            {
                var extensions=await SubsonicCapabilities(token).ConfigureAwait(false);
                if(!HasSubsonicExtension(extensions,"playbackReport"))return;
                form=HasSubsonicExtension(extensions,"formPost");
                while(!token.IsCancellationRequested&&!sink.HasEndedPlayback)
                {
                    if(sink.LastPlayback is {} feedback)
                    {
                        if(!reporting){await Report("starting",feedback.PositionMs,token).ConfigureAwait(false);reporting=true;}
                        string state=feedback.Paused?"paused":"playing";
                        if(prior!=state||Environment.TickCount64-sentAt>=15000)
                        {
                            await Report(state,feedback.PositionMs,token).ConfigureAwait(false);
                            prior=state;sentAt=Environment.TickCount64;
                        }
                    }
                    await Task.Delay(500,token).ConfigureAwait(false);
                }
            }
            catch(Exception error)when(error is IOException or HttpRequestException or OperationCanceledException or FormatException or JsonException){}
            finally
            {
                if(reporting&&sink.LastPlayback is {} feedback)
                {
                    try{await Report("stopped",feedback.PositionMs,CancellationToken.None).ConfigureAwait(false);}
                    catch(Exception error)when(error is IOException or HttpRequestException or OperationCanceledException or FormatException or JsonException or ObjectDisposedException){}
                }
            }
        }
        internal async Task<SubsonicPage> SubsonicFreshRandom(SubsonicPage reviewed,string[] selection,CancellationToken token)
        {
            if(selection.Length>200||selection.Distinct(StringComparer.Ordinal).Count()!=selection.Length)
                throw new FormatException(I18n.Diagnostic("Check the music selection.", "684f989a9d88"));
            var rows=new List<SubsonicRow>();
            foreach(string key in selection)
            {
                var prior=SubsonicTarget(reviewed,key);
                var reply=await SubsonicCall("getSong",token,("id",prior.Id)).ConfigureAwait(false);
                if(SubsonicRowOf(Field(reply,"song"),"audio",prior.Ordinal) is not {} row||row!=prior)
                    throw new IOException(I18n.Diagnostic("The selected random title has been changed.", "1dfdf4489e4b"));
                rows.Add(row);
            }
            return reviewed with{Rows=rows.ToArray()};
        }
        internal async Task<(byte[] Data,string Mime)> SubsonicArtwork(SubsonicRow row,int size,CancellationToken token)
        {
            if(row.CoverId is not string cover)
                throw new IOException(I18n.Diagnostic("The music server does not report a suitable cover.", "8a27d3401d4e"));
            using var message=new HttpRequestMessage(HttpMethod.Get,SubsonicAddress("getCoverArt",[("id",cover),("size",size.ToString(CultureInfo.InvariantCulture))]));
            message.Options.Set(Transport.NoRedirect,true);
            using var reply=await http.SendAsync(message,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
            if(!reply.IsSuccessStatusCode)throw new IOException(I18n.Diagnostic("Music covers could not be loaded.", "1c568e6850c5"));
            string mime=reply.Content.Headers.ContentType?.MediaType??"";
            await using var input=await reply.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            byte[] data=await Torrent.ReadBounded(input,4*1024*1024,token).ConfigureAwait(false);
            bool jpeg=data.Length>=3&&data[0]==0xff&&data[1]==0xd8&&data[2]==0xff;
            bool png=data.AsSpan().StartsWith(new byte[]{137,80,78,71,13,10,26,10});
            if(!(jpeg&&(mime is "image/jpeg" or "image/jpg" or "application/octet-stream" or "")||
                png&&(mime is "image/png" or "application/octet-stream" or "")))
                throw new IOException(I18n.Diagnostic("Music Server did not provide a valid JPEG or PNG cover.", "49fb03f11a8a"));
            return(data,jpeg?"image/jpeg":"image/png");
        }
    }
}
