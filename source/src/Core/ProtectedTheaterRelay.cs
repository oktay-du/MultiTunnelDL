using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

// The receiver gets opaque, temporary paths. Only the fixed protected HTTP
// transport resolves the upstream addresses, including HLS child resources.
internal sealed class ProtectedTheaterRelay:ITheaterRelay
{
    private sealed record Resource(Uri Upstream,string Kind,string Path,DateTimeOffset Used);
    private sealed record FirstManifest(byte[] Body,DateTimeOffset Until);
    internal sealed record Offer(Uri Address,string Mime);
    private readonly IPAddress adapter,receiver;
    private readonly Func<bool> allowed;
    private readonly CancellationTokenSource lifetime;
    private readonly TaskCompletionSource<Offer> ready=new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly string prefix="/media/"+Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24))+"/";
    private readonly object gate=new(),closeGate=new();
    private readonly Dictionary<string,Resource> resources=new(StringComparer.Ordinal);
    private readonly Dictionary<(string Uri,string Kind),string> ids=[];
    private readonly Dictionary<string,DownloadFailure> retryAfter=new(StringComparer.OrdinalIgnoreCase);
    private TcpListener? listener;
    private HttpResponseMessage? initialResponse;
    private FirstManifest? initialManifest;
    private Task? worker,closing;
    private string host="",rootPath="",mime="";
    private string status="Protected connection opens";
    private long delivered;
    public string Revision{get;}=Guid.NewGuid().ToString("N");
    public DateTimeOffset Until{get;}=DateTimeOffset.UtcNow.AddHours(4);
    public Uri Address=>ready.Task.IsCompletedSuccessfully?ready.Task.Result.Address:throw new InvalidOperationException(I18n.Diagnostic("Media release is being prepared.", "dd03463f4bbe"));
    public bool Active=>worker is {IsCompleted:false} && !lifetime.IsCancellationRequested && ready.Task.IsCompletedSuccessfully;
    internal long Bytes=>Interlocked.Read(ref delivered);
    internal string Status=>Volatile.Read(ref status);

    internal ProtectedTheaterRelay(IPAddress adapter,IPAddress receiver,Func<bool> allowed,CancellationToken token)
    {
        OfflineTestGuard.RequireLive("Protected Home Network Stream Transfer");
        if(!TunerConfig.PrivateAddress(adapter) || !TunerConfig.PrivateAddress(receiver) || adapter.Equals(receiver))
            throw new FormatException(I18n.Diagnostic("Select a private adapter and another private recipient address.", "01b6770851e1"));
        this.adapter=adapter;this.receiver=receiver;this.allowed=allowed;
        lifetime=CancellationTokenSource.CreateLinkedTokenSource(token);
        lifetime.CancelAfter(TimeSpan.FromHours(4));
    }
    internal async Task<Offer> Start(Func<ProtectedTheaterRelay,CancellationToken,Task> run,CancellationToken token)
    {
        if(worker!=null)throw new InvalidOperationException(I18n.Diagnostic("The media release has already started.", "4b1d1b735579"));
        worker=Run(run);
        return await ready.Task.WaitAsync(token).ConfigureAwait(false);
    }
    private async Task Run(Func<ProtectedTheaterRelay,CancellationToken,Task> run)
    {
        try{await run(this,lifetime.Token).ConfigureAwait(false);}
        catch(Exception e) when(e is not OutOfMemoryException)
        {
            // Never include provider addresses or remote response text in receiver diagnostics.
            string failure=e switch
            {
                OperationCanceledException=>"The protected stream release has been terminated or reached its time limit.",
                SocketException=>"Local stream sharing cannot be opened on the selected adapter.",
                FormatException=>"The protected media source reports an unsupported format or track.",
                ProviderFailureException provider when provider.Failure.RetryAt is {} until=>
                    "The stream provider limits requests until "+until.ToLocalTime().ToString("g")+".",
                _=>"The protected stream could not be opened for the home power device."
            };
            Volatile.Write(ref status,failure);ready.TrySetException(new IOException(failure));
        }
        finally
        {
            ready.TrySetException(new IOException(I18n.Diagnostic("The protected stream has been terminated.", "35f7969f6c8d")));
            listener?.Stop();
            Interlocked.Exchange(ref initialResponse,null)?.Dispose();
        }
    }
    private bool Permitted()
    {
        if(lifetime.IsCancellationRequested)return false;
        try{return allowed();}
        catch(Exception e) when(e is IOException or FormatException or UnauthorizedAccessException or InvalidOperationException){return false;}
    }
    private int maximumHeight=1080;
    private string? audioLanguage;
    private string[] preferredLanguages=[];
    private bool preferAudioDescription,preferEnhancedSpeech;
    internal async Task Serve(HttpClient http,Uri origin,string? manifestKind,HttpResponseMessage? direct,string mediaMime,
        int height,string? language,string[] preferred,bool preferDescription,bool preferSpeech,Func<bool> transportAlive,CancellationToken token)
    {
        if(!Permitted() || !transportAlive())throw new IOException(I18n.Diagnostic("Protected stream connection not available.", "108c92eee8b7"));
        initialResponse=direct;
        OfflineTestGuard.RequireLive();
        listener=new TcpListener(adapter,0);
        listener.Server.ExclusiveAddressUse=true;listener.Start(4);
        host=adapter+":"+((IPEndPoint)listener.LocalEndpoint).Port.ToString(CultureInfo.InvariantCulture);
        maximumHeight=height;audioLanguage=language;preferredLanguages=preferred;
        preferAudioDescription=preferDescription;preferEnhancedSpeech=preferSpeech;
        rootPath=prefix+"index"+(manifestKind=="manifest"?".m3u8":manifestKind=="dash"?".mpd":Extension(mediaMime));
        mime=manifestKind=="manifest"?"application/vnd.apple.mpegurl":manifestKind=="dash"?"application/dash+xml":mediaMime;
        var root=new Resource(origin,manifestKind??"direct",rootPath,DateTimeOffset.UtcNow);
        resources.Add(rootPath,root);
        ids.Add((origin.AbsoluteUri,root.Kind),rootPath);
        try
        {
            Volatile.Write(ref status,"Media format and channel list are prepared");
            if(manifestKind!=null)initialManifest=new(await ReadManifest(http,root,token).ConfigureAwait(false),DateTimeOffset.UtcNow.AddSeconds(2));
            if(!Permitted() || !transportAlive())throw new IOException(I18n.Diagnostic("Protected connection has been terminated.", "668fd387a50e"));
            ready.TrySetResult(new(new Uri("http://"+host+rootPath),mime));
            Volatile.Write(ref status,"Protected reception ready");
            using var serving=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token,token);
            var clients=new List<Task>();
            Task<TcpClient>? accept=null;
            Task tick=Task.Delay(500,serving.Token);
            try
            {
                while(Permitted() && transportAlive() && !serving.IsCancellationRequested)
                {
                    foreach(var finished in clients.Where(c=>c.IsCompleted).ToArray())
                    {
                        clients.Remove(finished);await finished.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                    }
                    if(clients.Count<8)accept??=listener.AcceptTcpClientAsync(serving.Token).AsTask();
                    IEnumerable<Task> pending=clients.Append(tick);
                    if(accept!=null)pending=pending.Append(accept);
                    await Task.WhenAny(pending).ConfigureAwait(false);
                    if(tick.IsCompleted)tick=Task.Delay(500,serving.Token);
                    if(accept?.IsCompleted==true)
                    {
                        var client=await accept.ConfigureAwait(false);accept=null;
                        if(Permitted() && transportAlive() && client.Client.RemoteEndPoint is IPEndPoint remote &&
                            remote.Address.Equals(receiver))clients.Add(Send(client,http,transportAlive,serving.Token));
                        else client.Dispose();
                    }
                }
            }
            finally
            {
                Volatile.Write(ref status,Permitted() && transportAlive()?"Stream release ended":"Protected connection or release no longer available");
                await serving.CancelAsync().ConfigureAwait(false);listener.Stop();
                if(accept!=null)
                    try{(await accept.ConfigureAwait(false)).Dispose();}
                    catch(Exception error) when(error is SocketException or OperationCanceledException or ObjectDisposedException){}
                await Task.WhenAll(clients).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
        finally{Interlocked.Exchange(ref initialResponse,null)?.Dispose();}
    }
    private string Register(Uri upstream,string kind)
    {
        lock(gate)
        {
            if(!TvLibrary.PublicMedia(upstream.AbsoluteUri,out _) ||
                resources[rootPath].Upstream.Scheme=="https" && upstream.Scheme!="https")
                throw new IOException(I18n.Diagnostic("The media reference is not a permitted protected Internet address.", "324d73ca5d54"));
            var key=(upstream.AbsoluteUri,kind);
            if(ids.TryGetValue(key,out var existing))
            {
                resources[existing]=resources[existing] with{Used=DateTimeOffset.UtcNow};
                return "http://"+host+existing;
            }
            while(resources.Count>=24000)
            {
                var oldest=resources.Values.Where(item=>item.Path!=rootPath).MinBy(item=>item.Used);
                if(oldest==null)throw new IOException(I18n.Diagnostic("Too many HLS references.", "296865d7260e"));
                resources.Remove(oldest.Path);ids.Remove((oldest.Upstream.AbsoluteUri,oldest.Kind));
            }
            string path=prefix+Guid.NewGuid().ToString("N")+(kind=="manifest"?".m3u8":kind=="key"?".key":ResourceExtension(upstream));
            resources.Add(path,new(upstream,kind,path,DateTimeOffset.UtcNow));ids.Add(key,path);
            return "http://"+host+path;
        }
    }
    private static string ResourceExtension(Uri address)=>Path.GetExtension(address.AbsolutePath).ToLowerInvariant() switch
    {
        ".ts"=>".ts",".mp4"=>".mp4",".m4s"=>".m4s",".m4a"=>".m4a",".aac"=>".aac",
        ".mp3"=>".mp3",".vtt"=>".vtt",".webvtt"=>".vtt",_=>".bin"
    };
    private static string Extension(string mime)=>mime switch
    {
        "video/mp2t"=>".ts","audio/mp4"=>".m4a","video/mp4"=>".mp4","audio/mpeg"=>".mp3","audio/aac"=>".aac",
        "audio/ogg"=>".ogg","audio/flac"=>".flac","audio/webm" or "video/webm"=>".webm",_=>".bin"
    };
    private Resource? Resolve(string path)
    {
        lock(gate)
        {
            if(!resources.TryGetValue(path,out var resource))return null;
            resources[path]=resource=resource with{Used=DateTimeOffset.UtcNow};return resource;
        }
    }
    private async Task<byte[]> ReadManifest(HttpClient http,Resource resource,CancellationToken token)
    {
        if(Cooldown(resource.Upstream) is {} waiting)throw new ProviderFailureException(waiting);
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(35));
        if(resource.Kind=="dash")
        {
            try{return await Dash.TheaterRelayManifest(http,resource.Upstream,Register,
                maximumHeight,audioLanguage,preferredLanguages,timeout.Token,preferAudioDescription,preferEnhancedSpeech).ConfigureAwait(false);}
            catch(ProviderFailureException error) when(error.Failure.HttpStatus is 429 or 503)
            {throw new ProviderFailureException(RememberCooldown(resource.Upstream,error.Failure));}
            catch(HttpRequestException error) when(error.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
            {throw new ProviderFailureException(RememberCooldown(resource.Upstream,new("provider-unavailable",I18n.Diagnostic("Stream provider limits requests.", "4766ffaca94e"),(int)error.StatusCode.Value)));}
        }
        using var request=new HttpRequestMessage(HttpMethod.Get,resource.Upstream);
        using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,timeout.Token).ConfigureAwait(false);
        if(response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
            throw new ProviderFailureException(RememberCooldown(resource.Upstream,ProviderFailureException.Http(response,false)));
        response.EnsureSuccessStatusCode();
        await using var stream=await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        var bytes=await Torrent.ReadBounded(stream,TheaterHlsRelayManifest.MaximumBytes,timeout.Token).ConfigureAwait(false);
        var rewritten=TheaterHlsRelayManifest.Rewrite(bytes,response.RequestMessage?.RequestUri??resource.Upstream,Register,maximumHeight,
            audioLanguage,preferredLanguages,preferAudioDescription,preferEnhancedSpeech);
        return rewritten;
    }
    private DownloadFailure? Cooldown(Uri address)
    {
        lock(gate)
        {
            if(!retryAfter.TryGetValue(address.IdnHost,out var failure))return null;
            if(failure.RetryAt>DateTimeOffset.UtcNow)return failure;
            retryAfter.Remove(address.IdnHost);return null;
        }
    }
    private DownloadFailure RememberCooldown(Uri address,DownloadFailure failure)
    {
        lock(gate)
        {
            var revised=failure with{RetryAt=failure.RetryAt??DateTimeOffset.UtcNow.AddSeconds(30)};
            if(retryAfter.TryGetValue(address.IdnHost,out var previous) && previous.RetryAt>revised.RetryAt)revised=previous;
            retryAfter[address.IdnHost]=revised;
            foreach(var expired in retryAfter.Where(pair=>pair.Value.RetryAt<=DateTimeOffset.UtcNow).Select(pair=>pair.Key).ToArray())
                retryAfter.Remove(expired);
            if(retryAfter.Count>128)
            {
                var earliest=retryAfter.Where(pair=>pair.Key!=address.IdnHost).MinBy(pair=>pair.Value.RetryAt);
                if(earliest.Key!=null)retryAfter.Remove(earliest.Key);
            }
            Volatile.Write(ref status,"Stream provider limits requests until "+revised.RetryAt!.Value.ToLocalTime().ToString("g"));
            return revised;
        }
    }
    private byte[]? CachedRoot(Resource resource)
    {
        lock(gate)
        {
            if(resource.Path!=rootPath || initialManifest is not {} first)return null;
            initialManifest=null;
            return first.Until>=DateTimeOffset.UtcNow?first.Body:null;
        }
    }
    private sealed record ReceiverRequest(string Method,string Path,RangeHeaderValue? Range,bool Http11);
    private ReceiverRequest? Parse(string header)
    {
        var lines=header.Split("\r\n",StringSplitOptions.None);
        var request=lines[0].Split(' ',StringSplitOptions.None);
        if(request is not [("GET" or "HEAD" or "OPTIONS"),var path,("HTTP/1.0" or "HTTP/1.1")] ||
            path.Length>256 || !path.StartsWith(prefix,StringComparison.Ordinal) || path.Any(c=>!char.IsAsciiLetterOrDigit(c) &&
                c is not ('/' or '.' or '-' or '_')))return null;
        string[] Fields(string name)=>lines.Skip(1).TakeWhile(line=>line.Length>0)
            .Where(line=>line.StartsWith(name+":",StringComparison.OrdinalIgnoreCase)).Select(line=>line[(name.Length+1)..].Trim()).ToArray();
        var hosts=Fields("Host");
        if(hosts.Length!=1 || !hosts[0].Equals(host,StringComparison.OrdinalIgnoreCase) || Fields("Transfer-Encoding").Length>0 ||
            Fields("Content-Length").Any(value=>value!="0"))return null;
        var ranges=Fields("Range");
        RangeHeaderValue? range=null;
        if(ranges.Length>0 && (ranges.Length!=1 || !RangeHeaderValue.TryParse(ranges[0],out range) ||
            range.Unit!="bytes" || range.Ranges.Count!=1))return null;
        return new(request[0],path,range,request[2]=="HTTP/1.1");
    }
    private static string Header(string status,string? type,long? length,bool chunked=false,string? range=null,long? retrySeconds=null)
    {
        var text=new StringBuilder("HTTP/1.1 ").Append(status).Append("\r\nConnection: close\r\nCache-Control: no-store\r\n")
            .Append("Access-Control-Allow-Origin: *\r\nAccess-Control-Allow-Methods: GET, HEAD, OPTIONS\r\n")
            .Append("Access-Control-Allow-Headers: Range\r\nAccess-Control-Expose-Headers: Content-Length, Content-Range, Accept-Ranges, Retry-After\r\n");
        if(type!=null)text.Append("Content-Type: ").Append(type).Append("\r\n");
        if(length.HasValue)text.Append("Content-Length: ").Append(length.Value.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
        if(chunked)text.Append("Transfer-Encoding: chunked\r\n");
        if(range!=null)text.Append("Content-Range: ").Append(range).Append("\r\nAccept-Ranges: bytes\r\n");
        if(retrySeconds.HasValue)text.Append("Retry-After: ").Append(retrySeconds.Value.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
        return text.Append("\r\n").ToString();
    }
    private static Task WriteHeader(Stream stream,string status,string? type,long? bytes,CancellationToken token,
        bool chunked=false,string? range=null,long? retrySeconds=null)=>
        stream.WriteAsync(Encoding.ASCII.GetBytes(Header(status,type,bytes,chunked,range,retrySeconds)),token).AsTask();
    private static Task WriteCooldown(Stream stream,DownloadFailure failure,CancellationToken token)
    {
        long seconds=Math.Max(1,(long)Math.Ceiling(((failure.RetryAt??DateTimeOffset.UtcNow.AddSeconds(30))-DateTimeOffset.UtcNow).TotalSeconds));
        return WriteHeader(stream,failure.HttpStatus==429?"429 Too Many Requests":"503 Service Unavailable",null,0,token,retrySeconds:seconds);
    }
    private async Task Send(TcpClient client,HttpClient http,Func<bool> transportAlive,CancellationToken token)
    {
        using(client)
        using(var idle=CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            idle.CancelAfter(TimeSpan.FromSeconds(12));
            using var stream=client.GetStream();
            bool responseStarted=false;
            try
            {
                var first=new byte[1];await stream.ReadExactlyAsync(first,idle.Token).ConfigureAwait(false);
                var header=await AppGateway.ReadHeader(stream,first[0],idle.Token).ConfigureAwait(false);
                var request=Parse(header);
                if(request==null || !Permitted() || !transportAlive())return;
                var resource=Resolve(request.Path);
                if(resource==null){await WriteHeader(stream,"404 Not Found",null,0,idle.Token).ConfigureAwait(false);return;}
                if(request.Method=="OPTIONS"){await WriteHeader(stream,"204 No Content",null,0,idle.Token).ConfigureAwait(false);return;}
                if(Cooldown(resource.Upstream) is {} waiting)
                {await WriteCooldown(stream,waiting,idle.Token).ConfigureAwait(false);return;}
                idle.CancelAfter(TimeSpan.FromSeconds(35));
                if(resource.Kind is "manifest" or "dash")
                {
                    if(request.Range!=null){await WriteHeader(stream,"416 Range Not Satisfiable",null,0,idle.Token).ConfigureAwait(false);return;}
                    var body=CachedRoot(resource)??await ReadManifest(http,resource,idle.Token).ConfigureAwait(false);
                    if(!Permitted() || !transportAlive())return;
                    responseStarted=true;
                    await WriteHeader(stream,"200 OK",resource.Kind=="dash"?"application/dash+xml":"application/vnd.apple.mpegurl",
                        body.Length,idle.Token).ConfigureAwait(false);
                    if(request.Method=="GET")await stream.WriteAsync(body,idle.Token).ConfigureAwait(false);
                    return;
                }
                using var outbound=new HttpRequestMessage(HttpMethod.Get,resource.Upstream);
                if(resource.Kind!="key")outbound.Headers.Range=request.Range;
                using var response=resource.Kind=="direct" && request.Method=="GET" && request.Range==null?
                    Interlocked.Exchange(ref initialResponse,null)??await http.SendAsync(outbound,HttpCompletionOption.ResponseHeadersRead,idle.Token).ConfigureAwait(false):
                    await http.SendAsync(outbound,HttpCompletionOption.ResponseHeadersRead,idle.Token).ConfigureAwait(false);
                if(response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
                {
                    var failure=RememberCooldown(resource.Upstream,ProviderFailureException.Http(response,false));
                    var final=response.RequestMessage?.RequestUri;
                    if(final!=null && final.IdnHost!=resource.Upstream.IdnHost)RememberCooldown(final,failure);
                    await WriteCooldown(stream,failure,idle.Token).ConfigureAwait(false);return;
                }
                if(response.StatusCode==HttpStatusCode.RequestedRangeNotSatisfiable)
                {
                    await WriteHeader(stream,"416 Range Not Satisfiable",null,0,idle.Token,range:response.Content.Headers.ContentRange?.ToString()).ConfigureAwait(false);return;
                }
                if(response.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.PartialContent))
                    throw new IOException(I18n.Diagnostic("Streamsegment not available.", "619f7ae8e788"));
                await using var source=await response.Content.ReadAsStreamAsync(idle.Token).ConfigureAwait(false);
                if(resource.Kind=="key")
                {
                    byte[] key=await Torrent.ReadBounded(source,16,idle.Token).ConfigureAwait(false);
                    try
                    {
                        if(key.Length!=16 || !Permitted() || !transportAlive())return;
                        responseStarted=true;await WriteHeader(stream,"200 OK","application/octet-stream",16,idle.Token).ConfigureAwait(false);
                        if(request.Method=="GET")await stream.WriteAsync(key,idle.Token).ConfigureAwait(false);
                    }
                    finally{CryptographicOperations.ZeroMemory(key);}
                    return;
                }
                var length=response.Content.Headers.ContentLength;
                bool bounded=resource.Kind is not ("direct" or "file");
                if(bounded && length>128L*1024*1024)throw new IOException(I18n.Diagnostic("Streamsegment is too big.", "62e28c7b0be0"));
                string status=response.StatusCode==HttpStatusCode.PartialContent?"206 Partial Content":"200 OK";
                string? contentRange=response.Content.Headers.ContentRange?.ToString();
                if(response.StatusCode==HttpStatusCode.PartialContent && !ValidRange(request.Range,response.Content.Headers.ContentRange,length) ||
                    request.Range!=null && response.StatusCode!=HttpStatusCode.PartialContent && resource.Kind=="media")
                    throw new IOException(I18n.Diagnostic("Invalid media byte area.", "6fe717349d2f"));
                bool chunked=length==null && request.Http11 && request.Method=="GET";
                string type=resource.Kind=="direct"?mime:SegmentMime(resource.Upstream,response.Content.Headers.ContentType?.MediaType);
                if(!Permitted() || !transportAlive())return;
                responseStarted=true;
                await WriteHeader(stream,status,type,length,idle.Token,chunked,contentRange).ConfigureAwait(false);
                if(request.Method!="GET")return;
                byte[] buffer=new byte[65536];long sent=0;
                while(Permitted() && transportAlive())
                {
                    idle.CancelAfter(TimeSpan.FromSeconds(30));
                    int count=await source.ReadAsync(buffer,idle.Token).ConfigureAwait(false);
                    if(count==0)
                    {
                        if(length.HasValue && sent!=length.Value)throw new EndOfStreamException();
                        if(chunked)await stream.WriteAsync("0\r\n\r\n"u8.ToArray(),idle.Token).ConfigureAwait(false);
                        return;
                    }
                    sent+=count;
                    if(bounded && sent>128L*1024*1024 || length.HasValue && sent>length.Value)
                        throw new IOException(I18n.Diagnostic("Invalid media length.", "cbfa67d10b1f"));
                    if(!Permitted() || !transportAlive())return;
                    if(chunked)await stream.WriteAsync(Encoding.ASCII.GetBytes(count.ToString("X",CultureInfo.InvariantCulture)+"\r\n"),idle.Token).ConfigureAwait(false);
                    await stream.WriteAsync(buffer.AsMemory(0,count),idle.Token).ConfigureAwait(false);
                    if(chunked)await stream.WriteAsync("\r\n"u8.ToArray(),idle.Token).ConfigureAwait(false);
                    Interlocked.Add(ref delivered,count);
                    Volatile.Write(ref status,"Protected stream is transmitted");
                }
            }
            catch(ProviderFailureException error) when(error.Failure.RetryAt!=null)
            {
                if(!responseStarted && !idle.IsCancellationRequested && Permitted() && transportAlive())
                    try{await WriteCooldown(stream,error.Failure,idle.Token).ConfigureAwait(false);}
                    catch(Exception writeError) when(writeError is IOException or SocketException or OperationCanceledException or ObjectDisposedException){}
            }
            catch(Exception e) when(e is IOException or HttpRequestException or SocketException or OperationCanceledException or
                ObjectDisposedException or FormatException or DecoderFallbackException)
            {
                if(!responseStarted && !idle.IsCancellationRequested && Permitted() && transportAlive())
                    try{await WriteHeader(stream,"502 Bad Gateway",null,0,idle.Token).ConfigureAwait(false);}
                    catch(Exception error) when(error is IOException or SocketException or OperationCanceledException or ObjectDisposedException){}
            }
        }
    }
    private static bool ValidRange(RangeHeaderValue? requested,ContentRangeHeaderValue? received,long? length)
    {
        if(requested==null || received?.Unit!="bytes" || received.From is not long first || received.To is not long last ||
            first<0 || last<first || last==long.MaxValue || received.Length is {} total && last>=total ||
            length.HasValue && length.Value!=last-first+1)return false;
        var range=requested.Ranges.Single();
        if(range.From is {} start)
        {
            if(first!=start)return false;
            if(range.To is {} end && last!=end && (received.Length==null || last!=received.Length.Value-1 || last>end))return false;
            return range.To.HasValue || received.Length==null || last==received.Length.Value-1;
        }
        return range.To is {} suffix && received.Length is {} resourceLength && suffix>0 &&
            first==Math.Max(0,resourceLength-suffix) && last==resourceLength-1;
    }
    private static string SegmentMime(Uri upstream,string? type)=>type?.ToLowerInvariant() switch
    {
        "video/mp2t" or "video/mp4" or "audio/mp4" or "audio/aac" or "audio/mpeg" or "text/vtt" or "video/iso.segment" or
            "audio/iso.segment"=>type,
        _=>ResourceExtension(upstream) switch{".ts"=>"video/mp2t",".mp4" or ".m4s"=>"video/mp4",".m4a"=>"audio/mp4",
            ".aac"=>"audio/aac",".mp3"=>"audio/mpeg",".vtt"=>"text/vtt",_=>"application/octet-stream"}
    };
    public ValueTask DisposeAsync()
    {
        lock(closeGate)return new(closing??=Close());
    }
    private async Task Close()
    {
        await lifetime.CancelAsync().ConfigureAwait(false);
        listener?.Stop();
        if(worker!=null)await worker.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        lifetime.Dispose();
    }
}
