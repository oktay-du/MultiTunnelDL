using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace MultiTunnelDL.Core;

public sealed record AirDropRadioCard(string Name,string HardwareId,string DriverService,int? Problem,
    string Family,string ProviderStatus);
public sealed record AirDropRadioStatus(string State,LocalLinkAdapter[] AwdlInterfaces,AirDropRadioCard[] Cards,string Reference,
    AwdlProviderStatus? Provider=null);
public sealed record NativeAwdlCard(string InstanceId,string Name,string HardwareId,string Family,string DriverService,
    int? Problem,string Helper,string FirmwareOption,string? ChipOption=null);

// Only reads the Plug and Play inventory. No installer, service control,
// binding operation or diagnostic packets are involved.
internal static partial class WindowsRadioInventory
{
    private sealed class DeviceSet:SafeHandleZeroOrMinusOneIsInvalid
    {
        public DeviceSet():base(true){}
        protected override bool ReleaseHandle()=>SetupDiDestroyDeviceInfoList(handle);
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceInfo
    {
        internal uint Size;
        internal Guid Class;
        internal uint Instance;
        internal UIntPtr Reserved;
    }
    [DllImport("setupapi.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
    private static extern DeviceSet SetupDiGetClassDevsW(ref Guid cls,string? enumerator,nint window,uint flags);
    [DllImport("setupapi.dll",SetLastError=true,ExactSpelling=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiEnumDeviceInfo(DeviceSet set,uint index,ref DeviceInfo info);
    [DllImport("setupapi.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiGetDeviceInstanceIdW(DeviceSet set,ref DeviceInfo info,StringBuilder id,uint capacity,out uint required);
    [DllImport("setupapi.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiGetDeviceRegistryPropertyW(DeviceSet set,ref DeviceInfo info,uint property,out uint type,
        [Out] byte[]? data,uint size,out uint required);
    [DllImport("setupapi.dll",SetLastError=true,ExactSpelling=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiDestroyDeviceInfoList(nint set);
    [DllImport("cfgmgr32.dll",ExactSpelling=true)]
    private static extern uint CM_Get_DevNode_Status(out uint status,out uint problem,uint device,uint flags);
    private static string[] Property(DeviceSet set,ref DeviceInfo info,uint property)
    {
        bool ready=SetupDiGetDeviceRegistryPropertyW(set,ref info,property,out _,null,0,out uint size);
        if(!ready && Marshal.GetLastWin32Error()!=122 || size==0 || size>65536 || (size&1)!=0)return [];
        var bytes=new byte[(int)size];
        if(!SetupDiGetDeviceRegistryPropertyW(set,ref info,property,out uint type,bytes,size,out uint copied) ||
            copied>size || (copied&1)!=0 || type is not (1 or 7))return [];
        return Encoding.Unicode.GetString(bytes,0,(int)copied).Split('\0',StringSplitOptions.RemoveEmptyEntries);
    }
    [GeneratedRegex(@"^PCI\\VEN_([0-9A-F]{4})&DEV_([0-9A-F]{4})(?:&SUBSYS_([0-9A-F]{8}))?(?:&|$)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant)]
    private static partial Regex Pci();
    [GeneratedRegex(@"^USB\\VID_([0-9A-F]{4})&PID_([0-9A-F]{4})(?:&MI_([0-9A-F]{2}))?(?:&|$)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant)]
    private static partial Regex Usb();
    private sealed record Card(string Family,string Status);
    private static Card? Identify(string hardware,string description,out string id)
    {
        id="";
        var pci=Pci().Match(hardware);var usb=Usb().Match(hardware);
        if(!pci.Success && !usb.Success)return null;
        var match=pci.Success?pci:usb;
        string vendor=match.Groups[1].Value.ToUpperInvariant(),device=match.Groups[2].Value.ToUpperInvariant();
        string sub=match.Groups[3].Value.ToUpperInvariant();
        id=(pci.Success?"PCI ":"USB ")+vendor+":"+device+(sub==""?"":pci.Success?" / "+sub:" / MI_"+sub);
        if(usb.Success)
        {
            if(vendor=="2357" && device=="0150")return new("RTL8832CU / RTL8852CU","Dokumentierter USB-On-Demand-Backend");
            if(vendor=="0BDA" && device=="C820" && sub=="02")return new("RTL8821CU","Experimenteller USB-On-Demand-Backend");
            if(vendor=="0BDA" && device=="C811")return new("RTL8811CU","Experimenteller USB-On-Demand-Backend");
            return null;
        }
        if(vendor=="8086")
        {
            if(device is "02F0" or "06F0" or "34F0" or "3DF0" or "4DF0" or "43F0" or "A0F0")
                return new("Intel Qu/QuZ CNVi (AX201/AC)","Documented backend; radio module/firmware dependent");
            if(device=="2723")return new("Intel AX200","Documented backend");
            if(device=="2725")return new("Intel AX210","Documented backend");
            if(device is "7AF0" or "7A70" or "51F0" or "51F1" or "54F0" or "7F70")
                return new("Intel So CNVi (AX211/AX411/AX203)","Documented backend; radio module/firmware dependent");
            if(device is "7740" or "7E40" or "272B" or "A840" or "E440")
                return new("Intel Arrow/Meteor/Lunar/Panther Lake / BE200","Hardware variants documented; experimental");
            if(device is "2729" or "2726" or "2720" or "2526" or "9DF0" or "A370" or "3165")
                return new("Intel Wi-Fi","AWDL backend missing or planned");
        }
        if(vendor=="10EC")
        {
            if(device=="C852")return new("Realtek RTL8852CE","Dokumentierter On-Demand-Backend");
            if(device is "B852" or "B85B" or "C822" or "C821" or "8922")
                return new("Realtek "+device,"Experimenteller On-Demand-Backend");
            if(device is "B851" or "8852")return new("Realtek "+device,"AWDL backend planned");
        }
        if(vendor=="14C3" && (device is "7920" or "7921" or "7922" or "7925" or "7902" or "7927" or "6639" or "0738" or "0608" or "0616" or "0717"))
            return new("MediaTek / AMD "+device,"Documented radio family; check exact firmware and card");
        if(description.Contains("Wi-Fi",StringComparison.OrdinalIgnoreCase) ||
            description.Contains("WLAN",StringComparison.OrdinalIgnoreCase) ||
            description.Contains("Wireless",StringComparison.OrdinalIgnoreCase) ||
            description.Contains("802.11",StringComparison.OrdinalIgnoreCase))
            return new("WLAN "+vendor+":"+device,"No associated AWDL backend");
        return null;
    }
    internal static AirDropRadioStatus AirDrop()
    {
        var active=LocalLink.Adapters().Where(NativeAwdlProvider.IsLink).ToArray();
        var cls=new Guid("4d36e972-e325-11ce-bfc1-08002be10318"); // Net setup class
        using var set=SetupDiGetClassDevsW(ref cls,null,0,2); // DIGCF_PRESENT
        if(set.IsInvalid)throw new Win32Exception(Marshal.GetLastWin32Error());
        var cards=new List<AirDropRadioCard>();
        for(uint index=0;index<1024;index++)
        {
            var info=new DeviceInfo{Size=(uint)Marshal.SizeOf<DeviceInfo>()};
            if(!SetupDiEnumDeviceInfo(set,index,ref info))
            {
                int error=Marshal.GetLastWin32Error();
                if(error==259)break;
                throw new Win32Exception(error);
            }
            string name=Property(set,ref info,0x0c).FirstOrDefault()??Property(set,ref info,0).FirstOrDefault()??"Network device";
            string driver=Property(set,ref info,4).FirstOrDefault()??"";
            var hardwareIds=Property(set,ref info,1);
            foreach(string hardware in hardwareIds)
            {
                var card=Identify(hardware,name,out string id);
                if(card==null)continue;
                int? problem=null;
                if(CM_Get_DevNode_Status(out uint status,out uint code,info.Instance,0)==0 && (status&0x400)!=0)problem=(int)code;
                cards.Add(new(TvLibrary.Title(name,160),id,TvLibrary.Title(driver,120),problem,card.Family,card.Status));
                break;
            }
        }
        var provider=NativeAwdlProvider.ReadStatus(CancellationToken.None).GetAwaiter().GetResult();
        string readiness=active.Length>0?"awdl-link-present":provider.State=="radio-on"?"radio-without-ipv6":
            cards.Count>0?"radio-detected":"no-awdl-link";
        return new(readiness,active,cards.DistinctBy(card=>(card.Name,card.HardwareId)).ToArray(),
            "https://github.com/zheznanohana/nekodrop/blob/main/docs/COMPATIBILITY.md",provider);
    }

    // Only cards already bound to the dedicated register-proxy driver.
    // Ordinary WLAN adapters cannot be selected for an automatic launch.
    internal static NativeAwdlCard[] DedicatedAwdlCards()
    {
        if(!OperatingSystem.IsWindows())return [];
        var cls=new Guid("42c93386-3172-4834-9a73-d5dbe38443f8");
        using var set=SetupDiGetClassDevsW(ref cls,null,0,2);
        if(set.IsInvalid)throw new Win32Exception(Marshal.GetLastWin32Error());
        var cards=new List<NativeAwdlCard>();
        for(uint i=0;i<256;i++)
        {
            var info=new DeviceInfo{Size=(uint)Marshal.SizeOf<DeviceInfo>()};
            if(!SetupDiEnumDeviceInfo(set,i,ref info))
            {
                int error=Marshal.GetLastWin32Error();if(error==259)break;throw new Win32Exception(error);
            }
            string name=Property(set,ref info,0x0c).FirstOrDefault()??Property(set,ref info,0).FirstOrDefault()??"AWDL-Funkkarte";
            string driver=Property(set,ref info,4).FirstOrDefault()??"";
            var instance=new StringBuilder(512);
            if(!SetupDiGetDeviceInstanceIdW(set,ref info,instance,(uint)instance.Capacity,out _))continue;
            bool mapped=false;
            foreach(string hardware in Property(set,ref info,1))
            {
                var card=Identify(hardware,name,out string id);
                var pci=Pci().Match(hardware);
                if(!pci.Success)continue;
                string helper="",firmware="";string? chip=null;
                string vendor=pci.Groups[1].Value.ToUpperInvariant(),device=pci.Groups[2].Value.ToUpperInvariant();
                if(vendor=="8086"&&card?.Status.StartsWith("Documented",StringComparison.Ordinal)==true)
                    {helper="nekodrop-radio.exe";firmware="--firmware";}
                else if(vendor=="10EC"&&device is "8922" or "892B")
                    {helper="nekodrop-radio-rtw89.exe";firmware="--fw-dir";}
                else if(vendor=="14C3"&&device is "7902" or "7925" or "0717" or "7927" or "6639" or "0738")
                {
                    helper="nekodrop-radio-mt.exe";firmware="--fw-dir";
                    chip=device is "7925" or "0717"?"--mt7925":device=="7902"?null:"--mt7927";
                }
                else if((vendor=="14C3"&&device is "7920" or "7961" or "0608" or "0616" or "7922")||
                    vendor=="0B48"&&device=="7922")
                    {helper="nekodrop-radio-mtk.exe";firmware="--firmware";}
                int? problem=null;
                if(CM_Get_DevNode_Status(out uint status,out uint code,info.Instance,0)==0&&(status&0x400)!=0)problem=(int)code;
                cards.Add(new(instance.ToString(),TvLibrary.Title(name,160),id,card?.Family??"PCI "+vendor+":"+device,
                    TvLibrary.Title(driver,120),problem,helper,firmware,chip));
                mapped=true;
                break;
            }
            if(!mapped)cards.Add(new(instance.ToString(),TvLibrary.Title(name,160),"Unknown","AWDL radio equipment",driver,null,"",""));
        }
        return cards.ToArray();
    }
}
