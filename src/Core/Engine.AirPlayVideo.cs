namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    private readonly Dictionary<string,AirPlayVideoSession> airPlayVideoSessions=new(StringComparer.OrdinalIgnoreCase);
    private static bool UseAirPlay2(TheaterPlayEntry review)=>review.Browse.Service.Kind=="airplay" &&
        review.Browse.Service.AirPlayPairing!=null && review.Browse.Page.Devices.Any(device=>device.Id==review.Request.Device && device.AirPlay2Control);
    private AirPlayVideoSession? ActiveAirPlayVideo(Service service)
    {
        lock(gate)return airPlayVideoSessions.TryGetValue(service.Name,out var current) && current.Service==service && current.Active?current:null;
    }
    private bool AirPlayVideoAllowed(TheaterPlayEntry review)
    {
        if(LocalUsers.Locked || Storage.Root!=review.Browse.Profile || lifetime.IsCancellationRequested)return false;
        lock(gate)
        {
            return ExistingService(review.Browse.Service.Name)==review.Browse.Service && AllowsNetworkAction("https","fetch") &&
                (review.Station==null || TvLibrary.Station(review.Request.Source!,review.Request.Station!)==review.Station);
        }
    }
    private async Task<bool> StartAirPlayVideo(TheaterPlayEntry review,Uri address,Func<bool> allowed,CancellationToken token)
    {
        var service=review.Browse.Service;
        if(AirPlayMirrorBusy(service.Name))throw new IOException(I18n.Diagnostic("End the ongoing AirPlay screen sharing first.", "59308cf78ecf"));
        await CloseAirPlayVideo(service.Name).ConfigureAwait(false);
        var created=await WithDlna(ct=>AirPlayVideoSession.Open(service,AirPlaySession(service),address,allowed,lifetime.Token,ct,
            review.Media?.Adapter??review.ProtectedStation?.Adapter),token)
            .ConfigureAwait(false);
        try
        {
            lock(gate)
            {
                if(!allowed() || !created.Active || ExistingService(service.Name)!=service)
                    throw new IOException(I18n.Diagnostic("AirPlay playback has been revoked.", "e6f4a9ae9f98"));
                airPlayVideoSessions.Add(service.Name,created);
            }
            return true;
        }
        catch{await created.DisposeAsync().ConfigureAwait(false);throw;}
    }
    private async Task<bool> SendAirPlayVideoCommand(Service service,AirPlayVideoSession session,string command,CancellationToken token,double? seekSeconds=null)
    {
        try{return await session.Command(command,token,seekSeconds).ConfigureAwait(false);}
        finally{if(command=="stop")await CloseAirPlayVideo(service.Name).ConfigureAwait(false);}
    }
    private async Task CloseAirPlayVideo(string name)
    {
        AirPlayVideoSession? video;
        lock(gate)airPlayVideoSessions.Remove(name,out video);
        if(video!=null)await video.DisposeAsync().ConfigureAwait(false);
    }
    private async Task FinishAirPlayVideoSessions()
    {
        AirPlayVideoSession[] sessions;
        lock(gate){sessions=airPlayVideoSessions.Values.ToArray();airPlayVideoSessions.Clear();}
        foreach(var session in sessions)await session.DisposeAsync().ConfigureAwait(false);
    }
}
