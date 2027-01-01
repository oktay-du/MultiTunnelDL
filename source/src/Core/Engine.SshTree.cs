using System.Net;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

public sealed record SshTreeRequest(string Profile,string RemotePath,string LocalDirectory,bool Upload=false,string? TargetName=null,
    long MaximumBytes=1073741824,bool VerifyUpload=true,string? Revision=null,bool Confirm=false);
public sealed record SshTreeEntry(string Name,bool Directory,long Bytes,DateTimeOffset? Modified);
public sealed record SshTreeReview(string Revision,string Profile,string Peer,bool Upload,string RemotePath,string LocalTarget,
    SshTreeEntry[] Entries,long TotalBytes,bool VerifyUpload,string Fingerprint);

public sealed partial class Engine
{
    private sealed record SshTreeDraft(SshTreeReview Review,SshFileProfile Service,LocalLink Link,IPAddress Peer,string Root,
        string LocalDirectory,TreeMember[] Members);

    private static TreeMember[] SftpMembers(SshFileEntry[] entries)=>entries.Select(entry=>
        new TreeMember(entry.Name,entry.Directory,entry.Bytes,entry.Path,Modified:entry.Modified)).ToArray();

    private async Task<SshTreeDraft> ReviewSshTreeCore(SshTreeRequest request,CancellationToken token)
    {
        TvLibrary.Require();
        if(offlineFixture||!request.Confirm||string.IsNullOrWhiteSpace(request.LocalDirectory)||request.MaximumBytes is <1 or >1099511627776)
            throw new FormatException(I18n.Diagnostic("Confirm the SFTP folder check and size limitation.", "681c3975aab0"));
        RequireNetworkAction("https","fetch");
        if(request.Upload)RequireNetworkAction("https","offer");
        string root=Storage.Root;SshFileProfile service;
        lock(gate)service=state.SshFileProfiles.FirstOrDefault(item=>item.Id==request.Profile)??throw new FormatException(I18n.Diagnostic("Select the saved SSH profile.", "792ed3f9ed8a"));
        var link=LocalLink.Select(service.Adapter,service.AdapterId);var peer=link.Peer(service.Peer);
        string remote=SshFileClient.Resource(service,request.RemotePath);
        string local=Path.TrimEndingDirectorySeparator(LocalShareFiles.ValidatePath(request.LocalDirectory));
        if(!Directory.Exists(local))throw new FormatException(I18n.Diagnostic("Select an existing local folder.", "87725d9f67d9"));
        if(request.Upload&&request.TargetName!=null)throw new FormatException(I18n.Diagnostic("Specify the new destination folder in the SFTP path.", "44a4e1c4e09f"));
        string target=local;
        TreeMember[] members;
        bool Allowed()=>SshFileAllowed(root,service,"fetch")&&(!request.Upload||SshFileAllowed(root,service,"offer"));
        using var owner=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        owner.CancelAfter(TimeSpan.FromMinutes(3));
        await using var session=await SshFileClient.OpenSftp(service,link,peer,Allowed,owner.Token).ConfigureAwait(false);
        if(request.Upload)
        {
            await SshFileClient.EnsureNewTreeTarget(session.Client,service,remote,owner.Token).ConfigureAwait(false);
            members=ReadLocalTransferTree(local,owner.Token);
            foreach(var member in members)_=SshFileClient.TreeChild(service,remote,member.Name);
        }
        else
        {
            string name=LocalSendProtocol.FileName(request.TargetName??(remote=="/"?"SFTP":remote.Split('/')[^1]));
            target=LocalTreeChild(local,name);
            if(File.Exists(target)||Directory.Exists(target))throw new FormatException("Select a new local package folder.");
            members=SftpMembers(await SshFileClient.ReadTree(session.Client,service,remote,owner.Token).ConfigureAwait(false));
        }
        long bytes=TreeBytes(members,request.MaximumBytes);
        if(!request.Upload&&new DriveInfo(Path.GetPathRoot(local)!).AvailableFreeSpace<bytes)
            throw new IOException(I18n.Diagnostic("Free memory is missing on the receiving data carrier.", "4248b67c33e4"));
        TvLibrary.Require(root);
        if(!Allowed())throw new IOException(I18n.Diagnostic("The SFTP profile has been changed.", "4c63a7ba1c26"));
        string revision=BroadcastRevision(new{Root=root,Service=service.View,service.KeyHash,Link=link.View,Remote=remote,Local=local,
            Target=target,request.Upload,request.MaximumBytes,request.VerifyUpload,Members=members});
        return new(new(revision,service.Id,peer.ToString(),request.Upload,remote,target,
            members.Select(item=>new SshTreeEntry(item.Name,item.Directory,item.Bytes,item.Modified)).ToArray(),bytes,
            request.Upload&&request.VerifyUpload,service.Fingerprint),service,link,peer,root,local,members);
    }

    public async Task<SshTreeReview> PreviewSshTree(SshTreeRequest request,CancellationToken token)=>
        (await ReviewSshTreeCore(request,token).ConfigureAwait(false)).Review;

