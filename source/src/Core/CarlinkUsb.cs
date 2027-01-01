using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record CarlinkUsbDevice(string Id,int Vendor,int Product,int Bus,int Address,string PortPath,int Interface,byte Input,byte Output);
public sealed record CarlinkUsbListRequest(string? LibUsbPath=null,bool Confirm=false);

// Host-side USB transport for CPC200-CCPA / AutoKit compatible adapters.
// Only the already active vendor-specific bulk interface is claimed.
internal sealed partial class CarlinkUsb:IDisposable
{
    [StructLayout(LayoutKind.Sequential,Pack=1)]
    private struct Descriptor
    {
        internal byte Length,Type;internal ushort Usb;internal byte Class,SubClass,Protocol,MaxPacket;
        internal ushort Vendor,Product,Version;internal byte Manufacturer,ProductString,Serial,Configurations;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Configuration
    {
        internal byte Length,Type;internal ushort Total;internal byte Interfaces,Value,String,Attributes,Power;
        internal nint Interface,Extra;internal int ExtraLength;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct InterfaceGroup {internal nint Alternatives;internal int Count;}
    [StructLayout(LayoutKind.Sequential)]
    private struct InterfaceDescriptor
    {
        internal byte Length,Type,Number,Alternative,Endpoints,Class,SubClass,Protocol,String;
        internal nint Endpoint,Extra;internal int ExtraLength;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Endpoint
    {
        internal byte Length,Type,Address,Attributes;internal ushort MaxPacket;
        internal byte Interval,Refresh,Synch;internal nint Extra;internal int ExtraLength;
    }
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int Init(out nint context);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate void Exit(nint context);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate nint DeviceList(nint context,out nint list);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate void FreeList(nint list,int unref);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int GetDescriptor(nint device,out Descriptor descriptor);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate byte DeviceByte(nint device);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int GetPorts(nint device,[Out]byte[] ports,int count);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int GetConfig(nint device,out nint descriptor);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate void FreeConfig(nint descriptor);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int OpenDevice(nint device,out nint handle);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate void CloseDevice(nint handle);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int Claim(nint handle,int index);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int Release(nint handle,int index);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int Bulk(nint handle,byte endpoint,nint data,int length,out int transferred,uint timeout);
    private readonly nint module;
    private readonly Exit exit;
    private readonly DeviceList list;
    private readonly FreeList freeList;
    private readonly GetDescriptor descriptor;
    private readonly DeviceByte bus,address;
    private readonly GetPorts ports;
    private readonly GetConfig config;
    private readonly FreeConfig freeConfig;
    private readonly OpenDevice open;
    private readonly CloseDevice close;
    private readonly Claim claim;
    private readonly Release release;
    private readonly Bulk bulk;
    private nint context,handle;
    private CarlinkUsbDevice? selected;
    private string deviceLabel="Carlinkit";
    private bool claimed,disposed;
    private CarlinkUsb(string library)
    {
        if(!Path.GetFileName(library).Equals("libusb-1.0.dll",StringComparison.OrdinalIgnoreCase))
            throw new FormatException(I18n.Diagnostic("Select a compatible libusb-1.0.dll.", "83d5be481e13"));
        module=NativeLibrary.Load(library,typeof(CarlinkUsb).Assembly,DllImportSearchPath.System32);
        try
        {
            T Fn<T>(string name)where T:Delegate=>Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(module,name));
            exit=Fn<Exit>("libusb_exit");list=Fn<DeviceList>("libusb_get_device_list");freeList=Fn<FreeList>("libusb_free_device_list");
            descriptor=Fn<GetDescriptor>("libusb_get_device_descriptor");bus=Fn<DeviceByte>("libusb_get_bus_number");address=Fn<DeviceByte>("libusb_get_device_address");
            ports=Fn<GetPorts>("libusb_get_port_numbers");config=Fn<GetConfig>("libusb_get_active_config_descriptor");
            freeConfig=Fn<FreeConfig>("libusb_free_config_descriptor");open=Fn<OpenDevice>("libusb_open");close=Fn<CloseDevice>("libusb_close");
            claim=Fn<Claim>("libusb_claim_interface");release=Fn<Release>("libusb_release_interface");bulk=Fn<Bulk>("libusb_bulk_transfer");
            Check(Fn<Init>("libusb_init")(out context),"Initialize USB runtime");
        }
        catch{NativeLibrary.Free(module);throw;}
    }
    private static void Check(int result,string operation)
    {if(result<0)throw new IOException(operation+" · USB "+result.ToString(CultureInfo.InvariantCulture));}
    private static T At<T>(nint pointer,int index)where T:struct=>Marshal.PtrToStructure<T>(pointer+index*Marshal.SizeOf<T>());
    private CarlinkUsbDevice? Describe(nint device)
    {
        if(descriptor(device,out var d)<0||d.Vendor!=0x1314||d.Product is not (0x1520 or 0x1521))return null;
        if(config(device,out nint pointer)<0||pointer==0)return null;
        try
        {
            var configuration=Marshal.PtrToStructure<Configuration>(pointer);
            if(configuration.Interfaces is <1 or >64||configuration.Interface==0)return null;
            var candidates=new List<(int Interface,byte Input,byte Output)>();
            for(int i=0;i<configuration.Interfaces;i++)
            {
                var group=At<InterfaceGroup>(configuration.Interface,i);
                if(group.Count is <1 or >32||group.Alternatives==0)continue;
                for(int j=0;j<group.Count;j++)
                {
                    var item=At<InterfaceDescriptor>(group.Alternatives,j);
                    if(item.Class!=0xff||item.Alternative!=0||item.Endpoints is <2 or >32||item.Endpoint==0)continue;
                    var ends=Enumerable.Range(0,item.Endpoints).Select(index=>At<Endpoint>(item.Endpoint,index))
                        .Where(endpoint=>(endpoint.Attributes&3)==2).ToArray();
                    var inputs=ends.Where(endpoint=>(endpoint.Address&0x80)!=0).ToArray();
                    var outputs=ends.Where(endpoint=>(endpoint.Address&0x80)==0).ToArray();
                    if(inputs.Length==1&&outputs.Length==1&&inputs[0].MaxPacket>0&&outputs[0].MaxPacket>0)
                        candidates.Add((item.Number,inputs[0].Address,outputs[0].Address));
                }
            }
            if(candidates.Count!=1)return null;
            byte busNumber=bus(device),deviceAddress=address(device);byte[] chain=new byte[16];int count=ports(device,chain,chain.Length);
            string path=count is >0 and <=16?string.Join('.',chain.Take(count)):deviceAddress.ToString(CultureInfo.InvariantCulture);
            var choice=candidates[0];
            string id=FormattableString.Invariant($"{busNumber}-{deviceAddress}-{d.Vendor:X4}-{d.Product:X4}-{path}-{choice.Interface}");
            return new(id,d.Vendor,d.Product,busNumber,deviceAddress,path,choice.Interface,choice.Input,choice.Output);
        }
        finally{freeConfig(pointer);}
    }
    private CarlinkUsbDevice[] Find(string? exact,bool attach)
    {
        var found=new List<CarlinkUsbDevice>();
        nint count=list(context,out nint entries);
        if(count<0||count>4096||entries==0)throw new IOException(I18n.Diagnostic("The local USB device list is not available.", "f65a8b2cd738"));
        try
        {
            for(int i=0;i<(int)count;i++)
            {
                nint device=Marshal.ReadIntPtr(entries,i*IntPtr.Size);
                if(Describe(device) is not {} row||exact!=null&&row.Id!=exact)continue;
                found.Add(row);
                if(!attach)continue;
                Check(open(device,out handle),"Open the selected Carlinkit adapter");
                selected=row;
                Check(claim(handle,row.Interface),"Opening USB Bulk Interface");
                claimed=true;break;
            }
            return found.ToArray();
        }
        finally{freeList(entries,1);}
    }
    internal static CarlinkUsbDevice[] Devices(string library)
    {
        using var usb=new CarlinkUsb(library);return usb.Find(null,false);
    }
    internal static CarlinkUsb Open(string library,string exact)
    {
        var usb=new CarlinkUsb(library);
        try
        {
            if(usb.Find(exact,true).Length!=1||!usb.claimed)
                throw new IOException(I18n.Diagnostic("The selected Carlinkit adapter is no longer available.", "eb6dd16bb7c1"));
            return usb;
        }
        catch{usb.Dispose();throw;}
    }
    internal int Read(byte[] data,int offset,int length,CancellationToken token)
    {
        var pinned=GCHandle.Alloc(data,GCHandleType.Pinned);
        try
        {
            while(true)
            {
                token.ThrowIfCancellationRequested();
                int result=bulk(handle,selected!.Input,pinned.AddrOfPinnedObject()+offset,length,out int read,250);
                if(read<0||read>length)throw new IOException((I18n.Diagnostic("Invalidity", "58365bdfe86a") + " ")+deviceLabel+I18n.Diagnostic("-USB length.", "c84b2fbdd60d"));
                if(result!=0&&result!=-7)Check(result,deviceLabel+"-receive USB data");
                if(read>0)return read;
            }
        }
        finally{pinned.Free();}
    }
    internal void Write(byte[] data,CancellationToken token)
    {
        if(data.Length==0)return;
        var pinned=GCHandle.Alloc(data,GCHandleType.Pinned);
        try
        {
            int offset=0;
            while(offset<data.Length)
            {
                token.ThrowIfCancellationRequested();
                int result=bulk(handle,selected!.Output,pinned.AddrOfPinnedObject()+offset,data.Length-offset,out int sent,1000);
                if(sent<0||sent>data.Length-offset)throw new IOException((I18n.Diagnostic("Invalidity", "58365bdfe86a") + " ")+deviceLabel+I18n.Diagnostic("-USB transmission length.", "c74662e5925e"));
                if(result!=0&&result!=-7)Check(result,deviceLabel+"Send USB command");
                if(sent==0)throw new IOException(deviceLabel+(" " + I18n.Diagnostic("does not accept USB data.", "29b2ccff93f5")));
                offset+=sent;
            }
        }
        finally{pinned.Free();}
    }
    public void Dispose()
    {
        if(disposed)return;disposed=true;
        try
        {
            if(handle!=0){if(claimed)release(handle,selected!.Interface);close(handle);}
        }
        finally{if(context!=0)exit(context);NativeLibrary.Free(module);}
    }
}

internal sealed record CarlinkMessage(uint Type,byte[] Data);
internal static class CarlinkWire
{
    private const uint Magic=0x55aa55aa;
    internal static uint Number(ReadOnlySpan<byte> bytes)=>BinaryPrimitives.ReadUInt32LittleEndian(bytes);
    internal static byte[] Words(params uint[] values)
    {
        byte[] bytes=new byte[values.Length*4];
        for(int i=0;i<values.Length;i++)BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(i*4),values[i]);
        return bytes;
    }
    internal static byte[] Header(uint type,int length)
    {
        if(length is <0 or >8*1024*1024||type>0xffff)throw new FormatException(I18n.Diagnostic("Invalid Carlinkit package.", "440fab49d3ed"));
        return Words(Magic,(uint)length,type,~type);
    }
    internal static CarlinkMessage Read(CarlinkUsb usb,CancellationToken token)
    {
        byte[] Exact(int length)
        {
            byte[] bytes=new byte[length];int at=0;
            while(at<length)at+=usb.Read(bytes,at,length-at,token);
            return bytes;
        }
        byte[] header=Exact(16);uint magic=Number(header),length=Number(header.AsSpan(4)),type=Number(header.AsSpan(8));
        if(magic!=Magic||length>8*1024*1024||type>0xffff||Number(header.AsSpan(12))!=~type)
            throw new IOException(magic==0x55bb55bb?I18n.Diagnostic("The adapter requires a different USB encryption mode.", "8df60200718c"):I18n.Diagnostic("Invalid Carlinkit USB package header.", "062c6a9ed939"));
        return new(type,Exact((int)length));
    }
    internal static byte[] Open(int width,int height,int fps)=>Words((uint)width,(uint)height,(uint)fps,5,49152,2,2);
    internal static byte[] DisplayFile(bool dpi,int value)
    {
        // The two volatile display parameters are the entire allowed upload
        // surface. The host never provides arbitrary adapter paths.
        byte[] path=Encoding.ASCII.GetBytes(dpi?"/tmp/screen_dpi\0":"/tmp/night_mode\0");
        return [..Words((uint)path.Length),..path,..Words(4,(uint)value)];
    }
    internal static byte[] SingleTouch(string action,int x,int y)
    {
        uint type=action switch{"down"=>14u,"move"=>15u,"up"=>16u,_=>throw new FormatException(I18n.Diagnostic("Unknown touch action.", "9cac99365c76"))};
        return Words(type,(uint)x,(uint)y,0);
    }
    internal static byte[] MultiTouch(string action,int x,int y,int pointer)
    {
        uint type=action switch{"up"=>0u,"down"=>1u,"move"=>2u,_=>throw new FormatException(I18n.Diagnostic("Unknown touch action.", "9cac99365c76"))};
        return Words(unchecked((uint)BitConverter.SingleToInt32Bits(x/10000f)),
            unchecked((uint)BitConverter.SingleToInt32Bits(y/10000f)),type,(uint)pointer);
    }
}
