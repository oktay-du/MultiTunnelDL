using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace MultiTunnelDL.Core;

public sealed record MtaBluetoothPeer(string Address,string AddressType,int State,string Mac,string? Fingerprint,bool Encrypted);
internal static class MtaBluetooth
{
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int ReadCall(ulong address,int type,SafeWaitHandle cancel,[Out]byte[] result,int capacity,out int length);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int WriteCall(ulong address,int type,[In]byte[] expected,int expectedLength,[In]byte[] offer,int offerLength,SafeWaitHandle cancel);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int ReceiveCall(ulong address,int type,[In]byte[] status,int statusLength,int seconds,SafeWaitHandle cancel,
        [Out]byte[] result,int capacity,out int length,out int advertising);

    internal static int AddressType(string type)=>type switch{"public"=>0,"random"=>1,_=>throw new FormatException(I18n.Diagnostic("Select Bluetooth address type public or random.", "60b80d32906b"))};
    internal static MtaBluetoothPeer View(string address,string type,MtaProtocol.PeerStatus status)=>
        new(WindowsRfcomm.Format(WindowsRfcomm.Address(address)),type,status.State,status.Mac,status.Fingerprint,status.PublicKey!=null);
    private static (MtaProtocol.PeerStatus Status,byte[] Raw) Status(string address,string type,CancellationToken token)
    {
        OfflineTestGuard.RequireLive("MTA Bluetooth device status");
        byte[] bytes=new byte[4096];
        int result=LocalVision.Function<ReadCall>("MtaGattStatus")(WindowsRfcomm.Address(address),AddressType(type),
            token.WaitHandle.SafeWaitHandle,bytes,bytes.Length,out int length);
        token.ThrowIfCancellationRequested();WindowsDevices.Check(result);
        if(length is <1 or >4096)throw new IOException(I18n.Diagnostic("Invalid MTA Bluetooth status.", "c78ddad66df9"));
        byte[] raw=bytes.AsSpan(0,length).ToArray();
        return (MtaProtocol.ReadStatus(raw),raw);
    }
    internal static MtaBluetoothPeer Review(string address,string type,CancellationToken token)=>View(address,type,Status(address,type,token).Status);
    internal static void Offer(string address,string type,string? fingerprint,bool legacy,MtaProtocol.Credentials credentials,CancellationToken token)
    {
        var current=Status(address,type,token);
        if(current.Status.State!=0)throw new IOException(I18n.Diagnostic("MTA Bluetooth receiver is busy.", "40645dd4439a"));
        if(fingerprint!=null&&current.Status.Fingerprint!=fingerprint||
            fingerprint==null&&(current.Status.Fingerprint!=null||!legacy))
            throw new CryptographicException(I18n.Diagnostic("The previously confirmed MTA Bluetooth key is no longer available.", "9dfcd907dd35"));
        byte[] offer=MtaProtocol.EncodeCredentials(credentials,current.Status,legacy);
        try
        {
            int result=LocalVision.Function<WriteCall>("MtaGattWrite")(WindowsRfcomm.Address(address),AddressType(type),current.Raw,current.Raw.Length,
                offer,offer.Length,token.WaitHandle.SafeWaitHandle);
            token.ThrowIfCancellationRequested();WindowsDevices.Check(result);
        }
        finally{CryptographicOperations.ZeroMemory(offer);}
    }
    internal static (MtaProtocol.Credentials Value,bool AdvertisementComplete) Receive(string address,string type,int seconds,bool legacy,CancellationToken token)
    {
        OfflineTestGuard.RequireLive("MTA-Bluetooth-Verbindungsangebot");
        using var key=ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        byte[] status=JsonSerializer.SerializeToUtf8Bytes(new{state=0,mac="02:00:00:00:00:00",
            key=Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()),catShare=1});
        byte[] data=new byte[4096];
        try
        {
            int result=LocalVision.Function<ReceiveCall>("MtaGattReceive")(WindowsRfcomm.Address(address),AddressType(type),
                status,status.Length,seconds,token.WaitHandle.SafeWaitHandle,data,data.Length,out int length,out int advertised);
            token.ThrowIfCancellationRequested();WindowsDevices.Check(result);
            if(length is <1 or >4096)throw new IOException(I18n.Diagnostic("MTA Bluetooth receiver has not received valid connection data.", "2cefb7e895a5"));
            return (MtaProtocol.DecodeCredentials(data.AsSpan(0,length).ToArray(),key,legacy),advertised==2);
        }
        finally{CryptographicOperations.ZeroMemory(data);}
    }
}
