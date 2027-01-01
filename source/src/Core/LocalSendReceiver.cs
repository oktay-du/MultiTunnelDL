using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace MultiTunnelDL.Core;

internal sealed partial class LocalSendReceiver:IAsyncDisposable
{
    internal sealed record Request(string Method,string Path,Dictionary<string,string> Query,long Length,bool Continue);
    private sealed class IncomingFile(LocalSendIncomingFile file)
    {
        internal LocalSendIncomingFile File=file;
        internal string? Token;
        internal string State="pending";
        internal long Bytes;
        internal string? Hash,JobId,OutputName;
        internal string? Staging;
        internal FileStream? ResumeStream;
        internal bool? Verified;
    }
    private sealed class Transfer(LocalSendIncoming offer,Dictionary<string,IncomingFile> files,LocalSendReceiveRoute origin,bool resumable)
    {
        internal LocalSendIncoming Offer=offer;
        internal Dictionary<string,IncomingFile> Files=files;
        internal DateTimeOffset Started=DateTimeOffset.UtcNow;
        internal readonly TaskCompletionSource<string[]> Decision=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly CancellationTokenSource Cancellation=new();
        internal readonly LocalSendReceiveRoute Origin=origin;
        internal readonly bool Resumable=resumable;
        internal long LastUse=Environment.TickCount64;
        internal int Active;
        internal bool Closed,Preparing=true;
    }
    private readonly object gate=new(),closeGate=new();
    private sealed class ReceiveListener(LocalSendProtocol.Endpoint endpoint)
    {
        internal readonly LocalSendProtocol.Endpoint Endpoint=endpoint;
        internal PrivateTcpPeerListener? Listener;
        internal Task<Stream>? Pending;
        internal long RetryAfter;
    }
    private readonly ReceiveListener[] listeners;
    private readonly bool resumeEnabled;
    private readonly string folder;
    private readonly X509Certificate2 certificate;
    private readonly byte[]? expectedClient;
    private readonly string? pin;
    private readonly long maximum;
    private readonly Func<bool> allowed;
    private readonly Func<string,LocalSendIncomingFile,string,bool,CancellationToken,LocalSendFileResult> publish;
    private readonly Action<LocalSendReceipt> saveHistory;
    private readonly CancellationTokenSource lifetime;
    private readonly Task loop;
    private Transfer? transfer;
    private LocalSendReceiveRoute? activeRoute;
    private readonly List<LocalSendRoute> routesUsed=[];
    private string? lastMessage;
    private long received;
    private int completed,wrongPins;
    private long nextPin;
    private Task? closing;
    internal string Id{get;}=Guid.NewGuid().ToString("N");
    internal DateTimeOffset Until{get;}
    internal bool Active=>!lifetime.IsCancellationRequested && !loop.IsCompleted;
    internal LocalSendReceiveStart StartView
    {
        get
        {
            var first=(listeners.FirstOrDefault(entry=>entry.Listener!=null)??listeners[0]).Endpoint;
            return new(Id,first.Adapter.ToString(),first.Port,LocalSendProtocol.Fingerprint(certificate),Until,pin,
                listeners.Select(entry=>entry.Endpoint.ReceiveView).ToArray(),resumeEnabled);
        }
    }

