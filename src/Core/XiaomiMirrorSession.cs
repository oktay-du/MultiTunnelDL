using System.Net;
using System.Security.Cryptography;
using System.Threading.Channels;

namespace MultiTunnelDL.Core;

internal sealed class XiaomiMirrorSession(LocalLink link,IPAddress peer,int lyraPort,XiaomiLyraIdentity identity,
    XiaomiMirrorRequest request,BroadcastSink output,Func<bool> allowed,Func<bool> inputAllowed)
{
    private readonly object gate=new();
    private readonly SemaphoreSlim inputGate=new(1,1);
    private readonly Channel<XiaomiMirrorConfiguration> changes=Channel.CreateBounded<XiaomiMirrorConfiguration>(
        new BoundedChannelOptions(1){SingleReader=true,SingleWriter=true,FullMode=BoundedChannelFullMode.DropOldest});
    private readonly Dictionary<int,int> keys=[];
    private readonly XiaomiMirrorWire.Decoder decoder=new();
    private XiaomiLyraSdk? sdk;
    private XiaomiMirrorConfiguration configuration=new();
    private MiracastReceiver? media;
    private string state="connecting",device="",peerName="";
    private int x,y,buttons;
    private bool closed;
    private long packets,bytes,lost;
    private int restarts;

    internal XiaomiMirrorStatus Status
    {
        get
        {
            lock(gate)
            {
                var current=media?.Status;
                string visible=state=="receiving"&&current?.State!="receiving"?"negotiating-video":state;
                return new(State:visible,Peer:peer.ToString(),DeviceId:device,PeerName:peerName,Package:configuration.Package,
                    ScreenId:configuration.Screen,SessionId:configuration.Session,Port:configuration.Port,
                    Width:configuration.Width,Height:configuration.Height,RealWidth:configuration.RealWidth,RealHeight:configuration.RealHeight,
                    Landscape:configuration.Landscape,AudioMuted:configuration.AudioMuted,Packets:packets+(current?.Packets??0),
                    Bytes:bytes+(current?.Bytes??0),Lost:lost+(current?.Lost??0),Restarts:restarts,Input:request.Input&&visible=="receiving");
            }
        }
    }
    private void State(string value){lock(gate)state=value;}
    private void Guard()
    {
        if(!allowed()||!link.Available())throw new IOException(I18n.Diagnostic("Xiaomi screen sharing has been terminated.", "8582c45bb9e8"));
    }
    private async Task Control(XiaomiLyraSdk channel,CancellationToken token)
    {
        int previousPort=0;
        while(!token.IsCancellationRequested)
        {
            byte[] data=await channel.Read(token).ConfigureAwait(false);
            foreach(var message in decoder.Feed(data))
            {
                XiaomiMirrorConfiguration current;
                lock(gate)current=configuration;
                if(message.Kind==XiaomiMirrorWire.Screen)
                {
                    var updated=XiaomiMirrorWire.Update(current,message.Body,request.Package);
                    if(updated==null)continue;
                    lock(gate)configuration=updated;
                    if(updated.Kind==3)
                    {
                        lock(gate){closed=true;state="ended";}
                        return;
                    }
                    if(updated.Kind==1)await channel.Send(XiaomiMirrorWire.Acknowledge(updated),token).ConfigureAwait(false);
                    if(updated.Port>0&&updated.Port!=previousPort)
                    {
                        previousPort=updated.Port;
                        await changes.Writer.WriteAsync(updated,token).ConfigureAwait(false);
                        await channel.Send(XiaomiMirrorWire.SyncFocus(updated),token).ConfigureAwait(false);
                    }
                }
                else if(message.Kind==XiaomiMirrorWire.AudioFocus)
                {
                    var updated=XiaomiMirrorWire.Focus(current,message.Body);
                    if(updated!=null)lock(gate)configuration=updated;
                }
            }
        }
    }
    private async Task Heartbeat(XiaomiLyraSdk channel,CancellationToken token)
    {
        while(!token.IsCancellationRequested)
        {
            await Task.Delay(TimeSpan.FromSeconds(3),token).ConfigureAwait(false);
            Guard();
            await channel.Send([0,0,0,0,0],token).ConfigureAwait(false);
        }
    }
    private async Task GuardLoop(CancellationTokenSource stop)
    {
        while(!stop.IsCancellationRequested)
        {
            if(!allowed()||!link.Available())
            {await stop.CancelAsync().ConfigureAwait(false);throw new IOException(I18n.Diagnostic("Xiaomi screen sharing has been terminated.", "8582c45bb9e8"));}
            await Task.Delay(750,stop.Token).ConfigureAwait(false);
        }
    }
    internal async Task Run(CancellationToken owner)
    {
        using var wireStop=new CancellationTokenSource();
        XiaomiLyraSession? session=null;
        XiaomiLyraSdk? channel=null;
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(owner);
        var token=stop.Token;
        using var opening=token.Register(()=>wireStop.Cancel());
        Task guard=GuardLoop(stop);
        Task[] workers=[guard];
        Task? streaming=null;
        CancellationTokenSource? mediaStop=null;
        try
        {
            Guard();
            session=await XiaomiLyraSession.Connect(link,peer,lyraPort,identity,request.Name,false,wireStop.Token,mirror:true).ConfigureAwait(false);
            if(request.DeviceId!=null&&!request.DeviceId.Equals(session.PeerId,StringComparison.OrdinalIgnoreCase))
                throw new IOException(I18n.Diagnostic("The authenticated Xiaomi device does not correspond to the confirmed identifier.", "399fef170a78"));
            lock(gate){device=session.PeerId;peerName=session.PeerName;}
            State("negotiating");
            channel=await session.OpenCast(wireStop.Token).ConfigureAwait(false);
            lock(gate)sdk=channel;
            workers=[Control(channel,token),Heartbeat(channel,token),session.Maintain(token),guard];
            await channel.Send(XiaomiMirrorWire.Open(request.Package,request.Width,request.Height,request.Density,request.PhoneIme),token).ConfigureAwait(false);
            using(var initial=CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                initial.CancelAfter(TimeSpan.FromSeconds(30));
                Task<XiaomiMirrorConfiguration> pending=changes.Reader.ReadAsync(initial.Token).AsTask();
                Task ready=await Task.WhenAny(workers.Prepend(pending)).ConfigureAwait(false);
                if(ready!=pending)
                {
                    await initial.CancelAsync().ConfigureAwait(false);
                    await ((Task)pending).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                    await ready.ConfigureAwait(false);return;
                }
                var selected=await pending.ConfigureAwait(false);
                StartMedia(selected);
            }
            // Once opened, the underlying authenticated channel remains available for
            // a brief cooperative CLOSE/DESTROY even when the player is dismissed.
            opening.Dispose();
            var next=changes.Reader.ReadAsync(token).AsTask();
            while(!token.IsCancellationRequested)
            {
                Task finished=await Task.WhenAny(workers.Append(next).Append(streaming!)).ConfigureAwait(false);
                if(finished==next)
                {
                    var updated=await next.ConfigureAwait(false);
                    await StopMedia().ConfigureAwait(false);
                    output.AddPacketGaps(1);lock(gate)restarts++;
                    StartMedia(updated);next=changes.Reader.ReadAsync(token).AsTask();
                    continue;
                }
                await finished.ConfigureAwait(false);
                lock(gate){if(closed)return;}
                if(finished==streaming)throw new IOException(I18n.Diagnostic("Xiaomi video channel has been terminated.", "dfaf22101e47"));
                return;
            }
            void StartMedia(XiaomiMirrorConfiguration selected)
            {
                Guard();var source=new MiracastReceiver(link,peer,selected.Port,request.VideoHeight,output,allowed,
                    xiaomi:true,completeOutput:false);
                mediaStop=CancellationTokenSource.CreateLinkedTokenSource(token);
                lock(gate)media=source;
                State("receiving");streaming=source.Run(mediaStop.Token);
            }
            async Task StopMedia()
            {
                if(mediaStop==null)return;
                await mediaStop.CancelAsync().ConfigureAwait(false);
                if(streaming!=null)await streaming.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                lock(gate)
                {
                    if(media is {} source)
                    {var final=source.Status;packets+=final.Packets;bytes+=final.Bytes;lost+=final.Lost;media=null;}
                }
                mediaStop.Dispose();mediaStop=null;streaming=null;
            }
        }
        finally
        {
            // Prevent new input before closing the exact current screen.
            XiaomiMirrorConfiguration final;
            lock(gate){final=configuration;state="closing";}
            await stop.CancelAsync().ConfigureAwait(false);
            await Task.WhenAll(workers).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if(mediaStop!=null)
            {
                await mediaStop.CancelAsync().ConfigureAwait(false);
                if(streaming!=null)await streaming.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                lock(gate)
                {
                    if(media is {} source)
                    {var last=source.Status;packets+=last.Packets;bytes+=last.Bytes;lost+=last.Lost;media=null;}
                }
                mediaStop.Dispose();
            }
            if(channel!=null)
            {
                using var ending=new CancellationTokenSource(TimeSpan.FromSeconds(3));
                try
                {
                    await inputGate.WaitAsync(ending.Token).ConfigureAwait(false);
                    try
                    {
                        if(final.Port>0&&!closed&&allowed()&&link.Available())
                        {
                            if(inputAllowed())await Release(channel,final,ending.Token).ConfigureAwait(false);
                            await channel.Send(XiaomiMirrorWire.Close(final),ending.Token).ConfigureAwait(false);
                            await channel.Flush(ending.Token).ConfigureAwait(false);
                        }
                    }
                    finally{inputGate.Release();}
                }
                catch(Exception error)when(error is IOException or OperationCanceledException or CryptographicException or
                    System.Net.Sockets.SocketException or System.Threading.Channels.ChannelClosedException or ObjectDisposedException){}
                lock(gate)sdk=null;
                await channel.DisposeAsync().ConfigureAwait(false);
            }
            await wireStop.CancelAsync().ConfigureAwait(false);
            if(session!=null)await session.DisposeAsync().ConfigureAwait(false);
            State("ended");
        }
    }
    private async Task Release(XiaomiLyraSdk channel,XiaomiMirrorConfiguration current,CancellationToken token)
    {
        if((buttons&1)!=0)await channel.Send(XiaomiMirrorWire.Pointer(current,1,x,y,buttons&~1,0),token).ConfigureAwait(false);
        if((buttons&2)!=0)await channel.Send(XiaomiMirrorWire.Pointer(current,3,x,y,0,0),token).ConfigureAwait(false);
        buttons=0;
        foreach(var key in keys.ToArray())await channel.Send(XiaomiMirrorWire.Key(current,key.Key,key.Value,false),token).ConfigureAwait(false);
        keys.Clear();
    }
    internal async Task<bool> Input(XiaomiMirrorInputRequest command,CancellationToken token)
    {
        await inputGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            XiaomiLyraSdk? channel;XiaomiMirrorConfiguration current;
            lock(gate){if(state!="receiving"||media?.Status.State!="receiving")return false;channel=sdk;current=configuration;}
            if(channel==null||!request.Input||!inputAllowed()||!allowed()||!link.Available())return false;
            switch(command.Action)
            {
                case "pointer":
                    if(command.PointerAction is <0 or >9||command.X is <0 or >10000||command.Y is <0 or >10000)
                        throw new FormatException(I18n.Diagnostic("Check the Xiaomi pointer action.", "a40f0d2d65f6"));
                    int newButtons=command.PointerAction switch{0=>buttons|1,1=>buttons&~1,2=>buttons|2,3=>buttons&~2,_=>buttons};
                    await channel.Send(XiaomiMirrorWire.Pointer(current,command.PointerAction,command.X,command.Y,newButtons,command.Wheel),token).ConfigureAwait(false);
                    x=command.X;y=command.Y;buttons=newButtons;break;
                case "key-down":
                case "key-up":
                    bool down=command.Action=="key-down";
                    await channel.Send(XiaomiMirrorWire.Key(current,command.Key,command.Meta,down),token).ConfigureAwait(false);
                    if(down)keys[command.Key]=command.Meta;else keys.Remove(command.Key);break;
                case "text":
                    await channel.Send(XiaomiMirrorWire.CommitText(current,command.Text??""),token).ConfigureAwait(false);break;
                case "resize":
                    await channel.Send(XiaomiMirrorWire.Resize(current,command.Width,command.Height,command.Density),token).ConfigureAwait(false);break;
                case "release":
                    await Release(channel,current,token).ConfigureAwait(false);break;
                default:throw new FormatException(I18n.Diagnostic("Unknown Xiaomi input command.", "602b15a662bb"));
            }
            return true;
        }
        finally{inputGate.Release();}
    }
}
