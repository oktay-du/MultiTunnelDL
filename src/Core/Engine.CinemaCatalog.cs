using System.Globalization;
using System.Net.Http;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record CinemaCatalogRequest(string Name,string? Route=null,string Mode="libraries",
    string? Parent=null,string? ParentRevision=null,string? Query=null,int Offset=0,int Limit=50,bool Confirm=false);
public sealed record CinemaCatalogRow(string Id,string Title,string Kind,bool Container,bool Playable,
    string? Subtitle=null,int? Year=null,string? Description=null,string[]? Genres=null,string[]? Cast=null,
    long? DurationMs=null,long? ResumeMs=null,bool? Played=null,bool? Favorite=null,int? ChildCount=null,
    string? LibraryType=null);
public sealed record CinemaCatalogPage(string Service,string Kind,string Mode,string? Parent,string? Query,int Offset,
    int? Total,int? NextOffset,CinemaCatalogRow[] Rows,string Revision,string Connection,bool CanFavorite,bool CanSetPlayed);
public sealed record CinemaCatalogAction(string Name,string? Route,string PageRevision,string Item,string Action,bool Value,
    string? Revision=null,bool Confirm=false);
public sealed record CinemaCatalogActionReview(string Service,string Item,string Title,string Action,bool Value,bool Current,string Revision);
public sealed record CinemaCatalogActionResult(bool Applied,bool Verified,CinemaCatalogRow? Row,string? Issue=null);

public sealed partial class Engine
{
    private sealed record CinemaCatalogEntry(string Profile,Service Service,CinemaCatalogRequest Request,CinemaCatalogPage Page,DateTimeOffset Until);
    private sealed record CinemaCatalogChange(CinemaCatalogAction Request,CinemaCatalogEntry Entry,CinemaCatalogRow Row,DateTimeOffset Until);
    private readonly Dictionary<string,CinemaCatalogEntry> cinemaCatalogPages=new();
    private readonly Dictionary<string,CinemaCatalogChange> cinemaCatalogChanges=new();
    private static bool CinemaCatalogKind(string kind)=>kind is "jellyfin" or "emby" or "plex";

    private CinemaCatalogEntry CatalogEntry(string name,string? route,string revision)
    {
        if(!cinemaCatalogPages.TryGetValue(revision,out var entry)||entry.Until<=DateTimeOffset.UtcNow||
            entry.Service.Name!=name||entry.Request.Route!=route||GetService(name)!=entry.Service)
            throw new FormatException(I18n.Diagnostic("Reload the selected media library.", "69e62c6c03cf"));
        TvLibrary.Require(entry.Profile);return entry;
    }

