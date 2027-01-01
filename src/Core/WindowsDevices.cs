using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace MultiTunnelDL.Core;

public sealed record WifiDisplayCapabilities(string Role,bool Available,int Port,int Megabits,bool Hdcp,bool R2,bool Uibc);
public sealed record WindowsNearbyDevice(string Id,string Name,string Kind,string[] Protocols,bool Paired,bool Present,
    bool Connected,bool CanPair,int? Signal,WifiDisplayCapabilities? Display,string? BluetoothAddress=null);
public sealed record WindowsDirectEndpoint(string Adapter,string AdapterId,string Peer);

internal static class WindowsDevices
{
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int Find(int mode,int seconds,SafeWaitHandle cancel,out nint result,out int count);
    [UnmanagedFunctionPointer(CallingConvention.StdCall,CharSet=CharSet.Unicode)]
    private delegate int Row(nint result,int index,[Out] StringBuilder id,int idCapacity,[Out] StringBuilder name,int nameCapacity,
        [Out] StringBuilder protocol,int protocolCapacity,[Out] StringBuilder information,int informationCapacity,out int flags,out int signal);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int Close(nint handle);
    internal static void Check(int result)
    {
        if(result<0)Marshal.ThrowExceptionForHR(result);
    }
    internal static int Mode(string kind)=>kind switch
    {
        "wifi-direct"=>1,"cast-video"=>2,"cast-audio"=>3,"bluetooth"=>4,"bluetooth-le"=>5,
        _=>throw new FormatException(I18n.Diagnostic("Unknown Windows Device Search.", "8075fce15f06"))
    };
    internal static string? DirectIssue(WindowsDirectState state)
    {
        if(state.Publication==3&&state.Phase==1)
            return state.PublicationError switch{1=>"The Wi-Fi Direct radio is not available.",2=>"The wireless adapter is used by another session.",
                _=>"Windows could not publish the Wi-Fi Direct announcement ()"+state.PublicationError+")."};
        if(state.Failure>=0)return null;
        string reason=state.PairResult switch
        {
            1=>"The device is not ready for coupling.",2=>"The coupling was not completed.",4=>"The device has refused the connection.",
            5=>"The other side has too many connections.",6=>"Windows reports a hardware error.",7=>"The time of registration has expired.",
            8=>"The counterpart does not allow this application.",9=>"The PIN or device registration failed.",
            10=>"The devices do not provide a common coupling profile.",11=>"The required connection encryption is not possible.",
            12=>"Windows has refused device access.",13=>"The interconnection data shall be invalid.",14=>"The coupling was terminated.",
            15=>"A coupling is already running.",16=>"The required coupling dialog is not available.",17=>"The coupling was rejected.",
            18=>"The counterpart already has a different allocation.",_=>"Windows could not establish the direct connection."
        };
        return reason+$" (0x{state.Failure:X8}, coupling {state.PairResult}).";
    }
    private static string Protocol(string value)=>Guid.TryParse(value,out var id)?id.ToString("D") switch
    {
        "0407d24e-53de-4c9a-9ba1-9ced54641188"=>"Wi-Fi Direct",
        "0e261de4-12f0-46e6-91ba-428607ccef64"=>"UPnP / DLNA",
        "e0cbf06c-cd8b-4647-bb8a-263b43f0f974"=>"Bluetooth",
        "bb7bb05e-5972-42b5-94fc-76eaa7084d49"=>"Bluetooth LE",
        "4526e8c1-8aac-4153-9b16-55e86ada0e54"=>"DNS-SD",
        _=>id.ToString("D")
    }:"";
    private static WifiDisplayCapabilities? Display(string hex)
    {
        if(hex.Length==0 || hex.Length>4096)return null;
        byte[] data;
        try{data=Convert.FromHexString(hex);}catch(FormatException){return null;}
        ushort? flags=null;int port=0,mbps=0;bool r2=false,uibc=false;
        int offset=0;
        while(offset<data.Length)
        {
            if(data.Length-offset<3)return null;
            byte id=data[offset++];
            int length=BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(offset));offset+=2;
            if(length>data.Length-offset)return null;
            var body=data.AsSpan(offset,length);
            if(id==0)
            {
                if(length!=6 || flags!=null)return null;
                flags=BinaryPrimitives.ReadUInt16BigEndian(body);port=BinaryPrimitives.ReadUInt16BigEndian(body[2..]);
                mbps=BinaryPrimitives.ReadUInt16BigEndian(body[4..]);
            }
            if(id==7 && length==2)uibc=(BinaryPrimitives.ReadUInt16BigEndian(body)&1)!=0;
            if(id==11 && length==2)r2=true;
            offset+=length;
        }
        if(flags is not {} bits)return null;
        return new((bits&3) switch{0=>"Source",1=>"Recipient",2=>"Secondary recipient",_=>"Source and recipient"},
            (bits&0x30)==0x10,port,mbps,(bits&0x100)!=0,r2,uibc);
    }
    internal static WindowsNearbyDevice[] Discover(string kind,int seconds,CancellationToken token)
    {
        OfflineTestGuard.RequireLive("Windows device detection");
        if(seconds is <1 or >20)throw new FormatException(I18n.Diagnostic("Select device search between 1 and 20 seconds.", "c3f91c628c37"));
        token.ThrowIfCancellationRequested();
        nint result=0;
        try
        {
            int hr=LocalVision.Function<Find>("NearbyDevicesFind")(Mode(kind),seconds,token.WaitHandle.SafeWaitHandle,out result,out int count);
            token.ThrowIfCancellationRequested();Check(hr);
            if(count is <0 or >128 || result==0)throw new IOException(I18n.Diagnostic("Invalid Windows Device List.", "e9a7e5dbaf5a"));
            var devices=new List<WindowsNearbyDevice>();
            var read=LocalVision.Function<Row>("NearbyDevicesRow");
            for(int i=0;i<count;i++)
            {
                token.ThrowIfCancellationRequested();
                var id=new StringBuilder(2049);var name=new StringBuilder(513);
                var protocol=new StringBuilder(513);var information=new StringBuilder(4097);
                Check(read(result,i,id,id.Capacity,name,name.Capacity,protocol,protocol.Capacity,information,information.Capacity,out int flags,out int rssi));
                string deviceId=id.ToString();
                if(deviceId.Length==0 || deviceId.Any(char.IsControl))continue;
                var protocols=protocol.ToString().Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)
                    .Select(Protocol).Where(value=>value.Length>0).Distinct().ToArray();
                string? bluetooth=null;
                if(kind is "bluetooth" or "bluetooth-le")
                    try{bluetooth=WindowsRfcomm.Format(WindowsRfcomm.Address(information.ToString()));}catch(FormatException){}
                devices.Add(new(deviceId,TvLibrary.Title(name.ToString(),160),kind,protocols,(flags&1)!=0,(flags&2)!=0,
                    (flags&4)!=0,(flags&8)!=0,rssi is >=-127 and <=20?rssi:null,kind=="wifi-direct"?Display(information.ToString()):null,bluetooth));
            }
            return devices.OrderByDescending(device=>device.Present).ThenBy(device=>device.Name,StringComparer.CurrentCultureIgnoreCase).ToArray();
        }
        finally{if(result!=0)LocalVision.Function<Close>("NearbyDevicesClose")(result);}
    }
}

