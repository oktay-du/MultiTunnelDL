using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

// Optional MultiTunnelDL-to-MultiTunnelDL extension negotiated in the
// ordinary LocalSend offer. Standard v2 peers keep the existing upload path.
internal sealed partial class LocalSendReceiver
{
    private static bool ResumeToken(string? expected,string? supplied)=>
        expected!=null&&supplied!=null&&expected.Length==supplied.Length&&
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected),Encoding.UTF8.GetBytes(supplied));

    private static LocalSendProtocol.ChunkState ResumeState(IncomingFile item)=>new(item.Bytes,item.State,item.Hash);

    private void ExpireResume()
    {
        lock(gate)
        {
            if(transfer is not {Resumable:true,Preparing:false,Active:0} current||
                Environment.TickCount64-current.LastUse<300000)return;
            if(current.Files.Values.Any(item=>item.State is "accepted" or "receiving"))Cancel(current);
            else FinalizeTransfer(current,false,null);
        }
    }

    private async Task ResumeRequest(Stream stream,Request request,ReceiveListener entry,CancellationToken token)
    {
        if(request.Path=="mtdl-finish")
        {
            int finish=403;
            lock(gate)
            {
                if(request.Length==0&&transfer is {Resumable:true,Preparing:false,Closed:false} session&&
                    ResumeToken(session.Offer.Id,request.Query.GetValueOrDefault("sessionId"))&&RoutePermitted(entry))
                {
                    if(session.Active!=0||session.Files.Values.Any(item=>item.State is "accepted" or "receiving"))finish=409;
                    else
                    {UseRoute(entry.Endpoint.ReceiveView);FinalizeTransfer(session,false,null);finish=200;}
                }
            }
            await Reply(stream,finish,null,token).ConfigureAwait(false);
            return;
        }

        bool chunk=request.Path=="mtdl-chunk",commit=request.Path=="mtdl-commit";
        long offset=0;
        string? digest=request.Query.GetValueOrDefault("sha256");
        if(chunk)
        {
            if(request.Length is <1 or >LocalSendProtocol.ChunkLimit||
                !long.TryParse(request.Query.GetValueOrDefault("offset"),NumberStyles.None,CultureInfo.InvariantCulture,out offset)||
                digest is not {Length:64}||!digest.All(char.IsAsciiHexDigit))
            {await Reply(stream,400,null,token).ConfigureAwait(false);return;}
        }
        else if(request.Length!=0){await Reply(stream,400,null,token).ConfigureAwait(false);return;}

        Transfer? current=null;
        IncomingFile? item=null;
        LocalSendProtocol.ChunkState? state=null;
        int code=403;
        lock(gate)
        {
            if(transfer is {Resumable:true,Preparing:false,Closed:false} candidate&&
                ResumeToken(candidate.Offer.Id,request.Query.GetValueOrDefault("sessionId"))&&
                request.Query.GetValueOrDefault("fileId") is {} fileId&&candidate.Files.TryGetValue(fileId,out var found)&&
                ResumeToken(found.Token,request.Query.GetValueOrDefault("token"))&&RoutePermitted(entry))
            {
                candidate.LastUse=Environment.TickCount64;
                UseRoute(entry.Endpoint.ReceiveView);
                if(found.State=="receiving")code=409;
                else if(!chunk&&!commit||commit&&(found.State is "received" or "saved-unindexed"))
                {state=ResumeState(found);code=200;}
                else if(found.State!="accepted")code=409;
                else if(chunk&&(offset!=found.Bytes||request.Length>found.File.Bytes-found.Bytes)||
                    commit&&found.Bytes!=found.File.Bytes)code=409;
                else
                {
                    found.State="receiving";candidate.Active++;current=candidate;item=found;
                }
            }
        }
        if(current==null||item==null)
        {await Reply(stream,code,state,token).ConfigureAwait(false);return;}

        try
        {
            using var operation=CancellationTokenSource.CreateLinkedTokenSource(token,current.Cancellation.Token);
            if(chunk)operation.CancelAfter(TimeSpan.FromSeconds(45));
            if(chunk)code=await ReceiveResumeChunk(stream,request,item,entry,digest!,operation.Token).ConfigureAwait(false);
            else code=await CommitResume(item,operation.Token).ConfigureAwait(false);
        }
        catch(Exception error)when(error is not OutOfMemoryException)
        {
            // A failed network read does not change the confirmed byte boundary.
            // Disk failures are handled by ReceiveResumeChunk before this point.
            code=error is OperationCanceledException?409:500;
        }
        finally
        {
            lock(gate)
            {
                if(item.State=="receiving")item.State="accepted";
                state=ResumeState(item);
                current.Active--;current.LastUse=Environment.TickCount64;
                if(current.Closed&&current.Active==0)FinalizeTransfer(current,true,"Transfer ended.");
            }
        }
        using var reply=CancellationTokenSource.CreateLinkedTokenSource(token);
        reply.CancelAfter(TimeSpan.FromSeconds(10));
        await Reply(stream,code,code==200?state:null,reply.Token).ConfigureAwait(false);
    }

    private FileStream ResumeOutput(IncomingFile item)
    {
        if(item.ResumeStream!=null)return item.ResumeStream;
        if(item.Staging!=null||item.Bytes!=0)throw new IOException(I18n.Diagnostic("The confirmed receiving buffer is missing.", "6f80e35ea73b"));
        if(LocalShareFiles.ValidateLocalOutputDirectory(folder)!=folder||!Directory.Exists(folder))
            throw new IOException(I18n.Diagnostic("Receiving folder has been changed.", "3bd53185b1d0"));
        string name=Path.Combine(folder,".mtdl-localsend-"+Guid.NewGuid().ToString("N")+".part");
        var output=new FileStream(name,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,65536,FileOptions.Asynchronous);
        item.Staging=name;item.ResumeStream=output;
        return output;
    }

    private async Task<int> ReceiveResumeChunk(Stream stream,Request request,IncomingFile item,ReceiveListener entry,string digest,CancellationToken token)
    {
        if(!RoutePermitted(entry))throw new OperationCanceledException();
        if(request.Continue)await stream.WriteAsync("HTTP/1.1 100 Continue\r\n\r\n"u8.ToArray(),token).ConfigureAwait(false);
        byte[] buffer=new byte[(int)request.Length];
        await stream.ReadExactlyAsync(buffer,token).ConfigureAwait(false);
        if(!CryptographicOperations.FixedTimeEquals(Convert.FromHexString(digest),SHA256.HashData(buffer)))return 422;
        token.ThrowIfCancellationRequested();
        if(!RoutePermitted(entry))throw new OperationCanceledException();
        long original=item.Bytes;
        var output=ResumeOutput(item);
        try
        {
            if(output.Length!=original)throw new IOException(I18n.Diagnostic("The confirmed reception status does not match the file.", "ecb20bfcaf7e"));
            output.Position=original;
            await output.WriteAsync(buffer,token).ConfigureAwait(false);
            await output.FlushAsync(token).ConfigureAwait(false);
            lock(gate)item.Bytes=original+buffer.Length;
            return 200;
        }
        catch
        {
            // A failed write must not advance the checkpoint. Retain the open
            // file handle across routes so another process cannot replace it.
            try
            {
                if(output.Length<original)throw new IOException(I18n.Diagnostic("The confirmed reception status is missing.", "bc681ca993ca"));
                output.SetLength(original);output.Position=original;output.Flush();
            }
            catch(Exception error)when(error is IOException or UnauthorizedAccessException or ObjectDisposedException)
            {
                lock(gate)item.State="interrupted";
                DeleteResumeStaging(item);
            }
            throw;
        }
    }

    private async Task<int> CommitResume(IncomingFile item,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(!Permitted())throw new OperationCanceledException();
        var output=ResumeOutput(item);
        if(output.Length!=item.File.Bytes)throw new IOException("The received file is incomplete.");
        await output.FlushAsync(token).ConfigureAwait(false);
        output.Position=0;
        string digest=Convert.ToHexStringLower(await SHA256.HashDataAsync(output,token).ConfigureAwait(false));
        if(!digest.Equals(item.File.ExpectedSha256,StringComparison.OrdinalIgnoreCase))
        {
            lock(gate)item.State="checksum-mismatch";
            DeleteResumeStaging(item);return 422;
        }
        token.ThrowIfCancellationRequested();
        if(!Permitted())throw new OperationCanceledException();
        // Once publication is attempted, never publish a second copy on a
        // retry. A lost response can be resolved by mtdl-status.
        try
        {
            output.Dispose();item.ResumeStream=null;
            var result=publish(item.Staging!,item.File,digest,true,token);
            item.Staging=null;
            lock(gate)
            {
                item.Hash=digest;item.Verified=true;item.JobId=result.JobId;item.OutputName=result.Name;item.State=result.State;
                item.Bytes=item.File.Bytes;received+=item.Bytes;completed++;
            }
            return 200;
        }
        catch
        {
            lock(gate)item.State="interrupted";
            DeleteResumeStaging(item);throw;
        }
    }

    private static void DeleteResumeStaging(IncomingFile item)
    {
        try{item.ResumeStream?.Dispose();}
        catch(IOException){}
        item.ResumeStream=null;
        if(item.Staging is not {} name)return;
        item.Staging=null;
        try{File.Delete(LocalShareFiles.ValidatePath(name));}
        catch(Exception error)when(error is IOException or UnauthorizedAccessException or FormatException){}
    }
}
