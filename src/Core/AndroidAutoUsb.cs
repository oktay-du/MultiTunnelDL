using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record AndroidAutoUsbDevice(string Id,int Vendor,int Product,int Bus,int Address,string PortPath,bool Accessory,
    bool CanSwitch,int Interface=-1,byte Input=0,byte Output=0);
public sealed record AndroidAutoUsbListRequest(string? LibUsbPath=null,bool Confirm=false);

// Reuse the existing explicitly loaded USB runtime, device descriptors and
// bulk transport. AOA uses its own vendor controls and accessory interface.
internal sealed partial class CarlinkUsb
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int AccessoryControl(nint handle,byte requestType,byte request,ushort value,ushort index,
        [In,Out]byte[] data,ushort length,uint timeout);

    private static bool KnownAndroidVendor(int vendor)=>vendor is
        0x18d1 or 0x04e8 or 0x2717 or 0x12d1 or 0x22d9 or 0x2a70 or 0x22b8 or 0x0fce or 0x1004 or 0x0bb4 or 0x0b05 or
        0x17ef or 0x19d2 or 0x2e73 or 0x1bbb or 0x2a45 or 0x2d95 or 0x0e8d;

    private AndroidAutoUsbDevice? DescribeAndroid(nint device)
    {
        if(descriptor(device,out var descriptorValue)<0)return null;
        bool accessory=descriptorValue.Vendor==0x18d1&&descriptorValue.Product is 0x2d00 or 0x2d01 or 0x2d04 or 0x2d05;
        if(!accessory&&!KnownAndroidVendor(descriptorValue.Vendor))return null;
        if(config(device,out nint pointer)<0||pointer==0)return null;
        try
        {
            var configuration=Marshal.PtrToStructure<Configuration>(pointer);
            if(configuration.Interfaces is <1 or >64||configuration.Interface==0)return null;
            bool androidInterface=false;
            var candidates=new List<(int Interface,byte Input,byte Output)>();
            for(int i=0;i<configuration.Interfaces;i++)
            {
                var group=At<InterfaceGroup>(configuration.Interface,i);
                if(group.Count is <1 or >32||group.Alternatives==0)continue;
                for(int j=0;j<group.Count;j++)
                {
                    var item=At<InterfaceDescriptor>(group.Alternatives,j);
                    if(item.Alternative!=0)continue;
                    if(item.Class==6&&item.SubClass==1&&item.Protocol==1||
                        item.Class==0xff&&item.SubClass==0x42&&item.Protocol==1)androidInterface=true;
                    if(!accessory||item.Class!=0xff||item.SubClass!=0xff||item.Protocol!=0||
                        item.Endpoints is <2 or >32||item.Endpoint==0)continue;
                    var ends=Enumerable.Range(0,item.Endpoints).Select(index=>At<Endpoint>(item.Endpoint,index))
                        .Where(endpoint=>(endpoint.Attributes&3)==2).ToArray();
                    var incoming=ends.Where(endpoint=>(endpoint.Address&0x80)!=0).ToArray();
                    var outgoing=ends.Where(endpoint=>(endpoint.Address&0x80)==0).ToArray();
                    if(incoming.Length==1&&outgoing.Length==1&&incoming[0].MaxPacket>0&&outgoing[0].MaxPacket>0)
                        candidates.Add((item.Number,incoming[0].Address,outgoing[0].Address));
                }
            }
            if(accessory&&candidates.Count!=1||!accessory&&!androidInterface)return null;
            byte busNumber=bus(device),deviceAddress=address(device);
            byte[] chain=new byte[16];int count=ports(device,chain,chain.Length);
            string path=count is >0 and <=16?string.Join('.',chain.Take(count)):"";
            if(path.Length==0&&!accessory)return null; // AOA re-enumeration needs a stable physical port.
            string id=FormattableString.Invariant($"{busNumber}-{deviceAddress}-{descriptorValue.Vendor:X4}-{descriptorValue.Product:X4}-{path}");
            if(!accessory)return new(id,descriptorValue.Vendor,descriptorValue.Product,busNumber,deviceAddress,path,false,true);
            var candidate=candidates[0];
            return new(id,descriptorValue.Vendor,descriptorValue.Product,busNumber,deviceAddress,path,true,false,
                candidate.Interface,candidate.Input,candidate.Output);
        }
        finally{freeConfig(pointer);}
    }

    private AndroidAutoUsbDevice[] AndroidFind(Func<AndroidAutoUsbDevice,bool> match,bool attach)
    {
        var found=new List<(AndroidAutoUsbDevice Row,nint Device)>();
        nint count=list(context,out nint entries);
        if(count<0||count>4096||entries==0)throw new IOException(I18n.Diagnostic("The local Android USB list is not available.", "2d5b2f1b035a"));
        try
        {
            for(int i=0;i<(int)count;i++)
            {
                nint device=Marshal.ReadIntPtr(entries,i*IntPtr.Size);
                if(DescribeAndroid(device) is {} row&&match(row))found.Add((row,device));
            }
            if(attach&&found.Count==1)
            {
                var item=found[0];
                Check(open(item.Device,out handle),"Open the selected Android USB device");
                if(item.Row.Accessory)
                {
                    var row=item.Row;
                    selected=new(row.Id,row.Vendor,row.Product,row.Bus,row.Address,row.PortPath,row.Interface,row.Input,row.Output);
                    Check(claim(handle,row.Interface),"Opening Android Accessory Bulk Interface");
                    claimed=true;
                }
            }
            return found.Select(item=>item.Row).ToArray();
        }
        finally{freeList(entries,1);}
    }

    internal static AndroidAutoUsbDevice[] AndroidDevices(string library)
    {
        OfflineTestGuard.RequireLive("Android car USB devices");
        using var usb=new CarlinkUsb(library);
        return usb.AndroidFind(_=>true,false);
    }

    private void AndroidSwitch(string identity,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var control=Marshal.GetDelegateForFunctionPointer<AccessoryControl>(NativeLibrary.GetExport(module,"libusb_control_transfer"));
        byte[] version=new byte[2];
        int result=control(handle,0xc0,51,0,0,version,2,1000);
        Check(result,"Request Android Open Accessory version");
        if(result!=2||BinaryPrimitives.ReadUInt16LittleEndian(version) is not (1 or 2))
            throw new IOException(I18n.Diagnostic("The selected phone does not offer Android Open Accessory.", "99b1baeb5176"));
        // These identifiers select Android's automotive projection handler.
        // The serial describes this host identity; no phone data is read here.
        string[] values=["Android","Android Auto","MultiTunnelDL Desktop","2.0.1","","MTDL-"+identity[..16]];
        for(ushort index=0;index<values.Length;index++)
        {
            token.ThrowIfCancellationRequested();
            byte[] value=Encoding.UTF8.GetBytes(values[index]+"\0");
            result=control(handle,0x40,52,0,index,value,(ushort)value.Length,1000);
            Check(result,"Send Android accessory identifier");
            if(result!=value.Length)throw new IOException(I18n.Diagnostic("Android has not fully adopted the accessory identifier.", "7aeaccc8f513"));
        }
        token.ThrowIfCancellationRequested();
        result=control(handle,0x40,53,0,0,[],0,1000);
        if(result!=0&&result!=-4)Check(result,"Request Android Accessory Mode");
        if(result>0)throw new IOException(I18n.Diagnostic("Unexpected Android Accessory Start Response.", "1f528f8fa1fd"));
    }

    internal static CarlinkUsb OpenAndroid(string library,AndroidAutoUsbDevice approved,bool allowSwitch,string identity,CancellationToken token)
    {
        OfflineTestGuard.RequireLive("Android Auto USB projection");
        var usb=new CarlinkUsb(library){deviceLabel="Android Auto"};
        try
        {
            token.ThrowIfCancellationRequested();
            var exact=usb.AndroidFind(row=>row==approved,true);
            if(exact.Length!=1||usb.handle==0)throw new IOException(I18n.Diagnostic("The confirmed Android USB device has been changed.", "fd9c7d4bfbbf"));
            if(approved.Accessory)
            {
                if(!usb.claimed)throw new IOException(I18n.Diagnostic("The Android Accessory interface is not available.", "b0116d596007"));
                return usb;
            }
            if(!allowSwitch||!approved.CanSwitch||approved.PortPath.Length==0)
                throw new IOException(I18n.Diagnostic("Switching the selected phone to Accessory mode is not released.", "0fa8de5e85be"));
            usb.AndroidSwitch(identity,token);
            usb.close(usb.handle);usb.handle=0;
            long deadline=Environment.TickCount64+25000;
            while(Environment.TickCount64<deadline)
            {
                token.ThrowIfCancellationRequested();
                // USB re-enumeration changes VID/PID and device address.
                // Continue only at the exact physical port selected earlier.
                var returned=usb.AndroidFind(row=>row.Bus==approved.Bus&&row.PortPath==approved.PortPath&&row.Accessory,true);
                if(returned.Length>1)throw new IOException(I18n.Diagnostic("The Android accessory object is not clear.", "26e2987deff8"));
                if(returned.Length==1&&usb.claimed)return usb;
                token.WaitHandle.WaitOne(200);
            }
            throw new IOException(I18n.Diagnostic("The phone selected did not return with a usable Android accessory USB interface.", "05aead122fdb"));
        }
        catch{usb.Dispose();throw;}
    }
}

