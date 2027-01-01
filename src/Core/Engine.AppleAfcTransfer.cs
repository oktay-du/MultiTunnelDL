using System.Globalization;

namespace MultiTunnelDL.Core;

public sealed record AppleAfcUploadRequest(string Serial,string File,string Target,long MaximumBytes=4294967296,
    string? PairRecordPath=null,string? AppIdentifier=null,bool ConfirmServerRename=false,bool Confirm=false,string? Revision=null);
public sealed record AppleAfcUploadReview(string Revision,string Serial,string? AppIdentifier,string File,string Target,long Bytes);
public sealed record AppleAfcEditRequest(string Serial,string Action,string Path,string? TargetName=null,AppleAfcEntry? Entry=null,
    string? PairRecordPath=null,string? AppIdentifier=null,bool ConfirmServerRename=false,bool Confirm=false,string? Revision=null);
public sealed record AppleAfcEditReview(string Revision,string Serial,string? AppIdentifier,string Action,string Path,string? Target,AppleAfcEntry? Entry);
public sealed record AppleAfcEditResult(bool Applied,bool OutcomeUnknown=false,AppleAfcEntry? Entry=null,string? Issue=null);
public sealed record AppleAfcTreeRequest(string Serial,string RemotePath,string LocalDirectory,bool Upload=false,
    string? TargetName=null,long MaximumBytes=4294967296,bool VerifyUpload=true,bool ConfirmServerRename=false,
    string? PairRecordPath=null,string? AppIdentifier=null,bool Confirm=false,string? Revision=null);
public sealed record AppleAfcTreeEntry(string Name,bool Directory,long Bytes,string? Modified);
public sealed record AppleAfcTreeReview(string Revision,string Serial,string? AppIdentifier,string RemotePath,string LocalDirectory,
    string Target,bool Upload,long TotalBytes,AppleAfcTreeEntry[] Entries,bool VerifyUpload);
public sealed record AppleAfcTransferReceipt(string Id,string Serial,string? AppIdentifier,string Action,string Name,string State,
    long Bytes,DateTimeOffset At,string? Sha256=null,string? Destination=null,string? Staging=null,string? Issue=null,
    LocalSendFileResult[]? Files=null);

public sealed partial class Engine
{
    private sealed record AppleUploadDraft(AppleAfcUploadReview Review,string Root,long Modified,string Sample,AppleAfcUploadRequest Request);
    private sealed record AppleTreeDraft(AppleAfcTreeReview Review,string Root,TreeMember[] Members,AppleAfcTreeRequest Request);

    public AppleAfcTransferReceipt[] AppleAfcHistory()
    {TvLibrary.Require();lock(gate)return state.AppleAfcHistory.ToArray();}
    private void SaveAppleAfcReceipt(string root,AppleAfcTransferReceipt receipt)
    {
        lock(gate)
            if(AppleUsbAllowed(root))_=TrySaveBoundedHistory(state.AppleAfcHistory,receipt,128,value=>state.AppleAfcHistory=value);
    }