    public async Task<CinemaCatalogPage> BrowseCinemaCatalog(CinemaCatalogRequest request,CancellationToken token)
    {
        TvLibrary.Require();
        if(!request.Confirm||offlineFixture||request.Mode is not ("libraries" or "children" or "search" or "recent" or "continue" or "favorites")||
            request.Offset is <0 or >100000||request.Limit is <1 or >100||
            request.Query?.Length>180||request.Query?.Any(char.IsControl)==true||
            (request.Mode=="search")!=!string.IsNullOrWhiteSpace(request.Query)||
            (request.Parent==null)!=(request.ParentRevision==null)||
            (request.Mode=="children"&&request.Parent==null)||request.Mode is not ("children" or "search")&&request.Parent!=null)
            throw new FormatException(I18n.Diagnostic("Specify a confirmed library selection, search text and page size.", "10f26b942879"));
        var service=GetService(request.Name);
        if(!CinemaCatalogKind(service.Kind))throw new FormatException(I18n.Diagnostic("Jellyfin, Emby or Plex.", "dc222d8ecb18"));
        CinemaCatalogRow? parent=null;
        string profile=Storage.Root;
        lock(gate)
        {
            if(request.ParentRevision!=null)
            {
                var entry=CatalogEntry(request.Name,request.Route,request.ParentRevision);
                parent=entry.Page.Rows.SingleOrDefault(row=>row.Id==request.Parent&&row.Container)??
                    throw new FormatException(I18n.Diagnostic("The folder does not belong to the library page displayed.", "887e8e7c2862"));
            }
        }
        var raw=await WithCinema(service,request.Route,token,(client,ct)=>client.ReadCatalog(request,parent,ct)).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        lock(gate)
        {
            TvLibrary.Require(profile);
            if(GetService(service.Name)!=service)throw new FormatException(I18n.Diagnostic("The media server was changed during retrieval.", "caac6f33188e"));
            var items=raw.Rows.Where(row=>row.Playable).Select(row=>new TheaterItem(row.Id,row.Title,row.Kind,
                string.Join(" · ",new[]{row.Subtitle,row.Year?.ToString(CultureInfo.InvariantCulture)}.Where(x=>!string.IsNullOrEmpty(x))))).ToArray();
            var browse=RememberTheaterBrowse(profile,service,request.Route,new([],items,service.Kind));
            var page=raw with{Revision=browse.Revision!,Connection=browse.Connection!};
            var now=DateTimeOffset.UtcNow;
            foreach(string key in cinemaCatalogPages.Where(item=>item.Value.Until<=now).Select(item=>item.Key).ToArray())
                cinemaCatalogPages.Remove(key);
            if(cinemaCatalogPages.Count>=32)cinemaCatalogPages.Remove(cinemaCatalogPages.MinBy(item=>item.Value.Until).Key);
            cinemaCatalogPages[page.Revision]=new(profile,service,request,page,now.AddMinutes(15));
            return page;
        }
    }

    public CinemaCatalogActionReview PreviewCinemaCatalogAction(CinemaCatalogAction request)
    {
        lock(gate)
        {
            var entry=CatalogEntry(request.Name,request.Route,request.PageRevision);
            var row=entry.Page.Rows.SingleOrDefault(item=>item.Id==request.Item)??
                throw new FormatException(I18n.Diagnostic("The title does not belong to the selected library page.", "e83c8bd3a3b7"));
            bool current=request.Action switch
            {
                "favorite" when entry.Page.CanFavorite&&row.Favorite is bool favorite=>favorite,
                "played" when entry.Page.CanSetPlayed&&row.Playable&&row.Played is bool played=>played,
                _=>throw new FormatException(I18n.Diagnostic("This media library does not report the selected user status.", "a12e39c7ea0b"))
            };
            var now=DateTimeOffset.UtcNow;
            foreach(string key in cinemaCatalogChanges.Where(item=>item.Value.Until<=now).Select(item=>item.Key).ToArray())
                cinemaCatalogChanges.Remove(key);
            if(cinemaCatalogChanges.Count>=48)cinemaCatalogChanges.Remove(cinemaCatalogChanges.MinBy(item=>item.Value.Until).Key);
            string revision=Guid.NewGuid().ToString("N");
            cinemaCatalogChanges[revision]=new(request with{Revision=null,Confirm=false},entry,row,now.AddMinutes(2));
            return new(request.Name,row.Id,row.Title,request.Action,request.Value,current,revision);
        }
    }
    public async Task<CinemaCatalogActionResult> ApplyCinemaCatalogAction(CinemaCatalogAction request,CancellationToken token)
    {
        CinemaCatalogChange reviewed;
        lock(gate)
        {
            if(!request.Confirm||request.Revision==null||!cinemaCatalogChanges.TryGetValue(request.Revision,out var found)||
                found.Until<=DateTimeOffset.UtcNow||found.Request!=(request with{Revision=null,Confirm=false}))
                throw new FormatException(I18n.Diagnostic("Re-check and confirm the user status.", "dab0bf3d6448"));
            _=CatalogEntry(request.Name,request.Route,request.PageRevision);
            cinemaCatalogChanges.Remove(request.Revision);reviewed=found;
        }
        void Validate()
        {
            TvLibrary.Require(reviewed.Entry.Profile);
            RequireNetworkAction("https","offer");
            if(GetService(request.Name)!=reviewed.Entry.Service)
                throw new IOException(I18n.Diagnostic("The user profile of the media server has been changed.", "4c4c0d6a218b"));
        }
        Validate();
        return await WithCinema(reviewed.Entry.Service,request.Route,token,(client,ct)=>
            client.ChangeCatalogState(reviewed.Row,request,Validate,ct)).ConfigureAwait(false);
    }

