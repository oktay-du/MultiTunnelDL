using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record SyncthingKnownFile(string Name,string Content,byte[] Version,bool Directory,bool Deleted,
    long Modified,int Nanos,ulong ModifiedBy,int BlockSize=0);
public sealed record SyncthingFolderCheckpoint(string Id,string Directory,string Folder,string DeviceId,
    SyncthingKnownFile[] Files,DateTimeOffset Updated,string? Adapter=null,string? AdapterId=null,string? Peer=null,int Port=22000,
    bool Listen=false,bool PropagateDeletes=false,bool Reconnect=true,bool Announce=false,bool ResumePartial=true,
    SyncthingVersionOptions? Versioning=null,string Mode="send-receive",SyncthingRoute[]? Alternatives=null,bool SharePartial=false);
public sealed record SyncthingFolderView(string Id,string Directory,string Folder,string DeviceId,int Files,DateTimeOffset Updated,
    string? Adapter=null,string? AdapterId=null,string? Peer=null,int Port=22000,bool Listen=false,bool PropagateDeletes=false,
    bool Reconnect=true,bool Announce=false,bool ResumePartial=true,SyncthingVersionOptions? Versioning=null,string Mode="send-receive",
    SyncthingRoute[]? Alternatives=null,bool SharePartial=false);

// BEP version vectors are unsigned 64-bit device IDs and counters.
internal static class SyncthingVersions
{
    internal static SortedDictionary<ulong,ulong> Parse(byte[] data)
    {
        var result=new SortedDictionary<ulong,ulong>();
        foreach(var counter in NearbyWire.Read(data,8192,256).Repeated(1))
        {
            var fields=NearbyWire.Read(counter,64,4);
            ulong id=unchecked((ulong)fields.Number(1,false)),value=unchecked((ulong)fields.Number(2,false));
            if(value==0||!result.TryAdd(id,value))throw new IOException(I18n.Diagnostic("Invalid Syncthing version vector.", "9085f95b9440"));
        }
        return result;
    }
    internal static byte[] Encode(SortedDictionary<ulong,ulong> values)
    {
        var fields=values.Select(pair=>NearbyWire.Data(1,NearbyWire.Write(
            NearbyWire.Integer(1,unchecked((long)pair.Key)),NearbyWire.Integer(2,unchecked((long)pair.Value))))).ToArray();
        return NearbyWire.Write(fields);
    }

    // 1: local dominates, -1: remote dominates, 0: equal, 2: concurrent.
    internal static int Compare(byte[] local,byte[] remote)
    {
        var left=Parse(local);var right=Parse(remote);
        bool higher=false,lower=false;
        foreach(ulong id in left.Keys.Union(right.Keys))
        {
            ulong a=left.GetValueOrDefault(id),b=right.GetValueOrDefault(id);
            higher|=a>b;lower|=a<b;
        }
        return higher?(lower?2:1):(lower?-1:0);
    }
    internal static byte[] Advance(byte[] previous,ulong device,byte[]? merge=null)
    {
        var values=Parse(previous);
        if(merge!=null)foreach(var counter in Parse(merge))
            values[counter.Key]=Math.Max(values.GetValueOrDefault(counter.Key),counter.Value);
        values[device]=checked(values.GetValueOrDefault(device)+1);
        if(values.Count>256)throw new IOException(I18n.Diagnostic("Syncthing version vector contains too many devices.", "3a693986cea3"));
        return Encode(values);
    }
    internal static byte[] Merge(byte[] local,byte[] remote)
    {
        var values=Parse(local);
        foreach(var counter in Parse(remote))values[counter.Key]=Math.Max(values.GetValueOrDefault(counter.Key),counter.Value);
        if(values.Count>256)throw new IOException(I18n.Diagnostic("Syncthing version vector contains too many devices.", "3a693986cea3"));
        return Encode(values);
    }
}

