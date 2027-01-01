using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

public sealed record SyncthingVersionRequest(string Folder,string Version,bool ReplaceExisting=false,string? Revision=null,bool Confirm=false);
public sealed record SyncthingVersionReview(string Revision,string Folder,SyncthingVersionInfo Version,string Target,
    bool CanChange,bool ReplaceExisting=false,string? PreviousFile=null,string? Issue=null);
public sealed record SyncthingVersionRestore(string Folder,string Version,string RestoredName,long Bytes,string Sha256,string? PreviousFile=null);

public sealed partial class Engine
{
    private sealed record VersionDraft(SyncthingVersionReview View,string Root,string ArchiveFile,string? Target,string? Backup,
        SyncthingVersionRecord Record,string Profile,string? ExistingSample,long? ExistingBytes,long? ExistingModified);
    private static SyncthingFolderCheckpoint VersionFolder(State state,string id)=>state.SyncthingFolders.FirstOrDefault(folder=>folder.Id==id)??
        throw new FormatException(I18n.Diagnostic("Select a saved Syncthing folder.", "0fd1a310be22"));
    private static SyncthingVersionList VersionList(State state,string id,int? offset=null)
    {
        TvLibrary.Require();
        if(offset is <0 or >2048)throw new FormatException(I18n.Diagnostic("Invalid starting position for file versions.", "dc1452c4b030"));
        var folder=VersionFolder(state,id);
        var list=SyncthingVersionArchive.List(folder.Directory,id);
        return offset==null?list:list with{Versions=list.Versions.Skip(offset.Value).Take(100).ToArray(),Offset=offset.Value};
    }
    public static SyncthingVersionList SavedSyncthingVersions(string id,int? offset=null)=>VersionList(Storage.Read(),id,offset);
    public SyncthingVersionList SyncthingVersions(string id,int? offset=null){lock(gate)return VersionList(state,id,offset);}

