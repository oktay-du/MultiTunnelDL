using System.Net;
using System.Net.Http.Headers;

namespace MultiTunnelDL.Core;

public sealed record WebDavTreeRequest(string Profile,string RemotePath,string LocalDirectory,bool Upload=false,string? TargetName=null,
    long MaximumBytes=1073741824,bool VerifyUpload=true,string? Revision=null,bool Confirm=false);
public sealed record WebDavTreeEntry(string Name,bool Directory,long Bytes,DateTimeOffset? Modified,bool StrongVersion);
public sealed record WebDavTreeReview(string Revision,string Profile,string Peer,bool Upload,string RemotePath,string LocalTarget,
    WebDavTreeEntry[] Entries,long TotalBytes,bool VerifyUpload,int WithoutStrongVersion);

public sealed partial class Engine
{
    private static WebDavTreeEntry WebDavMemberView(TreeMember member)=>new(member.Name,member.Directory,member.Bytes,member.Modified,
        EntityTagHeaderValue.TryParse(member.ETag,out var tag)&&!tag.IsWeak&&tag.Tag!="*");
    private sealed record WebDavTreeDraft(WebDavTreeReview View,WebDavProfile Service,LocalLink Link,IPAddress Peer,string Root,
        string LocalDirectory,TreeMember[] Members);

