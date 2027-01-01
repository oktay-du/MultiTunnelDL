using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

public sealed record XiaomiMirrorRequest(string Adapter,string Peer,int Port,string Name="MultiTunnelDL",
    string? Package=null,int Width=0,int Height=0,int Density=0,bool PhoneIme=false,int VideoHeight=720,int Minutes=60,
    bool Input=false,string? DeviceId=null,string? RecordingPath=null,long MaximumRecordingBytes=4294967296,
    string? AdapterId=null,string? Revision=null,bool Confirm=false);
public sealed record XiaomiMirrorReview(string Revision,string Peer,int Port,string? Package,int Width,int Height,int VideoHeight,
    int Minutes,bool Input,XiaomiLyraIdentityView Identity,string? RecordingPath=null);
public sealed record XiaomiMirrorStatus(string? Id=null,string State="idle",string? Peer=null,string? DeviceId=null,
    string? PeerName=null,string? Package=null,uint ScreenId=0,long SessionId=0,int Port=0,int Width=0,int Height=0,
    int RealWidth=0,int RealHeight=0,bool Landscape=false,bool AudioMuted=false,long Packets=0,long Bytes=0,long Lost=0,
    int Restarts=0,bool Input=false,MirrorRecordingStatus? Recording=null,string? Issue=null);
public sealed record XiaomiMirrorInputRequest(string Id,string Action,int X=0,int Y=0,int PointerAction=5,int Wheel=0,
    int Key=0,int Meta=0,string? Text=null,int Width=0,int Height=0,int Density=0,bool Confirm=false);
internal sealed record XiaomiMirrorLaunch(string Profile,XiaomiMirrorRequest Request);

public sealed partial class Engine
{
    private sealed record XiaomiMirrorDraft(LyraPeer Peer,XiaomiMirrorReview View,XiaomiMirrorRequest Request);
    private sealed record XiaomiMirrorOperation(string Id,XiaomiMirrorSession Session,CancellationTokenSource Stop)
    {
        internal MirrorCaptureFile? Capture;
        internal MirrorRecordingStatus? Recording;
        internal readonly TaskCompletionSource<bool> Finished=new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    private XiaomiMirrorOperation? xiaomiMirror;
    private XiaomiMirrorStatus xiaomiMirrorLast=new();
    internal event Action<XiaomiMirrorLaunch>? XiaomiMirrorRequested;

