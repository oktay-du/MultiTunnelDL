using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

// Only called after the recipient has returned the negotiated resume marker
// and its original session/file tokens. No new offer is sent after a failure.
internal sealed class LocalSendResumeSender(string session,Func<HttpClient> client,
    Func<CancellationToken,Task<bool>> reconnect,Func<bool> allowed)
{
    private sealed class BusyException:IOException{}
    private sealed class UncertainException:IOException{}

    private void Require(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(!allowed())throw new OperationCanceledException(I18n.Diagnostic("Home network release has been terminated.", "bd930876c851"));
    }

    private async Task<LocalSendProtocol.ChunkState> Call(string path,byte[]? data,int count,TimeSpan timeout,CancellationToken token)
    {
        Require(token);
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(timeout);
        using var request=new HttpRequestMessage(HttpMethod.Post,path);
        if(data!=null)
        {
            request.Content=new ByteArrayContent(data,0,count);
            request.Content.Headers.ContentType=new("application/octet-stream");
        }
        try
        {
            using var response=await client().SendAsync(request,HttpCompletionOption.ResponseHeadersRead,deadline.Token).ConfigureAwait(false);
            if(response.StatusCode==HttpStatusCode.Conflict)throw new BusyException();
            if(response.StatusCode==HttpStatusCode.UnprocessableEntity)
                throw new InvalidDataException(I18n.Diagnostic("The recipient reports a different checksum.", "537af78a4401"));
            if((int)response.StatusCode>=500)throw new UncertainException();
            if(response.StatusCode!=HttpStatusCode.OK)
                throw new InvalidDataException((I18n.Diagnostic("The confirmed reception session reports HTTP", "0468ec8fd7e5") + " ")+(int)response.StatusCode+".");
            using var json=await LocalSendProtocol.ReadJson(response.Content,deadline.Token).ConfigureAwait(false);
            var root=json.RootElement;
            string? state=LocalSendProtocol.String(root,"state"),hash=LocalSendProtocol.String(root,"sha256");
            if(root.ValueKind!=System.Text.Json.JsonValueKind.Object||!root.TryGetProperty("bytes",out var bytes)||
                bytes.ValueKind!=System.Text.Json.JsonValueKind.Number||!bytes.TryGetInt64(out long length)||length<0||
                state is not ("accepted" or "received" or "saved-unindexed" or "checksum-mismatch" or "interrupted"))
                throw new InvalidDataException(I18n.Diagnostic("Invalid LocalSend reception status.", "3698a3b2f898"));
            return new(length,state,hash);
        }
        catch(Exception error)when(!token.IsCancellationRequested&&allowed()&&
            error is HttpRequestException or OperationCanceledException or EndOfStreamException or System.Net.Sockets.SocketException or System.Text.Json.JsonException)
        {throw new UncertainException();}
        catch(Exception error)when(!token.IsCancellationRequested&&allowed()&&error is IOException&&
            error is not (BusyException or UncertainException or InvalidDataException))
        {throw new UncertainException();}
    }

    private string FilePath(string action,string id,string token,params (string Name,string Value)[] extra)=>
        LocalSendProtocol.Query(action,[("sessionId",session),("fileId",id),("token",token),..extra]);

    private async Task<LocalSendProtocol.ChunkState> Status(string id,string fileToken,bool changeRoute,TimeSpan wait,CancellationToken token)
    {
        long start=Stopwatch.GetTimestamp();
        while(Stopwatch.GetElapsedTime(start)<wait)
        {
            Require(token);
            if(changeRoute)
            {
                if(!await reconnect(token).ConfigureAwait(false))
                {await Task.Delay(500,token).ConfigureAwait(false);continue;}
                changeRoute=false;
            }
            try
            {
                return await Call(FilePath("mtdl-status",id,fileToken),null,0,TimeSpan.FromSeconds(12),token).ConfigureAwait(false);
            }
            catch(BusyException){}
            catch(UncertainException){changeRoute=true;}
            await Task.Delay(350,token).ConfigureAwait(false);
        }
        throw new IOException(I18n.Diagnostic("The confirmed LocalSend session is no longer reachable.", "ecf65c28e19b"));
    }

    private async Task<LocalSendProtocol.ChunkState> Update(string path,string id,string fileToken,byte[]? data,int count,
        bool commit,CancellationToken token)
    {
        // The receiver may have committed the operation even when the HTTP
        // response was lost. Always read its checkpoint before another write.
        try
        {
            return await Call(path,data,count,commit?TimeSpan.FromMinutes(10):TimeSpan.FromSeconds(50),token).ConfigureAwait(false);
        }
        catch(BusyException){return await Status(id,fileToken,false,TimeSpan.FromMinutes(commit?4:1),token).ConfigureAwait(false);}
        catch(UncertainException){return await Status(id,fileToken,true,TimeSpan.FromMinutes(commit?4:1),token).ConfigureAwait(false);}
    }

    internal async Task Send(Stream input,long total,string digest,string id,string fileToken,Action<long> progress,CancellationToken token)
    {
        var state=await Status(id,fileToken,false,TimeSpan.FromMinutes(1),token).ConfigureAwait(false);
        if(state.State!="accepted"||state.Bytes!=0)throw new InvalidDataException(I18n.Diagnostic("Unexpected initial status of the LocalSend file.", "8a186ce7b8ad"));
        byte[] buffer=new byte[LocalSendProtocol.ChunkLimit];
        long confirmed=0;
        while(confirmed<total)
        {
            Require(token);
            int count=(int)Math.Min(buffer.Length,total-confirmed);
            input.Position=confirmed;
            await input.ReadExactlyAsync(buffer.AsMemory(0,count),token).ConfigureAwait(false);
            string chunkHash=Convert.ToHexStringLower(SHA256.HashData(buffer.AsSpan(0,count)));
            string path=FilePath("mtdl-chunk",id,fileToken,("offset",confirmed.ToString(CultureInfo.InvariantCulture)),("sha256",chunkHash));
            long next=checked(confirmed+count);
            for(int attempt=0;;attempt++)
            {
                state=await Update(path,id,fileToken,buffer,count,false,token).ConfigureAwait(false);
                if(state.State!="accepted"||state.Bytes!=confirmed&&state.Bytes!=next)
                    throw new InvalidDataException(I18n.Diagnostic("The recipient reports an unexpected file status.", "8fb149f67228"));
                if(state.Bytes==next)break;
                if(attempt>=4)throw new IOException(I18n.Diagnostic("The recipient does not confirm the data block.", "3487ac3406be"));
                await Task.Delay(250,token).ConfigureAwait(false);
            }
            confirmed=next;progress(confirmed);
        }
        string commit=FilePath("mtdl-commit",id,fileToken);
        for(int attempt=0;;attempt++)
        {
            state=await Update(commit,id,fileToken,null,0,true,token).ConfigureAwait(false);
            if(state.Bytes==total&&(state.State is "received" or "saved-unindexed")&&
                string.Equals(state.Sha256,digest,StringComparison.OrdinalIgnoreCase))return;
            if(state.Bytes!=total||state.State!="accepted"||attempt>=2)
                throw new IOException(I18n.Diagnostic("The recipient did not confirm the complete verified file.", "779ee781a3e2"));
            await Task.Delay(250,token).ConfigureAwait(false);
        }
    }

    internal async Task Finish(CancellationToken token)
    {
        if(token.IsCancellationRequested||!allowed())return;
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        using var request=new HttpRequestMessage(HttpMethod.Post,LocalSendProtocol.Query("mtdl-finish",("sessionId",session)));
        // All files were already confirmed. A missing closing response does
        // not invalidate them; the receiver expires the finished session.
        try{using var response=await client().SendAsync(request,HttpCompletionOption.ResponseHeadersRead,deadline.Token).ConfigureAwait(false);}
        catch(Exception error)when(error is IOException or HttpRequestException or OperationCanceledException){}
    }
}
