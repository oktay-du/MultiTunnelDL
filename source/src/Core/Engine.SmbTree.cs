using System.Net;

namespace MultiTunnelDL.Core;

public sealed record SmbTreeRequest(string Profile,string RemotePath,string LocalDirectory,bool Upload=false,string? TargetName=null,
    long MaximumBytes=1073741824,bool VerifyUpload=true,string? Revision=null,bool Confirm=false);
public sealed record SmbTreeEntry(string Name,bool Directory,long Bytes,DateTimeOffset? Modified);
public sealed record SmbTreeReview(string Revision,string Profile,string Peer,bool Upload,string RemotePath,string LocalTarget,
    SmbTreeEntry[] Entries,long TotalBytes,bool VerifyUpload,SmbResolvedTarget Target,string Dialect,string Security,Guid ServerId,string Authentication);

public sealed partial class Engine
{
    private sealed record SmbTreeDraft(SmbTreeReview Review,SmbProfile Service,LocalLink Link,IPAddress Peer,string Root,
        string LocalDirectory,TreeMember[] Members,SmbProfile[] DfsTargets,SmbResolvedTarget[] Chain);

    private static TreeMember[] SmbMembers(SmbEntry[] entries)=>entries.Select(entry=>
        new TreeMember(entry.Name,entry.Directory,entry.Bytes,entry.Path,Modified:entry.Modified)).ToArray();

    private async Task<SmbDfsAccess.Resolved> OpenSmbTree(SmbProfile service,LocalLink link,IPAddress peer,SmbProfile[] targets,
        string remote,bool upload,string root,CancellationToken token)
    {
        string directory=upload?SmbClient.Parent(remote):remote;
        bool Allowed(SmbProfile candidate)=>SmbAllowed(root,candidate,"fetch")&&(!upload||SmbAllowed(root,candidate,"offer"));
        var resolved=await SmbDfsAccess.Open(service,link,peer,targets,directory,true,false,Allowed,token).ConfigureAwait(false);
        try
        {
            if(resolved.Opened is {} opened)await resolved.Session.Close(opened.FileId,token).ConfigureAwait(false);
            var actual=resolved.Target.Profile==service.Id?service:targets.Single(item=>item.Id==resolved.Target.Profile);
            await resolved.Session.AttachChannels(actual with{RequireEncryption=service.RequireEncryption||actual.RequireEncryption,
                AllowLegacy=service.AllowLegacy&&actual.AllowLegacy&&!service.RequireEncryption&&!actual.RequireEncryption},token).ConfigureAwait(false);
            if(!resolved.Allowed())throw new IOException(I18n.Diagnostic("The confirmed SMB connection is not available.", "91f66b8e0910"));
            string mapped=upload?SmbClient.Resource(actual,SmbClient.TreeChild(resolved.Path,remote.Split('/')[^1])):resolved.Path;
            var chain=resolved.Chain.ToArray();chain[^1]=chain[^1] with{Path=mapped};
            return resolved with{Path=mapped,Opened=null,Chain=chain};
        }
        catch{await resolved.DisposeAsync().ConfigureAwait(false);throw;}
    }

