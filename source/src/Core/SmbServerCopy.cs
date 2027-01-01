using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

internal sealed partial class SmbServerConnection
{
    private const uint ResumeKeyIoctl=0x00140078,CopyChunkIoctl=0x001440f2,CopyChunkWriteIoctl=0x001480f2,CloneExtentsIoctl=0x00098344;
    private const uint CopyChunkCount=256,CopyChunkSize=1024*1024,CopyTotalSize=16*1024*1024;
    private sealed record ServerCopyChunk(long Source,long Destination,int Length);
    private static bool HasReadData(Handle handle)=>(handle.Access&0x90000001U)!=0;
    private static bool HasWriteData(Handle handle)=>(handle.Access&0x50000002U)!=0;
    private static bool HasAppendData(Handle handle)=>(handle.Access&0x50000004U)!=0;

    private static SmbServerWire.Result CopyResult(uint code,Handle handle,uint status,byte[] payload)
    {
        byte[] response=new byte[48+payload.Length];
        SmbWire.U16(response,0,49);SmbWire.U32(response,4,code);handle.Id.CopyTo(response,8);
        SmbWire.U32(response,24,112);
        SmbWire.U32(response,32,112);SmbWire.U32(response,36,(uint)payload.Length);
        payload.CopyTo(response,48);
        return new(status,response);
    }
    private static byte[] CopyCounts(uint chunks,uint lastBytes,uint total)
    {
        var result=new byte[12];
        SmbWire.U32(result,0,chunks);SmbWire.U32(result,4,lastBytes);SmbWire.U32(result,8,total);return result;
    }
    private static SmbServerWire.Result CopyLimits(uint code,Handle destination)=>
        CopyResult(code,destination,SmbServerWire.InvalidParameter,CopyCounts(CopyChunkCount,CopyChunkSize,CopyTotalSize));

    private async Task<SmbServerWire.Result> CopyIoctl(SmbServerWire.Header request,byte[] body,uint code,byte[]? related,CancellationToken token)
    {
        var destination=Get(body,8,related);
        if(destination==null)return SmbServerWire.Error(SmbServerWire.FileClosed);
        uint inputOffset=SmbWire.U32(body,24),inputLength=SmbWire.U32(body,28),maximumOutput=SmbWire.U32(body,44);
        if(SmbWire.U32(body,48)!=1||SmbWire.U32(body,40)!=0||inputLength>0&&inputOffset<120)
            return SmbServerWire.Error(SmbServerWire.InvalidParameter);
        if(code==ResumeKeyIoctl)
        {
            if(inputLength!=0||maximumOutput<32)return SmbServerWire.Error(SmbServerWire.InvalidParameter);
            if(destination.Reading==null||!HasReadData(destination))return SmbServerWire.Error(SmbServerWire.AccessDenied);
            destination.ResumeKey??=RandomNumberGenerator.GetBytes(24);
            byte[] result=new byte[32];destination.ResumeKey.CopyTo(result,0);
            return CopyResult(code,destination,0,result);
        }
        if(destination.Upload is not {Published:false} upload||!HasWriteData(destination)&&!HasAppendData(destination))
            return SmbServerWire.Error(SmbServerWire.AccessDenied);
        if(code==CloneExtentsIoctl)
            return await CloneIoctl(request,destination,upload,inputOffset,inputLength,token).ConfigureAwait(false);
        if(maximumOutput<12)return SmbServerWire.Error(SmbServerWire.InvalidParameter);
        if(inputLength<32||inputLength>32+CopyChunkCount*24)return CopyLimits(code,destination);
        byte[] input=SmbWire.Buffer(request.Packet,inputOffset,inputLength,32+(int)CopyChunkCount*24);
        var source=handles.Values.FirstOrDefault(handle=>handle.ResumeKey is {} key&&CryptographicOperations.FixedTimeEquals(key,input.AsSpan(0,24)));
        if(source==null)return SmbServerWire.Error(SmbServerWire.NameNotFound);
        if(source.Reading==null||!HasReadData(source)||code==CopyChunkIoctl&&!HasReadData(destination))
            return SmbServerWire.Error(SmbServerWire.AccessDenied);
        uint count=SmbWire.U32(input,24);
        if(count==0||count>CopyChunkCount||32+count*24!=inputLength)return CopyLimits(code,destination);
        var chunks=new List<ServerCopyChunk>((int)count);
        ulong destinationLength=(ulong)upload.Length,totalLength=0;
        long sourceLength=source.Reading.Length;
        for(int index=0;index<count;index++)
        {
            int offset=32+index*24;
            ulong start=SmbWire.U64(input,offset),target=SmbWire.U64(input,offset+8);
            uint length=SmbWire.U32(input,offset+16);
            if(target==ulong.MaxValue)target=destinationLength;
            if(start>long.MaxValue||target>long.MaxValue||length==0||length>CopyChunkSize||totalLength+length>CopyTotalSize)
                return CopyLimits(code,destination);
            if(!HasWriteData(destination)&&target!=destinationLength)return SmbServerWire.Error(SmbServerWire.AccessDenied);
            if(start>(ulong)sourceLength||length>(ulong)sourceLength-start)
                return CopyResult(code,destination,SmbWire.EndOfFile,CopyCounts(0,0,0));
            if(target>(ulong)files.Maximum||length>(ulong)files.Maximum-target)
                return CopyResult(code,destination,SmbServerWire.DiskFull,CopyCounts(0,0,0));
            totalLength+=length;destinationLength=Math.Max(destinationLength,target+length);
            chunks.Add(new((long)start,(long)target,(int)length));
        }
        byte[] buffer=new byte[SmbWire.Chunk];
        uint completed=0,last=0,total=0;
        try
        {
            foreach(var chunk in chunks)
            {
                source.Reading.Position=chunk.Source;last=0;
                while(last<chunk.Length)
                {
                    token.ThrowIfCancellationRequested();
                    if(!allowed())throw new IOException(I18n.Diagnostic("SMB release has been revoked.", "894abd4a659c"));
                    int length=Math.Min(buffer.Length,chunk.Length-(int)last);
                    await source.Reading.ReadExactlyAsync(buffer.AsMemory(0,length),token).ConfigureAwait(false);
                    await upload.Write(chunk.Destination+last,buffer.AsMemory(0,length),token).ConfigureAwait(false);
                    last+=(uint)length;total+=(uint)length;
                }
                completed++;last=0;
            }
            await upload.Flush(token).ConfigureAwait(false);
            return CopyResult(code,destination,0,CopyCounts(completed,0,total));
        }
        catch(Exception error)when(error is IOException or UnauthorizedAccessException)
        {
            uint status=error is EndOfStreamException?SmbWire.EndOfFile:
                error is UnauthorizedAccessException?SmbServerWire.AccessDenied:
                (error.HResult&0xffff) is 39 or 112?SmbServerWire.DiskFull:0xc0000185U;
            return CopyResult(code,destination,status,CopyCounts(completed,last,total));
        }
    }

