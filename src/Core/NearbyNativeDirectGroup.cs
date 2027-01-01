using System.Net;

namespace MultiTunnelDL.Core;

internal interface INearbyDirectLease:IAsyncDisposable
{
    bool Available(string expectedAddress);
}

// Native Wi-Fi P2P connection by an already reviewed Windows device ID.
// Windows does not expose a physical-radio selector here. The same single
// idle-radio precondition as the native group-owner path is therefore used.
internal sealed class NearbyNativeDirectGroup:INearbyDirectLease
{
    private readonly PrivateWifiCard adapter;
    private readonly WindowsNearbyDevice device;
    private readonly IPAddress peer;
    private readonly Func<bool> permitted;
    private readonly CancellationTokenSource stop=new();
    private readonly TaskCompletionSource<LocalLink> ready=new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource closed=new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Dictionary<string,string>? routes;
    private LocalLink? selected;
    private int active,disposed;

    private NearbyNativeDirectGroup(PrivateWifiCard adapter,WindowsNearbyDevice device,IPAddress peer,Func<bool> permitted)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        this.adapter=adapter;this.device=device;this.peer=peer;this.permitted=permitted;
        var thread=new Thread(Run){IsBackground=true,Name="MultiTunnelDL Wi-Fi Direct Device Connection"};
        thread.SetApartmentState(ApartmentState.MTA);thread.Start();
    }

    internal static async Task<(NearbyNativeDirectGroup Group,LocalLink Link)> Connect(PrivateWifiCard adapter,
        WindowsNearbyDevice device,IPAddress peer,Func<bool> permitted,CancellationToken token)
    {
        OfflineTestGuard.RequireLive("Wi-Fi Direct via device identifier");
        if(!device.Paired||device.Kind!="wifi-direct"||!permitted())throw new FormatException(I18n.Diagnostic("Re-confirm the paired Wi-Fi Direct device.", "0733386e1aa0"));
        var group=new NearbyNativeDirectGroup(adapter,device,peer,permitted);
        try
        {
            var link=await group.ready.Task.WaitAsync(TimeSpan.FromSeconds(16),token).ConfigureAwait(false);
            return (group,link);
        }
        catch{await group.DisposeAsync().ConfigureAwait(false);throw;}
    }

    private void Run()
    {
        try
        {
            if(stop.IsCancellationRequested||!permitted()||PrivateWifiGroup.RequireOwner(adapter.Id)!=adapter)
                throw new IOException(I18n.Diagnostic("The selected free WLAN card has been changed.", "6cbf2d56d8ff"));
            PrivateWifiGroupOwner.RequireRouteInspection();
            routes=PrivateWifiGroupOwner.ExistingRoutes();
            // Pairing prompts are neither auto-approved nor answered from
            // protocol input. This path only uses an existing OS pairing.
            using var session=new WindowsDirectSession(device.Id,false,procedure:"negotiation");
            while(!stop.IsCancellationRequested)
            {
                if(!permitted()||!PrivateWifiGroupOwner.RoutesUnchanged(routes))
                    throw new IOException(I18n.Diagnostic("The existing network connection has changed during Wi-Fi Direct.", "5cdcf7f832ea"));
                var state=session.Current();
                if(state.Prompt!=0||state.Phase is 2 or 3)
                    throw new IOException(I18n.Diagnostic("Windows requires a new Wi-Fi Direct pairing, and then reselect the existing pairing.", "621cc2ee5406"));
                if(state.Phase is 6 or 7||state.Failure<0)
                    throw new IOException(I18n.Diagnostic("The native Wi-Fi Direct counterpart is not connected.", "630234cf37a5"));
                if(state.Phase==5)
                {
                    if(state.DeviceId.Length>0&&state.DeviceId!=device.Id||
                        state.Name.Length>0&&!state.Name.Equals(device.Name,StringComparison.Ordinal))
                        throw new IOException(I18n.Diagnostic("The Windows device identifier does not match the confirmed counterpart.", "09d0c0679bff"));
                    var matches=state.Endpoints.Where(endpoint=>IPAddress.TryParse(endpoint.Peer,out var address)&&address.Equals(peer)).ToArray();
                    if(matches.Length>1)throw new IOException(I18n.Diagnostic("Multiple direct WLAN paths report the same remote location.", "c3532eb5a104"));
                    if(matches.Length==1)
                    {
                        var endpoint=matches[0];
                        var link=LocalLink.Select(endpoint.Adapter,endpoint.AdapterId);
                        if(!link.View.WirelessDirect||link.View.NativeAwdl||link.IsIpv6||
                            !link.Peer(peer.ToString()).Equals(peer)||!PrivateWifiGroupOwner.LocalRoutesSafe(link.Index))
                            throw new IOException(I18n.Diagnostic("The native Wi-Fi Direct path is not locally limited.", "1f0583474524"));
                        if(selected!=null&&(selected.View.Id!=link.View.Id||selected.View.Address!=link.View.Address||selected.Index!=link.Index))
                            throw new IOException(I18n.Diagnostic("The native Wi-Fi Direct address has been changed.", "a356fd138e46"));
                        Volatile.Write(ref selected,link);Volatile.Write(ref active,1);ready.TrySetResult(link);
                    }
                    else if(Volatile.Read(ref active)!=0)throw new IOException(I18n.Diagnostic("The confirmed Wi-Fi Direct endpoint has been lost.", "3d0c8301abd9"));
                }
                else if(Volatile.Read(ref active)!=0)
                    throw new IOException(I18n.Diagnostic("The native direct connection has been disconnected.", "410fae312e1b"));
                stop.Token.WaitHandle.WaitOne(150);
            }
        }
        catch(Exception error)when(error is not OutOfMemoryException)
        {ready.TrySetException(new IOException(I18n.Diagnostic("Wi-Fi Direct by device name could not be adopted.", "dfb88d916256"),error));}
        finally
        {
            Volatile.Write(ref active,0);ready.TrySetException(new IOException(I18n.Diagnostic("The native Wi-Fi Direct connection has been terminated.", "13e24aa3a884")));
            closed.TrySetResult();
        }
    }

    public bool Available(string expectedAddress)
    {
        var link=Volatile.Read(ref selected);
        if(Volatile.Read(ref active)==0||Volatile.Read(ref disposed)!=0||link==null||routes==null||link.View.Address!=expectedAddress)return false;
        try{return permitted()&&link.Available()&&PrivateWifiGroupOwner.RoutesUnchanged(routes)&&PrivateWifiGroupOwner.LocalRoutesSafe(link.Index);}
        catch(Exception error)when(error is not OutOfMemoryException){return false;}
    }
    public async ValueTask DisposeAsync()
    {
        if(Interlocked.Exchange(ref disposed,1)!=0)return;
        await stop.CancelAsync().ConfigureAwait(false);
        await closed.Task.ConfigureAwait(false);
        _=ready.Task.Exception;
        stop.Dispose();
    }
}
