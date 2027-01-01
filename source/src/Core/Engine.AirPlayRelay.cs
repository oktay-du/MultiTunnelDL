using System.Net;

namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    private sealed record AirPlayRelayDestination(Service Original,Service Bound,LocalLink Link,IPAddress Peer,AirPlayRelayTargetView View);
    private sealed record AirPlayRelayDraft(string Root,AirPlayRelayReview Review,IAirPlayReceiveSession Receiver,
        AirPlayReceiveOffer Offer,AirPlayRelayDestination[] Destinations,string Ffmpeg);
    private PrivateMediaOperation? airPlayRelay;
    private AirPlayRelayStatus airPlayRelayStatus=new();
    private AirPlayRelayDraft ReviewAirPlayRelay(AirPlayRelayRequest request)
    {
        TvLibrary.Require();
        if(request.Targets is not {Length:>=1 and <=8}||request.Minutes is <1 or >120||
            request.Targets.Select(x=>x.Service).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=request.Targets.Length)
            throw new FormatException(I18n.Diagnostic("Select one to eight different DLNA/Cast targets and release duration.", "3765a40ccac5"));
        IAirPlayReceiveSession receiver;
        lock(gate)receiver=airPlayReceiver??throw new IOException(I18n.Diagnostic("There is no AirPlay reception.", "ef941d211b0f"));
        var current=receiver.View();
        var offer=current.Offer;
        if(receiver.Id!=request.Session||offer==null||offer.Id!=request.Offer||offer.Revision!=request.OfferRevision||
            offer.Kind!="audio"||offer.State!="offered"||offer.Deadline<=DateTimeOffset.UtcNow)
            throw new IOException(I18n.Diagnostic("Select a current AirPlay audio offer.", "898672b2b718"));
        string root=Storage.Root;var destinations=new List<AirPlayRelayDestination>();string ffmpeg;
        lock(gate)
        {
            if(airPlayReceiver!=receiver||!NetworkPermits(state.Settings,"https","fetch")||!NetworkPermits(state.Settings,"https","offer"))
                throw new IOException(I18n.Diagnostic("Local audio reception or media sharing is not permitted.", "f7dd1d30a352"));
            ffmpeg=MediaMuxer.LocalExecutable(state.Settings.HlsFfmpegPath);
            if(ffmpeg.Length==0)throw new IOException(I18n.Diagnostic("FFmpeg for audio sharing.", "01bd343a78f3"));
            foreach(var target in request.Targets)
            {
                var service=ExistingService(target.Service)??throw new FormatException(I18n.Diagnostic("Select a stored playback device.", "558123f8ac8f"));
                if(service.Kind is not ("dlna" or "cast")||target.DelayMs is <0 or >5000||target.BufferMs is <0 or >5000)
                    throw new FormatException(I18n.Diagnostic("Select DLNA/Cast device and up to five seconds of output delay or buffer.", "747958f5d8d4"));
                if(service.TheaterBinding!=null&&target.Binding!=null&&target.Binding!=service.TheaterBinding)
                    throw new IOException(I18n.Diagnostic("The selected connection deviates from the stored device binding.", "2f7387335090"));
                var binding=service.TheaterBinding??target.Binding??throw new FormatException(I18n.Diagnostic("Select a local adapter for the playback device.", "de1feb5e26ee"));
                var address=service.Kind=="dlna"?DlnaRenderer.ControlUrl(service.Url):CastRenderer.Address(service.Url);
                var link=LocalTheaterTransport.Link(address,binding)??throw new FormatException(I18n.Diagnostic("Local audio adapter is missing.", "2ec1609942d7"));
                var peer=link.Peer(address.IdnHost);
                if(link.IsIpv6||peer.ToString()==offer.Sender||destinations.Any(x=>x.Peer.Equals(peer)))
                    throw new FormatException(I18n.Diagnostic("Select different local IPv4 receivers outside of the AirPlay transmitter.", "489157c4df29"));
                var actualBinding=new LocalTheaterBinding(link.View.Address,link.View.Id);
                destinations.Add(new(service,service with{TheaterBinding=actualBinding},link,peer,
                    new(service.Name,service.Kind,link.View.Address,link.View.Id,peer.ToString(),target.DelayMs,target.BufferMs)));
            }
        }
        string revision=BroadcastRevision(new{root,request.Session,request.Offer,request.OfferRevision,request.Minutes,
            ffmpeg,Destinations=destinations.Select(x=>new{x.Original,x.View}).ToArray()});
        var view=new AirPlayRelayReview(revision,receiver.Id,offer.Id,offer.Title,request.Minutes,destinations.Select(x=>x.View).ToArray());
        return new(root,view,receiver,offer,destinations.ToArray(),ffmpeg);
    }
    public AirPlayRelayReview PreviewAirPlayRelay(AirPlayRelayRequest request)=>ReviewAirPlayRelay(request).Review;
    public AirPlayRelayStatus AirPlayRelayCurrent(){TvLibrary.Require();lock(gate)return airPlayRelayStatus;}
    public AirPlayRelayStatus StartAirPlayRelay(AirPlayRelayRequest request)
    {
        if(offlineFixture||!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the AirPlay offer and all playback destinations.", "fb233cd7c8ca"));
        var draft=ReviewAirPlayRelay(request);
        if(request.Revision!=draft.Review.Revision)throw new IOException(I18n.Diagnostic("The confirmed AirPlay audio sharing has been changed.", "f21e92460efb"));
        PrivateMediaOperation operation;
        lock(gate)
        {
            TvLibrary.Require(draft.Root);
            if(airPlayRelay!=null||airPlayReceiver!=draft.Receiver||
                draft.Destinations.Any(x=>ExistingService(x.Original.Name)!=x.Original))
                throw new IOException(I18n.Diagnostic("Audio forwarding is busy or has been changed.", "a2a1afe3ca74"));
            var stop=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);stop.CancelAfter(TimeSpan.FromMinutes(request.Minutes));
            operation=new(Guid.NewGuid().ToString("N"),stop);airPlayRelay=operation;
            airPlayRelayStatus=new(operation.Id,"connecting",draft.Receiver.Id,draft.Offer.Id,
                draft.Destinations.Select(x=>new AirPlayRelayTargetStatus(x.Original.Name,"waiting")).ToArray(),Title:draft.Review.Title);
        }
        try
        {
            if(!draft.Receiver.Approve(new(draft.Receiver.Id,draft.Offer.Id,draft.Offer.Revision,true,true)))
                throw new IOException(I18n.Diagnostic("The AirPlay audio offer is no longer available.", "d51f404cf266"));
        }
        catch
        {
            lock(gate){if(airPlayRelay==operation){airPlayRelay=null;airPlayRelayStatus=airPlayRelayStatus with{State="failed",Issue="The AirPlay offer could not be accepted."};}}
            operation.Stop.Dispose();throw;
        }
        lock(gate)
        {
            operation.Work=Task.Run(()=>RunAirPlayRelay(operation,draft));
            return airPlayRelayStatus;
        }
    }
    private async Task RunAirPlayRelay(PrivateMediaOperation operation,AirPlayRelayDraft draft)
    {
        var token=operation.Stop.Token;
        using var source=new BroadcastSink();
        var audio=new LiveAudioBuffer();
        var peers=new List<(AirPlayRelayDestination Destination,LiveAudioPeer Peer)>();
        var failures=new List<AirPlayRelayTargetStatus>();
        Task? attach=null,encode=null;
        string end="failed";string? issue=null;
        bool Allowed()
        {
            if(token.IsCancellationRequested||LocalUsers.Locked||Storage.Root!=draft.Root)return false;
            lock(gate)return airPlayRelay==operation&&airPlayReceiver==draft.Receiver&&
                NetworkPermits(state.Settings,"https","fetch")&&NetworkPermits(state.Settings,"https","offer");
        }
        bool TargetAllowed(AirPlayRelayDestination destination)
        {
            if(!Allowed())return false;
            lock(gate)return ExistingService(destination.Original.Name)==destination.Original;
        }
        void Update(string stateName)
        {
            var views=peers.Select(x=>x.Peer.Status()).Concat(failures).ToArray();
            lock(gate)if(airPlayRelay==operation)airPlayRelayStatus=airPlayRelayStatus with{State=stateName,Targets=views,Frames=audio.Frames};
        }
        try
        {
            if(!Allowed())throw new IOException(I18n.Diagnostic("The audio transmission has been revoked.", "704e87abf8d9"));
            foreach(var destination in draft.Destinations)
            {
                try
                {
                    destination.Link.RequireAvailable();
                    long last=long.MinValue;bool available=false;var checkGate=new object();
                    bool Bound()
                    {
                        if(!TargetAllowed(destination))return false;
                        lock(checkGate)
                        {
                            long now=Environment.TickCount64;
                            if(last==long.MinValue||now-last>=500){available=destination.Link.Available();last=now;}
                            return available;
                        }
                    }
                    peers.Add((destination,new(destination.Original.Name,destination.Link,destination.Peer,audio,destination.View.DelayMs,destination.View.BufferMs,Bound,token)));
                }
                catch(Exception error)when(error is IOException or System.Net.Sockets.SocketException or FormatException)
                {failures.Add(new(destination.Original.Name,"failed",Issue:TvLibrary.Title(error.Message,150)));}
            }
            if(peers.Count==0)throw new IOException(I18n.Diagnostic("No selected playback device is ready.", "4cf413d6a696"));
            attach=draft.Receiver.Attach(draft.Offer.Id,source,token);
            encode=LiveAudioEncoder.Run(draft.Ffmpeg,source,audio,Allowed,token);
            var controls=peers.Select(async item=>
            {
                try
                {
                    if(!TargetAllowed(item.Destination))throw new IOException(I18n.Diagnostic("The device release has been changed.", "b2c503655eee"));
                    bool sent=await WithDlna(ct=>item.Destination.Bound.Kind=="dlna"?
                        DlnaRenderer.SendLocalMedia(item.Destination.Bound,item.Peer.Address,draft.Review.Title,"audio/mpeg",ct):
                        CastRenderer.LocalMedia(item.Destination.Bound,item.Peer.Address,draft.Review.Title,"audio/mpeg",ct,live:true),token).ConfigureAwait(false);
                    item.Peer.CommandResult(sent,sent?null:"The reproduction apparatus has refused to be handed over.");
                }
                catch(Exception error)when(error is not OutOfMemoryException)
                {item.Peer.CommandResult(false,TvLibrary.Title(error.Message,150));}
            }).ToArray();
            await Task.WhenAll(controls).ConfigureAwait(false);
            if(peers.All(x=>x.Peer.Status().State=="failed"))throw new IOException(I18n.Diagnostic("All playback devices have refused to share audio.", "de22ae2e6d32"));
            while(!encode.IsCompleted&&Allowed())
            {
                Update(audio.Frames>0?"playing":"connecting");
                if(attach.IsFaulted)await attach.ConfigureAwait(false);
                if(peers.All(x=>x.Peer.Status().State is "failed" or "ended"))throw new IOException(I18n.Diagnostic("There is no longer any active audio output.", "d6a011e5796a"));
                await Task.WhenAny(encode,Task.Delay(400,token)).ConfigureAwait(false);
            }
            token.ThrowIfCancellationRequested();
            if(!Allowed())throw new IOException(I18n.Diagnostic("The local audio sharing has been revoked.", "67ca4d07aa8d"));
            await encode.ConfigureAwait(false);
            end="completed";
        }
        catch(OperationCanceledException){end="stopped";}
        catch(Exception error)when(error is not OutOfMemoryException){issue=TvLibrary.Title(error.Message,220);}
        finally
        {
            audio.Complete();operation.Stop.Cancel();source.Dispose();
            if(attach!=null)await attach.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if(encode!=null)await encode.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            foreach(var peer in peers)await peer.Peer.DisposeAsync().ConfigureAwait(false);
            draft.Receiver.CloseOffer(draft.Offer.Id);
            Update(end);
            lock(gate)if(airPlayRelay==operation)
            {airPlayRelayStatus=airPlayRelayStatus with{Issue=issue};airPlayRelay=null;}
            operation.Stop.Dispose();
        }
    }
    public bool StopAirPlayRelay(PrivateMediaDownloadStop request)
    {
        TvLibrary.Require();if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm to stop active audio sharing.", "55a49a18901c"));
        PrivateMediaOperation? operation;lock(gate)operation=airPlayRelay?.Id==request.Id?airPlayRelay:null;
        if(operation==null)return false;
        try{operation.Stop.Cancel();return true;}catch(ObjectDisposedException){return false;}
    }
    private async Task FinishAirPlayRelay()
    {
        PrivateMediaOperation? operation;lock(gate)operation=airPlayRelay;
        if(operation!=null)
        {
            try{operation.Stop.Cancel();}catch(ObjectDisposedException){}
            if(operation.Work!=null)await operation.Work.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }
}
