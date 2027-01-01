using System.Globalization;

namespace MultiTunnelDL.Core;

public sealed record ObexFtpTreeRequest(string Profile,string[] RemotePath,string LocalDirectory,bool Upload=false,
    string? TargetName=null,long MaximumBytes=4294967296,bool VerifyUpload=true,bool ConfirmServerRename=false,
    string? Revision=null,bool Confirm=false);
public sealed record ObexFtpTreeEntry(string Name,bool Directory,long Bytes,string? Modified);
public sealed record ObexFtpTreeReview(string Revision,string Profile,string Peer,string[] RemotePath,string LocalDirectory,
    string Target,bool Upload,long TotalBytes,ObexFtpTreeEntry[] Entries,bool VerifyUpload,bool ServerRename);

public sealed partial class Engine
{
    private sealed record ObexFtpTreeDraft(ObexFtpTreeReview Review,ObexFtpProfile Service,string Root,
        string Remote,string Local,string Target,TreeMember[] Members);

    private static string ObexTreePath(string[] path)=>"/"+string.Join('/',ObexFtpProtocol.Path(path));
    private static string[] ObexTreeParts(string path)
    {
        if(!path.StartsWith('/')||path.StartsWith("//",StringComparison.Ordinal))
            throw new FormatException(I18n.Diagnostic("Invalid Bluetooth folder path.", "bc0d032468c4"));
        return path=="/"?[]:ObexFtpProtocol.Path(path[1..].Split('/'));
    }
    private static string ObexTreeParent(string path)
    {
        var parts=ObexTreeParts(path);return ObexTreePath(parts.Length==0?[]:parts[..^1]);
    }
    private static string ObexTreeChild(string path,string relative)
    {
        if(relative=="")return path;
        string[] suffix=LocalSendProtocol.RelativeName(relative).Split('/');
        return ObexTreePath([..ObexTreeParts(path),..suffix]);
    }
    private static DateTimeOffset? ObexTreeStamp(string? value)
    {
        string[] formats=["yyyyMMdd'T'HHmmss'Z'","yyyyMMdd'T'HHmmss","yyyyMMddHHmmss"];
        return DateTimeOffset.TryParseExact(value,formats,CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal|DateTimeStyles.AdjustToUniversal,out var date)?date:null;
    }
    private static TreeMember ObexTreeMember(string name,string remote,ObexFtpRow row)
    {
        if(!row.Directory&&row.Bytes is not (>=0 and <=uint.MaxValue))
            throw new FormatException(I18n.Diagnostic("The Bluetooth file server must specify the size of each file.", "108fd7ff77c1"));
        return new(name,row.Directory,row.Directory?0:row.Bytes!.Value,RemotePath:remote,Modified:ObexTreeStamp(row.Modified),
            RemoteVersion:row.Modified);
    }
    private static async Task<ObexFtpRow[]> ObexTreeList(ObexFtpClient client,string path,CancellationToken token)
    {
        await client.MoveTo(ObexTreeParts(path),token).ConfigureAwait(false);
        return await client.List(token).ConfigureAwait(false);
    }
    private static async Task<TreeMember[]> ReadObexTree(ObexFtpClient client,string path,long maximum,CancellationToken token)
    {
        var output=new List<TreeMember>();long bytes=0;
        if(path=="/")output.Add(new("",true,0,RemotePath:"/"));
        else
        {
            var root=(await ObexTreeList(client,ObexTreeParent(path),token).ConfigureAwait(false))
                .SingleOrDefault(row=>row.Name==ObexTreeParts(path)[^1]&&row.Directory)
                ??throw new IOException(I18n.Diagnostic("The Bluetooth source folder is not available.", "1e1825a804a2"));
            output.Add(ObexTreeMember("",path,root));
        }
        var pending=new Stack<(string Name,string Remote)>();pending.Push(("",path));
        while(pending.TryPop(out var directory))
        {
            token.ThrowIfCancellationRequested();
            var rows=await ObexTreeList(client,directory.Remote,token).ConfigureAwait(false);
            if(output.Count+rows.Length>1024)throw new FormatException(I18n.Diagnostic("The Bluetooth folder contains more than 1024 entries.", "ad0b04b250be"));
            foreach(var row in rows)
            {
                string name=LocalSendProtocol.RelativeName(directory.Name==""?row.Name:directory.Name+"/"+row.Name);
                string remote=ObexTreeChild(path,name);
                var member=ObexTreeMember(name,remote,row);
                if(member.Bytes>maximum-bytes)throw new IOException(I18n.Diagnostic("The Bluetooth folder exceeds the confirmed packet limit.", "256db22a6928"));
                bytes+=member.Bytes;output.Add(member);
                if(member.Directory)pending.Push((name,remote));
            }
        }
        if(output.Select(item=>item.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=output.Count)
            throw new FormatException(I18n.Diagnostic("The Bluetooth folder contains ambiguous file names.", "3bc80c8f36f9"));
        return output.OrderBy(item=>item.Name,StringComparer.Ordinal).ToArray();
    }
    private static async Task RequireNewObexTree(ObexFtpClient client,string path,CancellationToken token)
    {
        if(path=="/")throw new FormatException(I18n.Diagnostic("Choose a new Bluetooth subfolder.", "f4ad15996964"));
        var siblings=await ObexTreeList(client,ObexTreeParent(path),token).ConfigureAwait(false);
        string name=ObexTreeParts(path)[^1];
        if(siblings.Any(row=>row.Name.Equals(name,StringComparison.OrdinalIgnoreCase)))
            throw new IOException(I18n.Diagnostic("The Bluetooth destination folder already exists.", "8eebb8038aba"));
    }
    private async Task<ObexFtpTreeDraft> ReviewObexFtpTree(ObexFtpTreeRequest request,CancellationToken token)
    {
        TvLibrary.Require();
        if(offlineFixture||!request.Confirm||request.MaximumBytes is <1 or >1099511627776L||
            request.Upload&&!request.ConfirmServerRename||request.RemotePath==null)
            throw new FormatException(I18n.Diagnostic("The Bluetooth folder check, size limit and confirm the server-side publication for uploads.", "da394a30ca7f"));
        string root=Storage.Root;ObexFtpProfile service;
        lock(gate)service=state.ObexFtpProfiles.SingleOrDefault(profile=>profile.Id==request.Profile)
            ??throw new FormatException(I18n.Diagnostic("Select a Bluetooth file server profile.", "da702004f31c"));
        string remote=ObexTreePath(request.RemotePath);
        string local=Path.TrimEndingDirectorySeparator(LocalShareFiles.ValidatePath(request.LocalDirectory));
        if(!Directory.Exists(local))throw new FormatException(I18n.Diagnostic("Select an existing local folder.", "87725d9f67d9"));
        bool Allowed()=>ObexFtpAllowed(root,service,request.Upload);
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);deadline.CancelAfter(TimeSpan.FromMinutes(4));
        await using var client=await OpenObexFtp(service,Allowed,deadline.Token).ConfigureAwait(false);
        string target;TreeMember[] members;
        if(request.Upload)
        {
            if(request.TargetName!=null)throw new FormatException(I18n.Diagnostic("Specify the new Bluetooth subfolder in the destination path.", "c53f2bad1e4f"));
            await RequireNewObexTree(client,remote,deadline.Token).ConfigureAwait(false);
            members=ReadLocalTransferTree(local,deadline.Token);
            string temporary=ObexTreeChild(ObexTreeParent(remote),".mtdl-tree-"+new string('0',32)+".partial");
            foreach(var member in members)
            {
                if(member.Bytes>uint.MaxValue)throw new FormatException(I18n.Diagnostic("OBEX supports up to 4 GiB minus one byte per file.", "1d8fbd516ba2"));
                _=ObexTreeChild(temporary,member.Name);
            }
            target=remote;
        }
        else
        {
            string name=LocalSendProtocol.FileName(request.TargetName??(remote=="/"?"Bluetooth":request.RemotePath[^1]));
            target=LocalTreeChild(local,name);
            if(File.Exists(target)||Directory.Exists(target))throw new FormatException("Choose a new local package folder.");
            members=await ReadObexTree(client,remote,request.MaximumBytes,deadline.Token).ConfigureAwait(false);
        }
        long bytes=TreeBytes(members,request.MaximumBytes);
        if(!request.Upload&&new DriveInfo(Path.GetPathRoot(local)!).AvailableFreeSpace<bytes)
            throw new IOException(I18n.Diagnostic("Free memory is missing on the receiving data carrier.", "4248b67c33e4"));
        if(!Allowed())throw new IOException(I18n.Diagnostic("Bluetooth file server profile has been changed.", "688a310f0c5b"));
        string revision=BroadcastRevision(new{Root=root,Service=service.View,Remote=remote,Local=local,Target=target,
            request.Upload,request.MaximumBytes,request.VerifyUpload,request.ConfirmServerRename,Members=members});
        return new(new(revision,service.Id,service.Peer,request.RemotePath.ToArray(),local,target,request.Upload,bytes,
            members.Select(member=>new ObexFtpTreeEntry(member.Name,member.Directory,member.Bytes,member.RemoteVersion??member.Modified?.ToString("O"))).ToArray(),
            request.Upload&&request.VerifyUpload,request.Upload),service,root,remote,local,target,members);
    }
    public async Task<ObexFtpTreeReview> PreviewObexFtpTree(ObexFtpTreeRequest request,CancellationToken token)=>
        (await ReviewObexFtpTree(request,token).ConfigureAwait(false)).Review;
    public async Task<ObexFtpStatus> StartObexFtpTree(ObexFtpTreeRequest request,CancellationToken token)
    {
        if(!request.Confirm||string.IsNullOrWhiteSpace(request.Revision))throw new FormatException(I18n.Diagnostic("Confirm the Bluetooth folder transfer.", "541528b11b37"));
        var draft=await ReviewObexFtpTree(request,token).ConfigureAwait(false);
        if(draft.Review.Revision!=request.Revision)throw new FormatException(I18n.Diagnostic("The Bluetooth folder has been changed.", "c69400556a4a"));
        lock(gate)
        {
            TvLibrary.Require(draft.Root);token.ThrowIfCancellationRequested();
            if(obexFtpOperation!=null)throw new IOException(I18n.Diagnostic("A Bluetooth file server action is already running.", "daa80e10e904"));
            var stop=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);stop.CancelAfter(TimeSpan.FromHours(4));
            var operation=new ObexFtpOperation(Guid.NewGuid().ToString("N"),stop);obexFtpOperation=operation;
            obexFtpStatus=new(operation.Id,"connecting",request.Profile,draft.Review.Upload?request.RemotePath[^1]:Path.GetFileName(draft.Target),
                Total:draft.Review.TotalBytes,Tree:true,TotalFiles:draft.Members.Count(item=>!item.Directory));
            operation.Work=Task.Run(()=>RunObexFtpTree(operation,draft,request.MaximumBytes));return obexFtpStatus;
        }
    }
    private async Task RunObexFtpTree(ObexFtpOperation operation,ObexFtpTreeDraft draft,long maximum)
    {
        var token=operation.Stop.Token;
        var result=new FolderTransferResult("failed",0,[],null,"Bluetooth file server could not be opened.");
        bool Allowed()=>!token.IsCancellationRequested&&ObexFtpAllowed(draft.Root,draft.Service,draft.Review.Upload);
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
        void Progress(FolderTransferProgress value)
        {
            lock(gate)if(obexFtpOperation==operation)obexFtpStatus=obexFtpStatus with{State=value.State,Bytes=value.Bytes,
                FilesCompleted=value.FilesCompleted,CurrentFile=value.CurrentFile,Staging=value.Staging};
        }
        try
        {
            await using var client=await OpenObexFtp(draft.Service,Allowed,token).ConfigureAwait(false);
            async Task<string> Download(TreeMember member,Stream output,Action<long> progress,CancellationToken ct)
            {
                var remote=member.RemotePath!;
                var rows=await ObexTreeList(client,ObexTreeParent(remote),ct).ConfigureAwait(false);
                string name=ObexTreeParts(remote)[^1];
                var row=rows.SingleOrDefault(item=>item.Name==name&&!item.Directory)
                    ??throw new IOException(I18n.Diagnostic("The Bluetooth file is no longer present.", "8d583fe645a6"));
                if(row.Bytes!=member.Bytes||row.Modified!=member.RemoteVersion)throw new IOException(I18n.Diagnostic("The Bluetooth file has been changed.", "11f0e1a52899"));
                var received=await client.Download(name,output,member.Bytes,member.Bytes,(count,_)=>progress(count),ct).ConfigureAwait(false);
                return received.Hash;
            }
            async Task Create(string path,CancellationToken ct)
            {
                await RequireNewObexTree(client,path,ct).ConfigureAwait(false);
                await client.CreateFolder(ObexTreeParts(path)[^1],ct).ConfigureAwait(false);
            }
            async Task<string> Upload(string path,Stream input,long bytes,Action<long> progress,CancellationToken ct)
            {
                var rows=await ObexTreeList(client,ObexTreeParent(path),ct).ConfigureAwait(false);
                string name=ObexTreeParts(path)[^1];
                if(rows.Any(row=>row.Name.Equals(name,StringComparison.OrdinalIgnoreCase)))throw new IOException("The Bluetooth target file already exists.");
                return await client.Upload(name,input,bytes,progress,ct).ConfigureAwait(false);
            }
            async Task Publish(string stage,string path,CancellationToken ct)
            {
                if(ObexTreeParent(stage)!=ObexTreeParent(path))throw new IOException(I18n.Diagnostic("Bluetooth release requires the same parent folder.", "34f6eceef107"));
                await RequireNewObexTree(client,path,ct).ConfigureAwait(false);
                await client.Rename(ObexTreeParts(stage)[^1],ObexTreeParts(path)[^1],false,ct).ConfigureAwait(false);
                var rows=await client.List(ct).ConfigureAwait(false);
                if(rows.Any(row=>row.Name==ObexTreeParts(stage)[^1])||!rows.Any(row=>row.Directory&&row.Name==ObexTreeParts(path)[^1]))
                    throw new IOException(I18n.Diagnostic("The Bluetooth folder release could not be confirmed.", "aeef3031ef1c"));
            }
            var remote=new RemoteFolderOperations(ObexTreeChild,ObexTreeParent,(path,ct)=>ReadObexTree(client,path,maximum,ct),
                Download,Create,Upload,Publish);
            var plan=new FolderTransferPlan(draft.Root,operation.Id,draft.Review.Upload,draft.Remote,draft.Local,draft.Target,draft.Members,
                draft.Review.VerifyUpload,"obex-ftp","Bluetooth OBEX FTP");
            result=await TransferPrivateFolder(plan,remote,Allowed,Progress,token).ConfigureAwait(false);
        }
        catch(OperationCanceledException){result=result with{State="cancelled",Issue="Bluetooth folder transfer has ended."};}
        catch(Exception error)when(error is not OutOfMemoryException){result=result with{Issue=TvLibrary.Title(error.Message,200)};}
        finally
        {
            await guardStop.CancelAsync().ConfigureAwait(false);await guard.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            try
            {
                lock(gate)if(obexFtpOperation==operation)
                {
                    obexFtpOperation=null;
                    obexFtpStatus=obexFtpStatus with{State=result.State,Bytes=result.Bytes,Issue=result.Issue,CurrentFile=null,
                        Output=result.State is "sent" or "received" or "saved-unindexed"?draft.Target:null,
                        FilesCompleted=result.Files.Count(file=>file.State!="partial"),Staging=result.Staging};
                    if(!LocalUsers.Locked&&Storage.Root==draft.Root)
                    {
                        var receipt=new ObexFtpReceipt(operation.Id,draft.Service.Peer,draft.Review.Upload?"upload-folder":"download-folder",
                            obexFtpStatus.Name??"",draft.Review.RemotePath,result.State,result.Bytes,null,DateTimeOffset.UtcNow,
                            result.Issue,result.Files,draft.Target,result.Staging);
                        _=TrySaveBoundedHistory(state.ObexFtpHistory,receipt,128,value=>state.ObexFtpHistory=value);
                    }
                }
            }
            finally{operation.Stop.Dispose();}
        }
    }
}
