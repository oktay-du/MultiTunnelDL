using System.Net;
using System.Net.Http;

namespace MultiTunnelDL.Core;

// The HDHomeRun HTTP tuner is a private, explicitly selected device.
// All bytes travel through one local adapter socket; redirects and proxies are disabled.
internal static class HttpTuner
{
    internal static async Task Receive(TunerTarget target,Func<ReadOnlyMemory<byte>,ValueTask> write,Action ready,
        Action<int> gaps,Action ensureAllowed,CancellationToken token)
    {
        OfflineTestGuard.RequireLive("Home network HTTP tuner");
        if(!target.Http||target.LocalInterface==null||target.AdapterId==null)
            throw new FormatException(I18n.Diagnostic("Select a stored HTTP tuner connection.", "c49a420e6c3c"));
        ensureAllowed();
        var link=LocalLink.Select(target.LocalInterface.ToString(),target.AdapterId);
        var peer=link.Peer(target.Endpoint.Address.ToString());
        using var handler=new SocketsHttpHandler
        {
            UseProxy=false,UseCookies=false,AllowAutoRedirect=false,
            AutomaticDecompression=DecompressionMethods.None,ConnectTimeout=TimeSpan.FromSeconds(5),
            ConnectCallback=async (context,ct)=>
            {
                ensureAllowed();link.RequireAvailable();
                if(context.DnsEndPoint.Host!=target.Address.IdnHost||context.DnsEndPoint.Port!=target.Endpoint.Port)
                    throw new IOException(I18n.Diagnostic("Deviating HTTP Tuner counterparts.", "bb150e2e1fb5"));
                return await link.Connect(peer,target.Endpoint.Port,ct).ConfigureAwait(false);
            }
        };
        using var client=new HttpClient(handler,false){Timeout=Timeout.InfiniteTimeSpan};
        using var request=new HttpRequestMessage(HttpMethod.Get,target.Address)
        {
            Version=HttpVersion.Version11,VersionPolicy=HttpVersionPolicy.RequestVersionExact
        };
        using var headers=CancellationTokenSource.CreateLinkedTokenSource(token);
        headers.CancelAfter(TimeSpan.FromSeconds(15));
        using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,headers.Token).ConfigureAwait(false);
        headers.CancelAfter(Timeout.InfiniteTimeSpan);
        if(response.StatusCode!=HttpStatusCode.OK)
        {
            string? error=response.Headers.TryGetValues("X-HDHomeRun-Error",out var values)?values.FirstOrDefault():null;
            string detail=error!=null&&error.Length<=80?TvLibrary.Title(error,80):"";
            throw new IOException($"{I18n.Diagnostic("The HTTP Tuner reports HTTP", "8ace581df913")} {(int)response.StatusCode}"+(detail.Length>0?" · "+detail:"."));
        }
        string? contentType=response.Content.Headers.ContentType?.MediaType;
        if(contentType!=null&&contentType.ToLowerInvariant() is not ("video/mp2t" or "video/mpeg" or "application/octet-stream"))
            throw new IOException(I18n.Diagnostic("The home network tuner does not provide an MPEG transport stream.", "a60433f10c23"));
        await using var input=await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        byte[] buffer=new byte[188*350];
        var continuity=new MulticastTuner.TsContinuity();
        bool started=false;
        int retained=0;
        long review=0;
        while(true)
        {
            token.ThrowIfCancellationRequested();
            if(Environment.TickCount64>=review)
            {
                ensureAllowed();link.RequireAvailable();
                review=Environment.TickCount64+2000;
            }
            using var read=CancellationTokenSource.CreateLinkedTokenSource(token);
            read.CancelAfter(TimeSpan.FromSeconds(15));
            int count;
            try{count=await input.ReadAsync(buffer.AsMemory(retained),read.Token).ConfigureAwait(false);}
            catch(OperationCanceledException) when(!token.IsCancellationRequested)
            {throw new IOException(I18n.Diagnostic("No signal from the HTTP tuner within 15 seconds.", "e365fb5f250e"));}
            if(count==0)
            {
                if(retained!=0)gaps(1);
                throw new IOException(I18n.Diagnostic("The HTTP tuner has ended the reception.", "67c4905b75ef"));
            }
            int total=retained+count;
            if(!started&&total<188*3){retained=total;continue;}
            int complete=total-total%188;
            if(complete==0){retained=total;continue;}
            if(!continuity.TryRead(buffer.AsSpan(0,complete),out int lost))
                throw new IOException(I18n.Diagnostic("Invalid MPEG-TS packet boundary in HTTP tuner reception.", "5f7904940a23"));
            if(lost>0)gaps(lost);
            if(!started){started=true;ready();}
            await write(buffer.AsMemory(0,complete)).ConfigureAwait(false);
            retained=total-complete;
            if(retained>0)buffer.AsSpan(complete,retained).CopyTo(buffer);
        }
    }
}