    private async Task<AppleUploadDraft> ReviewAppleUpload(AppleAfcUploadRequest request,CancellationToken token)
    {
        TvLibrary.Require();
        if(offlineFixture||!request.Confirm||!request.ConfirmServerRename||request.MaximumBytes is <1 or >1099511627776L)
            throw new FormatException(I18n.Diagnostic("Confirm the file transfer and publication via the Apple renaming.", "b26753357a5d"));
        string root=Storage.Root,file=LocalShareFiles.ValidatePath(request.File),target=AppleAfc.PathName(request.Target);
        if(target=="/")throw new FormatException(I18n.Diagnostic("Select a new Apple file path.", "e438cd033cda"));
        using var input=LocalShareFiles.Open(file,true);
        if(input.Length>request.MaximumBytes)throw new IOException(I18n.Diagnostic("The file exceeds the confirmed upload limit.", "de2654cbfa95"));
        long length=input.Length,modified=File.GetLastWriteTimeUtc(input.SafeFileHandle).Ticks;
        string sample=LocalShareFiles.SampleSha256(input);
        var parent=await WithAppleUsb(new(request.Serial,request.PairRecordPath,true),async(session,ct)=>
        {
            await using var afc=await session.OpenAfc(request.AppIdentifier,ct).ConfigureAwait(false);
            await afc.RequireAbsent(target,ct).ConfigureAwait(false);
            return await afc.Info(AppleAfc.Parent(target),ct).ConfigureAwait(false);
        },token).ConfigureAwait(false);
        TvLibrary.Require(root);
        string revision=BroadcastRevision(new{Root=root,request.Serial,request.PairRecordPath,request.AppIdentifier,File=file,Target=target,
            Length=length,Modified=modified,Sample=sample,request.MaximumBytes,request.ConfirmServerRename,Parent=parent});
        return new(new(revision,request.Serial,request.AppIdentifier,file,target,length),root,modified,sample,request with{File=file,Target=target});
    }
    public async Task<AppleAfcUploadReview> PreviewAppleUpload(AppleAfcUploadRequest request,CancellationToken token)=>
        (await ReviewAppleUpload(request,token).ConfigureAwait(false)).Review;
    public async Task<AppleUsbTransferStatus> StartAppleUpload(AppleAfcUploadRequest request,CancellationToken token)
    {
        var draft=await ReviewAppleUpload(request,token).ConfigureAwait(false);
        if(draft.Review.Revision!=request.Revision)throw new IOException(I18n.Diagnostic("The file or Apple destination has been changed.", "8cb88ab5b0d4"));
        lock(gate)
        {
            TvLibrary.Require(draft.Root);token.ThrowIfCancellationRequested();
            var operation=NewAppleTransfer(request.Serial,Path.GetFileName(draft.Review.File),draft.Review.Bytes);
            appleUsbStatus=appleUsbStatus with{AppIdentifier=request.AppIdentifier};
            operation.Work=Task.Run(()=>RunAppleUpload(operation,draft));return appleUsbStatus;
        }
    }
    private async Task RunAppleUpload(PrivateMediaOperation operation,AppleUploadDraft draft)
    {
        var request=draft.Request;var token=operation.Stop.Token;
        string staging=AppleAfc.RelativeChild(AppleAfc.Parent(request.Target),".mtdl-file-"+operation.Id+".partial");
        string result="failed";string? issue=null,hash=null;bool entered=false,started=false,publishing=false;
        long bytes=0;
        bool Allowed()=>AppleUsbAllowed(draft.Root)&&!token.IsCancellationRequested;
        try
        {
            await appleUsbActions.WaitAsync(token).ConfigureAwait(false);entered=true;
            using var input=LocalShareFiles.Open(request.File,true);
            if(input.Length!=draft.Review.Bytes||File.GetLastWriteTimeUtc(input.SafeFileHandle).Ticks!=draft.Modified||
                LocalShareFiles.SampleSha256(input)!=draft.Sample)throw new IOException(I18n.Diagnostic("The confirmed source file has been changed.", "28822d7bbdec"));
            await using var session=await AppleUsbSession.Open(new(request.Serial,request.PairRecordPath,true),Allowed,token).ConfigureAwait(false);
            await using var afc=await session.OpenAfc(request.AppIdentifier,token).ConfigureAwait(false);
            await afc.RequireAbsent(request.Target,token).ConfigureAwait(false);
            await afc.RequireAbsent(staging,token).ConfigureAwait(false);
            started=true;
            AppleUsbProgress(operation,value=>value with{State="uploading",Staging=staging});
            hash=await afc.UploadNew(staging,input,draft.Review.Bytes,count=>
            {bytes=count;AppleUsbProgress(operation,value=>value with{Bytes=count});},token).ConfigureAwait(false);
            var staged=await afc.Info(staging,token).ConfigureAwait(false);
            AppleUsbProgress(operation,value=>value with{State="verifying",Sha256=hash});
            var checkedFile=await afc.CopyTo(staged,Stream.Null,draft.Review.Bytes,_=>{},token).ConfigureAwait(false);
            if(checkedFile.Hash!=hash||checkedFile.Bytes!=draft.Review.Bytes||
                File.GetLastWriteTimeUtc(input.SafeFileHandle).Ticks!=draft.Modified||
                LocalShareFiles.SampleSha256(input)!=draft.Sample)
                throw new IOException(I18n.Diagnostic("The source or Apple clip has been changed.", "9a9a4b275c9d"));
            publishing=true;AppleUsbProgress(operation,value=>value with{State="publishing"});
            _=await afc.RenameNew(staged,request.Target,token).ConfigureAwait(false);
            publishing=started=false;result="completed";
            AppleUsbProgress(operation,value=>value with{Percent=100,RemotePath=request.Target,Staging=null});
        }
        catch(OperationCanceledException){result=publishing?"publication-unknown":started?"partial":"cancelled";issue="Apple upload has been terminated.";}
        catch(Exception error)when(error is not OutOfMemoryException)
        {result=publishing?"publication-unknown":started?"partial":"failed";issue=TvLibrary.Title(error.Message,220);}
        finally
        {
            if(entered)appleUsbActions.Release();
            SaveAppleAfcReceipt(draft.Root,new(operation.Id,request.Serial,request.AppIdentifier,"upload",Path.GetFileName(request.File),result,bytes,
                DateTimeOffset.UtcNow,hash,result=="completed"?request.Target:null,started?staging:null,issue));
            FinishAppleTransfer(operation,result,issue);
        }
    }

