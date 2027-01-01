namespace MultiTunnelDL.Core;

public sealed record DesktopBroadcastRequest(string Source,string Station,string Route,string? Track=null,
    string? SecondSource=null,string? SecondStation=null,string? SecondRoute=null,string? SecondTrack=null,
    int Height=720,string? Revision=null,bool Confirm=false,bool? HlsSubtitles=null,string? HlsSubtitleLanguage=null,
    bool? SecondHlsSubtitles=null,string? SecondHlsSubtitleLanguage=null,string? AudioName=null,bool RequireAudioDescription=false,
    string? SecondAudioName=null,bool SecondRequireAudioDescription=false);
public sealed record DesktopBroadcastSlot(string Source,string Station,string Title,string Route,string Connection,string? Track,bool Radio,
    bool? HlsSubtitles=null,string? HlsSubtitleLanguage=null,string? AudioName=null,bool RequireAudioDescription=false);
public sealed record DesktopBroadcastReview(DesktopBroadcastSlot[] Slots,int Height,string Revision);
internal sealed record DesktopBroadcastLaunch(string Profile,DesktopBroadcastRequest Request);

public sealed partial class Engine
{
    internal event Action<DesktopBroadcastLaunch>? DesktopBroadcastRequested;

    private static DesktopBroadcastReview ReviewDesktopBroadcast(State state,DesktopBroadcastRequest request)
    {
        TvLibrary.Require();
        if(request.Height is <0 or >4320)
            throw new FormatException(I18n.Diagnostic("Select maximum image height between 0 and 4320.", "fe669cecfe7f"));
        bool multiple=request.SecondSource!=null || request.SecondStation!=null || request.SecondRoute!=null || request.SecondTrack!=null ||
            request.SecondHlsSubtitles.HasValue || request.SecondHlsSubtitleLanguage!=null || request.SecondAudioName!=null ||
            request.SecondRequireAudioDescription;
        if(multiple && (request.SecondSource==null || request.SecondStation==null || request.SecondRoute==null))
            throw new FormatException(I18n.Diagnostic("For the second transmitter, specify source, transmitter and connection.", "dadb023600d8"));
        var slots=new List<DesktopBroadcastSlot>();
        var stamps=new List<object>();
        var devices=new HashSet<string>(StringComparer.Ordinal);
        var stationIds=new HashSet<string>(StringComparer.Ordinal);
        Add(request.Source,request.Station,request.Route,request.Track,request.HlsSubtitles,request.HlsSubtitleLanguage,
            request.AudioName,request.RequireAudioDescription);
        if(multiple)Add(request.SecondSource!,request.SecondStation!,request.SecondRoute!,request.SecondTrack,
            request.SecondHlsSubtitles,request.SecondHlsSubtitleLanguage,request.SecondAudioName,request.SecondRequireAudioDescription);
        string revision=BroadcastRevision(new{Profile=Storage.Root,request.Height,Slots=slots,Stamps=stamps});
        return new(slots.ToArray(),request.Height,revision);

        void Add(string source,string station,string route,string? requested,bool? captions,string? captionLanguage,
            string? namedAudio,bool requireDescription)
        {
            if(string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(station) || string.IsNullOrWhiteSpace(route) ||
                !stationIds.Add(station))
                throw new FormatException(I18n.Diagnostic("Select a unique source and a transmitter with a suitable connection.", "720bfa89e51e"));
            var line=TvLibrary.Station(source,station);
            if(multiple && line.Radio)throw new FormatException(I18n.Diagnostic("Select two television stations for the multiple view.", "7f7f0c9e1f2b"));
            string connection;string stamp;
            string? track=Hls.AudioLanguage(requested);
            string? audioName=Hls.AudioName(namedAudio);
            string code=TvLibrary.Code(captionLanguage);
            if(!string.IsNullOrWhiteSpace(captionLanguage) && code=="" || captions==false && code!="")
                throw new FormatException(I18n.Diagnostic("Turn on live HLS subtitles and select a valid language.", "75df0d92fefa"));
            if(code!="")captions=true;
            if(route==TunerConfig.Route)
            {
                if(track!=null || audioName!=null || requireDescription)throw new FormatException(I18n.Diagnostic("Select audio tracks in the internal home network player.", "15745dcf857e"));
                if(captions.HasValue)throw new FormatException(I18n.Diagnostic("Select the Homenet Tuner subtitles in the player.", "55f49410d9d7"));
                var target=TvLibrary.TunerEndpoint(source,station);
                if(!devices.Add(target.Device.ToString()))
                    throw new FormatException(I18n.Diagnostic("The same home tuner can only be used once in multiple views.", "dfa59c441f63"));
                stamp=target.Stamp;connection="Home tuner";
            }
            else
            {
                if(!TvLibrary.PublicMedia(line.Url,out var address) || route==DirectRoute ||
                    state.Profiles.FirstOrDefault(p=>p.Id==route && p.Enabled && !p.TorrentOnly && p.Type!="tor") is not {} profile)
                    throw new FormatException(I18n.Diagnostic("Select a protected tunnel for Internet broadcasters.", "a6be2a0d719c"));
                connection=profile.Name;
                stamp=BroadcastRevision(new{profile.Id,profile.Type,profile.Data,Address=address.AbsoluteUri});
            }
            slots.Add(new(source,station,line.Name,route,connection,track,line.Radio,captions,code==""?null:code,audioName,requireDescription));
            stamps.Add(new{source,station,line.Protocol,Stamp=stamp});
        }
    }

    public static DesktopBroadcastReview SavedDesktopBroadcastReview(DesktopBroadcastRequest request)=>
        ReviewDesktopBroadcast(Storage.Read(),request);

    private DesktopBroadcastReview RecheckDesktopBroadcast(DesktopBroadcastRequest request)
    {
        var review=ReviewDesktopBroadcast(state,request);
        if(!request.Confirm || request.Revision!=review.Revision)
            throw new FormatException(I18n.Diagnostic("The transmitters and their connections re-check and confirm.", "7d7f212333b5"));
        foreach(var slot in review.Slots)
            if(slot.Route!=TunerConfig.Route && !DownloadCandidates().Any(p=>p!=null && p.Id==slot.Route))
                throw new FormatException(I18n.Diagnostic("A selected tunnel is no longer available for playback.", "64c4ff9caeb8"));
        return review;
    }

    public object SubmitDesktopBroadcast(DesktopBroadcastRequest request)
    {
        Action<DesktopBroadcastLaunch> handler;
        DesktopBroadcastLaunch launch;
        lock(gate)
        {
            RecheckDesktopBroadcast(request);
            handler=DesktopBroadcastRequested??throw new FormatException(I18n.Diagnostic("To open the live player, launch the desktop app.", "9dda949d3f7e"));
            launch=new(Storage.Root,request);
        }
        handler(launch);
        return new{Submitted=true,Count=request.SecondSource==null?1:2};
    }

    internal DesktopBroadcastReview ResolveDesktopBroadcast(DesktopBroadcastLaunch launch)
    {
        lock(gate)
        {
            TvLibrary.Require(launch.Profile);
            return RecheckDesktopBroadcast(launch.Request);
        }
    }
}
