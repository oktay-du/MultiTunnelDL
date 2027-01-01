using System.Net;

namespace MultiTunnelDL.Core;

public sealed record WebRtcMediaRequest(string Adapter,string Peer,bool Offer=true,bool Send=false,bool Video=true,bool Audio=true,
    string? Item=null,string? Path=null,int Height=720,int BitrateKbps=1800,int Minutes=30,string? AdapterId=null,string? Revision=null,bool Confirm=false,
    WebRtcCaptureChoice? Capture=null);
public sealed record WebRtcMediaReview(string Revision,string Adapter,string AdapterId,string Peer,bool Offer,bool Send,bool Video,bool Audio,
    string? Source,long? Bytes,int Height,int BitrateKbps,int Minutes,WebRtcCaptureChoice? Capture=null);
public sealed record WebRtcMediaStatus(string? Id=null,string State="idle",string? Peer=null,bool Offer=false,bool Send=false,bool Video=false,bool Audio=false,
    string? Source=null,DateTimeOffset? Until=null,string? LocalFingerprint=null,string? RemoteFingerprint=null,
    WebRtcMediaTelemetry? Media=null,bool PlayerAttached=false,string? Issue=null,MirrorRecordingStatus? Recording=null);
public sealed record WebRtcMediaReceipt(string Id,string Peer,bool Send,string? Source,DateTimeOffset Started,DateTimeOffset Finished,
    string State,WebRtcMediaTelemetry Media,string? Issue=null);
public sealed record WebRtcMediaWatch(string Id,bool Confirm=false,string? RecordingPath=null,long MaximumRecordingBytes=4294967296);

