using System.Text.Json;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

public sealed record SyncthingVersionOptions(string Mode="off",int Keep=5,int MaxDays=365,long MaximumBytes=10737418240);
public sealed record SyncthingVersionInfo(string Id,string Name,long Bytes,DateTimeOffset Archived,string Reason,string Sha256);
public sealed record SyncthingVersionList(string Folder,SyncthingVersionInfo[] Versions,long Bytes,int Unavailable,int Total=0,int Offset=0);
internal sealed record SyncthingVersionRecord(SyncthingVersionInfo Info,long ModifiedTicks);
internal sealed record SyncthingArchiveResult(SyncthingVersionInfo Version,int Pruned,string? Issue);

// An app-owned subtree of the standard excluded .stversions directory.
// Existing versions created by other clients remain independent.
internal static class SyncthingVersionArchive
{
    private const int ArchiveLimit=2048;
    internal static SyncthingVersionOptions Normalize(SyncthingVersionOptions? input)
    {
        var options=input??new();
        if(options.Mode is not ("off" or "trashcan" or "simple" or "staggered")||
            options.Keep is <1 or >2048||options.MaxDays is <0 or >3650||options.MaximumBytes is <1 or >1099511627776)
            throw new FormatException(I18n.Diagnostic("Check syncthing file versioning and retention limits.", "0312547a557d"));
        return options.Mode=="off"?new():options.Mode=="trashcan"?options with{Keep=1}:options;
    }
    private static string ArchiveRoot(string root,bool create)
    {
        string folder=Path.Combine(SyncthingContinuous.Root(root),".stversions","MultiTunnelDL");
        folder=LocalShareFiles.ValidateLocalOutputDirectory(folder);
        if(create)Directory.CreateDirectory(folder);
        if(Directory.Exists(folder))LocalShareFiles.ValidatePath(folder);
        return folder;
    }
    private static string Metadata(string archive,string id)=>Path.Combine(archive,id+".json");
    private static string Data(string archive,string id)=>Path.Combine(archive,id+".data");
    private static bool ValidId(string? id)=>id is {Length:32}&&id.All(char.IsAsciiHexDigit);
    private static bool ValidHash(string? hash)=>hash is {Length:64}&&hash.All(char.IsAsciiHexDigit);

