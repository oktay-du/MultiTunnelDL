using System.Net;

namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    private sealed record TheaterProtectedStation(string Source,string Station,string Route,string RouteName,string RouteStamp,
        Uri Origin,IPAddress Adapter,IPAddress Receiver,int Height,string? Language,string PreferredLanguages,
        bool PreferAudioDescription,bool PreferEnhancedSpeech);
    private string TheaterRouteStamp(Profile profile)=>BroadcastRevision(new{profile.Id,profile.Type,profile.Data,
        Transport=TransportKey(profile,CoreFor(profile))});
    private TheaterProtectedStation ReviewProtectedStation(TheaterPlaybackRequest request,TheaterBrowseEntry browse,TvLine line)
    {
        RequireNetworkAction("hls","fetch");
        RequireNetworkAction("https","offer");
        var service=browse.Service;
        if(service.Kind is not ("cast" or "airplay" or "dlna" or "home-assistant" or "kodi") ||
            TheaterConnection(service)!="Home network")
            throw new FormatException(I18n.Diagnostic("Select a manually set up private receiver for protected stream transfer.", "50099be62641"));
        if(line.Protocol=="KODI" || !TvLibrary.PublicMedia(line.Url,out var origin))
            throw new FormatException(I18n.Diagnostic("Select an Internet TV or radio station for this transfer.", "8729932005a4"));
        if(request.StreamHeight is <0 or >4320)throw new FormatException(I18n.Diagnostic("Select a maximum transmitter resolution up to 4320.", "473f8a53aa3c"));
        string? language=Hls.AudioLanguage(request.StreamLanguage);
        if(request.StreamRoute==null || request.StreamRoute==DirectRoute ||
            state.Profiles.FirstOrDefault(profile=>profile.Id==request.StreamRoute && profile.Enabled && !profile.TorrentOnly &&
                profile.Type!="tor") is not {} profile)
            throw new FormatException(I18n.Diagnostic("Select a set up protected tunnel for the transmitter.", "9f622f1d8d50"));
        string? selectedAdapter=request.Adapter;
        if(service.TheaterBinding!=null)
        {
            if(!string.IsNullOrWhiteSpace(selectedAdapter)&&selectedAdapter!=service.TheaterBinding.Adapter)
                throw new FormatException(I18n.Diagnostic("Use the adapter stored for this home theater device.", "68af379c826e"));
            selectedAdapter=service.TheaterBinding.Adapter;
        }
        if(!IPAddress.TryParse(selectedAdapter,out var adapter) || !TunerConfig.PrivateAddress(adapter))
            throw new FormatException(I18n.Diagnostic("Specify the home network adapter’s private IPv4 address.", "3f501840441f"));
        IPAddress receiver;
        if(service.Kind is "cast" or "airplay" or "dlna")
        {
            receiver=IPAddress.Parse(new Uri(service.Url).IdnHost);
            if(request.Receiver!=null && (!IPAddress.TryParse(request.Receiver,out var explicitReceiver) || !receiver.Equals(explicitReceiver)))
                throw new FormatException(I18n.Diagnostic("The receiver address must correspond to the stored device address.", "6951802f1c5e"));
        }
        else if(!IPAddress.TryParse(request.Receiver,out var supplied) || !TunerConfig.PrivateAddress(supplied))
            throw new FormatException(I18n.Diagnostic("Provide the private IPv4 address of the actual media receiver.", "8da81bdd6ed3"));
        else receiver=supplied;
        if(receiver.Equals(adapter))throw new FormatException("Adapters and receivers require different private addresses.");
        if(service.TheaterBinding!=null)_=LocalTheaterTransport.Link(new Uri(service.Url),service.TheaterBinding)!.Peer(receiver.ToString());
        var preferences=TvLibrary.Preferences();
        return new(request.Source!,request.Station!,profile.Id,profile.Name,TheaterRouteStamp(profile),origin,adapter,receiver,
            request.StreamHeight,language,string.Join(',',preferences.Languages),preferences.PreferAudioDescription,preferences.PreferEnhancedSpeech);
    }
    private async Task<bool> StartProtectedStation(TheaterPlayEntry review,CancellationToken token)
    {
        if(offlineFixture)throw new IOException(I18n.Diagnostic("Protected home network streaming is turned off in offline mode.", "9360943ba353"));
        var approved=review.ProtectedStation!;
        var service=review.Browse.Service;
        var station=review.Station!;
        lock(gate)
        {
            TvLibrary.Require(review.Browse.Profile);
            if(ReviewProtectedStation(review.Request,review.Browse,station)!=approved)
                throw new FormatException(I18n.Diagnostic("The stream route or recipient address has been changed.", "ed1d550891bb"));
        }
        long recheckAt=0;
        bool cachedPermission=false;
        bool Allowed()
        {
            if(LocalUsers.Locked || Storage.Root!=review.Browse.Profile || lifetime.IsCancellationRequested)return false;
            lock(gate)
            {
                long now=Environment.TickCount64;
                if(now<recheckAt)return cachedPermission;
                cachedPermission=ExistingService(service.Name)==service && LocalTheaterTransport.BindingAvailable(service)&&TvLibrary.Station(approved.Source,approved.Station)==station &&
                    AllowsNetworkAction("hls","fetch") && AllowsNetworkAction("https","offer") &&
                    state.Profiles.FirstOrDefault(profile=>profile.Id==approved.Route && profile.Enabled && !profile.TorrentOnly &&
                        profile.Type!="tor") is {} profile && TheaterRouteStamp(profile)==approved.RouteStamp &&
                    TunnelRouteReady(profile) && DownloadCandidates().Any(candidate=>candidate?.Id==approved.Route);
                recheckAt=now+500;
                return cachedPermission;
            }
        }
        if(!Allowed())throw new IOException(I18n.Diagnostic("The selected protected tunnel is not available.", "456c4ca1493c"));
        var relay=new ProtectedTheaterRelay(approved.Adapter,approved.Receiver,Allowed,lifetime.Token);
        bool retained=false;
        try
        {
            using var startup=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
            startup.CancelAfter(TimeSpan.FromSeconds(90));
            var offer=await relay.Start((server,ct)=>ThroughService<bool>(approved.Origin,(_,_,_)=>throw new IOException(),
                ct,approved.Route,TimeSpan.FromHours(4),jobRoute:true,protectedOperation:async (transport,protectedToken)=>
                {
                    using var capacity=await ReceptionCapacity.AcquireProvider(approved.Source,false,protectedToken).ConfigureAwait(false);
                    using var reception=CancellationTokenSource.CreateLinkedTokenSource(protectedToken,capacity?.Token??protectedToken);
                    protectedToken=reception.Token;
                    using var http=new StationClient(transport.Client,server.Until,approved.Origin.Scheme=="http");
                    var direct=await http.Prepare(approved.Origin,protectedToken).ConfigureAwait(false);
                    string? extension=direct==null?null:DirectMediaExtension(direct.Content.Headers.ContentType?.MediaType,
                        direct.RequestMessage?.RequestUri??approved.Origin);
                    if(direct!=null && extension==null){direct.Dispose();throw new IOException(I18n.Diagnostic("Unknown media format.", "0addfd9c022a"));}
                    if(direct!=null && approved.Language!=null)
                    {direct.Dispose();throw new IOException(I18n.Diagnostic("This direct stream does not report a separate audio track selection.", "855c515afa6a"));}
                    string mime=extension==null?"application/vnd.apple.mpegurl":TheaterMediaFiles.Mime("stream"+extension);
                    await server.Serve(http,approved.Origin,http.IsDash?"dash":direct==null?"manifest":null,direct,mime,
                        approved.Height,approved.Language,approved.PreferredLanguages.Split(',',StringSplitOptions.RemoveEmptyEntries),
                        approved.PreferAudioDescription,approved.PreferEnhancedSpeech,
                        ()=>transport.HasProtectedPeerTransport && !transport.ExitedUnexpectedly,protectedToken).ConfigureAwait(false);
                    return true;
                }),startup.Token).ConfigureAwait(false);
            if(!Allowed() || !relay.Active)throw new IOException(I18n.Diagnostic("The protected stream release has been terminated.", "aebc0b2e5baa"));
            var capabilities=review.Browse.Page.Devices.FirstOrDefault(device=>device.Id==review.Request.Device)?.Capabilities;
            if(TheaterCapabilities.AcceptsHttp(capabilities,offer.Mime)==false)
                throw new IOException(I18n.Diagnostic("The receiver does not report a suitable stream format.", "e73a6ba3fe7c"));
            bool sent=service.Kind switch
            {
                "dlna"=>await WithDlna(ct=>DlnaRenderer.SendLocalMedia(service,offer.Address,station.Name,offer.Mime,ct),startup.Token).ConfigureAwait(false),
                "cast"=>await WithDlna(ct=>CastRenderer.LocalMedia(service,offer.Address,station.Name,offer.Mime,ct,live:true),startup.Token).ConfigureAwait(false),
                "airplay"=>UseAirPlay2(review)?
                    await StartAirPlayVideo(review,offer.Address,()=>Allowed() && relay.Active,startup.Token).ConfigureAwait(false):
                    await WithDlna(ct=>AirPlayRenderer.LocalMedia(service,AirPlaySession(service),offer.Address,ct),startup.Token).ConfigureAwait(false),
                _=>await WithCinema(service,review.Browse.Route,startup.Token,(client,ct)=>
                    client.SendLocal(review.Request.Device,offer.Address,offer.Mime,ct)).ConfigureAwait(false)
            };
            TheaterRelaySession? old;
            lock(gate)
            {
                startup.Token.ThrowIfCancellationRequested();
                if(!Allowed() || !relay.Active)throw new IOException(I18n.Diagnostic("The protected stream release has been terminated.", "aebc0b2e5baa"));
                theaterRelays.Remove(service.Name,out old);
                theaterRelays[service.Name]=new(review.Request.Device,relay,"protected-stream",offer.Mime,StreamRoute:approved.RouteName);
                retained=true;
            }
            if(old!=null)await old.Relay.DisposeAsync().ConfigureAwait(false);
            return sent;
        }
        finally{if(!retained)await relay.DisposeAsync().ConfigureAwait(false);}
    }
}