// One filesystem mutation/checkpoint lock per explicitly shared local folder.
// Each BEP connection still keeps its own transport, index ID and sequence.
internal sealed class SyncthingSharedFolder(SyncthingKnownFile[] initial)
{
    internal sealed record TemporaryFile(BepFile File,SyncthingPartialFile Partial,Func<bool> Permitted);
    private sealed class TemporaryLease(SyncthingSharedFolder folder,TemporaryFile offer):IDisposable
    {
        public void Dispose()=>Interlocked.CompareExchange(ref folder.temporary,null,offer);
    }
    private TemporaryFile? temporary;
    internal TemporaryFile? Temporary=>Volatile.Read(ref temporary);
    internal IDisposable PublishTemporary(BepFile file,SyncthingPartialFile partial,Func<bool> permitted)
    {
        var offer=new TemporaryFile(file,partial,permitted);
        if(Interlocked.CompareExchange(ref temporary,offer,null)!=null)
            throw new IOException(I18n.Diagnostic("Another partial file exchange already runs in the same folder.", "8ee4bdbd27b0"));
        return new TemporaryLease(this,offer);
    }
    internal readonly SemaphoreSlim Mutations=new(1,1);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string,SyncthingSession> connected=new(StringComparer.Ordinal);
    internal void Register(SyncthingSession session)=>connected[session.Id]=session;
    internal void Unregister(SyncthingSession session)=>connected.TryRemove(session.Id,out _);
    internal SyncthingSession[] Peers()=>connected.Values.ToArray();
    internal SyncthingKnownFile[] Files{get;private set;}=initial;
    internal long Generation{get;private set;}
    internal void Commit(SyncthingKnownFile[] files)
    {
        Files=files;
        Generation++;
    }
    internal static SyncthingKnownFile[] Merge(IEnumerable<SyncthingFolderCheckpoint> checkpoints)
    {
        var result=new Dictionary<string,SyncthingKnownFile>(StringComparer.OrdinalIgnoreCase);
        foreach(var checkpoint in checkpoints.OrderBy(item=>item.Updated))
        foreach(var file in checkpoint.Files)
        {
            if(!result.TryGetValue(file.Name,out var known))
            {
                if(result.Count>=SyncthingContinuous.EntryLimit)throw new IOException(I18n.Diagnostic("Too many common syncthing versions.", "df0e4d656e10"));
                result.Add(file.Name,file);continue;
            }
            if(file.Name!=known.Name)throw new IOException(I18n.Diagnostic("Saved syncthing file names are ambiguous on Windows.", "f2977f110664"));
            int order=SyncthingVersions.Compare(known.Version,file.Version);
            if(order==-1)result[file.Name]=file;
            else if(order==2||order==0)
            {
                if(known.Content!=file.Content||known.Directory!=file.Directory||known.Deleted!=file.Deleted)
                    throw new IOException((I18n.Diagnostic("The saved versions contain a conflict for", "a0b73af6e702") + " ")+file.Name+I18n.Diagnostic("First, reconcile the previous folders individually.", "7439a5f66e82"));
                if(order==2)result[file.Name]=known with{Version=SyncthingVersions.Merge(known.Version,file.Version)};
            }
        }
        return result.Values.OrderBy(item=>item.Name,StringComparer.Ordinal).ToArray();
    }
}

internal sealed class SyncthingContinuous:IDisposable
{
    internal const int EntryLimit=4096;
    private readonly string directory;
    private readonly bool propagateDeletes;
    private Dictionary<string,SyncthingKnownFile> known;
    private readonly Action<SyncthingKnownFile[]> save;
    private readonly FileSystemWatcher watcher;
    private SyncthingIgnore rules;
    private int dirty=1;
    private long lastScan,lastFull;
    private long sequence;
    private int disposed;
    private readonly SyncthingSharedFolder shared;
    private readonly SyncthingVersionOptions versioning;
    internal string Mode{get;}
    internal bool SendOnly=>Mode=="send-only";
    internal bool ReceiveOnly=>Mode=="receive-only";
    private long observedGeneration=-1;
    internal SemaphoreSlim Mutations=>shared.Mutations;
    internal bool SharedChanged=>observedGeneration!=shared.Generation;