    private static async Task<AppleAfcEditReview> ReviewAppleEdit(AppleAfc afc,AppleAfcEditRequest request,string root,CancellationToken token)
    {
        string path=AppleAfc.PathName(request.Path);AppleAfcEntry? entry=null;string? target=null;
        if(request.Action=="mkdir")
        {
            await afc.RequireDirectory(path,token).ConfigureAwait(false);
            target=AppleAfc.RelativeChild(path,LocalSendProtocol.FileName(request.TargetName??""));
            await afc.RequireAbsent(target,token).ConfigureAwait(false);
        }
        else if(request.Action is "rename" or "delete")
        {
            if(path=="/")throw new FormatException(I18n.Diagnostic("Keep the root folder of Apple release.", "fcc4885128bd"));
            await afc.ValidateParents(path,token).ConfigureAwait(false);
            entry=await afc.Info(path,token).ConfigureAwait(false);
            if(request.Entry!=entry||entry.Kind is not ("file" or "directory"))
                throw new IOException(I18n.Diagnostic("The selected Apple file or folder has been changed.", "e2be9c620fb3"));
            if(request.Action=="rename")
            {
                if(!request.ConfirmServerRename)throw new FormatException(I18n.Diagnostic("Confirm the renaming by Apple file service.", "0ed3e3583040"));
                target=AppleAfc.RelativeChild(AppleAfc.Parent(path),LocalSendProtocol.FileName(request.TargetName??""));
                await afc.RequireAbsent(target,token).ConfigureAwait(false);
            }
            else if(entry.Kind=="directory"&&(await afc.ListAll(path,1,token).ConfigureAwait(false)).Length>0)
                throw new FormatException(I18n.Diagnostic("Just remove an empty Apple folder.", "aff8fabedae3"));
        }
        else throw new FormatException(I18n.Diagnostic("Unknown Apple file operation.", "5227caedb93f"));
        string revision=BroadcastRevision(new{Root=root,request.Serial,request.PairRecordPath,request.AppIdentifier,request.Action,Path=path,
            Target=target,Entry=entry,request.ConfirmServerRename});
        return new(revision,request.Serial,request.AppIdentifier,request.Action,path,target,entry);
    }
    public Task<AppleAfcEditReview> PreviewAppleEdit(AppleAfcEditRequest request,CancellationToken token)=>
        WithAppleUsb(new(request.Serial,request.PairRecordPath,request.Confirm),async(session,ct)=>
        {
            string root=Storage.Root;await using var afc=await session.OpenAfc(request.AppIdentifier,ct).ConfigureAwait(false);
            return await ReviewAppleEdit(afc,request,root,ct).ConfigureAwait(false);
        },token);
    public Task<AppleAfcEditResult> ApplyAppleEdit(AppleAfcEditRequest request,CancellationToken token)=>
        WithAppleUsb(new(request.Serial,request.PairRecordPath,request.Confirm),async(session,ct)=>
        {
            string root=Storage.Root;await using var afc=await session.OpenAfc(request.AppIdentifier,ct).ConfigureAwait(false);
            var review=await ReviewAppleEdit(afc,request,root,ct).ConfigureAwait(false);
            if(review.Revision!=request.Revision)throw new IOException(I18n.Diagnostic("Apple file operation has been changed since the preview.", "a002967a21d0"));
            try
            {
                AppleAfcEntry? result;
                switch(review.Action)
                {
                    case "mkdir":result=await afc.MakeDirectory(review.Target!,ct).ConfigureAwait(false);break;
                    case "rename":result=await afc.RenameNew(review.Entry!,review.Target!,ct).ConfigureAwait(false);break;
                    default:await afc.Remove(review.Entry!,ct).ConfigureAwait(false);result=null;break;
                }
                SaveAppleAfcReceipt(root,new(Guid.NewGuid().ToString("N"),request.Serial,request.AppIdentifier,review.Action,review.Path,
                    "completed",0,DateTimeOffset.UtcNow,Destination:review.Target));
                return new AppleAfcEditResult(true,Entry:result);
            }
            catch(Exception error)when(error is IOException or OperationCanceledException)
            {
                string issue=TvLibrary.Title(error.Message,200);
                SaveAppleAfcReceipt(root,new(Guid.NewGuid().ToString("N"),request.Serial,request.AppIdentifier,review.Action,review.Path,
                    "unknown",0,DateTimeOffset.UtcNow,Destination:review.Target,Issue:issue));
                return new(false,true,Issue:issue);
            }
        },token);