    private static string RemoteTreeChild(string root,string relative,bool directory)
    {
        string parent=WebDavProtocol.PathName(root);
        string name=relative.Length==0?parent:parent.Length==0?LocalSendProtocol.RelativeName(relative):
            parent+"/"+LocalSendProtocol.RelativeName(relative);
        return WebDavProtocol.Href(name,directory);
    }
    private static async Task<WebDavEntry?> TreeResource(WebDavClient client,string path,CancellationToken token)
    {
        string name=WebDavProtocol.PathName(path),parent=WebDavProtocol.Href(WebDavProtocol.Parent(name),true);
        var matches=(await client.List(parent,token,true).ConfigureAwait(false))
            .Where(item=>WebDavProtocol.PathName(item.Path).Equals(name,StringComparison.OrdinalIgnoreCase)).ToArray();
        if(matches.Length>1)throw new IOException(I18n.Diagnostic("The WebDAV server reports ambiguous resources.", "6725c4e3bfcf"));
        return matches.SingleOrDefault();
    }
    private static async Task<TreeMember[]> RemoteWebDavTree(WebDavClient client,string path,string profileRoot,CancellationToken token)
    {
        string root=WebDavProtocol.PathName(path);
        WebDavEntry? start=root==WebDavProtocol.PathName(profileRoot)?new(path,"",true,null,null,null,null):
            await TreeResource(client,path,token).ConfigureAwait(false);
        if(start==null||!start.Directory||WebDavProtocol.PathName(start.Path)!=root)
            throw new FormatException(I18n.Diagnostic("The selected WebDAV source folder is not available.", "7bdf55a773a4"));
        var members=new Dictionary<string,TreeMember>(StringComparer.OrdinalIgnoreCase)
        {
            [""]=new("",true,0,start.Path,Modified:start.Modified,ETag:start.ETag)
        };
        var pending=new Stack<WebDavEntry>();pending.Push(start);
        while(pending.TryPop(out var folder))
        {
            token.ThrowIfCancellationRequested();
            foreach(var entry in await client.List(folder.Path,token,true).ConfigureAwait(false))
            {
                string name=WebDavProtocol.PathName(entry.Path);
                if(root!=""&&!name.StartsWith(root+"/",StringComparison.Ordinal))
                    throw new IOException(I18n.Diagnostic("The WebDAV folder list contains a reference outside the selection.", "66aac43f4db7"));
                string relative=LocalSendProtocol.RelativeName(root==""?name:name[(root.Length+1)..]);
                if(!entry.Directory&&entry.Bytes==null)throw new IOException(I18n.Diagnostic("For folder transfer, each file needs a reported size.", "6661901742f2"));
                if(members.Count>=1024||!members.TryAdd(relative,new(relative,entry.Directory,entry.Bytes??0,entry.Path,
                    Modified:entry.Modified,ETag:entry.ETag)))throw new IOException(I18n.Diagnostic("WebDAV folder tree is too large or ambiguous.", "00776eed4eba"));
                if(entry.Directory)pending.Push(entry);
            }
        }
        return members.Values.OrderBy(item=>item.Name,StringComparer.Ordinal).ToArray();
    }
    private WebDavClientLease[] TreeLocks(string root,WebDavProfile service,string path)
    {
        lock(gate)
        {
            PurgeWebDavLocks();
            string name=WebDavProtocol.PathName(path);
            return webDavRemoteLocks.Values.Where(item=>item.Root==root&&item.Service==service&&
                WebDavLocks.AtOrBelow(WebDavProtocol.PathName(item.Lease.View.Path),name)).Select(item=>item.Lease).ToArray();
        }
    }
    private async Task<WebDavTreeDraft> ReviewWebDavTreeCore(WebDavTreeRequest request,CancellationToken token)
    {
        TvLibrary.Require();
        if(offlineFixture||!request.Confirm||string.IsNullOrWhiteSpace(request.RemotePath)||string.IsNullOrWhiteSpace(request.LocalDirectory)||
            request.MaximumBytes is <1 or >1099511627776)
            throw new FormatException(I18n.Diagnostic("Confirm the connection and folder checking and size limitation.", "5d233bc99c2f"));
        RequireNetworkAction("https","fetch");
        if(request.Upload)RequireNetworkAction("https","offer");
        string root=Storage.Root;
        var service=WebDavService(request.Profile);
        var link=LocalLink.Select(service.Adapter,service.AdapterId);var peer=link.Peer(service.Peer);
        string remote=WebDavClient.Resource(service,request.RemotePath.TrimEnd('/')+"/");
        string local=Path.TrimEndingDirectorySeparator(LocalShareFiles.ValidatePath(request.LocalDirectory));
        if(!Directory.Exists(local))throw new FormatException(I18n.Diagnostic("Select an existing local folder.", "87725d9f67d9"));
        if(request.Upload&&request.TargetName!=null)throw new FormatException(I18n.Diagnostic("Specify the new destination folder in the WebDAV address.", "1c7ef74c5e6e"));
        string destination=local;
        TreeMember[] members;
        bool Allowed()=>WebDavAllowed(root,service,"fetch")&&(!request.Upload||WebDavAllowed(root,service,"offer"));
        using var owner=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        owner.CancelAfter(TimeSpan.FromMinutes(3));
        using var client=new WebDavClient(service,link,peer,Allowed);
        if(request.Upload)
        {
            if(WebDavProtocol.PathName(remote)==WebDavProtocol.PathName(service.Root))
                throw new FormatException(I18n.Diagnostic("Select a new WebDAV subfolder as your destination.", "779bbb28f2e0"));
            if(await TreeResource(client,remote,owner.Token).ConfigureAwait(false)!=null)
                throw new FormatException(I18n.Diagnostic("The WebDAV destination folder is already available.", "8f4763a11fc8"));
            members=ReadLocalTransferTree(local,owner.Token);
            foreach(var member in members)_=WebDavClient.Resource(service,RemoteTreeChild(remote,member.Name,member.Directory));
        }
        else
        {
            string remoteName=WebDavProtocol.PathName(remote).Split('/')[^1];
            string name=LocalSendProtocol.FileName(request.TargetName??(remoteName==""?"WebDAV":remoteName));
            destination=LocalTreeChild(local,name);
            if(File.Exists(destination)||Directory.Exists(destination))throw new FormatException("Select a new local package folder as your destination.");
            members=await RemoteWebDavTree(client,remote,service.Root,owner.Token).ConfigureAwait(false);
        }
        long bytes=TreeBytes(members,request.MaximumBytes);
        if(!request.Upload&&new DriveInfo(Path.GetPathRoot(local)!).AvailableFreeSpace<bytes)
            throw new IOException(I18n.Diagnostic("Free memory is missing on the receiving data carrier.", "4248b67c33e4"));
        var leases=request.Upload?TreeLocks(root,service,remote):[];
        TvLibrary.Require(root);
        if(!Allowed())throw new IOException(I18n.Diagnostic("The WebDAV profile has been changed.", "d446d25ac49b"));
        string revision=BroadcastRevision(new{Root=root,Service=service.View,Link=link.View,Remote=remote,Local=local,Target=destination,
            request.Upload,request.MaximumBytes,request.VerifyUpload,Members=members,Locks=leases.Select(item=>item.View)});
        return new(new(revision,service.Id,peer.ToString(),request.Upload,remote,destination,members.Select(WebDavMemberView).ToArray(),
            bytes,request.Upload&&request.VerifyUpload,request.Upload?0:members.Count(member=>!member.Directory&&!WebDavMemberView(member).StrongVersion)),
            service,link,peer,root,local,members);
    }
    public async Task<WebDavTreeReview> PreviewWebDavTree(WebDavTreeRequest request,CancellationToken token)=>
        (await ReviewWebDavTreeCore(request,token).ConfigureAwait(false)).View;
    public async Task<WebDavFileStatus> StartWebDavTree(WebDavTreeRequest request,CancellationToken token)
    {
        if(!request.Confirm||request.Revision==null)throw new FormatException(I18n.Diagnostic("Confirm the entire WebDAV folder transfer.", "bd55ed0ba81f"));
        await webDavEdits.WaitAsync(token).ConfigureAwait(false);
        bool owned=false;
        try
        {
            var draft=await ReviewWebDavTreeCore(request,token).ConfigureAwait(false);
            if(draft.View.Revision!=request.Revision)throw new FormatException(I18n.Diagnostic("The WebDAV folder has been changed.", "b8ca19f3926f"));
            lock(gate)
            {
                TvLibrary.Require(draft.Root);
                if(webDavOperation!=null)throw new IOException(I18n.Diagnostic("A WebDAV file transfer is already running.", "cf07a8c2f409"));
                token.ThrowIfCancellationRequested();
                var stop=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);stop.CancelAfter(TimeSpan.FromHours(4));
                var operation=new WebDavOperation(Guid.NewGuid().ToString("N"),stop);
                webDavOperation=operation;
                webDavFileStatus=new(operation.Id,"connecting",draft.View.Profile,
                    draft.View.Upload?WebDavProtocol.PathName(draft.View.RemotePath).Split('/')[^1]:Path.GetFileName(draft.View.LocalTarget),
                    draft.View.Upload,Total:draft.View.TotalBytes,Tree:true,TotalFiles:draft.Members.Count(member=>!member.Directory));
                operation.Work=Task.Run(()=>RunWebDavTree(operation,draft));
                owned=true;
                return webDavFileStatus;
            }
        }
        finally{if(!owned)webDavEdits.Release();}
    }
    private async Task RunWebDavTree(WebDavOperation operation,WebDavTreeDraft draft)
    {
        var token=operation.Stop.Token;var started=DateTimeOffset.UtcNow;
        var result=new FolderTransferResult("failed",0,[],null,"WebDAV connection could not be established.");
        bool Allowed()=>!token.IsCancellationRequested&&WebDavAllowed(draft.Root,draft.Service,"fetch")&&
            (!draft.View.Upload||WebDavAllowed(draft.Root,draft.Service,"offer"));
        using var guardStop=CancellationTokenSource.CreateLinkedTokenSource(token);
        async Task Guard()
        {
            try
            {
                while(!guardStop.IsCancellationRequested&&Allowed()&&draft.Link.Available())
                    await Task.Delay(750,guardStop.Token).ConfigureAwait(false);
                if(!guardStop.IsCancellationRequested)await operation.Stop.CancelAsync().ConfigureAwait(false);
            }
            catch(OperationCanceledException){}
        }
        var guard=Guard();
        void Progress(FolderTransferProgress value)
        {
            lock(gate)if(webDavOperation==operation)webDavFileStatus=webDavFileStatus with{State=value.State,CurrentFile=value.CurrentFile,
                Bytes=value.Bytes,FilesCompleted=value.FilesCompleted,Staging=value.Staging};
        }
        try
        {
            using var client=new WebDavClient(draft.Service,draft.Link,draft.Peer,Allowed);
            WebDavFileReview FileReview(string path,long bytes,bool upload,string? etag)=>new("",draft.Service.Id,draft.View.Peer,path,
                upload,WebDavProtocol.PathName(path).Split('/')[^1],bytes,etag,Math.Max(1,bytes));
            async Task Create(string path,CancellationToken ct)
            {
                path=path.TrimEnd('/')+"/";
                if(await TreeResource(client,path,ct).ConfigureAwait(false)!=null)throw new IOException(I18n.Diagnostic("The WebDAV destination folder is already available.", "8f4763a11fc8"));
                var review=new WebDavEditReview("",draft.Service.Id,draft.View.Peer,"create-folder",path,null,false,true,1,0,null,null,null,120);
                await client.Edit(review,null,TreeLocks(draft.Root,draft.Service,path),ct).ConfigureAwait(false);
            }
            async Task Publish(string stage,string target,CancellationToken ct)
            {
                stage=stage.TrimEnd('/')+"/";target=target.TrimEnd('/')+"/";
                if(await TreeResource(client,target,ct).ConfigureAwait(false)!=null)
                    throw new IOException(I18n.Diagnostic("The WebDAV destination folder is now available.", "b4bd5be00a2b"));
                var source=await TreeResource(client,stage,ct).ConfigureAwait(false);
                if(source==null||!source.Directory)throw new IOException(I18n.Diagnostic("The WebDAV interface has been changed.", "0e240e82ecd2"));
                var review=new WebDavEditReview("",draft.Service.Id,draft.View.Peer,"move",stage,target,false,true,
                    draft.Members.Length,0,source.ETag,null,null,120);
                var leases=TreeLocks(draft.Root,draft.Service,stage).Concat(TreeLocks(draft.Root,draft.Service,target))
                    .DistinctBy(item=>item.View.Id).ToArray();
                await client.Edit(review,null,leases,ct).ConfigureAwait(false);
            }
            var remote=new RemoteFolderOperations((parent,name)=>RemoteTreeChild(parent,name,false),
                path=>WebDavProtocol.Href(WebDavProtocol.Parent(WebDavProtocol.PathName(path)),true),
                (path,ct)=>RemoteWebDavTree(client,path,draft.Service.Root,ct),
                (member,output,progress,ct)=>client.Download(FileReview(member.RemotePath!,member.Bytes,false,member.ETag),output,progress,ct),
                Create,(path,input,bytes,progress,ct)=>client.Upload(FileReview(path,bytes,true,null),input,progress,ct,
                    TreeLocks(draft.Root,draft.Service,path)),Publish);
            var plan=new FolderTransferPlan(draft.Root,operation.Id,draft.View.Upload,draft.View.RemotePath,draft.LocalDirectory,draft.View.LocalTarget,
                draft.Members,draft.View.VerifyUpload,"webdav","WebDAV");
            result=await TransferPrivateFolder(plan,remote,Allowed,Progress,token).ConfigureAwait(false);
        }
        catch(OperationCanceledException){result=result with{State="cancelled",Issue="WebDAV connection has been terminated."};}
        catch(Exception error)when(error is not OutOfMemoryException)
        {result=result with{Issue=error is IOException or FormatException?TvLibrary.Title(error.Message,200):result.Issue};}
        finally
        {
            await guardStop.CancelAsync().ConfigureAwait(false);await guard.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            try
            {
                KeepWebDavReceipt(draft.Root,new(operation.Id,draft.View.Upload?"send":"receive",draft.View.Peer,started,DateTimeOffset.UtcNow,
                    result.State,null,result.Issue,result.Files,draft.View.Upload?draft.View.RemotePath:draft.View.LocalTarget,result.Staging));
            }
            finally
            {
                lock(gate)if(webDavOperation==operation)
                {
                    webDavOperation=null;webDavFileStatus=webDavFileStatus with{State=result.State,Bytes=result.Bytes,Issue=result.Issue,CurrentFile=null,
                        FilesCompleted=result.Files.Count(item=>item.State!="partial"),Staging=result.Staging};
                }
                operation.Stop.Dispose();webDavEdits.Release();
            }
        }
    }
}
