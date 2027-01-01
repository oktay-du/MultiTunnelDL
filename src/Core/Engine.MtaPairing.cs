namespace MultiTunnelDL.Core;

public sealed record MtaBluetoothReviewRequest(string Address,string AddressType,bool Confirm=false);
public sealed record MtaPairingRequest(string Address,string AddressType,int Seconds=90,bool AllowLegacy=false,bool Confirm=false);
public sealed record MtaPairingStatus(string? Id=null,string State="idle",string? Device=null,string? Ssid=null,int Port=0,
    bool Encrypted=false,bool AdvertisementComplete=false,DateTimeOffset? Expires=null,string? Issue=null);

public sealed partial class Engine
{
    private sealed class MtaPairingOperation(string id,string profile,CancellationTokenSource stop)
    {
        internal readonly string Id=id,Profile=profile;
        internal readonly CancellationTokenSource Stop=stop;
        internal Task? Work;
    }
    private MtaPairingOperation? mtaPairing;
    private MtaPairingStatus mtaPairingStatus=new();
    private MtaProtocol.Credentials? mtaCredentials;
    private string? mtaPairingProfile;

    public Task<MtaBluetoothPeer> ReviewMtaBluetooth(MtaBluetoothReviewRequest request,CancellationToken token)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the selected MTA Bluetooth device status.", "7a61220645c4"));
        return BluetoothAction(ct=>MtaBluetooth.Review(request.Address,request.AddressType,ct),token);
    }
    private void ClearExpiredMta()
    {
        if(mtaCredentials!=null&&(LocalUsers.Locked||Storage.Root!=mtaPairingProfile||mtaPairingStatus.Expires<=DateTimeOffset.UtcNow))
        {
            mtaCredentials=null;mtaPairingProfile=null;
            mtaPairingStatus=new(State:"expired");
        }
    }
    public MtaPairingStatus MtaPairingCurrent()
    {
        TvLibrary.Require();lock(gate){ClearExpiredMta();return mtaPairingStatus;}
    }
    public MtaPairingStatus StartMtaPairing(MtaPairingRequest request)
    {
        TvLibrary.Require();
        if(offlineFixture||!request.Confirm||request.Seconds is <5 or >600)
            throw new FormatException(I18n.Diagnostic("Confirm the selected MTA Bluetooth reception and duration.", "eb579fc481cc"));
        RequireNetworkAction("https","fetch");RequireNetworkAction("https","offer");
        _=MtaBluetooth.AddressType(request.AddressType);
        string address=WindowsRfcomm.Format(WindowsRfcomm.Address(request.Address));
        lock(gate)
        {
            if(mtaPairing!=null)throw new IOException(I18n.Diagnostic("An MTA Bluetooth reception is already running.", "a45e873d9e60"));
            mtaCredentials=null;mtaPairingProfile=null;
            var stop=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            stop.CancelAfter(TimeSpan.FromSeconds(request.Seconds+30));
            var operation=new MtaPairingOperation(Guid.NewGuid().ToString("N"),Storage.Root,stop);
            mtaPairing=operation;
            mtaPairingStatus=new(operation.Id,"advertising",address,Expires:DateTimeOffset.UtcNow.AddSeconds(request.Seconds));
            operation.Work=Task.Run(()=>RunMtaPairing(operation,request with{Address=address}));
            return mtaPairingStatus;
        }
    }
    private async Task RunMtaPairing(MtaPairingOperation operation,MtaPairingRequest request)
    {
        var token=operation.Stop.Token;
        MtaProtocol.Credentials? credentials=null;
        bool advertised=false;
        string stateName="failed";
        string? issue=null;
        using var guard=CancellationTokenSource.CreateLinkedTokenSource(token);
        var watcher=Task.Run(async()=>
        {
            try
            {
                while(!guard.IsCancellationRequested&&!LocalUsers.Locked&&Storage.Root==operation.Profile&&
                    AllowsNetworkAction("https","offer")&&AllowsNetworkAction("https","fetch"))
                    await Task.Delay(750,guard.Token).ConfigureAwait(false);
                if(!guard.IsCancellationRequested)await operation.Stop.CancelAsync().ConfigureAwait(false);
            }
            catch(OperationCanceledException){}
        },CancellationToken.None);
        try
        {
            var result=await BluetoothAction(ct=>MtaBluetooth.Receive(request.Address,request.AddressType,request.Seconds,request.AllowLegacy,ct),token).ConfigureAwait(false);
            credentials=result.Value;advertised=result.AdvertisementComplete;stateName="ready";
        }
        catch(OperationCanceledException){stateName="cancelled";issue="MTA Bluetooth reception has been terminated.";}
        catch(Exception error)when(error is not OutOfMemoryException){issue=TvLibrary.Title(error.Message,200);}
        finally
        {
            await guard.CancelAsync().ConfigureAwait(false);await watcher.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            lock(gate)
            {
                if(mtaPairing==operation)
                {
                    mtaPairing=null;
                    if(credentials!=null&&!token.IsCancellationRequested&&!LocalUsers.Locked&&Storage.Root==operation.Profile)
                    {
                        mtaCredentials=credentials;mtaPairingProfile=operation.Profile;
                        mtaPairingStatus=new(operation.Id,stateName,request.Address,credentials.Ssid,credentials.Port,
                            credentials.PublicKey!=null,advertised,DateTimeOffset.UtcNow.AddMinutes(5));
                    }
                    else mtaPairingStatus=new(operation.Id,stateName=="ready"?"cancelled":stateName,request.Address,Issue:issue);
                }
            }
            operation.Stop.Dispose();
        }
    }
    internal MtaProtocol.Credentials MtaPairingCredentials(string id)
    {
        TvLibrary.Require();
        lock(gate)
        {
            ClearExpiredMta();
            if(mtaPairingStatus.Id!=id||mtaCredentials==null||mtaPairingProfile!=Storage.Root)
                throw new FormatException(I18n.Diagnostic("The Bluetooth connection offer is no longer current.", "c23f68d3080d"));
            return mtaCredentials;
        }
    }
    public bool StopMtaPairing(LocalSendStop request)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Reject the MTA connection offer.", "f53d5ef59429"));
        MtaPairingOperation? operation;
        lock(gate)
        {
            ClearExpiredMta();
            operation=mtaPairing?.Id==request.Id?mtaPairing:null;
            if(operation==null)
            {
                if(mtaPairingStatus.Id!=request.Id||mtaCredentials==null)return false;
                mtaCredentials=null;mtaPairingProfile=null;mtaPairingStatus=new(request.Id,"closed");
                return true;
            }
        }
        try{operation.Stop.Cancel();return true;}catch(ObjectDisposedException){return false;}
    }
    private async Task FinishMtaPairing()
    {
        Task? pending;
        lock(gate){pending=mtaPairing?.Work;mtaCredentials=null;mtaPairingProfile=null;}
        if(pending!=null)await pending.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }
}