    private static DateTimeOffset? AppleFileStamp(string? value)
    {
        if(!long.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out long nanos)||nanos<0)return null;
        try{return DateTimeOffset.FromUnixTimeMilliseconds(nanos/1000000);}
        catch(ArgumentOutOfRangeException){return null;}
    }
    private static TreeMember AppleTreeMember(string name,AppleAfcEntry entry)
    {
        if(entry.Kind is not ("file" or "directory")||entry.Kind=="file"&&entry.Bytes is not (>=0))
            throw new IOException(I18n.Diagnostic("The Apple folder contains a shortcut or file without a valid size.", "49c2f023da67"));
        return new(name,entry.Kind=="directory",entry.Kind=="directory"?0:entry.Bytes!.Value,
            RemotePath:entry.Path,Modified:AppleFileStamp(entry.Modified),RemoteVersion:entry.Modified);
    }
    private static async Task<TreeMember[]> ReadAppleTree(AppleAfc afc,string path,long maximum,CancellationToken token)
    {
        await afc.RequireDirectory(path,token).ConfigureAwait(false);
        var root=await afc.Info(path,token).ConfigureAwait(false);
        var members=new List<TreeMember>{AppleTreeMember("",root)};
        var pending=new Stack<(string Relative,string Path)>();pending.Push(("",path));
        long total=0;
        while(pending.TryPop(out var current))
        {
            token.ThrowIfCancellationRequested();
            var children=await afc.ListAll(current.Path,1024-members.Count,token).ConfigureAwait(false);
            foreach(var entry in children)
            {
                string relative=LocalSendProtocol.RelativeName(current.Relative.Length==0?entry.Name:current.Relative+"/"+entry.Name);
                var member=AppleTreeMember(relative,entry);
                if(member.Bytes>maximum-total)throw new IOException(I18n.Diagnostic("The Apple folder exceeds the confirmed package size.", "cd5b23408c0a"));
                total+=member.Bytes;members.Add(member);
                if(member.Directory)pending.Push((relative,member.RemotePath!));
            }
        }
        if(members.Select(member=>member.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=members.Count)
            throw new IOException(I18n.Diagnostic("The Apple folder contains ambiguous local file names.", "b0330f7eade6"));
        return members.OrderBy(member=>member.Name,StringComparer.Ordinal).ToArray();
    }
    private async Task<AppleTreeDraft> ReviewAppleTree(AppleAfcTreeRequest request,CancellationToken token)
    {
        TvLibrary.Require();
        if(offlineFixture||!request.Confirm||request.MaximumBytes is <1 or >1099511627776L||request.Upload&&!request.ConfirmServerRename)
            throw new FormatException(I18n.Diagnostic("Confirm the Apple folder transfer and the server-side renaming for uploads.", "974943461db3"));
        string root=Storage.Root,remote=AppleAfc.PathName(request.RemotePath);
        string local=Path.TrimEndingDirectorySeparator(LocalShareFiles.ValidatePath(request.LocalDirectory));
        if(!Directory.Exists(local))throw new FormatException(I18n.Diagnostic("Select an existing local folder.", "87725d9f67d9"));
        string target;TreeMember[] members;
        if(request.Upload)
        {
            if(request.TargetName!=null||remote=="/")throw new FormatException(I18n.Diagnostic("Specify a new Apple destination folder in the destination path.", "3e540f85fa4b"));
            target=remote;
            members=ReadLocalTransferTree(local,token);
            await WithAppleUsb(new(request.Serial,request.PairRecordPath,true),async(session,ct)=>
            {
                await using var afc=await session.OpenAfc(request.AppIdentifier,ct).ConfigureAwait(false);
                await afc.RequireAbsent(remote,ct).ConfigureAwait(false);
                return true;
            },token).ConfigureAwait(false);
            string temporary=AppleAfc.RelativeChild(AppleAfc.Parent(remote),".mtdl-tree-"+new string('0',32)+".partial");
            foreach(var member in members)_=AppleAfc.RelativeChild(temporary,member.Name);
        }
        else
        {
            string folder=LocalSendProtocol.FileName(request.TargetName??(remote=="/"?"Apple files":remote.Split('/')[^1]));
            target=LocalTreeChild(local,folder);
            if(File.Exists(target)||Directory.Exists(target))throw new IOException("Choose a new local reception folder.");
            members=await WithAppleUsb(new(request.Serial,request.PairRecordPath,true),async(session,ct)=>
            {
                await using var afc=await session.OpenAfc(request.AppIdentifier,ct).ConfigureAwait(false);
                return await ReadAppleTree(afc,remote,request.MaximumBytes,ct).ConfigureAwait(false);
            },token,TimeSpan.FromMinutes(4)).ConfigureAwait(false);
        }
        long bytes=TreeBytes(members,request.MaximumBytes);
        if(!request.Upload&&new DriveInfo(Path.GetPathRoot(local)!).AvailableFreeSpace<bytes)
            throw new IOException(I18n.Diagnostic("Free memory is missing on the receiving data carrier.", "4248b67c33e4"));
        TvLibrary.Require(root);
        string revision=BroadcastRevision(new{Root=root,request.Serial,request.PairRecordPath,request.AppIdentifier,Remote=remote,
            Local=local,Target=target,request.Upload,request.MaximumBytes,request.VerifyUpload,request.ConfirmServerRename,Members=members});
        return new(new(revision,request.Serial,request.AppIdentifier,remote,local,target,request.Upload,bytes,
            members.Select(member=>new AppleAfcTreeEntry(member.Name,member.Directory,member.Bytes,member.RemoteVersion??member.Modified?.ToString("O"))).ToArray(),
            request.Upload&&request.VerifyUpload),root,members,request with{RemotePath=remote,LocalDirectory=local});
    }
    public async Task<AppleAfcTreeReview> PreviewAppleTree(AppleAfcTreeRequest request,CancellationToken token)=>
        (await ReviewAppleTree(request,token).ConfigureAwait(false)).Review;
    public async Task<AppleUsbTransferStatus> StartAppleTree(AppleAfcTreeRequest request,CancellationToken token)
    {
        var draft=await ReviewAppleTree(request,token).ConfigureAwait(false);
        if(request.Revision!=draft.Review.Revision)throw new IOException(I18n.Diagnostic("Apple folder transfer has been changed since the preview.", "8d68667a210a"));
        lock(gate)
        {
            TvLibrary.Require(draft.Root);token.ThrowIfCancellationRequested();
            var operation=NewAppleTransfer(request.Serial,request.Upload?draft.Review.Target.Split('/')[^1]:Path.GetFileName(draft.Review.Target),draft.Review.TotalBytes);
            appleUsbStatus=appleUsbStatus with{Tree=true,TotalFiles=draft.Members.Count(member=>!member.Directory),AppIdentifier=request.AppIdentifier};
            operation.Work=Task.Run(()=>RunAppleTree(operation,draft));return appleUsbStatus;
        }
    }
    private async Task RunAppleTree(PrivateMediaOperation operation,AppleTreeDraft draft)
    {
        var request=draft.Request;var review=draft.Review;var token=operation.Stop.Token;
        bool entered=false;
        bool Allowed()=>AppleUsbAllowed(draft.Root)&&!token.IsCancellationRequested;
        var result=new FolderTransferResult("failed",0,[],null,"The selected Apple file service could not be opened.");
        try
        {
            await appleUsbActions.WaitAsync(token).ConfigureAwait(false);entered=true;
            await using var session=await AppleUsbSession.Open(new(request.Serial,request.PairRecordPath,true),Allowed,token).ConfigureAwait(false);
            await using var afc=await session.OpenAfc(request.AppIdentifier,token).ConfigureAwait(false);
            async Task<string> Download(TreeMember member,Stream output,Action<long> progress,CancellationToken ct)
            {
                var item=await afc.Info(member.RemotePath!,ct).ConfigureAwait(false);
                if(AppleTreeMember(member.Name,item)!=member)throw new IOException(I18n.Diagnostic("The Apple file has been changed.", "afee08f2e766"));
                return (await afc.CopyTo(item,output,member.Bytes,progress,ct).ConfigureAwait(false)).Hash;
            }
            async Task Publish(string stage,string target,CancellationToken ct)
            {
                var entry=await afc.Info(stage,ct).ConfigureAwait(false);
                if(entry.Kind!="directory")throw new IOException(I18n.Diagnostic("The Apple interlink has been changed.", "fe1a70f92a83"));
                _=await afc.RenameNew(entry,target,ct).ConfigureAwait(false);
            }
            var remote=new RemoteFolderOperations(AppleAfc.RelativeChild,AppleAfc.Parent,
                (path,ct)=>ReadAppleTree(afc,path,request.MaximumBytes,ct),Download,
                async(path,ct)=>{_=await afc.MakeDirectory(path,ct).ConfigureAwait(false);},afc.UploadNew,Publish);
            var plan=new FolderTransferPlan(draft.Root,operation.Id,review.Upload,review.RemotePath,review.LocalDirectory,review.Target,
                draft.Members,review.VerifyUpload,"apple-usb","Apple USB");
            result=await TransferPrivateFolder(plan,remote,Allowed,progress=>
                AppleUsbProgress(operation,value=>value with{State=progress.State,Bytes=progress.Bytes,FilesCompleted=progress.FilesCompleted,
                    CurrentFile=progress.CurrentFile,Staging=progress.Staging}),token).ConfigureAwait(false);
        }
        catch(OperationCanceledException){result=result with{State="cancelled",Issue="Apple folder transfer ended."};}
        catch(Exception error)when(error is not OutOfMemoryException){result=result with{Issue=TvLibrary.Title(error.Message,220)};}
        finally
        {
            if(entered)appleUsbActions.Release();
            string stateName=result.State is "received" or "sent"?"completed":result.State;
            AppleUsbProgress(operation,value=>value with{Bytes=result.Bytes,CurrentFile=null,FilesCompleted=result.Files.Count(file=>file.State!="partial"),
                Staging=result.Staging,RemotePath=result.State is "sent" or "received" or "saved-unindexed"?review.Target:null});
            SaveAppleAfcReceipt(draft.Root,new(operation.Id,request.Serial,request.AppIdentifier,request.Upload?"upload-folder":"download-folder",
                review.Target,stateName,result.Bytes,DateTimeOffset.UtcNow,Destination:result.State is "sent" or "received" or "saved-unindexed"?review.Target:null,
                Staging:result.Staging,Issue:result.Issue,Files:result.Files));
            FinishAppleTransfer(operation,stateName,result.Issue);
        }
    }
}
