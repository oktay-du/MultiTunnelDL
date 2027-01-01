using System.Net;

namespace MultiTunnelDL.Core;

public sealed record MiracastSendRequest(string Adapter,string Receiver,WebRtcCaptureChoice Capture,string? AdapterId=null,
    int Port=7236,int Height=1080,int Fps=30,int BitrateKbps=4000,int Minutes=30,string Connection="direct",
    string Name="MultiTunnelDL",string? Revision=null,bool Confirm=false,string Security="none",string? CertificateFingerprint=null);
public sealed record MiracastSendReview(string Revision,string Adapter,string AdapterId,string Receiver,string Source,
    bool Audio,int Port,int Height,int Fps,int BitrateKbps,int Minutes,string Connection,string Name,WebRtcCaptureChoice Capture,
    string Security="none",string? CertificateFingerprint=null);
public sealed record MiracastSendStop(string Id,bool Confirm=false);
public sealed record MiracastPeerCertificate(string Receiver,string Fingerprint,string Subject);

public sealed partial class Engine
{
    private sealed record MiracastSendDraft(MiracastSendReview View,LocalLink Link,IPAddress Peer,WebRtcCaptureSource Capture,string Ffmpeg,string Root);
    private sealed class MiracastSendOperation(string id,CancellationTokenSource stop)
    {
        internal string Id{get;}=id;
        internal CancellationTokenSource Stop{get;}=stop;
        internal Task? Work;
    }
    private readonly SemaphoreSlim miracastSendActions=new(1,1);
    private MiracastSendOperation? miracastSend;
    private MiracastSendStatus miracastSendStatus=new();
    internal event Func<MiracastSendReview,CancellationToken,Task<WebRtcCaptureLease?>>? MiracastCaptureRequested;
    internal event Func<MiracastPeerCertificate,CancellationToken,Task<bool>>? MiracastCertificateRequested;
    internal event Func<string,CancellationToken,Task<string?>>? MiracastPinRequested;