    private async Task<SmbTreeDraft> ReviewSmbTreeCore(SmbTreeRequest request,CancellationToken token)
    {
        TvLibrary.Require();
        if(offlineFixture||!request.Confirm||string.IsNullOrWhiteSpace(request.LocalDirectory)||request.MaximumBytes is <1 or >1099511627776)
            throw new FormatException(I18n.Diagnostic("Confirm the SMB folder check and size limitation.", "0ca66bc074f1"));
        RequireNetworkAction("https","fetch");if(request.Upload)RequireNetworkAction("https","offer");
        string root=Storage.Root;SmbProfile service;SmbProfile[] targets;
        lock(gate)
        {
            service=state.SmbProfiles.FirstOrDefault(item=>item.Id==request.Profile)??throw new FormatException(I18n.Diagnostic("Select the saved SMB profile.", "8c0568289554"));
            targets=SmbApprovedTargets(state,service);
        }
        var link=LocalLink.Select(service.Adapter,service.AdapterId);var peer=link.Peer(service.Peer);
        string remote=SmbClient.Resource(service,request.RemotePath);
        string local=Path.TrimEndingDirectorySeparator(LocalShareFiles.ValidatePath(request.LocalDirectory));
        if(!Directory.Exists(local))throw new FormatException(I18n.Diagnostic("Select an existing local folder.", "87725d9f67d9"));
        if(request.Upload&&(request.TargetName!=null||remote==""||remote.Equals(service.Root,StringComparison.OrdinalIgnoreCase)))
            throw new FormatException(I18n.Diagnostic("Specify the new SMB subfolder in the destination path.", "35e79c1b96d7"));
        string target=local;
        TreeMember[] members;
        using var owner=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);owner.CancelAfter(TimeSpan.FromMinutes(3));
        await using var resolved=await OpenSmbTree(service,link,peer,targets,remote,request.Upload,root,owner.Token).ConfigureAwait(false);
        var session=resolved.Session;
        if(request.Upload)
        {
            await SmbClient.EnsureNewTreeTarget(session,resolved.Path,resolved.Allowed,owner.Token).ConfigureAwait(false);
            members=ReadLocalTransferTree(local,owner.Token);
            foreach(var member in members)_=SmbClient.TreeChild(resolved.Path,member.Name);
        }
        else
        {
            string name=LocalSendProtocol.FileName(request.TargetName??(remote==""?service.Share:remote.Split('/')[^1]));
            target=LocalTreeChild(local,name);
            if(File.Exists(target)||Directory.Exists(target))throw new FormatException("Select a new SMB package folder.");
            members=SmbMembers(await SmbClient.ReadTree(session,resolved.Path,resolved.Allowed,owner.Token).ConfigureAwait(false));
        }
        long bytes=TreeBytes(members,request.MaximumBytes);
        if(!request.Upload&&new DriveInfo(Path.GetPathRoot(local)!).AvailableFreeSpace<bytes)
            throw new IOException(I18n.Diagnostic("Free memory is missing on the receiving data carrier.", "4248b67c33e4"));
        TvLibrary.Require(root);if(!resolved.Allowed())throw new IOException(I18n.Diagnostic("The SMB profile has been changed.", "29b64801e73d"));
        string revision=BroadcastRevision(new{Root=root,Service=service.View,Link=link.View,Remote=remote,Local=local,Target=target,
            Dfs=targets.Select(item=>item.View),Route=resolved.Chain,session.Negotiated.Server,session.Negotiated.Version,session.Security,
            session.Authentication,request.Upload,request.MaximumBytes,request.VerifyUpload,Members=members});
        return new(new(revision,service.Id,peer.ToString(),request.Upload,remote,target,
            members.Select(item=>new SmbTreeEntry(item.Name,item.Directory,item.Bytes,item.Modified)).ToArray(),bytes,
            request.Upload&&request.VerifyUpload,resolved.Target,session.Negotiated.Version,session.Security,session.Negotiated.Server,session.Authentication),
            service,link,peer,root,local,members,targets,resolved.Chain);
    }

    public async Task<SmbTreeReview> PreviewSmbTree(SmbTreeRequest request,CancellationToken token)=>
        (await ReviewSmbTreeCore(request,token).ConfigureAwait(false)).Review;

    public async Task<SmbFileStatus> StartSmbTree(SmbTreeRequest request,CancellationToken token)
    {
        if(!request.Confirm||string.IsNullOrWhiteSpace(request.Revision))throw new FormatException(I18n.Diagnostic("Confirm the SMB folder transfer.", "6cdf18f7e6b3"));
        var draft=await ReviewSmbTreeCore(request,token).ConfigureAwait(false);
        if(draft.Review.Revision!=request.Revision)throw new FormatException(I18n.Diagnostic("SMB destination or folder has been changed.", "2db5cd7d6031"));
        lock(gate)
        {
            TvLibrary.Require(draft.Root);token.ThrowIfCancellationRequested();
            if(smbOperation!=null)throw new IOException(I18n.Diagnostic("An SMB file transfer is already running.", "0365ff133c28"));
            var stop=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);stop.CancelAfter(TimeSpan.FromHours(4));
            var operation=new SmbOperation(Guid.NewGuid().ToString("N"),stop);smbOperation=operation;
            smbStatus=new(operation.Id,"connecting",draft.Review.Profile,
                draft.Review.Upload?draft.Review.RemotePath.Split('/')[^1]:Path.GetFileName(draft.Review.LocalTarget),draft.Review.Upload,
                Total:draft.Review.TotalBytes,Dialect:draft.Review.Dialect,Security:draft.Review.Security,Target:draft.Review.Target,
                Tree:true,TotalFiles:draft.Members.Count(item=>!item.Directory));
            operation.Work=Task.Run(()=>RunSmbTree(operation,draft));return smbStatus;
        }
    }

    private async Task RunSmbTree(SmbOperation operation,SmbTreeDraft draft)
    {
        var token=operation.Stop.Token;var started=DateTimeOffset.UtcNow;
        var result=new FolderTransferResult("failed",0,[],null,"SMB connection could not be established.");
        string? dialect=null,security=null,authentication=null;
        Func<bool>? actualRoute=null;Func<SmbChannelView[]>? channelViews=null;SmbChannelView[]? channelUsage=null;
        bool Allowed()=>!token.IsCancellationRequested&&SmbAllowed(draft.Root,draft.Service,"fetch")&&
            (!draft.Review.Upload||SmbAllowed(draft.Root,draft.Service,"offer"));
        using var guardStop=CancellationTokenSource.CreateLinkedTokenSource(token);
        async Task Guard()
        {
            try
            {
                while(!guardStop.IsCancellationRequested&&Allowed()&&(Volatile.Read(ref actualRoute)?.Invoke()??true))
                    await Task.Delay(750,guardStop.Token).ConfigureAwait(false);
                if(!guardStop.IsCancellationRequested)await operation.Stop.CancelAsync().ConfigureAwait(false);
            }
            catch(OperationCanceledException){}
        }
        var guard=Guard();
        void Progress(FolderTransferProgress value)
        {
            channelUsage=channelViews?.Invoke();
            lock(gate)if(smbOperation==operation)smbStatus=smbStatus with{State=value.State,CurrentFile=value.CurrentFile,Bytes=value.Bytes,
                FilesCompleted=value.FilesCompleted,Staging=value.Staging,Channels=channelUsage};
        }
        try
        {
            await using var resolved=await OpenSmbTree(draft.Service,draft.Link,draft.Peer,draft.DfsTargets,draft.Review.RemotePath,
                draft.Review.Upload,draft.Root,token).ConfigureAwait(false);
            var session=resolved.Session;
            if(!draft.Chain.SequenceEqual(resolved.Chain)||session.Negotiated.Server!=draft.Review.ServerId||
                session.Negotiated.Version!=draft.Review.Dialect||session.Security!=draft.Review.Security||
                session.Authentication!=draft.Review.Authentication)
                throw new IOException(I18n.Diagnostic("SMB server, protection or DFS target has been changed since the confirmation.", "91812425f9d2"));
            Volatile.Write(ref actualRoute,resolved.Allowed);channelViews=session.ChannelViews;channelUsage=channelViews();
            dialect=session.Negotiated.Version;security=session.Security;authentication=session.Authentication;
            lock(gate)if(smbOperation==operation)smbStatus=smbStatus with{Authentication=authentication,Channels=channelUsage};
            var remote=new RemoteFolderOperations(SmbClient.TreeChild,SmbClient.Parent,
                async(path,ct)=>SmbMembers(await SmbClient.ReadTree(session,path,resolved.Allowed,ct).ConfigureAwait(false)),
                (member,output,progress,ct)=>SmbClient.ReadTreeFile(session,
                    new(member.RemotePath!,member.Name,false,member.Bytes,member.Modified),output,progress,ct),
                (path,ct)=>SmbClient.CreateTreeFolder(session,path,resolved.Allowed,ct),
                (path,input,bytes,progress,ct)=>SmbClient.WriteTreeFile(session,path,input,bytes,progress,resolved.Allowed,ct),
                (stage,target,ct)=>SmbClient.PublishTree(session,stage,target,resolved.Allowed,ct));
            var plan=new FolderTransferPlan(draft.Root,operation.Id,draft.Review.Upload,resolved.Path,draft.LocalDirectory,draft.Review.LocalTarget,
                draft.Members,draft.Review.VerifyUpload,"smb","SMB");
            result=await TransferPrivateFolder(plan,remote,()=>Allowed()&&resolved.Allowed(),Progress,token).ConfigureAwait(false);
            channelUsage=channelViews();channelViews=null;
        }
        catch(OperationCanceledException){result=result with{State="cancelled",Issue="SMB connection was terminated."};}
        catch(Exception error)when(error is not OutOfMemoryException)
        {result=result with{Issue=error is IOException or FormatException?TvLibrary.Title(error.Message,200):result.Issue};}
        finally
        {
            await guardStop.CancelAsync().ConfigureAwait(false);await guard.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            try
            {
                channelUsage=channelViews?.Invoke()??channelUsage;
                lock(gate)if(smbOperation==operation)
                {
                    smbOperation=null;smbStatus=smbStatus with{State=result.State,Bytes=result.Bytes,Issue=result.Issue,CurrentFile=null,
                        FilesCompleted=result.Files.Count(item=>item.State!="partial"),Staging=result.Staging,Channels=channelUsage};
                    if(!LocalUsers.Locked&&Storage.Root==draft.Root)
                    {
                        var receipt=new SmbReceipt(operation.Id,draft.Review.Upload?"send":"receive",draft.Review.Target.Peer,draft.Review.Target.Share,
                            started,DateTimeOffset.UtcNow,result.State,null,dialect,security,result.Issue,draft.Chain,authentication,channelUsage,
                            result.Files,draft.Review.Upload?draft.Review.Target.Path:draft.Review.LocalTarget,result.Staging);
                        _=TrySaveBoundedHistory(state.SmbHistory,receipt,256,value=>state.SmbHistory=value);
                    }
                }
            }
            finally{operation.Stop.Dispose();}
        }
    }
}
