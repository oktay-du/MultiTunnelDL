namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    private readonly SemaphoreSlim dacpPairActions=new(1,1);
    private DacpPairing? dacpPairing;
    private DacpPairStatus dacpPairLast=new();
    public DacpPairStatus DacpPairCurrent(){TvLibrary.Require();lock(gate)return dacpPairing?.View()??dacpPairLast;}
    public DacpPairSecret DacpPairPin(DacpPairAccess request)
    {
        TvLibrary.Require();DacpPairing? current;lock(gate)current=dacpPairing;
        return current?.Access(request)??throw new IOException(I18n.Diagnostic("No active DACP coupling.", "50e722ebdb3d"));
    }
    public async Task<DacpPairStatus> StartDacpPair(DacpPairRequest request,CancellationToken token)
    {
        TvLibrary.Require();
        if(offlineFixture||!request.Confirm||request.Minutes is <1 or >5)throw new FormatException(I18n.Diagnostic("Confirm the short-term DACP coupling.", "1f0cc7716d86"));
        string name=AirDropProtocol.DisplayName(request.Name,48);
        await dacpPairActions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var service=PrivateMediaService(request.Profile);string root=Storage.Root;
            if(service.Kind!="dacp"||!PrivateMediaAllowed(root,service,true))throw new FormatException(I18n.Diagnostic("Select a shared DACP device.", "f61a3c8f5892"));
            var link=LocalLink.Select(service.Adapter,service.AdapterId);var peer=link.Peer(service.Peer);
            if(!link.View.Multicast)throw new IOException(I18n.Diagnostic("The selected adapter does not support DACP mDNS visibility.", "5e988b650825"));
            DacpPairing? old;
            lock(gate)
            {
                if(dacpPairing?.Active==true)throw new IOException(I18n.Diagnostic("A DACP coupling is already running.", "710e1d1e3c1a"));
                old=dacpPairing;dacpPairing=null;
            }
            if(old!=null)await old.DisposeAsync().ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            bool Allowed()=>PrivateMediaAllowed(root,service,true);
            bool Remember(string code)
            {
                lock(gate)
                {
                    if(!Allowed())return false;var previous=state.PrivateMediaProfiles;
                    var updated=service with{PairingCode=code};
                    state.PrivateMediaProfiles=previous.Select(item=>item.Id==service.Id?updated:item).ToList();
                    try{Storage.Save(state);}catch{state.PrivateMediaProfiles=previous;throw;}
                    service=updated;DiscardPrivateMediaBrowses(updated.Id);return true;
                }
            }
            var pairing=new DacpPairing(request with{Name=name},link,peer,Allowed,Remember,lifetime.Token);
            try
            {
                lock(gate)
                {
                    TvLibrary.Require(root);if(!Allowed()||token.IsCancellationRequested)throw new OperationCanceledException(token);
                    dacpPairing=pairing;pairing.Start();
                }
                return pairing.View();
            }
            catch{await pairing.DisposeAsync().ConfigureAwait(false);throw;}
        }
        finally{dacpPairActions.Release();}
    }
    public async Task<bool> StopDacpPair(DacpPairStop request,CancellationToken token)
    {
        TvLibrary.Require();if(!request.Confirm)throw new FormatException(I18n.Diagnostic("End DACP coupling confirm.", "d60ceebd1a4e"));
        await dacpPairActions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            DacpPairing? current;lock(gate){current=dacpPairing;if(current?.Id!=request.Id)return false;dacpPairing=null;}
            await current!.DisposeAsync().ConfigureAwait(false);lock(gate)dacpPairLast=current.View();return true;
        }
        finally{dacpPairActions.Release();}
    }
    private async Task FinishDacpPair()
    {
        await dacpPairActions.WaitAsync().ConfigureAwait(false);
        try
        {
            DacpPairing? current;lock(gate){current=dacpPairing;dacpPairing=null;}
            if(current!=null)await current.DisposeAsync().ConfigureAwait(false);
        }
        finally{dacpPairActions.Release();}
    }
}
