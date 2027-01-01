using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MultiTunnelDL.Core;

internal sealed partial class DaapLibraryServer
{
    private sealed record LmsGroup(uint Id,string Name,DaapLibraryTrack[] Tracks);
    private static uint LmsStableId(string field,string text)
    {
        uint id=BinaryPrimitives.ReadUInt32BigEndian(SHA256.HashData(Encoding.UTF8.GetBytes(field+"\n"+text.Normalize().ToUpperInvariant())))&0x7fffffff;
        return id==0?1:id;
    }
    private static LmsGroup[] LmsGroups(DaapLibraryTrack[] tracks,string field)
    {
        string Value(DaapLibraryTrack track)=>field switch
        {
            "artist"=>track.AlbumArtist??track.Artist??"Unknown Artist",
            "album"=>track.Album??"Unknown Album",
            "genre"=>track.Genre??"Unknown Genre",
            _=>throw new FormatException("Unknown library field")
        };
        string Key(DaapLibraryTrack track)=>field=="album"?(track.AlbumArtist??track.Artist??"Unknown Artist")+"\n"+Value(track):Value(track);
        var groups=tracks.GroupBy(Key,StringComparer.OrdinalIgnoreCase).Select(group=>new LmsGroup(LmsStableId(field,group.Key),Value(group.First()),
            group.OrderBy(track=>track.Disc??0).ThenBy(track=>track.Track??0).ThenBy(track=>track.Title).ToArray()))
            .OrderBy(item=>item.Name,StringComparer.OrdinalIgnoreCase).ThenBy(item=>item.Id).ToArray();
        if(groups.Select(item=>item.Id).Distinct().Count()!=groups.Length)throw new IOException("Ambiguous local music group");
        return groups;
    }
    private static Dictionary<string,object?> LmsSong(DaapLibraryTrack track,int? index=null)
    {
        string format=track.Format switch{"flac"=>"flc","aiff" or "aif"=>"aif","m4a" or "m4b"=>"m4a",_=>track.Format};
        return SonicMap(("id",track.Id),("title",track.Title),("artist",track.Artist??""),("album",track.Album??""),("genre",track.Genre??""),
            ("year",track.Year),("duration",(track.DurationMs??0)/1000d),("filesize",track.Bytes),("type",format),
            ("url","file:///mtdl/"+track.Id.ToString(CultureInfo.InvariantCulture)+"."+track.Format),("remote",0),
            ("coverart",track.HasArtwork?1:0),("playlist index",index),("tracknum",track.Track),("disc",track.Disc),
            ("bitrate",track.BitrateKbps),("samplerate",track.SampleRate));
    }
    private static int LmsInteger(string? text,int minimum,int maximum)
    {
        if(!int.TryParse(text,NumberStyles.Integer,CultureInfo.InvariantCulture,out int value)||value<minimum||value>maximum)
            throw new FormatException("Invalid LMS number");
        return value;
    }
    private static bool LmsBoolean(string? value)=>value switch{"1"=>true,"0"=>false,_=>throw new FormatException("Expected 0 or 1")};
    private static uint LmsId(string? value)
    {
        if(!uint.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out uint id)||id==0)throw new FormatException("Invalid music ID");
        return id;
    }
    private static string? LmsOption(string[] commands,string key)
    {
        string prefix=key+":";
        var values=commands.Where(item=>item.StartsWith(prefix,StringComparison.Ordinal)).ToArray();
        if(values.Length>1)throw new FormatException("Duplicate LMS option");
        return values.Length==0?null:values[0][prefix.Length..];
    }
    private static string LmsMode(SlimLibraryStatus status)=>status.State switch{"playing" or "buffering"=>"play","paused"=>"pause",_=>"stop"};
    private static bool LmsMatches(string value,string? filter)=>string.IsNullOrWhiteSpace(filter)||value.Contains(filter,StringComparison.OrdinalIgnoreCase);
    private static Dictionary<string,object?> LmsPage<T>(string key,T[] items,int start,int count,Func<T,Dictionary<string,object?>> map)=>
        SonicMap(("count",items.Length),(key,items.Skip(start).Take(count).Select(map).ToArray()));
    private Dictionary<string,object?> LmsPlayers(SlimLibraryStatus status,int start,int count)
    {
        Dictionary<string,object?>[] players=status.PlayerId==null?[]:
        [SonicMap(("playerid",status.PlayerId),("name",status.PlayerName??status.PlayerId),("modelname",status.Model??"SlimProto"),
            ("ip",peer.ToString()),("connected",status.State is "waiting-player" or "closed"?0:1),("isplaying",LmsMode(status)=="play"?1:0),
            ("power",status.Powered?1:0),("canpoweroff",1))];
        return SonicMap(("count",players.Length),("players_loop",players.Skip(start).Take(count).ToArray()));
    }
    private static DaapLibraryTrack[] LmsFilter(DaapLibraryCatalog catalog,string[] command)
    {
        IEnumerable<DaapLibraryTrack> tracks=catalog.Tracks;
        foreach(string field in new[]{"artist","album","genre"})
        {
            if(LmsOption(command,field+"_id") is string raw)
            {
                uint id=LmsId(raw);
                var group=LmsGroups(catalog.Tracks,field).SingleOrDefault(item=>item.Id==id)??throw new FormatException("Music group unavailable");
                var ids=group.Tracks.Select(track=>track.Id).ToHashSet();tracks=tracks.Where(track=>ids.Contains(track.Id));
            }
        }
        if(LmsOption(command,"playlist_id") is string playlistId)
        {
            uint id=LmsId(playlistId);
            var list=catalog.Playlists.SingleOrDefault(item=>item.Id==id)??throw new FormatException("Playlist unavailable");
            var allowed=tracks.ToDictionary(track=>track.Id);
            tracks=list.Tracks.Where(allowed.ContainsKey).Select(id=>allowed[id]);
        }
        if(LmsOption(command,"track_id") is string trackId)
        {
            uint id=LmsId(trackId);tracks=tracks.Where(track=>track.Id==id);
        }
        if(LmsOption(command,"search") is string search)
            tracks=tracks.Where(track=>new[]{track.Title,track.Artist,track.Album,track.Genre}.Any(value=>value!=null&&LmsMatches(value,search)));
        return tracks.ToArray();
    }
    private static Dictionary<string,object?> LmsStatus(DaapLibraryCatalog catalog,SlimLibraryQueue queue,string[] command)
    {
        var status=queue.Status;
        int offset=command.Length>1&&command[1]!="-"?LmsInteger(command[1],0,10000000):Math.Max(0,status.Index??0);
        int count=command.Length>2?LmsInteger(command[2],0,200):1;
        var tracks=catalog.Tracks.ToDictionary(item=>item.Id);
        var songs=queue.Tracks.Skip(offset).Take(count).Where(row=>tracks.ContainsKey(row.TrackId))
            .Select(row=>LmsSong(tracks[row.TrackId],row.Index)).ToArray();
        var current=status.TrackId.HasValue?tracks.GetValueOrDefault(status.TrackId.Value):null;
        return SonicMap(("player_name",status.PlayerName??""),("player_connected",status.State is "waiting-player" or "closed"?0:1),
            ("power",status.Powered?1:0),("mode",LmsMode(status)),("time",status.PositionMs/1000d),("duration",(current?.DurationMs??0)/1000d),
            ("mixer volume",status.Muted?-status.Volume:status.Volume),("mixer muting",status.Muted?1:0),
            ("playlist_tracks",queue.Tracks.Length),("playlist_cur_index",status.Index),("playlist_timestamp",queue.Revision),
            ("playlist repeat",status.Repeat),("playlist shuffle",status.Shuffle),("playlist_loop",songs),("sleep",status.SleepSeconds));
    }
    private async Task<Dictionary<string,object?>> LmsDispatch(string? player,string[] command,CancellationToken token)
    {
        if(slim==null||command.Length==0)throw new FormatException("SlimProto service unavailable");
        DaapLibraryCatalog music=PublicCatalog();var queue=slim.QueueView();var state=queue.Status;
        string verb=command[0];
        int PageStart(int index)=>command.Length>index?LmsInteger(command[index],0,10000000):0;
        int PageCount(int index)=>command.Length>index+1?LmsInteger(command[index+1],0,200):100;
        if(verb=="version")return SonicMap(("_version","9.0.0"),("server","MultiTunnelDL"));
        if(verb=="players")return LmsPlayers(state,PageStart(1),PageCount(1));
        if(verb=="serverstatus")
        {
            var players=LmsPlayers(state,0,100);
            return SonicMap(("version","9.0.0"),("uuid",Id),("info total songs",music.Tracks.Length),
                ("info total albums",LmsGroups(music.Tracks,"album").Length),("info total artists",LmsGroups(music.Tracks,"artist").Length),
                ("player count",players["count"]),("players_loop",players["players_loop"]));
        }
        bool exactPlayer=state.PlayerId!=null&&string.Equals(state.PlayerId,player,StringComparison.OrdinalIgnoreCase);
        if(verb=="status")
        {
            if(!exactPlayer)throw new FormatException("Player unavailable");
            return LmsStatus(music,queue,command);
        }
        if(verb is "artists" or "albums" or "genres")
        {
            string field=verb switch{"artists"=>"artist","albums"=>"album",_=>"genre"};
            var selected=LmsFilter(music,command);
            var selection=selected.Select(track=>track.Id).ToHashSet();
            var groups=LmsGroups(music.Tracks,field).Where(group=>group.Tracks.Any(track=>selection.Contains(track.Id))&&
                LmsMatches(group.Name,LmsOption(command,"search"))).ToArray();
            return LmsPage(verb+"_loop",groups,PageStart(1),PageCount(1),group=>
                SonicMap(("id",group.Id),(field,group.Name),("artist",field=="album"?group.Tracks.First().Artist:null),("year",group.Tracks.First().Year)));
        }
        if(verb=="titles")
        {
            var tracks=LmsFilter(music,command);
            if(LmsOption(command,"sort")=="tracknum")tracks=tracks.OrderBy(track=>track.Disc??0).ThenBy(track=>track.Track??0).ToArray();
            return LmsPage("titles_loop",tracks,PageStart(1),PageCount(1),track=>LmsSong(track));
        }
        if(verb=="playlists")
        {
            if(command.ElementAtOrDefault(1)=="tracks")
                return LmsPage("playlisttracks_loop",LmsFilter(music,command),PageStart(2),PageCount(2),track=>LmsSong(track));
            var lists=music.Playlists.Where(list=>LmsMatches(list.Name,LmsOption(command,"search"))).ToArray();
            return LmsPage("playlists_loop",lists,PageStart(1),PageCount(1),list=>SonicMap(("id",list.Id),("playlist",list.Name)));
        }
        if(verb=="favorites"&&command.ElementAtOrDefault(1)=="items")
            return SonicMap(("count",0),("loop_loop",Array.Empty<object>()));
        if(command.Length==2&&command[1]=="?")
        {
            if(verb=="playercount")return SonicMap(("_playercount",state.PlayerId==null?0:1));
            if(!exactPlayer)throw new FormatException("Player unavailable");
            return verb switch
            {
                "mode"=>SonicMap(("_mode",LmsMode(state))),"time"=>SonicMap(("_time",state.PositionMs/1000d)),
                "power"=>SonicMap(("_power",state.Powered?1:0)),"sleep"=>SonicMap(("_sleep",state.SleepSeconds)),
                _=>throw new FormatException("Unknown LMS query")
            };
        }
        if(!review.LmsControl||!exactPlayer)throw new FormatException("Remote playback control is unavailable");
        if(verb=="playlistcontrol"&&!new[]{"artist_id","album_id","genre_id","playlist_id","track_id"}.Any(key=>LmsOption(command,key)!=null))
            throw new FormatException("Select a music group, playlist or track");
        string? first=command.ElementAtOrDefault(1),second=command.ElementAtOrDefault(2);
        SlimLibraryAction Action(string action,uint[]? tracks=null,int? index=null,int? target=null,int? seconds=null,int? volume=null,int? mode=null,bool? enabled=null)=>
            new(Id,queue.Revision,action,tracks,index,target,seconds,volume,mode,enabled,true);
        SlimLibraryAction operation=verb switch
        {
            "play"=>Action("play"),"pause"=>Action(first=="0"||first==null&&state.State=="paused"?"resume":"pause"),
            "stop"=>Action("stop"),"time"=>Action("seek",seconds:LmsInteger(first,0,86400)),
            "power"=>Action("power",enabled:LmsBoolean(first)),"sleep"=>Action("sleep",seconds:LmsInteger(first,0,86400)),
            "mixer" when first=="volume"=>Action("volume",volume:LmsInteger(second,0,100)),
            "mixer" when first=="muting"=>Action("mute",enabled:LmsBoolean(second)),
            "playlist" when first=="index"&&second=="+1"=>Action("next"),
            "playlist" when first=="index"&&second=="-1"=>Action("previous"),
            "playlist" when first=="index"=>Action("play",index:LmsInteger(second,0,1023)),
            "playlist" when first=="delete"=>Action("remove",index:LmsInteger(second,0,1023)),
            "playlist" when first=="move"=>Action("move",index:LmsInteger(second,0,1023),target:LmsInteger(command.ElementAtOrDefault(3),0,1023)),
            "playlist" when first=="clear"=>Action("clear"),
            "playlist" when first=="repeat"||first=="shuffle"=>Action(first,mode:LmsInteger(second,0,2)),
            "playlistcontrol"=>Action(LmsOption(command,"cmd") switch{"load"=>"replace","add"=>"add","insert"=>"insert",_=>throw new FormatException("Unknown playlist action")},
                tracks:LmsFilter(music,command).Select(track=>track.Id).ToArray()),
            _=>throw new FormatException("Unknown LMS control action")
        };
        _=await slim.Apply(operation,true,token).ConfigureAwait(false);
        return SonicMap(("status","ok"));
    }
    private async Task HandleLmsHttp(Stream network,Request request,CancellationTokenSource idle)
    {
        if(slim==null)
        {await Reply(network,"404 Not Found",[],request.Head,idle.Token).ConfigureAwait(false);return;}
        if(!Authenticate(request))
        {
            await Reply(network,"401 Unauthorized",[],request.Head,idle.Token,extra:"WWW-Authenticate: Basic realm=\"MultiTunnelDL\"\r\n").ConfigureAwait(false);return;
        }
        if(request.Path.StartsWith("/music/",StringComparison.Ordinal))
        {
            string[] parts=request.Path.Split('/');
            if(parts.Length==4&&uint.TryParse(parts[2],NumberStyles.None,CultureInfo.InvariantCulture,out uint id))
            {
                var track=PublicCatalog().Tracks.SingleOrDefault(item=>item.Id==id);
                if(track!=null&&parts[3] is ("download" or "cover.jpg"))
                {
                    string path=parts[3]=="download"?$"/databases/1/items/{id}.{track.Format}":$"/databases/1/items/{id}/extra_data/artwork";
                    if(await SendTrack(network,request with{Path=path},Permitted,idle).ConfigureAwait(false))return;
                }
            }
            await Reply(network,"404 Not Found",[],request.Head,idle.Token).ConfigureAwait(false);return;
        }
        if(request.Method!="POST")
        {await Reply(network,"405 Method Not Allowed",[],request.Head,idle.Token).ConfigureAwait(false);return;}
        int length=int.Parse(request.Headers["Content-Length"],CultureInfo.InvariantCulture);
        if(request.Headers.ContainsKey("Expect"))
            await network.WriteAsync("HTTP/1.1 100 Continue\r\n\r\n"u8.ToArray(),idle.Token).ConfigureAwait(false);
        byte[] body=new byte[length];
        JsonElement? callId=null;object? result=null;string? issue=null;
        try
        {
            await network.ReadExactlyAsync(body,idle.Token).ConfigureAwait(false);
            using var document=JsonDocument.Parse(body,new JsonDocumentOptions{MaxDepth=16});
            var root=document.RootElement;
            if(root.ValueKind!=JsonValueKind.Object||!root.TryGetProperty("id",out var id)||id.ValueKind is not (JsonValueKind.String or JsonValueKind.Number))
                throw new FormatException("Invalid LMS request ID");
            callId=id.Clone();
            if(!root.TryGetProperty("method",out var method)||method.ValueKind!=JsonValueKind.String||method.GetString()!="slim.request"||
                !root.TryGetProperty("params",out var args)||args.ValueKind!=JsonValueKind.Array||args.GetArrayLength()!=2||
                args[1].ValueKind!=JsonValueKind.Array||args[1].GetArrayLength() is <1 or >16)
                throw new FormatException("Invalid LMS request");
            string? player=args[0].ValueKind==JsonValueKind.String?args[0].GetString():
                args[0].ValueKind==JsonValueKind.Number&&args[0].TryGetInt32(out int number)&&number==0?null:throw new FormatException("Invalid LMS player");
            if(player?.Length>128||player?.Any(char.IsControl)==true)throw new FormatException("Invalid LMS player");
            string[] command=args[1].EnumerateArray().Select(value=>value.ValueKind switch
            {
                JsonValueKind.String=>value.GetString()??"",JsonValueKind.Number=>value.GetRawText(),_=>throw new FormatException("Invalid LMS argument")
            }).ToArray();
            if(command.Any(value=>value.Length>1024||value.Any(char.IsControl)))throw new FormatException("Invalid LMS command");
            result=await LmsDispatch(player,command,idle.Token).ConfigureAwait(false);
        }
        catch(Exception error)when(error is JsonException or FormatException or IOException or InvalidOperationException)
        {issue=error is FormatException?TvLibrary.Title(error.Message,160):"Music server request failed";}
        finally{CryptographicOperations.ZeroMemory(body);}
        if(Permitted())
        {
            byte[] response=JsonSerializer.SerializeToUtf8Bytes(new{id=callId,result,error=issue==null?null:new{code=-32602,message=issue}});
            await Reply(network,"200 OK",response,false,idle.Token,"application/json; charset=utf-8").ConfigureAwait(false);
        }
    }
}
