using System.Net;

namespace MultiTunnelDL.Core;

public sealed record AirPlayMirrorSendRequest(string Name,string Adapter,WebRtcCaptureChoice Capture,string? AdapterId=null,
    int Height=720,int Fps=30,int BitrateKbps=4000,int Minutes=60,string? Revision=null,bool Confirm=false,string Mode="direct");
public sealed record AirPlayMirrorSendReview(string Revision,string Name,string Receiver,string Adapter,string AdapterId,string Source,
    bool Audio,int Height,int Fps,int BitrateKbps,int Minutes,WebRtcCaptureChoice Capture,string Mode="direct",bool Paired=false);
public sealed record AirPlayMirrorSendStop(string Id,bool Confirm=false);

public sealed partial class Engine
{
    private sealed record AirPlayMirrorSendDraft(AirPlayMirrorSendReview Review,Service Service,LocalLink Link,IPAddress Peer,
        WebRtcCaptureSource Capture,string Ffmpeg,string Root);
    private sealed class AirPlayMirrorSendOperation(string id,string name,CancellationTokenSource stop)
    {
        internal string Id{get;}=id;
        internal string Name{get;}=name;
        internal CancellationTokenSource Stop{get;}=stop;
        internal Task? Work;
    }
    private AirPlayMirrorSendOperation? airPlayMirrorSend;
    private AirPlayMirrorSendStatus airPlayMirrorSendStatus=new();
    internal event Func<AirPlayMirrorSendReview,CancellationToken,Task<WebRtcCaptureLease?>>? AirPlayMirrorCaptureRequested;
    private readonly SemaphoreSlim airPlayMirrorSendActions=new(1,1);

