using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    private sealed record NearbyFile(string Id,string Path,string Name,long Length,long Modified,string Sample,string? Text=null);
    private sealed record NearbyReview(LocalSendReview View,LocalSendProtocol.Endpoint[] Endpoints,NearbyFile[] Files,string Profile);
    private CancellationTokenSource? localSendOperation;
    private TaskCompletionSource? localSendCompleted;
    private LocalSendStatus localSendStatus=new();

    public LocalSendStatus NearbyStatus()
    {
        TvLibrary.Require();
        lock(gate)return localSendStatus;
    }
    public LocalSendReceipt[] NearbyHistory()
    {
        TvLibrary.Require();
        lock(gate)return state.LocalSendHistory.OrderByDescending(receipt=>receipt.Finished).ToArray();
    }
    public static LocalSendReceipt[] SavedNearbyHistory()
    {
        TvLibrary.Require();
        return Storage.Read().LocalSendHistory.OrderByDescending(receipt=>receipt.Finished).ToArray();
    }
    public async Task<LocalSendPeerReview> ReviewNearbyPeer(LocalSendPeerRequest input,CancellationToken token)
    {
        TvLibrary.Require();
        RequireNetworkAction("https","fetch");
        if(offlineFixture)throw new IOException(I18n.Diagnostic("Home network transmission is off in offline mode.", "e6cad0655b83"));
        string profile=Storage.Root;
        using var operation=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        var review=await LocalSendProtocol.ReviewPeer(LocalSendProtocol.ReviewEndpoint(input),operation.Token).ConfigureAwait(false);
        TvLibrary.Require(profile);
        return review;
    }
    public async Task<LocalSendFoundPeer[]> DiscoverNearby(LocalSendDiscoveryRequest input,CancellationToken token)
    {
        TvLibrary.Require();
        RequireNetworkAction("https","fetch");
        if(offlineFixture)throw new IOException(I18n.Diagnostic("Home network transmission is off in offline mode.", "e6cad0655b83"));
        string profile=Storage.Root;
        using var operation=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        bool Allowed()=>!LocalUsers.Locked && Storage.Root==profile && AllowsNetworkAction("https","fetch") &&
            (!input.Announce || AllowsNetworkAction("https","offer"));
        return await LocalSendDiscovery.Find(input,Allowed,operation.Token).ConfigureAwait(false);
    }
    private static NearbyReview ReviewNearbySend(State state,LocalSendRequest input)
    {
        TvLibrary.Require();
        if(!NetworkPermits(state.Settings,"https","offer"))throw new IOException(I18n.Diagnostic("File sharing is locked in the network functions.", "fce49f6a3544"));
        var endpoint=LocalSendProtocol.ReviewEndpoint(new(input.Adapter,input.Receiver,input.Port,input.AdapterId));
        if(input.Alternatives is {Length:>3})throw new FormatException(I18n.Diagnostic("Select a maximum of four LocalSend connection paths.", "395bea8d8232"));
        var endpoints=new[]{endpoint}.Concat((input.Alternatives??[]).Select(route=>
            LocalSendProtocol.ReviewEndpoint(new(route.Adapter,route.Receiver,route.Port,route.AdapterId)))).ToArray();
        if(endpoints.GroupBy(route=>(route.Adapter,route.Receiver,route.Port)).Any(group=>group.Count()>1))
            throw new FormatException(I18n.Diagnostic("Select the same LocalSend connection path only once.", "52c1134a9530"));
        string fingerprint=LocalSendProtocol.Pin(input.Fingerprint);
        var ids=input.Items??[];
        var paths=input.Paths??[];
        var folders=input.Folders??[];
        if(input.Text!=null && (ids.Length+paths.Length+folders.Length!=0 || string.IsNullOrWhiteSpace(input.Text) ||
            Encoding.UTF8.GetByteCount(input.Text)>LocalSendProtocol.MessageLimit || input.Text.Contains('\0')))
            throw new FormatException(I18n.Diagnostic("Enter a single text message with a maximum of 16 KiB.", "dcf619901eee"));
        if(input.Text==null && (ids.Length+paths.Length+folders.Length is <1 or >32) || ids.Distinct(StringComparer.Ordinal).Count()!=ids.Length ||
            paths.Concat(folders).Any(path=>string.IsNullOrWhiteSpace(path)) || ids.Any(id=>string.IsNullOrWhiteSpace(id) || id.Length>192))
            throw new FormatException(I18n.Diagnostic("Select one to 32 different files.", "90556b766b6f"));
        string profile=Storage.Root;
        var catalog=TheaterCatalog.Snapshot();
        var candidates=new List<(string Id,string Path,string? Name)>();
        foreach(string id in ids)
        {
            var item=state.Jobs.FirstOrDefault(job=>job.Id==id && job.Status=="Finished")??
                (catalog.Files.TryGetValue(id,out var local)?TheaterCatalog.Link(local):null);
            if(item==null || item.Status!="Finished" || string.IsNullOrWhiteSpace(item.File))
                throw new FormatException(I18n.Diagnostic("At least one selected file is not stored.", "842550bcf7f7"));
            candidates.Add((id,item.File,null));
        }
        foreach(string path in paths)
        {
            string full=LocalShareFiles.ValidatePath(path);
            candidates.Add(("path-"+TvLibrary.Hash(full.ToUpperInvariant()),full,null));
        }
        foreach(string folder in folders)
            foreach(var member in LocalSendProtocol.FolderFiles(folder))
            {
                if(candidates.Count>=32)throw new FormatException(I18n.Diagnostic("Up to 32 files are allowed for each transfer.", "b253dd40d038"));
                candidates.Add(("path-"+TvLibrary.Hash(member.Path.ToUpperInvariant()),member.Path,member.Name));
            }
        if(input.Text==null && candidates.Count==0)throw new FormatException(I18n.Diagnostic("The selected folders do not contain any files.", "d7486c6a04cc"));
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files=new List<NearbyFile>();
        if(input.Text!=null)
        {
            byte[] bytes=Encoding.UTF8.GetBytes(input.Text);
            files.Add(new("message","","Nachricht.txt",bytes.Length,0,Convert.ToHexStringLower(SHA256.HashData(bytes)),input.Text));
        }
        foreach(var item in candidates)
        {
            using var stream=LocalShareFiles.Open(item.Path,true);
            if(!seen.Add(stream.Name))throw new FormatException(I18n.Diagnostic("A selected file is duplicate.", "b43a81ad5dd0"));
            string name=item.Name??LocalSendProtocol.FileName(Path.GetFileName(stream.Name));
            if(!names.Add(name))throw new FormatException(I18n.Diagnostic("Two files have the same relative target name.", "0910355e33fc"));
            files.Add(new(item.Id,stream.Name,name,stream.Length,
                File.GetLastWriteTimeUtc(stream.Name).Ticks,LocalShareFiles.SampleSha256(stream)));
        }
        foreach(string name in names)
            for(int slash=name.IndexOf('/');slash>=0;slash=name.IndexOf('/',slash+1))
                if(names.Contains(name[..slash]))throw new FormatException("A target name is used simultaneously as a file and folder.");
        files.Sort((left,right)=>StringComparer.Ordinal.Compare(left.Name,right.Name));
        long total=files.Aggregate(0L,(sum,item)=>checked(sum+item.Length));
        var routes=endpoints.Select(route=>route.View).ToArray();
        string revision=TvLibrary.Hash(JsonSerializer.Serialize(new{Profile=profile,Routes=routes,Fingerprint=fingerprint,Files=files,input.PinFile,input.Resume},Storage.Json));
        return new(new(revision,endpoint.Receiver.ToString(),endpoint.Port,fingerprint,
            files.Select(file=>new LocalSendFile(file.Id,file.Name,file.Length)).ToArray(),total,routes,input.Resume),endpoints,files.ToArray(),profile);
    }
    public LocalSendReview PreviewNearbySend(LocalSendRequest input)
    {
        lock(gate)return ReviewNearbySend(state,input).View;
    }
    public static LocalSendReview SavedNearbySend(LocalSendRequest input)=>ReviewNearbySend(Storage.Read(),input).View;
    public Task<LocalSendReceipt> SendNearby(LocalSendRequest request,CancellationToken token)=>SendNearby(request,null,token);
    internal async Task<LocalSendReceipt> SendNearby(LocalSendRequest request,string? enteredPin,CancellationToken token)
    {
        if(offlineFixture)throw new IOException(I18n.Diagnostic("Home network transmission is off in offline mode.", "e6cad0655b83"));
        RequireNetworkAction("https","offer");
        NearbyReview reviewed;
        CancellationTokenSource operation;
        TaskCompletionSource completed;
        string id=Guid.NewGuid().ToString("N");
        DateTimeOffset startedAt=DateTimeOffset.UtcNow;
        lock(gate)
        {
            TvLibrary.Require();
            reviewed=ReviewNearbySend(state,request);
            if(!request.Confirm || request.Revision!=reviewed.View.Revision)
                throw new FormatException(I18n.Diagnostic("Re-check and confirm the home network transmission.", "a9ac71b9d494"));
            if(localSendOperation!=null)throw new IOException(I18n.Diagnostic("A LocalSend transmission is already running.", "db09bd08eb1a"));
            operation=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
            operation.CancelAfter(TimeSpan.FromHours(4));
            localSendOperation=operation;
            localSendCompleted=completed=new(TaskCreationOptions.RunContinuationsAsynchronously);
            localSendStatus=new(id,"checking",TotalBytes:reviewed.View.TotalBytes,Total:reviewed.Files.Length);
        }
        string? pin=enteredPin;
        var opened=new List<(NearbyFile File,Stream Stream,string WireId,string Hash)>();
        var results=reviewed.Files.ToDictionary(file=>file.Id,file=>new LocalSendFileResult(file.Id,file.Name,file.Length,0,"pending"),
            StringComparer.Ordinal);
        string peer=reviewed.Endpoints[0].Receiver.ToString(),outcome="failed";
        string? issue=null;
        LocalSendProtocol.Accepted? accepted=null;
        System.Security.Cryptography.X509Certificates.X509Certificate2? own=null;
        HttpClient? client=null;
        LocalSendProtocol.Endpoint? activeRoute=null;
        int routeIndex=-1,routeChanges=0;
        bool resumePeer=false;
        var routesUsed=new List<LocalSendRoute>();
        bool RouteStillAllowed()=>!LocalUsers.Locked && Storage.Root==reviewed.Profile && AllowsNetworkAction("https","offer");
        bool Allowed()=>!operation.IsCancellationRequested && RouteStillAllowed();
        void Check()
        {
            operation.Token.ThrowIfCancellationRequested();
            if(!Allowed())throw new OperationCanceledException(I18n.Diagnostic("Home network release is no longer allowed.", "b91d6fb5b2c1"));
        }
        void Report(string stage,string? name=null,long? count=null,int? finished=null)
        {
            lock(gate)
            {
                if(localSendOperation!=operation)return;
                localSendStatus=localSendStatus with{State=stage,Name=name,Bytes=count??localSendStatus.Bytes,
                    Finished=finished??localSendStatus.Finished};
            }
        }
        async Task<bool> SelectRoute(bool reconnecting,CancellationToken ct)
        {
            int start=reconnecting?(routeIndex+1)%reviewed.Endpoints.Length:0;
            for(int attempt=0;attempt<reviewed.Endpoints.Length;attempt++)
            {
                ct.ThrowIfCancellationRequested();Check();
                int index=(start+attempt)%reviewed.Endpoints.Length;
                Report(reconnecting?"reconnecting":"checking-route");
                HttpClient? candidate=null;
                try
                {
                    var bound=reviewed.Endpoints[index].Bind();
                    candidate=LocalSendProtocol.Client(bound,reviewed.View.Fingerprint,own!);
                    bool capability=false;
                    if(reconnecting||reviewed.Endpoints.Length>1||request.Resume&&request.Text==null)
                    {
                        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(8));
                        try{capability=await LocalSendProtocol.CheckPeer(candidate,timeout.Token).ConfigureAwait(false);}
                        catch(Exception error)when(!reconnecting&&reviewed.Endpoints.Length==1&&!ct.IsCancellationRequested&&Allowed()&&
                            error is HttpRequestException or IOException or OperationCanceledException or System.Net.Sockets.SocketException)
                        {
                            // Preserve the normal v2 upload for single-route
                            // peers that do not expose the optional capability.
                        }
                    }
                    if(reconnecting&&!capability)continue;
                    if(activeRoute!=null&&activeRoute.View!=bound.View)routeChanges++;
                    client?.Dispose();client=candidate;candidate=null;
                    reviewed.Endpoints[index]=bound;
                    activeRoute=bound;routeIndex=index;resumePeer=capability;peer=bound.Receiver.ToString();
                    if(!routesUsed.Contains(bound.View))routesUsed.Add(bound.View);
                    lock(gate)if(localSendOperation==operation)localSendStatus=localSendStatus with{Route=bound.View,RouteChanges=routeChanges};
                    return true;
                }
                catch(Exception error)when(!ct.IsCancellationRequested&&Allowed()&&
                    (reconnecting||reviewed.Endpoints.Length>1)&&error is HttpRequestException or IOException or FormatException or OperationCanceledException or System.Net.Sockets.SocketException){}
                finally{candidate?.Dispose();}
            }
            return false;
        }
        HttpClient CurrentResumeClient()
        {
            if(client==null||activeRoute?.Link?.Available()!=true)
                throw new HttpRequestException(I18n.Diagnostic("The previous LocalSend connection path is not available.", "64ca3ce3bc75"));
            return client;
        }
        try
        {
            if(request.PinFile!=null)
            {
                if(pin!=null)throw new FormatException(I18n.Diagnostic("Use only one PIN input.", "4047923ca4ef"));
                using var file=LocalShareFiles.Open(request.PinFile);
                if(file.Length is <1 or >64)throw new FormatException(I18n.Diagnostic("The PIN file must contain only the LocalSend PIN.", "37d5b3d2d829"));
                using var reader=new StreamReader(file);
                pin=(await reader.ReadToEndAsync(operation.Token).ConfigureAwait(false)).Trim();
            }
            if(pin is {Length:>0} && (pin.Length>16 || !pin.All(char.IsAsciiDigit)))
                throw new FormatException(I18n.Diagnostic("Specify a valid LocalSend PIN.", "3b6a3daa8f5c"));
            foreach(var item in reviewed.Files)
            {
                Check();Report("checking",item.Name);
                if(item.Text!=null)
                {
                    opened.Add((item,new MemoryStream(Encoding.UTF8.GetBytes(item.Text),writable:false),Guid.NewGuid().ToString("N"),item.Sample));
                    continue;
                }
                var file=LocalShareFiles.Open(item.Path,true);
                bool retained=false;
                try
                {
                    if(file.Length!=item.Length || File.GetLastWriteTimeUtc(file.Name).Ticks!=item.Modified ||
                        LocalShareFiles.SampleSha256(file)!=item.Sample)throw new IOException(I18n.Diagnostic("A checked file has been changed.", "3350b3242692"));
                    string hash=Convert.ToHexStringLower(await SHA256.HashDataAsync(file,operation.Token).ConfigureAwait(false));
                    file.Position=0;opened.Add((item,file,Guid.NewGuid().ToString("N"),hash));retained=true;
                    results[item.Id]=results[item.Id] with{Sha256=hash};
                }
                finally{if(!retained)file.Dispose();}
            }
            Check();
            // Reuse the sender certificate across every reviewed path. An
            // alternate path must prove the same pinned receiver identity.
            own=LocalSendProtocol.Certificate(reviewed.Endpoints.Select(route=>route.Adapter));
            if(!await SelectRoute(false,operation.Token).ConfigureAwait(false)||client==null||activeRoute==null)
                throw new IOException(I18n.Diagnostic("None of the confirmed LocalSend paths can be reached with the selected certificate.", "67fa543aba04"));
            Check();
            activeRoute.Link!.RequireAvailable();
            bool offerResume=request.Resume&&resumePeer&&request.Text==null;
            var metadata=new LocalSendProtocol.Prepare(LocalSendProtocol.Identity(own,activeRoute.Port,offerResume),
                opened.ToDictionary(item=>item.WireId,item=>new LocalSendProtocol.FileInfo(item.WireId,item.File.Name,item.File.Length,
                    LocalSendProtocol.FileType(item.File.Name),item.Hash,item.File.Text),StringComparer.Ordinal));
            Report("awaiting-receiver");
            using(var wait=CancellationTokenSource.CreateLinkedTokenSource(operation.Token))
            {
                wait.CancelAfter(TimeSpan.FromMinutes(2));
                using var body=LocalSendProtocol.Json(metadata);
                string address=pin is {Length:>0}?LocalSendProtocol.Query("prepare-upload",("pin",pin)):
                    LocalSendProtocol.Api+"prepare-upload";
                using var prepare=new HttpRequestMessage(HttpMethod.Post,address){Content=body};
                using var reply=await client.SendAsync(prepare,HttpCompletionOption.ResponseHeadersRead,wait.Token).ConfigureAwait(false);
                if(reply.StatusCode==HttpStatusCode.NoContent)
                {
                    outcome=request.Text==null?"no-transfer":"finished";
                    foreach(var item in opened)
                        results[item.File.Id]=results[item.File.Id] with{State=item.File.Text==null?"not-requested":"sent",
                            SentBytes=item.File.Text==null?0:item.File.Length};
                }
                else
                {
                    if(reply.StatusCode==HttpStatusCode.Unauthorized)throw new FormatException(I18n.Diagnostic("LocalSend requires a valid PIN.", "fa0465597f90"));
                    if(reply.StatusCode==HttpStatusCode.Forbidden)throw new IOException(I18n.Diagnostic("The recipient has rejected the files.", "1a15ca109335"));
                    if(reply.StatusCode==HttpStatusCode.Conflict)throw new IOException(I18n.Diagnostic("The receiver is occupied by another transmission.", "06512b3210b3"));
                    if(!reply.IsSuccessStatusCode)throw new IOException((I18n.Diagnostic("The recipient reports HTTP", "6bcc48928bf1") + " ")+(int)reply.StatusCode+".");
                    using var json=await LocalSendProtocol.ReadJson(reply.Content,wait.Token).ConfigureAwait(false);
                    accepted=LocalSendProtocol.ParseAccepted(json.RootElement,opened.Select(item=>item.WireId).ToHashSet(StringComparer.Ordinal));
                }
            }
            if(accepted!=null)
            {
                if(accepted.MtdlResume!=null&&!offerResume)throw new IOException(I18n.Diagnostic("The recipient has confirmed an unoffered mode of transmission.", "683e5e95bab0"));
                LocalSendResumeSender? resumable=accepted.MtdlResume==LocalSendProtocol.ResumeVersion?
                    new(accepted.SessionId,CurrentResumeClient,ct=>SelectRoute(true,ct),Allowed):null;
                long totalSent=0;int finished=0;
                foreach(var item in opened)
                {
                    Check();
                    if(!accepted.Files.TryGetValue(item.WireId,out var fileToken))
                    {
                        results[item.File.Id]=results[item.File.Id] with{State="rejected"};
                        continue;
                    }
                    long fileSent=0;
                    long lastProgress=0;
                    results[item.File.Id]=results[item.File.Id] with{State="sending"};
                    Report("sending",item.File.Name,totalSent,finished);
                    void Progress(long count)
                    {
                        fileSent=count;
                        long now=Environment.TickCount64;
                        if(count==item.File.Length || now-lastProgress>=100)
                        {
                            lastProgress=now;Report("sending",item.File.Name,totalSent+count,finished);
                        }
                    }
                    try
                    {
                        if(resumable!=null)
                            await resumable.Send(item.Stream,item.File.Length,item.Hash,item.WireId,fileToken,Progress,operation.Token).ConfigureAwait(false);
                        else
                        {
                            activeRoute!.Link!.RequireAvailable();
                            string address=LocalSendProtocol.Query("upload",("sessionId",accepted.SessionId),("fileId",item.WireId),("token",fileToken));
                            using var payload=new NearbyContent(item.Stream,item.File.Length,()=>Allowed()&&activeRoute?.Link?.Available()==true,Progress);
                            payload.Headers.ContentType=new MediaTypeHeaderValue(item.File.Text==null?"application/octet-stream":"text/plain");
                            using var upload=new HttpRequestMessage(HttpMethod.Post,address){Content=payload};
                            using var response=await client!.SendAsync(upload,HttpCompletionOption.ResponseHeadersRead,operation.Token).ConfigureAwait(false);
                            if(response.StatusCode==HttpStatusCode.UnprocessableEntity)throw new IOException(I18n.Diagnostic("The recipient reports a different checksum.", "537af78a4401"));
                            if(!response.IsSuccessStatusCode)throw new IOException(I18n.Diagnostic("The recipient did not confirm the complete file.", "9935644b6d78"));
                        }
                        if(fileSent!=item.File.Length)
                            throw new IOException(I18n.Diagnostic("The recipient did not confirm the complete file.", "9935644b6d78"));
                        results[item.File.Id]=results[item.File.Id] with{SentBytes=fileSent,State="sent",HashVerified=resumable!=null?true:null};
                        totalSent+=fileSent;finished++;
                        Report("sending",item.File.Name,totalSent,finished);
                    }
                    catch
                    {
                        results[item.File.Id]=results[item.File.Id] with{SentBytes=fileSent,State="interrupted"};
                        throw;
                    }
                }
                outcome=results.Values.All(file=>file.State=="sent")?"finished":
                    results.Values.Any(file=>file.State=="sent")?"partial":"rejected";
                if(resumable!=null)await resumable.Finish(operation.Token).ConfigureAwait(false);
            }
        }
        catch(OperationCanceledException)
        {
            outcome=operation.IsCancellationRequested||!Allowed()?"cancelled":"failed";
            issue=outcome=="cancelled"?"The transmission was terminated.":"The recipient did not respond in time.";
        }
        catch(Exception error) when(error is not OutOfMemoryException)
        {
            issue=error is IOException or FormatException or InvalidDataException?TvLibrary.Title(error.Message,220):
                "The confirmed LocalSend connection or file could not be used.";
            if(issue=="")issue="The LocalSend broadcast was interrupted.";
        }
        finally
        {
            if(client!=null && accepted!=null && outcome is not ("finished" or "partial" or "rejected"))
            {
                try
                {
                    if(RouteStillAllowed()&&activeRoute?.Link?.Available()==true)
                    {
                        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(3));
                        using var cancel=new HttpRequestMessage(HttpMethod.Post,LocalSendProtocol.Query("cancel",("sessionId",accepted.SessionId)));
                        using var response=await client.SendAsync(cancel,HttpCompletionOption.ResponseHeadersRead,stop.Token).ConfigureAwait(false);
                    }
                }
                catch(Exception error) when(error is not OutOfMemoryException){}
            }
            foreach(var item in opened)item.Stream.Dispose();
            client?.Dispose();own?.Dispose();
        }
        foreach(string key in results.Keys.ToArray())
            if(results[key].State is "pending" or "sending")results[key]=results[key] with{State="not-sent"};
        if(results.Values.Any(file=>file.State=="sent") && outcome=="failed")outcome="partial";
        var receipt=new LocalSendReceipt(id,"send",peer,startedAt,DateTimeOffset.UtcNow,outcome,results.Values.ToArray(),issue,activeRoute?.View,routesUsed.ToArray());
        try
        {
            lock(gate)
            {
                if(localSendOperation==operation)
                {
                    localSendOperation=null;localSendCompleted=null;
                    localSendStatus=new(id,outcome,Bytes:receipt.Files.Sum(item=>item.SentBytes),TotalBytes:reviewed.View.TotalBytes,
                        Finished:receipt.Files.Count(item=>item.State=="sent"),Total:receipt.Files.Length,Route:receipt.Route,RouteChanges:routeChanges);
                    if(!LocalUsers.Locked && Storage.Root==reviewed.Profile)
                        _=TrySaveBoundedHistory(state.LocalSendHistory,receipt,128,value=>state.LocalSendHistory=value);
                }
            }
        }
        finally{operation.Dispose();completed.TrySetResult();}
        return receipt;
    }
    public bool StopNearbySend(string id,bool confirm)
    {
        if(!confirm)throw new FormatException(I18n.Diagnostic("Confirm the termination of the transmission.", "5af2532dcdf0"));
        CancellationTokenSource? operation;
        lock(gate)
        {
            if(localSendStatus.Id!=id || localSendOperation==null)return false;
            operation=localSendOperation;
        }
        try{operation.Cancel();return true;}
        catch(ObjectDisposedException){return false;}
    }
    public bool StopNearbySend(LocalSendStop request)=>StopNearbySend(request.Id,request.Confirm);
    private async Task FinishNearbySend()
    {
        Task? finished;
        lock(gate)finished=localSendCompleted?.Task;
        if(finished!=null)await finished.ConfigureAwait(false);
    }
    private sealed class NearbyContent(Stream input,long size,Func<bool> allowed,Action<long> progress):HttpContent
    {
        protected override bool TryComputeLength(out long length){length=size;return true;}
        protected override Task SerializeToStreamAsync(Stream destination,TransportContext? context)=>
            SerializeToStreamAsync(destination,context,CancellationToken.None);
        protected override async Task SerializeToStreamAsync(Stream destination,TransportContext? context,CancellationToken token)
        {
            byte[] buffer=new byte[65536];long sent=0;
            while(sent<size)
            {
                if(!allowed())throw new OperationCanceledException(I18n.Diagnostic("Home network release has been terminated.", "bd930876c851"));
                int count=await input.ReadAsync(buffer.AsMemory(0,(int)Math.Min(buffer.Length,size-sent)),token).ConfigureAwait(false);
                if(count==0)throw new EndOfStreamException(I18n.Diagnostic("The local file was terminated prematurely.", "c887808f6860"));
                await destination.WriteAsync(buffer.AsMemory(0,count),token).ConfigureAwait(false);
                sent+=count;progress(sent);
            }
        }
    }
}
