using System.Security.Cryptography;
using System.Threading.Channels;

namespace MultiTunnelDL.Core;

internal sealed partial class AirPlayAudioSession
{
    private readonly AirPlayMediaRemote? mediaRemote;
    private readonly Task? mediaRemoteWorker;
    private readonly Channel<byte> mediaRemoteChanges=Channel.CreateBounded<byte>(new BoundedChannelOptions(1)
    {SingleReader=true,SingleWriter=false,FullMode=BoundedChannelFullMode.DropOldest});
    private int remoteRegistered,remoteDisabled,remoteStopRequested;
    private bool mediaRemoteReplaceOnly;
    private long lastRemoteCommand;
    private AirPlayMediaRemote.RemoteCommand? previousRemote;
    private Func<AirPlayMediaRemote.RemoteCommand,bool>? groupRemote;
    internal void SetGroupRemote(Func<AirPlayMediaRemote.RemoteCommand,bool> receiver)=>Volatile.Write(ref groupRemote,receiver);
    internal string? MediaRemoteStatus=>mediaRemote==null?null:Volatile.Read(ref remoteDisabled)!=0?
        "Apple media control rejected by recipient":Volatile.Read(ref remoteRegistered)!=0?
        "Apple Media Control Connected":"Apple media control is waiting";

    private void SignalMediaRemote()
    {
        if(mediaRemote!=null&&Volatile.Read(ref remoteDisabled)==0)mediaRemoteChanges.Writer.TryWrite(1);
    }

    private Task MediaRemoteRequest(byte[] body,CancellationToken token)=>ControlRequest("POST","/command",token,body);

    private async Task PublishMediaRemote(CancellationToken token)
    {
        if(mediaRemote==null||nowPlaying==null)return;
        try
        {
            await foreach(var _ in mediaRemoteChanges.Reader.ReadAllAsync(token).ConfigureAwait(false))
            {
                if(!Permitted())break;
                int state=Status=="playing"?1:2;
                double position=PositionSeconds;
                byte[] Info(bool update,EmbeddedArtwork? artwork=null)=>mediaRemote.NowPlaying(nowPlaying.Title,nowPlaying.Artist,
                    nowPlaying.Album,duration,position,state,update,artwork);
                if(Volatile.Read(ref remoteRegistered)==0)
                {
                    await MediaRemoteRequest(mediaRemote.Registration(),token).ConfigureAwait(false);
                    await MediaRemoteRequest(Info(false),token).ConfigureAwait(false);
                    await MediaRemoteRequest(AirPlayMediaRemote.Commands(duration is >0),token).ConfigureAwait(false);
                    await MediaRemoteRequest(AirPlayMediaRemote.State(state),token).ConfigureAwait(false);
                    await MediaRemoteRequest(mediaRemote.Client(),token).ConfigureAwait(false);
                    Volatile.Write(ref remoteRegistered,1);
                    if(AirPlayMediaRemote.ArtworkUsable(nowPlaying.Artwork))
                    {
                        try{await MediaRemoteRequest(Info(false,nowPlaying.Artwork),token).ConfigureAwait(false);}
                        catch(AirPlayResponseException){}
                    }
                    continue;
                }
                if(!mediaRemoteReplaceOnly)
                {
                    try{await MediaRemoteRequest(Info(true),token).ConfigureAwait(false);}
                    catch(AirPlayResponseException){mediaRemoteReplaceOnly=true;}
                }
                if(mediaRemoteReplaceOnly)
                {
                    try{await MediaRemoteRequest(Info(false,nowPlaying.Artwork),token).ConfigureAwait(false);}
                    catch(AirPlayResponseException)when(AirPlayMediaRemote.ArtworkUsable(nowPlaying.Artwork))
                    {await MediaRemoteRequest(Info(false),token).ConfigureAwait(false);}
                }
                await MediaRemoteRequest(AirPlayMediaRemote.State(state),token).ConfigureAwait(false);
            }
        }
        catch(OperationCanceledException)when(token.IsCancellationRequested){}
        catch(Exception error)when(error is IOException or FormatException or InvalidOperationException or CryptographicException)
        {Volatile.Write(ref remoteDisabled,1);}
    }

    private void ReceiveMediaRemote(byte[] body)
    {
        if(mediaRemote==null||Volatile.Read(ref remoteRegistered)==0||Volatile.Read(ref remoteDisabled)!=0||!Active||!Permitted())return;
        AirPlayMediaRemote.RemoteCommand? command;
        try{command=mediaRemote.Parse(body);}
        catch(Exception error)when(error is IOException or FormatException or OverflowException){return;}
        if(command==null)return;
        long now=Environment.TickCount64;
        if(command==previousRemote&&now-lastRemoteCommand<200)return;
        previousRemote=command;lastRemoteCommand=now;
        if(Volatile.Read(ref groupRemote)?.Invoke(command)==true)return;
        if(command.Name=="stop")
        {
            Interlocked.Exchange(ref remoteStopRequested,1);
            // Wake the buffered producer even if it was waiting while paused.
            commands.Writer.TryComplete();
            return;
        }
        double? position=command.Position;
        if(command.Name=="seek")
        {
            if(position is not double seconds||duration is not double length||length<=0)return;
            if(command.Relative)seconds+=PositionSeconds;
            position=Math.Clamp(seconds,0,Math.Max(0,Math.Min(604800,length-0.01)));
        }
        var completed=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        if(commands.Writer.TryWrite(new(command.Name,position,null,lifetime.Token,completed)))
            _=ObserveRemoteCommand(completed.Task);
    }

    private static async Task ObserveRemoteCommand(Task<bool> completion)
    {
        try{await completion.ConfigureAwait(false);}
        catch(Exception error)when(error is not OutOfMemoryException){}
    }

    private async Task StopMediaRemote()
    {
        if(Volatile.Read(ref remoteRegistered)==0||control?.SecureChannel!=true)return;
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(1));
        try{await MediaRemoteRequest(AirPlayMediaRemote.State(3),deadline.Token).ConfigureAwait(false);}
        catch(Exception error)when(error is IOException or OperationCanceledException or InvalidOperationException or CryptographicException){}
    }
}
