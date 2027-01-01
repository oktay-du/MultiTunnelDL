using System.Net;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

internal sealed class XiaomiCameraSession(LocalLink link,IPAddress peer,int port,XiaomiLyraIdentity identity,
    XiaomiCameraRequest request,BroadcastSink output,Func<bool> allowed)
{
    private readonly object gate=new();
    private XiaomiCameraMedia? media;
    private MiracastReceiver? receiver;
    private XiaomiCameraStatus current=new(State:"connecting",Peer:peer.ToString());
    internal XiaomiCameraStatus Status
    {
        get
        {
            lock(gate)
            {
                var rtp=receiver?.Status;
                return current with{Width=media?.Width??current.Width,Height=media?.Height??current.Height,
                    Frames=media?.Frames??current.Frames,Bytes=media?.Bytes??current.Bytes,
                    Gaps=media==null&&rtp==null?current.Gaps:(media?.Gaps??0)+(rtp?.Lost??0),Packets=rtp?.Packets??current.Packets,
                    State=current.State=="playing"&&media?.Frames==0?"waiting-video":current.State};
            }
        }
    }
    private void Change(Func<XiaomiCameraStatus,XiaomiCameraStatus> update){lock(gate)current=update(current);}
    private void Guard()
    {if(!allowed()||!link.Available())throw new IOException(I18n.Diagnostic("Xiaomi camera release has been terminated.", "ead132cd9c7c"));}
    internal async Task Run(CancellationToken owner)
    {
        using var wireStop=new CancellationTokenSource();
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(owner);
        var token=stop.Token;
        using var startup=token.Register(()=>wireStop.Cancel());
        XiaomiLyraSession? session=null;XiaomiLyraSdk? metadata=null,command=null;
        XiaomiCameraProtocol.Hardware? hardware=null;
        XiaomiCameraProtocol.Configuration? config=null;
        var protocol=new XiaomiCameraProtocol(identity);
        bool bound=false,opened=false;
        Task? primary=null,video=null;
        Task guard=GuardLoop(stop);
        try
        {
            Guard();
            session=await XiaomiLyraSession.Connect(link,peer,port,identity,request.Name,false,wireStop.Token,camera:true).ConfigureAwait(false);
            if(request.DeviceId!=null&&request.DeviceId!=session.PeerId)throw new IOException(I18n.Diagnostic("Xiaomi camera device identifier does not match.", "0973a494a692"));
            Change(value=>value with{DeviceId=session.PeerId,PeerName=session.PeerName,State="discovering"});
            metadata=await session.OpenCameraMetadata(wireStop.Token).ConfigureAwait(false);
            using(var discovery=CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                var maintaining=session.Maintain(discovery.Token);
                var identifying=Identify(discovery.Token);
                try
                {
                    var discoveryDone=await Task.WhenAny(maintaining,identifying).ConfigureAwait(false);
                    await discoveryDone.ConfigureAwait(false);
                    if(discoveryDone==maintaining)throw new IOException(I18n.Diagnostic("Xiaomi hardware connection has been terminated.", "fa75211401e9"));
                }
                finally
                {
                    await discovery.CancelAsync().ConfigureAwait(false);
                    await Task.WhenAll(maintaining,identifying).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                }
                async Task Identify(CancellationToken ct)
                {
                    var devices=await protocol.Discover(metadata,ct).ConfigureAwait(false);
                    hardware=devices.FirstOrDefault(item=>item.Device.Index==request.HardwareIndex);
                    if(hardware==null||request.HardwareId!=null&&request.HardwareId!=hardware.Device.Id)
                        throw new IOException(I18n.Diagnostic("The confirmed Xiaomi camera is not available.", "62fc3b11d816"));
                    Change(value=>value with{Hardware=hardware.Device,State="binding"});
                    await protocol.Bind(metadata,hardware,ct).ConfigureAwait(false);bound=true;
                }
            }
            command=await session.OpenCameraCommand(wireStop.Token).ConfigureAwait(false);
            startup.Dispose();
            primary=KeepPhysical(session,token);
            await protocol.Versions(command,token).ConfigureAwait(false);
            opened=true;
            try
            {
                await protocol.Open(command,hardware!,request.CameraId,token).ConfigureAwait(false);
                config=await protocol.Configure(command,link,peer,request.CameraId,request.Width,request.Height,token).ConfigureAwait(false);
            }
            catch(IOException error)when(error.Message.Contains("-20001",StringComparison.Ordinal)||error.Message.Contains("-20002",StringComparison.Ordinal))
            {
                // The phone may retain a stale hardware association after an
                // interrupted preview. Retry once on the same authenticated peer.
                await protocol.Close(command,request.CameraId,token).ConfigureAwait(false);
                await protocol.Bind(metadata,hardware!,token).ConfigureAwait(false);
                await protocol.Open(command,hardware!,request.CameraId,token).ConfigureAwait(false);
                config=await protocol.Configure(command,link,peer,request.CameraId,request.Width,request.Height,token).ConfigureAwait(false);
            }
            await protocol.Start(command,request.CameraId,request.Width,request.Height,token).ConfigureAwait(false);
            media=new(config.Key,config.Hevc,config.Width,config.Height,output);
            receiver=new(link,config.Peer,config.Port,config.Height,output,allowed,xiaomi:true,completeOutput:false,camera:media);
            Change(value=>value with{State="playing",Port=config.Port,Codec=config.Hevc?"HEVC":"H.264",Width=config.Width,Height=config.Height});
            video=receiver.Run(token);
            Task done=await Task.WhenAny(primary,video,guard).ConfigureAwait(false);
            await done.ConfigureAwait(false);
            if(done!=video)throw new IOException(I18n.Diagnostic("The Xiaomi camera control has been terminated.", "6f2e803b64a5"));
        }
        finally
        {
            Change(value=>value with{State="closing"});
            await stop.CancelAsync().ConfigureAwait(false);
            var pending=new[]{primary,guard,video}.OfType<Task>().ToArray();
            await Task.WhenAll(pending).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if(allowed()&&link.Available())
            {
                using var ending=new CancellationTokenSource(TimeSpan.FromSeconds(8));
                if(opened&&command!=null)
                {
                    try{await protocol.Close(command,request.CameraId,ending.Token).ConfigureAwait(false);}
                    catch(Exception error)when(error is IOException or OperationCanceledException or System.Threading.Channels.ChannelClosedException or CryptographicException){}
                }
                if(bound&&metadata!=null&&hardware!=null&&!ending.IsCancellationRequested)
                {
                    try{await protocol.Unbind(metadata,hardware,ending.Token).ConfigureAwait(false);}
                    catch(Exception error)when(error is IOException or OperationCanceledException or System.Threading.Channels.ChannelClosedException or CryptographicException){}
                }
            }
            lock(gate)
            {
                current=Status with{State="ended"};receiver=null;
                media?.Dispose();media=null;
            }
            config?.Dispose();
            await wireStop.CancelAsync().ConfigureAwait(false);
            if(command!=null)await command.DisposeAsync().ConfigureAwait(false);
            if(metadata!=null)await metadata.DisposeAsync().ConfigureAwait(false);
            if(session!=null)await session.DisposeAsync().ConfigureAwait(false);
        }
    }
    private async Task KeepPhysical(XiaomiLyraSession session,CancellationToken token)
    {
        await using var incoming=await session.AcceptCameraP2p(token).ConfigureAwait(false);
        await session.Maintain(token).ConfigureAwait(false);
    }
    private async Task GuardLoop(CancellationTokenSource stop)
    {
        while(!stop.IsCancellationRequested)
        {
            if(!allowed()||!link.Available())
            {await stop.CancelAsync().ConfigureAwait(false);throw new IOException(I18n.Diagnostic("Xiaomi camera release has been terminated.", "ead132cd9c7c"));}
            await Task.Delay(750,stop.Token).ConfigureAwait(false);
        }
    }
}
