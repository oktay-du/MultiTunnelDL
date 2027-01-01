namespace MultiTunnelDL.Core;

public sealed record SoundBridgeOfferRequest(string Profile,string? File=null,string? Source=null,string? Station=null,
    string? Route=null,int Minutes=120,string? Revision=null,bool Confirm=false);
public sealed record SoundBridgeOfferReview(string Revision,string Profile,string Device,string Title,string Kind,string? Format,long? Bytes,
    string Receiver,string Adapter,string? Route,int Minutes);
public sealed record SoundBridgeOfferStatus(string? Id=null,string State="idle",string? Profile=null,string? Title=null,string? Kind=null,
    string? Format=null,DateTimeOffset? Until=null,string? Route=null,long? Bytes=null,string? Issue=null);

public sealed partial class Engine
{
    private sealed record SoundBridgeDraft(SoundBridgeOfferReview Review,PrivateMediaProfile Device,LocalLink Link,
        System.Net.IPAddress Peer,string Root,string? File,long Modified,string? Sample,TvStationAccess? Access,Uri? Origin,string? Stamp);
    private sealed record SoundBridgeSession(SoundBridgeOfferStatus Status,ITheaterRelay Relay);
    private SoundBridgeSession? soundBridgeOffer;
    private SoundBridgeOfferStatus soundBridgeLast=new();

    private SoundBridgeDraft ReviewSoundBridgeOffer(SoundBridgeOfferRequest request)
    {
        TvLibrary.Require();
        var device=PrivateMediaService(request.Profile);
        if(device.Kind!="soundbridge"||request.Minutes is <1 or >240)
            throw new FormatException(I18n.Diagnostic("Choose a SoundBridge device and a share time between 1 and 240 minutes.", "960be0f65b15"));
        string root=Storage.Root;
        if(!PrivateMediaAllowed(root,device,true))throw new IOException(I18n.Diagnostic("The device transfer was blocked.", "cba4e8355077"));
        var link=LocalLink.Select(device.Adapter,device.AdapterId);
        var peer=link.Peer(device.Peer);
        if(link.IsIpv6)throw new FormatException(I18n.Diagnostic("Select an IPv4 adapter for this SoundBridge HTTP receiver.", "0ada9c22e915"));
        string kind,title;
        string? file=null,format=null,sample=null,stamp=null,routeName=null;
        TvStationAccess? access=null;
        Uri? origin=null;
        long? bytes=null;long modified=0;
        if(!string.IsNullOrWhiteSpace(request.File))
        {
            if(request.Source!=null||request.Station!=null||request.Route!=null)
                throw new FormatException(I18n.Diagnostic("Select a single audio file or protected radio station.", "2adc421ba037"));
            kind="file";
            file=LocalShareFiles.ValidatePath(request.File);
            using var input=LocalShareFiles.Open(file,true);
            if(input.Length<=0)throw new FormatException(I18n.Diagnostic("Choose a non-empty audio file.", "cc695db78377"));
            bytes=input.Length;modified=File.GetLastWriteTimeUtc(input.SafeFileHandle).Ticks;
            sample=LocalShareFiles.SampleSha256(input);
            format=PrivateMediaControl.RcpAudioFormat(TheaterMediaFiles.Mime(file));
            title=TvLibrary.Title(Path.GetFileNameWithoutExtension(file),256);
        }
        else
        {
            if(string.IsNullOrWhiteSpace(request.Source)||string.IsNullOrWhiteSpace(request.Station)||
                string.IsNullOrWhiteSpace(request.Route)||request.Route==DirectRoute)
                throw new FormatException(I18n.Diagnostic("Select a stored radio station and protected tunnel.", "ef90ad2d4799"));
            RequireNetworkAction("hls","fetch");
            access=TvLibrary.ReviewStationAccess(request.Source,request.Station);
            if(access.Root!=root||!access.Line.Radio||access.Line.Protocol=="KODI"||!TvLibrary.PublicMedia(access.Line.Url,out origin))
                throw new FormatException(I18n.Diagnostic("For SoundBridge, select a direct-accessible Internet radio station.", "7fd1cf88ca3b"));
            stamp=LiveBroadcastRouteStamp(request.Route);
            lock(gate)routeName=state.Profiles.Single(item=>item.Id==request.Route).Name;
            kind="radio";title=TvLibrary.Title(access.Line.Name,256);
        }
        if(title.Length==0)title="MultiTunnelDL Audio";
        string revision=BroadcastRevision(new{Root=root,device.Id,device.Kind,device.Adapter,device.AdapterId,device.Peer,device.Port,
            link.View,File=file,Bytes=bytes,Modified=modified,Sample=sample,Origin=origin?.AbsoluteUri,
            Source=access?.Source,Station=access?.Station,Cache=access?.CacheRevision,Stamp=stamp,Route=request.Route,request.Minutes});
        var review=new SoundBridgeOfferReview(revision,device.Id,device.Name,title,kind,format,bytes,peer.ToString(),link.View.Address,routeName,request.Minutes);
        return new(review,device,link,peer,root,file,modified,sample,access,origin,stamp);
    }

