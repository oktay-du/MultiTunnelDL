using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

// Native Wi-Fi Direct legacy GO, with its own lifetime and identified
// virtual local interface. No hosted-network, ICS, DNS, VPN or firewall API
// is used. The only peer is admitted after the exact BLE handover.
internal sealed class PrivateWifiGroupOwner:IAsyncDisposable
{
    [UnmanagedFunctionPointer(CallingConvention.StdCall,CharSet=CharSet.Unicode)]
    private delegate int OpenNative(string ssid,string password,out nint handle);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int ArmNative(nint handle);
    [UnmanagedFunctionPointer(CallingConvention.StdCall,CharSet=CharSet.Unicode)]
    private delegate int PollNative(nint handle,out int publication,out int phase,out int error,
        [Out] StringBuilder local,int localCapacity,[Out] StringBuilder remote,int remoteCapacity,
        [Out] StringBuilder adapter,int adapterCapacity);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CloseNative(nint handle);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int RoutesNative(uint index,out int safe);

    private readonly PrivateWifiCard selected;
    private readonly CancellationTokenSource stop;
    private readonly Func<bool> permitted;
    private readonly TaskCompletionSource<LocalLink> ready=new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource armedReady=new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<IPAddress> peer=new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource closed=new(TaskCreationOptions.RunContinuationsAsynchronously);
    private LocalLink? link;
    private int armed,available,disposed;
    private string? mac;
    internal string Ssid{get;}="DIRECT-"+Convert.ToHexString(RandomNumberGenerator.GetBytes(2))+"-MTDL-"+Convert.ToHexString(RandomNumberGenerator.GetBytes(3));
    internal string Password{get;}=Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(12));
    internal MtaProtocol.Credentials Credentials=>new(Ssid,Password,mac??throw new IOException(I18n.Diagnostic("The WLAN group address is missing.", "4936acbf9121")),1,
        Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(2)),null);
    internal bool Available=>Volatile.Read(ref available)!=0&&!stop.IsCancellationRequested;

    private PrivateWifiGroupOwner(PrivateWifiCard selected,Func<bool> permitted,CancellationToken token)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        this.selected=selected;this.permitted=permitted;
        stop=CancellationTokenSource.CreateLinkedTokenSource(token);
        var thread=new Thread(Run){IsBackground=true,Name="MultiTunnelDL WLAN group owners"};
        thread.SetApartmentState(ApartmentState.MTA);thread.Start();
    }
    internal static async Task<(PrivateWifiGroupOwner Group,LocalLink Link)> Start(PrivateWifiCard selected,Func<bool> allowed,CancellationToken token)
    {
        OfflineTestGuard.RequireLive("Private WLAN group start");
        var owner=new PrivateWifiGroupOwner(selected,allowed,token);
        try
        {
            var link=await owner.ready.Task.WaitAsync(TimeSpan.FromSeconds(20),token).ConfigureAwait(false);
            return (owner,link);
        }
        catch{await owner.DisposeAsync().ConfigureAwait(false);throw;}
    }
    internal async Task Arm(CancellationToken token)
    {
        if(!Available)throw new IOException(I18n.Diagnostic("The private WLAN group was terminated.", "6210e22672a4"));
        Interlocked.Exchange(ref armed,1);
        await armedReady.Task.WaitAsync(TimeSpan.FromSeconds(5),token).ConfigureAwait(false);
    }
    internal Task<IPAddress> Peer(CancellationToken token)=>peer.Task.WaitAsync(TimeSpan.FromSeconds(90),token);
    internal bool MatchesKnownPeer(IPAddress expected)=>!peer.Task.IsCompletedSuccessfully||peer.Task.Result.Equals(expected);

    private static string Stamp(NetworkInterface item)
    {
        var properties=item.GetIPProperties();
        return item.Id+"|"+string.Join(',',properties.UnicastAddresses.Select(address=>address.Address+"/"+address.PrefixLength).Order(StringComparer.Ordinal))+
            "|"+string.Join(',',properties.GatewayAddresses.Select(gateway=>gateway.Address.ToString()).Order(StringComparer.Ordinal))+
            "|"+string.Join(',',properties.DnsAddresses.Select(address=>address.ToString()).Order(StringComparer.Ordinal));
    }
    internal static Dictionary<string,string> ExistingRoutes()
    {
        OfflineTestGuard.RequireLive();
        return NetworkInterface.GetAllNetworkInterfaces()
        .Where(item=>item.OperationalStatus==OperationalStatus.Up&&item.NetworkInterfaceType!=NetworkInterfaceType.Loopback&&
            (item.NetworkInterfaceType==NetworkInterfaceType.Tunnel||item.GetIPProperties().GatewayAddresses.Any(gateway=>Meaningful(gateway.Address))))
        .ToDictionary(item=>item.Id,Stamp,StringComparer.OrdinalIgnoreCase);
    }
    internal static bool RoutesUnchanged(Dictionary<string,string> original)
    {
        var current=ExistingRoutes();
        return current.Count==original.Count&&original.All(item=>current.TryGetValue(item.Key,out string? stamp)&&stamp==item.Value);
    }
    internal static void RequireRouteInspection()=>_=LocalVision.Function<RoutesNative>("WifiDirectLegacyRoutesSafe");
    internal static bool LocalRoutesSafe(int interfaceIndex)
    {
        if(interfaceIndex<=0)return false;
        var check=LocalVision.Function<RoutesNative>("WifiDirectLegacyRoutesSafe");
        WindowsDevices.Check(check((uint)interfaceIndex,out int safe));
        return safe==1;
    }
    private static bool Meaningful(IPAddress address)=>!address.Equals(IPAddress.Any)&&!address.Equals(IPAddress.IPv6Any);
    private static string? SafeMac(LocalLinkAdapter view,RoutesNative routes)
    {
        OfflineTestGuard.RequireLive();
        var adapter=NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(item=>item.Id.Equals(view.Id,StringComparison.OrdinalIgnoreCase));
        if(adapter==null||adapter.OperationalStatus!=OperationalStatus.Up)return null;
        var props=adapter.GetIPProperties();
        if(props.GatewayAddresses.Any(gateway=>Meaningful(gateway.Address))||props.DnsAddresses.Any(Meaningful))return null;
        WindowsDevices.Check(routes((uint)view.InterfaceIndex,out int safe));
        if(safe!=1)return null;
        byte[] bytes=adapter.GetPhysicalAddress().GetAddressBytes();
        return bytes.Length==6&&bytes.Any(value=>value!=0)?string.Join(':',bytes.Select(value=>value.ToString("x2",CultureInfo.InvariantCulture))):null;
    }
    private void Run()
    {
        nint handle=0;CloseNative? close=null;Exception? failure=null;
        try
        {
            var radio=PrivateWifiGroup.RequireOwner(selected.Id);
            if(radio.Id!=selected.Id||!permitted()||stop.IsCancellationRequested)throw new OperationCanceledException(stop.Token);
            var baseline=LocalLink.Adapters().Select(item=>(item.Id,item.Address)).ToHashSet();
            var originalRoutes=ExistingRoutes();
            var open=LocalVision.Function<OpenNative>("WifiDirectLegacyGroupOpen");
            var poll=LocalVision.Function<PollNative>("WifiDirectLegacyGroupPoll");
            var arm=LocalVision.Function<ArmNative>("WifiDirectLegacyGroupArm");
            close=LocalVision.Function<CloseNative>("WifiDirectLegacyGroupClose");
            var routes=LocalVision.Function<RoutesNative>("WifiDirectLegacyRoutesSafe");
            WindowsDevices.Check(open(Ssid,Password,out handle));
            if(handle==0)throw new IOException(I18n.Diagnostic("Windows did not create a private WLAN group.", "86a3667feef5"));
            long deadline=Environment.TickCount64+15000;bool nativeArmed=false;
            while(!stop.IsCancellationRequested&&permitted())
            {
                var local=new StringBuilder(128);var remote=new StringBuilder(128);var id=new StringBuilder(128);
                WindowsDevices.Check(poll(handle,out int publication,out int phase,out int error,
                    local,local.Capacity,remote,remote.Capacity,id,id.Capacity));
                if(publication is 2 or 3||phase==3)throw new IOException(I18n.Diagnostic("The Wi-Fi Direct group has been closed (", "bf4a91fe1c8c")+error+").");
                var currentRoutes=ExistingRoutes();
                if(originalRoutes.Any(item=>!currentRoutes.TryGetValue(item.Key,out var value)||value!=item.Value)||
                    currentRoutes.Any(item=>!originalRoutes.ContainsKey(item.Key)))
                    throw new IOException(I18n.Diagnostic("An existing network connection changed during group start.", "733fe7d62728"));
                if(publication==1&&link==null)
                {
                    var candidates=LocalLink.Adapters().Where(item=>item.WirelessDirect&&!item.NativeAwdl&&
                        IPAddress.TryParse(item.Address,out var address)&&address.AddressFamily==AddressFamily.InterNetwork&&
                        !baseline.Contains((item.Id,item.Address))).ToArray();
                    if(candidates.Length>1)throw new IOException(I18n.Diagnostic("The newly created WLAN group adapter is not unique.", "5bcd44d24c8e"));
                    if(candidates.Length==1&&SafeMac(candidates[0],routes) is {} hardware)
                    {
                        mac=hardware;link=LocalLink.Select(candidates[0].Address,candidates[0].Id);
                        Volatile.Write(ref available,1);ready.TrySetResult(link);
                    }
                }
                if(link==null&&Environment.TickCount64>=deadline)throw new IOException("No isolated WLAN group adapter without gateway and DNS is available.");
                if(link!=null)
                {
                    if(publication!=1||!link.Available()||SafeMac(link.View,routes)!=mac)
                        throw new IOException(I18n.Diagnostic("The WLAN group interface has been changed.", "fb7e0280fd57"));
                    if(Volatile.Read(ref armed)!=0&&!nativeArmed)
                    {
                        WindowsDevices.Check(arm(handle));nativeArmed=true;armedReady.TrySetResult();
                    }
                    if(nativeArmed&&phase==2&&remote.Length>0)
                    {
                        if(!Guid.TryParse(id.ToString(),out var observed)||!Guid.TryParse(link.View.Id,out var expected)||observed!=expected||
                            !IPAddress.TryParse(local.ToString(),out var address)||!address.Equals(link.Address))
                            throw new IOException(I18n.Diagnostic("The MTA receiver is not a member of the confirmed WLAN group adapter.", "03eeb1e489e1"));
                        var selectedPeer=link.Peer(remote.ToString());
                        if(peer.Task.IsCompletedSuccessfully&&!peer.Task.Result.Equals(selectedPeer))
                            throw new IOException(I18n.Diagnostic("The WLAN group receiver was changed.", "3ab5530fef19"));
                        peer.TrySetResult(selectedPeer);
                    }
                }
                if(stop.Token.WaitHandle.WaitOne(150))break;
            }
            failure=new OperationCanceledException(I18n.Diagnostic("The confirmed WLAN group has been terminated.", "c834694ac613"));
        }
        catch(Exception error)when(error is not OutOfMemoryException){failure=error;}
        finally
        {
            Volatile.Write(ref available,0);
            if(handle!=0&&close!=null)
            {
                try{WindowsDevices.Check(close(handle));}
                catch(Exception error)when(error is not OutOfMemoryException){failure??=error;}
            }
            failure??=new IOException(I18n.Diagnostic("The private WLAN group was terminated.", "6210e22672a4"));
            ready.TrySetException(failure);armedReady.TrySetException(failure);peer.TrySetException(failure);
            closed.TrySetResult();
        }
    }
    public async ValueTask DisposeAsync()
    {
        if(Interlocked.Exchange(ref disposed,1)==0)
        {
            await stop.CancelAsync().ConfigureAwait(false);
            await closed.Task.ConfigureAwait(false);
            foreach(var task in new Task[]{ready.Task,armedReady.Task,peer.Task})if(task.IsFaulted)_=task.Exception;
            stop.Dispose();
        }
        else await closed.Task.ConfigureAwait(false);
    }
}