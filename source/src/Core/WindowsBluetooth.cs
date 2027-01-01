using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace MultiTunnelDL.Core;

public sealed record BluetoothNearbyCapabilities(bool Adapter,bool Classic,bool LowEnergy,bool Central,bool Peripheral,bool Extended,string Radio);
public sealed record BluetoothNearbyRequest(int Seconds=8,bool Active=false,bool Other=false,int MinimumSignal=-95,bool Confirm=false);
public sealed record BluetoothNearbyDevice(string Address,string AddressType,string Name,string[] Protocols,int Signal,int Advertisements,bool Connectable);
public sealed record BluetoothWakeRequest(string Protocol,int Seconds=8,bool Confirm=false);
public sealed record BluetoothWakeResult(string Protocol,string State,int Error=0);

internal static class WindowsBluetooth
{
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CapabilitiesCall(SafeWaitHandle cancel,out int flags,out int state);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int ScanCall(int seconds,int active,int other,int threshold,SafeWaitHandle cancel,out nint result,out int count);
    [UnmanagedFunctionPointer(CallingConvention.StdCall,CharSet=CharSet.Unicode)]
    private delegate int Row(nint result,int index,out ulong address,out int type,out int signal,out int flags,out int seen,
        [Out] StringBuilder name,int capacity);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int Close(nint result);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int WakeCall(int mode,[In] byte[] payload,int length,int seconds,SafeWaitHandle cancel,out int started,out int error);

    internal static BluetoothNearbyCapabilities Capabilities(CancellationToken token)
    {
        OfflineTestGuard.RequireLive("Bluetooth radio status");
        int hr=LocalVision.Function<CapabilitiesCall>("BluetoothNearbyCapabilities")(token.WaitHandle.SafeWaitHandle,out int flags,out int state);
        token.ThrowIfCancellationRequested();WindowsDevices.Check(hr);
        return new((flags&1)!=0,(flags&2)!=0,(flags&4)!=0,(flags&8)!=0,(flags&16)!=0,(flags&32)!=0,
            state switch{1=>"on",2=>"off",3=>"disabled",_=>"unknown"});
    }
    private static string[] Protocols(int flags)
    {
        var result=new List<string>();
        if((flags&1)!=0)result.Add("AirDrop");
        if((flags&2)!=0)result.Add("Quick Share · Fast Initiation");
        if((flags&4)!=0)result.Add("Nearby Connections · FEF3");
        if((flags&8)!=0)result.Add("Windows Nearby Share · Public");
        if((flags&16)!=0)result.Add("Windows Nearby Share · Own account");
        if((flags&32)!=0)result.Add("Windows CDP");
        if((flags&128)!=0)result.Add("Mutual Transmission Alliance · OPPO, vivo, Xiaomi, realme");
        if(result.Count==0)result.Add("Bluetooth LE");
        return result.ToArray();
    }
    internal static BluetoothNearbyDevice[] Scan(BluetoothNearbyRequest request,CancellationToken token)
    {
        OfflineTestGuard.RequireLive("Bluetooth near range detection");
        if(request.Seconds is <1 or >30 || request.MinimumSignal is <-127 or >-20)
            throw new FormatException(I18n.Diagnostic("Bluetooth search duration or signal limit is invalid.", "c69af3f560dc"));
        nint result=0;
        try
        {
            int hr=LocalVision.Function<ScanCall>("BluetoothNearbyScan")(request.Seconds,request.Active?1:0,request.Other?1:0,
                request.MinimumSignal,token.WaitHandle.SafeWaitHandle,out result,out int count);
            token.ThrowIfCancellationRequested();WindowsDevices.Check(hr);
            if(result==0 || count is <0 or >128)throw new IOException(I18n.Diagnostic("Invalid Bluetooth device list.", "2312c107262d"));
            var rows=new List<BluetoothNearbyDevice>();var read=LocalVision.Function<Row>("BluetoothNearbyRow");
            for(int i=0;i<count;i++)
            {
                token.ThrowIfCancellationRequested();var name=new StringBuilder(161);
                WindowsDevices.Check(read(result,i,out ulong address,out int type,out int signal,out int flags,out int seen,name,name.Capacity));
                if(address==0 || address>0xffffffffffffUL || signal is <-127 or >20)continue;
                string formatted=string.Join(":",Enumerable.Range(0,6).Select(index=>((address>>((5-index)*8))&255).ToString("X2")));
                rows.Add(new(formatted,type switch{0=>"public",1=>"random",_=>"unknown"},TvLibrary.Title(name.ToString(),160),
                    Protocols(flags),signal,seen,(flags&64)!=0));
            }
            return rows.OrderByDescending(row=>row.Signal).ToArray();
        }
        finally{if(result!=0)LocalVision.Function<Close>("BluetoothNearbyClose")(result);}
    }
    internal static BluetoothWakeResult Wake(BluetoothWakeRequest request,CancellationToken token)
    {
        OfflineTestGuard.RequireLive("Bluetooth-Aufwecksignal");
        if(request.Seconds is <1 or >20 || request.Protocol is not ("airdrop" or "quick-share"))
            throw new FormatException(I18n.Diagnostic("Select known wake-up protocol and limited duration.", "6211743fac05"));
        byte[] payload=request.Protocol=="airdrop"?new byte[20]:[0xfc,0x12,0x8e,0x00,0x42];
        if(request.Protocol=="airdrop")
        {
            payload[0]=5;payload[1]=18;payload[2]=0x40;payload[10]=3;
            RandomNumberGenerator.Fill(payload.AsSpan(3,3));
        }
        int hr=LocalVision.Function<WakeCall>("BluetoothNearbyWake")(request.Protocol=="airdrop"?1:2,payload,payload.Length,
            request.Seconds,token.WaitHandle.SafeWaitHandle,out int started,out int error);
        // A caller may stop the short beacon as soon as the IP discovery finishes.
        // The native publisher is stopped before it returns.
        if(hr<0)
        {
            if(token.IsCancellationRequested)return new(request.Protocol,"stopped");
            return new(request.Protocol,"unavailable",hr);
        }
        return new(request.Protocol,started switch{1=>"published",2=>"partial",_=>token.IsCancellationRequested?"stopped":"unavailable"},error);
    }
}
