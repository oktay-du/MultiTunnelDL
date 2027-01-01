using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record MpdLibraryStatus(int Port=0,string State="idle",int Connections=0,int QueueLength=0,
    int? SongId=null,uint? TrackId=null,long PositionMs=0,int Volume=100,string? Issue=null);
internal sealed record MpdArtworkSource(byte[] Bytes,string Mime,IDisposable Lease,CancellationToken Revoked);

internal sealed partial class MpdLibraryServer:IAsyncDisposable
{
    private const int MaximumQueue=1024;
    private sealed record Song(int Id,uint Track);
    private sealed class Run(Song song,long position,CancellationToken token)
    {
        internal readonly Song Song=song;
        internal readonly long Position=position;
        internal readonly CancellationTokenSource Stop=CancellationTokenSource.CreateLinkedTokenSource(token);
    }
    private sealed class ProtocolError(int code,string message):Exception(message)
    {internal int Code{get;}=code;}
    private static readonly string[] Subsystems=["database","stored_playlist","playlist","player","mixer","options","output"];
    private static readonly string[] PublicCommands=["ping","close","password","commands","notcommands"];
    private static readonly string[] Commands=
    [
        ..PublicCommands,"status","stats","currentsong","playlistinfo","playlistid","playlist","plchanges","plchangesposid",
        "lsinfo","listall","listallinfo","list","find","search","count","tagtypes","urlhandlers","decoders",
        "listplaylists","listplaylist","listplaylistinfo","load","add","addid","delete","deleteid","clear",
        "move","moveid","swap","swapid","shuffle","play","playid","pause","stop","next","previous",
        "seek","seekid","seekcur","setvol","volume","getvol","repeat","random","single","consume",
        "idle","noidle","outputs","enableoutput","disableoutput","toggleoutput","clearerror",
        "readpicture","albumart","binarylimit"
    ];
    private readonly object gate=new(),closeGate=new();
    private readonly PrivateTcpPeerListener listener;
    private readonly Func<DaapLibraryCatalog> catalog;
    private readonly Func<uint,MpdPlaybackSource?> acquire;
    private readonly Func<uint,MpdArtworkSource?> artwork;
    private readonly Func<bool> allowed;
    private readonly Func<string,bool> authenticate;
    private readonly bool needsPassword;
    private readonly string decoder;
    private readonly CancellationTokenSource lifetime;
    private readonly Task serve;
    private readonly List<Song> queue=[];
    private readonly HashSet<int> played=[];
    private readonly Dictionary<string,long> events=Subsystems.ToDictionary(name=>name,_=>0L,StringComparer.Ordinal);
    private TaskCompletionSource signal=new(TaskCreationOptions.RunContinuationsAsynchronously);
    private DaapLibraryCatalog snapshot;
    private int nextSong=1,queueRevision,connections,volume=100;
    private Song? selected;
    private Run? run;
    private Task playback=Task.CompletedTask;
    private Task? closing;
    private bool paused,repeat,random,single,consume,outputEnabled=true;
    private long positionMs;
    private string? issue;
    internal int Port=>listener.Port;
    internal bool Active=>!lifetime.IsCancellationRequested&&!serve.IsCompleted;
    internal Task Completion=>serve;

