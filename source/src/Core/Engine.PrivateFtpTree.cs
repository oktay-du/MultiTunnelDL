using System.Globalization;
using System.Net;

namespace MultiTunnelDL.Core;

public sealed record PrivateFtpTreeRequest(string Profile,string RemotePath,string LocalDirectory,bool Upload=false,string? TargetName=null,
    long MaximumBytes=1073741824,bool VerifyUpload=true,string? Revision=null,bool Confirm=false,bool ConfirmServerRename=false);
public sealed record PrivateFtpTreeEntry(string Name,bool Directory,long Bytes,string? Modified);
public sealed record PrivateFtpTreeReview(string Revision,string Profile,string Peer,bool Upload,string RemotePath,string LocalTarget,
    PrivateFtpTreeEntry[] Entries,long TotalBytes,bool VerifyUpload,string Mode,string DataMode,bool ServerRename);

public sealed partial class Engine
{
    private sealed record PrivateFtpTreeDraft(PrivateFtpTreeReview Review,PrivateFtpProfile Service,LocalLink Link,IPAddress Peer,string Root,
        string LocalDirectory,TreeMember[] Members);

    private static TreeMember[] FtpTreeMembers(PrivateFtpEntry[] entries)=>entries.Select(entry=>
    {
        DateTimeOffset? modified=entry.Modified is {Length:>=14} raw&&DateTimeOffset.TryParseExact(raw[..14],"yyyyMMddHHmmss",
            CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal|DateTimeStyles.AdjustToUniversal,out var parsed)?parsed:null;
        return new TreeMember(entry.Name,entry.Directory,entry.Bytes??0,entry.Path,Modified:modified,RemoteVersion:entry.Modified);
    }).ToArray();

