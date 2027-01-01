namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    private readonly SemaphoreSlim bluetoothActions=new(1,1);
    private BluetoothWakeResult? lastBluetoothWake;
    private string? lastBluetoothWakeProfile;

    private async Task<T> BluetoothAction<T>(Func<CancellationToken,T> action,CancellationToken token)
    {
        TvLibrary.Require();RequireNetworkAction("https","fetch");
        if(offlineFixture)throw new IOException(I18n.Diagnostic("Bluetooth functions are locked in the offline test environment.", "276f73f5e10e"));
        string profile=Storage.Root;
        using var operation=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        await bluetoothActions.WaitAsync(operation.Token).ConfigureAwait(false);
        async Task Watch()
        {
            while(!operation.IsCancellationRequested)
            {
                await Task.Delay(500,operation.Token).ConfigureAwait(false);
                if(LocalUsers.Locked || Storage.Root!=profile || !AllowsNetworkAction("https","fetch"))
                {await operation.CancelAsync().ConfigureAwait(false);return;}
            }
        }
        var guard=Watch();
        try
        {
            var result=await Task.Run(()=>action(operation.Token),operation.Token).ConfigureAwait(false);
            TvLibrary.Require(profile);RequireNetworkAction("https","fetch");
            return result;
        }
        finally
        {
            await operation.CancelAsync().ConfigureAwait(false);
            await guard.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);bluetoothActions.Release();
        }
    }
    public Task<BluetoothNearbyCapabilities> BluetoothCapabilities(CancellationToken token)=>BluetoothAction(WindowsBluetooth.Capabilities,token);
    public Task<BluetoothNearbyDevice[]> DiscoverBluetooth(BluetoothNearbyRequest request,CancellationToken token)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the Bluetooth device search.", "805967153837"));
        return BluetoothAction(cancellation=>WindowsBluetooth.Scan(request,cancellation),token);
    }
    public async Task<BluetoothWakeResult> WakeBluetooth(BluetoothWakeRequest request,CancellationToken token)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the Bluetooth wake-up signal.", "9e571ab2ea77"));
        string profile=Storage.Root;
        var result=await BluetoothAction(cancellation=>WindowsBluetooth.Wake(request,cancellation),token).ConfigureAwait(false);
        lock(gate){TvLibrary.Require(profile);lastBluetoothWake=result;lastBluetoothWakeProfile=profile;}
        return result;
    }
    internal async Task<BluetoothWakeResult> TryBluetoothWake(string protocol,int seconds,CancellationToken token)
    {
        string profile=Storage.Root;
        try{return await WakeBluetooth(new(protocol,Math.Clamp(seconds,1,20),true),token).ConfigureAwait(false);}
        catch(Exception error)when(error is not OutOfMemoryException)
        {
            var result=new BluetoothWakeResult(protocol,token.IsCancellationRequested?"stopped":"unavailable");
            if(!LocalUsers.Locked && Storage.Root==profile)lock(gate){lastBluetoothWake=result;lastBluetoothWakeProfile=profile;}
            return result;
        }
    }
    public BluetoothWakeResult? BluetoothWakeStatus()
    {TvLibrary.Require();lock(gate)return lastBluetoothWakeProfile==Storage.Root?lastBluetoothWake:null;}
}
