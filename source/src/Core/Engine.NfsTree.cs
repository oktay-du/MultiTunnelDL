using System.Net;

namespace MultiTunnelDL.Core;

public sealed record NfsTreeRequest(string Profile,string RemotePath,string LocalDirectory,bool Upload=false,string? TargetName=null,
    long MaximumBytes=1073741824,bool VerifyUpload=true,string? Revision=null,bool Confirm=false,bool ConfirmServerRename=false);
public sealed record NfsTreeEntry(string Name,bool Directory,long Bytes,DateTimeOffset? Modified);
public sealed record NfsTreeReview(string Revision,string Profile,string Peer,bool Upload,string RemotePath,string LocalTarget,
    NfsTreeEntry[] Entries,long TotalBytes,bool VerifyUpload,string Version,string Security,bool LayoutWrites,bool ServerRename);

public sealed partial class Engine
{
    private sealed record NfsTreeDraft(NfsTreeReview Review,NfsProfile Service,LocalLink Link,IPAddress Peer,string Root,
        string LocalDirectory,TreeMember[] Members);

    private static string NfsTreeVersion(ulong fileId,ulong change)=>fileId.ToString("X16")+":"+change.ToString("X16");
    private static string NfsTreeChild(NfsProfile service,string parent,string name)=>NfsClient.Resource(service,SmbClient.TreeChild(parent,name));
    private static async Task<TreeMember[]> ReadNfsTree(INfsFileSession session,NfsProfile service,string path,CancellationToken token)
    {
        path=NfsClient.Resource(service,path);
        var initial=await session.InspectTreePath(path,token).ConfigureAwait(false);
        if(!initial.Directory)throw new IOException(I18n.Diagnostic("The NFS source folder is not available.", "34973ad0c745"));
        var pending=new Stack<NfsEntry>();pending.Push(new(path,"",true,0,initial.Modified,initial.FileId,initial.Change));
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase){""};
        var result=new List<TreeMember>();
        while(pending.TryPop(out var folder))
        {
            token.ThrowIfCancellationRequested();
            var before=await session.InspectTreePath(folder.Path,token).ConfigureAwait(false);
            if(!before.Directory||before.FileId!=folder.FileId||before.Change!=folder.Change||before.Modified!=folder.Modified)
                throw new IOException(I18n.Diagnostic("An NFS folder was changed during the query.", "326891470d78"));
            var listing=await session.Directory(folder.Path,token,true).ConfigureAwait(false);
            if(await session.InspectTreePath(folder.Path,token).ConfigureAwait(false)!=before)
                throw new IOException(I18n.Diagnostic("An NFS directory was changed during the listing.", "5d5625b8b1d3"));
            result.Add(new(folder.Name,true,0,folder.Path,Modified:before.Modified,RemoteVersion:NfsTreeVersion(before.FileId,before.Change)));
            foreach(var entry in listing)
            {
                string name=LocalSendProtocol.RelativeName(folder.Name==""?entry.Name:folder.Name+"/"+entry.Name);
                string remote=NfsTreeChild(service,path,name);
                if(names.Count>=1024||!names.Add(name)||entry.Path!=remote||entry.Bytes<0)
                    throw new IOException(I18n.Diagnostic("The NFS folder tree is too large or contains ambiguous resources.", "eccfaf225ac6"));
                if(entry.Directory)pending.Push(entry with{Name=name,Path=remote});
                else result.Add(new(name,false,entry.Bytes,remote,Modified:entry.Modified,RemoteVersion:NfsTreeVersion(entry.FileId,entry.Change)));
            }
        }
        return result.OrderBy(item=>item.Name,StringComparer.Ordinal).ToArray();
    }

    private async Task<NfsTreeDraft> ReviewNfsTreeCore(NfsTreeRequest request,CancellationToken token)
    {
        TvLibrary.Require();
        if(offlineFixture||!request.Confirm||string.IsNullOrWhiteSpace(request.LocalDirectory)||request.MaximumBytes is <1 or >1099511627776||
            request.Upload&&!request.ConfirmServerRename)
            throw new FormatException(I18n.Diagnostic("The NFS folder check, size limit and confirm the server-side renaming for uploads.", "c19067fd196a"));
        RequireNetworkAction("https","fetch");if(request.Upload)RequireNetworkAction("https","offer");
        string root=Storage.Root;NfsProfile service;
        lock(gate)service=state.NfsProfiles.FirstOrDefault(item=>item.Id==request.Profile)??throw new FormatException(I18n.Diagnostic("Select the saved NFS profile.", "e8b6dac70cc6"));
        if(request.Upload&&!service.AllowWrite)throw new FormatException(I18n.Diagnostic("The selected NFS profile is read-only.", "4948d49bc341"));
        var link=LocalLink.Select(service.Adapter,service.AdapterId);var peer=link.Peer(service.Peer);
        string remote=NfsClient.Resource(service,request.RemotePath);
        string local=Path.TrimEndingDirectorySeparator(LocalShareFiles.ValidatePath(request.LocalDirectory));
        if(!Directory.Exists(local))throw new FormatException(I18n.Diagnostic("Select an existing local folder.", "87725d9f67d9"));
        if(request.Upload&&(request.TargetName!=null||remote==service.Root))
            throw new FormatException(I18n.Diagnostic("Specify the new NFS subfolder in the destination path.", "c8ab85da32f8"));
        string target=local;
        TreeMember[] members;
        bool Allowed()=>NfsAllowed(root,service,"fetch")&&(!request.Upload||NfsAllowed(root,service,"offer"))&&link.Available();
        using var owner=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);owner.CancelAfter(TimeSpan.FromMinutes(4));
        await using var mounted=await MountNfs(service,link,peer,Allowed,owner.Token).ConfigureAwait(false);
        if(request.Upload)
        {
            await mounted.EnsureNewTreeTarget(remote,owner.Token).ConfigureAwait(false);
            members=ReadLocalTransferTree(local,owner.Token);
            foreach(var member in members)_=NfsTreeChild(service,remote,member.Name);
        }
        else
        {
            string name=LocalSendProtocol.FileName(request.TargetName??(remote==""?"NFS":remote.Split('/')[^1]));
            target=LocalTreeChild(local,name);
            if(File.Exists(target)||Directory.Exists(target))throw new FormatException("Select a new NFS packet folder.");
            members=await ReadNfsTree(mounted,service,remote,owner.Token).ConfigureAwait(false);
        }
        long bytes=TreeBytes(members,request.MaximumBytes);
        if(!request.Upload&&new DriveInfo(Path.GetPathRoot(local)!).AvailableFreeSpace<bytes)
            throw new IOException(I18n.Diagnostic("Free memory is missing on the receiving data carrier.", "4248b67c33e4"));
        TvLibrary.Require(root);if(!Allowed())throw new IOException(I18n.Diagnostic("The NFS profile has been changed.", "9a1b855f62cf"));
        string security=DescribeNfsSecurity(new("",service.Id,peer.ToString(),service.Export,remote,request.Upload,"",bytes,null,
            request.MaximumBytes,service.View.Version,service.TlsFingerprint!=null,service.MutualTls,service.View.Security,request.Upload&&service.LayoutWrites));
        string revision=BroadcastRevision(new{Root=root,Service=service.View,Link=link.View,Remote=remote,Local=local,Target=target,
            request.Upload,request.MaximumBytes,request.VerifyUpload,request.ConfirmServerRename,Members=members});
        return new(new(revision,service.Id,peer.ToString(),request.Upload,remote,target,
            members.Select(item=>new NfsTreeEntry(item.Name,item.Directory,item.Bytes,item.Modified)).ToArray(),bytes,request.Upload&&request.VerifyUpload,
            service.View.Version,security,request.Upload&&service.LayoutWrites,request.Upload),service,link,peer,root,local,members);
    }

    public async Task<NfsTreeReview> PreviewNfsTree(NfsTreeRequest request,CancellationToken token)=>
        (await ReviewNfsTreeCore(request,token).ConfigureAwait(false)).Review;

    public async Task<NfsFileStatus> StartNfsTree(NfsTreeRequest request,CancellationToken token)
    {
        if(!request.Confirm||string.IsNullOrWhiteSpace(request.Revision))throw new FormatException(I18n.Diagnostic("Confirm the NCCR folder transfer.", "4d718fab007f"));
        var draft=await ReviewNfsTreeCore(request,token).ConfigureAwait(false);
        if(draft.Review.Revision!=request.Revision)throw new FormatException(I18n.Diagnostic("The NFS folder has been changed.", "8fd323a4d846"));
        lock(gate)
        {
            TvLibrary.Require(draft.Root);token.ThrowIfCancellationRequested();
            if(nfsOperation!=null)throw new IOException(I18n.Diagnostic("An NFS file transfer is already running.", "950435e1549a"));
            var stop=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);stop.CancelAfter(TimeSpan.FromHours(4));
            var operation=new NfsOperation(Guid.NewGuid().ToString("N"),stop);nfsOperation=operation;
            nfsStatus=new(operation.Id,"connecting",draft.Review.Profile,draft.Review.Upload?draft.Review.RemotePath.Split('/')[^1]:
                Path.GetFileName(draft.Review.LocalTarget),draft.Review.Upload,Total:draft.Review.TotalBytes,Security:draft.Review.Security,
                Tree:true,TotalFiles:draft.Members.Count(item=>!item.Directory));
            operation.Work=Task.Run(()=>RunNfsTree(operation,draft));return nfsStatus;
        }
    }

    private async Task RunNfsTree(NfsOperation operation,NfsTreeDraft draft)
    {
        var token=operation.Stop.Token;var started=DateTimeOffset.UtcNow;
        NfsLayoutStatus? layout=null;
        var result=new FolderTransferResult("failed",0,[],null,"NFS connection could not be established.");
        bool Allowed()=>!token.IsCancellationRequested&&NfsAllowed(draft.Root,draft.Service,"fetch")&&
            (!draft.Review.Upload||NfsAllowed(draft.Root,draft.Service,"offer"))&&draft.Link.Available();
        using var guardStop=CancellationTokenSource.CreateLinkedTokenSource(token);
        async Task Guard()
        {
            try
            {
                while(!guardStop.IsCancellationRequested&&Allowed())await Task.Delay(750,guardStop.Token).ConfigureAwait(false);
                if(!guardStop.IsCancellationRequested)await operation.Stop.CancelAsync().ConfigureAwait(false);
            }
            catch(OperationCanceledException){}
        }
        var guard=Guard();
        void LayoutReport(NfsLayoutStatus value)
        {
            layout=value;lock(gate)if(nfsOperation==operation)nfsStatus=nfsStatus with{Layout=value};
        }
        void Progress(FolderTransferProgress value)
        {
            lock(gate)if(nfsOperation==operation)nfsStatus=nfsStatus with{State=value.State,CurrentFile=value.CurrentFile,
                FilesCompleted=value.FilesCompleted,Bytes=value.Bytes,Staging=value.Staging};
        }
        try
        {
            await using var mounted=await MountNfs(draft.Service,draft.Link,draft.Peer,Allowed,token,
                draft.Review.Upload&&!draft.Review.LayoutWrites?null:LayoutReport).ConfigureAwait(false);
            NfsFileReview FileReview(string path,long bytes,bool upload,DateTimeOffset? modified)=>new("",draft.Service.Id,draft.Review.Peer,
                draft.Service.Export,path,upload,path.Split('/')[^1],bytes,modified,Math.Max(1,bytes),draft.Review.Version,
                draft.Service.TlsFingerprint!=null,draft.Service.MutualTls,draft.Service.View.Security,upload&&draft.Review.LayoutWrites);
            async Task<string> Download(TreeMember file,Stream output,Action<long> progress,CancellationToken ct)
            {
                var before=await mounted.InspectTreePath(file.RemotePath!,ct).ConfigureAwait(false);
                if(!before.Regular||before.Size!=file.Bytes||before.Modified!=file.Modified||NfsTreeVersion(before.FileId,before.Change)!=file.RemoteVersion)
                    throw new IOException(I18n.Diagnostic("The tested NFS file has been changed.", "5f5982a08217"));
                string hash=await mounted.Download(FileReview(file.RemotePath!,file.Bytes,false,file.Modified),output,progress,ct).ConfigureAwait(false);
                if(await mounted.InspectTreePath(file.RemotePath!,ct).ConfigureAwait(false)!=before)
                    throw new IOException(I18n.Diagnostic("The NFS file was changed during retrieval.", "70f7d7442ad4"));
                return hash;
            }
            var remote=new RemoteFolderOperations((parent,name)=>NfsTreeChild(draft.Service,parent,name),WebDavProtocol.Parent,
                (path,ct)=>ReadNfsTree(mounted,draft.Service,path,ct),Download,mounted.CreateTreeDirectory,
                (path,input,bytes,progress,ct)=>mounted.Upload(FileReview(path,bytes,true,null),input,progress,_=>{},ct),mounted.PublishTree);
            var plan=new FolderTransferPlan(draft.Root,operation.Id,draft.Review.Upload,draft.Review.RemotePath,draft.LocalDirectory,draft.Review.LocalTarget,
                draft.Members,draft.Review.VerifyUpload,"nfs","NFS v"+draft.Review.Version);
            result=await TransferPrivateFolder(plan,remote,Allowed,Progress,token).ConfigureAwait(false);
        }
        catch(OperationCanceledException){result=result with{State="cancelled",Issue="NFS connection was terminated."};}
        catch(Exception error)when(error is not OutOfMemoryException)
        {result=result with{Issue=error is IOException or FormatException?TvLibrary.Title(error.Message,200):result.Issue};}
        finally
        {
            await guardStop.CancelAsync().ConfigureAwait(false);await guard.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            try
            {
                lock(gate)if(nfsOperation==operation)
                {
                    nfsOperation=null;nfsStatus=nfsStatus with{State=result.State,Bytes=result.Bytes,CurrentFile=null,Issue=result.Issue,Staging=result.Staging,
                        FilesCompleted=result.Files.Count(item=>item.State!="partial"),Layout=layout};
                    if(!LocalUsers.Locked&&Storage.Root==draft.Root)
                    {
                        var receipt=new NfsReceipt(operation.Id,draft.Review.Upload?"send":"receive",draft.Review.Peer,draft.Service.Export,started,
                            DateTimeOffset.UtcNow,result.State,null,result.Issue,draft.Review.Security,layout,result.Files,
                            draft.Review.Upload?draft.Review.RemotePath:draft.Review.LocalTarget,result.Staging);
                        _=TrySaveBoundedHistory(state.NfsHistory,receipt,256,value=>state.NfsHistory=value);
                    }
                }
            }
            finally{operation.Stop.Dispose();}
        }
    }
}