internal sealed record WindowsCastState(int State,int Error,int Failure,bool Ended,bool Paused,bool Seekable,long Position,long Duration,int Volume);
internal sealed class WindowsCastSession:IDisposable
{
    [UnmanagedFunctionPointer(CallingConvention.StdCall,CharSet=CharSet.Unicode)]
    private delegate int Open(nint owner,string device,string path,out nint handle);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int Poll(nint handle,out int state,out int error,out int failure,out int ended,out int paused,out int seekable,
        out long position,out long duration,out int volume);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int Command(nint handle,int action,long amount);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int Close(nint handle);
    private nint handle;
    private readonly int owner=Environment.CurrentManagedThreadId;
    internal WindowsCastSession(nint window,string device,string path)
    {
        OfflineTestGuard.RequireLive("Windows Media Transmission");
        WindowsDevices.Check(LocalVision.Function<Open>("WindowsCastOpen")(window,device,path,out handle));
        if(handle==0)throw new IOException(I18n.Diagnostic("Windows media transfer could not be opened.", "9d2e9459d982"));
    }
    private void Require()
    {
        if(owner!=Environment.CurrentManagedThreadId || handle==0)throw new InvalidOperationException("The media transmission belongs to the open window.");
    }
    internal WindowsCastState Current()
    {
        Require();WindowsDevices.Check(LocalVision.Function<Poll>("WindowsCastPoll")(handle,out int state,out int error,out int failure,
            out int ended,out int paused,out int seekable,out long position,out long duration,out int volume));
        return new(state,error,failure,ended!=0,paused!=0,seekable!=0,position,duration,volume);
    }
    internal void Apply(string action,long amount)
    {
        Require();int code=action switch{"play"=>1,"pause"=>2,"seek"=>3,"volume"=>4,_=>throw new FormatException(I18n.Diagnostic("Unknown media action.", "66e5d4a634c0"))};
        WindowsDevices.Check(LocalVision.Function<Command>("WindowsCastControl")(handle,code,amount));
    }
    public void Dispose()
    {
        if(handle==0)return;
        Require();var current=handle;handle=0;WindowsDevices.Check(LocalVision.Function<Close>("WindowsCastClose")(current));
    }
}