// GAL uses framed byte streams. libusb reads must use buffers larger than
// individual USB packets, even when the GAL reader asks for just its header.
internal sealed class AndroidAutoUsbStream(CarlinkUsb usb):Stream
{
    private readonly CancellationTokenSource stop=new();
    private readonly SemaphoreSlim reads=new(1,1),writes=new(1,1);
    private readonly byte[] buffered=new byte[32768];
    private int from,to,closed;
    public override bool CanRead=>Volatile.Read(ref closed)==0;
    public override bool CanWrite=>CanRead;
    public override bool CanSeek=>false;
    public override long Length=>throw new NotSupportedException();
    public override long Position{get=>throw new NotSupportedException();set=>throw new NotSupportedException();}
    public override void Flush(){}
    public override Task FlushAsync(CancellationToken cancellationToken)=>Task.CompletedTask;
    public override long Seek(long offset,SeekOrigin origin)=>throw new NotSupportedException();
    public override void SetLength(long value)=>throw new NotSupportedException();

    public override async ValueTask<int> ReadAsync(Memory<byte> destination,CancellationToken token=default)
    {
        if(destination.Length==0)return 0;
        ObjectDisposedException.ThrowIf(!CanRead,this);
        using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(token,stop.Token);
        await reads.WaitAsync(lifetime.Token).ConfigureAwait(false);
        try
        {
            lifetime.Token.ThrowIfCancellationRequested();
            if(from==to)
            {
                from=0;to=await Task.Run(()=>usb.Read(buffered,0,buffered.Length,lifetime.Token),lifetime.Token).ConfigureAwait(false);
            }
            int count=Math.Min(destination.Length,to-from);
            buffered.AsMemory(from,count).CopyTo(destination);from+=count;return count;
        }
        finally{reads.Release();}
    }

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> source,CancellationToken token=default)
    {
        if(source.Length==0)return;
        ObjectDisposedException.ThrowIf(!CanWrite,this);
        using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(token,stop.Token);
        await writes.WaitAsync(lifetime.Token).ConfigureAwait(false);
        var bytes=source.ToArray();
        try{await Task.Run(()=>usb.Write(bytes,lifetime.Token),lifetime.Token).ConfigureAwait(false);}
        finally{writes.Release();}
    }

    public override int Read(byte[] buffer,int offset,int count)=>ReadAsync(buffer.AsMemory(offset,count)).AsTask().GetAwaiter().GetResult();
    public override void Write(byte[] buffer,int offset,int count)=>WriteAsync(buffer.AsMemory(offset,count)).AsTask().GetAwaiter().GetResult();
    public override Task<int> ReadAsync(byte[] buffer,int offset,int count,CancellationToken token)=>
        ReadAsync(buffer.AsMemory(offset,count),token).AsTask();
    public override Task WriteAsync(byte[] buffer,int offset,int count,CancellationToken token)=>
        WriteAsync(buffer.AsMemory(offset,count),token).AsTask();
    protected override void Dispose(bool disposing)
    {
        if(disposing&&Interlocked.Exchange(ref closed,1)==0)
        {
            stop.Cancel();reads.Wait();writes.Wait();
            try{usb.Dispose();Array.Clear(buffered);}
            finally{writes.Release();reads.Release();stop.Dispose();}
        }
        base.Dispose(disposing);
    }
}
