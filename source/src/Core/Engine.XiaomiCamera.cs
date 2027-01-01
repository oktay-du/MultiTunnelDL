using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

public sealed record XiaomiCameraRequest(string Adapter,string Peer,int Port,int HardwareIndex=0,int CameraId=0,int Width=1280,int Height=720,
    int Minutes=30,string Name="MultiTunnelDL",string? HardwareId=null,string? DeviceId=null,string? RecordingPath=null,
    long MaximumRecordingBytes=4294967296,string? AdapterId=null,string? Revision=null,bool Confirm=false);
public sealed record XiaomiCameraReview(string Revision,string Peer,int Port,int HardwareIndex,int CameraId,int Width,int Height,int Minutes,
    string? HardwareId,string? DeviceId,string? RecordingPath,XiaomiLyraIdentityView Identity);
public sealed record XiaomiCameraInventory(string Peer,string DeviceId,string PeerName,XiaomiCameraDevice[] Devices);
public sealed record XiaomiCameraStatus(string? Id=null,string State="idle",string? Peer=null,string? DeviceId=null,string? PeerName=null,
    XiaomiCameraDevice? Hardware=null,int Port=0,int Width=0,int Height=0,string? Codec=null,long Frames=0,long Bytes=0,long Gaps=0,
    long Packets=0,MirrorRecordingStatus? Recording=null,string? Issue=null);
internal sealed record XiaomiCameraLaunch(string Profile,XiaomiCameraRequest Request);

public sealed partial class Engine
{
    private sealed record XiaomiCameraDraft(LyraPeer Peer,XiaomiCameraReview View,XiaomiCameraRequest Request);
    private sealed record XiaomiCameraOperation(string Id,XiaomiCameraSession Session,CancellationTokenSource Stop)
    {
        internal readonly TaskCompletionSource<bool> Finished=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal MirrorCaptureFile? Capture;
        internal MirrorRecordingStatus? Recording;
    }
    private XiaomiCameraOperation? xiaomiCamera;
    private TaskCompletionSource<bool>? xiaomiCameraInspection;
    private XiaomiCameraStatus xiaomiCameraLast=new();
    internal event Action<XiaomiCameraLaunch>? XiaomiCameraRequested;
    private bool XiaomiSessionBusy=>lyra!=null||xiaomiLogin!=null||xiaomiMirror!=null||xiaomiClipboard!=null||
        xiaomiCamera!=null||xiaomiCameraInspection!=null;