internal sealed class WebRtcMediaSession:IAsyncDisposable
{
    private readonly object gate=new();
    private readonly LocalLink link;
    private readonly IPAddress peer;
    private readonly WebRtcMediaReview review;
    private readonly WebRtcMediaSource? source;
    private readonly Func<bool> allowed;
    private readonly Action<WebRtcMediaReceipt> history;
    private readonly WebRtcCaptureLease? capture;
    private readonly CancellationTokenSource stop;
    private readonly WebRtcMediaNative native;
    private readonly SemaphoreSlim signalling=new(1,1);
    private readonly TaskCompletionSource<BroadcastSink> player=new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Task guard;
    private Task work=Task.CompletedTask;
    private WebRtcMediaStatus status;
    private string? localSdp;
    private bool remoteApplied,disposed;
    internal string Id{get;}=Guid.NewGuid().ToString("N");
    internal bool Active=>!disposed&&!stop.IsCancellationRequested;
    internal LocalLink SignalLink=>link;
    internal IPAddress SignalPeer=>peer;
    internal bool SignalOffer=>review.Offer;
    internal WebRtcMediaSession(WebRtcMediaReview review,LocalLink link,IPAddress peer,WebRtcMediaSource? source,
        Func<bool> allowed,Action<WebRtcMediaReceipt> history,CancellationToken owner,WebRtcCaptureLease? capture=null)
    {
        this.review=review;this.link=link;this.peer=peer;this.source=source;this.allowed=allowed;this.history=history;this.capture=capture;
        stop=CancellationTokenSource.CreateLinkedTokenSource(owner);stop.CancelAfter(TimeSpan.FromMinutes(review.Minutes));
        status=new(Id,review.Offer?"preparing-offer":"awaiting-offer",review.Peer,review.Offer,review.Send,review.Video,review.Audio,
            review.Source,DateTimeOffset.UtcNow.AddMinutes(review.Minutes),Media:new());
        try{native=new(link,peer,review.Send,review.Video,review.Audio,stop.Token);}catch{stop.Dispose();throw;}
        guard=Guard();
    }
    internal WebRtcMediaStatus View(){lock(gate)return status;}
    private void Update(Func<WebRtcMediaStatus,WebRtcMediaStatus> change){lock(gate)status=change(status);}
    private bool Allowed()=>Active&&allowed()&&link.Available();
    private void Require(){if(!Allowed())throw new OperationCanceledException(I18n.Diagnostic("WebRTC media release has been terminated.", "7cfcc100bd96"),stop.Token);}
    private async Task Guard()
    {
        try{while(Allowed())await Task.Delay(750,stop.Token).ConfigureAwait(false);}
        catch(OperationCanceledException){}
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);player.TrySetCanceled();
            await signalling.WaitAsync().ConfigureAwait(false);
            try
            {
                await work.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                await native.DisposeAsync().ConfigureAwait(false);
            }
            finally{capture?.Dispose();signalling.Release();Update(old=>old with{State=old.State is "finished" or "failed"?old.State:"closed",PlayerAttached=false});}
        }
    }
    private void SaveDescription(string sdp)
    {
        string pin=WebRtcSdp.Fingerprint(sdp);
        lock(gate){localSdp=sdp;status=status with{LocalFingerprint=pin,State=review.Offer?"awaiting-answer":"connecting"};}
    }
    internal async Task Prepare(CancellationToken token)
    {
        if(!review.Offer)return;
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(token,stop.Token);
        await signalling.WaitAsync(linked.Token).ConfigureAwait(false);
        try{Require();SaveDescription(await native.Local(true,linked.Token).ConfigureAwait(false));}
        finally{signalling.Release();}
    }
    internal WebRtcDescription Description(WebRtcAccess request)
    {
        if(request.Id!=Id||!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm WebRTC media description.", "411ed183e3b1"));
        Require();
        lock(gate)return localSdp!=null?new(localSdp,status.LocalFingerprint!):throw new IOException(I18n.Diagnostic("Local WebRTC media description is not yet available.", "e844018f2665"));
    }
    internal async Task<WebRtcMediaStatus> Remote(WebRtcRemoteRequest request,CancellationToken token)
    {
        if(request.Id!=Id||!request.Confirm)throw new FormatException(I18n.Diagnostic("WebRTC media counter office and fingerprint confirmation.", "53024cb61715"));
        var parsed=WebRtcMediaSdp.Validate(request.Sdp,link,peer,true,review.Send,review.Video,review.Audio);
        if(parsed.Fingerprint!=LocalSendProtocol.Pin(request.Fingerprint))throw new FormatException(I18n.Diagnostic("WebRTC media fingerprint does not match.", "7066b60fa2f5"));
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(token,stop.Token);
        await signalling.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            Require();if(remoteApplied)throw new IOException(I18n.Diagnostic("WebRTC media counter office has already been defined.", "fb5645970b20"));
            try
            {
                native.Remote(request.Sdp,!review.Offer);remoteApplied=true;
                Update(old=>old with{RemoteFingerprint=parsed.Fingerprint,State="connecting"});
                if(!review.Offer)SaveDescription(await native.Local(false,linked.Token).ConfigureAwait(false));
                work=Run();return View();
            }
            catch{await stop.CancelAsync().ConfigureAwait(false);throw;}
        }
        finally{signalling.Release();}
    }
    internal async Task Attach(BroadcastSink sink,CancellationToken token)
    {
        Require();
        if(review.Send||View().State!="awaiting-player"||!player.TrySetResult(sink))
            throw new IOException(I18n.Diagnostic("WebRTC media playback is not available or already open.", "c6533fe6804f"));
        Update(old=>old with{PlayerAttached=true});
        using var registration=token.Register(()=>{try{stop.Cancel();}catch(ObjectDisposedException){}});
        await work.WaitAsync(token).ConfigureAwait(false);
    }
    private async Task Run()
    {
        string outcome="closed";string? issue=null;DateTimeOffset started=DateTimeOffset.UtcNow;BroadcastSink? sink=null;
        try
        {
            await native.Ready(stop.Token).ConfigureAwait(false);Require();
            if(review.Send)
            {
                Update(old=>old with{State="sending"});
                var sender=new WebRtcMediaSender(native,source!,review.Video,review.Audio,review.Height,review.BitrateKbps,
                    media=>Update(old=>old with{Media=media}));
                await sender.Run(stop.Token).ConfigureAwait(false);outcome="finished";
            }
            else
            {
                Update(old=>old with{State="awaiting-player"});
                sink=await player.Task.WaitAsync(TimeSpan.FromSeconds(60),stop.Token).ConfigureAwait(false);
                Require();Update(old=>old with{State="receiving",PlayerAttached=true});native.RequestKeyframe();
                var receiver=new WebRtcMediaReceiver(native,sink,review.Video,review.Audio,media=>Update(old=>old with{Media=media}));
                await receiver.Run(stop.Token).ConfigureAwait(false);
            }
        }
        catch(OperationCanceledException){}
        catch(Exception error)when(error is not OutOfMemoryException)
        {outcome="failed";issue=TvLibrary.Title(error.Message,180);}
        finally
        {
            sink?.Complete();if(sink==null&&player.Task.IsCompletedSuccessfully)player.Task.Result.Complete();
            Update(old=>old with{State=outcome,Issue=issue,PlayerAttached=false});
            history(new(Id,review.Peer,review.Send,review.Source,started,DateTimeOffset.UtcNow,outcome,View().Media??new(),issue));
            await stop.CancelAsync().ConfigureAwait(false);
        }
    }
    public async ValueTask DisposeAsync()
    {
        if(disposed)return;disposed=true;await stop.CancelAsync().ConfigureAwait(false);
        await guard.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);signalling.Dispose();stop.Dispose();
    }
}
