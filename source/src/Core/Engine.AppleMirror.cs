namespace MultiTunnelDL.Core;

internal sealed record AppleMirrorLaunch(string Root,AppleMirrorRequest Request,string Library);

public sealed partial class Engine
{
    private AppleMirrorStatus appleMirrorStatus=new();
    private CancellationTokenSource? appleMirrorStop;
    internal event Action<AppleMirrorLaunch>? AppleMirrorRequested;
    public AppleMirrorRuntime AppleMirrorTools(string? selected=null)
    {
        TvLibrary.Require();
        string folder;lock(gate)folder=state.Settings.ProtocolToolsPath;
        if(folder.Length==0)folder=Path.Combine(AppContext.BaseDirectory,"Protocols");
        string[] candidates=string.IsNullOrWhiteSpace(selected)?
            [Path.Combine(folder,"libusb-1.0.dll"),Path.Combine(AppContext.BaseDirectory,"libusb-1.0.dll")]:[selected];
        foreach(string candidate in candidates)
        {
            if(!File.Exists(candidate)||!Path.GetFileName(candidate).Equals("libusb-1.0.dll",StringComparison.OrdinalIgnoreCase))continue;
            try{return new("available",LocalShareFiles.ValidatePath(candidate));}
            catch(Exception error)when(error is IOException or UnauthorizedAccessException or FormatException){}
        }
        return new("missing",Issue:"Select compatible local libusb-1.0.dll.");
    }
    internal AppleMirrorLaunch ReviewAppleMirror(AppleMirrorRequest request)
    {
        TvLibrary.Require();
        if(offlineFixture||!request.Confirm||request.Minutes is <1 or >240)
            throw new FormatException(I18n.Diagnostic("The selected Apple USB device and the mirroring duration confirm.", "9e14ddc0cbed"));
        request=request with{RecordingPath=ReviewMirrorRecording(request.RecordingPath,request.MaximumRecordingBytes,".mkv")};
        _=AppleUsbMux.DeviceSerial(request.Serial);
        var tools=AppleMirrorTools(request.LibUsbPath);
        if(tools.Library==null)throw new IOException(tools.Issue);
        lock(gate)if(appleMirrorStop!=null||appleUsbTransfer!=null)throw new IOException(I18n.Diagnostic("An Apple USB session is already underway.", "0a33588f1737"));
        return new(Storage.Root,request,tools.Library);
    }
    public bool SubmitAppleMirror(AppleMirrorRequest request)
    {
        var launch=ReviewAppleMirror(request);
        var handler=AppleMirrorRequested??throw new IOException(I18n.Diagnostic("For USB mirroring, open the desktop app.", "9afcf53b8833"));
        handler(launch);return true;
    }
    public AppleMirrorStatus AppleMirrorCurrent(){TvLibrary.Require();lock(gate)return appleMirrorStatus;}
    public bool StopAppleMirror(AppleUsbListRequest request)
    {
        TvLibrary.Require();if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the active Apple USB mirroring.", "2354035764cd"));
        CancellationTokenSource? stop;lock(gate)stop=appleMirrorStop;
        if(stop==null)return false;
        try{stop.Cancel();return true;}catch(ObjectDisposedException){return false;}
    }
    internal async Task PlayAppleMirror(AppleMirrorLaunch launch,BroadcastSink sink,CancellationToken token)
    {
        TvLibrary.Require(launch.Root);
        if(ReviewAppleMirror(launch.Request)!=launch)throw new IOException(I18n.Diagnostic("The selected Apple mirroring has been changed.", "f2a71331b818"));
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        stop.CancelAfter(TimeSpan.FromMinutes(launch.Request.Minutes));
        MirrorCaptureFile? recording=null;string? recordingIssue=null;
        void Report(AppleMirrorStatus status)
        {
            lock(gate)if(appleMirrorStop==stop)appleMirrorStatus=status with
            {
                RecordingState=recording?.State??(recordingIssue!=null?"failed":null),
                RecordingBytes=recording?.Bytes??0,RecordingPath=recording==null?null:launch.Request.RecordingPath,RecordingIssue=recording?.Issue??recordingIssue
            };
        }
        bool Allowed()=>AppleUsbAllowed(launch.Root);
        lock(gate)
        {
            if(appleMirrorStop!=null||appleUsbTransfer!=null)throw new IOException(I18n.Diagnostic("An Apple USB session is already underway.", "0a33588f1737"));
            appleMirrorStop=stop;appleMirrorStatus=new("connecting",launch.Request.Serial);
        }
        bool entered=false;AppleQuickTimeUsb? usb=null;
        try
        {
            await appleUsbActions.WaitAsync(stop.Token).ConfigureAwait(false);entered=true;
            // Confirm the existing device pairing before opening its raw video interface.
            using(var handshake=CancellationTokenSource.CreateLinkedTokenSource(stop.Token))
            {
                handshake.CancelAfter(TimeSpan.FromSeconds(40));
                await using var verified=await AppleUsbSession.Open(new(launch.Request.Serial,launch.Request.PairRecordPath,true),Allowed,handshake.Token).ConfigureAwait(false);
            }
            usb=await AppleQuickTimeUsb.Open(launch.Library,launch.Request,Allowed,stop.Token).ConfigureAwait(false);
            if(launch.Request.RecordingPath!=null)
            {
                try{recording=new(launch.Request.RecordingPath,launch.Request.MaximumRecordingBytes);}
                catch(Exception error)when(error is IOException or UnauthorizedAccessException){recordingIssue=TvLibrary.Title(error.Message,180);}
            }
            Stream? recordingOutput=recording==null?null:new MirrorCaptureStream(sink.Video,recording);
            var receiver=new AppleQuickTimeReceiver(usb,sink,Allowed,Report,launch.Request.Serial,recordingOutput);
            await receiver.Run(stop.Token).ConfigureAwait(false);
            lock(gate)if(appleMirrorStop==stop)appleMirrorStatus=appleMirrorStatus with{State="ended"};
        }
        catch(OperationCanceledException)
        {
            lock(gate)if(appleMirrorStop==stop)appleMirrorStatus=appleMirrorStatus with{State="ended"};
            throw;
        }
        catch(Exception error)when(error is not OutOfMemoryException)
        {
            lock(gate)appleMirrorStatus=appleMirrorStatus with{State="failed",Issue=TvLibrary.Title(error.Message,240)};
            sink.Tracks.TrySetException(error);throw;
        }
        finally
        {
            try
            {
                usb?.Dispose();
                if(usb?.RestoreFailed==true)
                    lock(gate)appleMirrorStatus=appleMirrorStatus with{Issue="USB device configuration could not be restored automatically."};
            }
            finally
            {
                try
                {
                    if(recording!=null)
                    {
                        bool mirrorFailed;lock(gate)mirrorFailed=appleMirrorStatus.State=="failed";
                        var result=await FinalizeMirrorCapture(recording,launch.Root,"apple-mirror","Apple USB recording",mirrorFailed).ConfigureAwait(false);
                        lock(gate)if(appleMirrorStop==stop)appleMirrorStatus=appleMirrorStatus with
                        {RecordingState=result.State,RecordingBytes=result.Bytes,RecordingPath=result.Path,RecordingIssue=result.Issue};
                    }
                }
                finally
                {
                    sink.Video.Dispose();sink.Audio.Dispose();
                    if(entered)appleUsbActions.Release();
                    lock(gate)if(appleMirrorStop==stop)appleMirrorStop=null;
                }
            }
        }
    }
}
