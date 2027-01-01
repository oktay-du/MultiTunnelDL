namespace MultiTunnelDL.Core;

public sealed record CarlinkRequest(string Device,string? LibUsbPath=null,int Width=1280,int Height=720,int Fps=30,
    int Minutes=60,bool Audio=true,bool Input=false,string TouchMode="auto",bool DisplayParameters=false,int Dpi=160,bool Night=false,
    string? RecordingPath=null,long MaximumRecordingBytes=4294967296,string? Revision=null,bool Confirm=false,string? MicrophoneDevice=null);
public sealed record CarlinkReview(string Revision,string Device,string Library,int Width,int Height,int Fps,int Minutes,bool Audio,
    bool Input,string TouchMode,bool DisplayParameters,int Dpi,bool Night,string? RecordingPath,long MaximumRecordingBytes,
    string? MicrophoneDevice=null,string? MicrophoneName=null);
public sealed record CarlinkStop(string Id,bool Confirm=false);
public sealed record CarlinkMicrophoneListRequest(bool Confirm=false);
internal sealed record CarlinkLaunch(string Root,CarlinkRequest Request);

public sealed partial class Engine
{
    private sealed record CarlinkOperation(string Id,CancellationTokenSource Stop,TaskCompletionSource Finished)
    {
        internal CarlinkSession? Session;
        internal MirrorCaptureFile? Capture;
        internal MirrorRecordingStatus? Recording;
    }
    private CarlinkOperation? carlinkOperation;
    private CarlinkStatus carlinkLast=new();
    internal event Action<CarlinkLaunch>? CarlinkRequested;
    public async Task<CarlinkUsbDevice[]> CarlinkDevices(CarlinkUsbListRequest request,CancellationToken token)
    {
        TvLibrary.Require();
        if(offlineFixture||!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the query of compatible local USB adapters.", "e105ea049349"));
        var runtime=AppleMirrorTools(request.LibUsbPath);
        if(runtime.Library==null)throw new IOException(runtime.Issue);
        return await Task.Run(()=>CarlinkUsb.Devices(runtime.Library),token).ConfigureAwait(false);
    }
    public async Task<WebRtcCaptureDevice[]> ReadCarlinkMicrophones(CarlinkMicrophoneListRequest request,CancellationToken token)
    {
        if(offlineFixture||!request.Confirm)throw new IOException(I18n.Diagnostic("Confirm the local recording equipment query.", "e65f022f124c"));
        return (await ReadWebRtcCaptureDevices(token).ConfigureAwait(false)).Where(device=>device.Kind=="audio").ToArray();
    }
    private CarlinkMicSource? CarlinkMic(CarlinkRequest request)=>ProjectionMicrophone(request.MicrophoneDevice);
    private CarlinkMicSource? ProjectionMicrophone(string? deviceId)
    {
        if(deviceId==null)return null;
        lock(gate)
        {
            var source=CaptureDevices()?.SingleOrDefault(device=>device.View.Id==deviceId&&device.View.Kind=="audio")
                ??throw new FormatException(I18n.Diagnostic("Update the recorder list and select the microphone.", "2b56cbeb0d7d"));
            string ffmpeg=MediaMuxer.LocalExecutable(state.Settings.HlsFfmpegPath);
            if(ffmpeg.Length==0)throw new FormatException(I18n.Diagnostic("FFmpeg for the microphone.", "6db9e5bedaf8"));
            return new(ffmpeg,source);
        }
    }
    public CarlinkReview PreviewCarlink(CarlinkRequest request)
    {
        TvLibrary.Require();
        if(string.IsNullOrEmpty(request.Device)||request.Device.Length>128||request.Device.Any(character=>!char.IsAsciiLetterOrDigit(character)&&character is not ('-' or '.'))||
            request.Width is <800 or >4096||request.Height is <480 or >2160||request.Width%2!=0||request.Height%2!=0||
            request.Fps is not (24 or 25 or 30 or 50 or 60)||request.Minutes is <1 or >240||request.Dpi is <100 or >320||
            request.TouchMode is not ("auto" or "single" or "multi"))
            throw new FormatException(I18n.Diagnostic("Check USB adapter, image format, input option and session duration.", "0466cb5e2a2c"));
        if(request.Night&&!request.DisplayParameters)
            throw new FormatException(I18n.Diagnostic("Select the optional adapter display setting for night mode.", "a87025e3aac1"));
        var runtime=AppleMirrorTools(request.LibUsbPath);
        if(runtime.Library==null)throw new IOException(runtime.Issue);
        var library=new FileInfo(runtime.Library);
        var mic=CarlinkMic(request);
        var micInfo=mic==null?null:new FileInfo(mic.Ffmpeg);
        string? recording=ReviewMirrorRecording(request.RecordingPath,request.MaximumRecordingBytes,".mkv");
        string revision=BroadcastRevision(new{Root=Storage.Root,request.Device,Library=runtime.Library,library.Length,Modified=library.LastWriteTimeUtc.Ticks,
            request.Width,request.Height,request.Fps,request.Minutes,request.Audio,request.Input,request.TouchMode,request.DisplayParameters,
            request.Dpi,request.Night,Recording=recording,request.MaximumRecordingBytes,
            Microphone=mic?.Device,MicrophoneRuntime=micInfo?.FullName,MicrophoneBytes=micInfo?.Length,MicrophoneModified=micInfo?.LastWriteTimeUtc.Ticks});
        return new(revision,request.Device,runtime.Library,request.Width,request.Height,request.Fps,request.Minutes,request.Audio,
            request.Input,request.TouchMode,request.DisplayParameters,request.Dpi,request.Night,recording,request.MaximumRecordingBytes,
            mic?.Device.View.Id,mic?.Device.View.Name);
    }
    public bool SubmitCarlink(CarlinkRequest request)
    {
        CarlinkLaunch launch;Action<CarlinkLaunch> handler;
        lock(gate)
        {
            var review=PreviewCarlink(request);
            if(offlineFixture||!request.Confirm||request.Revision!=review.Revision||carlinkOperation!=null)
                throw new FormatException(I18n.Diagnostic("Check and confirm USB projection selection.", "95803590d8a1"));
            handler=CarlinkRequested??throw new IOException(I18n.Diagnostic("Open the desktop app for USB projection.", "db9d6dcaec39"));
            launch=new(Storage.Root,request);
        }
        handler(launch);return true;
    }
    internal async Task PlayReviewedCarlink(CarlinkLaunch launch,BroadcastSink sink,CancellationToken token)
    {
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        CarlinkOperation operation;CarlinkReview review;CarlinkMicSource? mic;
        lock(gate)
        {
            TvLibrary.Require(launch.Root);review=PreviewCarlink(launch.Request);
            if(offlineFixture||!launch.Request.Confirm||launch.Request.Revision!=review.Revision||carlinkOperation!=null)
                throw new IOException(I18n.Diagnostic("USB projection selection has been changed or a session is already running.", "01a37930973c"));
            mic=CarlinkMic(launch.Request);
            stop.CancelAfter(TimeSpan.FromMinutes(review.Minutes));
            operation=new(Guid.NewGuid().ToString("N"),stop,new(TaskCreationOptions.RunContinuationsAsynchronously));
            carlinkOperation=operation;carlinkLast=new("opening",operation.Id,review.Device);
        }
        bool Allowed()=>!LocalUsers.Locked&&Storage.Root==launch.Root&&!lifetime.IsCancellationRequested;
        Action<ReadOnlyMemory<byte>>? observer=null;bool interrupted=false;
        try
        {
            if(review.RecordingPath!=null)
            {
                try
                {
                    var file=new MirrorCaptureFile(review.RecordingPath,review.MaximumRecordingBytes);
                    lock(gate)operation.Capture=file;
                    observer=file.EnqueueCopy;sink.Video.AttachCapture(observer);
                }
                catch(Exception error)when(error is IOException or UnauthorizedAccessException)
                {lock(gate)operation.Recording=new("failed",Issue:TvLibrary.Title(error.Message,180));}
            }
            await Task.Run(async()=>
            {
                stop.Token.ThrowIfCancellationRequested();
                if(!Allowed())throw new IOException(I18n.Diagnostic("USB projection has been revoked.", "0bf4de5b00b7"));
                using var usb=CarlinkUsb.Open(review.Library,review.Device);
                var session=new CarlinkSession(usb,launch.Request,sink,Allowed,mic);
                lock(gate)operation.Session=session;
                await session.Run(stop.Token).ConfigureAwait(false);
            },stop.Token).ConfigureAwait(false);
        }
        catch(OperationCanceledException){interrupted=true;}
        catch(Exception error)when(error is not OutOfMemoryException)
        {
            interrupted=true;lock(gate)carlinkLast=carlinkLast with{State="failed",Issue=TvLibrary.Title(error.Message,180)};
            sink.Tracks.TrySetException(error);throw;
        }
        finally
        {
            try
            {
                if(observer!=null)sink.Video.DetachCapture(observer);
                if(operation.Capture!=null)
                {
                    var result=await FinalizeMirrorCapture(operation.Capture,launch.Root,"carlink","USB-Projektionsaufnahme",
                        interrupted||operation.Session?.Status.State=="failed"||operation.Session?.Status.Gaps>0).ConfigureAwait(false);
                    lock(gate){operation.Recording=result;operation.Capture=null;}
                }
            }
            finally
            {
                lock(gate)
                {
                    carlinkLast=(operation.Session?.Status??carlinkLast) with{Id=operation.Id,Recording=operation.Recording};
                    if(carlinkOperation==operation)carlinkOperation=null;
                }
                operation.Finished.TrySetResult();sink.Complete();
            }
        }
    }
    public CarlinkStatus CarlinkCurrent()
    {
        TvLibrary.Require();lock(gate)return carlinkOperation is {} operation?
            (operation.Session?.Status??carlinkLast) with{Id=operation.Id,Recording=operation.Capture?.View??operation.Recording}:carlinkLast;
    }
    public bool StopCarlink(CarlinkStop request)
    {
        TvLibrary.Require();if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the exact USB projection session end.", "303cb3a8ba45"));
        CarlinkOperation? operation;lock(gate)operation=carlinkOperation?.Id==request.Id?carlinkOperation:null;
        if(operation==null)return false;
        try{operation.Stop.Cancel();return true;}catch(ObjectDisposedException){return false;}
    }
    public Task<bool> CarlinkInput(CarlinkInputRequest request,CancellationToken token)
    {
        TvLibrary.Require();if(offlineFixture||!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the input to the selected USB device.", "c48150c8b774"));
        CarlinkSession? session;
        lock(gate)session=carlinkOperation is {} operation&&operation.Id==request.Id&&!operation.Stop.IsCancellationRequested?operation.Session:null;
        return session==null?Task.FromResult(false):session.Input(request,token);
    }
    private async Task FinishCarlink()
    {
        CarlinkOperation? operation;lock(gate)operation=carlinkOperation;
        if(operation==null)return;
        try{operation.Stop.Cancel();}catch(ObjectDisposedException){}
        await operation.Finished.Task.ConfigureAwait(false);
    }
}