    private async Task<PrivateFtpTreeDraft> ReviewPrivateFtpTreeCore(PrivateFtpTreeRequest request,CancellationToken token)
    {
        TvLibrary.Require();
        if(offlineFixture||!request.Confirm||string.IsNullOrWhiteSpace(request.LocalDirectory)||request.MaximumBytes is <1 or >1099511627776||
            request.Upload&&!request.ConfirmServerRename)
            throw new FormatException(I18n.Diagnostic("The FTP folder check, size limit and confirm the server-side renaming for uploads.", "b7e0386b1126"));
        RequireNetworkAction("https","fetch");RequireNetworkAction("ftp","fetch");
        if(request.Upload){RequireNetworkAction("https","offer");RequireNetworkAction("ftp","offer");}
        string root=Storage.Root;PrivateFtpProfile service;
        lock(gate)service=state.PrivateFtpProfiles.FirstOrDefault(item=>item.Id==request.Profile)??throw new FormatException(I18n.Diagnostic("Select the stored FTP profile.", "f316bc831a57"));
        var link=LocalLink.Select(service.Adapter,service.AdapterId);var peer=link.Peer(service.Peer);
        string remote=Ftp.PrivateResource(service,request.RemotePath);
        string local=Path.TrimEndingDirectorySeparator(LocalShareFiles.ValidatePath(request.LocalDirectory));
        if(!Directory.Exists(local))throw new FormatException(I18n.Diagnostic("Select an existing local folder.", "87725d9f67d9"));
        if(request.Upload&&(request.TargetName!=null||remote==service.Root))throw new FormatException(I18n.Diagnostic("Specify the new FTP subfolder in the destination path.", "f20cb2baf27e"));
        string target=local;TreeMember[] members;
        bool Allowed()=>PrivateFtpAllowed(root,service,"fetch")&&(!request.Upload||PrivateFtpAllowed(root,service,"offer"));
        using var owner=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);owner.CancelAfter(TimeSpan.FromMinutes(4));
        await using var session=await Ftp.PrivateSession.Connect(service,link,peer,Allowed,owner.Token).ConfigureAwait(false);
        if(request.Upload)
        {
            await session.EnsureNewTreeTarget(remote,owner.Token).ConfigureAwait(false);
            members=ReadLocalTransferTree(local,owner.Token);
            foreach(var member in members)_=Ftp.PrivateTreeChild(service,remote,member.Name);
        }
        else
        {
            string name=LocalSendProtocol.FileName(request.TargetName??(remote=="/"?"FTP":remote.Split('/')[^1]));
            target=LocalTreeChild(local,name);
            if(File.Exists(target)||Directory.Exists(target))throw new FormatException("Select a new FTP packet folder.");
            members=FtpTreeMembers(await session.ReadTree(remote,owner.Token).ConfigureAwait(false));
        }
        long bytes=TreeBytes(members,request.MaximumBytes);
        if(!request.Upload&&new DriveInfo(Path.GetPathRoot(local)!).AvailableFreeSpace<bytes)
            throw new IOException(I18n.Diagnostic("Free memory is missing on the receiving data carrier.", "4248b67c33e4"));
        TvLibrary.Require(root);if(!Allowed())throw new IOException(I18n.Diagnostic("The FTP profile has been changed.", "a86fc483182b"));
        string revision=BroadcastRevision(new{Root=root,Service=service.View,Link=link.View,Remote=remote,Local=local,Target=target,
            request.Upload,request.MaximumBytes,request.VerifyUpload,request.ConfirmServerRename,Members=members});
        return new(new(revision,service.Id,peer.ToString(),request.Upload,remote,target,
            members.Select(item=>new PrivateFtpTreeEntry(item.Name,item.Directory,item.Bytes,item.RemoteVersion??item.Modified?.ToString("O"))).ToArray(),
            bytes,request.Upload&&request.VerifyUpload,service.Mode,service.DataMode,request.Upload),service,link,peer,root,local,members);
    }

    public async Task<PrivateFtpTreeReview> PreviewPrivateFtpTree(PrivateFtpTreeRequest request,CancellationToken token)=>
        (await ReviewPrivateFtpTreeCore(request,token).ConfigureAwait(false)).Review;

    public async Task<PrivateFtpStatus> StartPrivateFtpTree(PrivateFtpTreeRequest request,CancellationToken token)
    {
        if(!request.Confirm||string.IsNullOrWhiteSpace(request.Revision))throw new FormatException(I18n.Diagnostic("Confirm FTP folder transfer.", "e1a3a300aa22"));
        var draft=await ReviewPrivateFtpTreeCore(request,token).ConfigureAwait(false);
        if(draft.Review.Revision!=request.Revision)throw new FormatException(I18n.Diagnostic("The FTP folder has been changed.", "e0e4311ab5de"));
        lock(gate)
        {
            TvLibrary.Require(draft.Root);token.ThrowIfCancellationRequested();
            if(privateFtpOperation!=null)throw new IOException(I18n.Diagnostic("A private FTP transmission is already running.", "8fe723e11ccc"));
            var stop=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);stop.CancelAfter(TimeSpan.FromHours(4));
            var operation=new PrivateFtpOperation(Guid.NewGuid().ToString("N"),stop);privateFtpOperation=operation;
            privateFtpStatus=new(operation.Id,"connecting",draft.Review.Profile,draft.Review.Upload?draft.Review.RemotePath.Split('/')[^1]:
                Path.GetFileName(draft.Review.LocalTarget),draft.Review.Upload,Total:draft.Review.TotalBytes,Tree:true,
                TotalFiles:draft.Members.Count(item=>!item.Directory));
            operation.Work=Task.Run(()=>RunPrivateFtpTree(operation,draft));return privateFtpStatus;
        }
    }

    private async Task RunPrivateFtpTree(PrivateFtpOperation operation,PrivateFtpTreeDraft draft)
    {
        var token=operation.Stop.Token;var started=DateTimeOffset.UtcNow;string? dataMode=null;
        var result=new FolderTransferResult("failed",0,[],null,"Private FTP connection could not be established.");
        bool Allowed()=>!token.IsCancellationRequested&&PrivateFtpAllowed(draft.Root,draft.Service,"fetch")&&
            (!draft.Review.Upload||PrivateFtpAllowed(draft.Root,draft.Service,"offer"));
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
        void Mode(string mode)
        {
            dataMode=mode;lock(gate)if(privateFtpOperation==operation)privateFtpStatus=privateFtpStatus with{DataMode=mode};
        }
        void Progress(FolderTransferProgress value)
        {
            lock(gate)if(privateFtpOperation==operation)privateFtpStatus=privateFtpStatus with{State=value.State,CurrentFile=value.CurrentFile,
                FilesCompleted=value.FilesCompleted,Bytes=value.Bytes,Staging=value.Staging};
        }
        try
        {
            await using var session=await Ftp.PrivateSession.Connect(draft.Service,draft.Link,draft.Peer,Allowed,token).ConfigureAwait(false);
            PrivateFtpReview FileReview(string path,long bytes,bool upload,string? modified)=>new("",draft.Service.Id,draft.Review.Peer,path,
                path.Split('/')[^1],upload,bytes,modified,Math.Max(1,bytes),draft.Service.Mode,draft.Service.DataMode,draft.Service.AtomicUpload);
            var remote=new RemoteFolderOperations((parent,name)=>Ftp.PrivateTreeChild(draft.Service,parent,name),Ftp.PrivateParent,
                async(path,ct)=>{var tree=await session.ReadTree(path,ct).ConfigureAwait(false);Mode(session.DataMode);return FtpTreeMembers(tree);},
                (member,output,progress,ct)=>session.Download(FileReview(member.RemotePath!,member.Bytes,false,member.RemoteVersion),output,progress,Mode,ct),
                session.CreateTreeFolder,(path,input,bytes,progress,ct)=>session.Upload(FileReview(path,bytes,true,null),input,progress,Mode,_=>{},ct),
                session.PublishTree);
            var plan=new FolderTransferPlan(draft.Root,operation.Id,draft.Review.Upload,draft.Review.RemotePath,draft.LocalDirectory,draft.Review.LocalTarget,
                draft.Members,draft.Review.VerifyUpload,"ftp",draft.Service.Mode=="plain"?"Privates FTP":"Privates FTPS");
            result=await TransferPrivateFolder(plan,remote,Allowed,Progress,token).ConfigureAwait(false);
        }
        catch(OperationCanceledException){result=result with{State="cancelled",Issue="FTP connection has been terminated or reached the time limit."};}
        catch(Exception error)when(error is not OutOfMemoryException)
        {result=result with{Issue=error is IOException or FormatException?TvLibrary.Title(error.Message,200):result.Issue};}
        finally
        {
            await guardStop.CancelAsync().ConfigureAwait(false);await guard.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            try
            {
                lock(gate)if(privateFtpOperation==operation)
                {
                    privateFtpOperation=null;
                    privateFtpStatus=privateFtpStatus with{State=result.State,Bytes=result.Bytes,CurrentFile=null,Issue=result.Issue,Staging=result.Staging,
                        FilesCompleted=result.Files.Count(item=>item.State!="partial"),DataMode=dataMode};
                    if(!LocalUsers.Locked&&Storage.Root==draft.Root)
                    {
                        var receipt=new PrivateFtpReceipt(operation.Id,draft.Review.Upload?"send":"receive",draft.Review.Peer,started,DateTimeOffset.UtcNow,
                            result.State,null,draft.Service.Mode,dataMode,result.Issue,result.Files,
                            draft.Review.Upload?draft.Review.RemotePath:draft.Review.LocalTarget,result.Staging);
                        _=TrySaveBoundedHistory(state.PrivateFtpHistory,receipt,256,value=>state.PrivateFtpHistory=value);
                    }
                }
            }
            finally{operation.Stop.Dispose();}
        }
    }
}
