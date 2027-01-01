using System.Runtime.InteropServices;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record AppleMirrorRequest(string Serial,string? LibUsbPath=null,bool EnableDeviceConfiguration=false,
    int Minutes=60,bool Confirm=false,string? PairRecordPath=null,string? RecordingPath=null,long MaximumRecordingBytes=4294967296);
public sealed record AppleMirrorRuntime(string State,string? Library=null,string? Issue=null);
public sealed record AppleMirrorStatus(string State="idle",string? Serial=null,int Width=0,int Height=0,long Frames=0,long AudioPackets=0,
    long Bytes=0,string? Issue=null,string? RecordingState=null,long RecordingBytes=0,string? RecordingPath=null,string? RecordingIssue=null);

// The driver is supplied independently. The only hardware operations here
// target the USB interface of the explicitly selected Apple device.
internal sealed class AppleQuickTimeUsb:IDisposable
{
    [StructLayout(LayoutKind.Sequential,Pack=1)]
    private struct DeviceDescriptor
    {
        internal byte Length,Type;
        internal ushort Usb;
        internal byte Class,SubClass,Protocol,MaxPacket;
        internal ushort Vendor,Product,Version;
        internal byte Manufacturer,ProductString,Serial,Configurations;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Configuration
    {
        internal byte Length,Type;internal ushort Total;
        internal byte Interfaces,Value,String,Attributes,Power;
        internal nint Interface,Extra;internal int ExtraLength;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Interface
    {
        internal nint Alternatives;internal int Count;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct InterfaceDescriptor
    {
        internal byte Length,Type,Number,Alternative,Endpoints,Class,SubClass,Protocol,String;
        internal nint Endpoint,Extra;internal int ExtraLength;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Endpoint
    {
        internal byte Length,Type,Address,Attributes;
        internal ushort MaxPacket;
        internal byte Interval,Refresh,Synch;
        internal nint Extra;internal int ExtraLength;
    }
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int Init(out nint context);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate void Exit(nint context);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate nint GetList(nint context,out nint list);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate void FreeList(nint list,int unref);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int GetDescriptor(nint device,out DeviceDescriptor descriptor);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int OpenDevice(nint device,out nint handle);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate void CloseDevice(nint handle);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int GetString(nint handle,byte index,[Out]byte[] data,int size);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int GetConfig(nint device,byte index,out nint descriptor);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate void FreeConfig(nint descriptor);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int ActiveConfig(nint handle,out int value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int SetConfig(nint handle,int value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int Claim(nint handle,int index);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int Release(nint handle,int index);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int SetAlt(nint handle,int index,int alternate);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int Bulk(nint handle,byte endpoint,nint data,int length,out int transferred,uint timeout);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int Control(nint handle,byte type,byte request,ushort value,ushort index,nint buffer,ushort length,uint timeout);
    private sealed record VideoInterface(int Configuration,int Number,int Alternate,byte Input,byte Output);
    private readonly nint module;
    private readonly Exit exit;
    private readonly GetList getList;
    private readonly FreeList freeList;
    private readonly GetDescriptor getDescriptor;
    private readonly OpenDevice openDevice;
    private readonly CloseDevice closeDevice;
    private readonly GetString getString;
    private readonly GetConfig getConfig;
    private readonly FreeConfig freeConfig;
    private readonly ActiveConfig activeConfig;
    private readonly SetConfig setConfig;
    private readonly Claim claim;
    private readonly Release release;
    private readonly SetAlt setAlt;
    private readonly Bulk bulk;
    private readonly Control control;
    private nint context,handle;
    private int originalConfig=-1;
    private bool claimed,restoreConfig,disposed;
    private string? deviceSerial;
    internal bool RestoreFailed{get;private set;}
    private VideoInterface? selected;
    private AppleQuickTimeUsb(string dll)
    {
        OfflineTestGuard.RequireLive("Apple USB mirroring");
        string path=LocalShareFiles.ValidatePath(dll);
        if(!Path.GetFileName(path).Equals("libusb-1.0.dll",StringComparison.OrdinalIgnoreCase))
            throw new FormatException(I18n.Diagnostic("Select the compatible libusb-1.0.dll.", "a9c9de1d0019"));
        module=NativeLibrary.Load(path,typeof(AppleQuickTimeUsb).Assembly,DllImportSearchPath.System32|DllImportSearchPath.UseDllDirectoryForDependencies);
        try
        {
            T Function<T>(string name)where T:Delegate=>Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(module,name));
            var init=Function<Init>("libusb_init");exit=Function<Exit>("libusb_exit");
            getList=Function<GetList>("libusb_get_device_list");freeList=Function<FreeList>("libusb_free_device_list");
            getDescriptor=Function<GetDescriptor>("libusb_get_device_descriptor");openDevice=Function<OpenDevice>("libusb_open");
            closeDevice=Function<CloseDevice>("libusb_close");getString=Function<GetString>("libusb_get_string_descriptor_ascii");
            getConfig=Function<GetConfig>("libusb_get_config_descriptor");freeConfig=Function<FreeConfig>("libusb_free_config_descriptor");
            activeConfig=Function<ActiveConfig>("libusb_get_configuration");setConfig=Function<SetConfig>("libusb_set_configuration");
            claim=Function<Claim>("libusb_claim_interface");release=Function<Release>("libusb_release_interface");
            setAlt=Function<SetAlt>("libusb_set_interface_alt_setting");bulk=Function<Bulk>("libusb_bulk_transfer");
            control=Function<Control>("libusb_control_transfer");
            Check(init(out context),"initializing libusb");
        }
        catch{NativeLibrary.Free(module);throw;}
    }
    private static void Check(int result,string operation)
    {if(result<0)throw new IOException(operation+" · libusb "+result);}
    private static string NormalizeSerial(string serial)=>serial.Replace("-","",StringComparison.Ordinal).ToUpperInvariant();
    private static T At<T>(nint source,int index)where T:struct=>Marshal.PtrToStructure<T>(source+checked(index*Marshal.SizeOf<T>()));
    private VideoInterface? FindInterface(nint device,DeviceDescriptor descriptor,int active)
    {
        var options=new List<VideoInterface>();
        for(byte i=0;i<descriptor.Configurations&&i<16;i++)
        {
            if(getConfig(device,i,out nint pointer)<0||pointer==0)continue;
            try
            {
                var config=Marshal.PtrToStructure<Configuration>(pointer);
                if(config.Interfaces>64||config.Interface==0)continue;
                for(int n=0;n<config.Interfaces;n++)
                {
                    var group=At<Interface>(config.Interface,n);
                    if(group.Count is <1 or >32||group.Alternatives==0)continue;
                    for(int j=0;j<group.Count;j++)
                    {
                        var alternative=At<InterfaceDescriptor>(group.Alternatives,j);
                        if(alternative.Class!=0xFF||alternative.SubClass!=0x2A||alternative.Endpoints is <2 or >32||alternative.Endpoint==0)continue;
                        var endpoints=Enumerable.Range(0,alternative.Endpoints).Select(x=>At<Endpoint>(alternative.Endpoint,x))
                            .Where(x=>(x.Attributes&3)==2).ToArray();
                        var inputs=endpoints.Where(x=>(x.Address&0x80)!=0).ToArray();var outputs=endpoints.Where(x=>(x.Address&0x80)==0).ToArray();
                        if(inputs.Length==1&&outputs.Length==1)options.Add(new(config.Value,alternative.Number,alternative.Alternative,inputs[0].Address,outputs[0].Address));
                    }
                }
            }
            finally{freeConfig(pointer);}
        }
        return options.OrderByDescending(x=>x.Configuration==active).ThenBy(x=>x.Alternate).FirstOrDefault();
    }
    private (nint Handle,int Active,VideoInterface? Video)? Locate(string serial)
    {
        nint count=getList(context,out nint list);
        if(count<0||count>4096||list==0)throw new IOException(I18n.Diagnostic("The local USB device list is not available.", "f65a8b2cd738"));
        try
        {
            for(int i=0;i<(int)count;i++)
            {
                nint device=Marshal.ReadIntPtr(list,i*IntPtr.Size);
                if(device==0||getDescriptor(device,out var descriptor)<0||descriptor.Vendor!=0x05AC||descriptor.Serial==0)continue;
                if(openDevice(device,out nint h)<0||h==0)continue;
                bool keep=false;
                try
                {
                    byte[] data=new byte[256];int length=getString(h,descriptor.Serial,data,data.Length);
                    if(length<=0||length>data.Length||NormalizeSerial(Encoding.ASCII.GetString(data,0,length))!=NormalizeSerial(serial))continue;
                    if(activeConfig(h,out int active)<0)active=-1;
                    var video=FindInterface(device,descriptor,active);
                    keep=true;return (h,active,video);
                }
                finally{if(!keep)closeDevice(h);}
            }
            return null;
        }
        finally{freeList(list,1);}
    }
    internal static async Task<AppleQuickTimeUsb> Open(string dll,AppleMirrorRequest request,Func<bool> allowed,CancellationToken token)
    {
        var transport=new AppleQuickTimeUsb(dll);
        try
        {
            if(!allowed())throw new IOException(I18n.Diagnostic("USB mirroring release has been revoked.", "7f8332fd4b64"));
            transport.deviceSerial=AppleUsbMux.DeviceSerial(request.Serial);
            var found=transport.Locate(transport.deviceSerial)??throw new IOException(I18n.Diagnostic("The selected Apple device is not available via libusb.", "49887d1f593b"));
            transport.handle=found.Handle;transport.originalConfig=found.Active;transport.selected=found.Video;
            if(transport.selected==null&&request.EnableDeviceConfiguration)
            {
                if(found.Active<=0)throw new IOException(I18n.Diagnostic("The current USB configuration cannot be determined.", "73f21ba84e7d"));
                int result=transport.control(transport.handle,0x40,0x52,0,2,0,0,2000);
                if(result<0&&result!=-4)Check(result,"Request Apple Video Configuration");
                transport.closeDevice(transport.handle);transport.handle=0;transport.restoreConfig=true;
                for(int i=0;i<40&&transport.selected==null;i++)
                {
                    if(!allowed())throw new IOException(I18n.Diagnostic("USB mirroring release has been revoked.", "7f8332fd4b64"));
                    await Task.Delay(300,token).ConfigureAwait(false);
                    var next=transport.Locate(request.Serial);
                    if(next==null)continue;
                    if(next.Value.Video==null){transport.closeDevice(next.Value.Handle);continue;}
                    transport.handle=next.Value.Handle;transport.selected=next.Value.Video;found=next.Value;
                }
            }
            var choice=transport.selected??throw new IOException(I18n.Diagnostic("The QuickTime USB video interface is not available. Set up compatible device drivers or share USB video mode.", "0d53d8df224d"));
            if(found.Active!=choice.Configuration)
            {
                if(!request.EnableDeviceConfiguration||transport.originalConfig<=0)
                    throw new IOException(I18n.Diagnostic("USB video configuration must be explicitly approved.", "c0b8d6f8ccc1"));
                Check(transport.setConfig(transport.handle,choice.Configuration),"Select Apple USB video configuration");
                transport.restoreConfig=true;
            }
            Check(transport.claim(transport.handle,choice.Number),"Open Apple USB video interface");
            transport.claimed=true;
            if(choice.Alternate!=0)Check(transport.setAlt(transport.handle,choice.Number,choice.Alternate),"Select Apple USB video endpoints");
            return transport;
        }
        catch(Exception error)
        {
            transport.Dispose();
            if(transport.RestoreFailed)throw new IOException(I18n.Diagnostic("USB device configuration could not be restored automatically.", "5848ce03f5d2"),error);
            throw;
        }
    }
    internal int Read(byte[] buffer,CancellationToken token)
    {
        var pin=GCHandle.Alloc(buffer,GCHandleType.Pinned);
        try
        {
            while(true)
            {
                token.ThrowIfCancellationRequested();
                int result=bulk(handle,selected!.Input,pin.AddrOfPinnedObject(),buffer.Length,out int count,250);
                if(count<0||count>buffer.Length)throw new IOException(I18n.Diagnostic("Invalid USB video data length.", "ddaa39640d0c"));
                if(result==0||result==-7&&count>0)return count;
                if(result!=-7)Check(result,"Receive Apple USB image data");
            }
        }
        finally{pin.Free();}
    }
    internal void Write(byte[] data,CancellationToken token)
    {
        var pin=GCHandle.Alloc(data,GCHandleType.Pinned);
        try
        {
            int offset=0;
            while(offset<data.Length)
            {
                token.ThrowIfCancellationRequested();
                int result=bulk(handle,selected!.Output,pin.AddrOfPinnedObject()+offset,data.Length-offset,out int length,1000);
                if(length<0||length>data.Length-offset)throw new IOException(I18n.Diagnostic("Invalid USB video broadcast length.", "3504cb66c7c2"));
                offset+=length;
                if(result!=-7)Check(result,"Send Apple USB Video Command");
                if(length==0)throw new IOException(I18n.Diagnostic("Apple USB video command could not be sent.", "d68b19972e98"));
            }
        }
        finally{pin.Free();}
    }
    public void Dispose()
    {
        if(disposed)return;disposed=true;
        if(handle==0&&restoreConfig&&deviceSerial!=null)
        {
            try{handle=Locate(deviceSerial)?.Handle??0;}
            catch(Exception error)when(error is IOException or ArgumentException){RestoreFailed=true;}
        }
        if(handle!=0)
        {
            if(claimed&&selected!=null)_=release(handle,selected.Number);
            if(restoreConfig&&originalConfig>0&&setConfig(handle,originalConfig)<0)RestoreFailed=true;
            closeDevice(handle);handle=0;
        }
        else if(restoreConfig)RestoreFailed=true;
        if(context!=0){exit(context);context=0;}
        NativeLibrary.Free(module);
    }
}
