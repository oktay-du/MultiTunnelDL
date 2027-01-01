namespace MultiTunnelDL.Core;

public sealed record MiracastReceiveRequest(string Adapter,string Source,int Port=7236,string? AdapterId=null,
    int Height=1080,string? Revision=null,bool Confirm=false,bool Infrastructure=false,bool Discovery=false,string Name="MultiTunnelDL",
    string Security="auto",string? RecordingPath=null,long MaximumRecordingBytes=4294967296,bool InputBackChannel=false);
public sealed record MiracastReceiveReview(string Revision,string Adapter,string AdapterId,string Source,int Port,int Height,
    bool Infrastructure,bool Discovery,string Name,string Security="auto",string? RecordingPath=null,long MaximumRecordingBytes=4294967296,bool InputBackChannel=false);
public sealed record MiracastStopRequest(string Id,bool Confirm=false);
internal sealed record MiracastLaunch(string Profile,MiracastReceiveRequest Request);

public sealed partial class Engine
{
    internal event Action<MiracastLaunch>? MiracastRequested;
    private sealed record MiracastDraft(MiracastReceiveReview View,LocalLink Link,System.Net.IPAddress Source,string Profile);
    private sealed record MiracastOperation(string Id,MiracastReceiver Receiver,CancellationTokenSource Stop)
    {
        internal MirrorCaptureFile? Capture;
        internal MirrorRecordingStatus? Recording;
    }
    private MiracastOperation? miracastOperation;
    private MiracastReceiveStatus miracastLast=new();

