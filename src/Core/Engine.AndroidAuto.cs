using System.Net;

namespace MultiTunnelDL.Core;

public sealed record AndroidAutoRequest(string Adapter,string Peer,string CertificatePath,string PeerFingerprint,string Name="MultiTunnelDL Desktop",
    int Port=5277,int Width=1280,int Height=720,int Fps=30,int Dpi=160,int Minutes=60,bool Audio=true,bool Input=false,
    bool Night=false,bool StationaryDesktop=true,bool AutoOpenChannels=true,bool EncryptedAuth=false,string? AdapterId=null,
    string? RecordingPath=null,long MaximumRecordingBytes=4294967296,string? Revision=null,bool Confirm=false,string? CertificatePassword=null,
    string? MicrophoneDevice=null,string? UsbDevice=null,string? LibUsbPath=null,bool SwitchAccessory=false,
    bool MediaStatus=false,bool NavigationStatus=false,bool PhoneStatus=false,bool ModernNavigation=false)
{
    public override string ToString()=>"Android Auto · "+Name+" · "+(UsbDevice!=null?"USB":Peer);
}
public sealed record AndroidAutoReview(string Revision,string Adapter,string AdapterId,string Peer,int Port,string Name,
    string CertificatePath,string ClientFingerprint,string ClientSubject,DateTimeOffset ClientExpiration,string PeerFingerprint,
    int Width,int Height,int Fps,int Dpi,int Minutes,bool Audio,bool Input,bool Night,bool StationaryDesktop,bool AutoOpenChannels,
    bool EncryptedAuth,string? RecordingPath,long MaximumRecordingBytes,string? MicrophoneDevice=null,string? MicrophoneName=null,
    string Transport="tcp",AndroidAutoUsbDevice? UsbDevice=null,string? LibUsbPath=null,bool SwitchAccessory=false,
    bool MediaStatus=false,bool NavigationStatus=false,bool PhoneStatus=false,bool ModernNavigation=false);
internal sealed record AndroidAutoLaunch(string Root,AndroidAutoRequest Request);

