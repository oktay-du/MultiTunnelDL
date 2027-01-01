namespace MultiTunnelDL.Core;

internal sealed partial class Nfs4
{
    private bool readPlusRejected;
    private async Task<(bool Eof,byte[] Data)> ReadBlock(OpenFile file,long offset,int count,long size,CancellationToken token)
    {
        if(minor==2&&!readPlusRejected)
        {
            try
            {
                var reply=await Compound(token,File(file.Handle),new Operation(68,new XdrWriter().Fixed(file.State)
                    .ULong((ulong)offset).UInt((uint)count))).ConfigureAwait(false);
                Expect(reply,PutFile);Expect(reply,68);
                return ReadPlusPayload(reply,offset,count,size);
            }
            catch(NfsStatusException error)when(error.Status is 10004 or 10044)
            {
                readPlusRejected=true;
            }
        }
        var regular=await Compound(token,File(file.Handle),new(ReadOp,new XdrWriter().Fixed(file.State)
            .ULong((ulong)offset).UInt((uint)count))).ConfigureAwait(false);
        Expect(regular,PutFile);Expect(regular,ReadOp);
        return (regular.Bool(),regular.Opaque(count));
    }
    private static (bool Eof,byte[] Data) ReadPlusPayload(XdrReader reply,long offset,int count,long size)
    {
        bool eof=reply.Bool();uint segments=reply.UInt();
        if(segments>1024)throw new IOException(I18n.Diagnostic("NFSv4.2 partial data list is too large.", "6299aeb9ca37"));
        byte[] result=new byte[count];ulong start=(ulong)offset,end=start+(ulong)count,cursor=start;
        for(int i=0;i<segments;i++)
        {
            uint kind=reply.UInt();ulong segmentStart=reply.ULong();
            byte[]? data=null;ulong length;
            if(kind==0){data=reply.Opaque(count);length=(ulong)data.Length;}
            else if(kind==1)length=reply.ULong();
            else throw new IOException(I18n.Diagnostic("Unknown NFSv4.2 data segment type.", "75c69fd3a001"));
            if(length==0||length>ulong.MaxValue-segmentStart)
                throw new IOException(I18n.Diagnostic("NFSv4.2 data range is invalid.", "a9aaa3dacabf"));
            ulong segmentEnd=segmentStart+length;
            if(segmentEnd>(ulong)size||segmentEnd<=cursor||segmentStart>cursor||
                segmentStart<cursor&&(kind==0||cursor!=start)||cursor>=end)
                throw new IOException(I18n.Diagnostic("NFSv4.2 data segments are offset or overlap.", "6258bf4dfad3"));
            ulong next=Math.Min(segmentEnd,end);
            if(data!=null)
            {
                if(segmentStart!=cursor||segmentEnd>end)throw new IOException(I18n.Diagnostic("NFSv4.2 data segment is outside the requested bytes.", "a457da90ccfb"));
                data.AsSpan().CopyTo(result.AsSpan((int)(cursor-start)));
            }
            // Hole bytes are already zero in the result. A longer hole may
            // include bytes outside this individual read request.
            cursor=next;
        }
        if(reply.Remaining!=0||cursor==start&&count!=0)
            throw new IOException(I18n.Diagnostic("Incomplete NFSv4.2 data response.", "5cc3c2b799a4"));
        int lengthRead=(int)(cursor-start);
        if(lengthRead!=result.Length)Array.Resize(ref result,lengthRead);
        return (eof&&cursor==(ulong)size,result);
    }
}
