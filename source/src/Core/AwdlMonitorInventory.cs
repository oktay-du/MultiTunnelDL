using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace MultiTunnelDL.Core;

public sealed record AwdlMonitorCard(string InterfaceId,string Name,string Mac,int Channel);

// Query only existing WLAN operation mode and channel. The app never changes
// a WLAN adapter to monitor mode or selects a radio channel for this backend.
internal static class AwdlMonitorInventory
{
    private const uint MonitorMode=0x80000000;
    private const int ChannelNumber=8,OperationMode=12,InterfaceStateDisconnected=4;
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    private struct WirelessInterface
    {
        internal Guid Id;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=256)]internal string Description;
        internal uint State;
    }
    private sealed class WlanHandle:SafeHandleZeroOrMinusOneIsInvalid
    {
        public WlanHandle():base(true){}
        protected override bool ReleaseHandle()=>WlanCloseHandle(handle,0)==0;
    }
    [DllImport("wlanapi.dll",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint WlanOpenHandle(uint version,nint reserved,out uint negotiated,out WlanHandle handle);
    [DllImport("wlanapi.dll",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint WlanCloseHandle(nint handle,nint reserved);
    [DllImport("wlanapi.dll",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint WlanEnumInterfaces(WlanHandle handle,nint reserved,out nint list);
    [DllImport("wlanapi.dll",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint WlanQueryInterface(WlanHandle handle,ref Guid id,int opcode,nint reserved,out uint size,out nint data,out int type);
    [DllImport("wlanapi.dll",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern void WlanFreeMemory(nint memory);
    private static uint? Query(WlanHandle handle,Guid id,int opcode)
    {
        if(WlanQueryInterface(handle,ref id,opcode,0,out uint size,out nint data,out _)!=0)return null;
        try{return data!=0&&size==4?unchecked((uint)Marshal.ReadInt32(data)):null;}
        finally{if(data!=0)WlanFreeMemory(data);}
    }
    internal static string LibraryPath=>Path.Combine(Environment.SystemDirectory,"Npcap","wpcap.dll");
    internal static string PacketPath=>Path.Combine(Environment.SystemDirectory,"Npcap","Packet.dll");
    internal static AwdlMonitorCard[] Cards()
    {
        if(!OperatingSystem.IsWindows())return [];
        uint error=WlanOpenHandle(2,0,out _,out var handle);
        using(handle)
        {
            if(error!=0||handle.IsInvalid||WlanEnumInterfaces(handle,0,out nint list)!=0)return [];
            try
            {
                int count=Marshal.ReadInt32(list),size=Marshal.SizeOf<WirelessInterface>();
                if(count is <0 or >128)return [];
                OfflineTestGuard.RequireLive();
                var adapters=NetworkInterface.GetAllNetworkInterfaces();
                var result=new List<AwdlMonitorCard>();
                for(int index=0;index<count;index++)
                {
                    var item=Marshal.PtrToStructure<WirelessInterface>(list+8+index*size);
                    if(item.State!=InterfaceStateDisconnected||Query(handle,item.Id,OperationMode)!=MonitorMode)continue;
                    uint? channel=Query(handle,item.Id,ChannelNumber);
                    if(channel is not (6 or 44 or 149))continue;
                    var nic=adapters.FirstOrDefault(value=>Guid.TryParse(value.Id,out var id)&&id==item.Id);
                    if(nic==null||nic.NetworkInterfaceType!=NetworkInterfaceType.Wireless80211)continue;
                    var properties=nic.GetIPProperties();
                    if(properties.GatewayAddresses.Any(value=>!value.Address.Equals(System.Net.IPAddress.Any)&&!value.Address.Equals(System.Net.IPAddress.IPv6Any))||
                        properties.UnicastAddresses.Any(value=>value.Address.AddressFamily==System.Net.Sockets.AddressFamily.InterNetwork||
                            value.Address.AddressFamily==System.Net.Sockets.AddressFamily.InterNetworkV6&&!value.Address.IsIPv6LinkLocal))continue;
                    byte[] mac=nic.GetPhysicalAddress().GetAddressBytes();
                    if(mac.Length!=6||!AwdlMac.Read(mac).Unicast)continue;
                    result.Add(new(item.Id.ToString("D"),TvLibrary.Title(item.Description,160),AwdlMac.Read(mac).ToString(),(int)channel.Value));
                }
                return result.ToArray();
            }
            finally{if(list!=0)WlanFreeMemory(list);}
        }
    }
    internal static AwdlMonitorCard Require(string id,int channel)
    {
        if(!Guid.TryParse(id,out var parsed))throw new FormatException(I18n.Diagnostic("Select an existing dedicated monitor radio card.", "9391023c1852"));
        var card=Cards().FirstOrDefault(value=>Guid.Parse(value.InterfaceId)==parsed&&value.Channel==channel);
        return card??throw new IOException(I18n.Diagnostic("The selected WLAN card is not available in the already set up monitor mode on the confirmed channel.", "bb7b17a9d01e"));
    }
}