    private static MiracastDraft ReviewMiracast(State state,MiracastReceiveRequest request)
    {
        TvLibrary.Require();
        if(!NetworkPermits(state.Settings,"https","fetch"))throw new IOException(I18n.Diagnostic("Media reception is blocked in the network functions.", "b10939a99705"));
        if(request.InputBackChannel&&!NetworkPermits(state.Settings,"https","offer"))throw new IOException(I18n.Diagnostic("Device feedback is blocked in the network functions.", "e197f1ba8695"));
        if(request.Port is <1 or >65535 || request.Height is not (720 or 1080))throw new FormatException(I18n.Diagnostic("Miracast port or resolution is invalid.", "193886ab8d00"));
        var link=LocalLink.Select(request.Adapter,request.AdapterId);
        var source=link.Peer(request.Source);
        string name=AirDropProtocol.DisplayName(request.Name,48);
        if(name.Contains('.') || System.Text.Encoding.UTF8.GetByteCount(name)>63)
            throw new FormatException(I18n.Diagnostic("The Miracast name shall contain a maximum of 63 UTF-8 bytes and no point.", "3c1863f82d7a"));
        if(request.Discovery && (!request.Infrastructure || !link.View.Multicast))
            throw new FormatException(I18n.Diagnostic("Miracast infrastructure visibility requires a multicast adapter.", "98fcb0bc0eda"));
        string security=(request.Security??"auto").Trim().ToLowerInvariant();
        if(security is not ("auto" or "none" or "dtls" or "pin") || !request.Infrastructure && security is ("dtls" or "pin"))
            throw new FormatException(I18n.Diagnostic("Miracast DTLS and PIN require infrastructure mode.", "6741b6e07d17"));
        string profile=Storage.Root;
        string? recording=ReviewMirrorRecording(request.RecordingPath,request.MaximumRecordingBytes,".ts");
        string revision=BroadcastRevision(new{Profile=profile,Link=link.View,Source=source.ToString(),request.Port,request.Height,
            request.Infrastructure,request.Discovery,Name=name,Security=security,Recording=recording,request.MaximumRecordingBytes,request.InputBackChannel});
        return new(new(revision,link.View.Address,link.View.Id,source.ToString(),request.Port,request.Height,
            request.Infrastructure,request.Discovery,name,security,recording,request.MaximumRecordingBytes,request.InputBackChannel),link,source,profile);
    }
    public static MiracastReceiveReview SavedMiracastReview(MiracastReceiveRequest request)=>ReviewMiracast(Storage.Read(),request).View;
    public MiracastReceiveReview PreviewMiracast(MiracastReceiveRequest request)
    {
        lock(gate)return ReviewMiracast(state,request).View;
    }
    public bool SubmitMiracast(MiracastReceiveRequest request)
    {
        Action<MiracastLaunch> handler;MiracastLaunch launch;
        lock(gate)
        {
            var draft=ReviewMiracast(state,request);
            if(!request.Confirm || request.Revision!=draft.View.Revision)throw new FormatException(I18n.Diagnostic("Check and confirm the Miracast object.", "cd72e9e96d64"));
            if(offlineFixture || miracastOperation!=null||miracastSend!=null)throw new IOException(I18n.Diagnostic("The Miracast receiver is currently unavailable.", "f3a1e7c51aa2"));
            handler=MiracastRequested??throw new IOException(I18n.Diagnostic("Open the desktop app for screen transfer.", "9231ca852d8e"));
            launch=new(draft.Profile,request);
        }
        handler(launch);return true;
    }
    internal async Task PlayReviewedMiracast(MiracastLaunch launch,BroadcastSink output,CancellationToken token)
    {
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        MiracastOperation operation;
        string? capturePath;
        lock(gate)
        {
            TvLibrary.Require(launch.Profile);
            var draft=ReviewMiracast(state,launch.Request);
            capturePath=draft.View.RecordingPath;
            if(offlineFixture || !launch.Request.Confirm || launch.Request.Revision!=draft.View.Revision || miracastOperation!=null||miracastSend!=null)
                throw new FormatException(I18n.Diagnostic("Miracast selection has been changed or a reception is already running.", "7465a19ec53a"));
            bool Allowed()=>!LocalUsers.Locked && Storage.Root==draft.Profile &&
                AllowsNetworkAction("https","fetch") && !lifetime.IsCancellationRequested;
            bool InputAllowed()=>Allowed()&&AllowsNetworkAction("https","offer")&&draft.View.InputBackChannel;
            operation=new(Guid.NewGuid().ToString("N"),new(draft.Link,draft.Source,draft.View.Port,draft.View.Height,output,Allowed,
                draft.View.Infrastructure,draft.View.Discovery,draft.View.Name,draft.View.Security,draft.View.InputBackChannel,InputAllowed),stop);
            miracastOperation=operation;
        }
        Action<ReadOnlyMemory<byte>>? observer=null;
        bool interrupted=false;
        try
        {
            if(capturePath!=null)
            {
                try
                {
                    var capture=new MirrorCaptureFile(capturePath,launch.Request.MaximumRecordingBytes);
                    lock(gate)operation.Capture=capture;
                    observer=capture.EnqueueCopy;
                    output.Video.AttachCapture(observer);
                }
                catch(Exception error)when(error is IOException or UnauthorizedAccessException)
                {lock(gate)operation.Recording=new("failed",Issue:TvLibrary.Title(error.Message,180));}
            }
            await operation.Receiver.Run(stop.Token).ConfigureAwait(false);
        }
        catch(OperationCanceledException){throw;}
        catch{interrupted=true;throw;}
        finally
        {
            try
            {
                if(observer!=null)output.Video.DetachCapture(observer);
                if(operation.Capture!=null)
                {
                    var result=await FinalizeMirrorCapture(operation.Capture,launch.Profile,"miracast","Miracast recording",interrupted||
                        operation.Receiver.Status.State=="failed"||operation.Receiver.Status.Lost>0).ConfigureAwait(false);
                    lock(gate){operation.Recording=result;operation.Capture=null;}
                }
            }
            finally
            {
                lock(gate)
                {
                    miracastLast=operation.Receiver.Status with{Id=operation.Id,Recording=operation.Recording};
                    if(miracastOperation==operation)miracastOperation=null;
                }
            }
        }
    }
    public MiracastReceiveStatus MiracastCurrent()
    {
        TvLibrary.Require();
        lock(gate)return miracastOperation is {} operation?operation.Receiver.Status with
        {Id=operation.Id,Recording=operation.Capture?.View??operation.Recording}:miracastLast;
    }
    public bool StopMiracast(MiracastStopRequest request)
    {
        TvLibrary.Require();
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the Miracast stop.", "b40d55c089e4"));
        lock(gate)
        {
            if(miracastOperation is not {} operation || operation.Id!=request.Id)return false;
            operation.Stop.Cancel();return true;
        }
    }
    public Task<bool> SendMiracastInput(MiracastInputRequest request,CancellationToken token)
    {
        TvLibrary.Require();
        if(offlineFixture||!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the specific input to the selected Miracast source.", "bf971ff0a494"));
        RequireNetworkAction("https","offer");
        MiracastReceiver receiver;
        lock(gate)
        {
            if(miracastOperation is not {} operation||operation.Id!=request.Id||operation.Stop.IsCancellationRequested)
                return Task.FromResult(false);
            receiver=operation.Receiver;
        }
        return receiver.SendInput(request,token);
    }
}