    private async Task<SmbServerWire.Result> CloneIoctl(SmbServerWire.Header request,Handle destination,PrivateShareStore.Upload upload,
        uint inputOffset,uint inputLength,CancellationToken token)
    {
        if(negotiated?.Dialect!=0x0311||files.CloneBlockSize==0)
            return SmbServerWire.Error(SmbServerWire.NotSupported);
        if(inputLength!=40)return SmbServerWire.Error(SmbServerWire.InvalidParameter);
        byte[] input=SmbWire.Buffer(request.Packet,inputOffset,inputLength,40);
        var source=handles.GetValueOrDefault(Convert.ToHexString(input.AsSpan(0,16)));
        if(source==null)return SmbServerWire.Error(SmbServerWire.NameNotFound);
        if(source.Reading==null||!HasReadData(source)||!HasWriteData(destination))
            return SmbServerWire.Error(SmbServerWire.AccessDenied);
        ulong start=SmbWire.U64(input,16),target=SmbWire.U64(input,24),count=SmbWire.U64(input,32);
        uint block=files.CloneBlockSize;
        if(start>(ulong)source.Reading.Length||count>(ulong)source.Reading.Length-start||
            target>(ulong)upload.Length||count>(ulong)upload.Length-target||start%block!=0||target%block!=0||count%block!=0)
            return SmbServerWire.Error(SmbServerWire.InvalidParameter);
        if(count>=4UL*1024*1024*1024)return SmbServerWire.Error(SmbServerWire.NotSupported);
        int error=await upload.CloneRange(source.Reading,(long)start,(long)target,(long)count,block,token).ConfigureAwait(false);
        return error==0?CopyResult(CloneExtentsIoctl,destination,0,[]):SmbServerWire.Error(error switch
        {1 or 17 or 50=>SmbServerWire.NotSupported,5=>SmbServerWire.AccessDenied,39 or 112=>SmbServerWire.DiskFull,_=>SmbServerWire.InvalidParameter});
    }
}
