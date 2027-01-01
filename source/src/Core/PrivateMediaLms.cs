using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace MultiTunnelDL.Core;

internal static partial class PrivateMediaControl
{
    private const int LmsPageSize=100;
    private sealed record LmsPage(string Player,string Section,string Filter,int Offset)
    {
        internal string Path=>$"player/{Player}/{Section}/{Filter}/{Offset.ToString(CultureInfo.InvariantCulture)}";
    }
    private static string? LmsScalar(JsonElement root,string name)
    {
        var value=Get(root,name);
        return value.ValueKind switch{JsonValueKind.String=>value.GetString(),JsonValueKind.Number=>value.GetRawText(),
            JsonValueKind.True=>"1",JsonValueKind.False=>"0",_=>null};
    }
    private static int? LmsInt(JsonElement root,string name)=>Int(LmsScalar(root,name));
    private static string LmsPlayer(string? value)
    {
        string id=Text(value,96);
        if(id.Length<3||!id.Any(character=>character is ':' or '.'||char.IsAsciiLetter(character))||
            !id.All(character=>char.IsAsciiLetterOrDigit(character)||character is ':' or '.' or '_' or '-' or '%'))
            throw new IOException(I18n.Diagnostic("Invalid Squeezebox game recognition.", "f13101f6eb5e"));
        return id;
    }
    private static string LmsNumber(string? value)
    {
        if(!long.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out long id)||id<0)
            throw new IOException(I18n.Diagnostic("Invalid LMS library identifier.", "7bf7e6fe844a"));
        return id.ToString(CultureInfo.InvariantCulture);
    }
    private static string LmsFavorite(string? value)
    {
        string id=Text(value,128);
        var parts=id.Split('.');
        bool invalid=parts.Select((part,index)=>part.Length==0||part.Length>10||
            !(part.All(char.IsAsciiDigit)||index==0&&part.Length==8&&part.All(char.IsAsciiHexDigit))).Any(result=>result);
        if(id.Length==0||invalid)
            throw new IOException(I18n.Diagnostic("Invalid LMS favourite identifier.", "803c205aacb7"));
        return id;
    }
    private static LmsPage? LmsParse(string? path)
    {
        if(string.IsNullOrWhiteSpace(path)||path=="players")return null;
        var parts=Text(path,300).Split('/');
        if(parts.Length!=5||parts[0]!="player"||!int.TryParse(parts[4],NumberStyles.None,CultureInfo.InvariantCulture,out int offset)||
            offset<0||offset>10000000)throw new FormatException(I18n.Diagnostic("Select a visible LMS page.", "175b047bda8f"));
        string filter=parts[3];
        switch(parts[2])
        {
            case "queue":case "artists":case "albums":case "titles":case "playlists":case "genres":
                if(filter!="-")throw new FormatException(I18n.Diagnostic("Invalid LMS library filter.", "542a923664c3"));break;
            case "artist":case "album":case "playlist":case "genre":filter=LmsNumber(filter);break;
            case "favorites":if(filter!="-")filter=LmsFavorite(filter);break;
            default:throw new FormatException(I18n.Diagnostic("Unknown LMS library page.", "df9e51628bfe"));
        }
        if(parts[1]=="library")
        {
            if(parts[2]=="queue")throw new FormatException(I18n.Diagnostic("Select an LMS player for the queue.", "fd884a10da4c"));
            return new("library",parts[2],filter,offset);
        }
        return new(LmsPlayer(parts[1]),parts[2],filter,offset);
    }
    internal static HttpClient LmsHttp(PrivateMediaProfile profile,LocalLink link,IPAddress peer,Func<bool> allowed)
    {
        var client=Http(profile,link,peer,allowed);
        if(!string.IsNullOrEmpty(profile.Username))
            client.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Basic",
                Convert.ToBase64String(Encoding.UTF8.GetBytes(profile.Username+":"+profile.Password)));
        return client;
    }
    private static async Task<JsonElement> LmsCall(HttpClient client,string? player,Func<bool> allowed,CancellationToken token,params string[] command)
    {
        if(!allowed())throw new IOException(I18n.Diagnostic("LMS media release has been revoked.", "75a8996ef9a2"));
        if(command.Length is <1 or >16||command.Any(item=>item.Length>1024||item.Any(char.IsControl)))throw new FormatException(I18n.Diagnostic("Invalid LMS control command.", "866f9655c8e9"));
        string id=Guid.NewGuid().ToString("N");
        var body=JsonSerializer.SerializeToUtf8Bytes(new{id,method="slim.request",@params=new object[]{player==null?0:player,command}},Storage.Json);
        using var request=new HttpRequestMessage(HttpMethod.Post,"/jsonrpc.js"){Content=new ByteArrayContent(body)};
        request.Content.Headers.ContentType=new MediaTypeHeaderValue("application/json");
        request.Headers.TryAddWithoutValidation("Accept-Encoding","identity");
        using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
        if(response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)throw new IOException(I18n.Diagnostic("LMS refuses to register. Check access data in the profile.", "35d29ae210c3"));
        response.EnsureSuccessStatusCode();
        if(response.Content.Headers.ContentLength>4194304)throw new IOException(I18n.Diagnostic("LMS response is too big.", "ca211b9f13de"));
        await using var stream=await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        byte[] bytes=await Torrent.ReadBounded(stream,4194304,token).ConfigureAwait(false);
        using var doc=JsonDocument.Parse(bytes,new JsonDocumentOptions{MaxDepth=48});
        var root=doc.RootElement;var result=Get(root,"result");
        if(!allowed())throw new IOException(I18n.Diagnostic("LMS media release has been revoked.", "75a8996ef9a2"));
        if(String(root,"id")!=id||Get(root,"error").ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null)||result.ValueKind!=JsonValueKind.Object)
            throw new IOException(I18n.Diagnostic("LMS does not confirm the control command.", "884cdc5cfbd5"));
        if(LmsScalar(result,"error") is {Length:>0} error)throw new IOException("LMS: "+Display(error,160));
        return result.Clone();
    }
    private static string LmsId(string type,string id)=>type+":"+id;
    private static string LmsRowId(PrivateMediaRow row,string type)
    {
        string prefix=type+":";
        if(!row.Id.StartsWith(prefix,StringComparison.Ordinal))throw new FormatException("Invalid LMS selection.");
        return row.Id[prefix.Length..];
    }
    private static string LmsQueueVersion(JsonElement status)
    {
        string stamp=LmsScalar(status,"playlist_timestamp")??"";
        return Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(stamp+"\n"+LmsScalar(status,"playlist_tracks"))).AsSpan(0,12));
    }
    private const string LmsTrackTags="tags:aldgyfoxju";
    private static string? LmsFormat(JsonElement item)
    {
        if(LmsInt(item,"remote")==1||LmsScalar(item,"url") is not {Length:>0} url||!url.StartsWith("file:",StringComparison.OrdinalIgnoreCase))return null;
        string format=(LmsScalar(item,"type")??"").ToLowerInvariant() switch
        {"flc"=>"flac","alc"=>"m4a","mp4"=>"m4a","aif"=>"aiff","wav"=>"wav","ogg"=>"ogg","ops"=>"opus",
            "mpc"=>"mpc","mp2"=>"mp2","mp3"=>"mp3","aac"=>"aac","m4a"=>"m4a","flac"=>"flac","wma"=>"wma","aiff"=>"aiff","opus"=>"opus",_=>""};
        return SupportedFormat(format)?format:null;
    }
    private static PrivateMediaRow LmsTrack(JsonElement item,string id,string type,string path,string? detail=null,string? state=null)
    {
        string? format=LmsFormat(item);long? size=long.TryParse(LmsScalar(item,"filesize"),NumberStyles.None,CultureInfo.InvariantCulture,out long bytes)&&bytes>0?bytes:null;
        return new(type,id,Display(LmsScalar(item,"title")??LmsScalar(item,"track")??id),detail??format,path,State:state,
            DurationMs:Milliseconds(LmsScalar(item,"duration")),Artist:Display(LmsScalar(item,"artist")),Album:Display(LmsScalar(item,"album")),
            Bytes:size,Genre:Display(LmsScalar(item,"genre")),Year:LmsInt(item,"year"),ArtworkCount:LmsInt(item,"coverart"));
    }
    private static async Task<JsonElement[]> LmsPlayers(HttpClient client,Func<bool> allowed,CancellationToken token)
    {
        var result=await LmsCall(client,null,allowed,token,"players","0","128").ConfigureAwait(false);
        var players=ArrayOf(result,"players_loop");
        if(players.Length>128||LmsInt(result,"count")>128)throw new IOException(I18n.Diagnostic("Too many LMS players for local device selection.", "54c33af98271"));
        var ids=players.Select(item=>LmsPlayer(LmsScalar(item,"playerid"))).ToArray();
        if(ids.Distinct(StringComparer.Ordinal).Count()!=ids.Length)throw new IOException(I18n.Diagnostic("Unclear LMS player list.", "773bb1b0f10d"));
        return players;
    }
    internal static async Task<PrivateMediaView> LmsRead(PrivateMediaProfile profile,LocalLink link,IPAddress peer,PrivateMediaBrowseRequest request,
        Func<bool> allowed,CancellationToken token)
    {
        var page=LmsParse(request.Path);string query=Text(request.Query,192).Trim();
        using var client=LmsHttp(profile,link,peer,allowed);
        var players=await LmsPlayers(client,allowed,token).ConfigureAwait(false);
        var rows=new List<PrivateMediaRow>();
        foreach(var item in players)
        {
            string id=LmsPlayer(LmsScalar(item,"playerid"));
            string title=Display(LmsScalar(item,"name")??id),model=Display(LmsScalar(item,"modelname")??LmsScalar(item,"model"));
            rows.Add(new("lms-player",LmsId("player",id),title,model,new LmsPage(id,"queue","-",0).Path,
                State:LmsInt(item,"connected")==0?"disconnected":LmsInt(item,"isplaying")==1?"playing":LmsInt(item,"power")==0?"off":"ready"));
        }
        rows.Add(new("lms-nav","nav:library","Music Library",Parent:new LmsPage("library","titles","-",0).Path));
        if(page==null)return new(profile.Id,profile.Kind,"","connected",rows.ToArray(),"players");
        string? player=page.Player=="library"?null:page.Player;
        JsonElement status=default;string mode="connected";int? volume=null;
        if(player!=null)
        {
            int playerIndex=rows.FindIndex(row=>row.Id==LmsId("player",player));
            if(playerIndex<0)throw new IOException(I18n.Diagnostic("The selected Squeezebox player is no longer known.", "743f39c88fda"));
            status=await LmsCall(client,player,allowed,token,"status",
                page.Section=="queue"?page.Offset.ToString(CultureInfo.InvariantCulture):"-",
                page.Section=="queue"?LmsPageSize.ToString(CultureInfo.InvariantCulture):"1",LmsTrackTags).ConfigureAwait(false);
            if(LmsScalar(status,"player_name")==null&&LmsScalar(status,"player_connected")==null)
                throw new IOException(I18n.Diagnostic("LMS does not report status for the selected player.", "cd2af02f3d41"));
            mode=LmsScalar(status,"mode")??"ready";volume=LmsInt(status,"mixer volume");
            string? sync=Display(LmsScalar(status,"sync_members"),128);
            rows[playerIndex]=rows[playerIndex] with{Volume=volume.HasValue?(int)Math.Min(100,Math.Abs((long)volume.Value)):null,
                Muted=volume.HasValue?volume.Value<0:null,State=mode,Detail=rows[playerIndex].Detail+(string.IsNullOrEmpty(sync)?"":" · "+sync)};
        }
        void Navigation(string section,string label)
        {var next=new LmsPage(page.Player,section,"-",0);rows.Add(new("lms-nav","nav:"+section,label,Parent:next.Path));}
        rows.Add(new("lms-nav","nav:players","All players",Parent:"players"));
        if(player!=null)Navigation("queue","Queue");Navigation("artists","Interpreters");Navigation("albums","Albums");Navigation("titles","Title");
        Navigation("genres","Genres");Navigation("playlists","Playback lists");Navigation("favorites","Favorites");
        int count=0,actual=0;string? current=null;
        if(page.Section=="queue")
        {
            var items=ArrayOf(status,"playlist_loop");actual=items.Length;count=Math.Max(0,LmsInt(status,"playlist_tracks")??0);
            if(actual>LmsPageSize)throw new IOException(I18n.Diagnostic("LMS queue side is too big.", "3b1623c92978"));
            int? currentIndex=LmsInt(status,"playlist_cur_index");string queueVersion=LmsQueueVersion(status);
            rows.Add(new("lms-settings","settings:"+queueVersion,"Wiedergabemodus",Parent:page.Path,State:mode,
                Detail:$"{count} Title · Repeat {LmsInt(status,"playlist repeat")??0} · Shuffle {LmsInt(status,"playlist shuffle")??0}"));
            foreach(var item in items)
            {
                int index=LmsInt(item,"playlist index")??-1;
                if(index<0||index>=count||index<page.Offset||index>=page.Offset+LmsPageSize)throw new IOException(I18n.Diagnostic("Invalid LMS queue index.", "e5997894edad"));
                string track=LmsScalar(item,"id")??"remote";
                string id=$"queue:{index}:{queueVersion}:{LmsNumberOrRemote(track)}";
                rows.Add(LmsTrack(item,id,"lms-queue",page.Path,"Position "+(index+1).ToString(CultureInfo.InvariantCulture),index==currentIndex?"playing":null));
                if(index==currentIndex)current=id;
            }
        }
        else
        {
            string section=page.Section;
            string command=section switch{"artist" or "genre"=>"albums","album"=>"titles","playlist"=>"playlists",_=>section};
            var args=new List<string>();
            if(section=="favorites")args.AddRange(["favorites","items"]);
            else if(section=="playlist")args.AddRange(["playlists","tracks"]);
            else args.Add(command);
            args.Add(page.Offset.ToString(CultureInfo.InvariantCulture));args.Add(LmsPageSize.ToString(CultureInfo.InvariantCulture));
            if(command=="titles"||section=="playlist")args.Add(LmsTrackTags);
            if(section=="album")args.Add("sort:tracknum");
            if(section is "artist" or "genre" or "album" or "playlist")args.Add(section+"_id:"+page.Filter);
            if(section=="favorites"){args.Add("want_url:1");if(page.Filter!="-")args.Add("item_id:"+page.Filter);}
            if(query.Length>0&&section is not ("playlist" or "favorites"))args.Add("search:"+query);
            var result=await LmsCall(client,player,allowed,token,args.ToArray()).ConfigureAwait(false);
            var items=ArrayOf(result,section switch{"favorites"=>"loop_loop","playlist"=>"playlisttracks_loop",_=>command+"_loop"});
            // Some older servers use the same track loop for saved playlists as for title queries.
            if(section=="playlist"&&items.Length==0)items=ArrayOf(result,"titles_loop");
            if(section=="favorites"&&items.Length==0)items=ArrayOf(result,"items_loop");
            count=Math.Max(0,LmsInt(result,"count")??items.Length);actual=items.Length;
            if(actual>LmsPageSize)throw new IOException(I18n.Diagnostic("LMS library page is too big.", "deaf29c8a851"));
            for(int i=0;i<items.Length;i++)
            {
                var item=items[i];
                if(section=="favorites")
                {
                    string id=LmsFavorite(LmsScalar(item,"id"));bool folder=(LmsInt(item,"hasitems")??0)>0;
                    string label=Display(LmsScalar(item,"name")??LmsScalar(item,"title")??id);
                    if(query.Length>0&&!label.Contains(query,StringComparison.CurrentCultureIgnoreCase))continue;
                    string identity=Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(LmsScalar(item,"url")??"")).AsSpan(0,12));
                    rows.Add(new(folder?"lms-favorite-folder":LmsInt(item,"isaudio")==0?"lms-favorite-info":"lms-favorite",LmsId("favorite",id+":"+identity),label,
                        Parent:folder?new LmsPage(page.Player,"favorites",id,0).Path:page.Path));
                }
                else if(command=="titles"||section=="playlist")
                {
                    string id=LmsNumberOrRemote(LmsScalar(item,"id")??"");
                    if(section=="playlist"&&query.Length>0&&!Display(LmsScalar(item,"title")).Contains(query,StringComparison.CurrentCultureIgnoreCase))continue;
                    rows.Add(LmsTrack(item,$"track:{id}:{page.Offset+i}",id is "0" or "remote"?"lms-remote-track":"lms-track",page.Path));
                }
                else
                {
                    string type=command switch{"artists"=>"artist","genres"=>"genre","albums"=>"album","playlists"=>"playlist",
                        _=>throw new IOException(I18n.Diagnostic("Invalid LMS library type.", "9a6aad5deba6"))};
                    string id=LmsNumber(LmsScalar(item,"id"));string label=Display(LmsScalar(item,type)??LmsScalar(item,"name")??id);
                    rows.Add(new("lms-"+type,LmsId(type,id),label,Parent:new LmsPage(page.Player,type,id,0).Path,
                        Artist:Display(LmsScalar(item,"artist")),Year:LmsInt(item,"year")));
                }
            }
        }
        if(page.Offset>0)rows.Add(new("lms-page","page:prev","Previous page",Parent:(page with{Offset=Math.Max(0,page.Offset-LmsPageSize)}).Path));
        if(actual>0&&page.Offset+actual<count)rows.Add(new("lms-page","page:next","Next page",Parent:(page with{Offset=page.Offset+actual}).Path));
        if(rows.GroupBy(item=>(item.Type,item.Id)).Any(group=>group.Count()>1))throw new IOException(I18n.Diagnostic("Unique LMS library entries.", "ba64984bfba5"));
        return new(profile.Id,profile.Kind,"",mode,rows.ToArray(),page.Path,query,Current:current,
            Volume:volume.HasValue?(int)Math.Min(100,Math.Abs((long)volume.Value)):null,PositionMs:Milliseconds(LmsScalar(status,"time")));
    }
    private static string LmsNumberOrRemote(string value)=>long.TryParse(value,NumberStyles.Integer,CultureInfo.InvariantCulture,out long id)&&id>=0?
        id.ToString(CultureInfo.InvariantCulture):"remote";
    internal static bool LmsPlayable(PrivateMediaRow row)=>row.Type=="lms-track"&&row.Detail is {} format&&SupportedFormat(format);
    private static string LmsTrackId(PrivateMediaRow row)
    {
        if(row.Type!="lms-track")throw new FormatException(I18n.Diagnostic("Select a specific LMS title.", "795460d1a6eb"));
        string[] parts=LmsRowId(row,"track").Split(':');
        if(parts.Length!=2||parts[0]=="0")throw new FormatException(I18n.Diagnostic("Invalid LMS title.", "a65152f1d63a"));
        return LmsNumber(parts[0]);
    }
    internal static string LmsFileName(PrivateMediaRow row)
    {
        if(!LmsPlayable(row))throw new FormatException(I18n.Diagnostic("Select a local LMS title with available file format.", "5d3c8023dad7"));
        string id=LmsTrackId(row),title=row.Name;
        foreach(char character in Path.GetInvalidFileNameChars())title=title.Replace(character,'_');
        title=title.Trim().TrimEnd('.');
        if(title.Length==0)title="LMS-"+id;
        return LocalSendProtocol.FileName(title[..Math.Min(title.Length,150)]+"."+row.Detail);
    }
    internal static async Task<(byte[] Bytes,string Mime)> LmsArtwork(PrivateMediaProfile profile,LocalLink link,IPAddress peer,
        PrivateMediaRow row,Func<bool> allowed,CancellationToken token)
    {
        string id=LmsTrackId(row);
        using var client=LmsHttp(profile,link,peer,allowed);
        return await PrivateHttpArtwork(client,"/music/"+id+"/cover.jpg",link,allowed,token).ConfigureAwait(false);
    }
    internal static async Task<(long Bytes,string Hash)> LmsDownload(PrivateMediaProfile profile,LocalLink link,IPAddress peer,
        PrivateMediaRow row,string staging,long maximum,Func<bool> allowed,Action<long,long?> progress,CancellationToken token)
    {
        if(!LmsPlayable(row))throw new FormatException(I18n.Diagnostic("The LMS title does not have a local original file.", "9765edf78155"));
        string id=LmsTrackId(row);
        using var client=LmsHttp(profile,link,peer,allowed);
        return await PrivateHttpDownload(client,"/music/"+id+"/download",link,staging,maximum,row.Bytes,allowed,progress,token).ConfigureAwait(false);
    }
    internal static async Task LmsPlay(PrivateMediaProfile profile,LocalLink link,IPAddress peer,PrivateMediaRow row,
        BroadcastSink sink,Func<bool> allowed,CancellationToken token)
    {
        if(!LmsPlayable(row))throw new FormatException(I18n.Diagnostic("The LMS title does not have a local original file.", "9765edf78155"));
        using var client=LmsHttp(profile,link,peer,allowed);
        await PlayPrivateHttpMedia(client,"/music/"+LmsTrackId(row)+"/download",link,sink,row.Bytes,allowed,token).ConfigureAwait(false);
    }
    internal static async Task LmsApply(PrivateMediaProfile profile,LocalLink link,IPAddress peer,PrivateMediaView review,PrivateMediaView fresh,
        PrivateMediaAction request,Func<bool> allowed,CancellationToken token)
    {
        var selected=review.Rows.SingleOrDefault(row=>row.Id==request.Target)??throw new FormatException(I18n.Diagnostic("Select an LMS player or visible library entry.", "a71aef7fb6d0"));
        var target=Target(review,fresh,selected.Type,selected.Id);
        var page=LmsParse(target.Parent);string player=target.Type=="lms-player"?LmsPlayer(LmsRowId(target,"player")):
            page?.Player??throw new FormatException(I18n.Diagnostic("Select an LMS player.", "4b38d1e4519a"));
        if(player=="library")player=LmsPlayer(LmsRowId(Target(review,fresh,"lms-player",request.Choice),"player"));
        _=Target(review,fresh,"lms-player",LmsId("player",player));
        using var client=LmsHttp(profile,link,peer,allowed);
        string[] command;
        string Bit()=>Toggle(request.Enabled)?"1":"0";
        string Value(int min,int max)=>Range(request.Value,min,max).ToString(CultureInfo.InvariantCulture);
        switch(request.Action)
        {
            case "play":case "pause":case "stop":case "next":case "previous":case "seek":case "volume":case "mute":
            case "power":case "sleep":case "repeat":case "random":case "unsync":case "sync":
            {
                if(target.Type!="lms-player"&&target.Type!="lms-settings")throw new FormatException(I18n.Diagnostic("Select the desired LMS player.", "b157a48ba9ef"));
                command=request.Action switch
                {
                    "play"=>["play"],"pause"=>["pause","1"],"stop"=>["stop"],"next"=>["playlist","index","+1"],
                    "previous"=>["playlist","index","-1"],"seek"=>["time",Value(0,86400)],
                    "volume"=>["mixer","volume",Value(0,100)],"mute"=>["mixer","muting",Bit()],"power"=>["power",Bit()],
                    "sleep"=>["sleep",Value(0,86400)],"repeat"=>["playlist","repeat",Value(0,2)],"random"=>["playlist","shuffle",Value(0,2)],
                    "unsync"=>["sync","-"],"sync"=>["sync",LmsPlayer(LmsRowId(Target(review,fresh,"lms-player",request.Choice),"player"))],
                    _=>throw new FormatException(I18n.Diagnostic("Unknown LMS action.", "df6a6eb3c0b0"))
                };
                if(request.Action=="sync"&&command[1]==player)throw new FormatException(I18n.Diagnostic("Select a second LMS player to synchronize.", "2cc8b6b5c3df"));
                break;
            }
            case "play-index":case "remove":case "move":
            {
                if(target.Type!="lms-queue"||target.Parent==null)throw new FormatException(I18n.Diagnostic("Select a title from the queue.", "cb0c2bc3dcf2"));
                var parts=LmsRowId(target,"queue").Split(':');
                if(parts.Length!=3)throw new FormatException(I18n.Diagnostic("Invalid LMS queue identifier.", "10e3efaeffe2"));
                string index=LmsNumber(parts[0]);
                var current=await LmsCall(client,player,allowed,token,"status",index,"1","tags:aldgy").ConfigureAwait(false);
                var item=ArrayOf(current,"playlist_loop").SingleOrDefault();
                if(LmsQueueVersion(current)!=parts[1]||LmsScalar(item,"playlist index")!=index||
                    LmsNumberOrRemote(LmsScalar(item,"id")??"remote")!=parts[2]||Display(LmsScalar(item,"title")??LmsScalar(item,"track")??target.Id)!=target.Name)
                    throw new IOException(I18n.Diagnostic("LMS queue has changed.", "fb868fa6944a"));
                command=request.Action switch{"play-index"=>["playlist","index",index],"remove"=>["playlist","delete",index],
                    _=>["playlist","move",index,Value(0,Math.Max(0,(LmsInt(current,"playlist_tracks")??1)-1))]};break;
            }
            case "clear-queue":
            {
                if(target.Type!="lms-settings")throw new FormatException(I18n.Diagnostic("Select the queue displayed.", "107e17061d46"));
                var current=await LmsCall(client,player,allowed,token,"status","-","1").ConfigureAwait(false);
                if(target.Id!="settings:"+LmsQueueVersion(current))throw new IOException(I18n.Diagnostic("LMS queue has changed.", "fb868fa6944a"));
                command=["playlist","clear"];break;
            }
            case "add":case "insert":case "play-item":
            {
                string action=request.Action=="play-item"?"load":request.Action;
                string type=target.Type switch{"lms-track"=>"track","lms-album"=>"album","lms-artist"=>"artist",
                    "lms-genre"=>"genre","lms-playlist"=>"playlist","lms-favorite"=>"favorite",_=>throw new FormatException(I18n.Diagnostic("Select an LMS library entry.", "56fd4a5eac09"))};
                string item=LmsRowId(target,type);
                if(type=="favorite")command=["favorites","playlist",action=="load"?"play":action,"item_id:"+LmsFavorite(item.Split(':')[0])];
                else
                {
                    string id=LmsNumber(type=="track"?item.Split(':')[0]:item);
                    if(id=="0")throw new FormatException(I18n.Diagnostic("Select a specific LMS library identifier.", "bba8cd6e1128"));
                    command=["playlistcontrol","cmd:"+action,type+"_id:"+id];
                }
                break;
            }
            default:throw new FormatException(I18n.Diagnostic("This LMS control action is not available.", "74247dfd8678"));
        }
        _=await LmsCall(client,player,allowed,token,command).ConfigureAwait(false);
    }
}
