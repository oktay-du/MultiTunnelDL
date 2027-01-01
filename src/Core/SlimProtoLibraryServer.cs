using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record SlimLibraryStatus(int Port=0,string State="idle",string? PlayerId=null,string? PlayerName=null,string? Model=null,
    int QueueLength=0,int? Index=null,uint? TrackId=null,long PositionMs=0,int Volume=75,bool Muted=false,int Repeat=0,int Shuffle=0,
    bool Powered=true,string? Format=null,string? Issue=null,long Bytes=0,int BufferedBytes=0,string? Discovery=null,int SleepSeconds=0,uint? PreparedTrackId=null,long PreparedTransitions=0,int? PreparedSongId=null);
public sealed record SlimLibraryQueueRow(int Index,int SongId,uint TrackId,string Title,string? Artist,string Format,int? DurationMs);
public sealed record SlimLibraryQueue(string? Id,int Revision,SlimLibraryStatus Status,SlimLibraryQueueRow[] Tracks);
public sealed record SlimLibraryAction(string Id,int Revision,string Action,uint[]? Tracks=null,int? Index=null,int? TargetIndex=null,
    int? Seconds=null,int? Volume=null,int? Mode=null,bool? Enabled=null,bool Confirm=false);

internal sealed class SlimProtoLibraryServer:IAsyncDisposable
{
    internal sealed record Resource(string Path,uint Track,string Format,int Offset,bool Converted,int Generation);
    private sealed record Song(int Id,uint Track);
    private sealed record Prepared(Song Song,Resource Resource,long Created,bool Connected=false,bool Decoded=false);
    private readonly object gate=new(),closeGate=new();
    private readonly SemaphoreSlim actions=new(1,1);
    private readonly PrivateTcpPeerListener listener;
    private readonly Func<DaapLibraryCatalog> catalog;
    private readonly Func<bool> allowed;
    private readonly LocalLink link;
    private readonly IPAddress peer;
    private readonly string name,libraryId;
    private readonly bool transcode;
    private readonly int httpPort;
    private readonly CancellationTokenSource lifetime;
    private readonly Task controlTask,discoveryTask;
    private readonly List<Song> queue=[];
    private readonly HashSet<int> played=[];
    private Stream? connection;
    private Task? closing;
    private DaapLibraryCatalog snapshot;
    private Resource? resource;
    private Prepared? prepared;
    private bool gapless,currentDecoded;
    private long transitions;
    private int revision=1,sequence=1,generation,volume=75,repeat,shuffle;
    private int? selected;
    private string? playerId,playerName,model,issue,format;
    private string state="waiting-player",discoveryState="off";
    private HashSet<string> capabilities=new(StringComparer.OrdinalIgnoreCase);
    private bool powered=true,muted,started,connectedToStream,stopNeeded;
    private long position,bytes,buffered,lastActivity,startedAt,sleepUntil;
    internal int Port=>listener.Port;
    internal bool Active=>!lifetime.IsCancellationRequested&&!controlTask.IsCompleted;