    private static XiaomiMirrorDraft ReviewXiaomiMirror(State state,XiaomiMirrorRequest request)
    {
        TvLibrary.Require();
        if(!NetworkPermits(state.Settings,"https","fetch")||request.Input&&!NetworkPermits(state.Settings,"https","offer"))
            throw new IOException(I18n.Diagnostic("Xiaomi screen sharing or back control is locked.", "5626feebada1"));
        var peer=ReviewLyraPeer(request.Adapter,request.AdapterId,request.Peer,request.Port,request.Name,false);
        string? package=string.IsNullOrWhiteSpace(request.Package)?null:request.Package.Trim();
        if(package!=null&&(package.Length>200||package.Split('.').Any(part=>part.Length==0||
            part.Any(character=>!char.IsAsciiLetterOrDigit(character)&&character!='_'))))
            throw new FormatException(I18n.Diagnostic("Check Android app package identifier.", "51e4616b43ef"));
        if(request.VideoHeight is not (720 or 1080)||request.Minutes is <1 or >240||
            request.Width!=0&&request.Width is <240 or >3840||request.Height!=0&&request.Height is <240 or >3840||
            (request.Width==0)!=(request.Height==0)||request.Density!=0&&request.Density is <72 or >960||
            package==null&&(request.Width!=0||request.Height!=0||request.Density!=0||request.PhoneIme))
            throw new FormatException(I18n.Diagnostic("Check Xiaomi reflection time, resolution or app size.", "5eeec2b13034"));
        string? device=string.IsNullOrWhiteSpace(request.DeviceId)?null:request.DeviceId.Trim().ToUpperInvariant();
        if(device!=null&&(device.Length!=8||!device.All(Uri.IsHexDigit)))throw new FormatException(I18n.Diagnostic("Check the Xiaomi device identifier.", "5229ff29408f"));
        string? recording=ReviewMirrorRecording(request.RecordingPath,request.MaximumRecordingBytes,".ts");
        request=request with{Package=package,DeviceId=device,RecordingPath=recording};
        string revision=BroadcastRevision(new{peer.Profile,Link=peer.Link.View,Peer=peer.Address.ToString(),peer.Port,
            peer.Name,peer.Identity,Package=package,request.Width,request.Height,request.Density,request.PhoneIme,
            request.VideoHeight,request.Minutes,request.Input,Device=device,Recording=recording,request.MaximumRecordingBytes});
        return new(peer,new(revision,peer.Address.ToString(),peer.Port,package,request.Width,request.Height,request.VideoHeight,
            request.Minutes,request.Input,peer.Identity,recording),request);
    }
    public XiaomiMirrorReview PreviewXiaomiMirror(XiaomiMirrorRequest request)
    {lock(gate)return ReviewXiaomiMirror(state,request).View;}
    public bool SubmitXiaomiMirror(XiaomiMirrorRequest request)
    {
        XiaomiMirrorLaunch launch;Action<XiaomiMirrorLaunch> handler;
        lock(gate)
        {
            var draft=ReviewXiaomiMirror(state,request);
            if(offlineFixture||!request.Confirm||request.Revision!=draft.View.Revision)
                throw new FormatException(I18n.Diagnostic("Reconfirm Xiaomi screen sharing.", "73168680b235"));
            if(XiaomiSessionBusy)throw new IOException(I18n.Diagnostic("A Xiaomi session is already active.", "0f39e8d7891b"));
            handler=XiaomiMirrorRequested??throw new IOException(I18n.Diagnostic("Open the desktop app for screen mirroring.", "8572a7b6be18"));
            launch=new(draft.Peer.Profile,draft.Request);
        }
        handler(launch);return true;
    }
    internal async Task PlayXiaomiMirror(XiaomiMirrorLaunch launch,BroadcastSink output,CancellationToken token)
    {
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        XiaomiMirrorDraft draft;XiaomiLyraIdentity identity;XiaomiMirrorOperation operation;
        lock(gate)
        {
            TvLibrary.Require(launch.Profile);
            draft=ReviewXiaomiMirror(state,launch.Request);
            if(offlineFixture||!launch.Request.Confirm||launch.Request.Revision!=draft.View.Revision||
                XiaomiSessionBusy)throw new IOException(I18n.Diagnostic("Xiaomi screen selection has been changed.", "41f163f5c9e3"));
            identity=XiaomiLyraIdentity.Load(false);
            if(Convert.ToHexString(SHA256.HashData(identity.Certificate))!=draft.Peer.Identity.CertificateFingerprint)
            {identity.Dispose();throw new IOException(I18n.Diagnostic("The Xiaomi account identity has been changed.", "6bb8b6eac134"));}
            bool Allowed()=>!LocalUsers.Locked&&Storage.Root==draft.Peer.Profile&&
                AllowsNetworkAction("https","fetch")&&!lifetime.IsCancellationRequested;
            bool InputAllowed()=>Allowed()&&draft.Request.Input&&AllowsNetworkAction("https","offer");
            string id=Guid.NewGuid().ToString("N");
            operation=new(id,new(draft.Peer.Link,draft.Peer.Address,draft.Peer.Port,identity,draft.Request,output,Allowed,InputAllowed),stop);
            xiaomiMirror=operation;
        }
        using(identity)
        {
            stop.CancelAfter(TimeSpan.FromMinutes(draft.Request.Minutes));
            bool failed=false;string? issue=null;Action<ReadOnlyMemory<byte>>? captureObserver=null;
            try
            {
                if(draft.View.RecordingPath!=null)
                {
                    try
                    {
                        var capture=new MirrorCaptureFile(draft.View.RecordingPath,draft.Request.MaximumRecordingBytes);
                        lock(gate)operation.Capture=capture;
                        captureObserver=capture.EnqueueCopy;output.Video.AttachCapture(captureObserver);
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
                    if(captureObserver!=null)output.Video.DetachCapture(captureObserver);
                    if(operation.Capture!=null)
                    {
                        var result=await FinalizeMirrorCapture(operation.Capture,draft.Peer.Profile,"xiaomi-mirror","Xiaomi-Bildschirmaufnahme",
                            failed||operation.Session.Status.Lost>0||operation.Session.Status.Restarts>0).ConfigureAwait(false);
                        lock(gate){operation.Recording=result;operation.Capture=null;}
                    }
                }
                finally
                {
                    lock(gate)
                    {
                        xiaomiMirrorLast=operation.Session.Status with{Id=operation.Id,State=failed?"failed":"ended",
                            Recording=operation.Recording,Issue=issue};
                        if(xiaomiMirror==operation)xiaomiMirror=null;
                    }
                    output.Complete();
                    operation.Finished.TrySetResult(true);
                }
            }
        }
    }
    public XiaomiMirrorStatus XiaomiMirrorCurrent()
    {
        TvLibrary.Require();
        lock(gate)return xiaomiMirror is {} active?active.Session.Status with{Id=active.Id,Recording=active.Capture?.View??active.Recording}:xiaomiMirrorLast;
    }
    public bool StopXiaomiMirror(LocalSendStop request)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the selected Xiaomi mirroring finish.", "4d81ac13fd67"));
        XiaomiMirrorOperation? operation;
        lock(gate)operation=xiaomiMirror?.Id==request.Id?xiaomiMirror:null;
        if(operation==null)return false;
        try{operation.Stop.Cancel();return true;}catch(ObjectDisposedException){return false;}
    }
    public Task<bool> XiaomiMirrorInput(XiaomiMirrorInputRequest request,CancellationToken token)
    {
        TvLibrary.Require();
        if(offlineFixture||!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the specific input to the Xiaomi device.", "61617895f183"));
        RequireNetworkAction("https","offer");
        XiaomiMirrorOperation? operation;
        lock(gate)operation=xiaomiMirror?.Id==request.Id?xiaomiMirror:null;
        return operation==null||operation.Stop.IsCancellationRequested?Task.FromResult(false):operation.Session.Input(request,token);
    }
    private async Task FinishXiaomiMirror()
    {
        Task? pending;lock(gate)pending=xiaomiMirror?.Finished.Task;
        if(pending!=null)await pending.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }
}
