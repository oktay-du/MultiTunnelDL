using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record WebDavServerRequest(string Adapter,string Peer,string[]? Items=null,string[]? Paths=null,string[]? Folders=null,
    string? ReceiveDirectory=null,int Port=0,int Minutes=15,long MaximumBytes=1073741824,string? AdapterId=null,string? Revision=null,bool Confirm=false,bool Discovery=false,
    bool ExtendedWrites=false);
public sealed record WebDavServerReview(string Revision,string Adapter,string AdapterId,string Peer,WebDavEntry[] Entries,int Port,int Minutes,
    bool Receive,long MaximumBytes,bool Discovery=false,bool ExtendedWrites=false);
public sealed record WebDavOffer(string Id,string Revision,string File,long Bytes,DateTimeOffset Deadline);
public sealed record WebDavServerStatus(string? Id=null,string State="idle",string? Address=null,string? Peer=null,string? Fingerprint=null,
    DateTimeOffset? Until=null,int Files=0,int CompletedUploads=0,long SentBytes=0,long ReceivedBytes=0,WebDavOffer? Offer=null,string? Issue=null,string? Discovery=null,
    bool ExtendedWrites=false,WebDavStagedFile[]? Staged=null,int Locks=0);
public sealed record WebDavServerAccess(string Id,bool Confirm=false);
public sealed record WebDavCredentials(string Address,string User,string Password,string Fingerprint)
{
    public override string ToString()=>"WebDAV access data";
}
public sealed record WebDavApproval(string Id,string Offer,string Revision,bool Accept,bool Confirm=false);
public sealed record WebDavStop(string Id,bool Confirm=false);
public sealed record WebDavReceipt(string Id,string Direction,string Peer,DateTimeOffset Started,DateTimeOffset Finished,string State,
    LocalSendFileResult? File,string? Issue=null,LocalSendFileResult[]? Files=null,string? TreeTarget=null,string? Staging=null);