    public SoundBridgeOfferReview PreviewSoundBridgeOffer(SoundBridgeOfferRequest request)=>ReviewSoundBridgeOffer(request).Review;

    public SoundBridgeOfferStatus SoundBridgeOfferCurrent()
    {
        TvLibrary.Require();
        lock(gate)
        {
            if(soundBridgeOffer is not {} session)return soundBridgeLast;
            return session.Status with{State=session.Relay.Active?"offered":"ended",
                Bytes=session.Relay is ProtectedTheaterRelay radio?radio.Bytes:session.Status.Bytes,
                Issue=session.Relay is ProtectedTheaterRelay protectedRadio?protectedRadio.Status:null};
        }
    }

    public async Task<SoundBridgeOfferStatus> StartSoundBridgeOffer(SoundBridgeOfferRequest request,CancellationToken token)
    {
        TvLibrary.Require();
        if(offlineFixture||!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the selected SoundBridge playback.", "7c5f94beac42"));
        await privateMediaActions.WaitAsync(token).ConfigureAwait(false);
        ITheaterRelay? opened=null;
        try
        {
            var draft=ReviewSoundBridgeOffer(request);
            if(draft.Review.Revision!=request.Revision)throw new IOException(I18n.Diagnostic("The audio source or device has been changed since the preview.", "c3598f549982"));
            DateTimeOffset until=DateTimeOffset.UtcNow.AddMinutes(request.Minutes);
            long nextCheck=0;bool cached=false;
            var permissionGate=new object();
            bool Allowed()
            {
                if(DateTimeOffset.UtcNow>=until||LocalUsers.Locked||Storage.Root!=draft.Root||
                    lifetime.IsCancellationRequested||!PrivateMediaAllowed(draft.Root,draft.Device,true))return false;
                lock(permissionGate)
                {
                    long now=Environment.TickCount64;
                    if(now<nextCheck)return cached;
                    cached=draft.Link.Available();
                    if(cached&&draft.Access!=null)
                    {
                        try
                        {
                            _=TvLibrary.VerifyStationAccess(draft.Access);
                            RequireNetworkAction("hls","fetch");
                            cached=LiveBroadcastRouteStamp(request.Route!)==draft.Stamp;
                        }
                        catch(Exception error)when(error is IOException or FormatException or UnauthorizedAccessException){cached=false;}
                    }
                    nextCheck=now+500;return cached;
                }
            }
            using var startup=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
            startup.CancelAfter(TimeSpan.FromSeconds(90));
            string format;
            if(draft.File!=null)
            {
                using var selected=LocalShareFiles.Open(draft.File,true);
                if(LocalShareFiles.SampleSha256(selected)!=draft.Sample||selected.Length!=draft.Review.Bytes||
                    File.GetLastWriteTimeUtc(selected.SafeFileHandle).Ticks!=draft.Modified)
                    throw new IOException(I18n.Diagnostic("The selected audio file has been changed.", "e53fcd2e76a9"));
                format=draft.Review.Format!;
                opened=new DlnaMediaRelay(draft.File,selected.Length,draft.Modified,draft.Link.Address,draft.Peer,
                    TheaterMediaFiles.Mime(draft.File),Allowed,lifetime.Token);
            }
            else
            {
                var access=draft.Access!;var origin=draft.Origin!;
                var relay=new ProtectedTheaterRelay(draft.Link.Address,draft.Peer,Allowed,lifetime.Token);opened=relay;
                var offer=await relay.Start((server,ct)=>ThroughService<bool>(origin,(_,_,_)=>throw new IOException(),
                    ct,request.Route,TimeSpan.FromMinutes(request.Minutes),jobRoute:true,protectedOperation:async (transport,protectedToken)=>
                    {
                        using var capacity=await ReceptionCapacity.AcquireProvider(access.Source,false,protectedToken).ConfigureAwait(false);
                        using var reception=CancellationTokenSource.CreateLinkedTokenSource(protectedToken,capacity?.Token??protectedToken);
                        using var http=new StationClient(transport.Client,server.Until,origin.Scheme=="http");
                        using var direct=await http.Prepare(origin,reception.Token).ConfigureAwait(false);
                        if(direct==null)throw new IOException(I18n.Diagnostic("SoundBridge requires a direct audio stream.", "df64bbd24ab6"));
                        string? extension=DirectMediaExtension(direct.Content.Headers.ContentType?.MediaType,direct.RequestMessage?.RequestUri??origin);
                        if(extension is not (".mp3" or ".aac" or ".wav"))
                        {direct.Dispose();throw new IOException(I18n.Diagnostic("The radio station requires a SoundBridge-compatible audio format.", "18a703f24508"));}
                        string mime=TheaterMediaFiles.Mime("radio"+extension);
                        await server.Serve(http,origin,null,direct,mime,0,null,[],false,false,
                            ()=>transport.HasProtectedPeerTransport&&!transport.ExitedUnexpectedly,reception.Token).ConfigureAwait(false);
                        return true;
                    }),startup.Token).ConfigureAwait(false);
                format=PrivateMediaControl.RcpAudioFormat(offer.Mime);
            }
            var delivering=opened;
            if(!delivering.Active||!Allowed())throw new IOException(I18n.Diagnostic("The selected audio release is no longer available.", "d78aa5f375ac"));
            await PrivateMediaControl.RcpWorkingSong(draft.Device,draft.Link,draft.Peer,delivering.Address,draft.Review.Title,format,
                ()=>Allowed()&&delivering.Active,startup.Token).ConfigureAwait(false);
            SoundBridgeSession? old;SoundBridgeOfferStatus result;
            lock(gate)
            {
                if(!PrivateMediaAllowed(draft.Root,draft.Device,true)||!delivering.Active)
                    throw new IOException(I18n.Diagnostic("The media release was revoked.", "93644e517c0c"));
                old=soundBridgeOffer;
                result=new(delivering.Revision,"offered",draft.Device.Id,draft.Review.Title,draft.Review.Kind,format,until,draft.Review.Route,
                    draft.Review.Bytes);
                soundBridgeOffer=new(result,delivering);soundBridgeLast=result;opened=null;
            }
            if(old!=null)await old.Relay.DisposeAsync().ConfigureAwait(false);
            return result;
        }
        finally
        {
            if(opened!=null)await opened.DisposeAsync().ConfigureAwait(false);
            privateMediaActions.Release();
        }
    }

    public async Task<bool> StopSoundBridgeOffer(PrivateMediaDownloadStop request,CancellationToken token)
    {
        TvLibrary.Require();
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the end of SoundBridge audio release.", "280b82e6053e"));
        await privateMediaActions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            SoundBridgeSession session;
            lock(gate)
            {
                if(soundBridgeOffer is not {} current||current.Status.Id!=request.Id)return false;
                session=current;soundBridgeOffer=null;soundBridgeLast=current.Status with{State="ended"};
            }
            await session.Relay.DisposeAsync().ConfigureAwait(false);return true;
        }
        finally{privateMediaActions.Release();}
    }

    private async Task CloseSoundBridgeOffer(string? profile=null)
    {
        SoundBridgeSession? session;
        lock(gate)
        {
            session=soundBridgeOffer;
            if(profile!=null&&session?.Status.Profile!=profile)return;
            soundBridgeOffer=null;
            soundBridgeLast=session==null?new():session.Status with{State="ended"};
        }
        if(session!=null)await session.Relay.DisposeAsync().ConfigureAwait(false);
    }
}