    private static SyncthingVersionRecord ReadRecord(string archive,string id)
    {
        if(!ValidId(id))throw new FormatException(I18n.Diagnostic("Invalid file version.", "ea12ec312fed"));
        using var stream=LocalShareFiles.Open(Metadata(archive,id));
        if(stream.Length is <=0 or >64*1024)throw new IOException(I18n.Diagnostic("Invalid version dataset.", "0bf8b3bb4459"));
        var record=JsonSerializer.Deserialize<SyncthingVersionRecord>(stream,Storage.Json)??throw new IOException(I18n.Diagnostic("Version dataset missing.", "6a1eb7741ed9"));
        var info=record.Info;
        if(info==null||info.Id!=id||info.Bytes<0||!ValidHash(info.Sha256)||info.Reason is not ("replaced" or "deleted" or "restored")||
            LocalSendProtocol.RelativeName(info.Name)!=info.Name||info.Name.Split('/').Any(SyncthingContinuous.Reserved))
            throw new IOException(I18n.Diagnostic("Version dataset contains an invalid path or checksum.", "0ad449accb8d"));
        using var data=LocalShareFiles.Open(Data(archive,id));
        if(data.Length!=info.Bytes||File.GetLastWriteTimeUtc(data.SafeFileHandle).Ticks!=record.ModifiedTicks)
            throw new IOException(I18n.Diagnostic("The archived file has been changed.", "821da765eec6"));
        return record;
    }
    private static (SyncthingVersionRecord[] Records,int Unavailable) ReadAll(string archive)
    {
        if(!Directory.Exists(archive))return ([],0);
        var entries=new List<SyncthingVersionRecord>();
        int unavailable=0,examined=0;
        foreach(string file in Directory.EnumerateFiles(archive,"*.json",SearchOption.TopDirectoryOnly))
        {
            if(++examined>ArchiveLimit+1024)throw new IOException(I18n.Diagnostic("Too many Syncthing version records.", "c84c3684f4e4"));
            try{entries.Add(ReadRecord(archive,Path.GetFileNameWithoutExtension(file)));}
            catch(Exception error)when(error is IOException or FormatException or UnauthorizedAccessException or JsonException){unavailable++;}
        }
        return (entries.OrderByDescending(record=>record.Info.Archived).ThenBy(record=>record.Info.Id,StringComparer.Ordinal).ToArray(),unavailable);
    }
    internal static SyncthingVersionList List(string root,string folder)
    {
        var checkedArchive=ReadAll(ArchiveRoot(root,false));
        return new(folder,checkedArchive.Records.Select(record=>record.Info).ToArray(),
            checkedArchive.Records.Sum(record=>record.Info.Bytes),checkedArchive.Unavailable,checkedArchive.Records.Length);
    }
    internal static (SyncthingVersionRecord Record,string File) OpenRecord(string root,string id)
    {
        string archive=ArchiveRoot(root,false);
        var record=ReadRecord(archive,id);
        return (record,Data(archive,id));
    }
    internal static void Remove(string root,SyncthingVersionRecord expected)
    {
        string archive=ArchiveRoot(root,false);
        var current=ReadRecord(archive,expected.Info.Id);
        if(current!=expected)throw new IOException(I18n.Diagnostic("The archived file version has been changed.", "9ed90d7bddf9"));
        File.Delete(LocalShareFiles.ValidatePath(Data(archive,expected.Info.Id)));
        File.Delete(LocalShareFiles.ValidatePath(Metadata(archive,expected.Info.Id)));
    }
    internal static SyncthingArchiveResult Store(string root,SyncthingVersionOptions options,string displaced,string relative,
        string hash,long bytes,string reason,CancellationToken token)
    {
        options=Normalize(options);
        if(options.Mode=="off"||bytes>options.MaximumBytes||!ValidHash(hash)||reason is not ("replaced" or "deleted" or "restored"))
            throw new IOException(I18n.Diagnostic("The selected storage does not allow this file version.", "43906afe67b0"));
        relative=LocalSendProtocol.RelativeName(relative);
        if(relative.Split('/').Any(SyncthingContinuous.Reserved))throw new FormatException("Invalid relative version path.");
        string file=LocalShareFiles.ValidatePath(displaced);
        string sourceRoot=SyncthingContinuous.Root(root);
        if(!file.StartsWith(sourceRoot+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            throw new IOException(I18n.Diagnostic("The file version is outside the selected folder.", "315ffef674f7"));
        string archive=ArchiveRoot(root,true);
        _=ReadAll(archive);
        var details=new FileInfo(file);
        if(details.Length!=bytes)throw new IOException(I18n.Diagnostic("The local file version has been changed.", "37163954f53e"));
        var record=new SyncthingVersionRecord(new(Guid.NewGuid().ToString("N"),relative,bytes,DateTimeOffset.UtcNow,reason,hash),
            details.LastWriteTimeUtc.Ticks);
        string meta=Metadata(archive,record.Info.Id),target=Data(archive,record.Info.Id);
        bool ownMetadata=false,moved=false;
        try
        {
            token.ThrowIfCancellationRequested();
            using(var output=new FileStream(meta,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                ownMetadata=true;
                JsonSerializer.Serialize(output,record,Storage.Json);output.Flush(true);
            }
            token.ThrowIfCancellationRequested();
            File.Move(file,target,false);moved=true;
        }
        finally
        {
            if(ownMetadata&&!moved)File.Delete(meta);
        }
        try
        {
            var (count,issue)=Prune(archive,options,record.Info.Id);
            return new(record.Info,count,issue);
        }
        catch(Exception error)when(error is IOException or FormatException or UnauthorizedAccessException or JsonException)
        {return new(record.Info,0,"The file version was backed up. The archive was not cleaned up.");}
    }
    private static long Bucket(DateTimeOffset now,DateTimeOffset archived)
    {
        double age=Math.Max(0,(now-archived).TotalSeconds);
        if(age<3600)return (long)(age/30);
        if(age<86400)return 1000+(long)(age/3600);
        if(age<30*86400)return 2000+(long)(age/86400);
        return 3000+(long)(age/(7*86400));
    }
    private static (int Pruned,string? Issue) Prune(string archive,SyncthingVersionOptions options,string newId)
    {
        var data=ReadAll(archive);
        var now=DateTimeOffset.UtcNow;
        var keep=new HashSet<string>(StringComparer.Ordinal);
        foreach(var group in data.Records.GroupBy(record=>record.Info.Name,StringComparer.OrdinalIgnoreCase))
        {
            var timely=group.Where(record=>options.MaxDays==0||record.Info.Archived>=now.AddDays(-options.MaxDays)).ToArray();
            var retained=options.Mode=="staggered"?timely.GroupBy(record=>Bucket(now,record.Info.Archived))
                .Select(bucket=>bucket.OrderBy(record=>record.Info.Archived).First()):
                timely.OrderByDescending(record=>record.Info.Archived).Take(options.Keep);
            foreach(var record in retained)keep.Add(record.Info.Id);
        }
        // Keep the newly captured file until a subsequent archiving pass even
        // if it belongs to a staggered interval that already contains a version.
        keep.Add(newId);
        long total=data.Records.Where(record=>keep.Contains(record.Info.Id)).Sum(record=>record.Info.Bytes);
        foreach(var old in data.Records.Reverse())
        {
            if(total<=options.MaximumBytes&&keep.Count<=ArchiveLimit)break;
            if(old.Info.Id==newId||!keep.Remove(old.Info.Id))continue;
            total-=old.Info.Bytes;
        }
        int count=0,errors=0;
        foreach(var record in data.Records.Where(record=>!keep.Contains(record.Info.Id)))
        {
            try
            {
                var current=ReadRecord(archive,record.Info.Id);
                if(current!=record)throw new IOException(I18n.Diagnostic("Version data has been changed.", "28a36d05f539"));
                File.Delete(LocalShareFiles.ValidatePath(Data(archive,record.Info.Id)));
                File.Delete(LocalShareFiles.ValidatePath(Metadata(archive,record.Info.Id)));
                count++;
            }
            catch(Exception error)when(error is IOException or FormatException or UnauthorizedAccessException or JsonException){errors++;}
        }
        return (count,errors>0||data.Unavailable>0?"Some version files are not available or could not be cleaned up.":null);
    }
}
