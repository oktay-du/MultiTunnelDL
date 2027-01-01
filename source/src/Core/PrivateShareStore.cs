using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

public sealed record PrivateShareOffer(string Id,string Revision,string File,long Bytes,DateTimeOffset Deadline,StagedFolderFile[]? FolderFiles=null);
public sealed record PrivateShareApproval(string Id,string Offer,string Revision,bool Accept,bool Confirm=false);
public sealed record PrivateShareReceipt(string Id,string Direction,string Peer,DateTimeOffset Started,DateTimeOffset Finished,string State,
    LocalSendFileResult? File,string? Issue=null,string? Security=null,LocalSendFileResult[]? Files=null,string? TreeTarget=null,string? Staging=null);
public sealed record PrivateShareStaged(string Id,string Name,long Bytes,long Written,bool Complete,string Revision);

// Shared private SMB/NFS resource catalog. An incoming write is isolated in
// a random staging file until all byte ranges are present and the user has
// accepted the exact final name and length. The exported catalog cannot
// expose arbitrary paths or write to the originally selected files.
internal sealed partial class PrivateShareStore:IDisposable
{
    private sealed class Decision(PrivateShareOffer offer)
    {
        internal PrivateShareOffer Offer{get;}=offer;
        internal TaskCompletionSource<bool> Result{get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    internal sealed class Coverage
    {
        private readonly List<(long Start,long End)> ranges=[];
        internal void Add(long start,long end)
        {
            if(end<=start)return;
            int index=0;while(index<ranges.Count&&ranges[index].End<start)index++;
            while(index<ranges.Count&&ranges[index].Start<=end)
            {start=Math.Min(start,ranges[index].Start);end=Math.Max(end,ranges[index].End);ranges.RemoveAt(index);}
            ranges.Insert(index,(start,end));
            if(ranges.Count>16384)throw new IOException(I18n.Diagnostic("Too many separate file areas.", "ffe32867868d"));
        }
        internal void Truncate(long length)
        {
            for(int i=ranges.Count-1;i>=0;i--)
                if(ranges[i].Start>=length)ranges.RemoveAt(i);
                else if(ranges[i].End>length)ranges[i]=(ranges[i].Start,length);
        }
        internal void Remove(long start,long end)
        {
            if(end<=start)return;
            for(int i=ranges.Count-1;i>=0;i--)
            {
                var range=ranges[i];
                if(range.End<=start||range.Start>=end)continue;
                ranges.RemoveAt(i);
                if(range.End>end)ranges.Insert(i,(end,range.End));
                if(range.Start<start)ranges.Insert(i,(range.Start,start));
            }
        }
        internal long Bytes=>ranges.Sum(item=>item.End-item.Start);
        internal bool Complete(long length)=>length==0||ranges.Count==1&&ranges[0]==(0L,length);
    }
    internal sealed class Upload:IDisposable
    {
        private readonly PrivateShareStore owner;
        private readonly Coverage coverage=new();
        private readonly object metadataGate=new();
        internal string Id{get;}=Guid.NewGuid().ToString("N");
        internal string Name{get;private set;}
        internal string Stage{get;}
        internal FileStream? Stream{get;private set;}
        internal DateTimeOffset Started{get;}=DateTimeOffset.UtcNow;
        internal long Length{get;private set;}
        internal long AllocatedLength=>Stream is {} stream?WindowsSparseFile.Allocated(stream)??Length:Length;
        internal long ReservedLength{get;set;}
        private DateTimeOffset? modified;
        internal DateTimeOffset? Modified
        {get{lock(metadataGate)return modified;}set{lock(metadataGate){modified=value;revision++;}}}
        private long revision;
        internal bool Published{get;private set;}
        internal bool Closed=>Stream==null;
        private int disposed;
        internal Upload(PrivateShareStore owner,string name)
        {
            this.owner=owner;Name=name;Stage=Path.Combine(owner.directory!,".mtdl-share-"+Id+".part");
            Stream=new FileStream(Stage,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,65536,FileOptions.Asynchronous|FileOptions.RandomAccess);
        }
        internal async Task Write(long offset,ReadOnlyMemory<byte> data,CancellationToken token)
        {
            owner.Require();var stream=Stream??throw new IOException(I18n.Diagnostic("The file is already closed.", "60c4146e200b"));
            if(offset<0||offset>owner.maximum||data.Length>owner.maximum-offset)
                throw new IOException(I18n.Diagnostic("Receipt limit for the file exceeded.", "c8cbde3eec39"));
            if(data.Length==0)return;
            owner.Charge(data.Length);token.ThrowIfCancellationRequested();
            owner.Reserve(this,Math.Max(Length,offset+data.Length));
            if(new DriveInfo(Path.GetPathRoot(Stage)!).AvailableFreeSpace<Math.Max(0,offset+data.Length-Length))
                throw new IOException(I18n.Diagnostic("Not enough memory for the share file.", "0e3302a88f75"));
            stream.Position=offset;await stream.WriteAsync(data,token).ConfigureAwait(false);
            lock(metadataGate){Length=Math.Max(Length,offset+data.Length);coverage.Add(offset,offset+data.Length);revision++;}
        }
        internal void SetLength(long length)
        {
            owner.Require();var stream=Stream??throw new IOException(I18n.Diagnostic("The file is already closed.", "60c4146e200b"));
            if(length<0||length>owner.maximum)throw new IOException(I18n.Diagnostic("Receipt limit for the file exceeded.", "c8cbde3eec39"));
            if(length>Length&&new DriveInfo(Path.GetPathRoot(Stage)!).AvailableFreeSpace<length-Length)
                throw new IOException(I18n.Diagnostic("Not enough memory for the share file.", "0e3302a88f75"));
            if(length>Length)owner.Reserve(this,length);
            stream.SetLength(length);lock(metadataGate){Length=length;coverage.Truncate(length);revision++;}
            owner.Reserve(this,length);
        }
        internal async Task<int> AllocateRange(long offset,long count,CancellationToken token)
        {
            owner.Require();var stream=Stream??throw new IOException(I18n.Diagnostic("The file is already closed.", "60c4146e200b"));
            if(offset<0||count<0||offset>owner.maximum||count>owner.maximum-offset)return 112;
            if(count==0)return 0;
            long before=Length,end=Math.Max(before,offset+count);
            try{owner.Reserve(this,end);}
            catch(IOException){return 112;}
            try
            {
                await Flush(token).ConfigureAwait(false);token.ThrowIfCancellationRequested();
                int error=WindowsSparseFile.Allocate(stream,end);
                if(error!=0)return error;
                if(end>before)
                {
                    stream.SetLength(end);
                    lock(metadataGate){Length=end;coverage.Add(before,end);revision++;}
                }
                await Flush(token).ConfigureAwait(false);
                return 0;
            }
            finally{owner.Reserve(this,Length);}
        }
        internal async Task<int> DeallocateRange(long offset,long count,CancellationToken token)
        {
            owner.Require();var stream=Stream??throw new IOException(I18n.Diagnostic("The file is already closed.", "60c4146e200b"));
            if(offset<0||count<0||offset>owner.maximum||count>owner.maximum-offset)return 87;
            long end=Math.Min(Length,offset+count);
            if(end<=offset)return 0;
            await Flush(token).ConfigureAwait(false);
            _=WindowsSparseFile.TrySparse(stream,token);
            // If an interrupted filesystem request changes any bytes, the
            // affected region must be written again before publication.
            lock(metadataGate){coverage.Remove(offset,end);revision++;}
            int error=WindowsSparseFile.Zero(stream,offset,end,token);
            if(error!=0)return error;
            lock(metadataGate){coverage.Add(offset,end);revision++;}
            await Flush(token).ConfigureAwait(false);
            return 0;
        }
        internal async Task<int> CloneRange(FileStream input,long sourceOffset,long destinationOffset,long count,uint blockSize,CancellationToken token)
        {
            owner.Require();var stream=Stream??throw new IOException(I18n.Diagnostic("The file is already closed.", "60c4146e200b"));
            if(blockSize==0||!WindowsSparseFile.SameCloneVolume(input,stream))return 50;
            if(count<0||count>=4L*1024*1024*1024||sourceOffset<0||destinationOffset<0||
                sourceOffset>input.Length||count>input.Length-sourceOffset||destinationOffset>owner.maximum||count>owner.maximum-destinationOffset||
                sourceOffset%blockSize!=0||destinationOffset%blockSize!=0)return 87;
            if(count==0)return 0;
            long before=Length,end=destinationOffset+count,aligned=count-count%blockSize,tail=count-aligned;
            if(tail>0&&(sourceOffset+count!=input.Length||end<before))return 87;
            try{owner.Reserve(this,Math.Max(before,end));}
            catch(IOException){return 112;}
            bool successful=false,attempted=false;
            try
            {
                await Flush(token).ConfigureAwait(false);
                if((File.GetAttributes(input.Name)&FileAttributes.SparseFile)!=0&&!WindowsSparseFile.TrySparse(stream,token))return 50;
                attempted=true;
                if(end>before)
                {
                    _=WindowsSparseFile.TrySparse(stream,token);
                    stream.SetLength(end);
                }
                lock(metadataGate){coverage.Remove(destinationOffset,Math.Min(end,before));revision++;}
                if(aligned>0)
                {
                    int error=WindowsSparseFile.Clone(input,stream,sourceOffset,destinationOffset,aligned,token);
                    if(error!=0)return error;
                }
                if(tail>0)
                {
                    byte[] buffer=new byte[(int)tail];input.Position=sourceOffset+aligned;
                    await input.ReadExactlyAsync(buffer,token).ConfigureAwait(false);
                    stream.Position=destinationOffset+aligned;await stream.WriteAsync(buffer,token).ConfigureAwait(false);
                }
                await Flush(token).ConfigureAwait(false);
                lock(metadataGate)
                {
                    Length=Math.Max(before,end);
                    if(end>before&&destinationOffset>before)coverage.Add(before,destinationOffset);
                    coverage.Add(destinationOffset,end);revision++;
                }
                successful=true;return 0;
            }
            finally
            {
                if(!successful&&attempted)
                {
                    if(stream.Length>before)stream.SetLength(before);
                    lock(metadataGate){Length=stream.Length;coverage.Truncate(Length);revision++;}
                }
                owner.Reserve(this,Length);
            }
        }
        internal async Task Flush(CancellationToken token)
        {
            owner.Require();var stream=Stream??throw new IOException(I18n.Diagnostic("The file is already closed.", "60c4146e200b"));
            await stream.FlushAsync(token).ConfigureAwait(false);stream.Flush(true);
        }
        internal async Task<string> FinishBytes(CancellationToken token)
        {
            var stream=Stream??throw new IOException(I18n.Diagnostic("The file is already closed.", "60c4146e200b"));
            if(!coverage.Complete(Length)||stream.Length!=Length)throw new IOException(I18n.Diagnostic("Received file contains missing areas.", "efe78ec52ef5"));
            await Flush(token).ConfigureAwait(false);stream.Position=0;
            byte[] digest=await SHA256.HashDataAsync(stream,token).ConfigureAwait(false);
            await stream.DisposeAsync().ConfigureAwait(false);Stream=null;
            return Convert.ToHexStringLower(digest);
        }
        internal void PublishedAs(string final){lock(metadataGate){Name=final;Published=true;revision++;}}
        internal void Rename(string final){lock(metadataGate){Name=final;revision++;}}
        internal async Task<byte[]> Read(long offset,int count,CancellationToken token)
        {
            owner.Require();
            if(offset<0||count<0||!coverage.Complete(Length))throw new IOException(I18n.Diagnostic("Received file still contains missing areas.", "8b53ead51115"));
            var stream=Stream??throw new IOException(I18n.Diagnostic("The file is already closed.", "60c4146e200b"));
            if(offset>=Length)return [];
            var buffer=new byte[(int)Math.Min(count,Length-offset)];stream.Position=offset;
            await stream.ReadExactlyAsync(buffer,token).ConfigureAwait(false);return buffer;
        }
        internal WebDavLocalEntry Entry=>new(Name,null,false,Length,Started.UtcTicks,null,"");
        internal PrivateShareStaged View()
        {
            lock(metadataGate)return new(Id,Name,Length,coverage.Bytes,coverage.Complete(Length),
                Id+"-"+revision.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        public void Dispose()
        {
            if(Interlocked.Exchange(ref disposed,1)!=0)return;
            Stream?.Dispose();Stream=null;
            if(!Published)try{File.Delete(Stage);}catch(IOException){}catch(UnauthorizedAccessException){}
            owner.Release(this);
        }
    }
    private readonly object gate=new();
    private readonly Dictionary<string,WebDavLocalEntry> entries;
    private readonly Dictionary<string,Upload> uploads=new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> virtualFolders=new(StringComparer.OrdinalIgnoreCase);
    private readonly string? directory;
    private readonly long maximum;
    private readonly Func<bool> allowed;
    private readonly Func<string,LocalSendIncomingFile,string,CancellationToken,LocalSendFileResult> publish;
    private readonly Action<PrivateShareReceipt> history;
    private readonly Action<long> received;
    private readonly string peer;
    private readonly bool nested;
    private readonly Func<string,List<LocalSendFileResult>,CancellationToken,bool>? registerFolder;
    private readonly SemaphoreSlim approvals=new(1,1);
    private Decision? pending;
    private long charged;
    private bool disposed;
    internal PrivateShareStore(WebDavLocalEntry[] entries,string? directory,long maximum,string peer,Func<bool> allowed,
        Func<string,LocalSendIncomingFile,string,CancellationToken,LocalSendFileResult> publish,
        Action<PrivateShareReceipt> history,Action<long> received,bool nested=false,
        Func<string,List<LocalSendFileResult>,CancellationToken,bool>? registerFolder=null)
    {
        this.entries=entries.ToDictionary(entry=>entry.Name,StringComparer.OrdinalIgnoreCase);
        this.directory=directory;this.maximum=maximum;this.peer=peer;this.allowed=allowed;
        this.publish=publish;this.history=history;this.received=received;this.nested=nested;this.registerFolder=registerFolder;
    }
    internal bool Writable=>directory!=null;
    internal long Maximum=>maximum;
    private uint? cloneBlockSize;
    internal uint CloneBlockSize
    {
        get
        {
            if(directory==null)return 0;
            lock(gate)
            {
                cloneBlockSize??=WindowsSparseFile.CloneBlockSize(directory);
                return cloneBlockSize.Value;
            }
        }
    }
    internal long Available
    {
        get
        {
            if(directory==null)return 0;
            lock(gate)
            {
                long reserved=uploads.Values.Where(item=>!item.Published).Sum(item=>item.ReservedLength);
                return Math.Max(0,Math.Min(maximum-reserved,new DriveInfo(Path.GetPathRoot(directory)!).AvailableFreeSpace));
            }
        }
    }
    internal PrivateShareOffer? Offer{get{lock(gate)return pending?.Offer;}}
    internal int Files{get{lock(gate)return entries.Values.Count(item=>!item.Directory);}}
    internal bool Approve(PrivateShareApproval request)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Please expressly confirm the file offer.", "08dfb85f4d16"));
        lock(gate)return pending!=null&&pending.Offer.Id==request.Offer&&pending.Offer.Revision==request.Revision&&
            DateTimeOffset.UtcNow<=pending.Offer.Deadline&&pending.Result.TrySetResult(request.Accept);
    }
    internal void Require()
    {if(disposed||!allowed())throw new IOException(I18n.Diagnostic("The selected file share has been terminated or revoked.", "3df4543d5e68"));}
    internal WebDavLocalEntry? Entry(string name)
    {lock(gate)return entries.GetValueOrDefault(name);}
    internal WebDavLocalEntry[] Children(string parent)
    {
        lock(gate)return entries.Values.Where(item=>item.Name.Length>0&&WebDavProtocol.Parent(item.Name).Equals(parent,StringComparison.OrdinalIgnoreCase))
            .OrderBy(item=>item.Name,StringComparer.OrdinalIgnoreCase).ToArray();
    }
    internal static string PathName(string path)
    {
        if(path.Length==0)return "";
        return LocalSendProtocol.RelativeName(path.Replace('\\','/'));
    }
    private string IncomingName(string path)
    {
        path=PathName(path);string[] parts=path.Split('/');
        if(parts.Length<2||!nested&&parts.Length!=2||!parts[0].Equals("incoming",StringComparison.OrdinalIgnoreCase))
            throw new IOException(I18n.Diagnostic("Write access is limited to the receiving folder.", "6f2d791fb043"));
        return "incoming/"+string.Join("/",parts.Skip(1).Select(LocalSendProtocol.FileName));
    }
    private string TargetPath(string name)
    {
        if(directory==null)throw new IOException(I18n.Diagnostic("Receiving folder is not available.", "3490a1621e24"));
        string target=Path.Combine(directory,name["incoming/".Length..].Replace('/',Path.DirectorySeparatorChar));
        LocalShareFiles.ValidateLocalOutputDirectory(Path.GetDirectoryName(target)!);return target;
    }
    internal static bool Temporary(string name)
    {
        name=Path.GetFileName(name);
        return name.StartsWith(".mtdl-",StringComparison.OrdinalIgnoreCase)&&name.EndsWith(".part",StringComparison.OrdinalIgnoreCase);
    }
    internal Upload Create(string name)
    {
        Require();name=IncomingName(name);
        if(directory==null||LocalShareFiles.ValidateLocalOutputDirectory(directory)!=directory||!Directory.Exists(directory))
            throw new IOException(I18n.Diagnostic("Receiving folder is not available.", "3490a1621e24"));
        lock(gate)
        {
            RequireMutablePackagePath(name);
            string? package=StagedFolderPublisher.PackageRoot(name);
            if(package!=null&&(!PackageUploads||package==name||!virtualFolders.Contains(package)))
                throw new IOException(I18n.Diagnostic("The prepared release folder is not available.", "8a6d55ad422a"));
            string target=TargetPath(name);
            if(uploads.Count>=8||uploads.ContainsKey(name)||entries.ContainsKey(name)||
                File.Exists(target)||Directory.Exists(target)||entries.GetValueOrDefault(WebDavProtocol.Parent(name)) is not {Directory:true})
                throw new IOException(I18n.Diagnostic("The release file already exists or is received.", "87278ae35a14"));
            var upload=new Upload(this,name);uploads.Add(name,upload);return upload;
        }
    }
    internal Upload? FindUpload(string name)
    {lock(gate)return uploads.GetValueOrDefault(name);}
    internal Upload[] Outstanding(){lock(gate)return uploads.Values.Where(item=>!item.Published&&!item.Closed).ToArray();}
    internal void RenameUpload(Upload upload,string final)
    {
        Require();final=IncomingName(final);
        lock(gate)
        {
            RequireMutablePackagePath(upload.Name);RequireMutablePackagePath(final);
            if(!uploads.TryGetValue(upload.Name,out var current)||current!=upload||upload.Published||upload.Closed||
                uploads.ContainsKey(final)||entries.ContainsKey(final)||entries.GetValueOrDefault(WebDavProtocol.Parent(final)) is not {Directory:true}||
                File.Exists(TargetPath(final))||Directory.Exists(TargetPath(final)))throw new IOException("The selected release target is occupied.");
            uploads.Remove(upload.Name);upload.Rename(final);uploads.Add(final,upload);
        }
    }
    internal void CreateFolder(string name)
    {
        Require();name=IncomingName(name);
        if(!nested)throw new IOException(I18n.Diagnostic("This sharing path does not support new folders.", "6ed39b5d8746"));
        lock(gate)
        {
            RequireMutablePackagePath(name);
            string? package=StagedFolderPublisher.PackageRoot(name);
            if(package!=null&&(!PackageUploads||package!=name&&!virtualFolders.Contains(package)||
                name.Split('/').Count(StagedFolderPublisher.TemporarySegment)>1))
                throw new IOException(I18n.Diagnostic("The prepared release folder is not available.", "8a6d55ad422a"));
            if(entries.Count>=1025||entries.ContainsKey(name)||uploads.ContainsKey(name)||
                entries.GetValueOrDefault(WebDavProtocol.Parent(name)) is not {Directory:true}||File.Exists(TargetPath(name))||
                package==name&&Directory.Exists(TargetPath(name)))
                throw new IOException(I18n.Diagnostic("The selected release folder is occupied.", "005bc8b33fea"));
            entries.Add(name,new(name,null,true,0,DateTimeOffset.UtcNow.UtcTicks,null,""));virtualFolders.Add(name);
        }
    }
    internal void RemoveFolder(string name)
    {
        Require();name=IncomingName(name);
        lock(gate)
        {
            RequireMutablePackagePath(name);
            if(!virtualFolders.Contains(name)||entries.Keys.Any(path=>path.StartsWith(name+"/",StringComparison.OrdinalIgnoreCase))||
                uploads.Keys.Any(path=>path.StartsWith(name+"/",StringComparison.OrdinalIgnoreCase)))throw new IOException("The release folder is not empty or read-only.");
            virtualFolders.Remove(name);entries.Remove(name);
        }
    }
    internal bool VirtualFolder(string name){lock(gate)return virtualFolders.Contains(name);}
    private void Release(Upload upload)
    {
        lock(gate)foreach(string key in uploads.Where(pair=>ReferenceEquals(pair.Value,upload)).Select(pair=>pair.Key).ToArray())
            uploads.Remove(key);
    }
    private void Charge(long count)
    {
        lock(gate)
        {
            if(count>maximum-charged)throw new IOException(I18n.Diagnostic("The reception limit of this release is reached.", "0019039bb7cb"));
            charged+=count;
        }
        received(count);
    }
    private void Reserve(Upload upload,long length)
    {
        lock(gate)
        {
            long reserved=uploads.Values.Where(item=>!ReferenceEquals(item,upload)&&!item.Published).Sum(item=>item.ReservedLength);
            if(length>maximum-reserved)throw new IOException(I18n.Diagnostic("The reserved memory of the release is exhausted.", "b054f000e972"));
            upload.ReservedLength=length;
        }
    }
    internal FileStream Read(WebDavLocalEntry entry)
    {
        Require();
        if(entry.File==null||entry.Directory)throw new IOException(I18n.Diagnostic("The file is not available.", "e472d9f7cb9a"));
        var stream=LocalShareFiles.Open(entry.File,true);
        try
        {
            if(stream.Length!=entry.Bytes||File.GetLastWriteTimeUtc(stream.Name).Ticks!=entry.Modified||
                LocalShareFiles.SampleSha256(stream)!=entry.Sample)throw new IOException(I18n.Diagnostic("The shared file has been changed.", "0409968bbad4"));
            return stream;
        }
        catch{stream.Dispose();throw;}
    }
    internal async Task<LocalSendFileResult> Complete(Upload upload,string name,CancellationToken token,bool alreadyApproved=false)
    {
        Require();name=IncomingName(name);
        if(Temporary(name))throw new IOException(I18n.Diagnostic("Temporary file names cannot be published.", "bc0fd1b12ddf"));
        if(StagedFolderPublisher.PackageRoot(name)!=null)return await StagePackageFile(upload,name,token).ConfigureAwait(false);
        if(directory==null||upload.Published)throw new IOException(I18n.Diagnostic("The file is already published.", "acc08c473fb6"));
        if(!await approvals.WaitAsync(0,token).ConfigureAwait(false))throw new IOException(I18n.Diagnostic("Another file offering is waiting for acceptance.", "6ef824c6ebd6"));
        string final=name["incoming/".Length..];
        LocalSendFileResult? result=null;string? issue=null;string outcome="rejected";
        try
        {
            string target=TargetPath(name);
            lock(gate)if(entries.ContainsKey(name)||uploads.TryGetValue(name,out var other)&&!ReferenceEquals(other,upload))
                throw new IOException(I18n.Diagnostic("The selected release target is occupied.", "d7bf15ada81f"));
            if(File.Exists(target)||Directory.Exists(target))throw new IOException("The selected release target is occupied.");
            string hash=await upload.FinishBytes(token).ConfigureAwait(false);
            if(!alreadyApproved)
            {
                var offer=new PrivateShareOffer(upload.Id,Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)),final,upload.Length,
                    DateTimeOffset.UtcNow.AddSeconds(25));
                var decision=new Decision(offer);lock(gate)pending=decision;
                bool accept=false;
                try{accept=await decision.Result.Task.WaitAsync(TimeSpan.FromSeconds(25),token).ConfigureAwait(false);}
                catch(TimeoutException){}
                finally{lock(gate)pending=null;}
                if(!accept)throw new IOException(I18n.Diagnostic("File offer was rejected or expired.", "96d099fa20b5"));
            }
            Require();token.ThrowIfCancellationRequested();
            if(File.Exists(target)||Directory.Exists(target))throw new IOException("The selected release target has now been occupied.");
            result=publish(upload.Stage,new(upload.Id,final,upload.Length,LocalSendProtocol.FileType(final),null),hash,token);
            upload.PublishedAs("incoming/"+result.Name);outcome=result.State;
            string saved=LocalShareFiles.ValidatePath(Path.Combine(directory,result.Name.Replace('/',Path.DirectorySeparatorChar)));
            if(upload.Modified is {} modified)
                try{File.SetLastWriteTimeUtc(saved,modified.UtcDateTime);}catch(IOException){}catch(ArgumentOutOfRangeException){}
            using var input=LocalShareFiles.Open(saved);
            var entry=new WebDavLocalEntry(upload.Name,saved,false,input.Length,File.GetLastWriteTimeUtc(saved).Ticks,
                LocalShareFiles.SampleSha256(input),"W/\""+hash+"\"");
            lock(gate)entries[entry.Name]=entry;
            return result;
        }
        catch(Exception error)when(error is not OutOfMemoryException)
        {issue=TvLibrary.Title(error.Message,160);if(error is OperationCanceledException)outcome="cancelled";throw;}
        finally
        {
            try{history(new(upload.Id,"receive",peer,upload.Started,DateTimeOffset.UtcNow,outcome,
                result??new(upload.Id,final,upload.Length,upload.Length,outcome),issue));}
            finally{approvals.Release();}
        }
    }
    internal void Sent(WebDavLocalEntry entry,long bytes,DateTimeOffset started)
    {
        if(bytes==0)return;
        string id=Guid.NewGuid().ToString("N"),outcome=bytes>=entry.Bytes?"sent":"partial";
        history(new(id,"send",peer,started,DateTimeOffset.UtcNow,outcome,new(id,entry.Name,entry.Bytes,Math.Min(bytes,entry.Bytes),outcome)));
    }
    public void Dispose()
    {
        Upload[] outstanding;lock(gate)
        {
            if(disposed)return;disposed=true;pending?.Result.TrySetResult(false);outstanding=uploads.Values.ToArray();
        }
        foreach(var upload in outstanding)upload.Dispose();
        DisposePackages();
        approvals.Dispose();
    }
}