    private static XiaomiCameraDraft ReviewXiaomiCamera(State state,XiaomiCameraRequest request)
    {
        TvLibrary.Require();
        if(!NetworkPermits(state.Settings,"https","fetch"))throw new IOException(I18n.Diagnostic("Xiaomi camera reception is blocked.", "02efb7ef2fa6"));
        var peer=ReviewLyraPeer(request.Adapter,request.AdapterId,request.Peer,request.Port,request.Name,false);
        if((request.Width,request.Height)!=(640,480)&&(request.Width,request.Height)!=(1280,720)&&(request.Width,request.Height)!=(1920,1080)||
            request.HardwareIndex is <0 or >63||request.CameraId is <0 or >15||request.Minutes is <1 or >240)
            throw new FormatException(I18n.Diagnostic("Check Xiaomi camera, resolution and session duration.", "151eca04a37e"));
        string? hardware=string.IsNullOrWhiteSpace(request.HardwareId)?null:request.HardwareId.Trim();
        if(hardware!=null&&(hardware.Length>160||hardware.Any(char.IsControl)))throw new FormatException(I18n.Diagnostic("Check Xiaomi camera identifier.", "17151dd8ca37"));
        string? device=string.IsNullOrWhiteSpace(request.DeviceId)?null:request.DeviceId.Trim().ToUpperInvariant();
        if(device!=null&&(device.Length!=8||!device.All(Uri.IsHexDigit)))throw new FormatException(I18n.Diagnostic("Check the Xiaomi device identifier.", "5229ff29408f"));
        string? recording=ReviewMirrorRecording(request.RecordingPath,request.MaximumRecordingBytes,".mkv");
        request=request with{HardwareId=hardware,DeviceId=device,RecordingPath=recording};
        string revision=BroadcastRevision(new{peer.Profile,Link=peer.Link.View,Peer=peer.Address.ToString(),peer.Port,peer.Identity,peer.Name,
            request.HardwareIndex,request.CameraId,request.Width,request.Height,request.Minutes,hardware,device,recording,request.MaximumRecordingBytes});
        return new(peer,new(revision,peer.Address.ToString(),peer.Port,request.HardwareIndex,request.CameraId,request.Width,request.Height,
            request.Minutes,hardware,device,recording,peer.Identity),request);
    }
    public XiaomiCameraReview PreviewXiaomiCamera(XiaomiCameraRequest request)
    {lock(gate)return ReviewXiaomiCamera(state,request).View;}
    private static XiaomiLyraIdentity LoadCameraIdentity(XiaomiCameraDraft draft)
    {
        var identity=XiaomiLyraIdentity.Load(false);
        if(Convert.ToHexString(SHA256.HashData(identity.Certificate))!=draft.Peer.Identity.CertificateFingerprint)
        {identity.Dispose();throw new IOException(I18n.Diagnostic("The Xiaomi account identity has been changed.", "6bb8b6eac134"));}
        return identity;
    }
    public async Task<XiaomiCameraInventory> InspectXiaomiCamera(XiaomiCameraRequest request,CancellationToken owner)
    {
        if(offlineFixture)throw new IOException(I18n.Diagnostic("Xiaomi camera is turned off in offline mode.", "f1b4919f8241"));
        XiaomiCameraDraft draft;TaskCompletionSource<bool> done=new(TaskCreationOptions.RunContinuationsAsynchronously);
        lock(gate)
        {
            draft=ReviewXiaomiCamera(state,request);
            if(!request.Confirm||request.Revision!=draft.View.Revision||XiaomiSessionBusy)
                throw new FormatException(I18n.Diagnostic("Confirm the Xiaomi camera query and the selected device.", "b85c5a6d39f0"));
            xiaomiCameraInspection=done;
        }
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(owner,lifetime.Token);stop.CancelAfter(TimeSpan.FromSeconds(100));
        var token=stop.Token;
        var watcher=Task.Run(async()=>
        {
            try
            {
                while(!token.IsCancellationRequested&&!LocalUsers.Locked&&Storage.Root==draft.Peer.Profile&&draft.Peer.Link.Available()&&
                    AllowsNetworkAction("https","fetch"))await Task.Delay(750,token).ConfigureAwait(false);
                if(!token.IsCancellationRequested)await stop.CancelAsync().ConfigureAwait(false);
            }
            catch(OperationCanceledException){}
        });
        try
        {
            using var identity=LoadCameraIdentity(draft);
            await using var session=await XiaomiLyraSession.Connect(draft.Peer.Link,draft.Peer.Address,draft.Peer.Port,identity,draft.Peer.Name,
                false,token,camera:true).ConfigureAwait(false);
            if(draft.Request.DeviceId!=null&&draft.Request.DeviceId!=session.PeerId)throw new IOException(I18n.Diagnostic("Xiaomi device identifier does not match.", "2f4743672f9f"));
            await using var channel=await session.OpenCameraMetadata(token).ConfigureAwait(false);
            var protocol=new XiaomiCameraProtocol(identity);
            using var maintaining=CancellationTokenSource.CreateLinkedTokenSource(token);
            var physical=session.Maintain(maintaining.Token);
            var discover=protocol.Discover(channel,maintaining.Token);
            try
            {
                var ready=await Task.WhenAny(physical,discover).ConfigureAwait(false);
                if(ready!=discover){await ready.ConfigureAwait(false);throw new IOException(I18n.Diagnostic("Xiaomi camera channel has been terminated.", "5290f74d8cca"));}
                var devices=await discover.ConfigureAwait(false);
                return new(draft.View.Peer,session.PeerId,session.PeerName,devices.Select(item=>item.Device).ToArray());
            }
            finally
            {
                await maintaining.CancelAsync().ConfigureAwait(false);
                await Task.WhenAll(physical,discover).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);await watcher.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            lock(gate)if(xiaomiCameraInspection==done)xiaomiCameraInspection=null;
            done.TrySetResult(true);
        }
    }
    public bool SubmitXiaomiCamera(XiaomiCameraRequest request)
    {
        XiaomiCameraLaunch launch;Action<XiaomiCameraLaunch> handler;
        lock(gate)
        {
            var draft=ReviewXiaomiCamera(state,request);
            if(offlineFixture||!request.Confirm||request.Revision!=draft.View.Revision||XiaomiSessionBusy)
                throw new FormatException(I18n.Diagnostic("Confirm the chosen Xiaomi camera again.", "81e6ba6dcbde"));
            handler=XiaomiCameraRequested??throw new IOException(I18n.Diagnostic("For the camera view, open the desktop app.", "8d3e6d8be586"));
            launch=new(draft.Peer.Profile,draft.Request);
        }
        handler(launch);return true;
    }
    internal async Task PlayXiaomiCamera(XiaomiCameraLaunch launch,BroadcastSink output,CancellationToken owner)
    {
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(owner,lifetime.Token);
        XiaomiCameraDraft draft;XiaomiLyraIdentity identity;XiaomiCameraOperation operation;
        lock(gate)
        {
            TvLibrary.Require(launch.Profile);
            draft=ReviewXiaomiCamera(state,launch.Request);
            if(offlineFixture||!launch.Request.Confirm||launch.Request.Revision!=draft.View.Revision||XiaomiSessionBusy)
                throw new FormatException(I18n.Diagnostic("Confirm the chosen Xiaomi camera again.", "81e6ba6dcbde"));
            identity=LoadCameraIdentity(draft);
            bool Allowed()=>!LocalUsers.Locked&&Storage.Root==draft.Peer.Profile&&AllowsNetworkAction("https","fetch")&&!lifetime.IsCancellationRequested;
            operation=new(Guid.NewGuid().ToString("N"),new(draft.Peer.Link,draft.Peer.Address,draft.Peer.Port,identity,draft.Request,output,Allowed),stop);
            xiaomiCamera=operation;
        }
        using(identity)
        {
            stop.CancelAfter(TimeSpan.FromMinutes(draft.Request.Minutes));
            bool failed=false;string? issue=null;Action<ReadOnlyMemory<byte>>? observer=null;
            try
            {
                if(draft.View.RecordingPath!=null)
                {
                    try
                    {
                        var capture=new MirrorCaptureFile(draft.View.RecordingPath,draft.Request.MaximumRecordingBytes);
                        lock(gate)operation.Capture=capture;
                        observer=capture.EnqueueCopy;output.Video.AttachCapture(observer);
                    }
                    catch(Exception error)when(error is IOException or UnauthorizedAccessException)
                    {lock(gate)operation.Recording=new("failed",Issue:TvLibrary.Title(error.Message,180));}
                }
                await operation.Session.Run(stop.Token).ConfigureAwait(false);
            }
            catch(OperationCanceledException)when(stop.IsCancellationRequested){}
            catch(Exception error)when(error is not OutOfMemoryException)
            {failed=true;issue=TvLibrary.Title(error.Message,240);output.Tracks.TrySetException(error);throw;}
            finally
            {
                try
                {
                    if(observer!=null)output.Video.DetachCapture(observer);
                    if(operation.Capture!=null)
                    {
                        var result=await FinalizeMirrorCapture(operation.Capture,draft.Peer.Profile,"xiaomi-camera","Xiaomi-Kameraaufnahme",
                            failed||operation.Session.Status.Gaps>0).ConfigureAwait(false);
                        lock(gate){operation.Capture=null;operation.Recording=result;}
                    }
                }
                finally
                {
                    lock(gate)
                    {
                        xiaomiCameraLast=operation.Session.Status with{Id=operation.Id,State=failed?"failed":"ended",Issue=issue,Recording=operation.Recording};
                        if(xiaomiCamera==operation)xiaomiCamera=null;
                    }
                    output.Complete();operation.Finished.TrySetResult(true);
                }
            }
        }
    }
    public XiaomiCameraStatus XiaomiCameraCurrent()
    {
        TvLibrary.Require();
        lock(gate)return xiaomiCamera is {} active?active.Session.Status with{Id=active.Id,Recording=active.Capture?.View??active.Recording}:xiaomiCameraLast;
    }
    public bool StopXiaomiCamera(LocalSendStop request)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the selected Xiaomi camera finish.", "326b186e7aba"));
        XiaomiCameraOperation? operation;lock(gate)operation=xiaomiCamera?.Id==request.Id?xiaomiCamera:null;
        if(operation==null)return false;
        try{operation.Stop.Cancel();return true;}catch(ObjectDisposedException){return false;}
    }
    private async Task FinishXiaomiCamera()
    {
        Task? active,inspection;
        lock(gate){active=xiaomiCamera?.Finished.Task;inspection=xiaomiCameraInspection?.Task;}
        if(active!=null)await active.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        if(inspection!=null)await inspection.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }
}