    private AirPlayMirrorSendDraft ReviewAirPlayMirrorSend(AirPlayMirrorSendRequest request)
    {
        TvLibrary.Require();
        if(!NetworkPermits(state.Settings,"https","offer"))throw new IOException(I18n.Diagnostic("Private media releases are blocked.", "b0c0a5555003"));
        if(request.Height is not (480 or 720 or 1080)||request.Fps is not (15 or 24 or 30 or 60)||
            request.BitrateKbps is <300 or >12000||request.Minutes is <1 or >120||request.Capture==null||
            request.Mode is not ("direct" or "fairplay-direct" or "hls" or "hls-transient"))
            throw new FormatException(I18n.Diagnostic("Check the screen source, resolution, frame rate, data rate and duration.", "9a16505176f2"));
        var service=GetService(request.Name);
        bool direct=request.Mode is "direct" or "fairplay-direct";
        if(request.Mode=="fairplay-direct"&&!AirPlayFairPlayBridge.SupportsWrapping(service.AirPlaySap))
            throw new FormatException(I18n.Diagnostic("For direct fair play mirroring, first set up the key component for this device.", "e3e0b8521f24"));
        if(service.Kind!="airplay"||direct&&service.AirPlayPairing==null)
            throw new FormatException(I18n.Diagnostic("Select an AirPlay device. Direct mirroring requires device pairing.", "7d42f6f1f0ff"));
        if(service.AirPlaySap!=null&&request.Mode=="hls"&&service.AirPlayPairing==null)
            throw new FormatException(I18n.Diagnostic("For FairPlay registration, select the fixed or temporary AirPlay coupling.", "65fad8916116"));
        if(request.Mode=="hls-transient"&&service.AirPlayPairing!=null)
            throw new FormatException(I18n.Diagnostic("Use the saved AirPlay device with its existing pairing.", "710f20bcc3b0"));
        var target=AirPlayRenderer.Address(service.Url);
        var link=LocalLink.Select(request.Adapter,request.AdapterId);
        if(link.IsIpv6&&!direct)throw new FormatException(I18n.Diagnostic("For compatible live HLS output, select a private IPv4 adapter.", "2dfdab0aae85"));
        if(service.TheaterBinding is {} binding&&(binding.Adapter!=link.View.Address||binding.AdapterId!=link.View.Id))
            throw new FormatException(I18n.Diagnostic("Use the stored private adapter of the selected AirPlay device.", "2d8caa6fc0ae"));
        var peer=link.Peer(target.IdnHost);
        string ffmpeg=MediaMuxer.LocalExecutable(state.Settings.HlsFfmpegPath);
        if(ffmpeg.Length==0)throw new IOException(I18n.Diagnostic("FFmpeg set up in the media settings.", "d48993865454"));
        var capture=WebRtcCaptureInventory.Resolve(request.Capture,CaptureDevices()??throw new FormatException(I18n.Diagnostic("Load the recorder list.", "5b721dd9c753")),
            true,request.Capture.Audio!=null);
        var runtime=new FileInfo(ffmpeg);string root=Storage.Root;
        string revision=BroadcastRevision(new{Root=root,Service=service.Name,service.Url,Device=service.AirPlayPairing?.DeviceId,
            PublicKey=service.AirPlayPairing?.DevicePublicKey,service.AirPlaySap,Link=link.View,Peer=peer.ToString(),Capture=capture,ffmpeg,runtime.Length,
            Modified=runtime.LastWriteTimeUtc.Ticks,request.Height,request.Fps,request.BitrateKbps,request.Minutes,request.Mode});
        return new(new(revision,service.Name,peer.ToString(),link.View.Address,link.View.Id,capture.Name,capture.Audio!=null,
            request.Height,request.Fps,request.BitrateKbps,request.Minutes,request.Capture,request.Mode,service.AirPlayPairing!=null),service,link,peer,capture,ffmpeg,root);
    }
    public AirPlayMirrorSendReview PreviewAirPlayMirrorSend(AirPlayMirrorSendRequest request)
    {lock(gate)return ReviewAirPlayMirrorSend(request).Review;}
    private bool AirPlayMirrorBusy(string name)
    {lock(gate)return airPlayMirrorSend is {} operation&&string.Equals(operation.Name,name,StringComparison.OrdinalIgnoreCase);}
    public AirPlayMirrorSendStatus AirPlayMirrorSendCurrent(){TvLibrary.Require();lock(gate)return airPlayMirrorSendStatus;}
    public async Task<AirPlayMirrorSendStatus> StartAirPlayMirrorSend(AirPlayMirrorSendRequest request,CancellationToken token)
    {
        if(offlineFixture||!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the specific screen release.", "08235109040e"));
        await airPlayMirrorSendActions.WaitAsync(token).ConfigureAwait(false);
        WebRtcCaptureLease? lease=null;bool handedOff=false;
        try
        {
            AirPlayMirrorSendDraft draft;
            lock(gate)
            {
                draft=ReviewAirPlayMirrorSend(request);
                if(draft.Review.Revision!=request.Revision)throw new FormatException(I18n.Diagnostic("Re-check the exact AirPlay screen sharing.", "ae38245c3da8"));
                if(airPlayMirrorSend!=null)throw new IOException(I18n.Diagnostic("An AirPlay screen sharing is already running.", "d63c46d3d67d"));
            }
            var confirm=AirPlayMirrorCaptureRequested??throw new IOException(I18n.Diagnostic("Open the visible desktop interface for screen or camera sharing.", "43d2d7621ca7"));
            lease=await confirm(draft.Review,token).ConfigureAwait(false);
            if(lease?.Active!=true)throw new OperationCanceledException(I18n.Diagnostic("The AirPlay release has not been confirmed.", "83456a3b924a"),token);
            await theaterActions.WaitAsync(token).ConfigureAwait(false);
            try
            {
                lock(gate)
                {
                    TvLibrary.Require(draft.Root);var current=ReviewAirPlayMirrorSend(request);
                    token.ThrowIfCancellationRequested();
                    if(current.Review.Revision!=draft.Review.Revision||current.Service!=draft.Service||!lease.Active||
                        airPlayMirrorSend!=null)throw new IOException(I18n.Diagnostic("AirPlay screen sharing has been changed.", "293cd1a8b1a7"));
                    if(theaterRelays.TryGetValue(draft.Service.Name,out var relay)&&relay.Relay.Active||
                        airPlayVideoSessions.TryGetValue(draft.Service.Name,out var video)&&video.Active)
                        throw new IOException(I18n.Diagnostic("Stop the running media playback on this device first.", "18cee49a4df8"));
                    var stop=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);stop.CancelAfter(TimeSpan.FromMinutes(draft.Review.Minutes));
                    var operation=new AirPlayMirrorSendOperation(Guid.NewGuid().ToString("N"),draft.Service.Name,stop);
                    airPlayMirrorSend=operation;airPlayMirrorSendStatus=new(operation.Id,"connecting",draft.Review.Receiver,draft.Review.Source,Transport:draft.Review.Mode);
                    operation.Work=Task.Run(()=>RunAirPlayMirrorSend(operation,draft,lease!));handedOff=true;
                    return airPlayMirrorSendStatus;
                }
            }
            finally{theaterActions.Release();}
        }
        finally{if(!handedOff)lease?.Dispose();airPlayMirrorSendActions.Release();}
    }
    private async Task RunAirPlayMirrorSend(AirPlayMirrorSendOperation operation,AirPlayMirrorSendDraft draft,WebRtcCaptureLease lease)
    {
        bool CanControl()
        {
            if(!lease.Active||LocalUsers.Locked||Storage.Root!=draft.Root||lifetime.IsCancellationRequested)return false;
            lock(gate)return airPlayMirrorSend==operation&&ExistingService(draft.Service.Name)==draft.Service&&NetworkPermits(state.Settings,"https","offer");
        }
        bool Allowed()=>!operation.Stop.IsCancellationRequested&&CanControl();
        void Update(Func<AirPlayMirrorSendStatus,AirPlayMirrorSendStatus> change)
        {lock(gate)if(airPlayMirrorSend==operation)airPlayMirrorSendStatus=change(airPlayMirrorSendStatus);}
        string stateName="stopped";string? issue=null;
        try
        {
            string session=Guid.NewGuid().ToString("D");
            if(draft.Review.Mode is "hls" or "hls-transient")
            {
                var sender=new AirPlayHlsCaptureSession(draft.Service,draft.Link,draft.Peer,session,draft.Capture,draft.Ffmpeg,
                    draft.Review.Height,draft.Review.Fps,draft.Review.BitrateKbps,draft.Review.Mode=="hls-transient",Allowed,CanControl,Update);
                await sender.Run(operation.Stop.Token).ConfigureAwait(false);
            }
            else
            {
                var sender=new AirPlayMirrorSendSession(draft.Service,draft.Link,draft.Peer,session,draft.Capture,draft.Ffmpeg,
                    draft.Review.Height,draft.Review.Fps,draft.Review.BitrateKbps,Allowed,CanControl,Update,fairPlay:draft.Review.Mode=="fairplay-direct");
                await sender.Run(operation.Stop.Token).ConfigureAwait(false);
            }
        }
        catch(OperationCanceledException)when(operation.Stop.IsCancellationRequested||!lease.Active){}
        catch(Exception error)when(error is not OutOfMemoryException)
        {
            if(Allowed()){stateName="failed";issue=TvLibrary.Title(error.Message,240);}
        }
        finally
        {
            lease.Dispose();
            lock(gate)if(airPlayMirrorSend==operation)
            {
                airPlayMirrorSendStatus=airPlayMirrorSendStatus with{State=stateName,Issue=issue};airPlayMirrorSend=null;
            }
            operation.Stop.Dispose();
        }
    }
    public bool StopAirPlayMirrorSend(AirPlayMirrorSendStop request)
    {
        TvLibrary.Require();
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the exact AirPlay screen release end.", "65d5ec84eddc"));
        AirPlayMirrorSendOperation? operation;lock(gate)operation=airPlayMirrorSend?.Id==request.Id?airPlayMirrorSend:null;
        if(operation==null)return false;
        try{operation.Stop.Cancel();return true;}catch(ObjectDisposedException){return false;}
    }
    private async Task FinishAirPlayMirrorSend()
    {
        AirPlayMirrorSendOperation? operation;lock(gate)operation=airPlayMirrorSend;
        if(operation==null)return;
        try{operation.Stop.Cancel();}catch(ObjectDisposedException){}
        if(operation.Work!=null)await operation.Work.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }
}
