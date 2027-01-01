using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace MultiTunnelDL.Core;

internal sealed partial class DaapLibraryServer
{
    private sealed record SonicArtist(string Id,string Name);
    private sealed record SonicAlbum(string Id,string Name,SonicArtist Artist,DaapLibraryTrack[] Tracks);
    private sealed class SonicCatalog(Catalog catalog)
    {
        internal readonly Catalog Source=catalog;
        internal readonly DaapLibraryTrack[] Tracks=catalog.Assets.Select(asset=>asset.Track).ToArray();
        internal SonicArtist Artist(DaapLibraryTrack track)
        {
            string name=!string.IsNullOrWhiteSpace(track.AlbumArtist)?track.AlbumArtist:
                !string.IsNullOrWhiteSpace(track.Artist)?track.Artist:"Unknown Artist";
            return new(SonicId("artist",name),name);
        }
        internal string AlbumId(DaapLibraryTrack track)=>SonicId("album",Artist(track).Id,track.Album??"Unknown Album");
        internal SonicAlbum[] Albums()=>Tracks.GroupBy(AlbumId).Select(group=>
        {
            var first=group.First();
            return new SonicAlbum(group.Key,first.Album??"Unknown Album",Artist(first),
                group.OrderBy(track=>track.Disc??0).ThenBy(track=>track.Track??0).ThenBy(track=>track.Title).ToArray());
        }).OrderBy(album=>album.Name,StringComparer.OrdinalIgnoreCase).ToArray();
        internal SonicArtist[] Artists()=>Tracks.Select(Artist).DistinctBy(artist=>artist.Id).OrderBy(artist=>artist.Name,StringComparer.OrdinalIgnoreCase).ToArray();
        internal DaapLibraryTrack? Track(string? id)=>uint.TryParse(id,NumberStyles.None,CultureInfo.InvariantCulture,out uint value)?
            Tracks.FirstOrDefault(track=>track.Id==value):null;
        internal DaapLibraryPlaylist? List(string? id)=>uint.TryParse(id,NumberStyles.None,CultureInfo.InvariantCulture,out uint value)?
            Source.Playlists.FirstOrDefault(list=>list.Id==value):null;
        internal DaapLibraryTrack[] PlaylistTracks(DaapLibraryPlaylist list)=>list.Tracks.Select(id=>Tracks.FirstOrDefault(track=>track.Id==id)).OfType<DaapLibraryTrack>().ToArray();
    }
    private sealed class SonicError(int code,string message):Exception(message){internal int Code{get;}=code;}
    private readonly object subsonicGate=new();
    private readonly Dictionary<string,DateTimeOffset> subsonicStars=new(StringComparer.Ordinal);
    private readonly Dictionary<uint,int> subsonicRatings=[];
    private readonly Dictionary<uint,(int Plays,DateTimeOffset Last)> subsonicPlays=[];
    private sealed record SonicBookmark(long Position,string Comment,DateTimeOffset Created,DateTimeOffset Changed);
    private sealed record SonicPlaying(uint Track,string State,long Position,double Rate,DateTimeOffset Updated,long Listened,bool IgnoreScrobble);
    private readonly Dictionary<uint,SonicBookmark> subsonicBookmarks=[];
    private readonly Dictionary<string,SonicPlaying> subsonicPlaying=new(StringComparer.Ordinal);
    private uint[] subsonicQueue=[];
    private int? subsonicCurrentIndex;
    private long subsonicPosition;
    private DateTimeOffset subsonicQueueChanged;
    private int subsonicRequests,subsonicStreams,subsonicConversions,subsonicConversionFailures;
    private const string SonicUser="mtdl";
    private const string SonicVersion="1.16.1";
    private static string SonicId(string type,params string[] parts)=>type+"-"+Convert.ToHexStringLower(
        SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\u001f",parts.Select(value=>value.Normalize().ToUpperInvariant())))))[..24];
    private static string SonicDate(DateTimeOffset value)=>value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'",CultureInfo.InvariantCulture);
    private static string SonicTrackId(DaapLibraryTrack track)=>track.Id.ToString(CultureInfo.InvariantCulture);
    private static string SonicPlaylistId(DaapLibraryPlaylist list)=>list.Id.ToString(CultureInfo.InvariantCulture);
    private static Dictionary<string,object?> SonicMap(params (string Key,object? Value)[] entries)=>
        entries.Where(entry=>entry.Value!=null).ToDictionary(entry=>entry.Key,entry=>entry.Value,StringComparer.Ordinal);
    private static string? SonicArtwork(IEnumerable<DaapLibraryTrack> tracks)=>tracks.FirstOrDefault(track=>track.HasArtwork) is {} track?SonicTrackId(track):null;
    private static int SonicDuration(DaapLibraryTrack track)=>Math.Max(0,(track.DurationMs??0)/1000);

    private bool SonicAuthenticate(Request request)
    {
        if(request.Query.TryGetValue("apiKey",out string? apiKey))
        {
            if(request.Query.ContainsKey("u")||request.Query.ContainsKey("p")||request.Query.ContainsKey("t")||request.Query.ContainsKey("s"))
                throw new SonicError(43,"Conflicting authentication mechanisms");
            if(subsonicApiKey==null||apiKey.Length!=subsonicApiKey.Length)throw new SonicError(44,"Invalid API key");
            byte[] suppliedKey=Encoding.UTF8.GetBytes(apiKey);
            try
            {
                lock(sessionGate)
                {
                    if(lifetime.IsCancellationRequested||!CryptographicOperations.FixedTimeEquals(subsonicApiKey,suppliedKey))
                        throw new SonicError(44,"Invalid API key");
                    return true;
                }
            }
            finally{CryptographicOperations.ZeroMemory(suppliedKey);}
        }
        if(request.Query.GetValueOrDefault("u")!=SonicUser)return false;
        if(password==null)return Permitted();
        string? token=request.Query.GetValueOrDefault("t"),salt=request.Query.GetValueOrDefault("s");
        if(token!=null||salt!=null)
        {
            if(request.Query.ContainsKey("p"))throw new SonicError(43,"Conflicting authentication mechanisms");
            if(token?.Length!=32||salt is not {Length:>=6 and <=256}||!token.All(Uri.IsHexDigit))return false;
            byte[] supplied=Convert.FromHexString(token),saltBytes=Encoding.UTF8.GetBytes(salt);
            byte[] buffer=new byte[password.Length+saltBytes.Length];
            lock(sessionGate)
            {
                if(lifetime.IsCancellationRequested)return false;
                password.CopyTo(buffer,0);
            }
            saltBytes.CopyTo(buffer,password.Length);
            try{return CryptographicOperations.FixedTimeEquals(MD5.HashData(buffer),supplied);}
            finally{CryptographicOperations.ZeroMemory(buffer);}
        }
        string? plain=request.Query.GetValueOrDefault("p");
        if(plain==null)return false;
        if(!plain.StartsWith("enc:",StringComparison.Ordinal))return CheckMpdPassword(plain);
        if(plain.Length>1028||plain.Length%2!=0||!plain[4..].All(Uri.IsHexDigit))return false;
        byte[] decoded=Convert.FromHexString(plain[4..]);
        try
        {
            lock(sessionGate)return !lifetime.IsCancellationRequested&&CryptographicOperations.FixedTimeEquals(password,decoded);
        }
        finally{CryptographicOperations.ZeroMemory(decoded);}
    }
    private static int SonicInt(Request request,string key,int fallback,int maximum)
    {
        if(!request.Query.TryGetValue(key,out string? value))return fallback;
        if(!int.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out int number)||number<0)
            throw new SonicError(10,"Invalid "+key);
        return Math.Min(number,maximum);
    }
    private static string SonicRequired(Request request,string key)=>
        request.Query.TryGetValue(key,out string? value)&&value.Length!=0?value:throw new SonicError(10,"Missing "+key);
    private static string[] SonicValues(Request request,string key)=>request.MultiQuery?.GetValueOrDefault(key)?.ToArray()??[];
    private static bool SonicTrue(Request request,string key)=>request.Query.GetValueOrDefault(key)=="true";
    private static string SonicClean(string text)
    {
        var result=new StringBuilder(text.Length);
        foreach(var rune in text.EnumerateRunes())
            if(!rune.IsBmp||XmlConvert.IsXmlChar((char)rune.Value))result.Append(rune.ToString());
        return result.ToString();
    }
    private static XElement SonicXml(XNamespace ns,string element,Dictionary<string,object?> data)
    {
        var result=new XElement(ns+element);
        foreach(var (key,value) in data)
        {
            if(value==null||value is Dictionary<string,object?> or IEnumerable<Dictionary<string,object?>> or IEnumerable<int> or IEnumerable<string>||
                (element is "genre" or "line" or "lyrics")&&key=="value")continue;
            string attribute=value switch{bool boolean=>boolean?"true":"false",string text=>SonicClean(text),_=>Convert.ToString(value,CultureInfo.InvariantCulture)??""};
            result.Add(new XAttribute(key,attribute));
        }
        foreach(var (key,value) in data)
        {
            switch(value)
            {
                case null:break;
                case Dictionary<string,object?> child:result.Add(SonicXml(ns,key,child));break;
                case IEnumerable<Dictionary<string,object?>> children:
                    foreach(var row in children)result.Add(SonicXml(ns,key,row));
                    break;
                case IEnumerable<int> numbers:
                    foreach(int number in numbers)result.Add(new XElement(ns+key,number));
                    break;
                case IEnumerable<string> strings:
                    foreach(string text in strings)result.Add(new XElement(ns+key,SonicClean(text)));
                    break;
                case string text when (element is "genre" or "line" or "lyrics")&&key=="value":result.Add(SonicClean(text));break;
            }
        }
        return result;
    }
    private async Task SonicReply(Stream network,Request request,CancellationToken token,Dictionary<string,object?>? fields=null,SonicError? error=null)
    {
        var response=SonicMap(("status",error==null?"ok":"failed"),("version",SonicVersion),("type","MultiTunnelDL"),
            ("serverVersion",typeof(Engine).Assembly.GetName().Version?.ToString()??"1.0"),("openSubsonic",true));
        if(error!=null)response["error"]=SonicMap(("code",error.Code),("message",error.Message));
        else if(fields!=null)foreach(var item in fields)response[item.Key]=item.Value;
        byte[] body;string mime;
        if(request.Query.GetValueOrDefault("f")=="json")
        {
            body=JsonSerializer.SerializeToUtf8Bytes(SonicMap(("subsonic-response",response)));mime="application/json; charset=utf-8";
        }
        else
        {
            XNamespace ns="http://subsonic.org/restapi";
            var document=new XDocument(new XDeclaration("1.0","UTF-8",null),SonicXml(ns,"subsonic-response",response));
            using var output=new MemoryStream();
            using(var writer=XmlWriter.Create(output,new XmlWriterSettings{Encoding=new UTF8Encoding(false),CheckCharacters=true}))
                document.WriteTo(writer);
            body=output.ToArray();mime="text/xml; charset=utf-8";
        }
        if(Permitted())await Reply(network,"200 OK",body,request.Head,token,mime).ConfigureAwait(false);
    }
    private Dictionary<string,object?> SonicSong(SonicCatalog music,DaapLibraryTrack track)
    {
        string id=SonicTrackId(track);DateTimeOffset? starred;int rating,plays;DateTimeOffset? last;long? bookmark;
        lock(subsonicGate)
        {
            starred=subsonicStars.TryGetValue(id,out var date)?date:null;rating=subsonicRatings.GetValueOrDefault(track.Id);
            var played=subsonicPlays.GetValueOrDefault(track.Id);plays=played.Plays;last=plays>0?played.Last:null;
            bookmark=subsonicBookmarks.TryGetValue(track.Id,out var mark)?mark.Position:null;
        }
        return SonicMap(("id",id),("parent",music.AlbumId(track)),("isDir",false),("title",track.Title),
            ("album",track.Album??"Unknown Album"),("albumId",music.AlbumId(track)),("artist",track.Artist??music.Artist(track).Name),
            ("artistId",music.Artist(track).Id),("track",track.Track),("discNumber",track.Disc),("year",track.Year),("genre",track.Genre),
            ("coverArt",track.HasArtwork?id:null),("size",track.Bytes),("contentType",track.Mime),("suffix",track.Format),
            ("duration",SonicDuration(track)),("bitRate",track.BitrateKbps),("samplingRate",track.SampleRate),("type","music"),
            ("isVideo",false),("path","Music/"+id+"."+track.Format),("created",SonicDate(Until.AddMinutes(-review.Minutes))),
            ("starred",starred.HasValue?SonicDate(starred.Value):null),("userRating",rating),("playCount",plays),("played",last.HasValue?SonicDate(last.Value):null),
            ("bookmarkPosition",bookmark));
    }
    private Dictionary<string,object?> SonicAlbumData(SonicCatalog music,SonicAlbum album,bool songs=false)
    {
        var first=album.Tracks[0];DateTimeOffset? starred;int plays;
        lock(subsonicGate)
        {
            starred=subsonicStars.TryGetValue(album.Id,out var date)?date:null;
            plays=album.Tracks.Sum(track=>subsonicPlays.GetValueOrDefault(track.Id).Plays);
        }
        var value=SonicMap(("id",album.Id),("parent",album.Artist.Id),("isDir",true),("name",album.Name),("title",album.Name),
            ("artist",album.Artist.Name),("artistId",album.Artist.Id),("album",album.Name),("songCount",album.Tracks.Length),
            ("duration",album.Tracks.Sum(SonicDuration)),("coverArt",SonicArtwork(album.Tracks)),("year",first.Year),("genre",first.Genre),
            ("created",SonicDate(Until.AddMinutes(-review.Minutes))),("starred",starred.HasValue?SonicDate(starred.Value):null),("playCount",plays));
        if(songs)value["song"]=album.Tracks.Select(track=>SonicSong(music,track)).ToArray();
        return value;
    }
    private Dictionary<string,object?> SonicArtistData(SonicCatalog music,SonicArtist artist,SonicAlbum[] albums,bool includeAlbums=false)
    {
        var selected=albums.Where(album=>album.Artist.Id==artist.Id).ToArray();DateTimeOffset? starred;
        lock(subsonicGate)starred=subsonicStars.TryGetValue(artist.Id,out var date)?date:null;
        var value=SonicMap(("id",artist.Id),("name",artist.Name),("title",artist.Name),("isDir",true),("parent","root"),
            ("albumCount",selected.Length),("coverArt",SonicArtwork(selected.SelectMany(album=>album.Tracks))),
            ("starred",starred.HasValue?SonicDate(starred.Value):null));
        if(includeAlbums)value["album"]=selected.Select(album=>SonicAlbumData(music,album)).ToArray();
        return value;
    }
    private Dictionary<string,object?> SonicList(SonicCatalog music,DaapLibraryPlaylist list,bool entries=false)
    {
        var tracks=music.PlaylistTracks(list);
        var value=SonicMap(("id",SonicPlaylistId(list)),("name",list.Name),("owner",SonicUser),("public",false),
            ("songCount",tracks.Length),("duration",tracks.Sum(SonicDuration)),("coverArt",SonicArtwork(tracks)),
            ("created",SonicDate(Until.AddMinutes(-review.Minutes))),("changed",SonicDate(DateTimeOffset.UtcNow)));
        if(entries)value["entry"]=tracks.Select(track=>SonicSong(music,track)).ToArray();
        return value;
    }
    private bool SonicMatch(string query,params string?[] values)=>query.Split(' ',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries)
        .All(word=>values.Any(value=>value?.Contains(word,StringComparison.OrdinalIgnoreCase)==true));
    private bool SonicStarred(string id){lock(subsonicGate)return subsonicStars.ContainsKey(id);}
    private IEnumerable<SonicAlbum> SonicAlbumOrder(SonicAlbum[] albums,Request request)
    {
        string type=SonicRequired(request,"type");
        return type switch
        {
            "random"=>albums.OrderBy(_=>RandomNumberGenerator.GetInt32(int.MaxValue)),
            "newest"=>albums.OrderByDescending(album=>album.Tracks.Max(track=>track.Id)),
            "highest"=>albums.OrderByDescending(album=>SonicRating(album.Tracks)),
            "frequent"=>albums.OrderByDescending(album=>SonicPlayCount(album.Tracks)),
            "recent"=>albums.OrderByDescending(album=>SonicLastPlay(album.Tracks)),
            "starred"=>albums.Where(album=>SonicStarred(album.Id)),
            "alphabeticalByName"=>albums,
            "alphabeticalByArtist"=>albums.OrderBy(album=>album.Artist.Name,StringComparer.OrdinalIgnoreCase).ThenBy(album=>album.Name),
            "byGenre"=>albums.Where(album=>album.Tracks.Any(track=>string.Equals(track.Genre,SonicRequired(request,"genre"),StringComparison.OrdinalIgnoreCase))),
            "byYear"=>albums.Where(album=>album.Tracks.Any(track=>track.Year>=SonicInt(request,"fromYear",0,3000)&&track.Year<=SonicInt(request,"toYear",3000,3000))),
            _=>throw new SonicError(10,"Unknown album list type")
        };
    }
    private double SonicRating(DaapLibraryTrack[] tracks){lock(subsonicGate)return tracks.Average(track=>subsonicRatings.GetValueOrDefault(track.Id));}
    private int SonicPlayCount(DaapLibraryTrack[] tracks){lock(subsonicGate)return tracks.Sum(track=>subsonicPlays.GetValueOrDefault(track.Id).Plays);}
    private DateTimeOffset SonicLastPlay(DaapLibraryTrack[] tracks){lock(subsonicGate)return tracks.Max(track=>subsonicPlays.GetValueOrDefault(track.Id).Last);}
    private void SonicWritable(Request request)
    {
        if(!review.SubsonicChanges||request.Head||!Permitted())throw new SonicError(50,"Changes are disabled for this library");
    }
    private Dictionary<string,object?> SonicBrowse(SonicCatalog music,Request request,string endpoint)
    {
        var albums=music.Albums();var artists=music.Artists();
        string? id=request.Query.GetValueOrDefault("id");
        DaapLibraryTrack Track()=>music.Track(id)??throw new SonicError(70,"Song not found");
        SonicAlbum Album()=>albums.FirstOrDefault(album=>album.Id==id)??throw new SonicError(70,"Album not found");
        SonicArtist Artist()=>artists.FirstOrDefault(artist=>artist.Id==id)??throw new SonicError(70,"Artist not found");
        DaapLibraryPlaylist List()=>music.List(id)??throw new SonicError(70,"Playlist not found");
        Dictionary<string,object?> Result(string name,Dictionary<string,object?> value)=>SonicMap((name,value));
        Dictionary<string,object?>[] SongRows(IEnumerable<DaapLibraryTrack> tracks)=>tracks.Select(track=>SonicSong(music,track)).ToArray();
        Dictionary<string,object?>[] AlbumRows(IEnumerable<SonicAlbum> values)=>values.Select(album=>SonicAlbumData(music,album)).ToArray();
        Dictionary<string,object?>[] ArtistRows(IEnumerable<SonicArtist> values)=>values.Select(artist=>SonicArtistData(music,artist,albums)).ToArray();
        switch(endpoint)
        {
            case "ping":return [];
            case "getLyricsBySongId":return SonicLyricsById(music,SonicRequired(request,"id"));
            case "getLyrics":return SonicLegacyLyrics(music,request);
            case "getLicense":return Result("license",SonicMap(("valid",true)));
            case "getOpenSubsonicExtensions":return SonicMap(("openSubsonicExtensions",SonicExtensions()));
            case "getMusicFolders":return Result("musicFolders",SonicMap(("musicFolder",new[]{SonicMap(("id",1),("name",review.Name))})));
            case "getUser":
                if(request.Query.GetValueOrDefault("username")!=SonicUser)throw new SonicError(50,"User not available");
                return Result("user",SonicMap(("username",SonicUser),("adminRole",false),("streamRole",true),("downloadRole",true),
                    ("playlistRole",review.SubsonicChanges),("settingsRole",false),("folder",new[]{1})));
            case "getArtists":case "getIndexes":
                var indexes=artists.GroupBy(artist=>char.IsLetter(artist.Name[0])?char.ToUpperInvariant(artist.Name[0]).ToString():"#")
                    .OrderBy(group=>group.Key).Select(group=>SonicMap(("name",group.Key),("artist",ArtistRows(group)))).ToArray();
                return Result(endpoint=="getArtists"?"artists":"indexes",SonicMap(("ignoredArticles",""),("index",indexes)));
            case "getArtist":return Result("artist",SonicArtistData(music,Artist(),albums,true));
            case "getAlbum":return Result("album",SonicAlbumData(music,Album(),true));
            case "getSong":return Result("song",SonicSong(music,Track()));
            case "getMusicDirectory":
                if(id=="root"||id=="1")return Result("directory",SonicMap(("id","root"),("name",review.Name),("child",ArtistRows(artists))));
                if(artists.Any(artist=>artist.Id==id))return Result("directory",SonicMap(("id",id),("name",Artist().Name),("parent","root"),
                    ("child",AlbumRows(albums.Where(album=>album.Artist.Id==id)))));
                var folder=Album();
                return Result("directory",SonicMap(("id",folder.Id),("parent",folder.Artist.Id),("name",folder.Name),("child",SongRows(folder.Tracks))));
            case "getAlbumList":case "getAlbumList2":
                return Result(endpoint=="getAlbumList2"?"albumList2":"albumList",SonicMap(("album",AlbumRows(
                    SonicAlbumOrder(albums,request).Skip(SonicInt(request,"offset",0,1000000)).Take(SonicInt(request,"size",10,500))))));
            case "search2":case "search3":
                string query=request.Query.GetValueOrDefault("query","");if(query.Length>512)throw new SonicError(10,"Search query too long");
                return Result(endpoint=="search3"?"searchResult3":"searchResult2",SonicMap(
                    ("artist",ArtistRows(artists.Where(artist=>SonicMatch(query,artist.Name)).Skip(SonicInt(request,"artistOffset",0,1000000)).Take(SonicInt(request,"artistCount",20,500)))),
                    ("album",AlbumRows(albums.Where(album=>SonicMatch(query,album.Name,album.Artist.Name)).Skip(SonicInt(request,"albumOffset",0,1000000)).Take(SonicInt(request,"albumCount",20,500)))),
                    ("song",SongRows(music.Tracks.Where(track=>SonicMatch(query,track.Title,track.Artist,track.Album,track.Genre)).Skip(SonicInt(request,"songOffset",0,1000000)).Take(SonicInt(request,"songCount",20,500))))));
            case "getPlaylists":return Result("playlists",SonicMap(("playlist",music.Source.Playlists.Select(list=>SonicList(music,list)).ToArray())));
            case "getPlaylist":return Result("playlist",SonicList(music,List(),true));
            case "getStarred":case "getStarred2":
                return Result(endpoint=="getStarred2"?"starred2":"starred",SonicMap(("artist",ArtistRows(artists.Where(artist=>SonicStarred(artist.Id)))),
                    ("album",AlbumRows(albums.Where(album=>SonicStarred(album.Id)))),("song",SongRows(music.Tracks.Where(track=>SonicStarred(SonicTrackId(track)))))));
            case "getRandomSongs":
                return Result("randomSongs",SonicMap(("song",SongRows(music.Tracks.Where(track=>
                    (!request.Query.TryGetValue("genre",out var genre)||string.Equals(genre,track.Genre,StringComparison.OrdinalIgnoreCase))&&
                    (!request.Query.ContainsKey("fromYear")||track.Year>=SonicInt(request,"fromYear",0,3000))&&
                    (!request.Query.ContainsKey("toYear")||track.Year<=SonicInt(request,"toYear",3000,3000)))
                    .OrderBy(_=>RandomNumberGenerator.GetInt32(int.MaxValue)).Take(SonicInt(request,"size",10,500))))));
            case "getGenres":
                return Result("genres",SonicMap(("genre",music.Tracks.Where(track=>!string.IsNullOrWhiteSpace(track.Genre)).
                    GroupBy(track=>track.Genre!,StringComparer.OrdinalIgnoreCase).Select(group=>
                        SonicMap(("value",group.Key),("songCount",group.Count()),("albumCount",group.Select(music.AlbumId).Distinct().Count()))).ToArray())));
            case "getSongsByGenre":
                string genreName=SonicRequired(request,"genre");
                return Result("songsByGenre",SonicMap(("song",SongRows(music.Tracks.Where(track=>string.Equals(track.Genre,genreName,StringComparison.OrdinalIgnoreCase))
                    .Skip(SonicInt(request,"offset",0,1000000)).Take(SonicInt(request,"count",10,500))))));
            case "getArtistInfo":case "getArtistInfo2":_=Artist();return Result(endpoint=="getArtistInfo2"?"artistInfo2":"artistInfo",[]);
            case "getAlbumInfo":case "getAlbumInfo2":_=Album();return Result("albumInfo",[]);
            case "getInternetRadioStations":return Result("internetRadioStations",[]);
            case "getPodcasts":return Result("podcasts",[]);
            case "getBookmarks":return Result("bookmarks",SonicBookmarks(music));
            case "getNowPlaying":return Result("nowPlaying",SonicNowPlaying(music));
            case "getPlayQueue":case "getPlayQueueByIndex":
                return Result(endpoint=="getPlayQueue"?"playQueue":"playQueueByIndex",SonicQueue(music,endpoint=="getPlayQueueByIndex"));
            case "createBookmark":
                SonicWritable(request);var marked=Track();long bookmark=SonicPosition(request,"position",marked,true);
                string comment=request.Query.GetValueOrDefault("comment","");
                if(comment.Length>512)throw new SonicError(10,"Bookmark comment too long");
                lock(subsonicGate)
                {
                    var now=DateTimeOffset.UtcNow;var created=subsonicBookmarks.TryGetValue(marked.Id,out var previous)?previous.Created:now;
                    subsonicBookmarks[marked.Id]=new(bookmark,comment,created,now);
                }
                return [];
            case "deleteBookmark":
                SonicWritable(request);var deleted=Track();lock(subsonicGate)subsonicBookmarks.Remove(deleted.Id);return [];
            case "star":case "unstar":
                SonicWritable(request);
                var selected=SonicValues(request,"id").Concat(SonicValues(request,"albumId")).Concat(SonicValues(request,"artistId")).Distinct().ToArray();
                if(selected.Length==0||selected.Any(value=>music.Track(value)==null&&!albums.Any(album=>album.Id==value)&&!artists.Any(artist=>artist.Id==value)))
                    throw new SonicError(70,"Unknown favorite");
                lock(subsonicGate)foreach(string value in selected)
                    if(endpoint=="star")subsonicStars[value]=DateTimeOffset.UtcNow;else subsonicStars.Remove(value);
                return [];
            case "setRating":
                SonicWritable(request);
                var rated=Track();int rating=SonicInt(request,"rating",0,5);
                lock(subsonicGate){if(rating==0)subsonicRatings.Remove(rated.Id);else subsonicRatings[rated.Id]=rating;}
                return [];
            case "scrobble":
                SonicWritable(request);SonicScrobble(music,request);return [];
            case "reportPlayback":
                SonicWritable(request);SonicReportPlayback(music,request);return [];
            case "savePlayQueue":case "savePlayQueueByIndex":
                SonicWritable(request);SonicSaveQueue(music,request,endpoint=="savePlayQueueByIndex");return [];
            case "createPlaylist":case "updatePlaylist":case "deletePlaylist":
                SonicWritable(request);return SonicChangeList(music,request,endpoint);
            default:throw new SonicError(0,"Endpoint unavailable");
        }
    }