    private sealed partial class CinemaClient
    {
        private static long? CatalogNumber(JsonElement data,string key)
        {
            var field=Field(data,key);
            if(field.ValueKind==JsonValueKind.Number&&field.TryGetInt64(out long number)&&number>=0)return number;
            return field.ValueKind==JsonValueKind.String&&long.TryParse(field.GetString(),NumberStyles.None,
                CultureInfo.InvariantCulture,out long parsed)&&parsed>=0?parsed:null;
        }
        private static bool? CatalogFlag(JsonElement data,string key)=>Field(data,key).ValueKind switch
        {
            JsonValueKind.True=>true,JsonValueKind.False=>false,_=>null
        };
        private static string? OptionalText(JsonElement data,string key,int maximum=192)
        {
            string value=TvLibrary.Title(Field(data,key).ToString(),maximum);
            return value.Length==0?null:value;
        }
        private static int? SmallNumber(long? value)=>value is >=0 and <=int.MaxValue?(int)value.Value:null;
        private static string[] Labels(JsonElement data,string key,string? property=null)=>Rows(Field(data,key)).Select(row=>
            TvLibrary.Title(property==null?row.ToString():Field(row,property).ToString(),150)).Where(value=>value.Length>0)
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(24).ToArray();

        private CinemaCatalogRow? ReadCatalogRow(JsonElement entry,bool library=false)
        {
            bool plex=Kind=="plex";
            string identifier=Text(entry,plex?(library?"key":"ratingKey"):"Id");
            string title=Text(entry,plex?"title":"Name");
            if(identifier.Length==0||title.Length==0)return null;
            try{_=Id(identifier);}
            catch(FormatException){return null;}
            string kind=Text(entry,plex?"type":"Type").ToLowerInvariant();
            bool container=library||CatalogFlag(entry,"IsFolder")==true||kind is ("series" or "show" or "season" or
                "musicalbum" or "album" or "musicartist" or "artist" or "collectionfolder" or "userview" or "folder" or
                "boxset" or "collection" or "playlist");
            bool playable=!container&&kind is ("movie" or "episode" or "audio" or "track" or "clip");
            if(!container&&!playable)return null;
            var user=Field(entry,"UserData");
            long? duration=CatalogNumber(entry,plex?"duration":"RunTimeTicks");
            long? resume=plex?CatalogNumber(entry,"viewOffset"):CatalogNumber(user,"PlaybackPositionTicks");
            if(!plex){duration/=10000;resume/=10000;}
            bool? played=CatalogFlag(user,"Played");
            if(plex)played=CatalogNumber(entry,"viewCount") is long count?count>0:playable?false:null;
            string? subtitle=OptionalText(entry,plex?"grandparentTitle":"SeriesName")??
                OptionalText(entry,plex?"parentTitle":"Album");
            return new(identifier,title,library?"library":kind,container,playable,subtitle,
                SmallNumber(CatalogNumber(entry,plex?"year":"ProductionYear")),
                OptionalText(entry,plex?"summary":"Overview",1800),
                Labels(entry,plex?"Genre":"Genres",plex?"tag":null),
                Labels(entry,plex?"Role":"People",plex?"tag":"Name"),duration,resume,played,
                plex?null:CatalogFlag(user,"IsFavorite"),SmallNumber(CatalogNumber(entry,plex?"childCount":"ChildCount")),
                library?kind:null);
        }

