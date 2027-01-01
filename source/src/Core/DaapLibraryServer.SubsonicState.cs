using System.Globalization;

namespace MultiTunnelDL.Core;

internal sealed partial class DaapLibraryServer
{
    private Dictionary<string,object?>[] SonicExtensions()
    {
        var list=new List<Dictionary<string,object?>>
        {
            SonicMap(("name","formPost"),("versions",new[]{1})),
            SonicMap(("name","indexBasedQueue"),("versions",new[]{1}))
        };
        if(review.SubsonicChanges)list.Add(SonicMap(("name","playbackReport"),("versions",new[]{1})));
        if(review.SubsonicLyrics)list.Add(SonicMap(("name","songLyrics"),("versions",new[]{1})));
        if(review.SubsonicTranscode)
        {
            list.Add(SonicMap(("name","transcodeOffset"),("versions",new[]{1})));
            list.Add(SonicMap(("name","transcoding"),("versions",new[]{1})));
        }
        if(subsonicApiKey!=null)list.Add(SonicMap(("name","apiKeyAuthentication"),("versions",new[]{1})));
        return list.ToArray();
    }
    private static long SonicPosition(Request request,string key,DaapLibraryTrack? track,bool required=false)
    {
        if(!request.Query.TryGetValue(key,out string? raw))
        {if(required)throw new SonicError(10,"Missing "+key);return 0;}
        if(raw.Length==0&&!required)return 0;
        if(!long.TryParse(raw,NumberStyles.None,CultureInfo.InvariantCulture,out long position)||position<0||
            position>604800000||track?.DurationMs is >0&&position>track.DurationMs.Value+1000L)
            throw new SonicError(10,"Invalid "+key);
        return position;
    }
    private Dictionary<string,object?> SonicBookmarks(SonicCatalog music)
    {
        lock(subsonicGate)
        {
            var values=music.Tracks.Where(track=>subsonicBookmarks.ContainsKey(track.Id)).Select(track=>
            {
                var mark=subsonicBookmarks[track.Id];
                return SonicMap(("position",mark.Position),("username",SonicUser),("comment",mark.Comment),
                    ("created",SonicDate(mark.Created)),("changed",SonicDate(mark.Changed)),("entry",SonicSong(music,track)));
            }).ToArray();
            return SonicMap(("bookmark",values));
        }
    }
    private Dictionary<string,object?> SonicQueue(SonicCatalog music,bool indexed)
    {
        lock(subsonicGate)
        {
            var available=subsonicQueue.Select((trackId,index)=>(Track:music.Tracks.FirstOrDefault(track=>track.Id==trackId),Index:index))
                .Where(item=>item.Track!=null).ToArray();
            int current=subsonicCurrentIndex.HasValue?Array.FindIndex(available,item=>item.Index==subsonicCurrentIndex.Value):-1;
            var result=SonicMap(("position",current<0?0:subsonicPosition),("username",SonicUser),
                ("changedBy","MultiTunnelDL"),("changed",SonicDate(subsonicQueueChanged==default?DateTimeOffset.UtcNow:subsonicQueueChanged)),
                ("entry",available.Select(item=>SonicSong(music,item.Track!)).ToArray()));
            if(current>=0)result[indexed?"currentIndex":"current"]=indexed?(object)current:SonicTrackId(available[current].Track!);
            return result;
        }
    }
    private void SonicSaveQueue(SonicCatalog music,Request request,bool indexed)
    {
        var tracks=SonicValues(request,"id").Select(value=>music.Track(value)??throw new SonicError(70,"Unknown queue song")).ToArray();
        int? index=null;
        if(indexed)
        {
            if(tracks.Length>0)
            {
                string raw=SonicRequired(request,"currentIndex");
                if(!int.TryParse(raw,NumberStyles.None,CultureInfo.InvariantCulture,out int selected)||selected<0||selected>=tracks.Length)
                    throw new SonicError(10,"Current queue index is outside the queue");
                index=selected;
            }
            else if(request.Query.ContainsKey("currentIndex"))throw new SonicError(10,"Empty queue cannot have a current index");
        }
        else if(request.Query.TryGetValue("current",out string? current))
        {
            int selected=Array.FindIndex(tracks,track=>SonicTrackId(track)==current);
            if(selected<0)throw new SonicError(10,"Current song not in queue");
            index=selected;
        }
        long position=index.HasValue?SonicPosition(request,"position",tracks[index.Value]):0;
        lock(subsonicGate)
        {
            subsonicQueue=tracks.Select(track=>track.Id).ToArray();subsonicCurrentIndex=index;subsonicPosition=position;
            subsonicQueueChanged=DateTimeOffset.UtcNow;
        }
    }
    private static string SonicClient(Request request)
    {
        string name=TvLibrary.Title(request.Query.GetValueOrDefault("c","Subsonic"),80);
        return name.Length==0?"Subsonic":name;
    }
    private static DateTimeOffset SonicTime(string raw)
    {
        if(!long.TryParse(raw,NumberStyles.None,CultureInfo.InvariantCulture,out long value)||value<0||value>DateTimeOffset.MaxValue.ToUnixTimeMilliseconds())
            throw new SonicError(10,"Invalid playback time");
        return DateTimeOffset.FromUnixTimeMilliseconds(value);
    }
    private void SonicCountPlay(uint track,DateTimeOffset at)
    {
        var old=subsonicPlays.GetValueOrDefault(track);
        subsonicPlays[track]=(Math.Min(1000000,old.Plays+1),at>old.Last?at:old.Last);
    }
    private void SonicScrobble(SonicCatalog music,Request request)
    {
        var tracks=SonicValues(request,"id").Select(value=>music.Track(value)??throw new SonicError(70,"Unknown song")).ToArray();
        if(tracks.Length==0)throw new SonicError(10,"Missing id");
        var times=SonicValues(request,"time").Select(SonicTime).ToArray();
        if(times.Length!=0&&times.Length!=tracks.Length)throw new SonicError(10,"Playback times do not match song IDs");
        string client=SonicClient(request);var now=DateTimeOffset.UtcNow;
        lock(subsonicGate)
        {
            if(request.Query.GetValueOrDefault("submission")=="false")
            {
                if(tracks.Length!=1)throw new SonicError(10,"Now playing accepts one song");
                SonicStorePlaying(client,new(tracks[0].Id,"playing",0,1,now,0,true));return;
            }
            for(int i=0;i<tracks.Length;i++)
            {
                SonicCountPlay(tracks[i].Id,times.Length==0?now:times[i]);
                if(subsonicPlaying.TryGetValue(client,out var current)&&current.Track==tracks[i].Id)
                    subsonicPlaying[client]=current with{IgnoreScrobble=true};
            }
        }
    }
    private void SonicStorePlaying(string client,SonicPlaying value)
    {
        if(!subsonicPlaying.ContainsKey(client)&&subsonicPlaying.Count>=32)
        {
            string oldest=subsonicPlaying.MinBy(item=>item.Value.Updated).Key;
            subsonicPlaying.Remove(oldest);
        }
        subsonicPlaying[client]=value;
    }
    private static long SonicEstimatedPosition(SonicPlaying value,DaapLibraryTrack track,DateTimeOffset now)
    {
        long extra=value.State=="playing"?(long)Math.Max(0,(now-value.Updated).TotalMilliseconds*value.Rate):0;
        long limit=track.DurationMs is >0?track.DurationMs.Value:604800000L;
        return Math.Clamp(value.Position+extra,0,limit);
    }
    private void SonicReportPlayback(SonicCatalog music,Request request)
    {
        if(SonicRequired(request,"mediaType")!="song")throw new SonicError(70,"Media not available");
        var track=music.Track(SonicRequired(request,"mediaId"))??throw new SonicError(70,"Unknown song");
        long position=SonicPosition(request,"positionMs",track,true);string state=SonicRequired(request,"state");
        if(state is not ("starting" or "playing" or "paused" or "stopped"))throw new SonicError(10,"Invalid playback state");
        double rate=1;
        if(request.Query.TryGetValue("playbackRate",out string? raw)&&
            (!double.TryParse(raw,NumberStyles.Float,CultureInfo.InvariantCulture,out rate)||!double.IsFinite(rate)||rate is <0.25 or >4))
            throw new SonicError(10,"Invalid playback rate");
        string client=SonicClient(request);var now=DateTimeOffset.UtcNow;bool ignore=SonicTrue(request,"ignoreScrobble");
        lock(subsonicGate)
        {
            subsonicPlaying.TryGetValue(client,out var previous);
            bool matching=previous!=null&&previous.Track==track.Id&&state!="starting"&&now-previous.Updated<TimeSpan.FromHours(24);
            long listened=matching?previous!.Listened:0;
            if(matching&&previous!.State=="playing")
                listened+=Math.Max(0,SonicEstimatedPosition(previous,track,now)-previous.Position);
            if(matching)ignore|=previous!.IgnoreScrobble;
            if(state=="stopped")
            {
                if(matching&&track.DurationMs is >0&&!ignore&&listened>=Math.Min(240000L,track.DurationMs.Value/2L))
                    SonicCountPlay(track.Id,now);
                if(matching)subsonicPlaying.Remove(client);
                return;
            }
            SonicStorePlaying(client,new(track.Id,state,position,rate,now,listened,ignore));
        }
    }
    private Dictionary<string,object?> SonicNowPlaying(SonicCatalog music)
    {
        var now=DateTimeOffset.UtcNow;var rows=new List<Dictionary<string,object?>>();
        lock(subsonicGate)
        {
            foreach(var (client,playing) in subsonicPlaying.ToArray())
            {
                var track=music.Tracks.FirstOrDefault(item=>item.Id==playing.Track);
                double remaining=track?.DurationMs is >0?Math.Max(0,track.DurationMs.Value-playing.Position)/playing.Rate:0;
                if(track==null||now-playing.Updated>TimeSpan.FromMilliseconds(remaining)+TimeSpan.FromMinutes(30))
                {subsonicPlaying.Remove(client);continue;}
                var row=SonicSong(music,track);row["username"]=SonicUser;
                row["minutesAgo"]=(int)Math.Max(0,(now-playing.Updated).TotalMinutes);
                row["playerId"]=rows.Count;row["playerName"]=client;row["state"]=playing.State;
                row["positionMs"]=SonicEstimatedPosition(playing,track,now);row["playbackRate"]=playing.Rate;
                rows.Add(row);
            }
        }
        return SonicMap(("entry",rows.ToArray()));
    }
    private void SonicPrune()
    {
        lock(catalogGate)
        {
            var music=new SonicCatalog(catalog);
            var ids=music.Tracks.Select(track=>track.Id).ToHashSet();
            lock(sonicConversionGate)
                foreach(string ticket in sonicConversions.Where(item=>!ids.Contains(item.Value.Track)).Select(item=>item.Key).ToArray())sonicConversions.Remove(ticket);
            var stars=music.Tracks.Select(SonicTrackId).Concat(music.Albums().Select(album=>album.Id)).Concat(music.Artists().Select(artist=>artist.Id)).ToHashSet(StringComparer.Ordinal);
            lock(subsonicGate)
            {
                foreach(var key in subsonicStars.Keys.Where(key=>!stars.Contains(key)).ToArray())subsonicStars.Remove(key);
                foreach(uint key in subsonicRatings.Keys.Where(key=>!ids.Contains(key)).ToArray())subsonicRatings.Remove(key);
                foreach(uint key in subsonicPlays.Keys.Where(key=>!ids.Contains(key)).ToArray())subsonicPlays.Remove(key);
                foreach(uint key in subsonicBookmarks.Keys.Where(key=>!ids.Contains(key)).ToArray())subsonicBookmarks.Remove(key);
                foreach(string key in subsonicPlaying.Where(item=>!ids.Contains(item.Value.Track)).Select(item=>item.Key).ToArray())subsonicPlaying.Remove(key);
                var queue=subsonicQueue.Select((id,index)=>(Id:id,Index:index)).Where(item=>ids.Contains(item.Id)).ToArray();
                int current=subsonicCurrentIndex.HasValue?Array.FindIndex(queue,item=>item.Index==subsonicCurrentIndex.Value):-1;
                subsonicQueue=queue.Select(item=>item.Id).ToArray();subsonicCurrentIndex=current>=0?current:null;if(current<0)subsonicPosition=0;
            }
        }
    }
}
