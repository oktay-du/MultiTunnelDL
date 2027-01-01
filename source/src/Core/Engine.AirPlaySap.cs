namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    private sealed record AirPlaySapDraft(Service Service,AirPlaySapBinding? Binding,AirPlaySapReview Review);
    private AirPlaySapDraft ReviewAirPlaySap(AirPlaySapRequest request)
    {
        TvLibrary.Require();
        var service=GetService(request.Name);
        if(service.Kind!="airplay")throw new FormatException(I18n.Diagnostic("Select a saved AirPlay receiver.", "f4425b1d6854"));
        if(request.Disable&&!string.IsNullOrWhiteSpace(request.Executable))
            throw new FormatException(I18n.Diagnostic("Select or deactivate the FairPlay transmitter component.", "698e09b07264"));
        AirPlaySapBinding? binding=request.Disable?null:string.IsNullOrWhiteSpace(request.Executable)?
            service.AirPlaySap:AirPlayFairPlaySender.Review(request.Executable);
        string revision=BroadcastRevision(new{Root=Storage.Root,service.Name,service.Url,
            Device=service.AirPlayPairing?.DeviceId,Current=service.AirPlaySap,Requested=binding});
        return new(service,binding,new(service.Name,service.Url,binding!=null,binding?.Executable,binding?.Sha256,revision));
    }
    public AirPlaySapReview PreviewAirPlaySap(AirPlaySapRequest request)
    {
        lock(gate)return ReviewAirPlaySap(request).Review;
    }
    public ServiceView ConfigureAirPlaySap(AirPlaySapRequest request)
    {
        lock(gate)
        {
            var draft=ReviewAirPlaySap(request);
            if(!request.Confirm||draft.Review.Revision!=request.Revision)
                throw new FormatException(I18n.Diagnostic("Confirm the tested FairPlay setup for this device.", "cecdf83c11d6"));
            return CommitService(draft.Service with{AirPlaySap=draft.Binding});
        }
    }
}