    public async Task<SshFileStatus> StartSshTree(SshTreeRequest request,CancellationToken token)
    {
        if(!request.Confirm||string.IsNullOrWhiteSpace(request.Revision))throw new FormatException(I18n.Diagnostic("Confirm the SFTP folder transfer.", "172fa31c6458"));
        var draft=await ReviewSshTreeCore(request,token).ConfigureAwait(false);
        if(draft.Review.Revision!=request.Revision)throw new FormatException(I18n.Diagnostic("The SFTP folder has been changed.", "ea3ef2fffc02"));
        lock(gate)
        {
            TvLibrary.Require(draft.Root);token.ThrowIfCancellationRequested();
            if(sshFileOperation!=null)throw new IOException(I18n.Diagnostic("An SSH file transfer is already running.", "447825983195"));
            var stop=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);stop.CancelAfter(TimeSpan.FromHours(4));
            var operation=new SshFileOperation(Guid.NewGuid().ToString("N"),stop);sshFileOperation=operation;
            sshFileStatus=new(operation.Id,"connecting",draft.Review.Profile,
                draft.Review.Upload?draft.Review.RemotePath.Split('/')[^1]:Path.GetFileName(draft.Review.LocalTarget),draft.Review.Upload,
                Total:draft.Review.TotalBytes,Protocol:"SFTP",Tree:true,TotalFiles:draft.Members.Count(item=>!item.Directory));
            operation.Work=Task.Run(()=>RunSshTree(operation,draft));
            return sshFileStatus;
        }
    }

    private async Task RunSshTree(SshFileOperation operation,SshTreeDraft draft)
    {
        var token=operation.Stop.Token;var started=DateTimeOffset.UtcNow;
        var result=new FolderTransferResult("failed",0,[],null,"SFTP connection could not be established.");
        bool Allowed()=>!token.IsCancellationRequested&&SshFileAllowed(draft.Root,draft.Service,"fetch")&&
            (!draft.Review.Upload||SshFileAllowed(draft.Root,draft.Service,"offer"));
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
            lock(gate)if(sshFileOperation==operation)sshFileStatus=sshFileStatus with{State=value.State,CurrentFile=value.CurrentFile,
                Bytes=value.Bytes,FilesCompleted=value.FilesCompleted,Staging=value.Staging};
        }
        try
        {
            await using var session=await SshFileClient.OpenSftp(draft.Service,draft.Link,draft.Peer,Allowed,token).ConfigureAwait(false);
            var client=session.Client;
            var remote=new RemoteFolderOperations((parent,name)=>SshFileClient.TreeChild(draft.Service,parent,name),SshFileClient.Parent,
                async(path,ct)=>SftpMembers(await SshFileClient.ReadTree(client,draft.Service,path,ct).ConfigureAwait(false)),
                (member,output,progress,ct)=>SshFileClient.ReadTreeFile(client,draft.Service,
                    new(member.RemotePath!,member.Name,false,member.Bytes,member.Modified),output,progress,Allowed,ct),
                (path,ct)=>SshFileClient.CreateTreeFolder(client,draft.Service,path,ct),
                (path,input,bytes,progress,ct)=>SshFileClient.WriteTreeFile(client,draft.Service,path,input,bytes,progress,Allowed,ct),
                (stage,target,ct)=>SshFileClient.PublishTree(client,draft.Service,stage,target,ct));
            var plan=new FolderTransferPlan(draft.Root,operation.Id,draft.Review.Upload,draft.Review.RemotePath,draft.LocalDirectory,draft.Review.LocalTarget,
                draft.Members,draft.Review.VerifyUpload,"sftp","SFTP");
            result=await TransferPrivateFolder(plan,remote,Allowed,Progress,token).ConfigureAwait(false);
        }
        catch(OperationCanceledException){result=result with{State="cancelled",Issue="SFTP connection was terminated."};}
        catch(Exception error)when(error is not OutOfMemoryException)
        {result=result with{Issue=error is IOException or FormatException?TvLibrary.Title(error.Message,200):
            error is Renci.SshNet.Common.SshAuthenticationException?"SSH application was rejected.":result.Issue};}
        finally
        {
            await guardStop.CancelAsync().ConfigureAwait(false);await guard.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            try
            {
                lock(gate)if(sshFileOperation==operation)
                {
                    sshFileOperation=null;sshFileStatus=sshFileStatus with{State=result.State,Bytes=result.Bytes,Issue=result.Issue,CurrentFile=null,
                        FilesCompleted=result.Files.Count(item=>item.State!="partial"),Staging=result.Staging};
                    if(!LocalUsers.Locked&&Storage.Root==draft.Root)
                    {
                        var receipt=new SshFileReceipt(operation.Id,draft.Review.Upload?"send":"receive",draft.Review.Peer,started,
                            DateTimeOffset.UtcNow,result.State,null,"SFTP",result.Issue,result.Files,
                            draft.Review.Upload?draft.Review.RemotePath:draft.Review.LocalTarget,result.Staging);
                        _=TrySaveBoundedHistory(state.SshFileHistory,receipt,256,value=>state.SshFileHistory=value);
                    }
                }
            }
            finally{operation.Stop.Dispose();}
        }
    }
}