    private MiracastSendDraft ReviewMiracastSend(MiracastSendRequest request)
    {
        TvLibrary.Require();
        if(!NetworkPermits(state.Settings,"https","offer"))throw new IOException(I18n.Diagnostic("Private media releases are blocked.", "b0c0a5555003"));
        if(request.Port is <1024 or >65535||request.Height is not (480 or 720 or 1080)||
            request.Fps is not (24 or 25 or 30 or 50 or 60)||request.BitrateKbps is <300 or >12000||
            request.Minutes is <1 or >120||request.Connection is not ("direct" or "mice")||request.Capture==null)
            throw new FormatException(I18n.Diagnostic("Check Miracast image source, resolution, frame rate, port, data rate and connection.", "bb828d00d280"));
        if(request.Security is not ("none" or "dtls" or "pin")||request.Connection=="direct"&&request.Security!="none")
            throw new FormatException(I18n.Diagnostic("Select Miracast DTLS or PIN with Infrastructure Mode.", "8e96bb8a193f"));
        string? fingerprint=request.CertificateFingerprint==null?null:string.Concat(request.CertificateFingerprint.Where(c=>c is not (' ' or ':' or '-'))).ToLowerInvariant();
        if(fingerprint is {Length:0})fingerprint=null;
        if(fingerprint!=null&&(request.Security=="none"||fingerprint.Length!=64||!fingerprint.All(char.IsAsciiHexDigit)))
            throw new FormatException(I18n.Diagnostic("Specify a valid SHA-256 fingerprint of the Miracast receiver.", "68af237d592f"));
        var link=LocalLink.Select(request.Adapter,request.AdapterId);
        var peer=link.Peer(request.Receiver);
        if(request.Connection=="direct"&&(!link.View.WirelessDirect||link.View.NativeAwdl))
        {
            var active=windowsDirectStatus;
            if(active.State!="connected"||active.Endpoints?.Any(item=>item.Adapter==link.View.Address&&item.AdapterId==link.View.Id&&
                link.IsPeer(IPAddress.Parse(item.Peer),peer))!=true)
                throw new FormatException(I18n.Diagnostic("Select an already connected Wi-Fi Direct counterpart.", "9669916a767e"));
        }
        string name=AirDropProtocol.DisplayName(request.Name,48);
        if(name.Any(char.IsControl)||name.Contains('.'))throw new FormatException("Provide a valid Miracast source name.");
        string ffmpeg=MediaMuxer.LocalExecutable(state.Settings.HlsFfmpegPath);
        if(ffmpeg.Length==0)throw new IOException(I18n.Diagnostic("FFmpeg set up in the media settings.", "d48993865454"));
        var capture=WebRtcCaptureInventory.Resolve(request.Capture,CaptureDevices()??throw new FormatException(I18n.Diagnostic("Load the recorder list.", "5b721dd9c753")),
            true,request.Capture.Audio!=null);
        var runtime=new FileInfo(ffmpeg);string root=Storage.Root;
        string revision=BroadcastRevision(new{root,Link=link.View,Peer=peer.ToString(),capture,ffmpeg,runtime.Length,
            Modified=runtime.LastWriteTimeUtc.Ticks,request.Port,request.Height,request.Fps,request.BitrateKbps,request.Minutes,request.Connection,name,
            request.Security,fingerprint});
        return new(new(revision,link.View.Address,link.View.Id,peer.ToString(),capture.Name,capture.Audio!=null,
            request.Port,request.Height,request.Fps,request.BitrateKbps,request.Minutes,request.Connection,name,request.Capture,
            request.Security,fingerprint),link,peer,capture,ffmpeg,root);
    }
    public MiracastSendReview PreviewMiracastSend(MiracastSendRequest request)
    {lock(gate)return ReviewMiracastSend(request).View;}
    public MiracastSendStatus MiracastSendCurrent()
    {TvLibrary.Require();lock(gate)return miracastSendStatus;}
    public async Task<MiracastSendStatus> StartMiracastSend(MiracastSendRequest request,CancellationToken token)
    {
        if(offlineFixture||!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the specific Miracast screen release.", "180ddbd77f3f"));
        await miracastSendActions.WaitAsync(token).ConfigureAwait(false);
        WebRtcCaptureLease? lease=null;bool transferred=false;
        try
        {
            MiracastSendDraft draft;
            lock(gate)
            {
                draft=ReviewMiracastSend(request);
                if(draft.View.Revision!=request.Revision||miracastSend!=null||miracastOperation!=null)
                    throw new IOException(I18n.Diagnostic("The Miracast release has been changed or a projection is already running.", "d682b248692a"));
            }
            var confirm=MiracastCaptureRequested??throw new IOException(I18n.Diagnostic("Open the visible desktop app for screen or camera sharing.", "a1bcc67801b7"));
            lease=await confirm(draft.View,token).ConfigureAwait(false);
            if(lease?.Active!=true)throw new OperationCanceledException(I18n.Diagnostic("The Miracast release has not been confirmed.", "5aef0f47ab4a"),token);
            lock(gate)
            {
                TvLibrary.Require(draft.Root);token.ThrowIfCancellationRequested();
                if(ReviewMiracastSend(request).View.Revision!=draft.View.Revision||!lease.Active||miracastSend!=null||miracastOperation!=null)
                    throw new IOException(I18n.Diagnostic("The confirmed Miracast release has been changed.", "dedf7151c8ce"));
                var stop=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                stop.CancelAfter(TimeSpan.FromMinutes(draft.View.Minutes));
                var operation=new MiracastSendOperation(Guid.NewGuid().ToString("N"),stop);
                miracastSend=operation;miracastSendStatus=new("connecting",operation.Id,draft.View.Receiver,draft.View.Source,
                    Connection:draft.View.Connection);
                operation.Work=Task.Run(()=>RunMiracastSend(operation,draft,lease));transferred=true;
                return miracastSendStatus;
            }
        }
        finally{if(!transferred)lease?.Dispose();miracastSendActions.Release();}
    }
    private async Task RunMiracastSend(MiracastSendOperation operation,MiracastSendDraft draft,WebRtcCaptureLease lease)
    {
        bool CanClose()
        {
            if(!lease.Active||LocalUsers.Locked||Storage.Root!=draft.Root||lifetime.IsCancellationRequested)return false;
            lock(gate)return miracastSend==operation&&NetworkPermits(state.Settings,"https","offer");
        }
        bool Allowed()=>!operation.Stop.IsCancellationRequested&&CanClose();
        void Update(Func<MiracastSendStatus,MiracastSendStatus> change)
        {lock(gate)if(miracastSend==operation)miracastSendStatus=change(miracastSendStatus);}
        async Task<bool> ApproveCertificate(string fingerprint,string subject,CancellationToken token)
        {
            if(!Allowed())return false;
            if(draft.View.CertificateFingerprint is {} expected)
                return System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(Convert.FromHexString(expected),Convert.FromHexString(fingerprint));
            var approve=MiracastCertificateRequested??throw new IOException(I18n.Diagnostic("Confirm the recipient certificate on the desktop.", "0289e41ddb81"));
            return await approve(new(draft.View.Receiver,fingerprint,subject),token).ConfigureAwait(false)&&Allowed();
        }
        async Task<string?> AskPin(CancellationToken token)
        {
            if(!Allowed())return null;
            var pin=MiracastPinRequested??throw new IOException(I18n.Diagnostic("Enter the Miracast PIN in the visible desktop.", "22c30ffc3dca"));
            var value=await pin(draft.View.Receiver,token).ConfigureAwait(false);
            return Allowed()?value:null;
        }
        string finish="stopped";string? issue=null;
        try
        {
            var sender=new MiracastSendSession(draft.Link,draft.Peer,draft.View.Port,draft.Capture,draft.Ffmpeg,
                draft.View.Height,draft.View.Fps,draft.View.BitrateKbps,draft.View.Connection,draft.View.Name,draft.View.Security,
                ApproveCertificate,AskPin,Allowed,CanClose,Update);
            await sender.Run(operation.Stop.Token).ConfigureAwait(false);
        }
        catch(OperationCanceledException)when(operation.Stop.IsCancellationRequested||!lease.Active){}
        catch(Exception error)when(error is not OutOfMemoryException)
        {if(Allowed()){finish="failed";issue=TvLibrary.Title(error.Message,220);}}
        finally
        {
            lease.Dispose();
            lock(gate)if(miracastSend==operation){miracastSend=null;miracastSendStatus=miracastSendStatus with{State=finish,Issue=issue,Paused=false};}
            operation.Stop.Dispose();
        }
    }
    public bool StopMiracastSend(MiracastSendStop request)
    {
        TvLibrary.Require();
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the selected Miracast release.", "960da51a0def"));
        MiracastSendOperation? operation;lock(gate)operation=miracastSend?.Id==request.Id?miracastSend:null;
        if(operation==null)return false;
        try{operation.Stop.Cancel();return true;}catch(ObjectDisposedException){return false;}
    }
    private async Task FinishMiracastSend()
    {
        MiracastSendOperation? operation;lock(gate)operation=miracastSend;
        if(operation==null)return;
        try{operation.Stop.Cancel();}catch(ObjectDisposedException){}
        if(operation.Work!=null)await operation.Work.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }
}