        internal async Task<CinemaCatalogPage> ReadCatalog(CinemaCatalogRequest request,CinemaCatalogRow? parent,CancellationToken token)
        {
            bool plex=Kind=="plex",personal=!string.IsNullOrWhiteSpace(service.User);
            if(request.Mode=="favorites"&&(plex||!personal)||request.Mode=="continue"&&!plex&&!personal)
                throw new FormatException(I18n.Diagnostic("A stored server user is required for this personal library area.", "4dfe925ec0f1"));
            string escape(string value)=>Uri.EscapeDataString(value);
            string offset=request.Offset.ToString(CultureInfo.InvariantCulture),limit=request.Limit.ToString(CultureInfo.InvariantCulture);
            string? totalKey=null;JsonElement[] values;
            bool localPage=false,library=request.Mode=="libraries";
            JsonElement payload;
            if(!plex)
            {
                string user=personal?"Users/"+Id(service.User)+"/":"";
                string paging=$"StartIndex={offset}&Limit={limit}&EnableTotalRecordCount=true&Fields=Overview,Genres,People,ChildCount";
                string media="IncludeItemTypes=Movie,Series,Season,Episode,Audio,MusicAlbum,MusicArtist,BoxSet,Playlist,Folder";
                string path;
                if(library)
                {
                    path=personal?user+"Views":"Items?Recursive=false&IncludeItemTypes=CollectionFolder,UserView";
                    localPage=true;
                }
                else if(request.Mode=="continue")
                    path=user+"Items/Resume?"+paging+"&MediaTypes=Video,Audio";
                else
                {
                    path=user+"Items?"+paging;
                    if(request.Mode=="children")path+="&Recursive=false&SortBy=SortName&ParentId="+escape(Id(parent!.Id));
                    else
                    {
                        path+="&Recursive=true&"+media;
                        if(request.Mode=="search")path+="&SortBy=SortName&SearchTerm="+escape(request.Query!.Trim())+
                            (parent==null?"":"&ParentId="+escape(Id(parent.Id)));
                        else if(request.Mode=="favorites")path+="&Filters=IsFavorite&SortBy=SortName";
                        else path+="&SortBy=DateCreated&SortOrder=Descending";
                    }
                }
                payload=await Request(path,token).ConfigureAwait(false);
                values=Rows(Field(payload,"Items")).ToArray();totalKey="TotalRecordCount";
            }
            else
            {
                string paging=$"X-Plex-Container-Start={offset}&X-Plex-Container-Size={limit}";
                string path=request.Mode switch
                {
                    "libraries"=>"library/sections",
                    "children"=>parent!.Kind=="library"?"library/sections/"+Id(parent.Id)+"/all?"+paging:
                        "library/metadata/"+Id(parent.Id)+"/children?"+paging,
                    "search" when parent?.Kind=="library"=>"library/sections/"+Id(parent.Id)+"/all?"+paging+"&title="+escape(request.Query!.Trim()),
                    "search"=>"hubs/search?query="+escape(request.Query!.Trim())+"&limit=100&includeExternalMedia=0",
                    "continue"=>"library/onDeck?"+paging,
                    _=>"library/recentlyAdded?"+paging
                };
                if(request.Mode=="search"&&parent!=null&&parent.Kind!="library")
                    throw new FormatException(I18n.Diagnostic("Perform Plex search within a library or as a total search.", "d4de858ceb29"));
                payload=Field(await Request(path,token).ConfigureAwait(false),"MediaContainer");
                if(library){values=Rows(Field(payload,"Directory")).ToArray();localPage=true;}
                else if(request.Mode=="search"&&parent==null)
                {
                    values=Rows(Field(payload,"Hub")).SelectMany(hub=>Rows(Field(hub,"Metadata"))).Take(1000).ToArray();
                    localPage=true;
                }
                else {values=Rows(Field(payload,"Metadata")).ToArray();totalKey="totalSize";}
            }
            int? total=localPage?values.Length:totalKey==null?null:SmallNumber(CatalogNumber(payload,totalKey));
            var selected=localPage?values.Skip(request.Offset).Take(request.Limit).ToArray():values.Take(request.Limit).ToArray();
            var rows=selected.Select(row=>ReadCatalogRow(row,library)).OfType<CinemaCatalogRow>()
                .DistinctBy(row=>row.Id,StringComparer.Ordinal).ToArray();
            int next=request.Offset+selected.Length;
            int? nextOffset=selected.Length>0&&(total.HasValue?next<total.Value:selected.Length==request.Limit)?next:null;
            return new(service.Name,Kind,request.Mode,request.Parent,request.Query,request.Offset,total,nextOffset,rows,"","",
                !plex&&personal,plex||personal);
        }
        private async Task<CinemaCatalogRow> ReadCatalogItem(CinemaCatalogRow row,CancellationToken token)
        {
            JsonElement payload;
            if(Kind=="plex")
                payload=Rows(Field(Field(await Request("library/metadata/"+Id(row.Id),token).ConfigureAwait(false),"MediaContainer"),"Metadata")).FirstOrDefault();
            else
                payload=await Request("Users/"+Id(service.User)+"/Items/"+Id(row.Id),token).ConfigureAwait(false);
            var current=ReadCatalogRow(payload);
            if(current?.Id!=row.Id)throw new IOException(I18n.Diagnostic("The media server no longer reports the selected entry.", "4ab0ffd921c0"));
            return current;
        }
        private async Task<System.Net.HttpStatusCode> CatalogCommand(string path,HttpMethod method,CancellationToken token,object? body=null)
        {
            var address=Services.Child(root,path);
            if(address.Authority!=root.Authority||address.Scheme!=root.Scheme)
                throw new FormatException(I18n.Diagnostic("Different media server address.", "fbac937cad53"));
            using var outbound=new HttpRequestMessage(method,address);
            outbound.Options.Set(Transport.NoRedirect,true);
            Authenticate(outbound);
            if(body!=null)outbound.Content=new StringContent(JsonSerializer.Serialize(body),System.Text.Encoding.UTF8,"application/json");
            using var reply=await http.SendAsync(outbound,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
            return reply.StatusCode;
        }
        internal async Task<CinemaCatalogActionResult> ChangeCatalogState(CinemaCatalogRow row,CinemaCatalogAction request,
            Action validate,CancellationToken token)
        {
            validate();
            var current=await ReadCatalogItem(row,token).ConfigureAwait(false);
            bool? value=request.Action=="favorite"?current.Favorite:current.Played;
            if(value==null)throw new IOException(I18n.Diagnostic("The server does not report this user status.", "4703551b26ec"));
            if(value==request.Value)return new(false,true,current);
            validate();
            if(Kind=="plex")
            {
                if(request.Action!="played")throw new FormatException(I18n.Diagnostic("Plex does not report a favorite status here.", "a7cbde9f5d9d"));
                string endpoint=request.Value?":/scrobble":":/unscrobble";
                var status=await CatalogCommand(endpoint+"?key="+Uri.EscapeDataString(Id(row.Id))+"&identifier=com.plexapp.plugins.library",
                    HttpMethod.Get,token).ConfigureAwait(false);
                if((int)status is <200 or >=300)throw new IOException($"{I18n.Diagnostic("Plex is reporting HTTP", "5b3f64275699")} {(int)status}.");
            }
            else
            {
                string endpoint=request.Action=="favorite"?"FavoriteItems":"PlayedItems";
                HttpMethod method=request.Value?HttpMethod.Post:HttpMethod.Delete;
                var status=await CatalogCommand("Users/"+Id(service.User)+"/"+endpoint+"/"+Id(row.Id),method,token).ConfigureAwait(false);
                if(Kind=="jellyfin"&&status is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.MethodNotAllowed)
                {
                    validate();
                    status=await CatalogCommand("User"+endpoint+"/"+Id(row.Id)+"?userId="+Uri.EscapeDataString(Id(service.User)),
                        method,token).ConfigureAwait(false);
                }
                if((int)status is <200 or >=300)throw new IOException($"{I18n.Diagnostic("Media Servers Report HTTP", "3b73b61cf602")} {(int)status}.");
            }
            try
            {
                validate();
                var changed=await ReadCatalogItem(row,token).ConfigureAwait(false);
                bool verified=(request.Action=="favorite"?changed.Favorite:changed.Played)==request.Value;
                return new(true,verified,changed,verified?null:"The server has not yet confirmed the desired status.");
            }
            catch(Exception error)when(error is not OutOfMemoryException and not OperationCanceledException)
            {return new(true,false,null,"Change command confirmed; the new status could not be retrieved yet.");}
        }
    }
}