internal sealed class WebDavServer:IAsyncDisposable
{
    private sealed class Pending(WebDavOffer offer)
    {
        internal readonly WebDavOffer Offer=offer;
        internal readonly TaskCompletionSource<bool> Decision=new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    private readonly object gate=new();
    private readonly LocalLink link;
    private readonly IPAddress peer;
    private readonly string? directory;
    private readonly long maximum;
    private readonly Dictionary<string,WebDavLocalEntry> entries;
    private readonly WebDavCredentials credentials;
    private readonly X509Certificate2 certificate;
    private readonly byte[] authorization;
    private readonly Func<bool> allowed;
    private readonly Func<string,LocalSendIncomingFile,string,CancellationToken,LocalSendFileResult> publish;
    private readonly Func<string,List<LocalSendFileResult>,CancellationToken,bool>? registerFolder;
    private readonly Action<WebDavReceipt> history;
    private readonly PrivateTcpPeerListener listener;
    private readonly CancellationTokenSource stop;
    private readonly SemaphoreSlim workers=new(4,4),uploads=new(1,1);
    private readonly HashSet<Task> requests=[];
    private readonly Task serve,guard,discovery;
    private readonly WebDavWorkspace? workspace;
    private Pending? pending;
    private WebDavServerStatus status;
    private int disposed;
    internal string Id{get;}=Guid.NewGuid().ToString("N");
    internal bool Active=>Volatile.Read(ref disposed)==0 && !stop.IsCancellationRequested && !serve.IsCompleted;
    internal WebDavServer(WebDavServerReview review,LocalLink link,IPAddress peer,string? directory,WebDavLocalEntry[] files,
        Func<bool> allowed,Func<string,LocalSendIncomingFile,string,CancellationToken,LocalSendFileResult> publish,
        Action<WebDavReceipt> history,CancellationToken owner,Func<string,List<LocalSendFileResult>,CancellationToken,bool>? registerFolder=null)
    {
        OfflineTestGuard.RequireLive("WebDAV release");
        this.link=link;this.peer=peer;this.directory=directory;maximum=review.MaximumBytes;
        this.allowed=allowed;this.publish=publish;this.history=history;this.registerFolder=registerFolder;
        entries=files.ToDictionary(item=>item.Name,StringComparer.OrdinalIgnoreCase);
        stop=CancellationTokenSource.CreateLinkedTokenSource(owner);stop.CancelAfter(TimeSpan.FromMinutes(review.Minutes));
        certificate=LocalSendProtocol.Certificate(link.Address);
        try{listener=new(link,peer,review.Port);}
        catch{certificate.Dispose();stop.Dispose();throw;}
        string url=new UriBuilder("https",link.Address.ToString(),listener.Port,"/").Uri.AbsoluteUri;
        string password=Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));
        credentials=new(url,"mtdl",password,LocalSendProtocol.Fingerprint(certificate));
        authorization=SHA256.HashData(Encoding.ASCII.GetBytes(credentials.User+":"+password));
        var until=DateTimeOffset.UtcNow.AddMinutes(review.Minutes);
        status=new(Id,"active",url,peer.ToString(),credentials.Fingerprint,until,
            files.Count(item=>!item.Directory),ExtendedWrites:review.ExtendedWrites);
        if(review.ExtendedWrites)workspace=new(gate,entries,directory??throw new ArgumentNullException(nameof(directory)),
            review.MaximumBytes,link.Address,listener.Port,until,Allowed,bytes=>Update(old=>old with{ReceivedBytes=old.ReceivedBytes+bytes}));
        serve=Task.Run(Serve);guard=Task.Run(Guard);
        discovery=review.Discovery?PrivateFileAdvertisement.Start(link,peer,"_webdavs",Id,listener.Port,
            ["path=/"],()=>Allowed()&&link.Available(),value=>Update(old=>old with{Discovery=value}),stop.Token):Task.CompletedTask;
    }
    internal WebDavServerStatus View()
    {lock(gate)return status with{Staged=workspace?.Staged(),Locks=workspace?.LockCount??0,Files=entries.Values.Count(item=>!item.Directory)};}
    private void Update(Func<WebDavServerStatus,WebDavServerStatus> change){lock(gate)status=change(status);}
    private bool Allowed()=>!stop.IsCancellationRequested && allowed();
    internal WebDavCredentials Access(WebDavServerAccess request)
    {
        if(request.Id!=Id || !request.Confirm || !Active || !Allowed())throw new FormatException(I18n.Diagnostic("Confirm access to active WebDAV release.", "a5d9846c4947"));
        return credentials;
    }
    internal bool Approve(WebDavApproval request)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the WebDAV offer.", "393646ae4473"));
        lock(gate)return request.Id==Id && pending!=null && pending.Offer.Id==request.Offer && pending.Offer.Revision==request.Revision &&
            pending.Offer.Deadline>DateTimeOffset.UtcNow && pending.Decision.TrySetResult(request.Accept);
    }
    private async Task Guard()
    {
        try{while(Allowed() && link.Available())await Task.Delay(750,stop.Token).ConfigureAwait(false);}
        catch(OperationCanceledException){}
        finally{await stop.CancelAsync().ConfigureAwait(false);}
    }
    private async Task Serve()
    {
        try
        {
            while(Allowed())
            {
                await workers.WaitAsync(stop.Token).ConfigureAwait(false);
                Stream stream;
                try{stream=await listener.Accept(stop.Token).ConfigureAwait(false);}
                catch{workers.Release();throw;}
                var task=Task.Run(()=>Handle(stream));
                lock(gate)requests.Add(task);
                _=task.ContinueWith(completed=>
                {
                    _=completed.Exception;lock(gate)requests.Remove(completed);workers.Release();
                },CancellationToken.None,TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
            }
        }
        catch(OperationCanceledException){}
        catch(Exception error)when(error is IOException or System.Net.Sockets.SocketException or ObjectDisposedException)
        {if(Allowed())Update(old=>old with{Issue="WebDAV reception was interrupted."});}
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);await listener.DisposeAsync().ConfigureAwait(false);
            Task[] running;lock(gate)running=requests.ToArray();
            await Task.WhenAll(running).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            await uploads.WaitAsync().ConfigureAwait(false);
            try{workspace?.Dispose();}finally{uploads.Release();}
            Update(old=>old with{State="closed",Offer=null});
        }
    }
    private bool Authenticated(string? header)
    {
        if(header==null || !header.StartsWith("Basic ",StringComparison.OrdinalIgnoreCase) || header.Length>512)return false;
        byte[] value;
        try{value=Convert.FromBase64String(header[6..]);}catch(FormatException){return false;}
        try{return CryptographicOperations.FixedTimeEquals(SHA256.HashData(value),authorization);}
        finally{CryptographicOperations.ZeroMemory(value);}
    }
    private async Task Handle(Stream transport)
    {
        using(transport)
        using(var tls=new SslStream(transport,false))
        {
            try
            {
                using var setup=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);setup.CancelAfter(TimeSpan.FromSeconds(15));
                await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                {
                    ServerCertificate=certificate,EnabledSslProtocols=SslProtocols.Tls12|SslProtocols.Tls13,
                    CertificateRevocationCheckMode=X509RevocationMode.NoCheck
                },setup.Token).ConfigureAwait(false);
                var http=new AirDropHttp(tls,Allowed);
                var head=await http.ReadHead(setup.Token).ConfigureAwait(false);
                string[] words=head.Start.Split(' ');
                if(words.Length!=3 || words[2]!="HTTP/1.1")
                {await Reply(http,tls,400,stop.Token).ConfigureAwait(false);return;}
                if(!Authenticated(head.Header("Authorization")))
                {
                    await Reply(http,tls,401,stop.Token,extra:new(){["WWW-Authenticate"]="Basic realm=\"MultiTunnelDL WebDAV\", charset=\"UTF-8\""})
                        .ConfigureAwait(false);return;
                }
                string method=words[0],name;
                try{name=words[1]=="*" && method=="OPTIONS"?"":WebDavProtocol.PathName(words[1]);}
                catch(FormatException){await Reply(http,tls,400,stop.Token).ConfigureAwait(false);return;}
                WebDavLocalEntry? entry;lock(gate)entries.TryGetValue(name,out entry);
                if(method=="OPTIONS")
                {
                    await Reply(http,tls,200,stop.Token,extra:new(){["DAV"]=workspace!=null&&WebDavWorkspace.Inside(name)?"1, 2":"1",
                        ["Allow"]=Allow(name,entry),["MS-Author-Via"]="DAV"})
                        .ConfigureAwait(false);return;
                }
                if(workspace!=null&&method is ("PUT" or "MKCOL" or "DELETE" or "COPY" or "MOVE" or "LOCK" or "UNLOCK" or "PROPPATCH"))
                {
                    await Extended(http,tls,head,method,name,stop.Token).ConfigureAwait(false);return;
                }
                if(method=="PUT")
                {
                    await Put(http,tls,head,name,stop.Token).ConfigureAwait(false);return;
                }
                if(entry==null){await Reply(http,tls,404,stop.Token).ConfigureAwait(false);return;}
                if(workspace!=null&&!workspace.Conditions(name,head))
                {await Reply(http,tls,412,stop.Token).ConfigureAwait(false);return;}
                if(method=="PROPFIND")
                {
                    string depth=head.Header("Depth")??"infinity";
                    if(depth is not ("0" or "1"))
                    {await Reply(http,tls,403,stop.Token,WebDavProtocol.Encode(new System.Xml.Linq.XElement(WebDavProtocol.Dav+"error",
                        new System.Xml.Linq.XElement(WebDavProtocol.Dav+"propfind-finite-depth"))),"application/xml; charset=utf-8").ConfigureAwait(false);return;}
                    if(head.Length>65536){await Reply(http,tls,413,stop.Token).ConfigureAwait(false);return;}
                    if(head.Header("Expect")?.Equals("100-continue",StringComparison.OrdinalIgnoreCase)==true)
                        await http.WriteHead("HTTP/1.1 100 Continue",[],stop.Token).ConfigureAwait(false);
                    byte[] body=await http.ReadSmall(head,65536,stop.Token).ConfigureAwait(false);
                    WebDavLocalEntry[] selected;
                    lock(gate)selected=depth=="1" && entry.Directory?
                        entries.Values.Where(item=>item.Name==entry.Name || item.Name.Length>0 &&
                            WebDavProtocol.Parent(item.Name).Equals(entry.Name,StringComparison.OrdinalIgnoreCase)).ToArray():[entry];
                    var xml=WebDavProtocol.Propfind(body,selected,workspace==null?null:workspace.Properties);
                    await Reply(http,tls,207,stop.Token,xml,"application/xml; charset=utf-8").ConfigureAwait(false);return;
                }
                if(method is "GET" or "HEAD")
                {
                    await Get(http,tls,head,entry,method=="HEAD",stop.Token).ConfigureAwait(false);return;
                }
                await Reply(http,tls,405,stop.Token,extra:new(){["Allow"]=Allow(name,entry)}).ConfigureAwait(false);
            }
            catch(OperationCanceledException){}
            catch(Exception error)when(error is IOException or FormatException or AuthenticationException or System.Xml.XmlException or ObjectDisposedException)
            {
                if(Allowed())Update(old=>old with{Issue="A WebDAV request has been terminated."});
            }
        }
    }
    private string Allow(string name,WebDavLocalEntry? entry)=>workspace!=null?
        WebDavWorkspace.Inside(name)?"OPTIONS, PROPFIND, GET, HEAD, PUT, MKCOL, DELETE, COPY, MOVE, LOCK, UNLOCK, PROPPATCH":
            "OPTIONS, PROPFIND, GET, HEAD, COPY":directory!=null &&
        (name.Equals("incoming",StringComparison.OrdinalIgnoreCase)||WebDavProtocol.Parent(name).Equals("incoming",StringComparison.OrdinalIgnoreCase))?
        "OPTIONS, PROPFIND, GET, HEAD, PUT":"OPTIONS, PROPFIND, GET, HEAD";
    private async Task Extended(AirDropHttp http,Stream stream,AirDropHttp.Head head,string method,string name,CancellationToken token)
    {
        if(!await uploads.WaitAsync(0,token).ConfigureAwait(false))
        {await Reply(http,stream,429,token).ConfigureAwait(false);return;}
        try
        {
            WebDavWorkspace.Response response;
            try{response=await workspace!.Handle(method,name,head,http,token).ConfigureAwait(false);}
            catch(Exception error)when(error is FormatException or System.Xml.XmlException or ArgumentException){response=new(400);}
            catch(Exception error)when(error is IOException or UnauthorizedAccessException)
            {Update(old=>old with{Issue=TvLibrary.Title(error.Message,180)});response=new(409);}
            await Reply(http,stream,response.Code,token,response.Body,response.Mime,response.Headers).ConfigureAwait(false);
        }
        finally{uploads.Release();}
    }
    internal async Task<LocalSendFileResult> Publish(WebDavPublish request,CancellationToken token)
    {
        if(request.Id!=Id||!request.Confirm||!Active||workspace==null)throw new FormatException(I18n.Diagnostic("Confirm prepared WebDAV file.", "73792b94c610"));
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(token,stop.Token);
        if(!await uploads.WaitAsync(0,linked.Token).ConfigureAwait(false))throw new IOException(I18n.Diagnostic("A WebDAV file operation is already running.", "a6d5b745cae2"));
        DateTimeOffset started=DateTimeOffset.UtcNow;
        try
        {
            var result=await workspace.Publish(request,publish,linked.Token).ConfigureAwait(false);
            Update(old=>old with{CompletedUploads=old.CompletedUploads+1,Issue=null});
            history(new(request.Upload,"receive",peer.ToString(),started,DateTimeOffset.UtcNow,result.State,result));
            return result;
        }
        finally{uploads.Release();}
    }
    internal WebDavStagedTree[] StagedTrees()=>Active&&registerFolder!=null?workspace?.StagedTrees()??[]:[];
    internal async Task<StagedFolderResult> PublishTree(WebDavPublishTree request,CancellationToken token)
    {
        if(request.Id!=Id||!request.Confirm||!Active||workspace==null||registerFolder==null)
            throw new FormatException(I18n.Diagnostic("Confirm the prepared WebDAV package folder.", "fc07518e1b1c"));
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(token,stop.Token);
        if(!await uploads.WaitAsync(0,linked.Token).ConfigureAwait(false))throw new IOException(I18n.Diagnostic("A WebDAV file operation is already running.", "a6d5b745cae2"));
        DateTimeOffset started=DateTimeOffset.UtcNow;
        try
        {
            var result=await workspace.PublishTree(request,registerFolder,linked.Token).ConfigureAwait(false);
            if(result.State is "received" or "saved-unindexed")Update(old=>old with{CompletedUploads=old.CompletedUploads+result.Files.Length,Issue=result.Issue});
            else Update(old=>old with{Issue=result.Issue});
            history(new(Guid.NewGuid().ToString("N"),"receive",peer.ToString(),started,DateTimeOffset.UtcNow,result.State,null,
                result.Issue,result.Files,result.Target,result.RecoveryDirectory));
            return result;
        }
        finally{uploads.Release();}
    }
    private static async Task Reply(AirDropHttp http,Stream stream,int code,CancellationToken token,byte[]? data=null,string? mime=null,
        Dictionary<string,string>? extra=null,bool head=false)
    {
        data??=[];var fields=extra??new(StringComparer.OrdinalIgnoreCase);
        if(!fields.ContainsKey("Content-Length") && code!=304)fields["Content-Length"]=data.Length.ToString(CultureInfo.InvariantCulture);
        fields["Connection"]="close";
        if(mime!=null)fields["Content-Type"]=mime;
        await http.WriteHead("HTTP/1.1 "+code.ToString(CultureInfo.InvariantCulture)+" "+WebDavProtocol.Reason(code),fields,token).ConfigureAwait(false);
        if(!head && data.Length>0)await stream.WriteAsync(data,token).ConfigureAwait(false);
    }
    private async Task Get(AirDropHttp http,Stream stream,AirDropHttp.Head head,WebDavLocalEntry entry,bool headerOnly,CancellationToken token)
    {
        if(entry.Directory || entry.File==null)
        {await Reply(http,stream,405,token,extra:new(){["Allow"]="OPTIONS, PROPFIND"},head:headerOnly).ConfigureAwait(false);return;}
        string transfer=Guid.NewGuid().ToString("N");DateTimeOffset started=DateTimeOffset.UtcNow;long sent=0;
        string outcome="failed";string? issue=null;
        try
        {
            using var file=LocalShareFiles.Open(entry.File,true);
            if(file.Length!=entry.Bytes || File.GetLastWriteTimeUtc(file.Name).Ticks!=entry.Modified ||
                LocalShareFiles.SampleSha256(file)!=entry.Sample)
            {await Reply(http,stream,409,token,head:headerOnly).ConfigureAwait(false);return;}
            var fields=new Dictionary<string,string>{["ETag"]=entry.ETag,["Accept-Ranges"]="bytes",
                ["Last-Modified"]=new DateTime(entry.Modified,DateTimeKind.Utc).ToString("R",CultureInfo.InvariantCulture)};
            if(head.Header("If-None-Match") is {} none && (none=="*" || none.Split(',').Any(tag=>tag.Trim()==entry.ETag)))
            {await Reply(http,stream,304,token,extra:fields,head:true).ConfigureAwait(false);outcome="not-modified";return;}
            if(head.Header("If-Match") is {} match && match!="*" &&
                (entry.ETag.StartsWith("W/",StringComparison.Ordinal) || !match.Split(',').Any(tag=>tag.Trim()==entry.ETag)))
            {await Reply(http,stream,412,token,head:headerOnly).ConfigureAwait(false);return;}
            long from=0,to=entry.Bytes-1;int code=200;
            // The published metadata validator is weak. An If-Range request requires a full response.
            string? ifRange=head.Header("If-Range");
            if(!headerOnly && (ifRange==null || !entry.ETag.StartsWith("W/",StringComparison.Ordinal) && ifRange==entry.ETag) &&
                head.Header("Range") is {} range)
            {
                if(!WebDavProtocol.ReadRange(range,entry.Bytes,out from,out to))
                {await Reply(http,stream,416,token,extra:new(){["Content-Range"]="bytes */"+entry.Bytes},head:headerOnly).ConfigureAwait(false);return;}
                code=206;fields["Content-Range"]=$"bytes {from}-{to}/{entry.Bytes}";
            }
            fields["Content-Length"]=(to-from+1).ToString(CultureInfo.InvariantCulture);
            await Reply(http,stream,code,token,mime:LocalSendProtocol.FileType(entry.Name),extra:fields,head:true).ConfigureAwait(false);
            if(headerOnly){outcome="metadata";return;}
            file.Position=from;byte[] buffer=new byte[65536];
            while(sent<to-from+1)
            {
                if(!Allowed())throw new OperationCanceledException(token);
                using var idle=CancellationTokenSource.CreateLinkedTokenSource(token);idle.CancelAfter(TimeSpan.FromSeconds(30));
                int count=await file.ReadAsync(buffer.AsMemory(0,(int)Math.Min(buffer.Length,to-from+1-sent)),idle.Token).ConfigureAwait(false);
                if(count==0)throw new EndOfStreamException(I18n.Diagnostic("The WebDAV file has been changed.", "014f83f7f1e5"));
                await stream.WriteAsync(buffer.AsMemory(0,count),idle.Token).ConfigureAwait(false);
                sent+=count;Update(old=>old with{SentBytes=old.SentBytes+count});
            }
            outcome=code==206?"range-sent":"sent-unconfirmed";
        }
        catch(OperationCanceledException){outcome="cancelled";throw;}
        catch(IOException){issue="WebDAV file transfer was interrupted.";throw;}
        finally
        {
            if(!headerOnly && outcome!="not-modified")history(new(transfer,"send",peer.ToString(),started,DateTimeOffset.UtcNow,outcome,
                new(transfer,entry.Name,entry.Bytes,sent,outcome),issue));
        }
    }
    private async Task Put(AirDropHttp http,Stream stream,AirDropHttp.Head head,string name,CancellationToken token)
    {
        if(directory==null || !WebDavProtocol.Parent(name).Equals("incoming",StringComparison.OrdinalIgnoreCase))
        {await Reply(http,stream,403,token).ConfigureAwait(false);return;}
        if(head.Chunked || !head.Length.HasValue){await Reply(http,stream,411,token).ConfigureAwait(false);return;}
        long bytes=head.Length.Value;
        if(bytes>maximum){await Reply(http,stream,413,token).ConfigureAwait(false);return;}
        if(head.Header("Content-Range")!=null || head.Header("If-Match")!=null || head.Header("If")!=null)
        {await Reply(http,stream,412,token).ConfigureAwait(false);return;}
        if(!await uploads.WaitAsync(0,token).ConfigureAwait(false))
        {await Reply(http,stream,429,token).ConfigureAwait(false);return;}
        string transfer=Guid.NewGuid().ToString("N"),fileName=LocalSendProtocol.FileName(name.Split('/')[^1]);
        DateTimeOffset started=DateTimeOffset.UtcNow;LocalSendFileResult? result=null;
        string? staging=null,issue=null;bool created=false;long received=0;string outcome="rejected";
        try
        {
            string target=Path.Combine(directory,fileName);
            if(File.Exists(target) || Directory.Exists(target))
            {await Reply(http,stream,412,token).ConfigureAwait(false);return;}
            var offer=new WebDavOffer(transfer,Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)),fileName,bytes,DateTimeOffset.UtcNow.AddSeconds(40));
            var decision=new Pending(offer);lock(gate){pending=decision;status=status with{Offer=offer};}
            bool accepted=false;
            try{accepted=await decision.Decision.Task.WaitAsync(TimeSpan.FromSeconds(40),token).ConfigureAwait(false);}
            catch(TimeoutException){}
            finally{lock(gate){pending=null;status=status with{Offer=null};}}
            if(!accepted || !Allowed()){await Reply(http,stream,403,token).ConfigureAwait(false);return;}
            if(LocalShareFiles.ValidateLocalOutputDirectory(directory)!=directory || !Directory.Exists(directory))
                throw new IOException(I18n.Diagnostic("WebDAV receiving folder is not available.", "c3644a35dd6f"));
            if(new DriveInfo(Path.GetPathRoot(directory)!).AvailableFreeSpace<bytes)
            {await Reply(http,stream,507,token).ConfigureAwait(false);return;}
            staging=Path.Combine(directory,".mtdl-webdav-"+transfer+".part");
            string hash;
            await using(var output=new FileStream(staging,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,FileOptions.Asynchronous))
            using(var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                created=true;
                if(head.Header("Expect")?.Equals("100-continue",StringComparison.OrdinalIgnoreCase)==true)
                    await http.WriteHead("HTTP/1.1 100 Continue",[],token).ConfigureAwait(false);
                byte[] buffer=new byte[65536];using var body=http.ReadBody(head,bytes);
                while(received<bytes)
                {
                    int count=await body.ReadAsync(buffer.AsMemory(0,(int)Math.Min(buffer.Length,bytes-received)),token).ConfigureAwait(false);
                    if(count==0)throw new EndOfStreamException(I18n.Diagnostic("Incomplete WebDAV reception.", "6cd2951f6789"));
                    await output.WriteAsync(buffer.AsMemory(0,count),token).ConfigureAwait(false);digest.AppendData(buffer,0,count);
                    received+=count;Update(old=>old with{ReceivedBytes=old.ReceivedBytes+count});
                }
                await output.FlushAsync(token).ConfigureAwait(false);output.Flush(true);
                hash=Convert.ToHexStringLower(digest.GetHashAndReset());
            }
            if(!Allowed())throw new OperationCanceledException(token);
            if(File.Exists(target) || Directory.Exists(target))throw new IOException("The WebDAV target is now taken.");
            result=publish(staging,new(transfer,fileName,bytes,LocalSendProtocol.FileType(fileName),null),hash,token);staging=null;
            // PublishPrivateReceivedFile may rename on a late target collision. Expose the actual name only.
            string saved=Path.Combine(directory,result.Name);
            if(File.Exists(saved))
            {
                using var savedFile=LocalShareFiles.Open(saved);
                string actualName="incoming/"+LocalSendProtocol.FileName(result.Name);
                var item=new WebDavLocalEntry(actualName,saved,false,savedFile.Length,File.GetLastWriteTimeUtc(saved).Ticks,
                    LocalShareFiles.SampleSha256(savedFile),"W/\""+hash+"\"");
                lock(gate)entries[actualName]=item;
            }
            Update(old=>old with{CompletedUploads=old.CompletedUploads+1});
            outcome=result.State;
            await Reply(http,stream,201,token,extra:new(){["Location"]=WebDavProtocol.Href("incoming/"+result.Name)}).ConfigureAwait(false);
        }
        catch(OperationCanceledException){outcome="cancelled";throw;}
        catch(IOException error){outcome="failed";issue=TvLibrary.Title(error.Message,160);throw;}
        finally
        {
            if(created && staging!=null)try{File.Delete(staging);}catch(IOException){}catch(UnauthorizedAccessException){}
            history(new(transfer,"receive",peer.ToString(),started,DateTimeOffset.UtcNow,outcome,
                result??new(transfer,fileName,bytes,received,outcome),issue));
            uploads.Release();
        }
    }
    public async ValueTask DisposeAsync()
    {
        if(Interlocked.Exchange(ref disposed,1)!=0)return;
        await stop.CancelAsync().ConfigureAwait(false);
        await serve.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);await guard.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await discovery.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        certificate.Dispose();CryptographicOperations.ZeroMemory(authorization);stop.Dispose();
    }
}
