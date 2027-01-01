using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

public sealed record PrivateSharePackage(string Path,int Files,long Bytes,bool Complete);

internal sealed partial class PrivateShareStore
{
    private sealed record PackageFile(string Id,string Name,string File,long Bytes,string Hash,long Modified,string Sample,bool RetainOnDispose=false)
    {
        internal WebDavLocalEntry Entry=>new(Name,File,false,Bytes,Modified,Sample,"\""+Hash+"\"");
    }
    internal sealed record PackagePublication(StagedFolderResult Result,Dictionary<string,WebDavLocalEntry> Renamed);
    private readonly Dictionary<string,PackageFile> packageFiles=new(StringComparer.OrdinalIgnoreCase);
    private string? publishingStage,publishingTarget;
    internal bool PackageUploads=>nested&&Writable&&registerFolder!=null;
    internal bool PackageDirectory(string name)=>PackageUploads&&StagedFolderPublisher.PackageRoot(name)==name&&VirtualFolder(name);
    internal bool PackageFileExists(string name){lock(gate)return packageFiles.ContainsKey(name);}
    private void RequireMutablePackagePath(string name)
    {
        if(publishingStage!=null&&WebDavLocks.AtOrBelow(publishingStage,name)||publishingTarget!=null&&WebDavLocks.AtOrBelow(publishingTarget,name))
            throw new IOException(I18n.Diagnostic("The package folder is currently being taken over.", "70d0ec43cb85"));
    }

    internal PrivateSharePackage[] Packages()
    {
        lock(gate)return virtualFolders.Where(name=>StagedFolderPublisher.PackageRoot(name)==name)
            .OrderBy(name=>name,StringComparer.Ordinal).Select(name=>
            {
                var files=packageFiles.Values.Where(item=>item.Name.StartsWith(name+"/",StringComparison.OrdinalIgnoreCase)).ToArray();
                bool complete=!uploads.Values.Any(upload=>!upload.Published&&upload.Name.StartsWith(name+"/",StringComparison.OrdinalIgnoreCase));
                return new PrivateSharePackage(name,files.Length,files.Sum(item=>item.Bytes),complete);
            }).ToArray();
    }

    private async Task<LocalSendFileResult> StagePackageFile(Upload upload,string name,CancellationToken token)
    {
        string? package=StagedFolderPublisher.PackageRoot(name);
        if(!PackageUploads||package==null||package==name||upload.Published||upload.Closed)
            throw new IOException(I18n.Diagnostic("The prepared package folder is not available.", "17f1ae3dee7c"));
        if(!await approvals.WaitAsync(0,token).ConfigureAwait(false))
            throw new IOException(I18n.Diagnostic("Another file transfer is already underway.", "fd0fe5b0af48"));
        try
        {
            void Check()
            {
                if(!virtualFolders.Contains(package)||entries.GetValueOrDefault(WebDavProtocol.Parent(name)) is not {Directory:true}||
                    entries.Count>=1025||entries.ContainsKey(name)||uploads.TryGetValue(name,out var other)&&!ReferenceEquals(other,upload)||
                    !uploads.Values.Contains(upload))throw new IOException("The prepared package file destination is not available.");
            }
            lock(gate)Check();
            string hash=await upload.FinishBytes(token).ConfigureAwait(false);
            if(upload.Modified is {} modified)try{File.SetLastWriteTimeUtc(upload.Stage,modified.UtcDateTime);}
                catch(Exception error)when(error is IOException or UnauthorizedAccessException or ArgumentOutOfRangeException){}
            using var input=LocalShareFiles.Open(upload.Stage);
            if(input.Length!=upload.Length)throw new IOException(I18n.Diagnostic("The prepared package file has been changed.", "98846cad6126"));
            var retained=new PackageFile(upload.Id,name,upload.Stage,upload.Length,hash,
                File.GetLastWriteTimeUtc(input.SafeFileHandle).Ticks,LocalShareFiles.SampleSha256(input));
            Require();token.ThrowIfCancellationRequested();
            lock(gate)
            {
                Check();packageFiles.Add(name,retained);entries.Add(name,retained.Entry);
                upload.PublishedAs(name);
            }
            return new(upload.Id,name[(package.Length+1)..],upload.Length,upload.Length,"staged",hash,HashVerified:true);
        }
        finally{approvals.Release();}
    }