    internal MpdLibraryServer(LocalLink link,IPAddress peer,int port,string decoder,bool needsPassword,
        Func<string,bool> authenticate,Func<DaapLibraryCatalog> catalog,Func<uint,MpdPlaybackSource?> acquire,
        Func<uint,MpdArtworkSource?> artwork,
        Func<bool> allowed,CancellationToken owner)
    {
        this.decoder=decoder;this.needsPassword=needsPassword;this.authenticate=authenticate;
        this.catalog=catalog;this.acquire=acquire;this.artwork=artwork;this.allowed=allowed;
        snapshot=catalog();
        lifetime=CancellationTokenSource.CreateLinkedTokenSource(owner);
        try{listener=new PrivateTcpPeerListener(link,peer,port);}
        catch{lifetime.Dispose();throw;}
        serve=Serve();
    }
    internal MpdLibraryStatus View()
    {
        lock(gate)return new(Port,Active?State:"closed",Volatile.Read(ref connections),queue.Count,
            selected?.Id,selected?.Track,positionMs,volume,issue);
    }
    private string State=>run==null?"stop":paused?"pause":"play";
    private bool Permitted()=>!lifetime.IsCancellationRequested&&allowed();
    private void Notify(params string[] subsystems)
    {
        foreach(string item in subsystems)events[item]++;
        signal.TrySetResult();signal=new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    private void QueueChanged(){queueRevision=queueRevision==int.MaxValue?1:queueRevision+1;Notify("playlist");}
    internal void CatalogChanged()
    {
        lock(gate)
        {
            if(lifetime.IsCancellationRequested)return;
            var current=catalog();
            if(current.Revision==snapshot.Revision)return;
            snapshot=current;
            var valid=current.Tracks.Select(item=>item.Id).ToHashSet();
            if(selected!=null&&!valid.Contains(selected.Track))StopPlayback(clearSelection:true);
            if(queue.RemoveAll(item=>!valid.Contains(item.Track))>0)
            {
                played.IntersectWith(queue.Select(item=>item.Id));QueueChanged();
            }
            Notify("database","stored_playlist");
        }
    }
    private DaapLibraryTrack Track(uint id)=>snapshot.Tracks.FirstOrDefault(item=>item.Id==id)
        ??throw new ProtocolError(50,"No such song");
    private static string Uri(DaapLibraryTrack track)=>"track/"+track.Id.ToString(CultureInfo.InvariantCulture)+"."+track.Format;
    private static string PlaylistUri(DaapLibraryPlaylist item)=>"list-"+item.Id.ToString(CultureInfo.InvariantCulture);
    private Song SongId(int id)=>queue.FirstOrDefault(item=>item.Id==id)??throw new ProtocolError(50,"No such song");
    private Song SongAt(int index)=>index>=0&&index<queue.Count?queue[index]:throw new ProtocolError(2,"Bad song index");
    private Song? Adjacent(Song? song,int delta,bool wrap)
    {
        if(queue.Count==0)return null;
        int index=song==null?-1:queue.IndexOf(song);
        if(index<0)return delta<0?queue[^1]:queue[0];
        int next=index+delta;
        return next>=0&&next<queue.Count?queue[next]:wrap?(delta<0?queue[^1]:queue[0]):null;
    }
    private Song? Next(Song? previous,bool wrap)
    {
        if(!random)return Adjacent(previous,1,wrap);
        var options=queue.Where(item=>!played.Contains(item.Id)&&item!=previous).ToArray();
        if(options.Length==0&&wrap)
        {
            played.Clear();
            options=queue.Where(item=>item!=previous).ToArray();
            if(options.Length==0)return queue.FirstOrDefault();
        }
        return options.Length==0?null:options[RandomNumberGenerator.GetInt32(options.Length)];
    }
    private void StopPlayback(bool clearSelection=false)
    {
        Run? old=run;run=null;paused=false;positionMs=0;
        if(clearSelection)selected=null;
        old?.Stop.Cancel();
        Notify("player");
    }
    private void Begin(Song song,long position=0,bool startPaused=false)
    {
        _=Track(song.Track);
        if(!outputEnabled)throw new ProtocolError(52,"Audio output disabled");
        if(lifetime.IsCancellationRequested)throw new ProtocolError(4,"Library access revoked");
        run?.Stop.Cancel();
        selected=song;positionMs=position;paused=startPaused;issue=null;played.Add(song.Id);
        var current=new Run(song,position,lifetime.Token);
        run=current;
        Task previous=playback;
        playback=Task.Run(()=>PlayAfter(previous,current));
        Notify("player");
    }
    private async Task PlayAfter(Task previous,Run current)
    {
        Exception? failure=null;bool finished=false;
        try
        {
            await previous.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            current.Stop.Token.ThrowIfCancellationRequested();
            var source=acquire(current.Song.Track)??throw new IOException(I18n.Diagnostic("The music selection was revoked.", "31e3fa89829e"));
            await MpdLibraryPlayback.Play(decoder,source,current.Position,
                ()=>{lock(gate)return(paused,volume);},
                value=>{lock(gate){if(run==current)positionMs=value;}},current.Stop.Token).ConfigureAwait(false);
            finished=true;
        }
        catch(OperationCanceledException)when(current.Stop.IsCancellationRequested||lifetime.IsCancellationRequested){}
        catch(Exception error)when(error is IOException or UnauthorizedAccessException or OperationCanceledException or
            InvalidOperationException or System.ComponentModel.Win32Exception or FormatException)
        {failure=error;}
        finally
        {
            lock(gate)
            {
                if(run==current)
                {
                    run=null;paused=false;
                    if(failure!=null)issue="Local audio playback failed";
                    if(finished&&!lifetime.IsCancellationRequested)
                    {
                        Song? next=single?(repeat&&!consume?current.Song:null):Next(current.Song,repeat);
                        if(consume)
                        {
                            queue.Remove(current.Song);played.Remove(current.Song.Id);QueueChanged();
                            if(next==current.Song)next=null;
                        }
                        selected=next??(consume?null:current.Song);
                        positionMs=0;
                        if(next!=null&&outputEnabled&&!lifetime.IsCancellationRequested)
                        {
                            try{Begin(next);}
                            catch(ProtocolError){issue="Local audio playback stopped";}
                        }
                    }
                    Notify("player");
                }
                current.Stop.Dispose();
            }
        }
    }
    private static string Scalar(object value)=>Convert.ToString(value,CultureInfo.InvariantCulture)??"";
    private static string Safe(string value)=>new(value.Select(character=>char.IsControl(character)?' ':character).ToArray());
    private static void Field(List<string> lines,string name,object? value)
    {
        if(value!=null)lines.Add(name+": "+Safe(Scalar(value)));
    }
    private static string Seconds(long milliseconds)=>(milliseconds/1000d).ToString("0.000",CultureInfo.InvariantCulture);
    private static void SongFields(List<string> lines,DaapLibraryTrack track)
    {
        Field(lines,"file",Uri(track));Field(lines,"Title",track.Title);Field(lines,"Artist",track.Artist);
        Field(lines,"Album",track.Album);Field(lines,"AlbumArtist",track.AlbumArtist);Field(lines,"Genre",track.Genre);
        Field(lines,"Date",track.Year);Field(lines,"Track",track.Track);Field(lines,"Disc",track.Disc);
        Field(lines,"Composer",track.Composer);
        if(track.DurationMs is int ms){Field(lines,"duration",Seconds(ms));Field(lines,"Time",ms/1000);}
    }
    private void QueueFields(List<string> lines,Song song,int index)
    {SongFields(lines,Track(song.Track));Field(lines,"Pos",index);Field(lines,"Id",song.Id);}
    private static ProtocolError Bad()=>new(2,"Bad arguments");
    private static void Args(string[] args,int minimum,int maximum)
    {if(args.Length<minimum||args.Length>maximum)throw Bad();}
    private static int Integer(string value,int minimum=0,int maximum=int.MaxValue)
    {return int.TryParse(value,NumberStyles.Integer,CultureInfo.InvariantCulture,out int parsed)&&parsed>=minimum&&parsed<=maximum?parsed:throw Bad();}
    private static bool Toggle(string value)=>value switch{"0"=>false,"1"=>true,_=>throw Bad()};
    private static (int Start,int End) Range(string value,int count)
    {
        string[] parts=value.Split(':');
        int start=Integer(parts[0],0,count);
        int end=parts.Length switch{1=>Math.Min(count,start+1),2=>parts[1].Length==0?count:Integer(parts[1],start,count),_=>throw Bad()};
        return(start,end);
    }
    private static long SeekPosition(string value,long current,bool relative)
    {
        if(!double.TryParse(value,NumberStyles.Float,CultureInfo.InvariantCulture,out double seconds)||
            !double.IsFinite(seconds)||Math.Abs(seconds)>86400*30)throw Bad();
        double ms=seconds*1000+(relative?current:0);
        if(ms<0)return 0;
        return (long)ms;
    }
    private void Seek(Song song,long position)
    {
        var track=Track(song.Track);
        if(track.DurationMs is int duration)position=Math.Min(position,Math.Max(0,duration-1));
        Begin(song,position,paused);
    }
    private Song Insert(uint track,int index)
    {
        if(queue.Count>=MaximumQueue||nextSong==int.MaxValue)throw new ProtocolError(51,"Playlist is full");
        var item=new Song(nextSong++,track);queue.Insert(index,item);return item;
    }
    private void Remove(Song[] songs)
    {
        if(songs.Length==0)return;
        bool removeCurrent=selected!=null&&songs.Contains(selected);
        int index=selected==null?0:queue.IndexOf(selected);
        bool wasPlaying=run!=null,wasPaused=paused;
        if(removeCurrent)StopPlayback(true);
        queue.RemoveAll(songs.Contains);
        foreach(var song in songs)played.Remove(song.Id);
        QueueChanged();
        if(removeCurrent&&queue.Count>0)
        {
            selected=queue[Math.Clamp(index,0,queue.Count-1)];
            if(wasPlaying&&outputEnabled)Begin(selected,0,wasPaused);
        }
    }
    private async Task Serve()
    {
        var token=lifetime.Token;var clients=new List<Task>();
        try
        {
            while(Permitted())
            {
                clients.RemoveAll(task=>task.IsCompleted);
                if(clients.Count>=4){await Task.WhenAny(clients).WaitAsync(token).ConfigureAwait(false);continue;}
                var stream=await listener.Accept(token).ConfigureAwait(false);
                if(!Permitted()){stream.Dispose();break;}
                clients.Add(Handle(stream,token));
            }
        }
        catch(Exception error)when(error is IOException or SocketException or OperationCanceledException or ObjectDisposedException){}
        finally
        {
            await lifetime.CancelAsync().ConfigureAwait(false);
            await listener.DisposeAsync().ConfigureAwait(false);
            await Task.WhenAll(clients).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            Task stopping;
            lock(gate){StopPlayback();stopping=playback;}
            await stopping.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }
    public ValueTask DisposeAsync(){lock(closeGate)return new(closing??=Close());}
    private async Task Close()
    {
        await lifetime.CancelAsync().ConfigureAwait(false);
        await listener.DisposeAsync().ConfigureAwait(false);
        await serve.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        lifetime.Dispose();
    }
}