    internal SyncthingContinuous(string directory,bool propagateDeletes,SyncthingKnownFile[] checkpoint,Action<SyncthingKnownFile[]> save,
        string? expectedRules=null,SyncthingSharedFolder? shared=null,SyncthingVersionOptions? versioning=null,string mode="send-receive")
    {
        this.directory=directory;this.propagateDeletes=propagateDeletes;this.save=save;
        this.shared=shared??new(checkpoint);
        this.versioning=SyncthingVersionArchive.Normalize(versioning);
        Mode=mode;
        rules=SyncthingIgnore.Load(directory);
        if(expectedRules!=null&&expectedRules!=rules.Revision)throw new IOException(I18n.Diagnostic("The Syncthing exclusion rules have been changed since the release.", "942563a9fc9b"));
        known=checkpoint.ToDictionary(file=>file.Name,StringComparer.OrdinalIgnoreCase);
        if(known.Count>EntryLimit)throw new IOException(I18n.Diagnostic("Too much stored syncthing file metadata.", "63f3296bb1d9"));
        watcher=new FileSystemWatcher(directory)
        {
            IncludeSubdirectories=true,NotifyFilter=NotifyFilters.FileName|NotifyFilters.DirectoryName|
                NotifyFilters.LastWrite|NotifyFilters.Size|NotifyFilters.CreationTime,
            InternalBufferSize=65536
        };
        watcher.Changed+=Changed;watcher.Created+=Changed;watcher.Deleted+=Changed;watcher.Renamed+=Changed;
        watcher.Error+=(_,_)=>Interlocked.Exchange(ref dirty,1);
        watcher.EnableRaisingEvents=true;
    }
    private void Changed(object? sender,FileSystemEventArgs args)
    {
        string relative=Path.GetRelativePath(directory,args.FullPath);
        if(relative.Equals(".stignore",StringComparison.OrdinalIgnoreCase)||
            !relative.Split([Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar]).Any(Reserved))
            Interlocked.Exchange(ref dirty,1);
    }
    internal static bool Reserved(string name)=>name.Equals(".stfolder",StringComparison.OrdinalIgnoreCase)||
        name.Equals(".stversions",StringComparison.OrdinalIgnoreCase)||name.Equals(".stignore",StringComparison.OrdinalIgnoreCase)||
        name.StartsWith(".mtdl-bep-",StringComparison.OrdinalIgnoreCase)||name.StartsWith(".syncthing.",StringComparison.OrdinalIgnoreCase)||
        name.StartsWith("~syncthing~",StringComparison.OrdinalIgnoreCase);
    internal static string Root(string input)
    {
        string value=Path.TrimEndingDirectorySeparator(LocalShareFiles.ValidatePath(input));
        if(value.Length<=3||!Directory.Exists(value))throw new FormatException(I18n.Diagnostic("Select a specific local synchronization folder.", "91e327d76e77"));
        return value;
    }
    internal static WebDavLocalEntry[] Entries(string root,SyncthingIgnore? ignore=null)
    {
        root=Root(root);
        ignore??=SyncthingIgnore.Load(root);
        var entries=new Dictionary<string,WebDavLocalEntry>(StringComparer.OrdinalIgnoreCase);
        var seen=new Dictionary<string,WebDavLocalEntry>(StringComparer.OrdinalIgnoreCase);
        var pending=new Stack<string>();pending.Push(root);
        long blocks=0;
        while(pending.TryPop(out string? current))
        {
            foreach(string path in Directory.EnumerateFileSystemEntries(LocalShareFiles.ValidatePath(current)))
            {
                if(Reserved(Path.GetFileName(path)))continue;
                string relative=LocalSendProtocol.RelativeName(Path.GetRelativePath(root,path).Replace('\\','/')).Normalize(NormalizationForm.FormC);
                bool ignored=ignore.Match(relative).Ignored;
                if(ignored&&!ignore.HasIncludes)continue;
                var attributes=File.GetAttributes(path);
                bool folder=(attributes&FileAttributes.Directory)!=0;
                if(ignored&&!folder)continue;
                string full=LocalShareFiles.ValidatePath(path);
                WebDavLocalEntry entry;
                if(folder)
                {
                    pending.Push(full);entry=new(relative,null,true,0,Directory.GetLastWriteTimeUtc(full).Ticks,null,"");
                    if(seen.Count>=EntryLimit||!seen.TryAdd(relative,entry))
                        throw new IOException(I18n.Diagnostic("Syncthing folder contains too many or duplicate folder names on Windows.", "157387edc4bb"));
                    if(ignored)continue;
                }
                else
                {
                    using var input=LocalShareFiles.Open(full);
                    long length=input.Length;
                    if(length>549755813888L)throw new IOException(I18n.Diagnostic("Syncthing file exceeds the size limit.", "d5106011417b"));
                    blocks+=Math.Max(1,(length+SyncthingBep.FileBlockSize(length)-1)/SyncthingBep.FileBlockSize(length));
                    if(blocks>262144)throw new IOException(I18n.Diagnostic("Syncthing folder contains too many file blocks.", "eb1d9d0228e2"));
                    entry=new(relative,full,false,length,File.GetLastWriteTimeUtc(full).Ticks,LocalShareFiles.SampleSha256(input),"");
                }
                if(entries.Count>=EntryLimit||!entries.TryAdd(relative,entry))
                    throw new IOException(I18n.Diagnostic("Syncthing folder contains too many file names or duplicates on Windows.", "b73220577ae8"));
                for(string parent=relative.Contains('/')?relative[..relative.LastIndexOf('/')]:"";parent.Length>0;
                    parent=parent.Contains('/')?parent[..parent.LastIndexOf('/')]:"")
                {
                    if(entries.ContainsKey(parent))break;
                    if(!seen.TryGetValue(parent,out var ancestor)||entries.Count>=EntryLimit)
                        throw new IOException(I18n.Diagnostic("Syncthing folder structure has been changed.", "1eee7e90e9d2"));
                    entries.Add(parent,ancestor);
                }
            }
        }
        return entries.Values.OrderBy(entry=>entry.Name,StringComparer.Ordinal).ToArray();
    }
    internal static string Content(BepFile file)
    {
        if(file.Deleted)return "deleted";
        if(file.Directory)return "directory";
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> count=stackalloc byte[12];
        System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(count,file.Size);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(count[8..],file.BlockSize);
        hash.AppendData(count);
        if(file.Size>0)foreach(var block in file.Blocks)hash.AppendData(block.Hash);
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }
    internal static bool Same(BepFile local,BepFile remote)=>
        local.Directory==remote.Directory&&local.Deleted==remote.Deleted&&Content(local)==Content(remote);
    private SyncthingKnownFile Checkpoint(BepFile file)=>new(file.Name,Content(file),file.Version,file.Directory,file.Deleted,
        file.Modified,file.Nanos,file.ModifiedBy,file.BlockSize);
    private void Save(Dictionary<string,SyncthingKnownFile> next)
    {
        if(next.Count>EntryLimit)throw new IOException(I18n.Diagnostic("Too many Syncthing versions.", "761a4e05af30"));
        var snapshot=next.Values.OrderBy(file=>file.Name,StringComparer.Ordinal).ToArray();
        save(snapshot);
        shared.Commit(snapshot);observedGeneration=shared.Generation;
        known=next;
    }
    internal BepFile Sequence(BepFile file)=>file with{Sequence=++sequence};
    internal void Remember(BepFile file)
    {
        if(file.Invalid)return;
        var next=new Dictionary<string,SyncthingKnownFile>(known,StringComparer.OrdinalIgnoreCase){[file.Name]=Checkpoint(file)};
        Save(next);
    }
    internal void Remember(IEnumerable<BepFile> files)
    {
        var next=new Dictionary<string,SyncthingKnownFile>(known,StringComparer.OrdinalIgnoreCase);
        foreach(var file in files.Where(file=>!file.Invalid))next[file.Name]=Checkpoint(file);
        Save(next);
    }
    internal async Task<BepFile[]> Scan(IReadOnlyDictionary<string,BepFile> previous,ulong device,bool initial,CancellationToken token)
    {
        long now=System.Diagnostics.Stopwatch.GetTimestamp();
        bool rulesChanged=!Volatile.Read(ref rules).Current();
        bool sharedChanged=SharedChanged;
        if(sharedChanged)
        {
            known=shared.Files.ToDictionary(file=>file.Name,StringComparer.OrdinalIgnoreCase);
        }
        bool full=initial||sharedChanged||rulesChanged||lastFull==0||System.Diagnostics.Stopwatch.GetElapsedTime(lastFull,now)>TimeSpan.FromMinutes(3);
        if(!full&&Volatile.Read(ref dirty)==0&&System.Diagnostics.Stopwatch.GetElapsedTime(lastScan,now)<TimeSpan.FromSeconds(20))
            return [];
        Interlocked.Exchange(ref dirty,0);
        var updatedRules=SyncthingIgnore.Load(directory);
        var entries=Entries(directory,updatedRules);
        var present=entries.Select(entry=>entry.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var changes=new List<BepFile>();
        var next=new Dictionary<string,SyncthingKnownFile>(known,StringComparer.OrdinalIgnoreCase);
        bool changedCheckpoint=false;
        foreach(var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            if(previous.TryGetValue(entry.Name,out var prior)&&(!prior.Invalid||prior.LocalDivergence)&&!prior.Deleted&&!full&&prior.Local==entry)continue;
            known.TryGetValue(entry.Name,out var saved);
            int size=prior?.BlockSize??saved?.BlockSize??0;
            int? blockSize=size>=SyncthingBep.MinimumBlock&&size<=SyncthingBep.MaximumBlock&&
                (entry.Bytes+size-1)/size<=4096?size:null;
            var file=await SyncthingBep.Build(entry,device,0,1,token,blockSize).ConfigureAwait(false);
            string content=Content(file);
            if(saved!=null&&saved.Name!=entry.Name)
                throw new IOException(I18n.Diagnostic("Syncthing file names differ only by capitalization and lower case.", "175604c2d4de"));
            if(ReceiveOnly&&(saved==null||saved.Deleted||saved.Content!=content))
            {
                file=file with{Version=saved?.Version??[],ModifiedBy=saved?.ModifiedBy??device,Invalid=true,
                    LocalDivergence=true,NeverAdvertise=saved==null};
                if(prior is {LocalDivergence:true}&&prior.Local==file.Local&&Same(prior,file)&&
                    prior.Version.AsSpan().SequenceEqual(file.Version))continue;
                changes.Add(Sequence(file));continue;
            }
            if(saved!=null&&!saved.Deleted&&saved.Content==content)
            {
                file=file with{Version=saved.Version,Modified=saved.Modified,Nanos=saved.Nanos,ModifiedBy=saved.ModifiedBy};
                if(prior!=null&&!prior.Invalid&&!prior.Deleted&&prior.Local==file.Local&&Same(prior,file)&&
                    prior.Version.AsSpan().SequenceEqual(file.Version))continue;
            }
            else
            {
                file=file with{Version=SyncthingVersions.Advance(saved?.Version??[],device)};
                next[entry.Name]=Checkpoint(file);changedCheckpoint=true;
            }
            changes.Add(Sequence(file));
        }
        foreach(var saved in known.Values.ToArray())
        {
            if(present.Contains(saved.Name))continue;
            if(previous.TryGetValue(saved.Name,out var existing)&&(existing.Invalid||existing.Deleted)&&
                (!existing.LocalDivergence||existing.Local==null)&&
                existing.Version.AsSpan().SequenceEqual(saved.Version)&&(!saved.Deleted||existing.Deleted)&&!rulesChanged)continue;
            // Applying a new ignore pattern invalidates the announced index
            // entry. It must never publish a deletion of a now-excluded file.
            bool delete=(!ReceiveOnly&&propagateDeletes||ReceiveOnly&&saved.Deleted)&&!updatedRules.Match(saved.Name).Ignored;
            var version=delete&&!saved.Deleted?SyncthingVersions.Advance(saved.Version,device):saved.Version;
            var modified=DateTimeOffset.UtcNow;
            var missing=new BepFile(saved.Name,0,saved.Directory,delete&&!saved.Deleted?modified.ToUnixTimeSeconds():saved.Modified,
                delete&&!saved.Deleted?(int)(modified.Ticks%TimeSpan.TicksPerSecond)*100:saved.Nanos,0,SyncthingBep.MinimumBlock,version,[],"",
                ModifiedBy:delete&&!saved.Deleted?device:saved.ModifiedBy,Deleted:delete,Invalid:!delete,
                LocalDivergence:ReceiveOnly&&!saved.Deleted&&!updatedRules.Match(saved.Name).Ignored);
            if(delete&&!saved.Deleted){next[saved.Name]=Checkpoint(missing);changedCheckpoint=true;}
            changes.Add(Sequence(missing));
        }
        if(ReceiveOnly)
            foreach(var prior in previous.Values.Where(file=>file.NeverAdvertise&&!present.Contains(file.Name)))
                changes.Add(Sequence(prior with{Local=null,Blocks=[],Size=0,Deleted=true,LocalDivergence=false}));
        if(!updatedRules.Current())throw new IOException(I18n.Diagnostic("Syncthing exclusion rules were changed during folder checking.", "7d126d597ef0"));
        if(changedCheckpoint||initial)Save(next);
        Volatile.Write(ref rules,updatedRules);
        observedGeneration=shared.Generation;
        lastScan=now;if(full)lastFull=now;
        return changes.ToArray();
    }
    internal string Target(string relative,bool createParents)
    {
        relative=LocalSendProtocol.RelativeName(relative);
        string[] path=relative.Split('/');
        if(path.Any(Reserved)||!MayTransfer(relative))throw new IOException(I18n.Diagnostic("The file is protected by Syncthing exclusion rules.", "ae00a2e3b8c6"));
        string parent=Root(directory);
        foreach(string part in path.Take(path.Length-1))
        {
            parent=LocalShareFiles.ValidateLocalOutputDirectory(Path.Combine(parent,part));
            if(createParents)Directory.CreateDirectory(parent);
            if(Directory.Exists(parent))LocalShareFiles.ValidatePath(parent);
        }
        string target=Path.Combine(parent,path[^1]);
        if(File.Exists(target)||Directory.Exists(target))LocalShareFiles.ValidatePath(target);
        return target;
    }
    internal string Stage(string relative,string scope,bool keep)
    {
        _=Target(relative,true);
        // Root-local staging keeps partial files out of directories whose
        // deletion may later be synchronized.
        return SyncthingPartialFile.Name(Root(directory),scope,relative,keep);
    }
    internal bool PropagateDeletes=>propagateDeletes;
    internal bool KeepVersions=>versioning.Mode!="off";
    internal SyncthingArchiveResult ArchiveVersion(string displaced,BepFile file,string hash,string reason,CancellationToken token)=>
        SyncthingVersionArchive.Store(directory,versioning,displaced,file.Name,hash,file.Size,reason,token);
    internal bool RulesCurrent=>Volatile.Read(ref rules).Current();
    internal int RuleCount=>Volatile.Read(ref rules).Count;
    internal bool MayTransfer(string relative)
    {
        var snapshot=Volatile.Read(ref rules);
        return snapshot.Current()&&!snapshot.Match(relative).Ignored;
    }
    internal void DeleteDirectory(string relative,string target,CancellationToken token)
    {
        if(!propagateDeletes||!MayTransfer(relative))throw new IOException(I18n.Diagnostic("Syncthing erasure adjustment is not released.", "a4922ba4502f"));
        var snapshot=Volatile.Read(ref rules);
        var children=new List<(string Path,string Name,bool Directory,long Bytes,long Modified)>();
        var pending=new Stack<string>();pending.Push(target);
        while(pending.TryPop(out var directoryPath))
        {
            foreach(string child in Directory.EnumerateFileSystemEntries(LocalShareFiles.ValidatePath(directoryPath)))
            {
                token.ThrowIfCancellationRequested();
                if(children.Count>=EntryLimit)throw new IOException(I18n.Diagnostic("Syncthing Erasure Match contains too many excluded files.", "fe575c955959"));
                string name=Path.GetRelativePath(directory,child).Replace('\\','/');
                var decision=snapshot.Match(name);
                if(!decision.Ignored||!decision.Deletable)throw new IOException(I18n.Diagnostic("The folder contains files that are protected from deletions.", "6c0b6cad9bc8"));
                string checkedPath=LocalShareFiles.ValidatePath(child);
                bool folder=Directory.Exists(checkedPath);
                long modified=File.GetLastWriteTimeUtc(checkedPath).Ticks;
                children.Add((checkedPath,name,folder,folder?0:new FileInfo(checkedPath).Length,modified));
                if(folder)pending.Push(checkedPath);
            }
        }
        foreach(var child in children.OrderByDescending(value=>value.Name.Count(c=>c=='/')))
        {
            token.ThrowIfCancellationRequested();
            if(!snapshot.Current()||!snapshot.Match(child.Name).Deletable||LocalShareFiles.ValidatePath(child.Path)!=child.Path)
                throw new IOException(I18n.Diagnostic("Syncthing deletion rules or file path have been changed.", "0cfb802d07aa"));
            if(child.Directory)Directory.Delete(child.Path,false);
            else
            {
                var info=new FileInfo(child.Path);
                if(info.Length!=child.Bytes||info.LastWriteTimeUtc.Ticks!=child.Modified)
                    throw new IOException(I18n.Diagnostic("An excluded file was changed during deletion matching.", "c0db9befc2ed"));
                File.Delete(child.Path);
            }
        }
        if(!snapshot.Current()||!MayTransfer(relative))throw new IOException(I18n.Diagnostic("Syncthing exclusion rules have been changed.", "80c161f44141"));
        Directory.Delete(target,false);
    }
    internal bool StillMatches(BepFile file,string target,CancellationToken token)=>StillMatches(file,target,token,false,out _);

    internal bool StillMatches(BepFile file,string target,CancellationToken token,bool computeHash,out string? hash)
    {
        hash=null;
        if(file.Deleted||file.Invalid&&!file.LocalDivergence||file.LocalDivergence&&file.Local==null)return !File.Exists(target)&&!Directory.Exists(target);
        if(file.Directory)return Directory.Exists(target)&&LocalShareFiles.ValidatePath(target)==target;
        if(!File.Exists(target))return false;
        using var input=LocalShareFiles.Open(target);
        if(input.Length!=file.Size)return false;
        using var full=computeHash?IncrementalHash.CreateHash(HashAlgorithmName.SHA256):null;
        byte[] buffer=new byte[file.BlockSize];
        foreach(var block in file.Blocks)
        {
            token.ThrowIfCancellationRequested();input.ReadExactly(buffer.AsSpan(0,block.Size));
            if(!SHA256.HashData(buffer.AsSpan(0,block.Size)).AsSpan().SequenceEqual(block.Hash))return false;
            full?.AppendData(buffer.AsSpan(0,block.Size));
        }
        if(full!=null)hash=Convert.ToHexStringLower(full.GetHashAndReset());
        return true;
    }
    internal static int Winner(BepFile local,BepFile remote)
    {
        if(local.Deleted!=remote.Deleted)return local.Deleted?-1:1;
        int order=local.Modified.CompareTo(remote.Modified);
        if(order==0)order=local.Nanos.CompareTo(remote.Nanos);
        if(order==0)order=local.ModifiedBy.CompareTo(remote.ModifiedBy);
        if(order==0)order=StringComparer.Ordinal.Compare(Content(local),Content(remote));
        return order;
    }
    internal string ConflictPath(string target,BepFile file)
    {
        string parent=Path.GetDirectoryName(target)!;
        string extension=Path.GetExtension(target),name=Path.GetFileNameWithoutExtension(target);
        string stamp=DateTimeOffset.FromUnixTimeSeconds(file.Modified).ToString("yyyyMMdd-HHmmss",System.Globalization.CultureInfo.InvariantCulture);
        string suffix=".sync-conflict-"+stamp+"-"+file.ModifiedBy.ToString("X16");
        int length=Math.Max(1,Math.Min(name.Length,240-extension.Length-suffix.Length-14));
        name=name[..length];
        for(int index=0;index<100;index++)
        {
            string candidate=Path.Combine(parent,LocalSendProtocol.FileName(name+suffix+(index==0?"":"-"+index)+extension));
            if(!File.Exists(candidate)&&!Directory.Exists(candidate))return candidate;
        }
        throw new IOException(I18n.Diagnostic("Too many syncthing conflict files.", "5018c4718727"));
    }
    public void Dispose(){if(Interlocked.Exchange(ref disposed,1)==0)watcher.Dispose();}
}
