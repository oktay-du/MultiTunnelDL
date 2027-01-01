namespace MultiTunnelDL.Core;

public sealed record AirPlayPairingReview(string Name,string Endpoint,string Revision,bool Paired,DateTimeOffset Until);
public sealed record AirPlayPairingBegin(string Name,string Revision,bool Confirm);
public sealed record AirPlayPairingPrompt(string Name,string Revision,DateTimeOffset Until);
public sealed record AirPlayPairingFinish(string Name,string Revision,bool Confirm,string? PinFile=null);
public sealed record AirPlayPairingCancel(string Name,string Revision,bool Confirm);
public sealed record AirPlayPairingForget(string Name,string Revision,bool Confirm);

public sealed partial class Engine
{
    private sealed record AirPlayPairingTicket(Service Service,string Root,DateTimeOffset Until);
    private sealed record AirPlayPendingPairing(AirPlayPairingTicket Ticket,AirPlayHap.Pending Pending);
    private readonly Dictionary<string,AirPlayPairingTicket> airPlayPairingReviews=[];
    private readonly Dictionary<string,AirPlayPendingPairing> airPlayPendingPairings=[];
    private readonly HashSet<string> airPlayPairingBusy=new(StringComparer.OrdinalIgnoreCase);

    public AirPlayPairingReview PreviewAirPlayPairing(string name)
    {
        TvLibrary.Require();
        lock(gate)
        {
            var service=GetService(name);
            if(service.Kind!="airplay")throw new FormatException(I18n.Diagnostic("Select a saved AirPlay receiver.", "f4425b1d6854"));
            AirPlayRenderer.Address(service.Url);
            var now=DateTimeOffset.UtcNow;
            foreach(var key in airPlayPairingReviews.Where(pair=>pair.Value.Until<=now).Select(pair=>pair.Key).ToArray())
                airPlayPairingReviews.Remove(key);
            if(airPlayPairingReviews.Count>=32)airPlayPairingReviews.Remove(airPlayPairingReviews.MinBy(pair=>pair.Value.Until).Key);
            string revision=Guid.NewGuid().ToString("N");
            var until=now.AddMinutes(5);
            airPlayPairingReviews[revision]=new(service,Storage.Root,until);
            return new(service.Name,service.Url,revision,service.AirPlayPairing!=null,until);
        }
    }
    private bool CurrentPairingTicket(AirPlayPairingTicket ticket)=>ticket.Root==Storage.Root &&
        !LocalUsers.Locked && !lifetime.IsCancellationRequested && ticket.Until>DateTimeOffset.UtcNow &&
        ExistingService(ticket.Service.Name)==ticket.Service;
    private AirPlayPairingTicket ConsumePairingReview(string name,string revision,bool confirm)
    {
        if(!confirm || string.IsNullOrWhiteSpace(revision) || !airPlayPairingReviews.TryGetValue(revision,out var ticket) ||
            ticket.Service.Name!=name || !CurrentPairingTicket(ticket))
            throw new FormatException(I18n.Diagnostic("First check and confirm the currently stored AirPlay receiver.", "584806b9aeee"));
        airPlayPairingReviews.Remove(revision);return ticket;
    }
    public async Task<AirPlayPairingPrompt> BeginAirPlayPairing(AirPlayPairingBegin request,CancellationToken token)
    {
        TvLibrary.Require();
        AirPlayPairingTicket ticket;
        lock(gate)
        {
            ticket=ConsumePairingReview(request.Name,request.Revision,request.Confirm);
            if(ticket.Service.AirPlayPairing!=null)throw new FormatException(I18n.Diagnostic("The device is already coupled. First, remove the previous allocation.", "0fd62614c37c"));
            if(!airPlayPairingBusy.Add(ticket.Service.Name))throw new IOException(I18n.Diagnostic("A coupling is already running for this device.", "4ded20570edc"));
        }
        AirPlayHap.Pending? pending=null;
        bool registered=false;
        try
        {
            pending=await WithDlna(ct=>AirPlayHap.Pending.Open(AirPlayRenderer.Address(ticket.Service.Url),AirPlaySession(ticket.Service),ct,ticket.Service.TheaterBinding),token)
                .ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            string revision=Guid.NewGuid().ToString("N");
            ticket=ticket with{Until=DateTimeOffset.UtcNow.AddMinutes(2)};
            lock(gate)
            {
                if(!CurrentPairingTicket(ticket))throw new IOException(I18n.Diagnostic("The AirPlay receiver has been changed.", "e4369aa1dba9"));
                airPlayPendingPairings.Add(revision,new(ticket,pending));registered=true;pending=null;
            }
            _=ExpireAirPlayPairing(revision,ticket.Until);
            return new(ticket.Service.Name,revision,ticket.Until);
        }
        finally
        {
            pending?.Dispose();
            if(!registered)lock(gate)airPlayPairingBusy.Remove(ticket.Service.Name);
        }
    }
    private async Task ExpireAirPlayPairing(string revision,DateTimeOffset until)
    {
        try
        {
            var delay=until-DateTimeOffset.UtcNow;
            if(delay>TimeSpan.Zero)await Task.Delay(delay,lifetime.Token).ConfigureAwait(false);
        }
        catch(OperationCanceledException){}
        AirPlayPendingPairing? pending;
        lock(gate)
        {
            if(!airPlayPendingPairings.Remove(revision,out pending))return;
            airPlayPairingBusy.Remove(pending.Ticket.Service.Name);
        }
        pending.Pending.Dispose();
    }
    public async Task<ServiceView> FinishAirPlayPairing(AirPlayPairingFinish request,string pin,CancellationToken token)
    {
        TvLibrary.Require();
        if(!AirPlayHap.ValidPin(pin))throw new FormatException(I18n.Diagnostic("Enter the PIN shown on the AirPlay device in full.", "5fa21029dab4"));
        AirPlayPendingPairing pending;
        lock(gate)
        {
            if(!request.Confirm || string.IsNullOrWhiteSpace(request.Revision) ||
                !airPlayPendingPairings.TryGetValue(request.Revision,out var existing) || existing.Ticket.Service.Name!=request.Name ||
                !CurrentPairingTicket(existing.Ticket))
                throw new FormatException(I18n.Diagnostic("Confirm the current AirPlay coupling and PIN.", "c2aacba6f554"));
            pending=existing;airPlayPendingPairings.Remove(request.Revision);
        }
        try
        {
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
            var remaining=pending.Ticket.Until-DateTimeOffset.UtcNow;
            if(remaining<=TimeSpan.Zero)throw new IOException(I18n.Diagnostic("The AirPlay coupling has expired.", "889b5ff87705"));
            deadline.CancelAfter(remaining);
            var keys=await WithDlna(ct=>pending.Pending.Complete(pin,ct),deadline.Token).ConfigureAwait(false);
            lock(gate)
            {
                if(!CurrentPairingTicket(pending.Ticket))throw new IOException(I18n.Diagnostic("AirPlay service was changed during pairing.", "8df0593f9375"));
                return CommitService(pending.Ticket.Service with{AirPlayPairing=keys});
            }
        }
        finally
        {
            pending.Pending.Dispose();
            lock(gate)airPlayPairingBusy.Remove(pending.Ticket.Service.Name);
        }
    }
    public object CancelAirPlayPairing(AirPlayPairingCancel request)
    {
        TvLibrary.Require();
        AirPlayPendingPairing pending;
        lock(gate)
        {
            if(!request.Confirm || string.IsNullOrWhiteSpace(request.Revision) ||
                !airPlayPendingPairings.TryGetValue(request.Revision,out var existing) || existing.Ticket.Service.Name!=request.Name ||
                existing.Ticket.Root!=Storage.Root)throw new FormatException(I18n.Diagnostic("Select the current AirPlay coupling to cancel.", "880ad7c0d519"));
            pending=existing;airPlayPendingPairings.Remove(request.Revision);
            airPlayPairingBusy.Remove(request.Name);
        }
        pending.Pending.Dispose();
        return new{Cancelled=true};
    }
    public ServiceView ForgetAirPlayPairing(AirPlayPairingForget request)
    {
        TvLibrary.Require();
        lock(gate)
        {
            var ticket=ConsumePairingReview(request.Name,request.Revision,request.Confirm);
            if(airPlayPairingBusy.Contains(ticket.Service.Name))throw new IOException("End the ongoing AirPlay coupling first.");
            if(theaterRelays.ContainsKey(ticket.Service.Name))throw new IOException(I18n.Diagnostic("End the active media release first.", "b1545397db28"));
            if(ActiveAirPlayVideo(ticket.Service)!=null)throw new IOException(I18n.Diagnostic("Stop active AirPlay playback first.", "52a01b791b22"));
            if(AirPlayMirrorBusy(ticket.Service.Name))throw new IOException(I18n.Diagnostic("End the active AirPlay screen sharing first.", "abed703081de"));
            return CommitService(ticket.Service with{AirPlayPairing=null});
        }
    }
    private void FinishAirPlayPairings()
    {
        AirPlayPendingPairing[] pending;
        lock(gate)
        {
            pending=airPlayPendingPairings.Values.ToArray();
            airPlayPendingPairings.Clear();airPlayPairingReviews.Clear();airPlayPairingBusy.Clear();
        }
        foreach(var item in pending)item.Pending.Dispose();
    }
}
