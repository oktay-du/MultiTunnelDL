using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record TheaterDevice(string Id,string Name,string Status,string[]? Actions=null,
    bool AcceptsStation=false,bool AcceptsLibrary=false,string? PlaybackMode=null,bool ActionsReported=false,bool AcceptsLocal=false,
    TheaterReceiverCapabilities? Capabilities=null,bool AirPlay2Control=false,bool AirPlay2Audio=false,bool AirPlayPtp=false,
    string? ControlRevision=null,double? PositionSeconds=null,double? DurationSeconds=null,int? VolumePercent=null,long? AirPlayAudioFormats=null,long? AirPlayBufferedFormats=null);
public sealed record TheaterItem(string Id,string Title,string Kind,string Info);
public sealed record TheaterPage(TheaterDevice[] Devices,TheaterItem[] Items,string Kind,string? Revision=null,string? Connection=null);
public sealed record TheaterAction(string Name,string ServiceUrl,string Device,string Command,string? Source=null,
    string? Station=null,string? Item=null,bool Confirm=false,double? SeekSeconds=null,int? VolumePercent=null,string? ControlRevision=null);
public sealed record TheaterServiceSummary(string Name,string Kind,bool HasCredential,string Connection);
public sealed record TheaterPlaybackRequest(string Name,string Device,string Command,string BrowseRevision,string? Route=null,
    string? Source=null,string? Station=null,string? Item=null,string? Revision=null,bool Confirm=false,string? LocalItem=null,string? Adapter=null,
    string? Receiver=null,string? MediaRevision=null,string? Conversion=null,string? OutputProfile=null,
    int? VideoStream=null,int? AudioStream=null,int? SubtitleStream=null,int MaximumHeight=1080,string? Encoder=null,
    string? StationDelivery=null,string? StreamRoute=null,int StreamHeight=1080,string? StreamLanguage=null,
    double? SeekSeconds=null,int? VolumePercent=null);
public sealed record TheaterPlaybackPreview(string Revision,string Service,string Device,string Command,
    string? Title,string Connection,string MediaPath,string[]? Actions,TheaterReceiverCapabilities? Capabilities=null,
    TheaterMediaPlan? MediaPlan=null);
public sealed record TheaterRelayView(string Service,string Revision,DateTimeOffset Until,bool Active,string Device,
    string? Mode=null,string? Mime=null,string? Encoder=null,string? StreamRoute=null,long? Bytes=null,string? Status=null,
    double? PositionSeconds=null,double? DurationSeconds=null,int? VolumePercent=null);
public sealed record TheaterRelayRevoke(string Service,string Revision,bool Confirm);

public sealed partial class Engine
{
    private sealed record TheaterBrowseEntry(string Profile,Service Service,string? Route,TheaterPage Page,DateTimeOffset Until);
    private sealed record TheaterLocalMedia(string Id,string File,string Title,string Mime,long Bytes,long Modified,IPAddress? Adapter,IPAddress Receiver);
    private sealed record TheaterPlayEntry(TheaterPlaybackRequest Request,TheaterBrowseEntry Browse,TvLine? Station,DateTimeOffset Until,
        TheaterLocalMedia? Media=null,TheaterMediaPlan? Plan=null,TheaterInspectionEntry? Inspection=null,
        TheaterProtectedStation? ProtectedStation=null,string? AirPlayAudioRevision=null,string? AirPlayVideoRevision=null);
    private sealed record TheaterRelaySession(string Device,ITheaterRelay Relay,string Mode,string Mime,string? Encoder=null,string? StreamRoute=null);
    private readonly Dictionary<string,TheaterBrowseEntry> theaterBrowses=[];
    private readonly Dictionary<string,TheaterPlayEntry> theaterPlays=[];
    private readonly Dictionary<string,TheaterRelaySession> theaterRelays=new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string,string> airPlaySessions=new(StringComparer.Ordinal);
    private readonly SemaphoreSlim theaterActions=new(1,1);
    public static bool TheaterKind(string kind)=>kind is "kodi" or "home-assistant" or "jellyfin" or "emby" or "plex" or "dlna" or "cast" or "airplay" or "raop"
        or "sonarr" or "radarr" or "lidarr" or "readarr" or "prowlarr" or "owntone" or "subsonic";
    private static string TheaterConnection(Service service)=>service.Kind is "dlna" or "cast" or "airplay" or "raop" ||
        service.LocalTheater && LocalTheaterTransport.SupportedKind(service.Kind) && LocalTheaterTransport.Address(service.Url,out _)?"Home network":
        Services.Local(Services.Url(service.Url))?"Local":"Protected tunnel";
    public static TheaterServiceSummary[] SavedTheaterServices()
    {
        TvLibrary.Require();
        return Storage.Read().Services.Where(s=>TheaterKind(s.Kind))
            .Select(s=>new TheaterServiceSummary(s.Name,s.Kind,s.Secret!="",TheaterConnection(s))).ToArray();
    }

    private Task<T> WithCinema<T>(Service service,string? route,CancellationToken token,Func<CinemaClient,CancellationToken,Task<T>> run,
        TimeSpan? duration=null,bool stopping=false)
    {
        if(!TheaterKind(service.Kind))throw new FormatException(I18n.Diagnostic("No supported home theater service.", "6cd862ceefe2"));
        if(service.Secret.Any(char.IsControl))throw new FormatException(I18n.Diagnostic("Checking service access.", "2eb79ae13f88"));
        if(service.LocalTheater && LocalTheaterTransport.SupportedKind(service.Kind) && LocalTheaterTransport.Address(service.Url,out var local))
            return WithPrivateCinema(service,local,token,run,duration,stopping);
        var target=Services.Url(service.Url);
        if(!Services.Local(target) && (target.Scheme!="https" || string.IsNullOrEmpty(route) || route==DirectRoute))
            throw new FormatException(I18n.Diagnostic("Select a protected tunnel for this service.", "3615dd9f16c6"));
        if(target.UserInfo!="" || target.Query!="" || target.Fragment!="" || service.Secret.Any(char.IsControl))
            throw new FormatException(I18n.Diagnostic("Checking service address or access.", "20f96696bdde"));
        if(Services.Local(target))
            return ThroughService(target,(http,_,ct)=>run(new CinemaClient(service,http,target),ct),token,timeLimit:duration);
        return ThroughService<T>(target,(_,_,_)=>throw new IOException(),token,route,duration??TimeSpan.FromSeconds(35),jobRoute:true,
            protectedOperation:(t,ct)=>run(new CinemaClient(service,t.Client,target),ct));
    }

