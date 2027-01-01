using System.Net;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace MultiTunnelDL.Core;

internal sealed class NativeAwdlTun:IDisposable
{
    [UnmanagedFunctionPointer(CallingConvention.StdCall,CharSet=CharSet.Unicode)]
    private delegate int OpenTun(string library,string alias,in Guid id,[In]byte[] address,int length,out nint result,out uint index);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int ReadTun(TunHandle handle,SafeWaitHandle cancel,[Out]byte[] buffer,int capacity,out int length);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int WriteTun(TunHandle handle,[In]byte[] packet,int length);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int StatusTun(TunHandle handle,out int preferred);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CloseTun(nint handle);
    private sealed class TunHandle:SafeHandleZeroOrMinusOneIsInvalid
    {
        private readonly CloseTun close;
        internal TunHandle(nint value,CloseTun close):base(true){this.close=close;SetHandle(value);}
        protected override bool ReleaseHandle()=>close(handle)>=0;
    }
    private readonly TunHandle handle;
    private static readonly ConcurrentDictionary<string,byte[]> Addresses=new(StringComparer.OrdinalIgnoreCase);
    private readonly ReadTun read;
    private readonly WriteTun write;
    private readonly StatusTun status;
    internal string Alias{get;}
    internal uint Index{get;}
    internal byte[] Address{get;}
    internal string ScopedAddress=>new IPAddress(Address,Index).ToString();
    internal NativeAwdlTun(string library,AwdlMac mac)
    {
        OfflineTestGuard.RequireLive("Native AWDL link");
        var id=Guid.NewGuid();Alias="awdl-mtdl-"+id.ToString("N")[..12];Address=mac.LinkAddress();
        var open=LocalVision.Function<OpenTun>("AwdlTunOpen");
        var close=LocalVision.Function<CloseTun>("AwdlTunClose");
        read=LocalVision.Function<ReadTun>("AwdlTunRead");
        write=LocalVision.Function<WriteTun>("AwdlTunWrite");
        status=LocalVision.Function<StatusTun>("AwdlTunStatus");
        int result=open(library,Alias,in id,Address,Address.Length,out var value,out uint index);
        Check(result,"Setting up temporary AWDL adapters");
        if(value==0||index==0){if(value!=0)close(value);throw new IOException(I18n.Diagnostic("The AWDL adapter does not have an IPv6 interface.", "9a36e5ae3a0d"));}
        Index=index;handle=new(value,close);
        if(!Addresses.TryAdd(Alias,Address)){handle.Dispose();throw new IOException(I18n.Diagnostic("The AWDL adapter name has already been taken.", "ae88d1f486e5"));}
    }
    private static void Check(int result,string action)
    {
        if(result<0)throw new IOException(action+$" (0x{result:X8}).",Marshal.GetExceptionForHR(result));
    }
    internal int Read(byte[] bytes,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        int result=read(handle,token.WaitHandle.SafeWaitHandle,bytes,bytes.Length,out int length);
        token.ThrowIfCancellationRequested();Check(result,"Reading AWDL packages");
        if(length<0||length>bytes.Length)throw new IOException(I18n.Diagnostic("Invalid AWDL packet length.", "697c66221405"));
        return length;
    }
    internal bool Write(byte[] packet)
    {
        int result=write(handle,packet,packet.Length);Check(result,"AWDL package handed over");return result==0;
    }
    internal LocalLinkAdapter? Link()
    {
        Check(status(handle,out int preferred),"Checking the isolation of the AWDL adapter");
        if(preferred==0)return null;
        return LocalLink.Adapters().FirstOrDefault(item=>item.Name==Alias&&item.InterfaceIndex==Index&&
            IPAddress.TryParse(item.Address,out var address)&&address.GetAddressBytes().AsSpan().SequenceEqual(Address));
    }
    internal static bool OwnsAddress(string alias,IPAddress address)=>
        Addresses.TryGetValue(alias,out var bytes)&&address.GetAddressBytes().AsSpan().SequenceEqual(bytes);
    public void Dispose(){Addresses.TryRemove(Alias,out _);handle.Dispose();}
}
