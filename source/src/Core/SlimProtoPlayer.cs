using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Text;
using System.Threading.Channels;

namespace MultiTunnelDL.Core;

public sealed record SlimProtoPlayerRequest(string Profile,string Name="MultiTunnelDL",int ControlPort=3483,int Minutes=120,
    int AudioDevice=-1,string? AudioDeviceName=null,int BufferMs=200,int Volume=75,bool Confirm=false);
public sealed record SlimProtoPlayerStatus(string State="idle",string? Id=null,string? Profile=null,string? Name=null,string? PlayerId=null,
    string? Peer=null,string? ServerVersion=null,string? Codec=null,string? Title=null,long ReceivedBytes=0,long PositionMs=0,
    int BufferedMs=0,int Volume=75,bool Muted=false,long Underruns=0,string? Issue=null,int PreparedTracks=0,long ContinuousTransitions=0);
public sealed record SlimProtoPlayerAction(string Id,string Action,int? Volume=null,bool? Enabled=null,bool Confirm=false);

internal sealed partial class SlimProtoPlayer
{
    private readonly string ffmpeg;
    private readonly PrivateMediaProfile service;
    private readonly SlimProtoPlayerRequest request;
    private readonly LocalLink link;
    private readonly IPAddress peer;
    private readonly byte[] identity;
    private readonly Func<bool> allowed;
    private readonly object gate=new();
    private readonly SemaphoreSlim writing=new(1,1);
    private Stream? control;
    private Track? track;
    private readonly List<Track> playlist=[];
    private SnapcastWaveOutput? output;
    private long submittedFrames,pauseUntil,transitions;
    private bool outputPaused,outputRunning,underrun,playedSinceStop;
    private SlimProtoPlayerStatus view;
    private bool enabled=true,localMute;
    private long nextLinkCheck;
    private bool linkAvailable;
    private int volume,left=65536,right=65536;
    internal SlimProtoPlayer(string id,PrivateMediaProfile service,SlimProtoPlayerRequest request,LocalLink link,IPAddress peer,
        byte[] identity,string ffmpeg,Func<bool> allowed)
    {
        this.service=service;this.request=request;this.link=link;this.peer=peer;this.identity=identity;this.ffmpeg=ffmpeg;this.allowed=allowed;
        volume=request.Volume;
        view=new("connecting",id,service.Id,request.Name,string.Join(":",identity.Select(value=>value.ToString("x2"))),
            peer.ToString(),Volume:volume);
    }
    internal SlimProtoPlayerStatus View(){lock(gate)return view;}
    private void Set(Func<SlimProtoPlayerStatus,SlimProtoPlayerStatus> change){lock(gate)view=change(view);}
    private bool Allowed()
    {
        if(!allowed())return false;
        lock(gate)
        {
            long now=Environment.TickCount64;
            if(now>=nextLinkCheck){linkAvailable=link.Available();nextLinkCheck=now+500;}
            return linkAvailable;
        }
    }
    private void Require(CancellationToken token){token.ThrowIfCancellationRequested();if(!Allowed())throw new IOException(I18n.Diagnostic("LMS player release has been terminated.", "ed3f77c6a92c"));}
    private static uint Clock()=>unchecked((uint)Environment.TickCount64);
    private async Task Send(string type,byte[] contents,CancellationToken token)
    {
        if(control==null)throw new IOException(I18n.Diagnostic("SlimProto connection is missing.", "8614a3c3f069"));
        await writing.WaitAsync(token).ConfigureAwait(false);
        try
        {
            Require(token);using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);timeout.CancelAfter(TimeSpan.FromSeconds(5));
            await control.WriteAsync(SlimProtoWire.Packet(type,contents),timeout.Token).ConfigureAwait(false);
            await control.FlushAsync(timeout.Token).ConfigureAwait(false);
        }
        finally{writing.Release();}
    }
    private Task Status(string type,CancellationToken token,uint timestamp=0,ushort error=0)
    {
        var current=View();
        return Send("STAT",SlimProtoWire.Status(type,Clock(),current.ReceivedBytes,current.BufferedMs*192L,current.PositionMs,timestamp,error),token);
    }
    private Task TrackStatus(string type,Track item,CancellationToken token,uint timestamp=0,ushort error=0)
    {
        var current=View();
        return Send("STAT",SlimProtoWire.Status(type,Clock(),Interlocked.Read(ref item.Received),
            current.BufferedMs*192L,current.PositionMs,timestamp,error),token);
    }

    private async Task StopTrack()
    {
        track=null;
        var previous=playlist.ToArray();playlist.Clear();
        output?.Dispose();output=null;submittedFrames=0;pauseUntil=0;outputPaused=outputRunning=underrun=playedSinceStop=false;
        foreach(var item in previous)await item.Stop.CancelAsync().ConfigureAwait(false);
        foreach(var item in previous)
        {
            if(item.Work!=null)await item.Work.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            item.Stop.Dispose();
        }

    }

    private void ResetTrackView()=>Set(current=>current with{State="ready",Codec=null,Title=null,ReceivedBytes=0,PositionMs=0,
        BufferedMs=0,Issue=null,PreparedTracks=0});

    private async Task StartTrack(byte[] payload,CancellationToken token)
    {
        SlimProtoWire.Source source;
        try{source=SlimProtoWire.StreamSource(payload,link,peer,service.Port,request.BufferMs);}
        catch(Exception error)when(error is IOException or FormatException or DecoderFallbackException)
        {
            Set(current=>current with{State="stream-unavailable",Issue=TvLibrary.Title(error.Message,180)});
            await Send("DSCO",[3],token).ConfigureAwait(false);await Status("STMn",token,error:1).ConfigureAwait(false);return;
        }
        bool append=track is {} previous&&previous.ReadyForNext&&previous.Failure==null;
        if(append&&playlist.Count>=8)
        {
            await Status("STMc",token).ConfigureAwait(false);
            await Send("DSCO",[3],token).ConfigureAwait(false);
            await Status("STMn",token,error:1).ConfigureAwait(false);
            return;
        }
        if(!append)
        {
            await StopTrack().ConfigureAwait(false);ResetTrackView();
        }
        var next=new Track(source,token);playlist.Add(next);track=next;
        if(append&&playlist.Count>=8)
        {
            await Status("STMc",token).ConfigureAwait(false);
            await Send("DSCO",[3],token).ConfigureAwait(false);
            await Status("STMn",token,error:1).ConfigureAwait(false);
            return;
        }
        if(!append)Set(current=>current with{State="buffering",Codec=source.Codec.Format.ToString()});
        await TrackStatus("STMc",next,token).ConfigureAwait(false);
        next.Work=ReceiveTrack(next);
    }

    private (int Left,int Right,bool Pause) OutputSettings()
    {
        lock(gate)return(localMute?0:left*volume/100,localMute?0:right*volume/100,
            !enabled||outputPaused||pauseUntil>Environment.TickCount64);
    }

    internal bool LocalAction(SlimProtoPlayerAction action)
    {
        lock(gate)
        {
            if(action.Action=="volume"&&action.Volume is >=0 and <=100)volume=action.Volume.Value;
            else if(action.Action=="mute"&&action.Enabled.HasValue)localMute=action.Enabled.Value;
            else throw new FormatException(I18n.Diagnostic("Select local LMS volume or mute.", "0a94bc73f00e"));
            view=view with{Volume=volume,Muted=localMute};return true;
        }
    }
    private async Task Handle(SlimProtoWire.Message message,CancellationToken token)
    {
        byte[] data=message.Data;
        switch(message.Type)
        {
            case "vers":
                Set(current=>current with{ServerVersion=TvLibrary.Title(Encoding.UTF8.GetString(data),80)});break;
            case "stat":await Status("STMt",token).ConfigureAwait(false);break;
            case "setd" when data.Length>=1&&data[0]==0:
            {
                string name=request.Name;
                if(data.Length>1)
                {
                    name=TvLibrary.Title(Encoding.UTF8.GetString(data,1,data.Length-1).TrimEnd('\0'),64);
                    if(name.Length==0)name=request.Name;
                    Set(current=>current with{Name=name});
                }
                else name=View().Name??name;
                await Send("SETD",SlimProtoWire.Name(name),token).ConfigureAwait(false);break;
            }
            case "serv":
                // Server-switch requests require a separate selected profile and user approval.
                await StopTrack().ConfigureAwait(false);
                Set(current=>current with{State="ready",Issue="The server has suggested a change of server, and a new LMS profile can be selected."});
                break;
            case "aude" when data.Length>=2:
                lock(gate)enabled=data[0]!=0||data[1]!=0;
                break;
            case "audg" when data.Length>=18:
                lock(gate)
                {
                    left=data[8]==0?65536:(int)Math.Min(262144U,SlimProtoWire.U32(data,10));
                    right=data[8]==0?65536:(int)Math.Min(262144U,SlimProtoWire.U32(data,14));
                }
                break;
            case "cont" when track!=null&&data.Length>=4:
                int metadata=checked((int)SlimProtoWire.U32(data,0));
                if(metadata>16*1024*1024)throw new IOException(I18n.Diagnostic("SlimProto metadata interval is too large.", "5aa1ec76e5a4"));
                track.Continue.TrySetResult(metadata);break;
            case "codc" when track!=null:
                track.Format.TrySetResult(SlimProtoWire.Codec.Read(data));break;
            case "strm":
                if(data.Length<18)throw new IOException(I18n.Diagnostic("Incomplete SlimProto stream command.", "ebbc2729468b"));
                uint value=SlimProtoWire.U32(data,14);
                switch((char)data[0])
                {
                    case 's':await StartTrack(data,token).ConfigureAwait(false);break;
                    case 'q':case 'f':
                        await StopTrack().ConfigureAwait(false);ResetTrackView();await Status("STMf",token).ConfigureAwait(false);break;
                    case 't':await Status("STMt",token,value).ConfigureAwait(false);break;
                    case 'p' when track!=null:
                        if(value==0){outputPaused=true;pauseUntil=0;}
                        else pauseUntil=Environment.TickCount64+Math.Min(value,30000U);
                        if(value==0)await Status("STMp",token).ConfigureAwait(false);
                        break;
                    case 'u' when track!=null:
                        int wait=value==0?0:Math.Clamp(unchecked((int)(value-Clock())),0,30000);
                        outputPaused=false;pauseUntil=Environment.TickCount64+wait;track.StartRequested=true;
                        await Status("STMr",token).ConfigureAwait(false);break;
                    case 'a' when playlist.Count>0:
                        var audible=playlist[0];audible.SkipFrames=Math.Min(48000L*30,audible.SkipFrames+Math.Min(value,30000U)*48L);
                        break;
                }
                break;
        }
    }
    internal async Task Run(CancellationToken owner)
    {
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(owner);
        var token=stop.Token;Task<SlimProtoWire.Message>? receive=null;
        try
        {
            Require(token);
            using(var deadline=CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                deadline.CancelAfter(TimeSpan.FromSeconds(10));
                control=await link.Connect(peer,request.ControlPort,deadline.Token).ConfigureAwait(false);
            }
            await Send("HELO",SlimProtoWire.Hello(identity),token).ConfigureAwait(false);
            await Send("SETD",SlimProtoWire.Name(request.Name),token).ConfigureAwait(false);
            Set(current=>current with{State="ready"});
            long last=Environment.TickCount64;
            while(!token.IsCancellationRequested)
            {
                Require(token);
                receive??=SlimProtoWire.Read(control,token);
                var complete=await Task.WhenAny(receive,Task.Delay(5,token)).ConfigureAwait(false);
                if(complete==receive)
                {
                    var message=await receive.ConfigureAwait(false);receive=null;
                    await Handle(message,token).ConfigureAwait(false);
                }
                if(Environment.TickCount64-last>=1000)
                {await Status("STMt",token).ConfigureAwait(false);last=Environment.TickCount64;}
                await Render(token).ConfigureAwait(false);
            }
        }
        catch(OperationCanceledException)when(owner.IsCancellationRequested){}
        catch(Exception error)when(error is not OutOfMemoryException)
        {Set(current=>current with{State="failed",Issue=TvLibrary.Title(error.Message,180)});}
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);await StopTrack().ConfigureAwait(false);
            if(receive!=null)await ((Task)receive).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if(control!=null)
            {
                if(Allowed())
                {
                    using var end=new CancellationTokenSource(TimeSpan.FromMilliseconds(600));
                    try{await Send("BYE!",[0],end.Token).ConfigureAwait(false);}catch(Exception error)when(error is IOException or OperationCanceledException or ObjectDisposedException){}
                }
                await control.DisposeAsync().ConfigureAwait(false);control=null;
            }
            Set(current=>current.State=="failed"?current:current with{State="stopped",BufferedMs=0});
        }
    }
    private sealed class Track(SlimProtoWire.Source source,CancellationToken token)
    {
        internal readonly SlimProtoWire.Source Source=source;
        internal readonly CancellationTokenSource Stop=CancellationTokenSource.CreateLinkedTokenSource(token);
        internal readonly TaskCompletionSource<int> Continue=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource<SlimProtoWire.Codec> Format=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource BufferReady=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Task? Work;
        internal readonly Channel<byte[]> Audio=Channel.CreateBounded<byte[]>(new BoundedChannelOptions(Math.Clamp(source.BufferMs/20+5,8,105))
        {SingleReader=true,SingleWriter=true,FullMode=BoundedChannelFullMode.Wait});
        internal volatile bool Decoded,ReadyForNext;
        internal volatile string? Failure,Title,Codec;
        internal long Received,SkipFrames,Skipped,FirstFrame=-1,EndFrame=-1,Frames;
        internal bool Ready,Started,StartRequested=(source.AutoStart&1)==1;
    }
}
