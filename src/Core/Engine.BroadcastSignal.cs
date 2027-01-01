namespace MultiTunnelDL.Core;

public sealed record TvSignalRequest(string Source,string Station,string Route,int MaximumHeight=0,
    string? Revision=null,bool Confirm=false);
public sealed record TvSignalReview(string Source,string Station,string Name,string Route,int MaximumHeight,string Revision);
public sealed record TvSignalAudio(string Name,string? Language,bool Default,bool Available,bool AudioDescription,bool EnhancedSpeech);
public sealed record TvSignalResult(string Source,string Station,string Route,int Height,long BitsPerSecond,string Evidence,
    DateTimeOffset Measured,TvSignalAudio[] Audio,TvTransportProgramme[] Programmes,int? SelectedProgramme);

public sealed partial class Engine
{
    private (TvSignalReview Review,TvStationAccess Access,string RouteStamp) ReviewBroadcastSignal(TvSignalRequest request)
    {
        TvLibrary.Require();
        if(request.MaximumHeight is <0 or >4320||string.IsNullOrWhiteSpace(request.Route)||request.Route==DirectRoute)
            throw new FormatException(I18n.Diagnostic("Select a protected route and a permitted resolution.", "790612917548"));
        var access=TvLibrary.ReviewStationAccess(request.Source,request.Station);
        if(!TvLibrary.PublicMedia(access.Line.Url,out _))
            throw new FormatException(I18n.Diagnostic("The signal preview requires a public transmitter, and checks a home tuner when it is actually received.", "462f80dcfca0"));
        string stamp=LiveBroadcastRouteStamp(request.Route);
        string revision=BroadcastRevision(new{access.Root,access.Source,access.Station,access.Line.Url,access.Line.Radio,
            access.CacheRevision,request.Route,request.MaximumHeight,RouteStamp=stamp});
        return (new(access.Source,access.Station,access.Line.Name,request.Route,request.MaximumHeight,revision),access,stamp);
    }

    public TvSignalReview PreviewBroadcastSignal(TvSignalRequest request)=>ReviewBroadcastSignal(request).Review;

    public async Task<TvSignalResult> CheckBroadcastSignal(TvSignalRequest request,CancellationToken token)
    {
        var review=ReviewBroadcastSignal(request);
        if(!request.Confirm||review.Review.Revision!=request.Revision)
            throw new FormatException(I18n.Diagnostic("Reconfirm transmitter, route and resolution for signal testing.", "baa53693be19"));
        var signal=await InspectStation(review.Access,request.Route,request.MaximumHeight,token,review.RouteStamp).ConfigureAwait(false);
        return new(request.Source,request.Station,request.Route,signal.Height,signal.Rate,signal.Evidence,signal.Seen,
            (signal.AudioOptions??[]).Select(option=>new TvSignalAudio(option.Name,option.Language,option.Default,
                option.Available,option.AudioDescription,option.EnhancedSpeech)).ToArray(),
            signal.Programmes??[],signal.SelectedProgramme);
    }
}