internal sealed record WindowsDirectState(int Phase,int PairResult,int Failure,int Publication,int PublicationError,
    uint Offer,string DeviceId,string Name,uint Prompt,int PairKind,string Pin,WindowsDirectEndpoint[] Endpoints);
internal sealed class WindowsDirectSession:IDisposable
{
    [UnmanagedFunctionPointer(CallingConvention.StdCall,CharSet=CharSet.Unicode)]
    private delegate int Open(string id,int allowPair,out nint handle);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int Listen(out nint handle);
    [UnmanagedFunctionPointer(CallingConvention.StdCall,CharSet=CharSet.Unicode)]
    private delegate int OpenProfile(string id,int pair,int purpose,int intent,int method,int procedure,out nint handle);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int ListenProfile(int purpose,int intent,int method,int procedure,out nint handle);
    [UnmanagedFunctionPointer(CallingConvention.StdCall,CharSet=CharSet.Unicode)]
    private delegate int Poll(nint handle,out int state,out int pairResult,out int failure,out int publication,out int publicationError,
        out uint offer,out uint prompt,out int kind,[Out] StringBuilder id,int idCapacity,[Out] StringBuilder name,int nameCapacity,
        [Out] StringBuilder pin,int pinCapacity,out int pairs);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int Offer(nint handle,uint offer,int accept,int allowPair);
    [UnmanagedFunctionPointer(CallingConvention.StdCall,CharSet=CharSet.Unicode)]
    private delegate int Pair(nint handle,uint prompt,int accept,string pin);
    [UnmanagedFunctionPointer(CallingConvention.StdCall,CharSet=CharSet.Unicode)]
    private delegate int Endpoint(nint handle,int index,[Out] StringBuilder local,int localCapacity,[Out] StringBuilder remote,int remoteCapacity,
        [Out] StringBuilder adapter,int adapterCapacity);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int Close(nint handle);
    private readonly int owner=Environment.CurrentManagedThreadId;
    private nint handle;
    internal WindowsDirectSession(string? id,bool allowPair,string purpose="general",int? intent=null,string method="auto",string procedure="auto")
    {
        OfflineTestGuard.RequireLive("Wi-Fi Direct");
        int purposeCode=purpose switch{"general"=>0,"miracast-sink"=>1,"miracast-source"=>2,_=>throw new FormatException(I18n.Diagnostic("Invalid direct connection type.", "13169a0db729"))};
        int methodCode=method switch{"auto"=>-1,"provide-pin"=>0,"display-pin"=>1,"push-button"=>2,_=>throw new FormatException(I18n.Diagnostic("Invalid coupling method.", "59c2056d0907"))};
        int procedureCode=procedure switch{"auto"=>-1,"negotiation"=>0,"invitation"=>1,_=>throw new FormatException(I18n.Diagnostic("Invalid coupling procedure.", "215bcff5cf50"))};
        int role=intent??(purposeCode!=0?7:id==null?14:0);
        bool standard=purposeCode==0&&methodCode<0&&procedureCode<0&&role==(id==null?14:0);
        int result;
        if(standard)
            result=id==null?LocalVision.Function<Listen>("WifiDirectListen")(out handle):
                LocalVision.Function<Open>("WifiDirectOpen")(id,allowPair?1:0,out handle);
        else result=id==null?LocalVision.Function<ListenProfile>("WifiDirectListenProfile")(purposeCode,role,methodCode,procedureCode,out handle):
            LocalVision.Function<OpenProfile>("WifiDirectOpenProfile")(id,allowPair?1:0,purposeCode,role,methodCode,procedureCode,out handle);
        WindowsDevices.Check(result);if(handle==0)throw new IOException(I18n.Diagnostic("Wi-Fi Direct is not available.", "771aed10b34a"));
    }
    private void Require()
    {
        if(owner!=Environment.CurrentManagedThreadId || handle==0)throw new InvalidOperationException("The Wi-Fi Direct session belongs to the open window.");
    }
    internal WindowsDirectState Current()
    {
        Require();var id=new StringBuilder(2049);var name=new StringBuilder(513);var pin=new StringBuilder(33);
        WindowsDevices.Check(LocalVision.Function<Poll>("WifiDirectPoll")(handle,out int phase,out int pairResult,out int failure,
            out int publication,out int publicationError,out uint offer,out uint prompt,out int kind,id,id.Capacity,
            name,name.Capacity,pin,pin.Capacity,out int count));
        var endpoints=new List<WindowsDirectEndpoint>();
        for(int i=0;i<Math.Min(count,16);i++)
        {
            var local=new StringBuilder(128);var remote=new StringBuilder(128);var adapter=new StringBuilder(128);
            WindowsDevices.Check(LocalVision.Function<Endpoint>("WifiDirectEndpoint")(handle,i,local,local.Capacity,
                remote,remote.Capacity,adapter,adapter.Capacity));
            try
            {
                string? adapterId=Guid.TryParse(adapter.ToString(),out var guid)?
                    LocalLink.Adapters().FirstOrDefault(value=>Guid.TryParse(value.Id,out var actual) && actual==guid)?.Id:null;
                var link=LocalLink.Select(local.ToString(),adapterId);
                if(adapter.Length>0 && adapterId==null || adapterId==null && !link.View.WirelessDirect)continue;
                endpoints.Add(new(link.View.Address,link.View.Id,link.Peer(remote.ToString()).ToString()));
            }
            catch(Exception error)when(error is FormatException or IOException or System.Net.NetworkInformation.NetworkInformationException){}
        }
        return new(phase,pairResult,failure,publication,publicationError,offer,id.ToString(),TvLibrary.Title(name.ToString(),160),
            prompt,kind,pin.ToString(),endpoints.Distinct().ToArray());
    }
    internal void AnswerOffer(uint offer,bool accept,bool allowPair)
    {Require();WindowsDevices.Check(LocalVision.Function<Offer>("WifiDirectOffer")(handle,offer,accept?1:0,allowPair?1:0));}
    internal void AnswerPair(uint prompt,bool accept,string pin)
    {
        Require();
        if(pin.Length>16 || pin.Any(c=>!char.IsAsciiDigit(c)))throw new FormatException(I18n.Diagnostic("Enter only the displayed device PIN.", "da2ee9b78071"));
        WindowsDevices.Check(LocalVision.Function<Pair>("WifiDirectPair")(handle,prompt,accept?1:0,pin));
    }
    public void Dispose()
    {
        if(handle==0)return;
        Require();var current=handle;handle=0;WindowsDevices.Check(LocalVision.Function<Close>("WifiDirectClose")(current));
    }
}