    internal void RemovePackageFile(string name)
    {
        Require();name=IncomingName(name);
        lock(gate)
        {
            RequireMutablePackagePath(name);
            if(!PackageUploads||!packageFiles.TryGetValue(name,out var file)||
                uploads.Values.Any(upload=>!upload.Published&&upload.Name==name))
                throw new IOException(I18n.Diagnostic("The prepared package file is not available.", "2a233763e544"));
            LocalShareFiles.ValidatePath(file.File);File.Delete(file.File);
            packageFiles.Remove(name);entries.Remove(name);
        }
    }

    internal async Task<PackagePublication> PublishPackage(string stage,string target,CancellationToken token)
    {
        Require();stage=IncomingName(stage);target=IncomingName(target);
        if(!PackageDirectory(stage)||StagedFolderPublisher.PackageRoot(target)!=null||WebDavProtocol.Parent(stage)!=WebDavProtocol.Parent(target)||
            stage.Equals(target,StringComparison.OrdinalIgnoreCase))
            throw new IOException(I18n.Diagnostic("Move the prepared packet folder to a new destination of the same reception directory.", "35d8d65df6cc"));
        if(!await approvals.WaitAsync(0,token).ConfigureAwait(false))
            throw new IOException(I18n.Diagnostic("Another file transfer is already underway.", "fd0fe5b0af48"));
        var started=DateTimeOffset.UtcNow;string id=Guid.NewGuid().ToString("N"),outcome="rejected";
        string? issue=null,recovery=null;
        StagedFolderMember[] members=[];
        LocalSendFileResult[]? receipts=null;
        string destination="";
        var renamed=new Dictionary<string,WebDavLocalEntry>(StringComparer.OrdinalIgnoreCase);
        try
        {
            destination=TargetPath(target);
            lock(gate)
            {
                if(!virtualFolders.Contains(stage)||entries.ContainsKey(target)||uploads.ContainsKey(target)||
                    entries.GetValueOrDefault(WebDavProtocol.Parent(target)) is not {Directory:true}||
                    uploads.Values.Any(upload=>!upload.Published&&upload.Name.StartsWith(stage+"/",StringComparison.OrdinalIgnoreCase)))
                    throw new IOException(I18n.Diagnostic("The package folder is incomplete or the destination is occupied.", "fad8c642c14d"));
                var tree=entries.Values.Where(entry=>entry.Name==stage||entry.Name.StartsWith(stage+"/",StringComparison.OrdinalIgnoreCase))
                    .OrderBy(entry=>entry.Name,StringComparer.Ordinal).ToArray();
                if(tree.Length is <1 or >1024||tree.Any(entry=>entry.Directory?!virtualFolders.Contains(entry.Name):!packageFiles.ContainsKey(entry.Name)))
                    throw new IOException(I18n.Diagnostic("The prepared folder contains a non-applicable resource.", "53e4f58b2b5c"));
                publishingStage=stage;publishingTarget=target;
                members=tree.Select(entry=>
                {
                    string relative=entry.Name==stage?"":entry.Name[(stage.Length+1)..];
                    if(entry.Directory)return new StagedFolderMember(entry.Name,relative,true,null,0,null);
                    var file=packageFiles[entry.Name];return new StagedFolderMember(file.Id,relative,false,file.File,file.Bytes,file.Hash);
                }).ToArray();
            }
            if(File.Exists(destination)||Directory.Exists(destination))throw new IOException("The destination packet folder is already available.");
            var preview=members.Select(member=>new StagedFolderFile(member.Name,member.Directory,member.Bytes,member.Sha256)).ToArray();
            var offer=new PrivateShareOffer(id,Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)),target["incoming/".Length..],
                preview.Sum(file=>file.Bytes),DateTimeOffset.UtcNow.AddSeconds(25),preview);
            var decision=new Decision(offer);lock(gate)pending=decision;
            bool accepted=false;
            try{accepted=await decision.Result.Task.WaitAsync(TimeSpan.FromSeconds(25),token).ConfigureAwait(false);}
            catch(TimeoutException){}
            finally{lock(gate)pending=null;}
            if(!accepted)throw new IOException(I18n.Diagnostic("Package offer has been rejected or expired.", "8fc77d148974"));
            Require();token.ThrowIfCancellationRequested();
            lock(gate)
            {
                if(entries.ContainsKey(target)||uploads.ContainsKey(target))throw new IOException(I18n.Diagnostic("The destination packet folder was occupied.", "be408b372ae3"));
                foreach(var member in members)
                {
                    string name=member.Name==""?stage:stage+"/"+member.Name;
                    if(member.Directory?!virtualFolders.Contains(name):
                        !packageFiles.TryGetValue(name,out var file)||file.Id!=member.Id||file.Hash!=member.Sha256||file.File!=member.File)
                        throw new IOException(I18n.Diagnostic("The prepared package has been changed since the confirmation.", "df557b549e37"));
                }
                if(entries.Keys.Count(name=>name==stage||name.StartsWith(stage+"/",StringComparison.OrdinalIgnoreCase))!=members.Length||
                    uploads.Values.Any(upload=>!upload.Published&&upload.Name.StartsWith(stage+"/",StringComparison.OrdinalIgnoreCase)))
                    throw new IOException(I18n.Diagnostic("The prepared package list has been changed.", "b98e5f68ac56"));
            }
            var publication=await StagedFolderPublisher.Publish(directory!,target["incoming/".Length..],members,allowed,registerFolder!,token).ConfigureAwait(false);
            outcome=publication.Result.State;issue=publication.Result.Issue;recovery=publication.Result.RecoveryDirectory;receipts=publication.Result.Files;
            lock(gate)
            {
                if(outcome is "received" or "saved-unindexed")
                {
                    foreach(var member in members)
                    {
                        string old=member.Name==""?stage:stage+"/"+member.Name;
                        string next=member.Name==""?target:target+"/"+member.Name;
                        var entry=entries[old];
                        if(member.Directory)
                        {
                            virtualFolders.Remove(old);entry=entry with{Name=next};
                        }
                        else
                        {
                            packageFiles.Remove(old);
                            entry=entry with{Name=next,File=Path.Combine(publication.Result.Target,member.Name.Replace('/',Path.DirectorySeparatorChar))};
                        }
                        entries.Remove(old);entries.Add(next,entry);renamed.Add(old,entry);
                    }
                }
                else foreach(var member in members.Where(item=>!item.Directory))
                {
                    string name=stage+"/"+member.Name;var file=packageFiles[name];
                    if(publication.RemainingPaths.TryGetValue(file.Id,out var path)&&path!=file.File)
                    {file=file with{File=path,RetainOnDispose=true};packageFiles[name]=file;entries[name]=file.Entry;}
                }
            }
            return new(publication.Result,renamed);
        }
        catch(Exception error)when(error is not OutOfMemoryException)
        {
            issue=error is IOException or FormatException?TvLibrary.Title(error.Message,200):"Package takeover has been terminated.";
            if(error is OperationCanceledException)outcome="cancelled";
            receipts??=members.Where(item=>!item.Directory).Select(item=>new LocalSendFileResult(item.Id,item.Name,item.Bytes,item.Bytes,"staged",item.Sha256)).ToArray();
            return new(new(outcome,destination,receipts,issue,recovery),renamed);
        }
        finally
        {
            try{history(new(id,"receive",peer,started,DateTimeOffset.UtcNow,outcome,null,issue,Files:receipts,TreeTarget:destination,
                Staging:outcome is "received" or "saved-unindexed"?null:recovery??stage));}
            finally{lock(gate){publishingStage=null;publishingTarget=null;}approvals.Release();}
        }
    }

    private void DisposePackages()
    {
        PackageFile[] retained;
        lock(gate)
        {
            retained=packageFiles.Values.ToArray();packageFiles.Clear();
            foreach(var file in retained)entries.Remove(file.Name);
        }
        foreach(var file in retained.Where(item=>!item.RetainOnDispose))
            try{LocalShareFiles.ValidatePath(file.File);File.Delete(file.File);}
            catch(Exception error)when(error is IOException or UnauthorizedAccessException or FormatException){}
    }
}
