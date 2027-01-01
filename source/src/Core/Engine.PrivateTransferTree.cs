using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    private sealed record TreeMember(string Name,bool Directory,long Bytes,string? RemotePath=null,string? LocalPath=null,
        DateTimeOffset? Modified=null,long LocalModified=0,string? Sample=null,string? ETag=null,string? RemoteVersion=null);

    private static string LocalTreeChild(string root,string relative)
    {
        if(relative=="")return root;
        string path=Path.GetFullPath(Path.Combine(root,LocalSendProtocol.RelativeName(relative).Replace('/',Path.DirectorySeparatorChar)));
        string prefix=Path.EndsInDirectorySeparator(root)?root:root+Path.DirectorySeparatorChar;
        if(!path.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))
            throw new FormatException(I18n.Diagnostic("The file is outside the selected folder.", "a43e738d8c4a"));
        _=LocalShareFiles.ValidateLocalOutputDirectory(Path.GetDirectoryName(path)!);
        if(File.Exists(path)||Directory.Exists(path))LocalShareFiles.ValidatePath(path);
        return path;
    }
    private static TreeMember[] ReadLocalTransferTree(string directory,CancellationToken token)
    {
        var members=new List<TreeMember>();
        foreach(var member in LocalSendProtocol.FolderMembers(directory))
        {
            token.ThrowIfCancellationRequested();
            string relative=member.Path.Equals(directory,StringComparison.OrdinalIgnoreCase)?"":LocalSendProtocol.RelativeName(Path.GetRelativePath(directory,member.Path).Replace('\\','/'));
            if(member.Directory)
            {
                var stamp=Directory.GetLastWriteTimeUtc(member.Path);
                members.Add(new(relative,true,0,LocalPath:member.Path,Modified:new DateTimeOffset(stamp),LocalModified:stamp.Ticks));
            }
            else
            {
                using var file=LocalShareFiles.Open(member.Path,true);
                var stamp=File.GetLastWriteTimeUtc(file.SafeFileHandle);
                members.Add(new(relative,false,file.Length,LocalPath:member.Path,Modified:new DateTimeOffset(stamp),
                    LocalModified:stamp.Ticks,Sample:LocalShareFiles.SampleSha256(file)));
            }
        }
        if(members.Count>1024||members.Select(item=>item.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=members.Count)
            throw new FormatException(I18n.Diagnostic("The folder contains more than 1024 or ambiguous resources.", "6cd950f79207"));
        return members.OrderBy(item=>item.Name,StringComparer.Ordinal).ToArray();
    }
    private static long TreeBytes(TreeMember[] members,long maximum)
    {
        long bytes=0;
        foreach(var file in members.Where(item=>!item.Directory))
        {
            if(file.Bytes<0||file.Bytes>maximum-bytes)throw new IOException(I18n.Diagnostic("The folder exceeds the selected size limit.", "53f7148c9ce2"));
            bytes+=file.Bytes;
        }
        return bytes;
    }
    private static async Task VerifyLocalTransferTree(string staging,TreeMember[] expected,List<LocalSendFileResult> results,CancellationToken token)
    {
        var stagedMembers=ReadLocalTransferTree(staging,token);
        if(!expected.Select(item=>(item.Name,item.Directory,item.Bytes)).SequenceEqual(
            stagedMembers.Select(item=>(item.Name,item.Directory,item.Bytes))))
            throw new IOException(I18n.Diagnostic("The local intermediate folder does not match the preview.", "68eaa6345038"));
        for(int i=0;i<results.Count;i++)
        {
            var result=results[i];
            using var checkedFile=LocalShareFiles.Open(LocalTreeChild(staging,result.Name),true);
            if(checkedFile.Length!=result.Bytes||ContentFiles.Hex(await SHA256.HashDataAsync(checkedFile,token).ConfigureAwait(false))!=result.Sha256)
                throw new IOException(I18n.Diagnostic("A file in the local interface folder has been changed.", "9b621649f3f0"));
            results[i]=result with{HashVerified=true};
        }
    }
    private bool RegisterReceivedTree(string destination,List<LocalSendFileResult> files,string kind,string label)
    {
        var added=new List<DownloadItem>();var events=state.TaskEvents.ToArray();long sequence=state.TaskEventSequence;
        try
        {
            for(int i=0;i<files.Count;i++)
            {
                var file=files[i];string path=LocalTreeChild(destination,file.Name);
                var job=new DownloadItem(Guid.NewGuid().ToString("N")[..12],kind+"-completed:"+Guid.NewGuid().ToString("N"),label)
                {
                    Kind=kind,Status="Finished",File=path,Bytes=file.Bytes,Total=file.Bytes,OwnedOutput=true,CompletedAt=DateTimeOffset.UtcNow,
                    SearchSource=label+(kind=="apple-usb"?" · USB":" · Home network"),Package=Path.GetFileName(destination),PackageIndex=i,
                    Checksum=new("SHA256",file.Sha256!.ToUpperInvariant(),null,DateTimeOffset.UtcNow)
                };
                added.Add(job);state.Jobs.Add(job);TaskEvent(job,"created");TaskEvent(job,"finished");
                files[i]=file with{State="received",JobId=job.Id};
            }
            Storage.Save(state);return true;
        }
        catch(Exception error)when(error is not OutOfMemoryException)
        {
            foreach(var job in added)state.Jobs.Remove(job);
            state.TaskEvents.Clear();state.TaskEvents.AddRange(events);state.TaskEventSequence=sequence;
            for(int i=0;i<files.Count;i++)files[i]=files[i] with{State="saved-unindexed",JobId=null};
            return false;
        }
    }
    private bool RegisterReceivedFolder(string profile,string destination,List<LocalSendFileResult> files,string kind,string label,CancellationToken token)
    {
        lock(gate)
        {
            TvLibrary.Require(profile);RequireNetworkAction("https","fetch");token.ThrowIfCancellationRequested();
            return RegisterReceivedTree(destination,files,kind,label);
        }
    }
    private sealed record FolderTransferPlan(string Root,string OperationId,bool Upload,string RemotePath,string LocalDirectory,
        string LocalTarget,TreeMember[] Members,bool VerifyUpload,string Kind,string Label);
    private sealed record FolderTransferProgress(string State,string? CurrentFile,long Bytes,int FilesCompleted,string? Staging);
    private sealed record FolderTransferResult(string State,long Bytes,LocalSendFileResult[] Files,string? Staging,string? Issue);
    private sealed record RemoteFolderOperations(
        Func<string,string,string> Child,Func<string,string> Parent,
        Func<string,CancellationToken,Task<TreeMember[]>> Read,
        Func<TreeMember,Stream,Action<long>,CancellationToken,Task<string>> Download,
        Func<string,CancellationToken,Task>? Create=null,
        Func<string,Stream,long,Action<long>,CancellationToken,Task<string>>? Upload=null,
        Func<string,string,CancellationToken,Task>? Publish=null);

    private async Task<FolderTransferResult> TransferPrivateFolder(FolderTransferPlan plan,RemoteFolderOperations remote,
        Func<bool> allowed,Action<FolderTransferProgress> progress,CancellationToken token)
    {
        string outcome="failed";string? staging=null,issue=null,current=null;
        bool creating=false,created=false,publishing=false;
        long completedBytes=0,observedBytes=0;
        var files=new List<LocalSendFileResult>();
        void Report(string phase,string? file,long count)
        {
            current=file;observedBytes=count;
            progress(new(phase,file,count,files.Count,created||creating?staging:null));
        }
        void Require()
        {
            token.ThrowIfCancellationRequested();
            if(!allowed())throw new OperationCanceledException(I18n.Diagnostic("The confirmed private folder connection has been revoked.", "e2a5555945f8"),token);
        }
        try
        {
            Require();
            var directories=plan.Members.Where(item=>item.Directory&&item.Name!="").OrderBy(item=>item.Name.Count(c=>c=='/'))
                .ThenBy(item=>item.Name,StringComparer.Ordinal).ToArray();
            if(plan.Upload)
            {
                if(remote.Create==null||remote.Upload==null||remote.Publish==null)
                    throw new IOException(I18n.Diagnostic("This counterpart does not support folder publication.", "215641575264"));
                if(!plan.Members.SequenceEqual(ReadLocalTransferTree(plan.LocalDirectory,token)))
                    throw new IOException(I18n.Diagnostic("The local source files have been changed since the preview.", "581785cf025e"));
                staging=remote.Child(remote.Parent(plan.RemotePath),".mtdl-tree-"+plan.OperationId+".partial");
                creating=true;Report("preparing",null,0);
                await remote.Create(staging,token).ConfigureAwait(false);
                created=true;creating=false;
                foreach(var directory in directories)
                {
                    Require();await remote.Create(remote.Child(staging,directory.Name),token).ConfigureAwait(false);
                }
                foreach(var member in plan.Members.Where(item=>!item.Directory))
                {
                    Require();
                    using var input=LocalShareFiles.Open(member.LocalPath!,true);
                    if(input.Length!=member.Bytes||File.GetLastWriteTimeUtc(input.SafeFileHandle).Ticks!=member.LocalModified||
                        LocalShareFiles.SampleSha256(input)!=member.Sample)throw new IOException(I18n.Diagnostic("A checked source file has been changed.", "9c4cf7802561"));
                    long prior=completedBytes;
                    Report("sending",member.Name,prior);
                    string hash=await remote.Upload(remote.Child(staging,member.Name),input,member.Bytes,
                        count=>Report("sending",member.Name,prior+count),token).ConfigureAwait(false);
                    completedBytes+=member.Bytes;
                    files.Add(new(Guid.NewGuid().ToString("N"),member.Name,member.Bytes,member.Bytes,"staged",hash));
                    Report("sending",member.Name,completedBytes);
                }
                Report("verifying",null,completedBytes);
                var staged=await remote.Read(staging,token).ConfigureAwait(false);
                if(!plan.Members.Select(item=>(item.Name,item.Directory,item.Bytes)).SequenceEqual(
                    staged.Select(item=>(item.Name,item.Directory,item.Bytes))))
                    throw new IOException(I18n.Diagnostic("The intermediate folder on the counterpart does not match the checked file list.", "2708de5caecd"));
                if(plan.VerifyUpload)
                {
                    var indexed=staged.ToDictionary(item=>item.Name,StringComparer.Ordinal);
                    for(int i=0;i<files.Count;i++)
                    {
                        Require();var file=files[i];Report("verifying",file.Name,completedBytes);
                        string hash=await remote.Download(indexed[file.Name],Stream.Null,_=>{},token).ConfigureAwait(false);
                        if(hash!=file.Sha256)throw new IOException("The counterpart provided a different checksum.");
                        files[i]=file with{HashVerified=true};
                    }
                }
                if(!Enumerable.SequenceEqual(staged,await remote.Read(staging,token).ConfigureAwait(false))||
                    !plan.Members.SequenceEqual(ReadLocalTransferTree(plan.LocalDirectory,token)))
                    throw new IOException(I18n.Diagnostic("The intermediate folder or local source files have been changed.", "a72afc13c0fc"));
                Require();publishing=true;Report("publishing",null,completedBytes);
                await remote.Publish(staging,plan.RemotePath,token).ConfigureAwait(false);
                publishing=false;created=false;staging=null;outcome="sent";
                for(int i=0;i<files.Count;i++)files[i]=files[i] with{State="sent"};
            }
            else
            {
                if(!Enumerable.SequenceEqual(plan.Members,await remote.Read(plan.RemotePath,token).ConfigureAwait(false)))
                    throw new IOException(I18n.Diagnostic("The source folder has been changed since the preview.", "4743f7e88e83"));
                staging=LocalTreeChild(plan.LocalDirectory,".mtdl-"+plan.Kind+"-tree-"+plan.OperationId+".partial");
                if(File.Exists(staging)||Directory.Exists(staging))throw new IOException("The local intermediate folder is already available.");
                Directory.CreateDirectory(staging);created=true;LocalShareFiles.ValidatePath(staging);Report("preparing",null,0);
                foreach(var directory in directories)Directory.CreateDirectory(LocalTreeChild(staging,directory.Name));
                foreach(var member in plan.Members.Where(item=>!item.Directory))
                {
                    Require();
                    string path=LocalTreeChild(staging,member.Name),hash;
                    long prior=completedBytes;Report("receiving",member.Name,prior);
                    await using(var output=new FileStream(path,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,65536,true))
                    {
                        hash=await remote.Download(member,output,count=>Report("receiving",member.Name,prior+count),token).ConfigureAwait(false);
                        await output.FlushAsync(token).ConfigureAwait(false);output.Flush(true);
                    }
                    if(member.Modified is {} modified)try{File.SetLastWriteTimeUtc(path,modified.UtcDateTime);}
                        catch(Exception error)when(error is IOException or UnauthorizedAccessException or ArgumentOutOfRangeException){}
                    completedBytes+=member.Bytes;
                    files.Add(new(Guid.NewGuid().ToString("N"),member.Name,member.Bytes,member.Bytes,"staged",hash));
                    Report("receiving",member.Name,completedBytes);
                }
                if(!Enumerable.SequenceEqual(plan.Members,await remote.Read(plan.RemotePath,token).ConfigureAwait(false)))
                    throw new IOException(I18n.Diagnostic("The source folder was changed during the transmission.", "61fe3d9772ea"));
                Report("verifying",null,completedBytes);
                await VerifyLocalTransferTree(staging,plan.Members,files,token).ConfigureAwait(false);
                Report("publishing",null,completedBytes);
                lock(gate)
                {
                    TvLibrary.Require(plan.Root);Require();
                    if(LocalTreeChild(plan.LocalDirectory,Path.GetFileName(plan.LocalTarget))!=plan.LocalTarget)
                        throw new IOException(I18n.Diagnostic("The reception folder has been changed.", "ece7d1ba186c"));
                    LocalShareFiles.ValidatePath(staging);
                    if(File.Exists(plan.LocalTarget)||Directory.Exists(plan.LocalTarget))
                        throw new IOException(I18n.Diagnostic("The local package folder is now available.", "17dd8843e0bd"));
                    Directory.Move(staging,plan.LocalTarget);created=false;staging=null;
                    outcome=RegisterReceivedTree(plan.LocalTarget,files,plan.Kind,plan.Label)?"received":"saved-unindexed";
                }
            }
        }
        catch(OperationCanceledException)
        {
            issue="Folder transfer has ended.";
            outcome=publishing?"publication-unknown":creating?"staging-unknown":created?"partial":"cancelled";
        }
        catch(Exception error)when(error is not OutOfMemoryException)
        {
            issue=error is IOException or FormatException?TvLibrary.Title(error.Message,200):"The private folder transfer failed.";
            outcome=publishing?"publication-unknown":creating?"staging-unknown":created?"partial":"failed";
        }
        if(created&&current!=null&&observedBytes>completedBytes&&files.All(file=>file.Name!=current))
        {
            var file=plan.Members.Single(item=>item.Name==current);
            files.Add(new(Guid.NewGuid().ToString("N"),file.Name,file.Bytes,observedBytes-completedBytes,"partial"));
        }
        return new(outcome,observedBytes,files.ToArray(),created||creating?staging:null,issue);
    }
}