    private async Task<T> WithPrivateCinema<T>(Service service,Uri address,CancellationToken token,
        Func<CinemaClient,CancellationToken,Task<T>> run,TimeSpan? duration,bool stopping)
    {
        if(offlineFixture)throw new IOException(I18n.Diagnostic("Home theater services are off in offline mode.", "603685028676"));
        TvLibrary.Require();
        if(!stopping)RequireNetworkAction("https","fetch");
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token,token);
        timeout.CancelAfter(duration??TimeSpan.FromSeconds(35));
        using var client=LocalTheaterTransport.Open(address,service.TheaterBinding);
        return await run(new CinemaClient(service,client,address),timeout.Token).ConfigureAwait(false);
    }

    public async Task<TheaterPage> BrowseTheater(string name,string? route,CancellationToken token)
    {
        TvLibrary.Require();
        string profile=Storage.Root;
        var service=GetService(name);
        if(service.Kind=="airplay"&&AirPlayMirrorBusy(service.Name))
            return RememberTheaterBrowse(profile,service,route,new([new TheaterDevice("airplay",service.Name,"Screen sharing is underway",[],ActionsReported:true)],[],"airplay"));
        var audioPage=service.Kind is "airplay" or "raop"?ActiveAirPlayAudioPage(service):null;
        var page=audioPage??(service.Kind=="dlna"?await WithDlna(ct=>DlnaRenderer.List(service,ct),token).ConfigureAwait(false):
            service.Kind=="cast"?await WithDlna(ct=>CastRenderer.List(service,ct),token).ConfigureAwait(false):
            service.Kind=="airplay"?await WithDlna(ct=>AirPlayRenderer.List(service,AirPlaySession(service),ct,ActiveAirPlayVideo(service)),token).ConfigureAwait(false):
            service.Kind=="raop"?await WithDlna(ct=>RaopLegacyControl.List(service,ct),token).ConfigureAwait(false):
            await WithCinema(service,route,token,(client,ct)=>client.List(ct)).ConfigureAwait(false));
        return RememberTheaterBrowse(profile,service,route,page);
    }
    private TheaterPage RememberTheaterBrowse(string profile,Service service,string? route,TheaterPage page)
    {
        lock(gate)
        {
            TvLibrary.Require(profile);
            if(GetService(service.Name)!=service)throw new FormatException(I18n.Diagnostic("The service has been changed. Please reload.", "67d326cdd1ab"));
            string revision=Guid.NewGuid().ToString("N");
            page=page with{Revision=revision,Connection=TheaterConnection(service)};
            var now=DateTimeOffset.UtcNow;
            foreach(var entry in theaterBrowses.Where(p=>p.Value.Until<now).Select(p=>p.Key).ToArray())theaterBrowses.Remove(entry);
            if(theaterBrowses.Count>=24)theaterBrowses.Remove(theaterBrowses.MinBy(p=>p.Value.Until).Key);
            theaterBrowses[revision]=new(profile,service,route,page,now.AddMinutes(15));
            return page;
        }
    }

    public TheaterPlaybackPreview PreviewTheaterPlayback(TheaterPlaybackRequest request)
    {
        lock(gate)
        {
            var now=DateTimeOffset.UtcNow;
            if(!theaterBrowses.TryGetValue(request.BrowseRevision,out var browse) || browse.Until<=now ||
                browse.Service.Name!=request.Name || request.Route!=browse.Route || GetService(request.Name)!=browse.Service)
                throw new FormatException(I18n.Diagnostic("Please reload the service and target devices.", "896862d5ef4c"));
            TvLibrary.Require(browse.Profile);
            if(browse.Service.Kind=="airplay"&&AirPlayMirrorBusy(browse.Service.Name))
                throw new IOException(I18n.Diagnostic("End the ongoing AirPlay screen sharing first.", "59308cf78ecf"));
            var device=browse.Page.Devices.FirstOrDefault(d=>d.Id==request.Device)??
                throw new FormatException(I18n.Diagnostic("This device is not in the loaded list.", "2731945df22f"));
            if(request.Command is not ("play" or "pause" or "resume" or "stop" or "seek" or "volume") ||
                device.Actions is {} actions && !actions.Contains(request.Command) &&
                    !(request.Command=="stop" && theaterRelays.TryGetValue(request.Name,out var activeRelay) &&
                      activeRelay.Device==device.Id))
                throw new FormatException(I18n.Diagnostic("The apparatus does not report this playback action.", "da6ca54a776f"));
            string? audioRevision=null,videoRevision=null;
            if((browse.Service.Kind is "airplay" or "raop")&&request.Command!="play")
            {
                var active=ActiveAirPlayAudio(browse.Service,device.Id);
                var video=ActiveAirPlayVideo(browse.Service);
                if(active!=null)
                {
                    if(active==null||device.ControlRevision!=active.Revision)
                        throw new FormatException(I18n.Diagnostic("AirPlay audio output has been changed.", "6a1e1ed6f54f"));
                    audioRevision=active.Revision;
                }
                else if(video!=null)
                {
                    if(device.ControlRevision!=video.Revision)throw new FormatException(I18n.Diagnostic("AirPlay playback session has been changed. Device reloaded.", "347d160b6acf"));
                    videoRevision=video.Revision;
                }
                else if(device.ControlRevision!=null)throw new FormatException(I18n.Diagnostic("The AirPlay playback session is over.", "7f60aa8a31c6"));
                else if(browse.Service.Kind=="raop")throw new FormatException(I18n.Diagnostic("Start local RAOP playback first.", "960f58a60334"));
            }
            if(request.Command=="seek")
            {
                if(device.ControlRevision==null||(browse.Service.Kind is "airplay" or "raop")&&audioRevision==null&&videoRevision==null||
                    browse.Service.Kind is not ("airplay" or "raop" or "cast" or "dlna")||
                    request.SeekSeconds is not double position||!double.IsFinite(position)||position<0||position>604800||
                    device.DurationSeconds is not double duration||position>=duration||request.VolumePercent.HasValue)
                    throw new FormatException(I18n.Diagnostic("Select a valid position within the AirPlay audio track.", "df16c687ea97"));
            }
            else if(request.Command=="volume")
            {
                if(device.ControlRevision==null||(browse.Service.Kind is "airplay" or "raop")&&audioRevision==null||
                    browse.Service.Kind is not ("airplay" or "raop" or "cast" or "dlna")||
                    request.VolumePercent is not (>=0 and <=100)||request.SeekSeconds.HasValue)
                    throw new FormatException(I18n.Diagnostic("Select a volume between 0 and 100.", "fa6c0339b6d4"));
            }
            else if(request.SeekSeconds.HasValue||request.VolumePercent.HasValue)
                throw new FormatException(I18n.Diagnostic("The volume or position belongs to the respective device action.", "1483895183d2"));
            string? title=null;
            TvLine? station=null;
            TheaterLocalMedia? media=null;
            TheaterMediaPlan? mediaPlan=null;
            TheaterInspectionEntry? inspection=null;
            TheaterProtectedStation? protectedStation=null;
            string mediaPath="Device control";
            if(request.Command=="seek")mediaPath="Position "+TimeSpan.FromSeconds(request.SeekSeconds!.Value).ToString(@"hh\:mm\:ss");
            if(request.Command=="volume")mediaPath="Volume "+request.VolumePercent+" %";
            if(request.LocalItem==null && (request.MediaRevision!=null || request.Conversion!=null || request.OutputProfile!=null ||
                request.VideoStream.HasValue || request.AudioStream.HasValue || request.SubtitleStream.HasValue || request.Encoder!=null ||
                request.MaximumHeight!=1080))
                throw new FormatException(I18n.Diagnostic("The output profile belongs to a local media file.", "01e608df60d1"));
            if((request.StationDelivery!=null || request.StreamRoute!=null || request.StreamHeight!=1080 || request.StreamLanguage!=null) &&
                (request.Command!="play" || request.LocalItem!=null || request.Source==null || request.Station==null))
                throw new FormatException(I18n.Diagnostic("The stream transfer belongs to a selected transmitter.", "20edd8e1b52a"));
            if(request.Command=="play")
            {
                if(request.LocalItem!=null && request.Source==null && request.Station==null && request.Item==null &&
                    device.AcceptsLocal && browse.Service.Kind is ("dlna" or "cast" or "airplay" or "raop" or "home-assistant" or "kodi"))
                {
                    media=ReviewLocalTheaterMedia(request.LocalItem,request.Adapter,request.Receiver,browse.Service);
                    inspection=TheaterInspection(media,request.MediaRevision);
                    mediaPlan=TheaterMediaPlanning.Plan(browse.Service.Kind,device.Capabilities,inspection?.Inspection.Mime??media.Mime,
                        media.Bytes,inspection?.Inspection,request.Conversion,request.OutputProfile,request.VideoStream,request.AudioStream,
                        request.SubtitleStream,request.MaximumHeight,request.Encoder,device.AirPlay2Audio,device.AirPlayAudioFormats,device.AirPlayBufferedFormats,device.AirPlayPtp);
                    title=media.Title;
                    mediaPath=media.Adapter==null?"Direct photo transfer to the selected private device":
                        mediaPlan.Mode=="direct"?"Local file · Available only on the selected private device":
                        TheaterMediaPlanning.AirPlayAudioMode(mediaPlan.Mode)?mediaPlan.Explanation:
                        "Temporary local media version · only available on the selected private device";
                }
                else if(request.Source!=null && request.Station!=null && request.Item==null && request.LocalItem==null && device.AcceptsStation)
                {
                    var line=TvLibrary.Station(request.Source,request.Station);
                    station=line;
                    title=line.Name;
                    if(request.StationDelivery=="protected")
                    {
                        protectedStation=ReviewProtectedStation(request,browse,line);
                        mediaPath="Protected stream over "+protectedStation.RouteName+" · Transfer to the selected home power device"+
                            (protectedStation.Height>0?$" · up to {protectedStation.Height}p if available":"")+
                            (protectedStation.Language!=null?" · Tone preferred "+protectedStation.Language:"");
                    }
                    else if(request.StationDelivery is not (null or "receiver") || request.StreamRoute!=null ||
                        request.StreamHeight!=1080 || request.StreamLanguage!=null)
                        throw new FormatException(I18n.Diagnostic("Select a valid streaming.", "0ea4a9be79c2"));
                    else if(line.Protocol=="KODI" && browse.Service.Kind=="kodi")mediaPath="Transmitter from the Kodi Library";
                    else
                    {
                        if(!TvLibrary.Public(line.Url,out var uri) || uri.Query!="" || uri.Fragment!="")
                            throw new FormatException(I18n.Diagnostic("This transmitter does not have a public HTTPS address for device transfer.", "2d91b039a53d"));
                        mediaPath="Recipient loads the public media address itself";
                    }
                }
                else if(request.Source==null && request.Station==null && request.Item!=null && request.LocalItem==null && device.AcceptsLibrary)
                {
                    title=browse.Page.Items.FirstOrDefault(i=>i.Id==request.Item)?.Title??
                        throw new FormatException(I18n.Diagnostic("The title is not in the loaded library.", "bbea96e4aece"));
                    mediaPath="Recipient’s library";
                }
                else throw new FormatException(I18n.Diagnostic("Select a suitable transmitter or library title for the device.", "03953c8d46f5"));
            }
            string revision=Guid.NewGuid().ToString("N");
            foreach(var entry in theaterPlays.Where(p=>p.Value.Until<now).Select(p=>p.Key).ToArray())theaterPlays.Remove(entry);
            if(theaterPlays.Count>=48)theaterPlays.Remove(theaterPlays.MinBy(p=>p.Value.Until).Key);
            theaterPlays[revision]=new(request with{Confirm=false,Revision=null},browse,station,now.AddMinutes(2),media,mediaPlan,inspection,
                protectedStation,audioRevision,videoRevision);
            return new(revision,request.Name,device.Name,request.Command,title,browse.Page.Connection??"",mediaPath,device.Actions,
                device.Capabilities,mediaPlan);
        }
    }
    public async Task<bool> SendReviewedTheater(TheaterPlaybackRequest request,CancellationToken token)
    {
        using var operation=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        await theaterActions.WaitAsync(operation.Token).ConfigureAwait(false);
        try{return await SendReviewedTheaterCore(request,operation.Token).ConfigureAwait(false);}
        finally{theaterActions.Release();}
    }
    private async Task<bool> SendReviewedTheaterCore(TheaterPlaybackRequest request,CancellationToken token)
    {
        TheaterPlayEntry reviewed;
        lock(gate)
        {
            if(!request.Confirm || request.Revision==null || !theaterPlays.TryGetValue(request.Revision,out var found) ||
                found.Until<=DateTimeOffset.UtcNow || found.Request!=(request with{Confirm=false,Revision=null}) ||
                GetService(request.Name)!=found.Browse.Service)
                throw new FormatException(I18n.Diagnostic("Re-check and confirm the device action.", "ea21ffb3365d"));
            reviewed=found;
            TvLibrary.Require(reviewed.Browse.Profile);
            if(request.Command=="play" && request.Source!=null && request.Station!=null && reviewed.Station!=null &&
                TvLibrary.Station(request.Source,request.Station)!=reviewed.Station)
                throw new FormatException(I18n.Diagnostic("The sender address has been changed. Please select again.", "1dcfb77adf71"));
            theaterPlays.Remove(request.Revision);
        }
        if(reviewed.Browse.Service.Kind is "airplay" or "raop")
        {
            if(request.Command=="play")
            {
                if(reviewed.Media!=null && reviewed.Plan?.CanPlay!=true)
                    throw new FormatException(I18n.Diagnostic("Please check a suitable media output format again.", "954a8fe3913a"));
                if(reviewed.Media==null)await CloseAirPlayAudio(request.Name).ConfigureAwait(false);
            }
            else if(reviewed.AirPlayAudioRevision!=null||ActiveAirPlayAudio(reviewed.Browse.Service,request.Device)!=null)
            {
                var audio=ActiveAirPlayAudio(reviewed.Browse.Service,request.Device);
                if(audio==null||audio.Revision!=reviewed.AirPlayAudioRevision)
                    throw new FormatException(I18n.Diagnostic("AirPlay audio output has been changed.", "6a1e1ed6f54f"));
                if(request.Command=="stop")
                {
                    await RevokeTheaterRelay(request.Name,request.Device).ConfigureAwait(false);
                    return true;
                }
                return await audio.Command(request.Command,request.SeekSeconds,request.VolumePercent,token).ConfigureAwait(false);
            }
        }
        if(reviewed.Media!=null)
        {
            if(reviewed.Plan?.CanPlay!=true)throw new FormatException(I18n.Diagnostic("Please check a suitable media output format again.", "954a8fe3913a"));
            return await StartLocalTheater(reviewed,token).ConfigureAwait(false);
        }
        if(reviewed.ProtectedStation!=null)return await StartProtectedStation(reviewed,token).ConfigureAwait(false);
        try
        {
            var service=reviewed.Browse.Service;
            bool result;
            if(request.Command=="play" && UseAirPlay2(reviewed) && reviewed.Station is {} station &&
                TvLibrary.Public(station.Url,out var mediaAddress) && mediaAddress.Query=="")
            {
                result=await StartAirPlayVideo(reviewed,mediaAddress,()=>AirPlayVideoAllowed(reviewed),token).ConfigureAwait(false);
            }
            else if(service.Kind=="airplay"&&request.Command!="play"&&
                (reviewed.AirPlayVideoRevision!=null||ActiveAirPlayVideo(service)!=null))
            {
                var video=ActiveAirPlayVideo(service);
                if(video==null||video.Revision!=reviewed.AirPlayVideoRevision)
                    throw new FormatException(I18n.Diagnostic("AirPlay playback session has been changed. Device reloaded.", "347d160b6acf"));
                result=await SendAirPlayVideoCommand(service,video,request.Command,token,request.SeekSeconds).ConfigureAwait(false);
            }
            else
                result=await SendTheater(new(request.Name,service.Url,request.Device,request.Command,
                    request.Source,request.Station,request.Item,true,request.SeekSeconds,request.VolumePercent,
                    request.Command=="play"?null:reviewed.Browse.Page.Devices.FirstOrDefault(device=>device.Id==request.Device)?.ControlRevision),
                    request.Route,token).ConfigureAwait(false);
            if(request.Command=="play")await RevokeTheaterRelay(request.Name,request.Device).ConfigureAwait(false);
            return result;
        }
        finally
        {
            if(request.Command=="stop")await RevokeTheaterRelay(request.Name,request.Device).ConfigureAwait(false);
        }
    }

    private TheaterLocalMedia ReviewLocalTheaterMedia(string id,string? adapter,string? requestedReceiver,Service service)
    {
        RequireNetworkAction("https","offer");
        string file=TheaterMediaFile(id);
        using var input=LocalShareFiles.Open(file,true);
        string mime=TheaterMediaFiles.Mime(input.Name);
        bool photo=service.Kind=="airplay" && TheaterMediaFiles.IsImage(mime);
        IPAddress? address=null;
        if(!photo&&service.TheaterBinding!=null)
        {
            if(!string.IsNullOrWhiteSpace(adapter)&&adapter!=service.TheaterBinding.Adapter)
                throw new FormatException(I18n.Diagnostic("Use the home power adapter stored for the device.", "87519ffc1acc"));
            adapter=service.TheaterBinding.Adapter;
        }
        if(!photo && (!IPAddress.TryParse(adapter,out address) || !TunerConfig.PrivateAddress(address)))
            throw new FormatException(I18n.Diagnostic("Enter the home network adapter’s private IPv4 address.", "d13c01cbf1e6"));
        IPAddress receiver;
        if(service.Kind is "dlna" or "cast" or "airplay" or "raop")
        {
            var target=service.Kind switch
            {
                "dlna"=>DlnaRenderer.ControlUrl(service.Url),
                "cast"=>CastRenderer.Address(service.Url),
                _=>AirPlayRenderer.Address(service.Url)
            };
            receiver=IPAddress.Parse(target.IdnHost);
            if(requestedReceiver!=null && (!IPAddress.TryParse(requestedReceiver,out var provided) || !receiver.Equals(provided)))
                throw new FormatException(I18n.Diagnostic("The recipient IP must correspond to the stored DLNA address.", "268770d4e921"));
        }
        else
        {
            if(service.Kind is not ("home-assistant" or "kodi") || TheaterConnection(service)=="Protected tunnel" ||
                !IPAddress.TryParse(requestedReceiver,out var approved) || !TunerConfig.PrivateAddress(approved))
                throw new FormatException(I18n.Diagnostic("Enter the private IPv4 address of the calling home network device.", "395718f90c43"));
            receiver=approved;
        }
        if(address?.Equals(receiver)==true)throw new FormatException("Adapters and receivers require different addresses.");
        if(service.TheaterBinding!=null)
        {
            var link=LocalTheaterTransport.Link(new Uri(service.Url),service.TheaterBinding)!;
            _=link.Peer(receiver.ToString());
        }
        return new(id,input.Name,Path.GetFileName(input.Name),mime,input.Length,File.GetLastWriteTimeUtc(input.Name).Ticks,address,receiver);
    }
    private async Task<bool> StartLocalTheater(TheaterPlayEntry review,CancellationToken token,AirPlayGroupAnchor? groupAnchor=null)
    {
        if(offlineFixture)throw new IOException(I18n.Diagnostic("Local device transfer is turned off in offline mode.", "2940bb901908"));
        var media=review.Media!;
        var service=review.Browse.Service;
        var plan=review.Plan??throw new FormatException(I18n.Diagnostic("Re-examine the local media edition.", "c8d66d2572a9"));
        TvLibrary.Require(review.Browse.Profile);
        if(ReviewLocalTheaterMedia(media.Id,media.Adapter?.ToString(),media.Receiver.ToString(),service)!=media)
            throw new IOException(I18n.Diagnostic("The local media file has been changed since the preview.", "56c808d6a584"));
        lock(gate)
        {
            if(TheaterInspection(media,review.Request.MediaRevision)!=review.Inspection)
                throw new FormatException(I18n.Diagnostic("The media format check has been changed.", "1fe7524b2c0d"));
        }
        bool Allowed()
        {
            if(LocalUsers.Locked || Storage.Root!=review.Browse.Profile || lifetime.IsCancellationRequested)return false;
            try{return AllowsNetworkAction("https","offer") && GetService(service.Name)==service&&LocalTheaterTransport.BindingAvailable(service);}
            catch(Exception error) when(error is FormatException or IOException or UnauthorizedAccessException){return false;}
        }
        token.ThrowIfCancellationRequested();
        if(service.Kind is "airplay" or "raop")await CloseAirPlayAudio(service.Name).ConfigureAwait(false);
        if(TheaterMediaPlanning.AirPlayAudioMode(plan.Mode))
            return await StartAirPlayAudio(review,Allowed,token,groupAnchor).ConfigureAwait(false);
        if(media.Adapter==null)
        {
            using var input=LocalShareFiles.Open(media.File,true);
            if(input.Length!=media.Bytes || File.GetLastWriteTimeUtc(media.File).Ticks!=media.Modified || !Allowed())
                throw new IOException(I18n.Diagnostic("Photo or AirPlay device has been changed.", "a198c6a95bc0"));
            var image=await Torrent.ReadBounded(input,16*1024*1024,token).ConfigureAwait(false);
            await CloseAirPlayVideo(service.Name).ConfigureAwait(false);
            bool sent=await WithDlna(ct=>AirPlayRenderer.Photo(service,AirPlaySession(service),image,ct),token).ConfigureAwait(false);
            await RevokeTheaterRelay(service.Name,review.Request.Device).ConfigureAwait(false);
            return sent;
        }
        TheaterPreparation? preparation=null;
        MediaMuxer.TheaterPreparedFile? generated=null;
        DlnaMediaRelay? relay=null;
        try
        {
            CancellationToken delivery=token;
            if(plan.Mode!="direct")
            {
                var inspected=review.Inspection??throw new FormatException(I18n.Diagnostic("Check the media traces again.", "a1afb01dce56"));
                var cancellation=CancellationTokenSource.CreateLinkedTokenSource(token);
                var currentPreparation=new TheaterPreparation(new(service.Name,Guid.NewGuid().ToString("N"),media.Title,plan.Mode,plan.Profile,
                    "preparing",0,plan.EstimatedBytes,plan.Encoder,DateTimeOffset.UtcNow),cancellation);
                preparation=currentPreparation;
                lock(gate)theaterPreparations[service.Name]=currentPreparation;
                delivery=cancellation.Token;
                generated=await MediaMuxer.PrepareTheaterFile(inspected.Ffmpeg,media.File,inspected.Inspection,plan,inspected.Sample,
                    inspected.Modified,Allowed,(stage,bytes,encoder)=>
                    {
                        lock(gate)
                            if(theaterPreparations.GetValueOrDefault(service.Name)==currentPreparation && currentPreparation.View.Stage!="cancelling")
                                currentPreparation.View=currentPreparation.View with{Stage=stage,Bytes=bytes,Encoder=encoder};
                    },delivery).ConfigureAwait(false);
                lock(gate)if(currentPreparation.View.Stage!="cancelling")currentPreparation.View=currentPreparation.View with{Stage="sending",Bytes=generated.Bytes};
            }
            delivery.ThrowIfCancellationRequested();
            string mime=generated?.Mime??plan.OutputMime;
            var openedRelay=new DlnaMediaRelay(generated?.File??media.File,generated?.Bytes??media.Bytes,generated?.Modified??media.Modified,
                media.Adapter!,media.Receiver,mime,Allowed,lifetime.Token,deleteOnClose:generated!=null);
            relay=openedRelay;
            bool sent=service.Kind switch
            {
                "dlna"=>await WithDlna(ct=>DlnaRenderer.SendLocalMedia(service,openedRelay.Address,media.Title,mime,ct),delivery).ConfigureAwait(false),
                "cast"=>await WithDlna(ct=>CastRenderer.LocalMedia(service,openedRelay.Address,media.Title,mime,ct),delivery).ConfigureAwait(false),
                "airplay"=>UseAirPlay2(review)?
                    await StartAirPlayVideo(review,openedRelay.Address,()=>Allowed() && openedRelay.Active,delivery).ConfigureAwait(false):
                    await WithDlna(ct=>AirPlayRenderer.LocalMedia(service,AirPlaySession(service),openedRelay.Address,ct),delivery).ConfigureAwait(false),
                _=>await WithCinema(service,review.Browse.Route,delivery,(client,ct)=>
                    client.SendLocal(review.Request.Device,openedRelay.Address,mime,ct)).ConfigureAwait(false)
            };
            TheaterRelaySession? old;
            lock(gate)
            {
                delivery.ThrowIfCancellationRequested();
                if(!Allowed() || !openedRelay.Active)throw new IOException(I18n.Diagnostic("Local device release has been terminated.", "919c49c544e6"));
                theaterRelays.Remove(service.Name,out old);
                theaterRelays[service.Name]=new(review.Request.Device,openedRelay,plan.Mode,mime,generated?.Encoder);
            }
            if(old!=null)await old.Relay.DisposeAsync().ConfigureAwait(false);
            return sent;
        }
        catch
        {
            if(relay!=null)await relay.DisposeAsync().ConfigureAwait(false);
            else if(generated!=null)
                try{File.Delete(generated.File);}
                catch(Exception error) when(error is IOException or UnauthorizedAccessException){}
            throw;
        }
        finally
        {
            if(preparation!=null)
            {
                Task? cancelling;
                lock(gate)
                {
                    if(theaterPreparations.GetValueOrDefault(service.Name)==preparation)theaterPreparations.Remove(service.Name);
                    cancelling=preparation.Stopping;
                }
                if(cancelling!=null)await cancelling.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                preparation.Cancellation.Dispose();
            }
        }
    }
    private async Task RevokeTheaterRelay(string name,string device)
    {
        TheaterRelaySession? session=null;
        lock(gate)
            if(theaterRelays.TryGetValue(name,out var current) && current.Device==device)
                theaterRelays.Remove(name,out session);
        if(session!=null)await session.Relay.DisposeAsync().ConfigureAwait(false);
    }
    public TheaterRelayView[] TheaterRelays()
    {
        TvLibrary.Require();
        lock(gate)return theaterRelays.Select(pair=>new TheaterRelayView(pair.Key,pair.Value.Relay.Revision,
            pair.Value.Relay.Until,pair.Value.Relay.Active,pair.Value.Device,pair.Value.Mode,pair.Value.Mime,pair.Value.Encoder,
            pair.Value.StreamRoute,pair.Value.Relay switch{ProtectedTheaterRelay stream=>stream.Bytes,AirPlayAudioSession audio=>audio.Bytes,_=>null},
            pair.Value.Relay switch{ProtectedTheaterRelay stream=>stream.Status,AirPlayAudioSession audio=>audio.Status,_=>null},
            (pair.Value.Relay as AirPlayAudioSession)?.PositionSeconds,(pair.Value.Relay as AirPlayAudioSession)?.DurationSeconds,
            (pair.Value.Relay as AirPlayAudioSession)?.VolumePercent)).ToArray();
    }
    public async Task<bool> RevokeTheaterRelay(TheaterRelayRevoke request,CancellationToken token)
    {
        TvLibrary.Require();
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the termination of local media release.", "fe55ba956737"));
        await theaterActions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ITheaterRelay relay;
            lock(gate)
            {
                TvLibrary.Require();
                if(!theaterRelays.TryGetValue(request.Service,out var current) || current.Relay.Revision!=request.Revision)
                    throw new FormatException(I18n.Diagnostic("The local media release has already been changed.", "9eaa6ae580c8"));
                relay=current.Relay;
                theaterRelays.Remove(request.Service);
            }
            await relay.DisposeAsync().ConfigureAwait(false);
            return true;
        }
        finally{theaterActions.Release();}
    }
    private async Task FinishTheaterRelays()
    {
        await theaterActions.WaitAsync().ConfigureAwait(false);
        try
        {
            await FinishAirPlayMirrorSend().ConfigureAwait(false);
            ITheaterRelay[] relays;
            lock(gate)
            {
                relays=theaterRelays.Values.Select(x=>x.Relay).ToArray();theaterRelays.Clear();
                theaterBrowses.Clear();theaterPlays.Clear();theaterServerPlays.Clear();airPlaySessions.Clear();arrBrowses.Clear();
                theaterInspections.Clear();
                tvRepositories.Clear();remoteTvPayload=null;
                serviceReviewTickets.Clear();
            }
            foreach(var relay in relays)await relay.DisposeAsync().ConfigureAwait(false);
            await FinishAirPlayVideoSessions().ConfigureAwait(false);
        }
        finally{theaterActions.Release();}
    }

    public Task<bool> SendTheater(TheaterAction input,string? route,CancellationToken token)
    {
        if(!input.Confirm)throw new FormatException(I18n.Diagnostic("First confirm the reproduction on the target device.", "12bb11d79a36"));
        var service=GetService(input.Name);
        if(service.Kind=="airplay"&&AirPlayMirrorBusy(service.Name))throw new IOException(I18n.Diagnostic("End the ongoing AirPlay screen sharing first.", "59308cf78ecf"));
        if(service.Url!=input.ServiceUrl)throw new FormatException(I18n.Diagnostic("The service address has changed. Select device again.", "a92b8b979334"));
        TvLine? station=input.Command=="play" && input.Source!=null && input.Station!=null?
            TvLibrary.Station(input.Source,input.Station):null;
        bool stop=input.Command=="stop";
        if(service.Kind=="dlna")return WithDlna(ct=>DlnaRenderer.Send(service,input,station,ct),token,stop);
        if(service.Kind=="cast")return WithDlna(ct=>CastRenderer.Send(service,input,station,ct),token,stop);
        if(service.Kind=="airplay")return WithDlna(ct=>AirPlayRenderer.Send(service,AirPlaySession(service),input,station,ct),token,stop);
        if(service.Kind=="raop")throw new FormatException(I18n.Diagnostic("Control the local RAOP playback via the device and media preview.", "eb809e13ceb8"));
        return WithCinema(service,route,token,(client,ct)=>client.Send(input,station,ct),stopping:stop);
    }

    private async Task<T> WithDlna<T>(Func<CancellationToken,Task<T>> action,CancellationToken token,bool stopping=false)
    {
        if(offlineFixture)throw new IOException(I18n.Diagnostic("Home network devices are turned off in offline mode.", "f48e26f46b8d"));
        TvLibrary.Require();
        if(!stopping)RequireNetworkAction("https","fetch");
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token,token);
        timeout.CancelAfter(TimeSpan.FromSeconds(35));
        return await action(timeout.Token).ConfigureAwait(false);
    }
    public Task<CastCertificateReview> ReviewCastCertificate(string address,CancellationToken token,LocalTheaterBinding? binding=null)=>
        WithDlna(ct=>CastRenderer.Certificate(CastRenderer.Address(address),ct,binding),token);
    private string AirPlaySession(Service service)
    {
        lock(gate)
        {
            var key=service.Name+"\n"+service.Url;
            if(!airPlaySessions.TryGetValue(key,out var session))
            {
                if(airPlaySessions.Count>=128)airPlaySessions.Remove(airPlaySessions.Keys.First());
                airPlaySessions[key]=session=Guid.NewGuid().ToString("D");
            }
            return session;
        }
    }

    private sealed partial class CinemaClient(Service service,HttpClient http,Uri root)
    {
        private string Kind=>service.Kind;
        private static JsonElement Field(JsonElement el,string key)=>el.ValueKind==JsonValueKind.Object &&
            el.TryGetProperty(key,out var value)?value:default;
        private static string Text(JsonElement el,string key)=>TvLibrary.Title(Field(el,key).ToString(),192);
        private static IEnumerable<JsonElement> Rows(JsonElement el)=>el.ValueKind==JsonValueKind.Array?
            el.EnumerateArray().Take(5000):[];
        private static string Id(string key)
        {
            if(key.Length is <1 or >192 || !key.All(c=>char.IsAsciiLetterOrDigit(c)||c is '-' or '_' or '.')
                || key is "." or "..")throw new FormatException(I18n.Diagnostic("Invalid media device identifier.", "861c0536be03"));
            return key;
        }
        private void Authenticate(HttpRequestMessage request)
        {
            string secret=service.Secret;
            if(secret!="")
            {
                switch(Kind)
                {
                    case "kodi" or "owntone":
                        request.Headers.Authorization=new AuthenticationHeaderValue("Basic",
                            Convert.ToBase64String(Encoding.UTF8.GetBytes(service.User+":"+secret)));break;
                    case "home-assistant":request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",secret);break;
                    case "plex":
                        request.Headers.Add("X-Plex-Token",secret);
                        request.Headers.Add("X-Plex-Client-Identifier","MultiTunnelDL");break;
                    case "emby" or "jellyfin":request.Headers.Add("X-Emby-Token",secret);break;
                    case "subsonic":break; // The REST protocol has its own typed authentication parameters.
                    default:request.Headers.Add("X-Api-Key",secret);break;
                }
            }
            ApplyCinemaReportHeaders(request);
        }
        private async Task<JsonElement> Request(string path,CancellationToken token,object? body=null,bool post=false,HttpMethod? method=null)
        {
            var uri=Services.Child(root,path);
            if(uri.Authority!=root.Authority || uri.Scheme!=root.Scheme)throw new FormatException(I18n.Diagnostic("Service address invalid.", "f58f172f4d74"));
            using var request=new HttpRequestMessage(method??(post||body!=null?HttpMethod.Post:HttpMethod.Get),uri);
            request.Options.Set(Transport.NoRedirect,true);
            request.Headers.Accept.Add(new("application/json"));
            Authenticate(request);
            if(body!=null)request.Content=new StringContent(JsonSerializer.Serialize(body),Encoding.UTF8,"application/json");
            using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
            if(!response.IsSuccessStatusCode)throw new IOException($"{I18n.Diagnostic("Home cinema service responds with HTTP", "7c0318a4b307")} {(int)response.StatusCode}.");
            if(response.StatusCode==System.Net.HttpStatusCode.NoContent || response.Content.Headers.ContentLength==0)return default;
            await using var stream=await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            var data=await Torrent.ReadBounded(stream,8*1024*1024,token).ConfigureAwait(false);
            if(data.Length==0)return default;
            using var document=JsonDocument.Parse(data);
            if(Kind!="kodi")return document.RootElement.Clone();
            if(Field(document.RootElement,"error").ValueKind!=JsonValueKind.Undefined)throw new IOException(I18n.Diagnostic("Kodi has rejected the order.", "1fc8bee597ac"));
            return Field(document.RootElement,"result").Clone();
        }
        private Task<JsonElement> Rpc(string method,object parameters,CancellationToken token)=>
            Request("jsonrpc",token,new{jsonrpc="2.0",id=1,method,@params=parameters});
        private async Task<Uri> LibraryMediaAddress(TheaterItem item,BroadcastSink sink,CancellationToken token,string audioFormat="raw",int audioBitrate=0,int startPositionMs=0)
        {
            if(Kind=="subsonic")
            {
                var selected=await SubsonicPlaybackAddress(item,audioFormat,audioBitrate,startPositionMs,token).ConfigureAwait(false);
                sink.SetPresentationOffset(selected.OffsetMs);return selected.Address;
            }
            string id=Id(item.Id);
            if(Kind is "jellyfin" or "emby")
            {
                string group=item.Kind.Equals("Audio",StringComparison.OrdinalIgnoreCase)?"Audio":"Videos";
                string path=group+"/"+id+"/stream?Static=true";
                if(cinemaPlaybackSession!=null)
                    path+="&PlaySessionId="+Uri.EscapeDataString(cinemaPlaybackSession)+"&UserId="+Uri.EscapeDataString(Id(service.User));
                return Services.Child(root,path);
            }
            if(Kind=="plex")
            {
                var response=Field(await Request("library/metadata/"+id,token).ConfigureAwait(false),"MediaContainer");
                var metadata=Rows(Field(response,"Metadata")).FirstOrDefault();
                string? key=null;
                foreach(var media in Rows(Field(metadata,"Media")).Take(12))
                {
                    var parts=Rows(Field(media,"Part")).Take(2).ToArray();
                    if(parts.Length!=1)continue;
                    var value=Field(parts[0],"key");
                    if(value.ValueKind!=JsonValueKind.String)continue;
                    var candidate=value.GetString();
                    if(candidate!=null && candidate.StartsWith("/library/parts/",StringComparison.Ordinal) &&
                        candidate.Length<=1024 && !candidate.Contains('\\') && !candidate.Contains('?') && !candidate.Contains('#') &&
                        !candidate.Any(char.IsControl) && candidate.Split('/').Skip(1).All(segment=>segment.Length>0 &&
                            Uri.UnescapeDataString(segment) is not ("." or "..") &&
                            !Uri.UnescapeDataString(segment).Contains('/') && !Uri.UnescapeDataString(segment).Contains('\\')))
                    {key=candidate;break;}
                }
                if(key==null)throw new IOException(I18n.Diagnostic("The Plex server did not report a single directly playable media version.", "0eaa5caea85b"));
                return Services.Child(root,key.TrimStart('/'));
            }
            throw new FormatException(I18n.Diagnostic("This home theater service does not report a directly playable library.", "c360805693d2"));
        }
        private sealed class MediaHandler(CinemaClient owner,HttpClient transport,Uri address):HttpMessageHandler
        {
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
            {
                if(request.Method!=HttpMethod.Get || request.RequestUri!=address)
                    throw new IOException(I18n.Diagnostic("The media address of the server has been changed.", "2b89087d8d8c"));
                using var outbound=new HttpRequestMessage(HttpMethod.Get,address);
                outbound.Options.Set(Transport.NoRedirect,true);outbound.Options.Set(Transport.BuiltinDownload,true);
                if(request.Headers.Range!=null)outbound.Headers.Range=request.Headers.Range;
                if(request.Headers.IfRange!=null)outbound.Headers.IfRange=request.Headers.IfRange;
                foreach(var encoding in request.Headers.AcceptEncoding)outbound.Headers.AcceptEncoding.Add(encoding);
                owner.Authenticate(outbound);
                var reply=await transport.SendAsync(outbound,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
                if((int)reply.StatusCode is 301 or 302 or 303 or 307 or 308)
                {
                    reply.Dispose();throw new IOException(I18n.Diagnostic("The media server refers to another address.", "18a5d3c49a65"));
                }
                return reply;
            }
        }
        internal async Task<bool> PlayLibrary(TheaterItem item,BroadcastSink sink,Action validate,CancellationToken token,string audioFormat="raw",int audioBitrate=0,
            int startPositionMs=0)
        {
            validate();
            var address=await LibraryMediaAddress(item,sink,token,audioFormat,audioBitrate,startPositionMs).ConfigureAwait(false);
            if(address.Authority!=root.Authority || address.Scheme!=root.Scheme || address.UserInfo!="" || address.Fragment!="")
                throw new FormatException(I18n.Diagnostic("The media address does not belong to the selected server.", "ea3f9d00f3af"));
            using var client=new HttpClient(new MediaHandler(this,http,address)){Timeout=Timeout.InfiniteTimeSpan};
            using var seekable=await ProtectedMediaStream.Open(client,address,validate,token).ConfigureAwait(false);
            if(seekable!=null)
            {
                sink.Ready(seekable);
                await seekable.Completion.WaitAsync(token).ConfigureAwait(false);
                return true;
            }
            validate();
            using var response=await client.GetAsync(address,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            string type=response.Content.Headers.ContentType?.MediaType??"";
            if(!type.StartsWith("video/",StringComparison.OrdinalIgnoreCase) &&
                !type.StartsWith("audio/",StringComparison.OrdinalIgnoreCase) &&
                !type.Equals("application/ogg",StringComparison.OrdinalIgnoreCase)&&!type.Equals("application/octet-stream",StringComparison.OrdinalIgnoreCase))
                throw new IOException(I18n.Diagnostic("The server does not provide a direct audio or video version.", "fbdfb6242cbf"));
            sink.Ready(false);
            await using var input=await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            long nextCheck=Environment.TickCount64+2000;
            await IcyStream.Copy(input,0,bytes=>{
                if(Environment.TickCount64>=nextCheck){validate();nextCheck=Environment.TickCount64+2000;}
                return sink.Video.WriteAsync(bytes,token);
            },null,token).ConfigureAwait(false);
            return true;
        }

        internal async Task<TheaterPage> List(CancellationToken ct)
        {
            if(Kind=="subsonic")
            {
                var view=await SubsonicRead(new(service.Name,View:"random"),ct).ConfigureAwait(false);
                return SubsonicTheaterPage(view);
            }
            if(Kind=="owntone")
            {
                var view=await OwnToneRead("",null,0,ct).ConfigureAwait(false);
                return new(view.Outputs.Select(output=>new TheaterDevice(output.Id,output.Name,output.Selected?"Active":"Off",
                    [],PlaybackMode:"OwnTone Multiroom",ActionsReported:true)).ToArray(),
                    view.Library.Select(item=>new TheaterItem(item.Uri,item.Title,item.Kind,item.Artist??"")).ToArray(),Kind);
            }
            var items=new List<TheaterItem>();
            var devices=new List<TheaterDevice>();
            if(Kind=="home-assistant")
            {
                var data=await Request("api/states",ct);
                foreach(var el in Rows(data))
                {
                    var id=Text(el,"entity_id");
                    if(!id.StartsWith("media_player.",StringComparison.Ordinal) || Text(el,"state") is "unavailable" or "unknown")continue;
                    var attributes=Field(el,"attributes");
                    var label=Text(attributes,"friendly_name");
                    var supported=Field(attributes,"supported_features");
                    bool reported=supported.ValueKind==JsonValueKind.Number && supported.TryGetUInt64(out _);
                    ulong mask=reported?supported.GetUInt64():0;
                    bool canPlay=!reported || (mask&512)!=0;
                    var actions=new List<string>();
                    if(canPlay)actions.Add("play");
                    if(!reported || (mask&1)!=0)actions.Add("pause");
                    if(!reported || (mask&16384)!=0)actions.Add("resume");
                    if(!reported || (mask&4096)!=0)actions.Add("stop");
                    var features=new List<string>();
                    if(reported)
                    {
                        foreach(var (flag,title) in new (ulong,string)[]{(2,"Zeitposition"),(4,"Volume"),(8,"Silent"),
                            (131072,"Medienbibliothek"),(524288,"Group"),(1048576,"Queue")})
                            if((mask&flag)!=0)features.Add(title);
                    }
                    string currentType=Text(attributes,"media_content_type");
                    if(currentType!="")features.Add("Current Media Type: "+currentType);
                    devices.Add(new(id,label.Length==0?id:label,Text(el,"state"),actions.ToArray(),
                        AcceptsStation:canPlay,PlaybackMode:"Stream transfer",ActionsReported:reported,
                        AcceptsLocal:canPlay && TheaterConnection(service)!="Protected tunnel",
                        Capabilities:TheaterCapabilities.Unknown("Home Assistant media_player",Text(attributes,"device_class"),
                            "The integration reports actions, but not a complete codec list.",features:features.ToArray())));
                }
            }
            else if(Kind=="kodi")
            {
                var result=await Rpc("Application.GetProperties",new{properties=new[]{"name","muted","volume"}},ct);
                devices.Add(new("kodi",service.Name,Text(result,"volume")+" %",["play","pause","resume","stop"],
                    AcceptsStation:true,AcceptsLibrary:true,PlaybackMode:"Transmitter or Kodi Library",
                    AcceptsLocal:TheaterConnection(service)!="Protected tunnel",
                    Capabilities:TheaterCapabilities.Unknown("Kodi JSON-RPC",Text(result,"name"),
                        "A codec list is not reported via this device query.",mediaTypes:["audio","video"])));
                foreach(var (action,field,id,type) in new[]{("VideoLibrary.GetMovies","movies","movieid","Film"),
                    ("VideoLibrary.GetEpisodes","episodes","episodeid","Episode")})
                {
                    var page=await Rpc(action,new{limits=new{start=0,end=300},properties=new[]{"title","year"}},ct);
                    foreach(var entry in Rows(Field(page,field)))items.Add(new(id+"."+Text(entry,id),Text(entry,"label"),type,Text(entry,"year")));
                }
            }
            else if(Kind is "emby" or "jellyfin")
            {
                foreach(var item in Rows(await Request("Sessions",ct)))
                    if(Field(item,"SupportsRemoteControl").ValueKind==JsonValueKind.True)
                        devices.Add(new(Text(item,"Id"),Text(item,"DeviceName"),Text(item,"Client"),["play","pause","resume","stop"],
                            AcceptsLibrary:true,PlaybackMode:"Serverbibliothek",
                            Capabilities:TheaterCapabilities.Unknown(Kind,Text(item,"Client"),"The server decides on the media output.",
                                mediaTypes:Rows(Field(item,"PlayableMediaTypes")).Select(value=>TvLibrary.Title(value.ToString(),40))
                                    .Where(value=>value!="").Distinct(StringComparer.Ordinal).Take(20).ToArray(),
                                features:Rows(Field(item,"SupportedCommands")).Select(value=>TvLibrary.Title(value.ToString(),70))
                                    .Where(value=>value!="").Distinct(StringComparer.Ordinal).Take(64).ToArray())));
                string path=string.IsNullOrWhiteSpace(service.User)?"Items":"Users/"+Id(service.User)+"/Items";
                var media=await Request(path+"?Recursive=true&IncludeItemTypes=Movie,Episode,Audio&SortBy=DateCreated&SortOrder=Descending&Limit=300",ct);
                foreach(var entry in Rows(Field(media,"Items")))
                    items.Add(new(Text(entry,"Id"),Text(entry,"Name"),Text(entry,"Type"),Text(entry,"SeriesName")+" "+Text(entry,"ProductionYear")));
            }
            else if(Kind=="plex")
            {
                var plex=Field(await Request("library/recentlyAdded?X-Plex-Container-Start=0&X-Plex-Container-Size=300",ct),"MediaContainer");
                foreach(var entry in Rows(Field(plex,"Metadata")))
                    items.Add(new(Text(entry,"ratingKey"),Text(entry,"title"),Text(entry,"type"),Text(entry,"grandparentTitle")+" "+Text(entry,"year")));
            }
            else if(Kind=="prowlarr")
            {
                foreach(var entry in Rows(await Request("api/v1/indexer",ct)))
                    items.Add(new(Text(entry,"id"),Text(entry,"name"),Text(entry,"protocol"),
                        Field(entry,"enable").ValueKind==JsonValueKind.True?"Active":"Deactivated"));
            }
            else
            {
                string version=Kind is "radarr" or "sonarr"?"v3":"v1";
                string iso(DateTimeOffset when)=>Uri.EscapeDataString(when.UtcDateTime.ToString("O",CultureInfo.InvariantCulture));
                var start=DateTimeOffset.UtcNow.Date;
                var data=await Request($"api/{version}/calendar?start={iso(new DateTimeOffset(start))}&end={iso(new DateTimeOffset(start.AddDays(14)))}&includeSeries=true&includeArtist=true",ct);
                foreach(var entry in Rows(data))
                {
                    string title=Text(entry,"title");
                    var series=Text(Field(entry,"series"),"title");
                    var artist=Text(Field(entry,"artist"),"artistName");
                    if(series!="")title=series+" · "+title;
                    if(artist!="")title=artist+" · "+title;
                    var date=new[]{"airDateUtc","releaseDate","digitalRelease","physicalRelease","inCinemas","airDate"}
                        .Select(key=>Text(entry,key)).FirstOrDefault(v=>v.Length>0);
                    if(DateTimeOffset.TryParse(date,CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out var stamp))
                        date=stamp.LocalDateTime.ToString("g");
                    items.Add(new(Text(entry,"id"),title,Kind,date??""));
                }
            }
            return new(devices.ToArray(),items.ToArray(),Kind);
        }

        private static string PublicStream(TvLine line)
        {
            if(!TvLibrary.Public(line.Url,out var uri) || uri.Query!="" || uri.Fragment!="")
                throw new FormatException(I18n.Diagnostic("For device transfer, only use public HTTPS streams without URL parameters.", "f755b32ca1da"));
            return uri.AbsoluteUri;
        }
        internal async Task<bool> SendLocal(string device,Uri media,string mime,CancellationToken ct)
        {
            if(!LocalTheaterTransport.Address(media.AbsoluteUri,out _) ||
                !media.AbsolutePath.StartsWith("/media/",StringComparison.Ordinal))
                throw new FormatException(I18n.Diagnostic("Invalid local media address.", "d48c574d21de"));
            string target=Id(device);
            if(Kind=="home-assistant" && target.StartsWith("media_player.",StringComparison.Ordinal))
                await Request("api/services/media_player/play_media",ct,new{entity_id=target,media_content_id=media.AbsoluteUri,
                    media_content_type=mime.StartsWith("audio/",StringComparison.Ordinal)?"music":"video"}).ConfigureAwait(false);
            else if(Kind=="kodi" && target=="kodi")await Rpc("Player.Open",new{item=new{file=media.AbsoluteUri}},ct).ConfigureAwait(false);
            else throw new FormatException(I18n.Diagnostic("This service does not support local media delivery.", "daca98ae5185"));
            return true;
        }
        internal async Task<bool> Send(TheaterAction input,TvLine? station,CancellationToken ct)
        {
            var target=Id(input.Device);
            if(input.Command is not ("play" or "pause" or "resume" or "stop"))throw new FormatException(I18n.Diagnostic("Unknown playback action.", "4247dee667e5"));
            bool start=input.Command=="play";
            if(Kind=="home-assistant")
            {
                if(!target.StartsWith("media_player.",StringComparison.Ordinal))throw new FormatException("No media target selected.");
                if(start)
                {
                    if(station==null)throw new FormatException(I18n.Diagnostic("Select a station for AirPlay or Cast.", "86b6dab9460f"));
                    await Request("api/services/media_player/play_media",ct,new{entity_id=target,media_content_id=PublicStream(station),
                        media_content_type=station.Radio?"music":"video"});
                }
                else await Request("api/services/media_player/media_"+(input.Command=="resume"?"play":input.Command),ct,new{entity_id=target});
            }
            else if(Kind=="kodi" && target=="kodi")
            {
                if(!start)
                {
                    var active=Rows(await Rpc("Player.GetActivePlayers",new{},ct)).FirstOrDefault(x=>Text(x,"type") is "video" or "audio");
                    if(!Field(active,"playerid").TryGetInt32(out var playerid))throw new FormatException(I18n.Diagnostic("No active player in Kodi.", "2f54c72ccbbf"));
                    if(input.Command=="stop")await Rpc("Player.Stop",new{playerid},ct);
                    else await Rpc("Player.PlayPause",new{playerid,play=input.Command=="resume"},ct);
                }
                else if(station is {Protocol:"KODI"})
                {
                    var channels=await Rpc("PVR.GetChannels",new{channelgroupid=station.Radio?"allradio":"alltv"},ct);
                    var matches=Rows(Field(channels,"channels")).Where(x=>Text(x,"label").Equals(station.Name,StringComparison.OrdinalIgnoreCase)).ToArray();
                    if(matches.Length!=1 || !Field(matches[0],"channelid").TryGetInt32(out var channelid))
                        throw new FormatException(I18n.Diagnostic("The transmitter could not be clearly assigned in Kodi.", "f471fb1b8e29"));
                    await Rpc("Player.Open",new{item=new{channelid}},ct);
                }
                else if(station!=null)await Rpc("Player.Open",new{item=new{file=PublicStream(station)}},ct);
                else
                {
                    var value=Id(input.Item??"").Split('.');
                    if(value.Length!=2 || value[0] is not ("movieid" or "episodeid") || !int.TryParse(value[1],out int id) || id<0)
                        throw new FormatException(I18n.Diagnostic("Choose film or episode.", "195c37c563e3"));
                    await Rpc("Player.Open",new{item=new Dictionary<string,int>{{value[0],id}}},ct);
                }
            }
            else if(Kind is "jellyfin" or "emby")
            {
                string action=input.Command switch{"stop"=>"Stop","resume"=>"Unpause",_=>"Pause"};
                if(start && station!=null)throw new FormatException(I18n.Diagnostic("Please select a title from the server library here.", "4508fb228e19"));
                string command=start?"?PlayCommand=PlayNow&ItemIds="+Id(input.Item??""):"/"+action;
                await Request($"Sessions/{target}/Playing"+command,ct,post:true);
            }
            else throw new FormatException(I18n.Diagnostic("This service only supports the overview.", "fbd61c6f10ad"));
            return true;
        }
    }
}