public sealed partial class Engine
{
    private sealed record AndroidAutoDraft(AndroidAutoReview Review,LocalLink? Link,IPAddress? Peer,string Root,string IdentityFileHash,
        CarlinkMicSource? Microphone);
    private sealed record AndroidUsbInventory(string Root,string Library,long Length,long Modified,DateTimeOffset Until,AndroidAutoUsbDevice[] Devices);
    private AndroidUsbInventory? androidUsbInventory;
    private sealed record AndroidAutoOperation(string Id,CancellationTokenSource Stop,TaskCompletionSource Finished)
    {
        internal AndroidAutoSession? Session;
        internal MirrorCaptureFile? Capture;
        internal MirrorRecordingStatus? Recording;
    }
    private AndroidAutoOperation? androidAutoOperation;
    private AndroidAutoStatus androidAutoLast=new();
    internal event Action<AndroidAutoLaunch>? AndroidAutoRequested;
    private static string AndroidAutoFingerprint(string value)
    {
        string hash=(value??"").Replace(":", "",StringComparison.Ordinal).Replace(" ","",StringComparison.Ordinal).ToLowerInvariant();
        if(hash.Length!=64||!hash.All(char.IsAsciiHexDigit))throw new FormatException(I18n.Diagnostic("Enter the SHA-256 fingerprint of the confirmed Android car phone certificate.", "2b642803113c"));
        return hash;
    }
    public async Task<AndroidAutoUsbDevice[]> ReadAndroidAutoUsb(AndroidAutoUsbListRequest request,CancellationToken token)
    {
        TvLibrary.Require();
        if(offlineFixture||!request.Confirm)throw new FormatException(I18n.Diagnostic("Expressly load the local list of suitable Android USB devices.", "13a110a3bdb6"));
        string root=Storage.Root;var runtime=AppleMirrorTools(request.LibUsbPath);
        if(runtime.Library==null)throw new IOException(runtime.Issue);
        var file=new FileInfo(runtime.Library);long length=file.Length,modified=file.LastWriteTimeUtc.Ticks;
        var devices=await Task.Run(()=>CarlinkUsb.AndroidDevices(runtime.Library),token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        lock(gate)
        {
            TvLibrary.Require(root);file.Refresh();
            if(length!=file.Length||modified!=file.LastWriteTimeUtc.Ticks)throw new IOException(I18n.Diagnostic("The USB runtime has been changed.", "565f38f92c36"));
            androidUsbInventory=new(root,runtime.Library,length,modified,DateTimeOffset.UtcNow.AddMinutes(5),devices);
        }
        return devices;
    }
    private AndroidAutoDraft ReviewAndroidAuto(AndroidAutoRequest request)
    {
        TvLibrary.Require();
        if(request.Port is <1 or >65535||(request.Width,request.Height) is not ((800,480) or (1280,720) or (1920,1080))||
            request.Fps is not (30 or 60)||request.Dpi is <100 or >320||request.Minutes is <1 or >240)
            throw new FormatException(I18n.Diagnostic("Check Android Auto Developer Endpoint, Resolution, Frame Rate and Duration.", "5a01b3f3aafc"));
        if(request.ModernNavigation&&!request.NavigationStatus)throw new FormatException(I18n.Diagnostic("Turn on the navigation display for the structured navigation profile.", "cb7e92dfa514"));
        bool usb=request.UsbDevice!=null;
        if(!usb&&(!NetworkPermits(state.Settings,"https","fetch")||(request.Input||request.MicrophoneDevice!=null)&&!NetworkPermits(state.Settings,"https","offer")))
            throw new IOException(I18n.Diagnostic("The private Android car media connection is locked in the network functions.", "58a3a0f00625"));
        string root=Storage.Root,name=AirDropProtocol.DisplayName(request.Name,64);
        LocalLink? link=null;IPAddress? peer=null;AndroidAutoUsbDevice? usbDevice=null;
        string? library=null;long? librarySize=null,libraryModified=null;
        if(usb)
        {
            var tools=AppleMirrorTools(request.LibUsbPath);
            if(tools.Library==null)throw new IOException(tools.Issue);
            if(androidUsbInventory is not {} inventory||inventory.Root!=root||inventory.Until<=DateTimeOffset.UtcNow||
                !string.Equals(inventory.Library,tools.Library,StringComparison.OrdinalIgnoreCase))
                throw new FormatException(I18n.Diagnostic("Reload the Android USB device list.", "9ded8edd2129"));
            var file=new FileInfo(tools.Library);
            if(file.Length!=inventory.Length||file.LastWriteTimeUtc.Ticks!=inventory.Modified)
                throw new IOException(I18n.Diagnostic("The USB runtime has been changed since the device selection.", "2542756d1f5e"));
            usbDevice=inventory.Devices.SingleOrDefault(device=>device.Id==request.UsbDevice)??
                throw new FormatException(I18n.Diagnostic("Select the exact Android USB device.", "f5198a051332"));
            if(!usbDevice.Accessory&&(!usbDevice.CanSwitch||!request.SwitchAccessory))
                throw new FormatException(I18n.Diagnostic("Share the switch of this phone to Android Accessory mode.", "56c138ecf70a"));
            library=tools.Library;librarySize=file.Length;libraryModified=file.LastWriteTimeUtc.Ticks;
        }
        else
        {
            if(request.SwitchAccessory||request.LibUsbPath!=null)throw new FormatException(I18n.Diagnostic("Select the USB connection path for the USB options.", "74cc2faad4e8"));
            link=LocalLink.Select(request.Adapter,request.AdapterId);peer=link.Peer(request.Peer);
        }
        string fingerprint=AndroidAutoFingerprint(request.PeerFingerprint),path=LocalShareFiles.ValidatePath(request.CertificatePath);
        using var identity=AndroidAutoIdentity.Open(path,request.CertificatePassword);
        var microphone=ProjectionMicrophone(request.MicrophoneDevice);
        var runtime=microphone==null?null:new FileInfo(microphone.Ffmpeg);
        string? recording=ReviewMirrorRecording(request.RecordingPath,request.MaximumRecordingBytes,".mkv");
        string revision=BroadcastRevision(new{Root=root,Link=link?.View,Peer=peer?.ToString(),UsbDevice=usbDevice,Library=library,librarySize,libraryModified,
            request.SwitchAccessory,Name=name,request.Port,CertificatePath=path,
            identity.FileHash,identity.Pin,Fingerprint=fingerprint,request.Width,request.Height,request.Fps,request.Dpi,request.Minutes,
            request.Audio,request.Input,request.Night,request.StationaryDesktop,request.AutoOpenChannels,request.EncryptedAuth,
            request.MediaStatus,request.NavigationStatus,request.PhoneStatus,request.ModernNavigation,
            Recording=recording,request.MaximumRecordingBytes,Microphone=microphone?.Device,
            Runtime=runtime?.FullName,RuntimeSize=runtime?.Length,RuntimeModified=runtime?.LastWriteTimeUtc.Ticks});
        string peerLabel=peer?.ToString()??"USB "+usbDevice!.Bus+"-"+(usbDevice.PortPath.Length>0?usbDevice.PortPath:usbDevice.Address.ToString());
        return new(new(revision,link?.View.Address??"USB",link?.View.Id??"",peerLabel,request.Port,name,path,identity.Pin,
            TvLibrary.Title(identity.Certificate.Subject,180),new DateTimeOffset(identity.Certificate.NotAfter.ToUniversalTime()),fingerprint,
            request.Width,request.Height,request.Fps,request.Dpi,request.Minutes,request.Audio,request.Input,request.Night,request.StationaryDesktop,
            request.AutoOpenChannels,request.EncryptedAuth,recording,request.MaximumRecordingBytes,microphone?.Device.View.Id,microphone?.Device.View.Name,
            usb?"usb":"tcp",usbDevice,library,request.SwitchAccessory,request.MediaStatus,request.NavigationStatus,request.PhoneStatus,request.ModernNavigation),
            link,peer,root,identity.FileHash,microphone);
    }
    public AndroidAutoReview PreviewAndroidAuto(AndroidAutoRequest request){lock(gate)return ReviewAndroidAuto(request).Review;}
    public bool SubmitAndroidAuto(AndroidAutoRequest request)
    {
        Action<AndroidAutoLaunch> handler;AndroidAutoLaunch launch;
        lock(gate)
        {
            var review=ReviewAndroidAuto(request).Review;
            if(offlineFixture||!request.Confirm||request.Revision!=review.Revision||androidAutoOperation!=null)
                throw new FormatException(I18n.Diagnostic("Confirm the exact Android car developer connection.", "06ebb1e3f0c3"));
            handler=AndroidAutoRequested??throw new IOException(I18n.Diagnostic("For Android Auto open the desktop app.", "a6ab6e82dc74"));
            launch=new(Storage.Root,request);
        }
        handler(launch);return true;
    }
    internal async Task PlayReviewedAndroidAuto(AndroidAutoLaunch launch,BroadcastSink sink,CancellationToken token)
    {
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        AndroidAutoOperation operation;AndroidAutoDraft draft;
        lock(gate)
        {
            TvLibrary.Require(launch.Root);draft=ReviewAndroidAuto(launch.Request);
            if(offlineFixture||!launch.Request.Confirm||launch.Request.Revision!=draft.Review.Revision||androidAutoOperation!=null)
                throw new IOException(I18n.Diagnostic("Android Auto connection has been changed or is already open.", "a7394608b802"));
            stop.CancelAfter(TimeSpan.FromMinutes(draft.Review.Minutes));
            operation=new(Guid.NewGuid().ToString("N"),stop,new(TaskCreationOptions.RunContinuationsAsynchronously));
            androidAutoOperation=operation;androidAutoLast=new("connecting",operation.Id,draft.Review.Peer,Transport:draft.Review.Transport);
        }
        bool Allowed()=>!LocalUsers.Locked&&Storage.Root==launch.Root&&!lifetime.IsCancellationRequested&&
            (draft.Review.Transport=="usb"||AllowsNetworkAction("https","fetch")&&
                (!draft.Review.Input&&draft.Microphone==null||AllowsNetworkAction("https","offer")));
        using var guardStop=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        async Task Guard()
        {
            try
            {
                while(!guardStop.IsCancellationRequested&&Allowed()&&(draft.Link==null||draft.Link.Available()))
                    await Task.Delay(750,guardStop.Token).ConfigureAwait(false);
                if(!guardStop.IsCancellationRequested)await stop.CancelAsync().ConfigureAwait(false);
            }
            catch(OperationCanceledException){}
        }
        var guard=Guard();Action<ReadOnlyMemory<byte>>? observer=null;bool interrupted=false;
        try
        {
            if(draft.Review.RecordingPath!=null)
            {
                try
                {
                    var capture=new MirrorCaptureFile(draft.Review.RecordingPath,draft.Review.MaximumRecordingBytes);
                    lock(gate)operation.Capture=capture;
                    observer=capture.EnqueueCopy;sink.Video.AttachCapture(observer);
                }
                catch(Exception error)when(error is IOException or UnauthorizedAccessException)
                {lock(gate)operation.Recording=new("failed",Issue:TvLibrary.Title(error.Message,180));}
            }
            using var identity=AndroidAutoIdentity.Open(draft.Review.CertificatePath,launch.Request.CertificatePassword);
            if(identity.FileHash!=draft.IdentityFileHash||identity.Pin!=draft.Review.ClientFingerprint||!Allowed())
                throw new IOException(I18n.Diagnostic("The confirmed Android car device identity or release has been changed.", "4eea76fc09d7"));
            using var connecting=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            connecting.CancelAfter(TimeSpan.FromSeconds(draft.Review.Transport=="usb"?45:15));
            Stream connection;
            if(draft.Review.UsbDevice is {} usb)
            {
                var selected=await Task.Run(()=>CarlinkUsb.OpenAndroid(draft.Review.LibUsbPath!,usb,draft.Review.SwitchAccessory,
                    identity.Pin,connecting.Token),connecting.Token).ConfigureAwait(false);
                connection=new AndroidAutoUsbStream(selected);
            }
            else connection=await draft.Link!.Connect(draft.Peer!,draft.Review.Port,connecting.Token).ConfigureAwait(false);
            await using var transport=new AndroidAutoTransport(connection,Allowed);
            var actual=launch.Request with{Adapter=draft.Review.Adapter,AdapterId=draft.Review.AdapterId,Peer=draft.Review.Peer,
                Name=draft.Review.Name,PeerFingerprint=draft.Review.PeerFingerprint};
            var session=new AndroidAutoSession(transport,identity,actual,sink,Allowed,draft.Microphone);
            lock(gate)operation.Session=session;
            await session.Run(stop.Token).ConfigureAwait(false);
            interrupted=stop.IsCancellationRequested;
        }
        catch(OperationCanceledException){interrupted=true;lock(gate)androidAutoLast=androidAutoLast with{State="ended"};}
        catch(Exception error)when(error is not OutOfMemoryException)
        {
            interrupted=true;lock(gate)androidAutoLast=androidAutoLast with{State="failed",Issue=TvLibrary.Title(error.Message,200)};
            sink.Tracks.TrySetException(error);throw;
        }
        finally
        {
            await guardStop.CancelAsync().ConfigureAwait(false);await guard.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            try
            {
                if(observer!=null)sink.Video.DetachCapture(observer);
                if(operation.Capture!=null)
                {
                    var result=await FinalizeMirrorCapture(operation.Capture,launch.Root,"android-auto","Android car recording",
                        interrupted||operation.Session?.Status.State=="failed"||operation.Session?.Status.Gaps>0).ConfigureAwait(false);
                    lock(gate){operation.Recording=result;operation.Capture=null;}
                }
            }
            finally
            {
                lock(gate)
                {
                    androidAutoLast=(operation.Session?.Status??androidAutoLast) with{Id=operation.Id,Recording=operation.Recording};
                    if(androidAutoOperation==operation)androidAutoOperation=null;
                }
                operation.Finished.TrySetResult();sink.Complete();
            }
        }
    }
    public AndroidAutoStatus AndroidAutoCurrent()
    {
        TvLibrary.Require();
        lock(gate)return androidAutoOperation is {} operation?(operation.Session?.Status??androidAutoLast) with
            {Id=operation.Id,Recording=operation.Capture?.View??operation.Recording}:androidAutoLast;
    }
    public AndroidAutoArtwork AndroidAutoCurrentArtwork(AndroidAutoArtworkRequest request)
    {
        TvLibrary.Require();
        if(offlineFixture||!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the cover of the explicitly chosen Android Auto session.", "f241fd1aa5cf"));
        AndroidAutoSession? session;
        lock(gate)session=androidAutoOperation is {} operation&&operation.Id==request.Id&&!operation.Stop.IsCancellationRequested?operation.Session:null;
        return session?.ReadArtwork(request.Hash)??throw new IOException(I18n.Diagnostic("In the selected session, no suitable cover is available.", "633dfb9cb057"));
    }
    public Task<bool> AndroidAutoInput(AndroidAutoInputRequest request,CancellationToken token)
    {
        TvLibrary.Require();if(offlineFixture||!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm Android auto input on the selected device.", "a67741f06ccd"));
        AndroidAutoSession? session;
        lock(gate)session=androidAutoOperation is {} operation&&operation.Id==request.Id&&!operation.Stop.IsCancellationRequested?operation.Session:null;
        return session==null?Task.FromResult(false):session.Input(request,token);
    }
    public bool StopAndroidAuto(AndroidAutoStop request)
    {
        TvLibrary.Require();if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the exact Android auto session end.", "60d46dec8fd7"));
        AndroidAutoOperation? operation;lock(gate)operation=androidAutoOperation?.Id==request.Id?androidAutoOperation:null;
        if(operation==null)return false;
        try{operation.Stop.Cancel();return true;}catch(ObjectDisposedException){return false;}
    }
    private async Task FinishAndroidAuto()
    {
        AndroidAutoOperation? operation;lock(gate)operation=androidAutoOperation;
        if(operation==null)return;
        try{operation.Stop.Cancel();}catch(ObjectDisposedException){}
        await operation.Finished.Task.ConfigureAwait(false);
    }
}
