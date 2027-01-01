using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace MultiTunnelDL.Core;

public sealed record PrivateWifiCard(string Id,string Name,string Description,string? Address,bool Ready,string? Issue);
internal sealed class PrivateWifiGroup:INearbyDirectLease
{
    private const int InterfaceDisconnected=4,InterfaceConnected=1,CurrentConnection=7,InterfaceState=6;
    private const int TemporaryProfile=1,Infrastructure=1;
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    private struct InterfaceRow
    {
        internal Guid Id;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=256)]internal string Description;
        internal int State;
    }
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    private struct ConnectParameters
    {
        internal int Mode;
        [MarshalAs(UnmanagedType.LPWStr)]internal string Profile;
        internal nint Ssid,BssidList;
        internal int Bss;
        internal uint Flags;
    }
    private sealed class WlanHandle:SafeHandleZeroOrMinusOneIsInvalid
    {
        public WlanHandle():base(true){}
        protected override bool ReleaseHandle()=>WlanCloseHandle(handle,0)==0;
    }
    [DllImport("wlanapi.dll",ExactSpelling=true),DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint WlanOpenHandle(uint version,nint reserved,out uint negotiated,out WlanHandle handle);
    [DllImport("wlanapi.dll",ExactSpelling=true),DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint WlanCloseHandle(nint handle,nint reserved);
    [DllImport("wlanapi.dll",ExactSpelling=true),DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint WlanEnumInterfaces(WlanHandle handle,nint reserved,out nint list);
    [DllImport("wlanapi.dll",ExactSpelling=true),DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint WlanQueryInterface(WlanHandle handle,ref Guid id,int opcode,nint reserved,out uint size,out nint data,out int type);
    [DllImport("wlanapi.dll",ExactSpelling=true),DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern void WlanFreeMemory(nint memory);
    [DllImport("wlanapi.dll",ExactSpelling=true,CharSet=CharSet.Unicode),DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint WlanConnect(WlanHandle handle,ref Guid id,ref ConnectParameters parameters,nint reserved);
    [DllImport("wlanapi.dll",ExactSpelling=true),DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint WlanDisconnect(WlanHandle handle,ref Guid id,nint reserved);
    private readonly WlanHandle handle;
    private readonly Guid adapter;
    private readonly string profile;
    private readonly byte[] ssid;
    private int disposed,routeIndex;
    private readonly Dictionary<string,string> originalRoutes;

    private PrivateWifiGroup(WlanHandle handle,Guid adapter,string profile,byte[] ssid)
    {this.handle=handle;this.adapter=adapter;this.profile=profile;this.ssid=ssid;originalRoutes=PrivateWifiGroupOwner.ExistingRoutes();}
    private static bool Meaningful(IPAddress ip)=>!ip.Equals(IPAddress.Any)&&!ip.Equals(IPAddress.IPv6Any);
    private static NetworkInterface? Nic(Guid id)
    {
        OfflineTestGuard.RequireLive();
        return NetworkInterface.GetAllNetworkInterfaces()
        .FirstOrDefault(item=>Guid.TryParse(item.Id,out var value)&&value==id);
    }
    private static string? SafeAddress(NetworkInterface item)
    {
        if (!OperatingSystem.IsWindows()) return null;
        var properties=item.GetIPProperties();
        if(properties.GetIPv4Properties()?.IsDhcpEnabled!=false||properties.GatewayAddresses.Any(gateway=>Meaningful(gateway.Address))||
            properties.DnsAddresses.Any(Meaningful))return null;
        var addresses=properties.UnicastAddresses.Where(value=>value.Address.AddressFamily==AddressFamily.InterNetwork&&
            LocalLink.Private(value.Address)&&value.PrefixLength is >=1 and <=30).ToArray();
        return addresses.Length==1?addresses[0].Address.ToString():null;
    }
    private static PrivateWifiCard[] Cards(WlanHandle handle,bool owner=false)
    {
        if(WlanEnumInterfaces(handle,0,out nint list)!=0||list==0)return [];
        try
        {
            int count=Marshal.ReadInt32(list),size=Marshal.SizeOf<InterfaceRow>();
            if(count is <0 or >128)return [];
            var cards=new List<PrivateWifiCard>();
            for(int index=0;index<count;index++)
            {
                var row=Marshal.PtrToStructure<InterfaceRow>(list+8+index*size);
                var item=Nic(row.Id);
                if(item?.NetworkInterfaceType!=NetworkInterfaceType.Wireless80211)continue;
                string? address=SafeAddress(item);
                bool ready=row.State==InterfaceDisconnected&&(owner||address!=null);
                cards.Add(new(row.Id.ToString("D"),item.Name,row.Description,address,ready,
                    row.State!=InterfaceDisconnected?"The WLAN adapter is already in use.":
                    !owner&&address==null?"Separate adapter requires an existing private IPv4 address, without DHCP, gateway or DNS.":null));
            }
            return cards.ToArray();
        }
        finally{WlanFreeMemory(list);}
    }
    internal static PrivateWifiCard[] Cards()
    {
        if(!OperatingSystem.IsWindows())return [];
        uint error=WlanOpenHandle(2,0,out _,out var handle);
        using(handle)return error==0&&!handle.IsInvalid?Cards(handle):[];
    }
    internal static PrivateWifiCard[] OwnerCards()
    {
        if(!OperatingSystem.IsWindows())return [];
        uint error=WlanOpenHandle(2,0,out _,out var handle);
        using(handle)
        {
            if(error!=0||handle.IsInvalid)return [];
            var cards=Cards(handle,owner:true);
            // The Windows autonomous GO API cannot select a physical radio.
            // Use it only when the Windows WLAN service exposes a single
            // idle physical radio and no existing Wi-Fi Direct IPv4 group.
            bool direct=LocalLink.Adapters().Any(item=>item.WirelessDirect&&!item.NativeAwdl&&
                IPAddress.TryParse(item.Address,out var address)&&address.AddressFamily==AddressFamily.InterNetwork);
            if(cards.Length!=1||direct)
                return cards.Select(card=>card with{Ready=false,Issue=direct?"An existing direct WLAN link is active.":
                    "Windows cannot clearly set the physical Wi-Fi card for this group."}).ToArray();
            return cards;
        }
    }
    internal static PrivateWifiCard RequireOwner(string id)
    {
        if(!Guid.TryParse(id,out var selected))throw new FormatException(I18n.Diagnostic("Select the free WLAN group adapter.", "a6c6dbb85b86"));
        return OwnerCards().SingleOrDefault(card=>card.Ready&&Guid.Parse(card.Id)==selected)
            ??throw new IOException(I18n.Diagnostic("No clearly free WLAN adapter available for group start.", "166756f16cfd"));
    }
    internal static PrivateWifiCard Require(string raw)
    {
        if(!Guid.TryParse(raw,out var id))throw new FormatException(I18n.Diagnostic("Select Dedicated WLAN adapters.", "6417af554bb4"));
        return Cards().SingleOrDefault(card=>card.Ready&&Guid.Parse(card.Id)==id)
            ??throw new IOException(I18n.Diagnostic("No suitably prepared, unused WLAN adapter is available.", "2054007ce683"));
    }
    private static string Xml(string profile,string ssid,string password)
    {
        string name=SecurityElement.Escape(profile)!,key=SecurityElement.Escape(password)!;
        string hex=Convert.ToHexString(Encoding.UTF8.GetBytes(ssid));
        string keyType=password.Length==64?"networkKey":"passPhrase";
        return $"""
            <WLANProfile xmlns="http://www.microsoft.com/networking/WLAN/profile/v1">
            <name>{name}</name><SSIDConfig><SSID><hex>{hex}</hex></SSID></SSIDConfig>
            <connectionType>ESS</connectionType><connectionMode>manual</connectionMode>
            <MSM><security><authEncryption><authentication>WPA2PSK</authentication>
            <encryption>AES</encryption><useOneX>false</useOneX></authEncryption>
            <sharedKey><keyType>{keyType}</keyType><protected>false</protected><keyMaterial>{key}</keyMaterial></sharedKey>
            </security></MSM></WLANProfile>
            """;
    }
    private int State()
    {
        Guid id=adapter;
        if(WlanQueryInterface(handle,ref id,InterfaceState,0,out uint size,out nint data,out _)!=0)return -1;
        try{return data!=0&&size==4?Marshal.ReadInt32(data):-1;}
        finally{if(data!=0)WlanFreeMemory(data);}
    }
    private (string Name,byte[] Ssid)? Connected()
    {
        Guid id=adapter;
        if(WlanQueryInterface(handle,ref id,CurrentConnection,0,out uint size,out nint data,out _)!=0)return null;
        try
        {
            // WLAN_CONNECTION_ATTRIBUTES: interface state, connection mode,
            // WCHAR profile[256], then WLAN_ASSOCIATION_ATTRIBUTES with DOT11_SSID.
            if(data==0||size<556||Marshal.ReadInt32(data)!=InterfaceConnected)return null;
            string name=(Marshal.PtrToStringUni(data+8,256)??"").TrimEnd('\0');
            int length=Marshal.ReadInt32(data+520);
            if(length is <1 or >32)return null;
            byte[] value=new byte[length];Marshal.Copy(data+524,value,0,length);
            return (name,value);
        }
        finally{if(data!=0)WlanFreeMemory(data);}
    }
    private bool OwnsCurrent()
    {
        var value=Connected();
        return value.HasValue&&value.Value.Name==profile&&value.Value.Ssid.AsSpan().SequenceEqual(ssid);
    }
    bool INearbyDirectLease.Available(string expectedAddress)=>Available(expectedAddress);
    internal bool Available(string expectedAddress)
    {
        if(Volatile.Read(ref disposed)!=0)return false;
        try{return OwnsCurrent()&&Nic(adapter) is {} item&&SafeAddress(item)==expectedAddress&&
            PrivateWifiGroupOwner.RoutesUnchanged(originalRoutes)&&PrivateWifiGroupOwner.LocalRoutesSafe(routeIndex);}
        catch(Exception error)when(error is NetworkInformationException or IOException or System.Runtime.InteropServices.COMException or EntryPointNotFoundException or DllNotFoundException){return false;}
    }
    internal static async Task<(PrivateWifiGroup Group,LocalLink Link)> Connect(PrivateWifiCard selected,string group,string password,
        Func<bool> allowed,CancellationToken token)
    {
        OfflineTestGuard.RequireLive("Private WLAN group");
        byte[] name=Encoding.UTF8.GetBytes(group);
        if(!group.StartsWith("DIRECT-",StringComparison.OrdinalIgnoreCase)||name.Length is <8 or >32||
            group.Any(char.IsControl)||password.Length is <8 or >64||password.Any(character=>character<' '||character>'~')||
            password.Length==64&&!password.All(char.IsAsciiHexDigit))
            throw new FormatException(I18n.Diagnostic("Invalid WLAN direct group data.", "1a7ebd169ced"));
        if(!allowed())throw new OperationCanceledException(token);
        PrivateWifiGroupOwner.RequireRouteInspection();
        uint error=WlanOpenHandle(2,0,out _,out var handle);
        if(error!=0||handle.IsInvalid){handle.Dispose();throw new IOException(I18n.Diagnostic("Windows Wi-Fi service is not available.", "396b474834e5"));}
        Guid adapter=Guid.Parse(selected.Id);
        string profile="MultiTunnelDL-"+Guid.NewGuid().ToString("N");
        PrivateWifiGroup lease;
        try{lease=new PrivateWifiGroup(handle,adapter,profile,name);}
        catch{handle.Dispose();throw;}
        try
        {
            var current=Cards(handle).SingleOrDefault(card=>Guid.Parse(card.Id)==adapter);
            if(current?.Ready!=true||current.Address!=selected.Address||!allowed())
                throw new IOException(I18n.Diagnostic("The confirmed separate WLAN adapter has been changed.", "dcf6f263fa38"));
            var parameters=new ConnectParameters{Mode=TemporaryProfile,Profile=Xml(profile,group,password),Bss=Infrastructure};
            error=WlanConnect(handle,ref adapter,ref parameters,0);
            parameters.Profile="";
            if(error!=0)throw new IOException(I18n.Diagnostic("Windows has rejected the temporary WLAN direct connection (", "da1760629389")+error+").");
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);deadline.CancelAfter(TimeSpan.FromSeconds(35));
            while(true)
            {
                deadline.Token.ThrowIfCancellationRequested();
                if(!allowed())throw new OperationCanceledException(deadline.Token);
                if(!PrivateWifiGroupOwner.RoutesUnchanged(lease.originalRoutes))throw new IOException(I18n.Diagnostic("The existing Internet connection has changed during the WLAN group connection.", "c28ee306be80"));
                var connection=lease.Connected();
                if(connection.HasValue)
                {
                    if(!lease.OwnsCurrent())throw new IOException(I18n.Diagnostic("The separate adapter was connected elsewhere.", "5c380ffc5381"));
                    if(Nic(adapter) is not {} item||SafeAddress(item)!=selected.Address)
                        throw new IOException(I18n.Diagnostic("The WLAN group has an unexpected address or gateway configuration.", "f4529be8234c"));
                    try
                    {
                        var link=LocalLink.Select(selected.Address,selected.Id);
                        if(!PrivateWifiGroupOwner.LocalRoutesSafe(link.Index))
                            throw new FormatException(I18n.Diagnostic("The WLAN group has a non-local route.", "61981bc6a1a7"));
                        lease.routeIndex=link.Index;return (lease,link);
                    }
                    catch(IOException){}
                }
                await Task.Delay(250,deadline.Token).ConfigureAwait(false);
            }
        }
        catch{await lease.DisposeAsync().ConfigureAwait(false);throw;}
    }
    public async ValueTask DisposeAsync()
    {
        if(Interlocked.Exchange(ref disposed,1)!=0)return;
        try
        {
            // A connection started by another application is never disconnected.
            // Allow a pending association to settle before checking the unique temporary profile.
            for(int attempt=0;attempt<50;attempt++)
            {
                if(OwnsCurrent()){Guid id=adapter;_=WlanDisconnect(handle,ref id,0);break;}
                int state=State();
                if(state == InterfaceDisconnected || state == InterfaceConnected || state == -1)break;
                await Task.Delay(200).ConfigureAwait(false);
            }
        }
        finally{handle.Dispose();}
    }
}
