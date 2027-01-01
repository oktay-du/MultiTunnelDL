namespace MultiTunnelDL.Core;

internal sealed record WebRtcMediaWatchLaunch(string Profile,string Id,string? RecordingPath=null,long MaximumRecordingBytes=4294967296);

public sealed partial class Engine
{
    private sealed record WebRtcMediaDraft(WebRtcMediaReview View,LocalLink Link,System.Net.IPAddress Peer,WebRtcMediaSource? Source,string Profile);
    internal event Action<WebRtcMediaWatchLaunch>? WebRtcMediaWatchRequested;
    internal event Func<WebRtcMediaReview,CancellationToken,Task<WebRtcCaptureLease?>>? WebRtcCaptureRequested;
    private readonly SemaphoreSlim webRtcMediaActions=new(1,1);
    private WebRtcMediaSession? webRtcMedia;
    private WebRtcMediaStatus webRtcMediaLast=new();
    private sealed class WebRtcMediaCaptureRun(string session)
    {
        internal readonly string Session=session;
        internal MirrorCaptureFile? Capture;
        internal MirrorRecordingStatus? Recording;
        internal bool Active=true;
    }
    private WebRtcMediaCaptureRun? webRtcMediaCapture;
    private (string Profile,DateTimeOffset Until,WebRtcCaptureInput[] Devices)? webRtcCaptureDevices;
    public async Task<WebRtcCaptureDevice[]> ReadWebRtcCaptureDevices(CancellationToken token)
    {
        TvLibrary.Require();
        string profile=Storage.Root,ffmpeg;
        lock(gate)ffmpeg=state.Settings.HlsFfmpegPath;
        var devices=await WebRtcCaptureInventory.Read(ffmpeg,token).ConfigureAwait(false);
        lock(gate){TvLibrary.Require(profile);webRtcCaptureDevices=(profile,DateTimeOffset.UtcNow.AddMinutes(5),devices);}
        return devices.Select(device=>device.View).ToArray();
    }
    private WebRtcCaptureInput[]? CaptureDevices()=>webRtcCaptureDevices is {} cached&&cached.Profile==Storage.Root&&
        cached.Until>DateTimeOffset.UtcNow?cached.Devices:null;
    private static WebRtcMediaDraft ReviewWebRtcMedia(State state,WebRtcMediaRequest request,WebRtcCaptureInput[]? captureDevices=null)
    {
        TvLibrary.Require();
        if(!NetworkPermits(state.Settings,"https",request.Send?"offer":"fetch"))throw new IOException(I18n.Diagnostic("Private media connections are blocked.", "3e5f2d0c37eb"));
        if(!request.Video&&!request.Audio||request.Height is not (480 or 720 or 1080)||request.BitrateKbps is <300 or >8000||request.Minutes is <1 or >120)
            throw new FormatException(I18n.Diagnostic("Check WebRTC media choice, resolution, data rate and duration.", "f470c684d5ed"));
        var link=LocalLink.Select(request.Adapter,request.AdapterId);var peer=link.Peer(request.Peer);
        WebRtcMediaSource? source=null;
        if(request.Send)
        {
            string ffmpeg=MediaMuxer.LocalExecutable(state.Settings.HlsFfmpegPath);
            if(ffmpeg.Length==0)throw new IOException(I18n.Diagnostic("FFmpeg for WebRTC media.", "c0df0bfd92ee"));
            if(request.Capture is {} capture)
            {
                if(request.Item!=null||request.Path!=null)throw new FormatException(I18n.Diagnostic("Select a file or live media source.", "60957ca9c88a"));
                var selected=WebRtcCaptureInventory.Resolve(capture,captureDevices??throw new IOException(I18n.Diagnostic("Update the recorder list.", "2c18b0d5753f")),request.Video,request.Audio);
                source=new("",0,0,"",ffmpeg,selected);
            }
            else
            {
                if((request.Item==null)==(request.Path==null))throw new FormatException(I18n.Diagnostic("Select a local media file.", "a2b8dd77ad14"));
                var input=ReviewWindowsShare(state,new(request.Item==null?[]:[request.Item],request.Path==null?[]:[request.Path])).Files.Single();
                if(!TheaterMediaFiles.Supported(input.Path))throw new FormatException(I18n.Diagnostic("Select a supported audio or video file.", "c70d16daf784"));
                source=new(input.Path,input.Bytes,input.Modified,input.Sample,ffmpeg);
            }
        }
        else if(request.Item!=null||request.Path!=null||request.Capture!=null)throw new FormatException(I18n.Diagnostic("When receiving media, do not select a local media source.", "f01c93169702"));
        string profile=Storage.Root;
        string revision=BroadcastRevision(new{Profile=profile,Link=link.View,Peer=peer.ToString(),request.Offer,request.Send,request.Video,request.Audio,
            request.Height,request.BitrateKbps,request.Minutes,Source=source});
        return new(new(revision,link.View.Address,link.View.Id,peer.ToString(),request.Offer,request.Send,request.Video,request.Audio,
            source?.Capture?.Name??(source==null?null:Path.GetFileName(source.File)),source?.Capture!=null?null:source?.Bytes,
            request.Height,request.BitrateKbps,request.Minutes,request.Capture),link,peer,source,profile);
    }
    public static WebRtcMediaReview SavedWebRtcMediaReview(WebRtcMediaRequest request)=>ReviewWebRtcMedia(Storage.Read(),request).View;
    public WebRtcMediaReview PreviewWebRtcMedia(WebRtcMediaRequest request){lock(gate)return ReviewWebRtcMedia(state,request,CaptureDevices()).View;}
    public WebRtcMediaStatus WebRtcMediaCurrent()
    {
        TvLibrary.Require();lock(gate)
        {
            var view=webRtcMedia?.View()??webRtcMediaLast;
            return webRtcMediaCapture is {} run&&run.Session==view.Id?view with{Recording=run.Capture?.View??run.Recording}:view;
        }
    }
    public WebRtcMediaReceipt[] WebRtcMediaHistory(){TvLibrary.Require();lock(gate)return state.WebRtcMediaHistory.OrderByDescending(item=>item.Finished).ToArray();}
    public static WebRtcMediaReceipt[] SavedWebRtcMediaHistory(){TvLibrary.Require();return Storage.Read().WebRtcMediaHistory.OrderByDescending(item=>item.Finished).ToArray();}
    public async Task<WebRtcMediaStatus> StartWebRtcMedia(WebRtcMediaRequest request,CancellationToken token)
    {
        if(offlineFixture)throw new IOException(I18n.Diagnostic("WebRTC media is turned off in offline mode.", "a567a7268c48"));
        if(!WebRtcRuntimeAvailable())throw new IOException(I18n.Diagnostic("Set up WebRTC runtime first in the device shares.", "5359cdf9e5fd"));
        await webRtcMediaActions.WaitAsync(token).ConfigureAwait(false);
        WebRtcCaptureLease? lease=null;bool transferred=false;
        try
        {
            WebRtcMediaDraft draft;WebRtcMediaSession? previous;
            lock(gate)
            {
                draft=ReviewWebRtcMedia(state,request,CaptureDevices());
                if(!request.Confirm||request.Revision!=draft.View.Revision)throw new FormatException(I18n.Diagnostic("Confirm WebRTC media release.", "752ceda87837"));
                if(webRtcMedia?.Active==true)throw new IOException(I18n.Diagnostic("A private WebRTC media connection is already active.", "7b813d7f3440"));
                previous=webRtcMedia;webRtcMedia=null;webRtcMediaCapture=null;
            }
            if(previous!=null)await previous.DisposeAsync().ConfigureAwait(false);
            if(draft.View.Capture!=null)
            {
                var confirm=WebRtcCaptureRequested??throw new IOException(I18n.Diagnostic("For screen, camera or microphone open the visible desktop app.", "6aeb6c88c25e"));
                lease=await confirm(draft.View,token).ConfigureAwait(false);
                if(lease?.Active!=true)throw new OperationCanceledException(I18n.Diagnostic("The live media release was not confirmed.", "77147ba621c1"),token);
            }
            bool Allowed()=>!LocalUsers.Locked&&Storage.Root==draft.Profile&&!lifetime.IsCancellationRequested&&
                AllowsNetworkAction("https",draft.View.Send?"offer":"fetch")&&(lease==null||lease.Active&&draft.Source!.Capture!.Available());
            if(!Allowed()||token.IsCancellationRequested)throw new OperationCanceledException(token);
            var session=new WebRtcMediaSession(draft.View,draft.Link,draft.Peer,draft.Source,Allowed,receipt=>
            {
                lock(gate)if(!LocalUsers.Locked&&Storage.Root==draft.Profile)
                    _=TrySaveBoundedHistory(state.WebRtcMediaHistory,receipt,256,value=>state.WebRtcMediaHistory=value);
            },lifetime.Token,lease);
            transferred=true;
            try
            {
                await session.Prepare(token).ConfigureAwait(false);
                lock(gate)
                {
                    TvLibrary.Require(draft.Profile);if(!Allowed()||token.IsCancellationRequested)throw new OperationCanceledException(token);
                    webRtcMedia=session;
                }
                return session.View();
            }
            catch{await session.DisposeAsync().ConfigureAwait(false);throw;}
        }
        finally{if(!transferred)lease?.Dispose();webRtcMediaActions.Release();}
    }
    private WebRtcMediaSession ActiveWebRtcMedia(string id)
    {TvLibrary.Require();lock(gate)return webRtcMedia is {Active:true} session&&session.Id==id?session:throw new IOException(I18n.Diagnostic("WebRTC media connection is not available.", "6790f7eeb779"));}
    public WebRtcDescription WebRtcMediaDescription(WebRtcAccess request)=>ActiveWebRtcMedia(request.Id).Description(request);
    public Task<WebRtcMediaStatus> WebRtcMediaRemote(WebRtcRemoteRequest request,CancellationToken token)=>ActiveWebRtcMedia(request.Id).Remote(request,token);
    internal WebRtcMediaWatchLaunch ReviewWebRtcMediaWatch(WebRtcMediaWatch request)
    {
        var view=ActiveWebRtcMedia(request.Id).View();
        if(!request.Confirm||view.Send||view.PlayerAttached||view.State is not ("awaiting-player" or "receiving"))
            throw new FormatException(I18n.Diagnostic("Confirm WebRTC media playback.", "910e9b2db2ca"));
        return new(Storage.Root,request.Id,ReviewMirrorRecording(request.RecordingPath,request.MaximumRecordingBytes,".mkv"),request.MaximumRecordingBytes);
    }
    public bool WatchWebRtcMedia(WebRtcMediaWatch request)
    {
        var launch=ReviewWebRtcMediaWatch(request);
        var handler=WebRtcMediaWatchRequested??throw new IOException(I18n.Diagnostic("For WebRTC playback, open MultiTunnelDL.", "6f2020c6ce0e"));
        handler(launch);return true;
    }
    internal async Task PlayWebRtcMedia(WebRtcMediaWatchLaunch launch,BroadcastSink sink,CancellationToken token)
    {
        TvLibrary.Require(launch.Profile);
        if(ReviewWebRtcMediaWatch(new(launch.Id,true,launch.RecordingPath,launch.MaximumRecordingBytes))!=launch)
            throw new IOException(I18n.Diagnostic("The WebRTC playback selection has been changed.", "a01e442cef3a"));
        var session=ActiveWebRtcMedia(launch.Id);
        WebRtcMediaCaptureRun? run=null;
        Action<ReadOnlyMemory<byte>>? observer=null;bool interrupted=false;
        try
        {
            if(launch.RecordingPath!=null)
            {
                lock(gate)
                {
                    if(webRtcMediaCapture?.Session==launch.Id&&webRtcMediaCapture.Active)
                        throw new IOException(I18n.Diagnostic("The WebRTC recording is already open.", "3690beea7002"));
                    run=new(launch.Id);webRtcMediaCapture=run;
                }
                try
                {
                    var capture=new MirrorCaptureFile(launch.RecordingPath,launch.MaximumRecordingBytes);
                    lock(gate)run.Capture=capture;
                    observer=capture.EnqueueCopy;sink.Video.AttachCapture(observer);
                }
                catch(Exception error)when(error is IOException or UnauthorizedAccessException)
                {lock(gate)run.Recording=new("failed",Issue:TvLibrary.Title(error.Message,180));}
            }
            await session.Attach(sink,token).ConfigureAwait(false);
        }
        catch(OperationCanceledException){throw;}
        catch{interrupted=true;throw;}
        finally
        {
            if(observer!=null)sink.Video.DetachCapture(observer);
            try
            {
                if(run?.Capture!=null)
                {
                    var value=session.View();
                    var result=await FinalizeMirrorCapture(run.Capture,launch.Profile,"webrtc-media","WebRTC recording",
                        interrupted||value.State=="failed"||value.Media?.Gaps>0).ConfigureAwait(false);
                    lock(gate){run.Recording=result;run.Capture=null;}
                }
            }
            finally{if(run!=null)lock(gate)run.Active=false;}
        }
    }
    public async Task<bool> StopWebRtcMedia(WebRtcStop request,CancellationToken token)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("WebRTC media end confirmed.", "7d5830cc7696"));
        await webRtcMediaActions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            WebRtcMediaSession? session;lock(gate){session=webRtcMedia;if(session?.Id!=request.Id)return false;webRtcMedia=null;}
            await session!.DisposeAsync().ConfigureAwait(false);lock(gate)webRtcMediaLast=session.View();return true;
        }
        finally{webRtcMediaActions.Release();}
    }
    private async Task FinishWebRtcMedia()
    {
        await webRtcMediaActions.WaitAsync().ConfigureAwait(false);
        try
        {
            WebRtcMediaSession? session;lock(gate){session=webRtcMedia;webRtcMedia=null;}
            if(session!=null)await session.DisposeAsync().ConfigureAwait(false);
        }
        finally{webRtcMediaActions.Release();}
    }
}
