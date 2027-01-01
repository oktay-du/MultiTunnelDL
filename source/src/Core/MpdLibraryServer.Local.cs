using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record MpdQueueTrack(int SongId,int Position,uint TrackId,string Title,string? Artist,string? Album,int? DurationMs);
public sealed record MpdLibraryQueue(string? Id,int Revision,MpdLibraryStatus Status,MpdQueueTrack[] Tracks,
    bool Repeat=false,bool Random=false,bool Single=false,bool Consume=false,bool OutputEnabled=true);
public sealed record MpdQueueAction(string Id,string Action,uint? TrackId=null,int? SongId=null,int? Position=null,
    int? Value=null,bool? Enabled=null,string? Revision=null,bool Confirm=false);
public sealed record MpdQueueReview(string Id,string Revision,string Action,string? Title,MpdLibraryQueue Queue);

internal sealed partial class MpdLibraryServer
{
    internal MpdLibraryQueue QueueView(string id)
    {
        lock(gate)
        {
            CatalogChanged();
            var rows=queue.Select((song,index)=>
            {
                var track=Track(song.Track);
                return new MpdQueueTrack(song.Id,index,track.Id,track.Title,track.Artist,track.Album,track.DurationMs);
            }).ToArray();
            return new(id,queueRevision,View(),rows,repeat,random,single,consume,outputEnabled);
        }
    }
    private (MpdQueueReview Review,Command Command) ReviewLocal(MpdQueueAction request)
    {
        if(!Active)throw new IOException(I18n.Diagnostic("The local MPD music control is finished.", "bcd0004c352e"));
        CatalogChanged();
        string Number(int value)=>value.ToString(CultureInfo.InvariantCulture);
        int SongNumber()=>request.SongId is int id?SongId(id).Id:throw new FormatException(I18n.Diagnostic("Select a queue title.", "5d6de763813b"));
        int Value(int min,int max)=>request.Value is int value&&value>=min&&value<=max?value:
            throw new FormatException(I18n.Diagnostic("Check the desired value of the music control.", "ea8e08f687ca"));
        int Position()=>request.Position is int position&&position>=0&&position<queue.Count?position:
            throw new FormatException(I18n.Diagnostic("Select a valid queue position.", "caf57ee05f06"));
        string ToggleValue()=>request.Enabled.HasValue?(request.Enabled.Value?"1":"0"):
            throw new FormatException(I18n.Diagnostic("Select the desired state.", "90d49a107c7f"));
        DaapLibraryTrack? track=null;
        Command command;
        switch(request.Action)
        {
            case "add":
                track=request.TrackId is uint trackId?Track(trackId):throw new FormatException(I18n.Diagnostic("Select a shared title.", "6550566c4989"));
                if(queue.Count>=MaximumQueue||nextSong>=int.MaxValue)throw new FormatException(I18n.Diagnostic("The music queue is full.", "de7e2731ac17"));
                command=new("addid",[Uri(track)]);break;
            case "remove":case "play-id":
                int song=SongNumber();track=Track(SongId(song).Track);
                command=new(request.Action=="remove"?"deleteid":"playid",[Number(song)]);break;
            case "move":
                int move=SongNumber();track=Track(SongId(move).Track);
                command=new("moveid",[Number(move),Number(Position())]);break;
            case "play":case "stop":case "next":case "previous":case "clear":case "shuffle":
                command=new(request.Action,[]);break;
            case "pause":case "resume":
                command=new("pause",[request.Action=="pause"?"1":"0"]);break;
            case "volume":command=new("setvol",[Number(Value(0,100))]);break;
            case "seek":command=new("seekcur",[Number(Value(0,86400*30))]);break;
            case "repeat":case "random":case "single":case "consume":
                command=new(request.Action,[ToggleValue()]);break;
            case "output":command=new(ToggleValue()=="1"?"enableoutput":"disableoutput",["0"]);break;
            default:throw new FormatException(I18n.Diagnostic("Unknown local MPD music action.", "858a07a3dffb"));
        }
        if((request.Action is "play" or "play-id" or "next" or "previous" or "seek")&&!outputEnabled)
            throw new FormatException(I18n.Diagnostic("Activate the MPD audio output first.", "61ab10102166"));
        if(request.Action=="play"&&queue.Count==0||request.Action=="seek"&&selected==null)
            throw new FormatException(I18n.Diagnostic("First, put a title in the queue and select it.", "321da391ae85"));
        string revision=Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            request.Id,request.Action,request.TrackId,request.SongId,request.Position,request.Value,request.Enabled,
            Catalog=snapshot.Revision,Events=Subsystems.Select(name=>events[name]).ToArray()
        },Storage.Json)));
        return(new(request.Id,revision,request.Action,track?.Title,QueueView(request.Id)),command);
    }
    internal MpdQueueReview Review(MpdQueueAction request)
    {
        if(!Permitted())throw new IOException(I18n.Diagnostic("The MPD music control was revoked.", "de41f653ea02"));
        lock(gate)
        {
            try{return ReviewLocal(request).Review;}
            catch(ProtocolError error){throw new FormatException(error.Message);}
        }
    }
    internal MpdLibraryQueue Apply(MpdQueueAction request)
    {
        if(!request.Confirm||!Permitted())throw new FormatException(I18n.Diagnostic("Confirm the local MPD music action.", "dd380e18e7d0"));
        lock(gate)
        {
            try
            {
                var current=ReviewLocal(request);
                if(current.Review.Revision!=request.Revision)throw new IOException(I18n.Diagnostic("The MPD queue has since been changed.", "ed3a465a3280"));
                _=Dispatch(current.Command,true);
                return QueueView(request.Id);
            }
            catch(ProtocolError error){throw new FormatException(error.Message);}
        }
    }
}
