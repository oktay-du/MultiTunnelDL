using System.Globalization;
using System.Net.Sockets;
using System.Text;

namespace MultiTunnelDL.Core;

internal sealed partial class MpdLibraryServer
{
    private sealed record Command(string Name,string[] Arguments);
    private sealed class Session
    {
        internal bool Authorized;
        internal int BinaryLimit=8192;
    }
    private static Command Parse(string line)
    {
        var fields=new List<string>();
        int cursor=0;
        while(cursor<line.Length)
        {
            while(cursor<line.Length&&line[cursor] is ' ' or '\t')cursor++;
            if(cursor==line.Length)break;
            bool quoted=line[cursor]=='"';
            if(quoted)cursor++;
            var field=new StringBuilder();bool closed=!quoted;
            while(cursor<line.Length)
            {
                char value=line[cursor++];
                if(quoted&&value=='"'){closed=true;break;}
                if(!quoted&&value is ' ' or '\t'){cursor--;break;}
                if(value=='\\')
                {
                    if(cursor==line.Length)throw Bad();
                    value=line[cursor++];
                }
                if(char.IsControl(value))throw Bad();
                field.Append(value);
            }
            if(!closed||cursor<line.Length&&line[cursor] is not (' ' or '\t'))throw Bad();
            fields.Add(field.ToString());
            if(fields.Count>64)throw Bad();
        }
        if(fields.Count==0||fields[0].Length>64||fields[0].Any(ch=>!char.IsAsciiLetterLower(ch)&&ch!='_'))throw Bad();
        return new(fields[0],fields.Skip(1).ToArray());
    }
    private async Task Handle(Stream stream,CancellationToken owner)
    {
        Interlocked.Increment(ref connections);
        try
        {
            using var wire=new PrivateMediaLines(stream);
            await wire.Write("OK MPD 0.24.0",owner).ConfigureAwait(false);
            var session=new Session{Authorized=!needsPassword};
            Dictionary<string,long> observed;
            lock(gate)observed=new(events,StringComparer.Ordinal);
            Task<string>? pending=null;
            List<Command>? batch=null;bool batchOk=false;
            int failures=0;
            while(Permitted())
            {
                string line=await (pending??wire.Read(8192,owner)).ConfigureAwait(false);
                pending=null;Command command;
                try{command=Parse(line);}
                catch(ProtocolError error)
                {
                    await Error(wire,"",error,batch?.Count??0,owner).ConfigureAwait(false);batch=null;continue;
                }
                string name=command.Name;
                if(batch!=null)
                {
                    if(name!="command_list_end")
                    {
                        if(batch.Count>=128||name is "command_list_begin" or "command_list_ok_begin" or "idle" or "noidle" or "close" or "password")
                        {await Error(wire,name,Bad(),batch.Count,owner).ConfigureAwait(false);batch=null;}
                        else batch.Add(command);
                        continue;
                    }
                    bool success=command.Arguments.Length==0;
                    if(!success)await Error(wire,name,Bad(),batch.Count,owner).ConfigureAwait(false);
                    for(int i=0;success&&i<batch.Count;i++)
                    {
                        var entry=batch[i];
                        success=await Execute(wire,entry,session,i,batchOk?"list_OK":null,owner).ConfigureAwait(false);
                    }
                    batch=null;
                    if(success)await wire.Write("OK",owner).ConfigureAwait(false);
                    continue;
                }
                try
                {
                    if(name is "command_list_begin" or "command_list_ok_begin")
                    {Args(command.Arguments,0,0);batch=[];batchOk=name=="command_list_ok_begin";continue;}
                    if(name=="password")
                    {
                        Args(command.Arguments,1,1);
                        if(!authenticate(command.Arguments[0]))
                        {
                            session.Authorized=false;
                            await Error(wire,name,new(3,"Incorrect password"),0,owner).ConfigureAwait(false);
                            if(++failures>=3)return;
                            continue;
                        }
                        session.Authorized=true;failures=0;await wire.Write("OK",owner).ConfigureAwait(false);continue;
                    }
                    if(name=="close"){Args(command.Arguments,0,0);return;}
                    if(name=="idle")
                    {
                        if(!session.Authorized)throw new ProtocolError(4,"Permission denied");
                        string[] wanted=command.Arguments.Length==0?Subsystems:command.Arguments.Distinct(StringComparer.Ordinal).ToArray();
                        if(wanted.Any(item=>!Subsystems.Contains(item,StringComparer.Ordinal)))throw Bad();
                        while(true)
                        {
                            string[] changed;Task change;
                            lock(gate)
                            {
                                changed=wanted.Where(item=>events[item]!=observed[item]).ToArray();change=signal.Task;
                                foreach(string item in changed)observed[item]=events[item];
                            }
                            if(changed.Length>0)
                            {
                                foreach(string item in changed)await wire.Write("changed: "+item,owner).ConfigureAwait(false);
                                await wire.Write("OK",owner).ConfigureAwait(false);break;
                            }
                            pending??=wire.Read(8192,owner);
                            Task first=await Task.WhenAny(change,pending).WaitAsync(owner).ConfigureAwait(false);
                            if(first==pending||pending.IsCompleted)
                            {
                                string request=await pending.ConfigureAwait(false);pending=null;
                                if(request.Trim()!="noidle")
                                {await Error(wire,"idle",new(2,"Only noidle is allowed during idle"),0,owner).ConfigureAwait(false);return;}
                                await wire.Write("OK",owner).ConfigureAwait(false);break;
                            }
                        }
                        continue;
                    }
                    // A noidle that crossed an idle change on the wire has no
                    // response of its own (the outstanding idle already ended).
                    if(name=="noidle"){Args(command.Arguments,0,0);continue;}
                    await Execute(wire,command,session,0,"OK",owner).ConfigureAwait(false);
                }
                catch(ProtocolError error){await Error(wire,name,error,0,owner).ConfigureAwait(false);}
            }
        }
        catch(Exception error)when(error is IOException or SocketException or OperationCanceledException or ObjectDisposedException or DecoderFallbackException){}
        finally{Interlocked.Decrement(ref connections);}
    }
    private static Task Error(PrivateMediaLines wire,string name,ProtocolError error,int offset,CancellationToken token)=>
        wire.Write("ACK ["+error.Code+"@"+offset+"] {"+name+"} "+error.Message,token);
    private async Task<bool> Execute(PrivateMediaLines wire,Command command,Session session,int offset,string? success,CancellationToken token)
    {
        try
        {
            if(!Permitted())throw new ProtocolError(4,"Permission denied");
            if(!session.Authorized&&!PublicCommands.Contains(command.Name,StringComparer.Ordinal))
                throw new ProtocolError(4,"Permission denied");
            if(command.Name=="binarylimit")
            {
                Args(command.Arguments,1,1);session.BinaryLimit=Integer(command.Arguments[0],64,1048576);
                if(success!=null)await wire.Write(success,token).ConfigureAwait(false);
                return true;
            }
            if(command.Name is "albumart" or "readpicture")
            {
                Args(command.Arguments,2,2);uint id;
                lock(gate)
                {
                    CatalogChanged();var tracks=SelectFiles(command.Arguments[0]);
                    if(tracks.Length!=1)throw new ProtocolError(50,"No such song");
                    id=tracks[0];
                }
                var image=artwork(id);
                if(image==null)throw new ProtocolError(50,"No artwork");
                using var lease=image.Lease;
                using var transfer=CancellationTokenSource.CreateLinkedTokenSource(token,image.Revoked);
                int start=Integer(command.Arguments[1],0,image.Bytes.Length);
                int size=Math.Min(session.BinaryLimit,image.Bytes.Length-start);
                if(!Permitted())throw new ProtocolError(4,"Permission denied");
                await wire.Write("size: "+image.Bytes.Length,transfer.Token).ConfigureAwait(false);
                if(command.Name=="readpicture")await wire.Write("type: "+image.Mime,transfer.Token).ConfigureAwait(false);
                await wire.Write("binary: "+size,transfer.Token).ConfigureAwait(false);
                await wire.WriteBinary(image.Bytes.AsMemory(start,size),transfer.Token).ConfigureAwait(false);
                if(success!=null)await wire.Write(success,transfer.Token).ConfigureAwait(false);
                return true;
            }
            string[] response;
            lock(gate)
            {
                CatalogChanged();
                response=Dispatch(command,session.Authorized).ToArray();
            }
            foreach(string line in response)await wire.Write(line,token).ConfigureAwait(false);
            if(success!=null)await wire.Write(success,token).ConfigureAwait(false);
            return true;
        }
        catch(ProtocolError error){await Error(wire,command.Name,error,offset,token).ConfigureAwait(false);return false;}
    }
    private List<string> Dispatch(Command command,bool authorized)
    {
        string name=command.Name;string[] a=command.Arguments;
        var result=new List<string>();
        switch(name)
        {
            case "ping":Args(a,0,0);break;
            case "commands":
                Args(a,0,0);foreach(string value in authorized?Commands:PublicCommands)Field(result,"command",value);break;
            case "notcommands":
                Args(a,0,0);if(!authorized)foreach(string value in Commands.Except(PublicCommands))Field(result,"command",value);break;
            case "status":Args(a,0,0);Status(result);break;
            case "stats":
                Args(a,0,0);Field(result,"artists",snapshot.Tracks.Select(item=>item.Artist).OfType<string>().Distinct().Count());
                Field(result,"albums",snapshot.Tracks.Select(item=>item.Album).OfType<string>().Distinct().Count());
                Field(result,"songs",snapshot.Tracks.Length);Field(result,"db_playtime",snapshot.Tracks.Sum(item=>(long)(item.DurationMs??0))/1000);break;
            case "currentsong":
                Args(a,0,0);if(selected!=null&&queue.Contains(selected))QueueFields(result,selected,queue.IndexOf(selected));break;
            case "playlistinfo":case "plchanges":case "plchangesposid":case "playlist":
            {
                bool changes=name.StartsWith("plchanges",StringComparison.Ordinal);
                Args(a,changes?1:0,changes?2:name=="playlist"?0:1);
                if(changes&&Integer(a[0])==queueRevision)break;
                var range=a.Length>(changes?1:0)?Range(a[^1],queue.Count):(0,queue.Count);
                for(int i=range.Item1;i<range.Item2;i++)
                {
                    if(name=="plchangesposid"){Field(result,"cpos",i);Field(result,"Id",queue[i].Id);}
                    else if(name=="playlist")result.Add(i+":"+Uri(Track(queue[i].Track)));
                    else QueueFields(result,queue[i],i);
                }
                break;
            }
            case "playlistid":
                Args(a,0,1);
                if(a.Length==1){var song=SongId(Integer(a[0]));QueueFields(result,song,queue.IndexOf(song));}
                else for(int i=0;i<queue.Count;i++)QueueFields(result,queue[i],i);
                break;
            case "lsinfo":case "listall":case "listallinfo":
                Args(a,0,1);Browse(result,name,a.FirstOrDefault()??"");break;
            case "list":case "find":case "search":case "count":
                Search(result,name,a);break;
            case "tagtypes":
                Args(a,0,0);foreach(string value in Tags)Field(result,"tagtype",value);break;
            case "urlhandlers":case "decoders":Args(a,0,0);break;
            case "listplaylists":
                Args(a,0,0);foreach(var list in snapshot.Playlists)Field(result,"playlist",PlaylistUri(list));break;
            case "listplaylist":case "listplaylistinfo":
                Args(a,1,1);foreach(uint id in Playlist(a[0]).Tracks)
                {if(name=="listplaylist")Field(result,"file",Uri(Track(id)));else SongFields(result,Track(id));}break;
            case "load":
            {
                Args(a,1,2);uint[] tracks=Playlist(a[0]).Tracks;
                var range=a.Length==2?Range(a[1],tracks.Length):(0,tracks.Length);
                AddTracks(tracks[range.Item1..range.Item2],queue.Count);break;
            }
            case "add":case "addid":
            {
                Args(a,1,name=="addid"?2:1);
                uint[] tracks=SelectFiles(a[0]);
                if(name=="addid"&&tracks.Length!=1)throw new ProtocolError(2,"One song required");
                int index=a.Length==2?Integer(a[1],0,queue.Count):queue.Count;
                Song? added=AddTracks(tracks,index);
                if(name=="addid")Field(result,"Id",added!.Id);
                break;
            }
            case "delete":
            {
                Args(a,1,1);var range=Range(a[0],queue.Count);
                Remove(queue.Skip(range.Start).Take(range.End-range.Start).ToArray());break;
            }
            case "deleteid":Args(a,1,1);Remove([SongId(Integer(a[0]))]);break;
            case "clear":Args(a,0,0);StopPlayback(true);Remove(queue.ToArray());break;
            case "move":case "moveid":
            {
                Args(a,2,2);
                var range=name=="moveid"?(queue.IndexOf(SongId(Integer(a[0]))),0):Range(a[0],queue.Count);
                int start=range.Item1,end=name=="moveid"?start+1:range.Item2;
                int count=end-start,destination=Integer(a[1],0,queue.Count-count);
                if(count>0)
                {
                    var moved=queue.GetRange(start,count);queue.RemoveRange(start,count);queue.InsertRange(destination,moved);QueueChanged();
                }
                break;
            }
            case "swap":case "swapid":
            {
                Args(a,2,2);
                int first=name=="swap"?Integer(a[0],0,queue.Count-1):queue.IndexOf(SongId(Integer(a[0])));
                int second=name=="swap"?Integer(a[1],0,queue.Count-1):queue.IndexOf(SongId(Integer(a[1])));
                (queue[first],queue[second])=(queue[second],queue[first]);QueueChanged();break;
            }
            case "shuffle":
            {
                Args(a,0,1);var bounds=a.Length==1?Range(a[0],queue.Count):(0,queue.Count);
                for(int i=bounds.Item2-1;i>bounds.Item1;i--)
                {
                    int j=System.Security.Cryptography.RandomNumberGenerator.GetInt32(bounds.Item1,i+1);
                    (queue[i],queue[j])=(queue[j],queue[i]);
                }
                QueueChanged();break;
            }
            case "play":case "playid":
                Args(a,0,1);
                if(a.Length==0&&run!=null){paused=false;Notify("player");break;}
                Song? chosen=a.Length==0?selected??queue.FirstOrDefault():name=="playid"?SongId(Integer(a[0])):SongAt(Integer(a[0]));
                if(chosen==null)throw new ProtocolError(50,"No song");
                Begin(chosen);break;
            case "pause":
                Args(a,0,1);if(run!=null){paused=a.Length==0?!paused:Toggle(a[0]);Notify("player");}break;
            case "stop":Args(a,0,0);StopPlayback();break;
            case "next":case "previous":
            {
                Args(a,0,0);
                Song? next=name=="next"?Next(selected,repeat):Adjacent(selected,-1,repeat);
                if(next==null)StopPlayback();else Begin(next,0,paused);
                break;
            }
            case "seek":case "seekid":
                Args(a,2,2);Seek(name=="seekid"?SongId(Integer(a[0])):SongAt(Integer(a[0])),SeekPosition(a[1],0,false));break;
            case "seekcur":
                Args(a,1,1);
                if(selected==null)throw new ProtocolError(55,"No current song");
                Seek(selected,SeekPosition(a[0],positionMs,a[0].StartsWith('+')||a[0].StartsWith('-')));break;
            case "setvol":case "volume":
                Args(a,1,1);volume=name=="setvol"?Integer(a[0],0,100):Math.Clamp(volume+Integer(a[0],-100,100),0,100);
                Notify("mixer");break;
            case "getvol":Args(a,0,0);Field(result,"volume",volume);break;
            case "repeat":case "random":case "single":case "consume":
                Args(a,1,1);bool enabled=Toggle(a[0]);
                switch(name)
                {
                    case "repeat":repeat=enabled;break;
                    case "random":random=enabled;played.Clear();if(selected!=null)played.Add(selected.Id);break;
                    case "single":single=enabled;break;
                    case "consume":consume=enabled;break;
                }
                Notify("options");break;
            case "outputs":
                Args(a,0,0);Field(result,"outputid",0);Field(result,"outputname","MultiTunnelDL Local Audio");
                Field(result,"plugin","waveout");Field(result,"outputenabled",outputEnabled?1:0);break;
            case "enableoutput":case "disableoutput":case "toggleoutput":
                Args(a,1,1);_=Integer(a[0],0,0);
                outputEnabled=name=="enableoutput"||name=="toggleoutput"&&!outputEnabled;
                if(!outputEnabled)StopPlayback();Notify("output");break;
            case "clearerror":Args(a,0,0);issue=null;Notify("player");break;
            default:throw new ProtocolError(5,"Unknown command");
        }
        return result;
    }
    private void Status(List<string> result)
    {
        Field(result,"volume",volume);Field(result,"repeat",repeat?1:0);Field(result,"random",random?1:0);
        Field(result,"single",single?1:0);Field(result,"consume",consume?1:0);
        Field(result,"playlist",queueRevision);Field(result,"playlistlength",queue.Count);Field(result,"state",State);
        if(selected!=null&&queue.Contains(selected))
        {
            var track=Track(selected.Track);Field(result,"song",queue.IndexOf(selected));Field(result,"songid",selected.Id);
            Field(result,"elapsed",Seconds(positionMs));
            if(track.DurationMs is int ms){Field(result,"duration",Seconds(ms));Field(result,"time",positionMs/1000+":"+ms/1000);}
            if(run!=null){Field(result,"audio","48000:16:2");Field(result,"bitrate",track.BitrateKbps);}
            Song? next=Adjacent(selected,1,repeat);
            if(!random&&next!=null){Field(result,"nextsong",queue.IndexOf(next));Field(result,"nextsongid",next.Id);}
        }
        Field(result,"error",issue);
    }
    private Song? AddTracks(uint[] tracks,int index)
    {
        if(tracks.Length>MaximumQueue-queue.Count||tracks.Length>int.MaxValue-nextSong)
            throw new ProtocolError(51,"Playlist is full");
        Song? first=null;
        foreach(uint track in tracks){var song=Insert(track,index++);first??=song;}
        if(tracks.Length>0)QueueChanged();
        return first;
    }
    private uint[] SelectFiles(string path)
    {
        if(path is "" or "track")return snapshot.Tracks.Select(item=>item.Id).ToArray();
        var track=snapshot.Tracks.FirstOrDefault(item=>Uri(item)==path);
        return track==null?throw new ProtocolError(50,"No such song"):[track.Id];
    }
    private DaapLibraryPlaylist Playlist(string path)=>snapshot.Playlists.FirstOrDefault(item=>PlaylistUri(item)==path)
        ??throw new ProtocolError(50,"No such playlist");
    private void Browse(List<string> result,string name,string path)
    {
        if(name=="lsinfo"&&path.Length==0)
        {
            if(snapshot.Tracks.Length>0)Field(result,"directory","track");
            foreach(var list in snapshot.Playlists){Field(result,"playlist",PlaylistUri(list));Field(result,"Title",list.Name);}
            return;
        }
        foreach(uint id in SelectFiles(path))
        {
            if(name=="listall")Field(result,"file",Uri(Track(id)));else SongFields(result,Track(id));
        }
    }
    private static readonly string[] Tags=["Artist","Album","AlbumArtist","Title","Track","Disc","Genre","Date","Composer"];
    private static string[] Values(DaapLibraryTrack track,string tag)
    {
        string? value=tag.ToLowerInvariant() switch
        {
            "artist"=>track.Artist,"album"=>track.Album,"albumartist"=>track.AlbumArtist??track.Artist,
            "title"=>track.Title,"track"=>track.Track?.ToString(CultureInfo.InvariantCulture),
            "disc"=>track.Disc?.ToString(CultureInfo.InvariantCulture),"genre"=>track.Genre,
            "date"=>track.Year?.ToString(CultureInfo.InvariantCulture),"composer"=>track.Composer,
            "file"=>Uri(track),_=>null
        };
        if(tag.Equals("any",StringComparison.OrdinalIgnoreCase))
            return Tags.SelectMany(item=>Values(track,item)).Append(Uri(track)).ToArray();
        if(!Tags.Contains(tag,StringComparer.OrdinalIgnoreCase)&&!tag.Equals("file",StringComparison.OrdinalIgnoreCase))throw Bad();
        return [value??""];
    }
    private void Search(List<string> result,string name,string[] args)
    {
        string? output=name=="list"?args.FirstOrDefault():null;
        if(name=="list"&&(output==null||!Tags.Contains(output,StringComparer.OrdinalIgnoreCase)))throw Bad();
        string[] filters=name=="list"?args.Skip(1).ToArray():args;
        if((name is "find" or "search")&&filters.Length==0)throw Bad();
        string[] groups=[];
        if(name=="list")
        {
            int group=Array.IndexOf(filters,"group");
            if(group>=0)
            {
                var fields=filters[group..];
                if(fields.Length%2!=0||fields.Length>8)throw Bad();
                for(int i=0;i<fields.Length;i+=2)
                    if(fields[i]!="group"||!Tags.Contains(fields[i+1],StringComparer.OrdinalIgnoreCase))throw Bad();
                groups=fields.Where((_,index)=>index%2==1).ToArray();filters=filters[..group];
            }
        }
        int? start=null,end=null;
        if(filters.Length>=2&&filters[^2]=="window")
        {
            var range=Range(filters[^1],int.MaxValue-1);start=range.Start;end=range.End;
            filters=filters[..^2];
        }
        if(filters.Length>16)throw Bad();
        IEnumerable<DaapLibraryTrack> matches=snapshot.Tracks;
        bool partial=name=="search";
        if(filters.Length==1&&filters[0].TrimStart().StartsWith('('))
            matches=matches.Where(new Expression(filters[0],partial).Read());
        else
        {
            if(filters.Length%2!=0)throw Bad();
            for(int i=0;i<filters.Length;i+=2)
            {
                string tag=filters[i],value=filters[i+1];_=Values(new(0,"","","",0),tag);
                matches=matches.Where(track=>Values(track,tag).Any(field=>partial?
                    field.Contains(value,StringComparison.OrdinalIgnoreCase):field.Equals(value,StringComparison.Ordinal)));
            }
        }
        if(name=="list")
        {
            ListValues(result,matches,output!,groups,0);
        }
        else if(name=="count")
        {
            var tracks=matches.ToArray();Field(result,"songs",tracks.Length);Field(result,"playtime",tracks.Sum(item=>(long)(item.DurationMs??0))/1000);
        }
        else foreach(var track in matches.Skip(start??0).Take(end.HasValue?end.Value-start!.Value:int.MaxValue))SongFields(result,track);
    }
    private static void ListValues(List<string> result,IEnumerable<DaapLibraryTrack> tracks,string output,string[] groups,int depth)
    {
        if(depth==groups.Length)
        {
            foreach(string item in tracks.SelectMany(track=>Values(track,output)).Distinct(StringComparer.Ordinal).Order(StringComparer.OrdinalIgnoreCase))
                Field(result,output,item);
            return;
        }
        string tag=groups[depth];
        foreach(var group in tracks.GroupBy(track=>Values(track,tag)[0],StringComparer.Ordinal).OrderBy(item=>item.Key,StringComparer.OrdinalIgnoreCase))
        {Field(result,tag,group.Key);ListValues(result,group,output,groups,depth+1);}
    }
}
