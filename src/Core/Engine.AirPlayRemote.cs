namespace MultiTunnelDL.Core;

public sealed record AirPlayRemoteRequest(string Name,string Action,double? Position=null,string? Revision=null,bool Confirm=false);
public sealed record AirPlayRemoteReview(string Name,string Receiver,string Adapter,string Action,double? Position,string Revision);
public sealed record AirPlayRemoteResult(string Name,string Action,bool Accepted,double? Position);

public sealed partial class Engine
{
    private sealed record AirPlayRemoteDraft(Service Service,LocalLink Link,string Root,AirPlayRemoteReview View);
    private AirPlayRemoteDraft ReviewAirPlayRemote(AirPlayRemoteRequest request)
    {
        TvLibrary.Require();RequireNetworkAction("https","fetch");
        var service=GetService(request.Name);
        if(service.Kind!="airplay"||service.AirPlayPairing==null||service.TheaterBinding==null)
            throw new FormatException(I18n.Diagnostic("Select a paired AirPlay receiver with a fixed home network adapter.", "9dbd5719a915"));
        _=AirPlayRemoteControl.Command(request.Action);
        if(request.Action=="seek"?request.Position is not (>0 and <=604800)&&request.Position!=0:request.Position.HasValue)
            throw new FormatException(I18n.Diagnostic("Specify a valid playback position only at the jump of position.", "df232add764e"));
        var address=AirPlayRenderer.Address(service.Url);
        var link=LocalTheaterTransport.Link(address,service.TheaterBinding)!;
        link.RequireAvailable();
        string root=Storage.Root;
        string revision=BroadcastRevision(new{Root=root,service.Name,service.Url,service.AirPlayPairing.DeviceId,
            service.AirPlayPairing.DevicePublicKey,Link=link.View,request.Action,request.Position});
        return new(service,link,root,new(service.Name,address.Authority,link.View.Name,request.Action,request.Position,revision));
    }
    public AirPlayRemoteReview PreviewAirPlayRemote(AirPlayRemoteRequest request)
    {lock(gate)return ReviewAirPlayRemote(request).View;}

    public async Task<AirPlayRemoteResult> CommandAirPlayRemote(AirPlayRemoteRequest request,CancellationToken token)
    {
        if(offlineFixture||!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the specific Apple media order.", "10a6bc8f9e62"));
        await theaterActions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            AirPlayRemoteDraft draft;
            lock(gate)
            {
                draft=ReviewAirPlayRemote(request);
                if(draft.View.Revision!=request.Revision)throw new FormatException(I18n.Diagnostic("The opposite or the order has been changed. Confirm again.", "35f8f70ced63"));
                if(AirPlayMirrorBusy(draft.Service.Name)||
                    theaterRelays.TryGetValue(draft.Service.Name,out var relay)&&relay.Relay.Active||
                    airPlayVideoSessions.TryGetValue(draft.Service.Name,out var video)&&video.Active)
                    throw new IOException(I18n.Diagnostic("Operate your own playback via your existing player controls.", "1cc49537cdd7"));
            }
            bool Allowed()
            {
                try
                {
                    TvLibrary.Require(draft.Root);
                    return Storage.Root==draft.Root&&!LocalUsers.Locked&&AllowsNetworkAction("https","fetch")&&
                        GetService(draft.Service.Name)==draft.Service&&draft.Link.Available();
                }
                catch(Exception error)when(error is not OutOfMemoryException){return false;}
            }
            await WithDlna(async ct=>
            {
                await AirPlayRemoteControl.Run(draft.Service,draft.Link.Address,request.Action,request.Position,Allowed,ct).ConfigureAwait(false);
                return true;
            },token).ConfigureAwait(false);
            return new(draft.View.Name,request.Action,true,request.Position);
        }
        finally{theaterActions.Release();}
    }
}
