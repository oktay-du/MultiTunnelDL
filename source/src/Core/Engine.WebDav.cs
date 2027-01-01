using System.Net;

namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    private sealed record WebDavServerDraft(WebDavServerReview View,LocalLink Link,IPAddress Peer,string? Directory,WebDavLocalEntry[] Entries,string Profile);
    private sealed record WebDavRemoteDraft(WebDavFileReview View,WebDavProfile Service,LocalLink Link,IPAddress Peer,string? Directory,
        WindowsShareSelection? Source,string Profile);
    private sealed class WebDavOperation(string id,CancellationTokenSource stop)
    {
        internal readonly string Id=id;
        internal readonly CancellationTokenSource Stop=stop;
        internal Task? Work;
    }
    private readonly SemaphoreSlim webDavActions=new(1,1);
    private WebDavServer? webDavServer;
    private WebDavServerStatus webDavLast=new();
    private WebDavOperation? webDavOperation;
    private WebDavFileStatus webDavFileStatus=new();
    private static string WeakWebDavTag(string value)=>"W/\""+BroadcastRevision(value)+"\"";
    private static WebDavServerDraft ReviewWebDavServer(State state,WebDavServerRequest request)
    {
        TvLibrary.Require();
        if(!NetworkPermits(state.Settings,"https","offer") || request.ReceiveDirectory!=null && !NetworkPermits(state.Settings,"https","fetch"))
            throw new IOException(I18n.Diagnostic("WebDAV shares are locked in the network functions.", "a52c4f491cf9"));
        var link=LocalLink.Select(request.Adapter,request.AdapterId);var peer=link.Peer(request.Peer);
        if(request.Discovery&&!link.View.Multicast)throw new IOException(I18n.Diagnostic("The selected adapter does not support mDNS release visibility.", "46b01e51d48b"));
        if(request.Port is <0 or >65535 || request.Minutes is <1 or >120 || request.MaximumBytes is <1 or >1099511627776)
            throw new FormatException(I18n.Diagnostic("Check WebDAV port, duration and reception limit.", "4745476f5470"));
        string profile=Storage.Root;
        string? directory=string.IsNullOrWhiteSpace(request.ReceiveDirectory)?null:LocalShareFiles.ValidateLocalOutputDirectory(request.ReceiveDirectory);
        if(directory!=null && !Directory.Exists(directory))throw new IOException(I18n.Diagnostic("WebDAV receiving folder is not available.", "c3644a35dd6f"));
        if(request.ExtendedWrites&&directory==null)throw new FormatException(I18n.Diagnostic("The advanced WebDAV write area requires a receiving folder.", "fd30d165155f"));
        int count=(request.Items?.Length??0)+(request.Paths?.Length??0)+(request.Folders?.Length??0);
        if(count>32 || count==0 && directory==null)throw new FormatException(I18n.Diagnostic("Select up to 32 files or folders or a receiving folder.", "a65ce010ceea"));
        var entries=new Dictionary<string,WebDavLocalEntry>(StringComparer.OrdinalIgnoreCase)
        {
            [""]=new("",null,true,0,0,null,WeakWebDavTag("root"))
        };
        if(directory!=null)entries.Add("incoming",new("incoming",null,true,0,0,null,WeakWebDavTag("incoming")));
        void Add(WebDavLocalEntry entry)
        {
            if(entries.Count>=1025 || !entries.TryAdd(entry.Name,entry))
                throw new FormatException(I18n.Diagnostic("Duplicate WebDAV resource or more than 1024 entries.", "05e5ff564f59"));
        }
        WebDavLocalEntry FileEntry(string path,string name,long bytes,long modified,string sample)=>
            new(name,path,false,bytes,modified,sample,WeakWebDavTag(name+"|"+bytes+"|"+modified+"|"+sample));
        if((request.Items?.Length??0)+(request.Paths?.Length??0)>0)
        {
            var selected=ReviewWindowsShare(state,new(request.Items,request.Paths)).Files;
            foreach(var file in selected)Add(FileEntry(file.Path,LocalSendProtocol.FileName(Path.GetFileName(file.Path)),file.Bytes,file.Modified,file.Sample));
        }
        foreach(string folder in request.Folders??[])
        {
            foreach(var member in LocalSendProtocol.FolderMembers(folder))
            {
                if(member.Directory)Add(new(member.Name,null,true,0,Directory.GetLastWriteTimeUtc(member.Path).Ticks,null,WeakWebDavTag(member.Name)));
                else
                {
                    using var file=LocalShareFiles.Open(member.Path);
                    Add(FileEntry(file.Name,member.Name,file.Length,File.GetLastWriteTimeUtc(file.Name).Ticks,LocalShareFiles.SampleSha256(file)));
                }
            }
        }
        var ordered=entries.Values.OrderBy(item=>item.Name,StringComparer.OrdinalIgnoreCase).ToArray();
        string revision=BroadcastRevision(new{Profile=profile,Link=link.View,Peer=peer.ToString(),Directory=directory,Entries=ordered,
            request.Port,request.Minutes,request.MaximumBytes,request.Discovery,request.ExtendedWrites});
        return new(new(revision,link.View.Address,link.View.Id,peer.ToString(),ordered.Select(item=>item.View).ToArray(),
            request.Port,request.Minutes,directory!=null,request.MaximumBytes,request.Discovery,request.ExtendedWrites),link,peer,directory,ordered,profile);
    }
    public static WebDavServerReview SavedWebDavServerReview(WebDavServerRequest request)=>ReviewWebDavServer(Storage.Read(),request).View;
    public WebDavServerReview PreviewWebDavServer(WebDavServerRequest request){lock(gate)return ReviewWebDavServer(state,request).View;}
    public WebDavServerStatus WebDavCurrent()
    {TvLibrary.Require();WebDavServer? server;WebDavServerStatus last;lock(gate){server=webDavServer;last=webDavLast;}return server?.View()??last;}
    public WebDavCredentials WebDavAccess(WebDavServerAccess request)
    {
        TvLibrary.Require();WebDavServer? server;lock(gate)server=webDavServer;
        return server?.Access(request)??throw new IOException(I18n.Diagnostic("WebDAV sharing is not active.", "cdfe4e329420"));
    }
    public WebDavReceipt[] WebDavHistory(){TvLibrary.Require();lock(gate)return state.WebDavHistory.OrderByDescending(item=>item.Finished).ToArray();}
    public static WebDavReceipt[] SavedWebDavHistory(){TvLibrary.Require();return Storage.Read().WebDavHistory.OrderByDescending(item=>item.Finished).ToArray();}
    private void KeepWebDavReceipt(string profile,WebDavReceipt receipt)
    {
        lock(gate)if(!LocalUsers.Locked && Storage.Root==profile)
            _=TrySaveBoundedHistory(state.WebDavHistory,receipt,256,value=>state.WebDavHistory=value);
    }
    public async Task<WebDavServerStatus> StartWebDavServer(WebDavServerRequest request,CancellationToken token)
    {
        if(offlineFixture)throw new IOException(I18n.Diagnostic("WebDAV is turned off in offline mode.", "a1696eb2a524"));
        await webDavActions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            WebDavServerDraft draft;WebDavServer? previous;
            lock(gate)
            {
                draft=ReviewWebDavServer(state,request);
                if(!request.Confirm || request.Revision!=draft.View.Revision)throw new FormatException(I18n.Diagnostic("Confirm the exact WebDAV release.", "39269150e251"));
                if(webDavServer?.Active==true)throw new IOException(I18n.Diagnostic("A WebDAV release is already active.", "3d22ac196336"));
                previous=webDavServer;webDavServer=null;
            }
            if(previous!=null)await previous.DisposeAsync().ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            bool Allowed()=>!LocalUsers.Locked && Storage.Root==draft.Profile && !lifetime.IsCancellationRequested &&
                AllowsNetworkAction("https","offer") && (draft.Directory==null || AllowsNetworkAction("https","fetch"));
            var server=new WebDavServer(draft.View,draft.Link,draft.Peer,draft.Directory,draft.Entries,Allowed,
                (staging,file,hash,ct)=>PublishPrivateReceivedFile(draft.Profile,draft.Directory!,staging,file,hash,null,"webdav","WebDAV",ct,!draft.View.ExtendedWrites),
                receipt=>KeepWebDavReceipt(draft.Profile,receipt),lifetime.Token,
                (destination,files,ct)=>RegisterReceivedFolder(draft.Profile,destination,files,"webdav","WebDAV release",ct));
            try
            {
                lock(gate)
                {
                    TvLibrary.Require(draft.Profile);
                    if(!Allowed() || token.IsCancellationRequested)throw new IOException(I18n.Diagnostic("WebDAV release has been revoked.", "a9e869304797"));
                    webDavServer=server;
                }
                return server.View();
            }
            catch{await server.DisposeAsync().ConfigureAwait(false);throw;}
        }
        finally{webDavActions.Release();}
    }
    public bool ApproveWebDav(WebDavApproval request)
    {TvLibrary.Require();WebDavServer? server;lock(gate)server=webDavServer;return server?.Approve(request)??false;}
    public Task<LocalSendFileResult> PublishWebDav(WebDavPublish request,CancellationToken token)
    {
        TvLibrary.Require();WebDavServer? server;lock(gate)server=webDavServer;
        return server?.Publish(request,token)??throw new IOException(I18n.Diagnostic("WebDAV sharing is not active.", "cdfe4e329420"));
    }
    public WebDavStagedTree[] WebDavStagedTrees()
    {
        TvLibrary.Require();WebDavServer? server;lock(gate)server=webDavServer;
        return server?.StagedTrees()??[];
    }
    public Task<StagedFolderResult> PublishWebDavTree(WebDavPublishTree request,CancellationToken token)
    {
        TvLibrary.Require();WebDavServer? server;lock(gate)server=webDavServer;
        return server?.PublishTree(request,token)??throw new IOException(I18n.Diagnostic("WebDAV sharing is not active.", "cdfe4e329420"));
    }
    public async Task<bool> StopWebDavServer(WebDavStop request,CancellationToken token)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("End WebDAV release confirm.", "2bf9b25a669b"));
        await webDavActions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            WebDavServer? server;lock(gate){server=webDavServer;if(server?.Id!=request.Id)return false;webDavServer=null;}
            await server!.DisposeAsync().ConfigureAwait(false);lock(gate)webDavLast=server.View();return true;
        }
        finally{webDavActions.Release();}
    }
    public WebDavProfileView[] WebDavProfiles(){TvLibrary.Require();lock(gate)return state.WebDavProfiles.Select(item=>item.View).ToArray();}
    public static WebDavProfileView[] SavedWebDavProfiles(){TvLibrary.Require();return Storage.Read().WebDavProfiles.Select(item=>item.View).ToArray();}
    public async Task<WebDavPeerCertificate> ProbeWebDav(WebDavPeerRequest request,CancellationToken token)
    {
        TvLibrary.Require();
        if(offlineFixture || !request.Confirm || request.Port is <1 or >65535)throw new FormatException(I18n.Diagnostic("Confirm the WebDAV certificate retrieval.", "f358c718e834"));
        RequireNetworkAction("https","fetch");string profile=Storage.Root;
        var link=LocalLink.Select(request.Adapter,request.AdapterId);var peer=link.Peer(request.Peer);
        using var owner=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        return await WebDavClient.Probe(link,peer,request.Port,()=>!LocalUsers.Locked && Storage.Root==profile &&
            AllowsNetworkAction("https","fetch"),owner.Token).ConfigureAwait(false);
    }
    public WebDavProfileView SaveWebDavProfile(WebDavProfileRequest request)
    {
        TvLibrary.Require();
        if(!request.Confirm || request.Port is <1 or >65535 || request.User.Length>256 || request.User.Contains(':') ||
            request.User.Any(char.IsControl) || request.Password?.Length>4096 || request.Password?.Any(char.IsControl)==true)
            throw new FormatException(I18n.Diagnostic("Check WebDAV profile and access data.", "718d5675cdd1"));
        var link=LocalLink.Select(request.Adapter,request.AdapterId);var peer=link.Peer(request.Peer);
        string pin=LocalSendProtocol.Pin(request.Fingerprint),root=WebDavProtocol.Href(WebDavProtocol.PathName(request.Root),true);
        string name=AirDropProtocol.DisplayName(request.Name,80);
        lock(gate)
        {
            var old=state.WebDavProfiles;var previous=request.Id==null?null:old.FirstOrDefault(item=>item.Id==request.Id);
            if(request.Id!=null && previous==null || previous==null && old.Count>=64)throw new FormatException(I18n.Diagnostic("WebDAV profile is not available or the list is full.", "48c4bcef29dc"));
            string password=request.Password??(previous!=null && previous.Peer==peer.ToString() && previous.Port==request.Port &&
                previous.Fingerprint==pin && previous.User==request.User?previous.Secret:"");
            var updated=new WebDavProfile(previous?.Id??Guid.NewGuid().ToString("N"),name,link.View.Address,link.View.Id,
                peer.ToString(),request.Port,root,request.User,password,pin);
            state.WebDavProfiles=old.Where(item=>item.Id!=updated.Id).Append(updated).ToList();
            try{Storage.Save(state);return updated.View;}catch{state.WebDavProfiles=old;throw;}
        }
    }
    public bool ForgetWebDavProfile(WebDavForget request)
    {
        TvLibrary.Require();if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Remove WebDAV profile.", "99e804715f2d"));
        lock(gate)
        {
            var old=state.WebDavProfiles;if(!old.Any(item=>item.Id==request.Id))return false;
            state.WebDavProfiles=old.Where(item=>item.Id!=request.Id).ToList();
            try{Storage.Save(state);return true;}catch{state.WebDavProfiles=old;throw;}
        }
    }
    private WebDavProfile WebDavService(string id)
    {
        lock(gate)return state.WebDavProfiles.FirstOrDefault(item=>item.Id==id)??throw new FormatException(I18n.Diagnostic("Select the saved WebDAV profile.", "ac64367c95fe"));
    }
    private bool WebDavAllowed(string profile,WebDavProfile service,string operation)
    {
        if(LocalUsers.Locked || Storage.Root!=profile || lifetime.IsCancellationRequested || !AllowsNetworkAction("https",operation))return false;
        lock(gate)return state.WebDavProfiles.Contains(service);
    }
    public async Task<WebDavEntry[]> ListWebDav(WebDavListRequest request,CancellationToken token)
    {
        TvLibrary.Require();
        if(offlineFixture || !request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm WebDAV folder retrieval.", "b4f02d126157"));
        RequireNetworkAction("https","fetch");string profile=Storage.Root;
        var service=WebDavService(request.Profile);var link=LocalLink.Select(service.Adapter,service.AdapterId);var peer=link.Peer(service.Peer);
        string path=WebDavClient.Resource(service,request.Path??service.Root);
        using var owner=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        using var client=new WebDavClient(service,link,peer,()=>WebDavAllowed(profile,service,"fetch"));
        return await client.List(path,owner.Token).ConfigureAwait(false);
    }
    private static WebDavRemoteDraft ReviewWebDavFile(State state,WebDavFileRequest request)
    {
        TvLibrary.Require();string profile=Storage.Root;
        var service=state.WebDavProfiles.FirstOrDefault(item=>item.Id==request.Profile)??throw new FormatException(I18n.Diagnostic("Select the saved WebDAV profile.", "ac64367c95fe"));
        var link=LocalLink.Select(service.Adapter,service.AdapterId);var peer=link.Peer(service.Peer);
        bool upload=request.Item!=null || request.LocalPath!=null;
        if(upload && request.Item!=null && request.LocalPath!=null || upload && request.Directory!=null ||
            request.MaximumBytes is <1 or >1099511627776 || request.Bytes<0 || request.Bytes>request.MaximumBytes)
            throw new FormatException(I18n.Diagnostic("Check WebDAV file selection or size limit.", "d99458e66a62"));
        if(!NetworkPermits(state.Settings,"https",upload?"offer":"fetch"))throw new IOException(I18n.Diagnostic("WebDAV file transfer is locked in the network functions.", "a0b2b61143e5"));
        string remotePath=WebDavClient.Resource(service,request.Path);
        if(remotePath.EndsWith('/'))throw new FormatException("Select a single WebDAV file.");
        string name=WebDavProtocol.PathName(remotePath).Split('/')[^1];
        string? directory=null;
        WindowsShareSelection? source=null;long? length=request.Bytes;
        string? tag=request.ETag;
        if(upload)
        {
            if(tag!=null)throw new FormatException(I18n.Diagnostic("WebDAV upload uses a new destination without overwriting.", "20a90464091c"));
            source=ReviewWindowsShare(state,new(request.Item==null?[]:[request.Item],request.LocalPath==null?[]:[request.LocalPath])).Files.Single();
            length=source.Bytes;
            if(length>request.MaximumBytes)throw new FormatException(I18n.Diagnostic("The WebDAV file exceeds the size limit.", "4cb8c3246a74"));
        }
        else
        {
            if(tag!=null && !System.Net.Http.Headers.EntityTagHeaderValue.TryParse(tag,out _))throw new FormatException(I18n.Diagnostic("Invalid WebDAV file version.", "619c9557e0e6"));
            directory=LocalShareFiles.ValidateLocalOutputDirectory(request.Directory??"");
            if(!Directory.Exists(directory) || new DriveInfo(Path.GetPathRoot(directory)!).AvailableFreeSpace<(length??request.MaximumBytes))
                throw new IOException(I18n.Diagnostic("WebDAV receiving folder or free storage is not available.", "f3edb8576050"));
        }
        string revision=BroadcastRevision(new{Profile=profile,Service=service.View,Link=link.View,RemotePath=remotePath,Directory=directory,
            Source=source,Length=length,Tag=tag,request.MaximumBytes});
        return new(new(revision,service.Id,peer.ToString(),remotePath,upload,name,length,tag,request.MaximumBytes),service,link,peer,directory,source,profile);
    }
    public static WebDavFileReview SavedWebDavFileReview(WebDavFileRequest request)=>ReviewWebDavFile(Storage.Read(),request).View;
    public WebDavFileReview PreviewWebDavFile(WebDavFileRequest request){lock(gate)return ReviewWebDavFile(state,request).View;}
    public WebDavFileStatus WebDavFileCurrent(){TvLibrary.Require();lock(gate)return webDavFileStatus;}
    public WebDavFileStatus StartWebDavFile(WebDavFileRequest request)
    {
        if(offlineFixture)throw new IOException(I18n.Diagnostic("WebDAV is turned off in offline mode.", "a1696eb2a524"));
        lock(gate)
        {
            var draft=ReviewWebDavFile(state,request);
            if(!request.Confirm || request.Revision!=draft.View.Revision)throw new FormatException(I18n.Diagnostic("Confirm the checked WebDAV file transfer.", "5b42a8538d3a"));
            if(webDavOperation!=null)throw new IOException(I18n.Diagnostic("A WebDAV file transfer is already running.", "cf07a8c2f409"));
            var stop=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);stop.CancelAfter(TimeSpan.FromHours(4));
            var operation=new WebDavOperation(Guid.NewGuid().ToString("N"),stop);webDavOperation=operation;
            webDavFileStatus=new(operation.Id,"connecting",draft.View.Profile,draft.View.Name,draft.View.Upload,Total:draft.View.Bytes);
            operation.Work=Task.Run(()=>RunWebDavFile(operation,draft));return webDavFileStatus;
        }
    }
    public bool StopWebDavFile(WebDavStop request)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("WebDAV file transfer cancel.", "5e696d644e1d"));
        WebDavOperation? operation;lock(gate)operation=webDavOperation?.Id==request.Id?webDavOperation:null;
        if(operation==null)return false;
        try{operation.Stop.Cancel();return true;}catch(ObjectDisposedException){return false;}
    }
    private async Task RunWebDavFile(WebDavOperation operation,WebDavRemoteDraft draft)
    {
        var token=operation.Stop.Token;var started=DateTimeOffset.UtcNow;
        string outcome="failed",operationName=draft.View.Upload?"offer":"fetch";string? staging=null,issue=null;
        bool created=false;long bytes=0;LocalSendFileResult? result=null;
        bool Allowed()=>!token.IsCancellationRequested && WebDavAllowed(draft.Profile,draft.Service,operationName);
        using var guardStop=CancellationTokenSource.CreateLinkedTokenSource(token);
        async Task Guard()
        {
            try
            {
                while(!guardStop.IsCancellationRequested && Allowed() && draft.Link.Available())
                    await Task.Delay(750,guardStop.Token).ConfigureAwait(false);
                if(!guardStop.IsCancellationRequested)await operation.Stop.CancelAsync().ConfigureAwait(false);
            }
            catch(OperationCanceledException){}
        }
        var guard=Guard();
        void Progress(long count)
        {
            bytes=count;lock(gate)if(webDavOperation==operation)
                webDavFileStatus=webDavFileStatus with{State=draft.View.Upload?"sending":"receiving",Bytes=count};
        }
        try
        {
            using var client=new WebDavClient(draft.Service,draft.Link,draft.Peer,Allowed);
            if(draft.Source is {} source)
            {
                using var file=LocalShareFiles.Open(source.Path);
                if(file.Length!=source.Bytes || File.GetLastWriteTimeUtc(file.Name).Ticks!=source.Modified ||
                    LocalShareFiles.SampleSha256(file)!=source.Sample)throw new IOException(I18n.Diagnostic("The checked WebDAV source file has been changed.", "0d4196171172"));
                string hash=await client.Upload(draft.View,file,Progress,token).ConfigureAwait(false);
                outcome="sent";result=new(operation.Id,draft.View.Name,source.Bytes,bytes,outcome,hash);
            }
            else
            {
                string directory=draft.Directory!;
                if(LocalShareFiles.ValidateLocalOutputDirectory(directory)!=directory)throw new IOException(I18n.Diagnostic("WebDAV reception folder has been changed.", "4e469b1f271c"));
                staging=Path.Combine(directory,".mtdl-webdav-"+operation.Id+".part");
                string hash;
                await using(var output=new FileStream(staging,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,FileOptions.Asynchronous))
                {
                    created=true;hash=await client.Download(draft.View,output,Progress,token).ConfigureAwait(false);
                    await output.FlushAsync(token).ConfigureAwait(false);output.Flush(true);
                }
                if(!Allowed())throw new OperationCanceledException(token);
                result=PublishPrivateReceivedFile(draft.Profile,directory,staging,new(operation.Id,draft.View.Name,bytes,
                    LocalSendProtocol.FileType(draft.View.Name),null),hash,null,"webdav","WebDAV",token);
                staging=null;outcome=result.State;
            }
        }
        catch(OperationCanceledException){outcome="cancelled";issue="WebDAV file transfer ended.";}
        catch(Exception error)when(error is not OutOfMemoryException){issue=error is IOException or FormatException?
            TvLibrary.Title(error.Message,180):"WebDAV file transfer failed.";}
        finally
        {
            await guardStop.CancelAsync().ConfigureAwait(false);await guard.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if(created && staging!=null)try{File.Delete(staging);}catch(IOException){}catch(UnauthorizedAccessException){}
            KeepWebDavReceipt(draft.Profile,new(operation.Id,draft.View.Upload?"send":"receive",draft.View.Peer,started,DateTimeOffset.UtcNow,outcome,
                result??new(operation.Id,draft.View.Name,draft.View.Bytes??bytes,bytes,outcome),issue));
            lock(gate)if(webDavOperation==operation)
            {
                webDavOperation=null;webDavFileStatus=webDavFileStatus with{State=outcome,Bytes=bytes,Issue=issue};
            }
            operation.Stop.Dispose();
        }
    }
    private async Task FinishWebDav()
    {
        Task? transfer;lock(gate)transfer=webDavOperation?.Work;
        if(transfer!=null)await transfer.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await webDavActions.WaitAsync().ConfigureAwait(false);
        try
        {
            WebDavServer? server;lock(gate){server=webDavServer;webDavServer=null;}
            if(server!=null)await server.DisposeAsync().ConfigureAwait(false);
        }
        finally{webDavActions.Release();}
    }
}
