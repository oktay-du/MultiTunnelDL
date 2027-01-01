using System.Runtime.InteropServices;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record WindowsWifiCapability(string Id,string Name,string State,string InterfaceType,string[] Phy,
    string SoftwareRadio,string HardwareRadio,uint CapabilityError,uint RadioError);
public sealed record WindowsMiracastReadiness(string WifiSupport,string Listening,int? MaximumConnections,bool? Takeover,
    string Authorization,bool? KnownDevicesRequireApproval,int MiracastError,uint WlanError,WindowsWifiCapability[] Cards,
    LocalLinkAdapter[] DirectInterfaces,string? Issue=null);

internal static class WindowsMiracastDiagnostics
{
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int Read(out nint handle,out int count,out int wifi,out int listening,out int maximum,out int takeover,
        out int authorization,out int knownPrompts,out int miracastError,out uint wlanError);
    [UnmanagedFunctionPointer(CallingConvention.StdCall,CharSet=CharSet.Unicode)]
    private delegate int Row(nint handle,int index,[Out]StringBuilder id,int idCapacity,[Out]StringBuilder name,int nameCapacity,
        [Out]StringBuilder phy,int phyCapacity,out int connection,out int type,out int software,out int hardware,out uint capabilityError,out uint radioError);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]private delegate int Close(nint handle);
    private static string Radio(int value)=>value switch{1=>"on",2=>"off",3=>"mixed",_=>"unknown"};
    private static string Phy(string value)=>value switch
    {"1"=>"FHSS","2"=>"DSSS","4"=>"802.11a","5"=>"802.11b","6"=>"802.11g","7"=>"802.11n","8"=>"802.11ac",
        "9"=>"802.11ad","10"=>"802.11ax","11"=>"802.11be","12"=>"802.11bn",_=>"PHY "+value};
    internal static WindowsMiracastReadiness Current()
    {
        nint handle=0;
        var interfaces=LocalLink.Adapters().Where(adapter=>adapter.WirelessDirect&&!adapter.NativeAwdl).ToArray();
        try
        {
            var release=LocalVision.Function<Close>("WindowsMiracastDiagnosticsClose");
            var read=LocalVision.Function<Row>("WindowsMiracastDiagnosticsRow");
            var open=LocalVision.Function<Read>("WindowsMiracastDiagnostics");
            try
            {
                WindowsDevices.Check(open(out handle,out int count,out int wifi,out int listening,out int maximum,out int takeover,
                    out int authorization,out int prompts,out int mirError,out uint wlanError));
                if(handle==0||count is <0 or >128)throw new IOException(I18n.Diagnostic("Invalid Windows radio diagnosis.", "7bad20fcc183"));
                var cards=new List<WindowsWifiCapability>();
                for(int i=0;i<count;i++)
                {
                    var id=new StringBuilder(128);var name=new StringBuilder(513);var phy=new StringBuilder(1024);
                    WindowsDevices.Check(read(handle,i,id,id.Capacity,name,name.Capacity,phy,phy.Capacity,out int connection,out int type,
                        out int software,out int hardware,out uint capabilityError,out uint radioError));
                    cards.Add(new(id.ToString(),TvLibrary.Title(name.ToString(),160),
                        connection switch{0=>"not-ready",1=>"connected",2=>"ad-hoc",3=>"disconnecting",4=>"disconnected",
                            5=>"associating",6=>"discovering",7=>"authenticating",_=>"unknown"},
                        type switch{0=>"emulated",1=>"native",_=>"unknown"},
                        phy.ToString().Split(',',StringSplitOptions.RemoveEmptyEntries).Select(Phy).Distinct().ToArray(),
                        Radio(software),Radio(hardware),capabilityError,radioError));
                }
                return new(wifi switch{0=>"undetermined",1=>"unsupported",2=>"not-optimized",3=>"supported",_=>"unavailable"},
                    listening switch{0=>"not-listening",1=>"listening",2=>"connection-pending",3=>"connected",4=>"disabled-by-policy",
                        5=>"temporarily-disabled",_=>"unknown"},
                    maximum>=0?maximum:null,takeover>=0?takeover==1:null,
                    authorization switch{0=>"none",1=>"confirm",2=>"pin-if-requested",3=>"pin-required",_=>"unknown"},
                    prompts>=0?prompts==1:null,mirError,wlanError,cards.ToArray(),interfaces);
            }
            finally{if(handle!=0)release(handle);}
        }
        catch(Exception error)when(error is not OutOfMemoryException)
        {return new("unavailable","unknown",null,null,"unknown",null,error.HResult,0,[],interfaces,TvLibrary.Title(error.Message,200));}
    }
}

public sealed partial class Engine
{
    public static WindowsMiracastReadiness MiracastReadiness(){TvLibrary.Require();return WindowsMiracastDiagnostics.Current();}
}