    private Dictionary<string,object?> SonicChangeList(SonicCatalog music,Request request,string endpoint)
    {
        string? requested=request.Query.GetValueOrDefault("playlistId")??request.Query.GetValueOrDefault("id");
        var original=music.List(requested);
        bool create=endpoint=="createPlaylist"&&original==null,remove=endpoint=="deletePlaylist";
        if((!create||requested!=null)&&original==null||original is {Manual:false})
            throw new SonicError(50,"Only existing manual playlists can be changed");
        string name=request.Query.GetValueOrDefault("name")??original?.Name??"";
        if(string.IsNullOrWhiteSpace(name)||name.Length>180)throw new SonicError(10,"Invalid playlist name");
        var tracks=endpoint=="createPlaylist"?new List<uint>():original!.Tracks.ToList();
        int[] removals=SonicValues(request,"songIndexToRemove").Select(value=>
            int.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out int index)&&index>=0&&index<tracks.Count?
                index:throw new SonicError(10,"Unknown playlist song index")).Distinct().OrderDescending().ToArray();
        foreach(int index in removals)tracks.RemoveAt(index);
        foreach(string song in SonicValues(request,endpoint=="createPlaylist"?"songId":"songIdToAdd"))
            tracks.Add(music.Track(song)?.Id??throw new SonicError(70,"Unknown playlist song"));
        uint listId=original?.Id??music.Source.NextPlaylist;
        var catalog=ChangePlaylist(new("",Id,music.Source.Revision,listId,name,tracks.ToArray(),remove));
        if(endpoint=="createPlaylist")
        {
            var newList=catalog.Playlists.Single(item=>item.Id==listId);
            return SonicMap(("playlist",SonicList(new SonicCatalog(Snapshot()),newList,true)));
        }
        return [];
    }
    private (string Format,int Bitrate,int Offset)? SonicTranscode(Request request,DaapLibraryTrack track)
    {
        string format=request.Query.GetValueOrDefault("format","").Trim().ToLowerInvariant();
        int maximum=SonicInt(request,"maxBitRate",0,100000),offset=SonicInt(request,"timeOffset",0,604800);
        if(track.DurationMs is >0&&offset*1000L>=track.DurationMs.Value&&offset>0)throw new SonicError(10,"Offset exceeds media duration");
        if(format=="raw")
        {
            if(offset>0)throw new SonicError(10,"Raw streams use byte ranges");
            return null;
        }
        bool bitrateLimited=maximum>0&&(!track.BitrateKbps.HasValue||track.BitrateKbps.Value>maximum);
        bool different=format.Length>0&&format!=track.Format;
        if(!different&&!bitrateLimited&&offset==0)return null;
        if(!review.SubsonicTranscode||rokuAudio==null)throw new SonicError(0,"Audio transcoding is disabled");
        if(format.Length==0)format=track.Format=="wav"&&!bitrateLimited?"wav":"mp3";
        if(format=="wav")
        {
            if(maximum>0&&maximum<1412)throw new SonicError(10,"WAV exceeds maxBitRate");
            return("wav",RokuAudioTranscode.Mp3Kbps,offset);
        }
        if(format!="mp3")throw new SonicError(10,"Requested transcoding format is unavailable");
        int limit=maximum==0?RokuAudioTranscode.Mp3Kbps:Math.Min(320,maximum);
        int bitrate=new[]{32,40,48,56,64,80,96,112,128,160,192,224,256,320}.LastOrDefault(value=>value<=limit);
        if(bitrate==0)throw new SonicError(10,"Requested maxBitRate is too low");
        return("mp3",bitrate,offset);
    }
    private async Task HandleSubsonic(Stream network,Request request,CancellationTokenSource idle)
    {
        Interlocked.Increment(ref subsonicRequests);
        try
        {
            string endpoint=request.Path[6..];
            if(endpoint.EndsWith(".view",StringComparison.Ordinal))endpoint=endpoint[..^5];
            if(endpoint.Length==0||endpoint.Contains('/'))throw new SonicError(0,"Endpoint unavailable");
            if(endpoint=="getOpenSubsonicExtensions")
            {
                await SonicReply(network,request,idle.Token,SonicMap(("openSubsonicExtensions",SonicExtensions()))).ConfigureAwait(false);return;
            }
            if(!SonicAuthenticate(request))throw new SonicError(40,"Wrong username or password");
            if(endpoint=="tokenInfo")
            {
                if(!request.Query.ContainsKey("apiKey"))throw new SonicError(44,"API key required");
                await SonicReply(network,request,idle.Token,SonicMap(("tokenInfo",SonicMap(("username",SonicUser))))).ConfigureAwait(false);return;
            }
            var music=new SonicCatalog(Snapshot());
            if(endpoint=="getTranscodeDecision")
            {
                await SonicModernDecision(network,request,music,idle).ConfigureAwait(false);return;
            }
            if(endpoint=="getTranscodeStream")
            {
                await SonicModernStream(network,request,music,idle).ConfigureAwait(false);return;
            }
            if(endpoint is "stream" or "download" or "getCoverArt")
            {
                string requested=SonicRequired(request,"id");
                var track=music.Track(requested);
                bool image=endpoint=="getCoverArt";
                if(image&&track==null)
                {
                    track=music.Albums().Where(album=>album.Id==requested||album.Artist.Id==requested)
                        .SelectMany(album=>album.Tracks).FirstOrDefault(item=>item.HasArtwork);
                }
                if(track==null||image&&!track.HasArtwork)throw new SonicError(70,"Media not found");
                string path=image?$"/databases/1/items/{track.Id}/extra_data/artwork":$"/databases/1/items/{track.Id}.{track.Format}";
                if(!image)Interlocked.Increment(ref subsonicStreams);
                if(endpoint=="stream"&&SonicTranscode(request,track) is {} conversion)
                {
                    if(await SendRokuConverted(network,request,track.Id,conversion.Format,idle,conversion.Bitrate,conversion.Offset,true).ConfigureAwait(false))return;
                    throw new SonicError(70,"Media no longer available");
                }
                if(await SendTrack(network,request with{Path=path},Permitted,idle).ConfigureAwait(false))return;
                throw new SonicError(70,"Media no longer available");
            }
            await SonicReply(network,request,idle.Token,SonicBrowse(music,request,endpoint)).ConfigureAwait(false);
        }
        catch(SonicError error)
        {
            if(request.Path is "/rest/getTranscodeStream" or "/rest/getTranscodeStream.view")
                await Reply(network,error.Code switch{40 or 41 or 42 or 43 or 44=>"401 Unauthorized",70=>"404 Not Found",0=>"503 Service Unavailable",
                    _=>"400 Bad Request"},[],request.Head,idle.Token).ConfigureAwait(false);
            else await SonicReply(network,request,idle.Token,error:error).ConfigureAwait(false);
        }
        catch(FormatException)
        {
            if(request.Path is "/rest/getTranscodeStream" or "/rest/getTranscodeStream.view")
                await Reply(network,"400 Bad Request",[],request.Head,idle.Token).ConfigureAwait(false);
            else await SonicReply(network,request,idle.Token,error:new(10,"Invalid library request")).ConfigureAwait(false);
        }
    }
}