    private static string VersionTarget(string root,string relative)
    {
        relative=LocalSendProtocol.RelativeName(relative);
        if(relative.Split('/').Any(SyncthingContinuous.Reserved))throw new FormatException("Invalid recovery path.");
        string target=Path.GetFullPath(Path.Combine(root,relative.Replace('/',Path.DirectorySeparatorChar)));
        if(!target.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            throw new FormatException(I18n.Diagnostic("The recovery path is outside the synchronization folder.", "ed2783fc35e3"));
        _=LocalShareFiles.ValidateLocalOutputDirectory(Path.GetDirectoryName(target)!);
        if(File.Exists(target)||Directory.Exists(target))LocalShareFiles.ValidatePath(target);
        return target;
    }
    private static string FreeVersionName(string target,string suffix)
    {
        string folder=Path.GetDirectoryName(target)!,extension=Path.GetExtension(target),stem=Path.GetFileNameWithoutExtension(target);
        int maxStem=Math.Max(1,Math.Min(stem.Length,235-suffix.Length-extension.Length));
        for(int index=0;index<100;index++)
        {
            string name=LocalSendProtocol.FileName(stem[..maxStem]+suffix+(index==0?"":"-"+index)+extension);
            string candidate=Path.Combine(folder,name);
            if(!File.Exists(candidate)&&!Directory.Exists(candidate))return candidate;
        }
        throw new IOException(I18n.Diagnostic("No free filename available for recovery.", "257ea30ad570"));
    }
    private VersionDraft ReviewVersion(SyncthingVersionRequest request,bool remove,bool staged=false)
    {
        TvLibrary.Require();
        string profile=Storage.Root;
        var folder=VersionFolder(state,request.Folder);
        string root=SyncthingContinuous.Root(folder.Directory);
        var (record,archive)=SyncthingVersionArchive.OpenRecord(root,request.Version);
        string? target=null,backup=null,sample=null;
        long? size=null,modified=null;
        if(!remove)
        {
            target=VersionTarget(root,record.Info.Name);
            if(File.Exists(target)||Directory.Exists(target))
            {
                if(request.ReplaceExisting)
                {
                    if(Directory.Exists(target))throw new FormatException(I18n.Diagnostic("A folder cannot be replaced by a file version.", "19e4c19ad462"));
                    using var input=LocalShareFiles.Open(target,true);
                    size=input.Length;modified=File.GetLastWriteTimeUtc(input.SafeFileHandle).Ticks;sample=LocalShareFiles.SampleSha256(input);
                    backup=FreeVersionName(target,".before-restore-"+record.Info.Id[..8]);
                }
                else target=FreeVersionName(target,".restored-"+record.Info.Id[..8]);
            }
        }
        bool busy=syncthingSessions.Values.Any(session=>session.Active&&Overlaps(session.ReceiveRoot,root));
        bool space=remove||staged||new DriveInfo(Path.GetPathRoot(root)!).AvailableFreeSpace>=record.Info.Bytes;
        string? issue=busy?"Overlapping syncthing sessions end first.":!space?"There is no free memory for recovery.":null;
        string Relative(string path)=>Path.GetRelativePath(root,path).Replace('\\','/');
        string revision=BroadcastRevision(new{Profile=profile,folder.Id,folder.Directory,Record=record,Remove=remove,
            request.ReplaceExisting,Target=target,Backup=backup,Sample=sample,Bytes=size,Modified=modified,CanChange=issue==null});
        return new(new(revision,folder.Id,record.Info,target==null?record.Info.Name:Relative(target),issue==null,request.ReplaceExisting,
            backup==null?null:Relative(backup),issue),root,archive,target,backup,record,profile,sample,size,modified);
    }
    public SyncthingVersionReview PreviewSyncthingVersion(SyncthingVersionRequest request,bool remove=false)
    {lock(gate)return ReviewVersion(request,remove).View;}

    public async Task<SyncthingVersionRestore> RestoreSyncthingVersion(SyncthingVersionRequest request,CancellationToken token)
    {
        await syncthingActions.WaitAsync(token).ConfigureAwait(false);
        string? staging=null;
        try
        {
            VersionDraft draft;
            lock(gate)
            {
                draft=ReviewVersion(request,false);
                if(!request.Confirm||request.Revision!=draft.View.Revision||!draft.View.CanChange)
                    throw new FormatException(draft.View.Issue??I18n.Diagnostic("Confirm the exact file recovery.", "9652ff8f4769"));
            }
            string target=draft.Target!;
            string temporary=Path.Combine(draft.Root,".mtdl-bep-restore-"+Guid.NewGuid().ToString("N")+".partial");
            await using(var input=LocalShareFiles.Open(draft.ArchiveFile,true))
            await using(var output=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true))
            {
                staging=temporary;
                using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                byte[] buffer=new byte[131072];long total=0;
                int count;
                while((count=await input.ReadAsync(buffer,token).ConfigureAwait(false))>0)
                {
                    total+=count;
                    if(total>draft.Record.Info.Bytes)throw new IOException(I18n.Diagnostic("Archived file version has been changed.", "91c7ffbb2a7c"));
                    hash.AppendData(buffer,0,count);await output.WriteAsync(buffer.AsMemory(0,count),token).ConfigureAwait(false);
                }
                await output.FlushAsync(token).ConfigureAwait(false);output.Flush(true);
                if(total!=draft.Record.Info.Bytes||!ContentFiles.Hex(hash.GetHashAndReset()).Equals(draft.Record.Info.Sha256,StringComparison.OrdinalIgnoreCase))
                    throw new IOException(I18n.Diagnostic("The archived file version does not match its checksum.", "6f8f53e6ae95"));
            }
            token.ThrowIfCancellationRequested();
            lock(gate)
            {
                TvLibrary.Require(draft.Profile);
                var current=ReviewVersion(request,false,staged:true);
                if(current.View.Revision!=draft.View.Revision||!current.View.CanChange)
                    throw new IOException(I18n.Diagnostic("Recovery goal or file version has been changed.", "8e8959d54d96"));
                string parent=LocalShareFiles.ValidateLocalOutputDirectory(Path.GetDirectoryName(target)!);
                Directory.CreateDirectory(parent);LocalShareFiles.ValidatePath(parent);
                if(draft.Backup!=null)
                {
                    File.Move(target,draft.Backup,false);
                    try
                    {
                        using(var previous=LocalShareFiles.Open(draft.Backup,true))
                            if(previous.Length!=draft.ExistingBytes||File.GetLastWriteTimeUtc(previous.SafeFileHandle).Ticks!=draft.ExistingModified||
                                LocalShareFiles.SampleSha256(previous)!=draft.ExistingSample)
                                throw new IOException(I18n.Diagnostic("The previous file was changed at the same time.", "a322299010ec"));
                        File.Move(staging,target,false);staging=null;
                    }
                    catch
                    {
                        if(File.Exists(draft.Backup)&&!File.Exists(target)&&!Directory.Exists(target))File.Move(draft.Backup,target,false);
                        throw;
                    }
                }
                else{File.Move(staging,target,false);staging=null;}
                try{File.SetLastWriteTimeUtc(target,new DateTime(draft.Record.ModifiedTicks,DateTimeKind.Utc));}
                catch(Exception error)when(error is IOException or UnauthorizedAccessException or ArgumentOutOfRangeException){}
            }
            return new(request.Folder,request.Version,draft.View.Target,draft.Record.Info.Bytes,draft.Record.Info.Sha256,draft.View.PreviousFile);
        }
        finally
        {
            if(staging!=null)try{File.Delete(staging);}catch(IOException){}catch(UnauthorizedAccessException){}
            syncthingActions.Release();
        }
    }
    public async Task<bool> RemoveSyncthingVersion(SyncthingVersionRequest request,CancellationToken token)
    {
        await syncthingActions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            lock(gate)
            {
                var draft=ReviewVersion(request,true);
                if(!request.Confirm||request.Revision!=draft.View.Revision||!draft.View.CanChange)
                    throw new FormatException(draft.View.Issue??I18n.Diagnostic("Confirm the removal of this archived file version.", "fb8cbbd5effa"));
                token.ThrowIfCancellationRequested();
                SyncthingVersionArchive.Remove(draft.Root,draft.Record);
                return true;
            }
        }
        finally{syncthingActions.Release();}
    }
}