    internal LocalSendReceiver(LocalSendProtocol.Endpoint[] endpoints,string folder,long maximum,int minutes,bool requirePin,bool resume,string? senderFingerprint,
        Func<bool> allowed,Func<string,LocalSendIncomingFile,string,bool,CancellationToken,LocalSendFileResult> publish,Action<LocalSendReceipt> saveHistory,CancellationToken owner)
    {
        OfflineTestGuard.RequireLive("LocalSend-Heimnetzempfang");
        listeners=endpoints.Select(value=>new ReceiveListener(value)).ToArray();resumeEnabled=resume;
        this.folder=folder;this.maximum=maximum;this.allowed=allowed;this.publish=publish;this.saveHistory=saveHistory;
        pin=requirePin?RandomNumberGenerator.GetInt32(100000,1000000).ToString(CultureInfo.InvariantCulture):null;
        expectedClient=senderFingerprint==null?null:Convert.FromHexString(LocalSendProtocol.Pin(senderFingerprint));
        certificate=LocalSendProtocol.Certificate(endpoints.Select(value=>value.Adapter));
        lifetime=CancellationTokenSource.CreateLinkedTokenSource(owner);
        Until=DateTimeOffset.UtcNow.AddMinutes(minutes);
        lifetime.CancelAfter(TimeSpan.FromMinutes(minutes));
        try
        {
            if(!allowed())throw new IOException(I18n.Diagnostic("The home network reception was revoked.", "1a8766364081"));
            foreach(var entry in listeners)OpenListener(entry);
            if(listeners.All(entry=>entry.Listener==null))throw new IOException(I18n.Diagnostic("No confirmed LocalSend reception path could be opened.", "07095a42c608"));
            loop=Serve();
        }
        catch
        {
            foreach(var entry in listeners)
                if(entry.Listener!=null)entry.Listener.DisposeAsync().GetAwaiter().GetResult();
            lifetime.Dispose();certificate.Dispose();throw;
        }
    }
    private bool Permitted()
    {
        if(lifetime.IsCancellationRequested)return false;
        try{return allowed();}
        catch(Exception error)when(error is IOException or FormatException or UnauthorizedAccessException or InvalidOperationException){return false;}
    }
    internal LocalSendReceiveStatus View()
    {
        lock(gate)
        {
            var pending=transfer is {Preparing:true} current && !current.Decision.Task.IsCompleted?current.Offer:null;
            string status=!Active?"stopped":pending!=null?"awaiting-approval":transfer!=null?"receiving":"waiting";
            long active=transfer is {} running?running.Files.Values.Where(file=>file.State=="receiving"||
                running.Resumable&&file.State=="accepted").Sum(file=>file.Bytes):0;
            return new(Id,status,Until,pending,received+active,maximum,completed,Active?lastMessage:null,activeRoute,transfer?.Resumable==true);
        }
    }
    internal bool Approve(LocalSendReceiveApproval approval)
    {
        lock(gate)
        {
            if(!approval.Confirm || approval.Id!=Id || !Permitted() || transfer is not {Preparing:true} current ||
                current.Offer.Id!=approval.Offer || current.Offer.Revision!=approval.Revision || current.Decision.Task.IsCompleted ||
                approval.FileIds==null || approval.FileIds.Length>32 ||
                approval.FileIds.Distinct(StringComparer.Ordinal).Count()!=approval.FileIds.Length ||
                approval.FileIds.Any(id=>!current.Files.ContainsKey(id)))
                throw new FormatException(I18n.Diagnostic("Re-check and confirm the current file login.", "5c9fb61b7a8f"));
            long bytes=approval.FileIds.Sum(id=>current.Files[id].File.Bytes);
            long diskBytes=approval.FileIds.Where(id=>current.Files[id].File.Message==null).Sum(id=>current.Files[id].File.Bytes);
            var drive=new DriveInfo(Path.GetPathRoot(folder)!);
            if(bytes>maximum-received || diskBytes>0 && drive.AvailableFreeSpace<diskBytes)
                throw new IOException(I18n.Diagnostic("For the selected files, free reception memory is missing or the reception limit has been reached.", "7d1a128d9194"));
            return current.Decision.TrySetResult(approval.FileIds.ToArray());
        }
    }
    private bool RoutePermitted(ReceiveListener entry)=>Permitted()&&entry.Endpoint.Link?.Available()==true;
    private void OpenListener(ReceiveListener entry)
    {
        if(entry.Listener!=null||Environment.TickCount64<entry.RetryAfter||!RoutePermitted(entry))return;
        try{entry.Listener=new(entry.Endpoint.Link!,entry.Endpoint.Receiver,entry.Endpoint.Port);}
        catch(Exception error)when(error is IOException or SocketException or FormatException)
        {entry.RetryAfter=Environment.TickCount64+3000;}
    }
    private async Task CloseListener(ReceiveListener entry)
    {
        var listener=entry.Listener;entry.Listener=null;
        if(listener!=null)await listener.DisposeAsync().ConfigureAwait(false);
        if(entry.Pending is {} pending)
        {
            entry.Pending=null;
            try{(await pending.ConfigureAwait(false)).Dispose();}
            catch(Exception error)when(error is IOException or SocketException or OperationCanceledException or ObjectDisposedException){}
        }
        entry.RetryAfter=Environment.TickCount64+3000;
    }
    private async Task Serve()
    {
        var token=lifetime.Token;
        var clients=new List<Task>();
        Task tick=Task.Delay(500,token);
        try
        {
            while(Permitted())
            {
                foreach(var finished in clients.Where(task=>task.IsCompleted).ToArray())
                {
                    clients.Remove(finished);
                    await finished.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                }
                foreach(var entry in listeners)
                {
                    if(!RoutePermitted(entry))
                    {if(entry.Listener!=null)await CloseListener(entry).ConfigureAwait(false);continue;}
                    OpenListener(entry);
                    if(clients.Count<4&&entry.Listener!=null)entry.Pending??=entry.Listener.Accept(token);
                }
                var waiting=clients.Append(tick).Concat(listeners.Select(entry=>entry.Pending).OfType<Task>());
                await Task.WhenAny(waiting).ConfigureAwait(false);
                if(tick.IsCompleted)
                {
                    tick=Task.Delay(500,token);
                    ExpireResume();
                }
                foreach(var entry in listeners)
                {
                    if(entry.Pending is not {IsCompleted:true} pending)continue;
                    entry.Pending=null;
                    try
                    {
                        var connection=await pending.ConfigureAwait(false);
                        if(clients.Count<4&&RoutePermitted(entry))clients.Add(Handle(connection,entry,token));
                        else connection.Dispose();
                    }
                    catch(Exception error)when(error is SocketException or IOException or ObjectDisposedException or OperationCanceledException)
                    {await CloseListener(entry).ConfigureAwait(false);}
                }
            }
        }
        catch(Exception error)when(error is SocketException or IOException or OperationCanceledException or ObjectDisposedException){}
        finally
        {
            await lifetime.CancelAsync().ConfigureAwait(false);
            foreach(var entry in listeners)await CloseListener(entry).ConfigureAwait(false);
            Transfer? current;
            lock(gate)current=transfer;
            if(current!=null)Cancel(current);
            await Task.WhenAll(clients).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            lock(gate)
            {
                if(transfer is {} remaining)FinalizeTransfer(remaining,true,"Received time ended.");
                lastMessage=null;
            }
        }
    }
    private async Task Handle(Stream connection,ReceiveListener entry,CancellationToken token)
    {
        using(connection)
        using(var idle=CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            idle.CancelAfter(TimeSpan.FromSeconds(15));
            using var stream=new SslStream(connection,false,(_,remote,_,_)=> 
                expectedClient==null || remote!=null && CryptographicOperations.FixedTimeEquals(expectedClient,SHA256.HashData(remote.GetRawCertData())));
            try
            {
                await stream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                {
                    ServerCertificate=certificate,ClientCertificateRequired=expectedClient!=null,
                    EnabledSslProtocols=SslProtocols.Tls12|SslProtocols.Tls13,CertificateRevocationCheckMode=X509RevocationMode.NoCheck,
                    AllowTlsResume=false,CertificateChainPolicy=new X509ChainPolicy{DisableCertificateDownloads=true,RevocationMode=X509RevocationMode.NoCheck}
                },idle.Token).ConfigureAwait(false);
                var first=new byte[1];await stream.ReadExactlyAsync(first,idle.Token).ConfigureAwait(false);
                var header=await AppGateway.ReadHeader(stream,first[0],idle.Token).ConfigureAwait(false);
                var request=Parse(header);
                if(!RoutePermitted(entry))return;
                if(request.Method=="GET" && request.Path=="info" && request.Length==0)
                {
                    await Reply(stream,200,LocalSendProtocol.Identity(certificate,entry.Endpoint.Port,resumeEnabled),idle.Token).ConfigureAwait(false);
                    return;
                }
                if(request.Method!="POST"){await Reply(stream,405,null,idle.Token).ConfigureAwait(false);return;}
                if(request.Path=="register")
                {
                    using var json=await ReadBody(stream,request,idle.Token).ConfigureAwait(false);
                    if(!LocalSendProtocol.Version2(LocalSendProtocol.String(json.RootElement,"version")))
                    {await Reply(stream,400,null,idle.Token).ConfigureAwait(false);return;}
                    await Reply(stream,200,LocalSendProtocol.Identity(certificate,entry.Endpoint.Port,resumeEnabled),idle.Token).ConfigureAwait(false);return;
                }
                if(request.Path=="prepare-upload")
                {
                    if(!CheckPin(request.Query.GetValueOrDefault("pin")))
                    {await Reply(stream,401,null,idle.Token).ConfigureAwait(false);return;}
                    using var json=await ReadBody(stream,request,idle.Token).ConfigureAwait(false);
                    await Prepare(stream,json.RootElement,entry,token).ConfigureAwait(false);return;
                }
                if(request.Path=="upload")
                {
                    await Upload(stream,request,entry,token).ConfigureAwait(false);return;
                }
                if(request.Path is "mtdl-status" or "mtdl-chunk" or "mtdl-commit" or "mtdl-finish")
                {
                    if(!resumeEnabled){await Reply(stream,404,null,idle.Token).ConfigureAwait(false);return;}
                    await ResumeRequest(stream,request,entry,token).ConfigureAwait(false);return;
                }
                if(request.Path=="cancel" && request.Length==0)
                {
                    Transfer? current;
                    lock(gate)current=transfer;
                    if(current==null || request.Query.GetValueOrDefault("sessionId")!=current.Offer.Id ||
                        !current.Resumable&&entry.Endpoint.ReceiveView!=current.Origin)
                    {await Reply(stream,403,null,idle.Token).ConfigureAwait(false);return;}
                    Cancel(current);
                    await Reply(stream,200,null,idle.Token).ConfigureAwait(false);return;
                }
                await Reply(stream,404,null,idle.Token).ConfigureAwait(false);
            }
            catch(Exception error)when(error is IOException or SocketException or OperationCanceledException or ObjectDisposedException or
                AuthenticationException or FormatException or JsonException or UnauthorizedAccessException){}
        }
    }
    private bool CheckPin(string? provided)
    {
        if(pin==null)return true;
        lock(gate)
        {
            long now=Environment.TickCount64;
            if(now<nextPin)return false;
            bool ok=provided is {Length:6} && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(pin),Encoding.ASCII.GetBytes(provided));
            if(ok){wrongPins=0;return true;}
            if(++wrongPins>=5){wrongPins=0;nextPin=now+60000;}
            return false;
        }
    }
    internal static Request Parse(string raw)
    {
        var lines=raw.Split("\r\n",StringSplitOptions.None);
        var request=lines[0].Split(' ',StringSplitOptions.RemoveEmptyEntries);
        if(request.Length!=3 || request[0] is not ("POST" or "GET") || request[2] is not ("HTTP/1.1" or "HTTP/1.0") ||
            !request[1].StartsWith(LocalSendProtocol.Api,StringComparison.Ordinal) || request[1].Length>2048 ||
            request[1].Any(char.IsControl))throw new FormatException(I18n.Diagnostic("Invalid LocalSend request.", "88393bebc025"));
        var headers=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach(string line in lines.Skip(1).Where(line=>line!=""))
        {
            int colon=line.IndexOf(':');
            if(colon<=0 || !headers.TryAdd(line[..colon].Trim(),line[(colon+1)..].Trim()))
                throw new FormatException(I18n.Diagnostic("Invalid LocalSend header.", "6c65bc87175f"));
        }
        if(headers.ContainsKey("Transfer-Encoding") || headers.ContainsKey("Content-Encoding"))
            throw new FormatException(I18n.Diagnostic("LocalSend expects a unique content length.", "a34be0fcef25"));
        long length=0;
        if(headers.TryGetValue("Content-Length",out var value) &&
            (!long.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out length) || length<0))
            throw new FormatException(I18n.Diagnostic("Invalid LocalSend content length.", "c2dc66c6dc56"));
        var target=request[1][LocalSendProtocol.Api.Length..].Split('?',2);
        var query=new Dictionary<string,string>(StringComparer.Ordinal);
        if(target.Length==2)
            foreach(string pair in target[1].Split('&',StringSplitOptions.RemoveEmptyEntries))
            {
                var fields=pair.Split('=',2);
                if(fields.Length!=2 || fields[0].Length>32 || !query.TryAdd(fields[0],Uri.UnescapeDataString(fields[1])))
                    throw new FormatException(I18n.Diagnostic("Invalid LocalSend session parameters.", "2f72698c9877"));
            }
        return new(request[0],target[0],query,length,headers.GetValueOrDefault("Expect")?.Equals("100-continue",StringComparison.OrdinalIgnoreCase)==true);
    }
    internal static async Task<JsonDocument> ReadBody(Stream stream,Request request,CancellationToken token)
    {
        if(request.Length is <1 or >LocalSendProtocol.JsonLimit)throw new FormatException(I18n.Diagnostic("Invalid LocalSend file list.", "9bf19fdd32df"));
        if(request.Continue)await stream.WriteAsync("HTTP/1.1 100 Continue\r\n\r\n"u8.ToArray(),token).ConfigureAwait(false);
        var bytes=new byte[(int)request.Length];await stream.ReadExactlyAsync(bytes,token).ConfigureAwait(false);
        return JsonDocument.Parse(bytes,new JsonDocumentOptions{MaxDepth=12});
    }
    private async Task Prepare(Stream stream,JsonElement json,ReceiveListener entry,CancellationToken token)
    {
        if(json.ValueKind!=JsonValueKind.Object || !json.TryGetProperty("info",out var info) || !LocalSendProtocol.Version2(LocalSendProtocol.String(info,"version")) ||
            !json.TryGetProperty("files",out var rows) || rows.ValueKind!=JsonValueKind.Object)
        {await Reply(stream,400,null,token).ConfigureAwait(false);return;}
        var files=new Dictionary<string,IncomingFile>(StringComparer.Ordinal);
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total=0;
        foreach(var row in rows.EnumerateObject())
        {
            var file=row.Value;
            if(files.Count>=32 || !LocalSendProtocol.Token(row.Name) || LocalSendProtocol.String(file,"id")!=row.Name ||
                file.ValueKind!=JsonValueKind.Object || !file.TryGetProperty("size",out var size) || size.ValueKind!=JsonValueKind.Number ||
                !size.TryGetInt64(out long length) || length<0 || length>maximum-total)
            {await Reply(stream,400,null,token).ConfigureAwait(false);return;}
            string name=LocalSendProtocol.RelativeName(LocalSendProtocol.String(file,"fileName"));
            string? hash=LocalSendProtocol.String(file,"sha256");
            if(hash!=null && (hash.Length!=64 || !hash.All(char.IsAsciiHexDigit)))
            {await Reply(stream,400,null,token).ConfigureAwait(false);return;}
            string type=TvLibrary.Title(LocalSendProtocol.String(file,"fileType"),100);
            string? message=null;
            if(rows.EnumerateObject().Count()==1 && type.StartsWith("text/",StringComparison.OrdinalIgnoreCase) &&
                LocalSendProtocol.String(file,"preview") is {} preview && length is >0 and <=LocalSendProtocol.MessageLimit &&
                Encoding.UTF8.GetByteCount(preview)==length && !preview.Contains('\0'))
            {
                if(hash!=null && !Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(preview))).Equals(hash,StringComparison.OrdinalIgnoreCase))
                {await Reply(stream,422,null,token).ConfigureAwait(false);return;}
                message=preview;
                name="Nachricht.txt";
            }
            if(!names.Add(name)){await Reply(stream,400,null,token).ConfigureAwait(false);return;}
            total+=length;
            if(!files.TryAdd(row.Name,new(new(row.Name,name,length,type,hash?.ToLowerInvariant(),message))))
            {await Reply(stream,400,null,token).ConfigureAwait(false);return;}
        }
        foreach(string name in names)
            for(int slash=name.IndexOf('/');slash>=0;slash=name.IndexOf('/',slash+1))
                if(names.Contains(name[..slash])){await Reply(stream,400,null,token).ConfigureAwait(false);return;}
        if(files.Count==0){await Reply(stream,204,null,token).ConfigureAwait(false);return;}
        string alias=TvLibrary.Title(LocalSendProtocol.String(info,"alias"),100);
        if(alias=="")alias="LocalSend device";
        string sessionId=Guid.NewGuid().ToString("N");
        var input=files.Values.Select(file=>file.File).ToArray();
        string revision=TvLibrary.Hash(JsonSerializer.Serialize(new{Id,Session=sessionId,Alias=alias,Files=input},Storage.Json));
        var origin=entry.Endpoint.ReceiveView;
        bool resumable=resumeEnabled&&LocalSendProtocol.SupportsResume(info)&&input.All(file=>file.ExpectedSha256!=null);
        var offer=new LocalSendIncoming(sessionId,revision,origin.Sender,alias,input,total);
        var current=new Transfer(offer,files,origin,resumable);
        bool admitted;
        lock(gate)
        {
            admitted=transfer==null && RoutePermitted(entry);
            if(admitted){transfer=current;routesUsed.Clear();UseRoute(origin);}
        }
        if(!admitted){current.Cancellation.Dispose();await Reply(stream,409,null,token).ConfigureAwait(false);return;}
        using var wait=CancellationTokenSource.CreateLinkedTokenSource(token,current.Cancellation.Token);
        wait.CancelAfter(TimeSpan.FromMinutes(2));
        try
        {
            string[] approval=await current.Decision.Task.WaitAsync(wait.Token).ConfigureAwait(false);
            if(input.Length==1 && input[0].Message is {} message && approval.Contains(input[0].Id,StringComparer.Ordinal))
            {
                lock(gate)
                {
                    if(!RoutePermitted(entry) || current.Closed || transfer!=current)throw new OperationCanceledException();
                    current.Preparing=false;
                    var item=current.Files[input[0].Id];
                    item.State="received";item.Bytes=item.File.Bytes;item.Verified=item.File.ExpectedSha256!=null;
                    lastMessage=message;received+=item.Bytes;completed++;
                    FinalizeTransfer(current,false,null);
                }
                await Reply(stream,204,null,token).ConfigureAwait(false);
                return;
            }
            Dictionary<string,string> accepted;
            lock(gate)
            {
                if(!RoutePermitted(entry)||current.Closed||transfer!=current)throw new OperationCanceledException();
                current.Preparing=false;
                current.LastUse=Environment.TickCount64;
                foreach(var item in current.Files.Values)
                {
                    if(approval.Contains(item.File.Id,StringComparer.Ordinal))
                    {
                        item.Token=Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));
                        item.State="accepted";
                    }
                    else item.State="rejected";
                }
                accepted=current.Files.Values.Where(item=>item.Token!=null).ToDictionary(item=>item.File.Id,item=>item.Token!,StringComparer.Ordinal);
            }
            if(accepted.Count==0)
            {
                await Reply(stream,403,null,wait.Token).ConfigureAwait(false);
                lock(gate)FinalizeTransfer(current,false,null);
            }
            else await Reply(stream,200,new LocalSendProtocol.Accepted(sessionId,accepted,
                resumable?LocalSendProtocol.ResumeVersion:null),wait.Token).ConfigureAwait(false);
        }
        catch(Exception error)when(error is IOException or OperationCanceledException or ObjectDisposedException)
        {
            Cancel(current);
            lock(gate)FinalizeTransfer(current,true,"File registration has ended.");
        }
    }
    private async Task Upload(Stream stream,Request request,ReceiveListener entry,CancellationToken token)
    {
        Transfer? current;IncomingFile? item=null;
        string? id=request.Query.GetValueOrDefault("fileId"),supplied=request.Query.GetValueOrDefault("token");
        lock(gate)
        {
            current=transfer;
            if(current is {Preparing:false,Closed:false,Resumable:false} && current.Origin==entry.Endpoint.ReceiveView &&
                current.Offer.Id==request.Query.GetValueOrDefault("sessionId") &&
                id!=null && current.Files.TryGetValue(id,out var found) && found.State=="accepted" &&
                found.Token!=null && supplied==found.Token && request.Length==found.File.Bytes && RoutePermitted(entry))
            {
                found.State="receiving";current.Active++;item=found;
            }
        }
        if(current==null || item==null){await Reply(stream,403,null,token).ConfigureAwait(false);return;}
        using var operation=CancellationTokenSource.CreateLinkedTokenSource(token,current.Cancellation.Token);
        operation.CancelAfter(TimeSpan.FromSeconds(30));
        string staging=Path.Combine(folder,".mtdl-localsend-"+Guid.NewGuid().ToString("N")+".part");
        bool owns=false,published=false,checksumMismatch=false;
        long written=0;
        try
        {
            if(LocalShareFiles.ValidateLocalOutputDirectory(folder)!=folder || !RoutePermitted(entry))throw new IOException(I18n.Diagnostic("Receiving folder has been changed.", "3bd53185b1d0"));
            if(request.Continue)await stream.WriteAsync("HTTP/1.1 100 Continue\r\n\r\n"u8.ToArray(),operation.Token).ConfigureAwait(false);
            using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long lastReport=0;
            await using(var output=new FileStream(staging,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,FileOptions.Asynchronous))
            {
                owns=true;
                byte[] buffer=new byte[65536];
                while(written<item.File.Bytes)
                {
                    if(!RoutePermitted(entry))throw new OperationCanceledException();
                    operation.CancelAfter(TimeSpan.FromSeconds(30));
                    int count=await stream.ReadAsync(buffer.AsMemory(0,(int)Math.Min(buffer.Length,item.File.Bytes-written)),operation.Token).ConfigureAwait(false);
                    if(count==0)throw new EndOfStreamException();
                    await output.WriteAsync(buffer.AsMemory(0,count),operation.Token).ConfigureAwait(false);
                    hash.AppendData(buffer,0,count);written+=count;
                    long now=Environment.TickCount64;
                    if(now-lastReport>=100 || written==item.File.Bytes)
                    {lock(gate)item.Bytes=written;lastReport=now;}
                }
                await output.FlushAsync(operation.Token).ConfigureAwait(false);
            }
            string actual=Convert.ToHexStringLower(hash.GetHashAndReset());
            if(item.File.ExpectedSha256!=null && !actual.Equals(item.File.ExpectedSha256,StringComparison.OrdinalIgnoreCase))
            {checksumMismatch=true;throw new IOException(I18n.Diagnostic("Checksum different.", "7a82003c9b93"));}
            operation.Token.ThrowIfCancellationRequested();
            if(!RoutePermitted(entry))throw new OperationCanceledException();
            var result=publish(staging,item.File,actual,item.File.ExpectedSha256!=null,operation.Token);
            published=true;owns=false;
            lock(gate)
            {
                item.Hash=actual;item.Verified=item.File.ExpectedSha256!=null;item.JobId=result.JobId;item.OutputName=result.Name;item.State=result.State;
                item.Bytes=item.File.Bytes;received+=item.Bytes;completed++;
            }
            await Reply(stream,200,null,operation.Token).ConfigureAwait(false);
        }
        catch(Exception error)when(error is not OutOfMemoryException)
        {
            if(!published)
            {
                lock(gate){item.Bytes=written;item.State=checksumMismatch?"checksum-mismatch":"interrupted";}
                try{await Reply(stream,checksumMismatch?422:error is OperationCanceledException?409:500,null,operation.Token).ConfigureAwait(false);}
                catch(Exception failure)when(failure is not OutOfMemoryException){}
            }
        }
        finally
        {
            if(owns)
            {
                try{File.Delete(staging);}
                catch(Exception error)when(error is IOException or UnauthorizedAccessException){}
            }
            lock(gate)
            {
                current.Active--;
                if(current.Active==0 && current.Files.Values.All(file=>file.State!="accepted" && file.State!="receiving"))
                    FinalizeTransfer(current,current.Closed,current.Closed?"Transfer ended.":null);
            }
        }
    }
    private void Cancel(Transfer current)
    {
        lock(gate)
        {
            if(transfer!=current || current.Closed)return;
            current.Closed=true;
            current.Decision.TrySetCanceled();
            foreach(var file in current.Files.Values.Where(file=>file.State is "accepted" or "pending"))file.State="not-received";
            current.Cancellation.Cancel();
            if(current.Active==0 && !current.Preparing)FinalizeTransfer(current,true,"Transfer ended.");
        }
    }
    // Called under the receiver gate. The durable history callback runs after
    // the session is detached, and never receives a PIN, token or file URL.
    private void FinalizeTransfer(Transfer current,bool cancelled,string? issue)
    {
        if(transfer!=current || current.Active!=0)return;
        transfer=null;
        var files=current.Files.Values.Select(item=>new LocalSendFileResult(item.File.Id,item.OutputName??item.File.Name,item.File.Bytes,item.Bytes,
            item.State is "pending" or "accepted" or "receiving"?"not-received":item.State,item.Hash,item.JobId,item.Verified)).ToArray();
        string outcome=files.All(file=>file.State=="received")?"finished":
            files.Any(file=>file.State is "received" or "saved-unindexed")?"partial":cancelled?"cancelled":"rejected";
        var route=activeRoute==null?null:new LocalSendRoute(activeRoute.Adapter,activeRoute.Sender,activeRoute.Port,activeRoute.AdapterId);
        var receipt=new LocalSendReceipt(current.Offer.Id,"receive",current.Offer.Sender,current.Started,DateTimeOffset.UtcNow,outcome,files,issue,route,routesUsed.ToArray());
        foreach(var item in current.Files.Values)DeleteResumeStaging(item);
        activeRoute=null;routesUsed.Clear();
        current.Cancellation.Dispose();
        try{saveHistory(receipt);}
        catch(Exception error)when(error is IOException or UnauthorizedAccessException){}
    }
    private void UseRoute(LocalSendReceiveRoute route)
    {
        activeRoute=route;
        var used=new LocalSendRoute(route.Adapter,route.Sender,route.Port,route.AdapterId);
        if(!routesUsed.Contains(used))routesUsed.Add(used);
    }
    internal static async Task Reply(Stream stream,int code,object? value,CancellationToken token)
    {
        byte[] body=value==null?[]:JsonSerializer.SerializeToUtf8Bytes(value,Storage.Json);
        string message=code switch{200=>"OK",204=>"No Content",400=>"Bad Request",401=>"Unauthorized",403=>"Forbidden",404=>"Not Found",
            405=>"Method Not Allowed",409=>"Conflict",422=>"Unprocessable Entity",_=>"Internal Server Error"};
        string header=FormattableString.Invariant($"HTTP/1.1 {code} {message}\r\nConnection: close\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nCache-Control: no-store\r\n\r\n");
        await stream.WriteAsync(Encoding.ASCII.GetBytes(header),token).ConfigureAwait(false);
        if(body.Length>0)await stream.WriteAsync(body,token).ConfigureAwait(false);
    }
    public ValueTask DisposeAsync()
    {
        lock(closeGate)return new(closing??=Close());
    }
    private async Task Close()
    {
        await lifetime.CancelAsync().ConfigureAwait(false);
        await loop.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        lock(gate)lastMessage=null;
        certificate.Dispose();lifetime.Dispose();
    }
}
