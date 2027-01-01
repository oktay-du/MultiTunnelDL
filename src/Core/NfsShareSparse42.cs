using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

namespace MultiTunnelDL.Core;

internal sealed partial class NfsShareProtocol
{
    private async Task<XdrWriter> SpaceRange42(Context4 context,XdrReader reader,bool allocate,CancellationToken token)
    {
        var node=context.File;
        byte[] state=StateArgument41(context,reader);ulong offset=reader.ULong(),count=reader.ULong();
        if(node.Metadata.Directory)throw new NfsStatusException(10083);
        if(node.Upload is not {Published:false} upload)throw new NfsStatusException(ReadOnly);
        var owner=IoState4(node,state,2);
        if(offset>(ulong)files.Maximum||count>(ulong)files.Maximum-offset)
            throw new NfsStatusException(allocate?NoSpace:Invalid);
        if(count==0)return new();
        ulong end=offset+count;
        ulong first=allocate&&end>(ulong)upload.Length?Math.Min(offset,(ulong)upload.Length):offset;
        ulong checkedEnd=allocate?end:Math.Min(end,(ulong)upload.Length);
        if(checkedEnd>first)CheckIoLocks4(node,first,checkedEnd-first,true,owner);
        Require(token);
        int error=allocate?await upload.AllocateRange((long)offset,(long)count,token).ConfigureAwait(false):
            await upload.DeallocateRange((long)offset,(long)count,token).ConfigureAwait(false);
        if(error!=0)throw new NfsStatusException(error switch{1 or 50=>NotSupported,5=>Permission,87=>Invalid,39 or 112=>NoSpace,_=>5U});
        Change4(node);return new();
    }
    private async Task<XdrWriter> ReadPlus42(Context4 context,XdrReader reader,CancellationToken token)
    {
        var chunk=await ReadData4(context,reader,token).ConfigureAwait(false);
        var answer=new XdrWriter().Bool(chunk.Eof);
        if(chunk.Data.Length==0)return answer.UInt(0);
        // RFC 7862 permits zero-filled data to be returned as a hole.
        bool hole=chunk.Data.AsSpan().IndexOfAnyExcept((byte)0)<0;
        answer.UInt(1).UInt(hole?1U:0U).ULong(chunk.Offset);
        if(hole)return answer.ULong((ulong)chunk.Data.Length);
        sent(chunk.Data.Length);return answer.Opaque(chunk.Data);
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct AllocatedRange42
    {
        internal long Offset,Length;
    }
    private const uint QueryAllocatedRanges42=0x000940cf;
    [DllImport("kernel32.dll",SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle handle,uint code,ref AllocatedRange42 input,uint inputBytes,
        out AllocatedRange42 output,uint outputBytes,out uint returned,nint overlapped);

    private static long? FindAllocated42(FileStream stream,long offset,bool hole)
    {
        long length=stream.Length;
        if(!OperatingSystem.IsWindows()||(File.GetAttributes(stream.Name)&FileAttributes.SparseFile)==0)
            return hole?length:offset<length?offset:null;
        // The held read handle prevents another writer replacing the file.
        // Use a synchronous second read handle for the filesystem control call.
        using var query=new FileStream(LocalShareFiles.ValidatePath(stream.Name),FileMode.Open,FileAccess.Read,FileShare.Read,1,FileOptions.None);
        if(query.Length!=length)throw new IOException(I18n.Diagnostic("NFSv4.2 file length has been changed.", "88462714ae69"));
        for(int i=0;offset<length&&i<256;i++)
        {
            var input=new AllocatedRange42{Offset=offset,Length=length-offset};
            bool success=DeviceIoControl(query.SafeFileHandle,QueryAllocatedRanges42,ref input,16,out var range,16,out uint returned,0);
            int error=success?0:Marshal.GetLastWin32Error();
            if(!success&&error!=234)
            {
                if(error is 1 or 50 or 87)return hole?length:offset;
                throw new IOException(I18n.Diagnostic("NFSv4.2 memory areas could not be read.", "d64eb0b7466d"));
            }
            if(returned==0&&success)return hole?offset:null;
            if(returned!=16||range.Offset<0||range.Length<=0||range.Offset>long.MaxValue-range.Length)
                throw new IOException(I18n.Diagnostic("NFSv4.2 memory area invalid.", "6e6719b9178a"));
            long first=Math.Max(offset,range.Offset),end=Math.Min(length,range.Offset+range.Length);
            if(first>=length)return hole?offset:null;
            if(!hole)return first;
            if(first>offset)return offset;
            if(end<=offset)throw new IOException(I18n.Diagnostic("NFSv4.2 memory query is not making any progress.", "8823ab1366be"));
            offset=end;
        }
        if(offset<length)throw new NfsStatusException(NotSupported);
        return hole?length:null;
    }
    private XdrWriter Seek42(Context4 context,XdrReader reader)
    {
        var node=context.File;byte[] state=StateArgument41(context,reader);
        ulong offset=reader.ULong();uint what=reader.UInt();
        if(what>1)throw new NfsStatusException(Invalid);
        if(offset>long.MaxValue)throw new NfsStatusException(6);
        if(node.Metadata.Directory)throw new NfsStatusException(IsDirectory);
        if(node.Upload is {Published:false})throw new NfsStatusException(Permission);
        var owner=ReadOwner4(node,state);
        using var input=files.Read(node.Entry);
        if(offset>(ulong)input.Length)throw new NfsStatusException(6);
        long? found=FindAllocated42(input,(long)offset,what==1);
        ulong target=(ulong)(found??input.Length);
        CheckIoLocks4(node,offset,target-offset+(target<(ulong)input.Length?1UL:0UL),false,owner);
        return new XdrWriter().Bool(found==null||target==(ulong)input.Length).ULong(target);
    }
    private async Task<XdrWriter> CopyWithinShare42(Context4 context,XdrReader reader,CancellationToken token)
    {
        var source=context.SavedFile;var destination=context.File;
        byte[] sourceState=StateArgument41(context,reader),destinationState=StateArgument41(context,reader);
        ulong sourceOffset=reader.ULong(),destinationOffset=reader.ULong(),requested=reader.ULong();
        _=reader.Bool();_=reader.Bool();uint otherServers=reader.UInt();
        // Accept only copies within this already approved private share.
        // An implementation accepting remote servers would need separate
        // server-to-server authorization and a different transfer path.
        if(otherServers!=0)throw new NfsStatusException(NotSupported);
        if(source==destination||source.Metadata.Directory||destination.Metadata.Directory)
            throw new NfsStatusException(Invalid);
        if(source.Upload is {Published:false}||destination.Upload is not {Published:false} upload)
            throw new NfsStatusException(ReadOnly);
        var sourceOwner=IoState4(source,sourceState,1);var destinationOwner=IoState4(destination,destinationState,2);
        using var input=files.Read(source.Entry);
        ulong length=(ulong)input.Length;
        if(sourceOffset>length||requested>length-sourceOffset||destinationOffset>(ulong)files.Maximum)
            throw new NfsStatusException(Invalid);
        ulong count=requested==0?length-sourceOffset:requested;
        if(count>(ulong)files.Maximum-destinationOffset)throw new NfsStatusException(NoSpace);
        // A client may request additional ranges. Bound synchronous work per
        // COMPOUND instead of holding the shared server lock for a large file.
        count=Math.Min(count,8UL*1024*1024);
        CheckIoLocks4(source,sourceOffset,count,false,sourceOwner);
        CheckIoLocks4(destination,destinationOffset,count,true,destinationOwner);
        input.Position=(long)sourceOffset;
        var buffer=new byte[65536];ulong copied=0;
        while(copied<count)
        {
            Require(token);int block=(int)Math.Min((ulong)buffer.Length,count-copied);
            try
            {
                await input.ReadExactlyAsync(buffer.AsMemory(0,block),token).ConfigureAwait(false);
                await upload.Write((long)(destinationOffset+copied),buffer.AsMemory(0,block),token).ConfigureAwait(false);
                copied+=(ulong)block;
            }
            catch(IOException)when(copied>0&&allowed()&&!token.IsCancellationRequested){break;}
        }
        await upload.Flush(token).ConfigureAwait(false);
        if(copied>0)Change4(destination);
        return new XdrWriter().UInt(0).ULong(copied).UInt(2).Fixed(writeVerifier).Bool(true).Bool(true);
    }
    private async Task<XdrWriter> CloneWithinShare42(Context4 context,XdrReader reader,CancellationToken token)
    {
        var source=context.SavedFile;var destination=context.File;
        byte[] sourceState=StateArgument41(context,reader),destinationState=StateArgument41(context,reader);
        ulong start=reader.ULong(),target=reader.ULong(),count=reader.ULong();
        if(source.Metadata.Directory||destination.Metadata.Directory)throw new NfsStatusException(10083);
        if(source==destination||source.Upload is {Published:false}||destination.Upload is not {Published:false} upload)
            throw new NfsStatusException(ReadOnly);
        var sourceOwner=IoState4(source,sourceState,1);var destinationOwner=IoState4(destination,destinationState,2);
        uint blockSize=files.CloneBlockSize;
        if(blockSize==0)throw new NfsStatusException(NotSupported);
        using var input=files.Read(source.Entry);
        ulong length=(ulong)input.Length;
        if(start>length||count>length-start||target>(ulong)files.Maximum||start%blockSize!=0||target%blockSize!=0)
            throw new NfsStatusException(Invalid);
        if(count==0)count=length-start;
        if(count>(ulong)files.Maximum-target)throw new NfsStatusException(NoSpace);
        if(count>=4UL*1024*1024*1024)throw new NfsStatusException(NotSupported);
        if(count%blockSize!=0&&(start+count!=length||target+count<(ulong)upload.Length))throw new NfsStatusException(Invalid);
        CheckIoLocks4(source,start,count,false,sourceOwner);CheckIoLocks4(destination,target,count,true,destinationOwner);
        Require(token);
        int error=await upload.CloneRange(input,(long)start,(long)target,(long)count,blockSize,token).ConfigureAwait(false);
        if(error!=0)throw new NfsStatusException(error switch{1 or 17 or 50=>NotSupported,5=>Permission,87=>Invalid,39 or 112=>NoSpace,_=>5U});
        if(count>0)Change4(destination);return new();
    }
}
