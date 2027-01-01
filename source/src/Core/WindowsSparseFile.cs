using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using System.Text;

namespace MultiTunnelDL.Core;

internal static class WindowsSparseFile
{
    private const uint SetSparse=0x000900c4,SetZeroData=0x000980c8,DuplicateExtents=0x00098344;
    private const int IoPending=997,OperationAborted=995;
    [StructLayout(LayoutKind.Sequential)]
    private struct Overlapped
    {
        internal nuint Internal,InternalHigh;
        internal uint Offset,OffsetHigh;
        internal nint Event;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct ZeroRange
    {
        internal long Start,End;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct StandardInfo
    {
        internal long AllocationSize,EndOfFile;
        internal uint Links;
        internal byte DeletePending,Directory;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct AttributeInfo
    {
        internal uint Attributes,ReparseTag;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct CloneExtent
    {
        internal nint Source;
        internal long SourceOffset,TargetOffset,Count;
    }
    [DllImport("kernel32.dll",SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle handle,uint code,nint input,uint inputBytes,
        nint output,uint outputBytes,out uint returned,nint overlapped);
    [DllImport("kernel32.dll",SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetOverlappedResult(SafeFileHandle handle,nint overlapped,out uint transferred,[MarshalAs(UnmanagedType.Bool)]bool wait);
    [DllImport("kernel32.dll",SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool CancelIoEx(SafeFileHandle handle,nint overlapped);
    [DllImport("kernel32.dll",SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle,int kind,ref long info,uint size);
    [DllImport("kernel32.dll",SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle,int kind,out StandardInfo info,uint size);
    [DllImport("kernel32.dll",SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle,int kind,out AttributeInfo info,uint size);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumePathName(string file,StringBuilder volume,uint capacity);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeInformation(string root,nint volumeName,uint volumeNameLength,out uint serial,out uint maximumName,
        out uint flags,nint filesystem,uint filesystemLength);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetDiskFreeSpace(string root,out uint sectors,out uint bytesPerSector,out uint free,out uint total);

    private static int Control(FileStream stream,uint code,nint input,uint size,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(!OperatingSystem.IsWindows())return 50;
        var handle=stream.SafeFileHandle;
        if(!stream.IsAsync)
            return DeviceIoControl(handle,code,input,size,0,0,out _,0)?0:Marshal.GetLastWin32Error();
        using var completed=new EventWaitHandle(false,EventResetMode.ManualReset);
        nint native=Marshal.AllocHGlobal(Marshal.SizeOf<Overlapped>());
        try
        {
            // The event's low bit prevents posting foreign completions to the
            // completion port owned by the .NET asynchronous FileStream.
            Marshal.StructureToPtr(new Overlapped{Event=completed.SafeWaitHandle.DangerousGetHandle()|(nint)1},native,false);
            if(DeviceIoControl(handle,code,input,size,0,0,out _,native))return 0;
            int error=Marshal.GetLastWin32Error();
            if(error!=IoPending)return error;
            using var registration=token.Register(()=>CancelIoEx(handle,native));
            if(GetOverlappedResult(handle,native,out _,true))return 0;
            error=Marshal.GetLastWin32Error();
            if(error==OperationAborted)token.ThrowIfCancellationRequested();
            return error;
        }
        finally{Marshal.FreeHGlobal(native);}
    }

    internal static bool TrySparse(FileStream stream,CancellationToken token)
    {
        return Control(stream,SetSparse,0,0,token)==0;
    }

    internal static int Zero(FileStream stream,long start,long end,CancellationToken token)
    {
        if(start<0||end<=start||end>stream.Length)throw new ArgumentOutOfRangeException(nameof(end));
        nint input=Marshal.AllocHGlobal(Marshal.SizeOf<ZeroRange>());
        try
        {
            Marshal.StructureToPtr(new ZeroRange{Start=start,End=end},input,false);
            return Control(stream,SetZeroData,input,(uint)Marshal.SizeOf<ZeroRange>(),token);
        }
        finally{Marshal.FreeHGlobal(input);}
    }

    internal static int Allocate(FileStream stream,long size)
    {
        if(!OperatingSystem.IsWindows())return 50;
        var handle=stream.SafeFileHandle;
        if(!GetFileInformationByHandleEx(handle,9,out AttributeInfo attributes,(uint)Marshal.SizeOf<AttributeInfo>()))
            return Marshal.GetLastWin32Error();
        if((attributes.Attributes&(uint)(FileAttributes.SparseFile|FileAttributes.Compressed|FileAttributes.ReparsePoint))!=0)return 50;
        if(!GetFileInformationByHandleEx(handle,1,out StandardInfo current,(uint)Marshal.SizeOf<StandardInfo>()))return Marshal.GetLastWin32Error();
        long desired=Math.Max(size,Math.Max(current.AllocationSize,current.EndOfFile));
        if(desired==current.AllocationSize)return 0;
        if(!SetFileInformationByHandle(handle,5,ref desired,8))return Marshal.GetLastWin32Error();
        if(!GetFileInformationByHandleEx(handle,1,out StandardInfo observed,(uint)Marshal.SizeOf<StandardInfo>()))return Marshal.GetLastWin32Error();
        return observed.AllocationSize>=size?0:112;
    }
    internal static long? Allocated(FileStream stream)
    {
        if(!OperatingSystem.IsWindows())return null;
        return GetFileInformationByHandleEx(stream.SafeFileHandle,1,out StandardInfo info,(uint)Marshal.SizeOf<StandardInfo>())&&info.AllocationSize>=0?
            info.AllocationSize:null;
    }
    private static string? CloneVolume(string path)
    {
        if(!OperatingSystem.IsWindows())return null;
        var volume=new StringBuilder(1024);
        if(!GetVolumePathName(path,volume,(uint)volume.Capacity))return null;
        string root=volume.ToString();
        if(!GetVolumeInformation(root,0,0,out _,out _,out uint flags,0,0)||(flags&0x08000000)==0)return null;
        return root;
    }
    internal static uint CloneBlockSize(string path)
    {
        string? volume=CloneVolume(path);
        if(volume==null||!GetDiskFreeSpace(volume,out uint sectors,out uint bytesPerSector,out _,out _))return 0;
        ulong size=(ulong)sectors*bytesPerSector;
        return size is >=512 and <=65536&&(size&(size-1))==0?(uint)size:0;
    }
    internal static bool SameCloneVolume(FileStream source,FileStream target)
    {
        string? left=CloneVolume(source.Name),right=CloneVolume(target.Name);
        return left!=null&&right!=null&&left.Equals(right,StringComparison.OrdinalIgnoreCase);
    }
    internal static int Clone(FileStream source,FileStream target,long start,long destination,long count,CancellationToken token)
    {
        if(count<=0||count>=4L*1024*1024*1024||start<0||destination<0||count>source.Length-start||count>target.Length-destination)
            return 87;
        var handle=source.SafeFileHandle;bool added=false;
        nint input=Marshal.AllocHGlobal(Marshal.SizeOf<CloneExtent>());
        try
        {
            handle.DangerousAddRef(ref added);
            Marshal.StructureToPtr(new CloneExtent{Source=handle.DangerousGetHandle(),SourceOffset=start,TargetOffset=destination,Count=count},input,false);
            return Control(target,DuplicateExtents,input,(uint)Marshal.SizeOf<CloneExtent>(),token);
        }
        finally{if(added)handle.DangerousRelease();Marshal.FreeHGlobal(input);}
    }
}

internal sealed class SparseDownloadWriter(Stream output)
{
    private readonly bool eligible=output is FileStream {CanSeek:true} file&&file.Position==0&&file.Length==0;
    private bool tried,sparse;
    internal async ValueTask Write(byte[] data,CancellationToken token)
    {
        if(eligible&&data.Length>0&&output is FileStream file&&file.CanSeek&&data.AsSpan().IndexOfAnyExcept((byte)0)<0)
        {
            if(!tried)
            {
                tried=true;
                // Only the new, owned download staging file is eligible.
                if(file.Position==file.Length)
                {
                    await file.FlushAsync(token).ConfigureAwait(false);
                    sparse=WindowsSparseFile.TrySparse(file,token);
                }
            }
            if(sparse&&file.Position==file.Length)
            {
                long end=checked(file.Position+data.Length);
                file.SetLength(end);file.Position=end;return;
            }
        }
        await output.WriteAsync(data,token).ConfigureAwait(false);
    }
}