    internal SlimProtoLibraryServer(string libraryId,string name,LocalLink link,IPAddress peer,int port,int httpPort,
        bool transcode,bool discovery,Func<DaapLibraryCatalog> catalog,Func<bool> allowed,CancellationToken owner)
    {
        this.libraryId=libraryId;this.name=name;this.link=link;this.peer=peer;this.httpPort=httpPort;
        this.transcode=transcode;this.catalog=catalog;this.allowed=allowed;
        snapshot=catalog();
        queue.AddRange(snapshot.Tracks.Take(1024).Select(track=>new Song(sequence++,track.Id)));
        lifetime=CancellationTokenSource.CreateLinkedTokenSource(owner);
        try{listener=new PrivateTcpPeerListener(link,peer,port);}
        catch{lifetime.Dispose();throw;}
        controlTask=Serve();discoveryTask=discovery?Discover():Task.CompletedTask;
    }
    private bool Permitted()=>!lifetime.IsCancellationRequested&&allowed();
    private void Bump()=>revision=revision==int.MaxValue?1:revision+1;
    private void Reset(string next,string? error=null)
    {
        resource=null;prepared=null;currentDecoded=false;started=connectedToStream=false;position=bytes=buffered=0;format=null;state=next;issue=error;
        Bump();
    }
    internal void CatalogChanged()
    {
        lock(gate)
        {
            if(lifetime.IsCancellationRequested)return;
            var current=catalog();
            if(current.Revision==snapshot.Revision)return;
            snapshot=current;
            var valid=current.Tracks.Select(track=>track.Id).ToHashSet();
            if(queue.RemoveAll(song=>!valid.Contains(song.Track))>0)
            {
                played.IntersectWith(queue.Select(song=>song.Id));Bump();
                if(selected.HasValue&&queue.All(song=>song.Id!=selected)||prepared is {} pending&&queue.All(song=>song.Id!=pending.Song.Id))
                {
                    selected=null;stopNeeded=resource!=null;Reset(connection==null?"waiting-player":"ready");
                }
            }
            else Bump();
        }
    }
    private int CurrentIndex()=>selected.HasValue?queue.FindIndex(song=>song.Id==selected):-1;
    private SlimLibraryStatus StatusLocked()=>new(Port,Active?state:"closed",playerId,playerName,model,queue.Count,
        CurrentIndex() is int index&&index>=0?index:null,resource?.Track,position,volume,muted,repeat,shuffle,powered,format,
        issue,bytes,(int)Math.Min(int.MaxValue,buffered),discoveryState,sleepUntil==0?0:(int)Math.Max(0,(sleepUntil-Environment.TickCount64)/1000),prepared?.Resource.Track,transitions,prepared?.Song.Id);
    internal SlimLibraryStatus View(){CatalogChanged();lock(gate)return StatusLocked();}
    internal SlimLibraryQueue QueueView()
    {
        CatalogChanged();
        lock(gate)return new(libraryId,revision,StatusLocked(),queue.Select((song,index)=>
        {
            var track=snapshot.Tracks.First(item=>item.Id==song.Track);
            return new SlimLibraryQueueRow(index,song.Id,track.Id,track.Title,track.Artist,track.Format,track.DurationMs);
        }).ToArray());
    }
    internal Resource? FindResource(string path)
    {
                lock(gate)
        {
            if(connection==null)return null;
            if(resource is {} item&&item.Path==path)return item;
            return prepared?.Resource is {} upcoming&&upcoming.Path==path?upcoming:null;
        }
    }
    internal bool ResourceAllowed(Resource offered)
    {
        if(!Permitted())return false;
        lock(gate)return connection!=null&&(resource==offered||prepared?.Resource==offered);
    }
    private static async Task<SlimProtoWire.Message> ReadClient(Stream stream,CancellationToken token)
    {
        byte[] header=new byte[8];await stream.ReadExactlyAsync(header,token).ConfigureAwait(false);
        string type=Encoding.ASCII.GetString(header,0,4);uint length=BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(4));
        if(length>65536||type.Any(ch=>ch<32||ch>126))throw new IOException(I18n.Diagnostic("Invalid SlimProto client frame.", "4d9df1ea349a"));
        byte[] body=new byte[(int)length];await stream.ReadExactlyAsync(body,token).ConfigureAwait(false);
        return new(type,body);
    }
    private async Task Send(string type,byte[] data,CancellationToken token)
    {
        if(!Permitted())throw new IOException(I18n.Diagnostic("SlimProto release has been revoked.", "386857ffe891"));
        Stream stream;lock(gate)stream=connection??throw new IOException(I18n.Diagnostic("No SlimProto player connected.", "f7033cac1218"));
        if(type.Length!=4||data.Length>32764)throw new FormatException(I18n.Diagnostic("Invalid SlimProto server frame.", "960eb1537f20"));
        byte[] packet=new byte[6+data.Length];
        BinaryPrimitives.WriteUInt16BigEndian(packet,(ushort)(4+data.Length));
        Encoding.ASCII.GetBytes(type).CopyTo(packet,2);data.CopyTo(packet,6);
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);deadline.CancelAfter(TimeSpan.FromSeconds(5));
        await stream.WriteAsync(packet,deadline.Token).ConfigureAwait(false);await stream.FlushAsync(deadline.Token).ConfigureAwait(false);
    }
    private static byte[] StreamCommand(char command,uint value=0)
    {
        byte[] body=new byte[24];body[0]=(byte)command;
        BinaryPrimitives.WriteUInt32BigEndian(body.AsSpan(14),value);return body;
    }
    private async Task SetVolume(CancellationToken token)
    {
        int gain;bool on;
        lock(gate){gain=muted?0:volume*65536/100;on=powered;}
        byte[] data=new byte[18];data[8]=1;
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(0),(uint)gain);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(4),(uint)gain);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(10),(uint)gain);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(14),(uint)gain);
        await Send("audg",data,token).ConfigureAwait(false);
        await Send("aude",on?[1,1]:[0,0],token).ConfigureAwait(false);
    }
    private bool Has(string codec)=>capabilities.Count==0?codec=="mp3":capabilities.Contains(codec);
    private (string Format,char Codec,char Sample,bool Converted) Representation(DaapLibraryTrack track,int offset)
    {
        if(offset==0)
        {
            if(track.Format=="mp3"&&Has("mp3"))return("mp3",'m','?',false);
            if(track.Format=="flac"&&Has("flc"))return("flac",'f','?',false);
            if(track.Format=="ogg"&&Has("ogg"))return("ogg",'o','?',false);
            if(track.Format=="aac"&&Has("aac"))return("aac",'a','2',false);
            if((track.Format is "m4a" or "m4b")&&Has("aac"))return(track.Format,'a','5',false);
            if(track.Format=="wma"&&Has("wma"))return("wma",'w','?',false);
        }
        if(transcode&&Has("mp3"))return("mp3",'m','?',true);
        throw new IOException(I18n.Diagnostic("The SlimProto player does not report a suitable audio format. MP3 conversion can be activated upon sharing.", "5cd1f420fec9"));
    }
    private async Task StartSong(Song song,int offset,CancellationToken token)
    {
        CatalogChanged();
        DaapLibraryTrack track;Resource offered;char codec,sample;
        lock(gate)
        {
            if(connection==null||!powered)throw new IOException(I18n.Diagnostic("Connect a turned on SlimProto player.", "e7408a1625ca"));
            if(!queue.Contains(song))throw new IOException("The selected title has been removed from the queue.");
            track=snapshot.Tracks.First(item=>item.Id==song.Track);
            if(offset<0||offset>604800||track.DurationMs is >0&&offset*1000L>=track.DurationMs.Value)
                throw new FormatException(I18n.Diagnostic("The desired time position is outside the title.", "c94f98630988"));
            var representation=Representation(track,offset);
            codec=representation.Codec;sample=representation.Sample;
            selected=song.Id;played.Add(selected.Value);
            Reset("buffering");position=offset*1000L;format=representation.Format;
            offered=new("/slim/"+Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24))+"."+format,track.Id,format,offset,
                representation.Converted,++generation);
            resource=offered;startedAt=Environment.TickCount64;
        }
        try
        {
            await Send("strm",StreamCommand('q'),token).ConfigureAwait(false);
            await SetVolume(token).ConfigureAwait(false);
            if(!ResourceAllowed(offered))throw new IOException(I18n.Diagnostic("The selected music title has been revoked.", "87bb18fd8d52"));
            await OfferStream(offered,codec,sample,token).ConfigureAwait(false);
        }
        catch
        {
            lock(gate)if(resource==offered)Reset("failed","The SlimProto playback launch has not been confirmed.");
            throw;
        }
    }
    private async Task OfferStream(Resource offered,char codec,char sample,CancellationToken token)
    {
        if(!ResourceAllowed(offered))throw new IOException(I18n.Diagnostic("The selected music title has been revoked.", "87bb18fd8d52"));
        byte[] body=StreamCommand('s');body[1]=(byte)'1';body[2]=(byte)codec;body[3]=(byte)sample;
        body[4]=body[5]=body[6]=(byte)'?';body[7]=8;body[8]=(byte)'0';body[10]=(byte)'0';body[12]=1;
        BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(18),(ushort)httpPort);
        string header="GET "+offered.Path+" HTTP/1.0\r\nHost: "+link.Address+":"+httpPort.ToString(CultureInfo.InvariantCulture)+"\r\nConnection: close\r\n\r\n";
        await Send("strm",[..body,..Encoding.ASCII.GetBytes(header)],token).ConfigureAwait(false);
    }

    private async Task PrepareNext(CancellationToken token)
    {
        Prepared? candidate=null;
        char codec='?',sample='?';
        CatalogChanged();
        lock(gate)
        {
            if(!gapless||!currentDecoded||!started||prepared!=null||connection==null||!powered||resource==null)return;
            int index=NextIndex(false,true);
            if(index<0)return;
            var song=queue[index];var item=snapshot.Tracks.First(track=>track.Id==song.Track);
            try
            {
                var representation=Representation(item,0);
                codec=representation.Codec;sample=representation.Sample;
                var offered=new Resource("/slim/"+Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24))+"."+representation.Format,
                    item.Id,representation.Format,0,representation.Converted,++generation);
                candidate=new(song,offered,Environment.TickCount64);
                prepared=candidate;Bump();
            }
            catch(IOException error){issue=TvLibrary.Title(error.Message,180);currentDecoded=false;return;}
        }
        if(candidate==null)return;
        try{await OfferStream(candidate.Resource,codec,sample,token).ConfigureAwait(false);}
        catch
        {
            lock(gate)if(prepared==candidate){prepared=null;currentDecoded=false;Bump();}
            throw;
        }
    }

    private async Task StopSong(CancellationToken token)
    {
        bool connected;lock(gate){connected=connection!=null;Reset(connected?"ready":"waiting-player");}
        if(connected)await Send("strm",StreamCommand('q'),token).ConfigureAwait(false);
    }
    private int NextIndex(bool previous,bool automatic)
    {
        int index=CurrentIndex();
        if(queue.Count==0)return -1;
        if(previous)return Math.Max(0,index-1);
        if(automatic&&repeat==1&&index>=0)return index;
        if(shuffle!=0)
        {
            var remaining=queue.Select((song,i)=>(song,i)).Where(item=>!played.Contains(item.song.Id)).ToArray();
            if(remaining.Length==0&&repeat==2){played.Clear();remaining=queue.Select((song,i)=>(song,i)).ToArray();}
            if(remaining.Length==0)return -1;
            if(shuffle==2&&index>=0)
            {
                string? album=snapshot.Tracks.First(track=>track.Id==queue[index].Track).Album;
                var same=remaining.FirstOrDefault(item=>snapshot.Tracks.First(track=>track.Id==item.song.Track).Album==album);
                if(same.song!=null)return same.i;
            }
            return remaining[RandomNumberGenerator.GetInt32(remaining.Length)].i;
        }
        return index+1<queue.Count?index+1:repeat==2?0:-1;
    }
    private async Task Advance(bool previous,bool automatic,CancellationToken token)
    {
        Song? next;
        lock(gate){int index=NextIndex(previous,automatic);next=index<0?null:queue[index];}
        if(next==null)await StopSong(token).ConfigureAwait(false);
        else await StartSong(next,0,token).ConfigureAwait(false);
    }
    internal async Task<SlimLibraryQueue> Apply(SlimLibraryAction request,bool enforceRevision,CancellationToken token)
    {
        if(!request.Confirm||request.Id!=libraryId||!Permitted())throw new FormatException(I18n.Diagnostic("Confirm the specific SlimProto action.", "562ee3d64151"));
        await actions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            CatalogChanged();
            lock(gate)if(enforceRevision&&request.Revision!=revision)throw new IOException(I18n.Diagnostic("The SlimProto queue has been changed.", "bea66b8e5753"));
            void CheckRevision()
            {
                if(enforceRevision&&request.Revision!=revision)throw new IOException(I18n.Diagnostic("The SlimProto queue has been changed.", "bea66b8e5753"));
            }
            int ReadIndex()=>request.Index is int index&&index>=0&&index<queue.Count?index:
                throw new FormatException(I18n.Diagnostic("Select a valid SlimProto queue index.", "4f990fc43184"));
            switch(request.Action)
            {
                case "add":case "insert":case "replace":
                {
                    if(request.Tracks is not {Length:>0 and <=1024} requested)throw new FormatException(I18n.Diagnostic("Select music titles.", "65d18e873a9c"));
                    bool replace=request.Action=="replace";
                    Song? first=null;
                    lock(gate)
                    {
                        CheckRevision();
                        if(requested.Any(id=>snapshot.Tracks.All(track=>track.Id!=id))||(!replace&&queue.Count+requested.Length>1024))
                            throw new FormatException(I18n.Diagnostic("The selected music tracks are not available.", "ab4a8b9223d2"));
                    }
                    if(replace)await StopSong(token).ConfigureAwait(false);
                    lock(gate)
                    {
                        if(requested.Any(id=>snapshot.Tracks.All(track=>track.Id!=id)))
                            throw new IOException(I18n.Diagnostic("The selected music tracks were changed during the action.", "98123b93f69f"));
                        if(replace){queue.Clear();selected=null;played.Clear();}
                        int at=request.Action=="insert"?CurrentIndex()+1:queue.Count;
                        queue.InsertRange(at,requested.Select(id=>new Song(sequence++,id)));Bump();
                        if(replace)first=queue[0];
                    }
                    if(first!=null)await StartSong(first,0,token).ConfigureAwait(false);
                    break;
                }
                case "clear":
                    await StopSong(token).ConfigureAwait(false);
                    lock(gate){queue.Clear();played.Clear();selected=null;Bump();}break;
                case "remove":
                {
                    bool current;Song song;
                    lock(gate){CheckRevision();song=queue[ReadIndex()];current=song.Id==selected||song.Id==prepared?.Song.Id;}
                    if(current)await StopSong(token).ConfigureAwait(false);
                    lock(gate){if(current)selected=null;played.Remove(song.Id);queue.Remove(song);Bump();}
                    break;
                }
                case "move":
                {
                    lock(gate)
                    {
                        CheckRevision();int index=ReadIndex();
                        if(request.TargetIndex is not int target||target<0||target>=queue.Count)throw new FormatException(I18n.Diagnostic("Select the desired list position.", "66d50f3f759f"));
                        var song=queue[index];queue.RemoveAt(index);queue.Insert(target,song);Bump();
                    }
                    break;
                }
                case "play":
                {
                    bool resume;Song? song=null;
                    lock(gate)
                    {
                        CheckRevision();resume=state=="paused"&&resource!=null&&request.Index==null;
                        if(!resume)
                        {
                            int index=request.Index??Math.Max(0,CurrentIndex());
                            if(index<0||index>=queue.Count)throw new FormatException(I18n.Diagnostic("Choose a title from the queue.", "ffbe6401e6e3"));
                            song=queue[index];
                        }
                    }
                    if(resume){await Send("strm",StreamCommand('u'),token).ConfigureAwait(false);lock(gate)state="playing";}
                    else await StartSong(song!,0,token).ConfigureAwait(false);
                    break;
                }
                case "pause":case "resume":
                    lock(gate)if(resource==null)throw new IOException(I18n.Diagnostic("No SlimProto title active.", "db0183a3bab9"));
                    await Send("strm",StreamCommand(request.Action=="pause"?'p':'u'),token).ConfigureAwait(false);
                    lock(gate)state=request.Action=="pause"?"paused":"playing";break;
                case "stop":await StopSong(token).ConfigureAwait(false);break;
                case "next":await Advance(false,false,token).ConfigureAwait(false);break;
                case "previous":await Advance(true,false,token).ConfigureAwait(false);break;
                case "seek":
                {
                    Song current;
                    lock(gate){CheckRevision();int index=CurrentIndex();current=index>=0?queue[index]:throw new IOException(I18n.Diagnostic("No SlimProto title selected.", "febee271ba27"));}
                    await StartSong(current,request.Seconds??throw new FormatException(I18n.Diagnostic("Specify a reproduction position.", "82fcd570cba9")),token).ConfigureAwait(false);break;
                }
                case "volume":case "mute":case "power":
                {
                    bool connected,turnOff=false;
                    lock(gate)
                    {
                        if(request.Action=="volume")volume=request.Volume is >=0 and <=100?request.Volume.Value:throw new FormatException(I18n.Diagnostic("Specify the volume between 0 and 100.", "504672d8c334"));
                        else if(request.Action=="mute")muted=request.Enabled??throw new FormatException(I18n.Diagnostic("Specify the silent status.", "01260ba12ba6"));
                        else{powered=request.Enabled??throw new FormatException(I18n.Diagnostic("Select on or off.", "321000fb17d3"));turnOff=!powered&&resource!=null;}
                        connected=connection!=null;
                    }
                    if(turnOff)await StopSong(token).ConfigureAwait(false);
                    if(connected)await SetVolume(token).ConfigureAwait(false);break;
                }
                case "repeat":case "shuffle":
                    if(request.Mode is not (>=0 and <=2))throw new FormatException(I18n.Diagnostic("Select playback mode 0 to 2.", "4aa3b8c51dda"));
                    lock(gate){if(request.Action=="repeat")repeat=request.Mode.Value;else{shuffle=request.Mode.Value;played.Clear();if(selected.HasValue)played.Add(selected.Value);}Bump();}
                    break;
                case "sleep":
                    if(request.Seconds is not (>=0 and <=86400))throw new FormatException(I18n.Diagnostic("Sleep timers between 0 and 86400 seconds.", "78de0d08671a"));
                    lock(gate)sleepUntil=request.Seconds.Value==0?0:Environment.TickCount64+request.Seconds.Value*1000L;break;
                default:throw new FormatException(I18n.Diagnostic("Unknown SlimProto playback action.", "ec1fcd24683e"));
            }
            return QueueView();
        }
        finally{actions.Release();}
    }
    private async Task Handle(SlimProtoWire.Message message,CancellationToken token)
    {
        byte[] data=message.Data;lastActivity=Environment.TickCount64;
        if(message.Type=="SETD"&&data.Length>1&&data[0]==0)
        {
            string label=TvLibrary.Title(Encoding.UTF8.GetString(data,1,data.Length-1).TrimEnd('\0'),96);
            if(label.Length>0)lock(gate)playerName=label;
            return;
        }
        if(message.Type=="RESP")
        {
            lock(gate)
            {
                if(prepared!=null)prepared=prepared with{Connected=true};
                else if(resource!=null)connectedToStream=true;
            }
            return;
        }
        if(message.Type!="STAT"||data.Length<4)return;
        string code=Encoding.ASCII.GetString(data,0,4);bool advance=false,prepare=false;
        lock(gate)
        {
            if(resource==null)return;
            bool promoted=false;
            if(code=="STMs"&&prepared is {Connected:true} next)
            {
                resource=next.Resource;selected=next.Song.Id;played.Add(next.Song.Id);
                prepared=null;currentDecoded=next.Decoded;position=bytes=buffered=0;
                format=resource.Format;connectedToStream=true;transitions++;Bump();promoted=true;
            }
            bool incoming=prepared!=null&&code is ("STMc" or "STMh" or "STMe" or "STMl" or "STMd" or "STMn");
            if(!incoming)
            {
                if(data.Length>=23)bytes=(long)Math.Min((ulong)long.MaxValue,BinaryPrimitives.ReadUInt64BigEndian(data.AsSpan(15)));
                if(data.Length>=37)buffered=SlimProtoWire.U32(data,33);
                if(!promoted)
                {
                    if(started&&data.Length>=47)position=resource.Offset*1000L+SlimProtoWire.U32(data,43);
                    else if(started&&data.Length>=41)position=resource.Offset*1000L+SlimProtoWire.U32(data,37)*1000L;
                }
            }
            switch(code)
            {
                case "STMc":case "STMh":case "STMe":
                    if(prepared!=null)prepared=prepared with{Connected=true};
                    else connectedToStream=true;
                    break;
                case "STMa":case "STMs":
                    if(connectedToStream){started=true;state="playing";issue=null;prepare=currentDecoded;}
                    break;
                case "STMd":
                    if(prepared!=null)prepared=prepared with{Decoded=true};
                    else{currentDecoded=true;prepare=started;}
                    break;
                case "STMp":if(started)state="paused";break;
                case "STMr":if(started)state="playing";break;
                case "STMn":
                    if(prepared!=null){prepared=null;currentDecoded=false;issue="The prepared title could not be decoded.";Bump();}
                    else Reset("failed","The player reports an unsupported audio format or a decoder error.");
                    break;
                case "STMo":if(started&&state!="paused")state="buffering";break;
                case "STMu":advance=started&&prepared==null;break;
                case "STMt":if(started&&state=="buffering"&&buffered>0)state="playing";break;
            }
        }
        try
        {
            if(advance)await Advance(false,true,token).ConfigureAwait(false);
            else if(prepare)await PrepareNext(token).ConfigureAwait(false);
        }
        catch(Exception error)when(error is IOException or FormatException)
        {lock(gate)Reset("failed",TvLibrary.Title(error.Message,180));}
    }
    private async Task Tick(CancellationToken token)
    {
        CatalogChanged();bool stop,expired;
        lock(gate)
        {
            stop=stopNeeded;stopNeeded=false;
            expired=sleepUntil!=0&&sleepUntil<=Environment.TickCount64;
            if(expired){sleepUntil=0;powered=false;}
            if(prepared is {} upcoming&&!upcoming.Decoded&&state!="paused"&&Environment.TickCount64-upcoming.Created>90000)
            {Reset("failed","The next SlimProto title has not been provided.");stop=true;}
            if(resource!=null&&!started&&Environment.TickCount64-startedAt>90000)
            {Reset("failed","The selected player did not confirm the audio launch.");stop=true;}
        }
        if(expired)await StopSong(token).ConfigureAwait(false);
        else if(stop)await Send("strm",StreamCommand('q'),token).ConfigureAwait(false);
        if(expired)await SetVolume(token).ConfigureAwait(false);
        await Send("strm",StreamCommand('t',unchecked((uint)Environment.TickCount64)),token).ConfigureAwait(false);
    }
    private async Task Serve()
    {
        var token=lifetime.Token;
        try
        {
            while(Permitted())
            {
                using var wire=await listener.Accept(token).ConfigureAwait(false);
                Task<SlimProtoWire.Message>? pending=null;
                using var session=CancellationTokenSource.CreateLinkedTokenSource(token);
                try
                {
                    using var handshake=CancellationTokenSource.CreateLinkedTokenSource(session.Token);handshake.CancelAfter(TimeSpan.FromSeconds(12));
                    var hello=await ReadClient(wire,handshake.Token).ConfigureAwait(false);
                    if(hello.Type!="HELO"||hello.Data.Length<8)throw new IOException(I18n.Diagnostic("The selected receiver does not send a SlimProto device identifier.", "594de99aea69"));
                    string id=string.Join(":",hello.Data.Skip(2).Take(6).Select(value=>value.ToString("x2")));
                    string caps=hello.Data.Length>36?Encoding.ASCII.GetString(hello.Data,36,hello.Data.Length-36).TrimEnd('\0'):"";
                    var fields=caps.Split(',',StringSplitOptions.RemoveEmptyEntries);
                    await actions.WaitAsync(token).ConfigureAwait(false);
                    try
                    {
                        lock(gate)
                        {
                            if(playerId!=null&&playerId!=id)throw new IOException(I18n.Diagnostic("The SlimProto game recognition at the selected address has changed.", "22e51895703a"));
                            playerId=id;model=TvLibrary.Title(fields.FirstOrDefault(field=>field.StartsWith("ModelName=",StringComparison.Ordinal))?[10..]??"",96);
                            playerName??=model is {Length:>0}?model:"SlimProto "+id;
                            capabilities=new(fields.Where(field=>!field.Contains('=')&&field.Length<=16),StringComparer.OrdinalIgnoreCase);
                            gapless=fields.Contains("MultiTunnelDLGapless=1",StringComparer.Ordinal);
                            connection=wire;Reset("ready");lastActivity=Environment.TickCount64;
                        }
                        await Send("vers",Encoding.ASCII.GetBytes("9.0.0"),token).ConfigureAwait(false);
                        await Send("setd",[0],token).ConfigureAwait(false);
                        await SetVolume(token).ConfigureAwait(false);
                    }
                    finally{actions.Release();}
                    long tick=Environment.TickCount64;
                    while(Permitted()&&!session.IsCancellationRequested)
                    {
                        pending??=ReadClient(wire,session.Token);
                        var complete=await Task.WhenAny(pending,Task.Delay(250,session.Token)).ConfigureAwait(false);
                        if(complete==pending)
                        {
                            var message=await pending.ConfigureAwait(false);pending=null;
                            if(message.Type=="BYE!")break;
                            await actions.WaitAsync(token).ConfigureAwait(false);
                            try{await Handle(message,token).ConfigureAwait(false);}
                            finally{actions.Release();}
                        }
                        if(Environment.TickCount64-lastActivity>45000)throw new IOException("SlimProto player no longer answers.");
                        if(Environment.TickCount64-tick>=1000)
                        {
                            await actions.WaitAsync(token).ConfigureAwait(false);
                            try{await Tick(token).ConfigureAwait(false);}
                            finally{actions.Release();}
                            tick=Environment.TickCount64;
                        }
                    }
                }
                catch(OperationCanceledException)when(token.IsCancellationRequested){}
                catch(Exception error)when(error is not OutOfMemoryException)
                {lock(gate)issue=TvLibrary.Title(error.Message,180);}
                finally
                {
                    await session.CancelAsync().ConfigureAwait(false);
                    if(pending!=null)await ((Task)pending).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                    await actions.WaitAsync().ConfigureAwait(false);
                    try{lock(gate){if(connection==wire)connection=null;Reset("waiting-player",issue);}}
                    finally{actions.Release();}
                }
            }
        }
        catch(Exception error)when(error is IOException or SocketException or OperationCanceledException or ObjectDisposedException){}
    }
    private async Task Discover()
    {
        var token=lifetime.Token;
        try
        {
            using var socket=link.NewSocket(SocketType.Dgram,ProtocolType.Udp);
            socket.ExclusiveAddressUse=true;socket.Bind(new IPEndPoint(link.Address,Port));
            lock(gate)discoveryState="active";
            byte[] buffer=new byte[1500];
            Dictionary<string,string> values=new(StringComparer.Ordinal)
            {["NAME"]=name,["JSON"]=httpPort.ToString(CultureInfo.InvariantCulture),["VERS"]="9.0.0",["UUID"]=libraryId,["IPAD"]=link.Address.ToString()};
            while(Permitted())
            {
                var message=await socket.ReceiveFromAsync(buffer.AsMemory(),SocketFlags.None,new IPEndPoint(IPAddress.Any,0),token).ConfigureAwait(false);
                if(message.RemoteEndPoint is not IPEndPoint remote||!link.IsPeer(remote.Address,peer)||message.ReceivedBytes<6||buffer[0]!='e')continue;
                using var reply=new MemoryStream();reply.WriteByte((byte)'E');
                int at=1;var tags=new HashSet<string>(StringComparer.Ordinal);bool valid=true;
                while(at<message.ReceivedBytes)
                {
                    if(message.ReceivedBytes-at<5){valid=false;break;}
                    string key=Encoding.ASCII.GetString(buffer,at,4);int length=buffer[at+4];at+=5;
                    if(length>message.ReceivedBytes-at||!tags.Add(key)){valid=false;break;}
                    at+=length;
                    if(!values.TryGetValue(key,out string? value))continue;
                    byte[] data=Encoding.UTF8.GetBytes(value);
                    if(data.Length>255)continue;
                    reply.Write(Encoding.ASCII.GetBytes(key));reply.WriteByte((byte)data.Length);reply.Write(data);
                }
                if(valid&&reply.Length>1&&Permitted())await socket.SendToAsync(reply.ToArray().AsMemory(),SocketFlags.None,remote,token).ConfigureAwait(false);
            }
        }
        catch(Exception error)when(error is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {lock(gate)discoveryState=token.IsCancellationRequested?"off":"unavailable";}
    }
    public ValueTask DisposeAsync(){lock(closeGate)return new(closing??=Close());}
    private async Task Close()
    {
        await lifetime.CancelAsync().ConfigureAwait(false);await listener.DisposeAsync().ConfigureAwait(false);
        await Task.WhenAll(controlTask,discoveryTask).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        lifetime.Dispose();
    }
}
