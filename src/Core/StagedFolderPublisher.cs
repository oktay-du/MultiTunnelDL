using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

public sealed record StagedFolderFile(string Name,bool Directory,long Bytes,string? Sha256=null);
public sealed record StagedFolderResult(string State,string Target,LocalSendFileResult[] Files,string? Issue=null,string? RecoveryDirectory=null);

internal sealed record StagedFolderMember(string Id,string Name,bool Directory,string? File,long Bytes,string? Sha256);
internal sealed record StagedFolderPublication(StagedFolderResult Result,Dictionary<string,string> RemainingPaths);

internal static class StagedFolderPublisher
{
    internal static bool TemporarySegment(string name)=>name.Length==51&&name.StartsWith(".mtdl-tree-",StringComparison.Ordinal)&&
        name.EndsWith(".partial",StringComparison.Ordinal)&&name.AsSpan(11,32).ToString().All(char.IsAsciiHexDigit);

    internal static string? PackageRoot(string path)
    {
        var parts=path.Split('/');
        for(int i=1;i<parts.Length;i++)
            if(TemporarySegment(parts[i]))return string.Join("/",parts.Take(i+1));
        return null;
    }

    private static string Below(string root,string relative)
    {
        if(relative=="")return root;
        string path=Path.GetFullPath(Path.Combine(root,LocalSendProtocol.RelativeName(relative).Replace('/',Path.DirectorySeparatorChar)));
        string prefix=Path.EndsInDirectorySeparator(root)?root:root+Path.DirectorySeparatorChar;
        if(!path.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))throw new IOException("The packet path lies outside the receiving folder.");
        return path;
    }

    internal static async Task<StagedFolderPublication> Publish(string directory,string relativeTarget,StagedFolderMember[] input,
        Func<bool> allowed,Func<string,List<LocalSendFileResult>,CancellationToken,bool> register,CancellationToken token)
    {
        directory=LocalShareFiles.ValidatePath(directory);
        if(!Directory.Exists(directory))throw new IOException(I18n.Diagnostic("The packet reception folder is not available.", "cb183aa33707"));
        string destination=Below(directory,relativeTarget);
        var members=input.OrderBy(item=>item.Name,StringComparer.Ordinal).ToArray();
        if(members.Length is <1 or >1024||members[0].Name!=""||!members[0].Directory||
            members.Select(item=>item.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=members.Length)
            throw new FormatException(I18n.Diagnostic("The prepared package does not contain a unique folder structure.", "cc7092e90061"));
        var directories=members.Where(item=>item.Directory).Select(item=>item.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach(var member in members.Where(item=>item.Name!=""))
        {
            _=LocalSendProtocol.RelativeName(member.Name);
            if(!directories.Contains(WebDavProtocol.Parent(member.Name)))throw new FormatException("The package lacks a higher-level folder.");
        }
        var fileMembers=members.Where(item=>!item.Directory).ToArray();
        if(fileMembers.Any(item=>item.Bytes<0||item.File==null||item.Sha256 is not {Length:64}||!item.Sha256.All(char.IsAsciiHexDigit))||
            fileMembers.Select(item=>item.File).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=fileMembers.Length)
            throw new FormatException(I18n.Diagnostic("The prepared package contains incomplete files.", "0f8eada4934c"));
        var paths=fileMembers.ToDictionary(item=>item.Id,item=>item.File!,StringComparer.Ordinal);
        var original=new Dictionary<string,string>(paths,StringComparer.Ordinal);
        var results=new List<LocalSendFileResult>();
        var made=new List<string>();
        string working=Below(directory,".mtdl-publish-"+Guid.NewGuid().ToString("N")+".partial");
        bool published=false;
        void Require()
        {
            token.ThrowIfCancellationRequested();
            if(!allowed()||LocalShareFiles.ValidateLocalOutputDirectory(directory)!=directory)
                throw new IOException(I18n.Diagnostic("The private packet release has been revoked or the receiving folder changed.", "5902897b1292"));
        }
        void Create(string path)
        {
            _=LocalShareFiles.ValidateLocalOutputDirectory(path);
            if(Directory.Exists(path))return;
            if(File.Exists(path))throw new IOException("A package folder name is already occupied.");
            Directory.CreateDirectory(path);LocalShareFiles.ValidatePath(path);made.Add(path);
        }
        async Task Verify(StagedFolderMember member,string path)
        {
            Require();string checkedPath=LocalShareFiles.ValidatePath(path);
            string prefix=Path.EndsInDirectorySeparator(directory)?directory:directory+Path.DirectorySeparatorChar;
            if(!checkedPath.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))throw new IOException("A packet file is located outside the receiving data carrier.");
            using var file=LocalShareFiles.Open(checkedPath);
            if(file.Length!=member.Bytes||Convert.ToHexStringLower(await SHA256.HashDataAsync(file,token).ConfigureAwait(false))!=member.Sha256)
                throw new IOException(I18n.Diagnostic("A prepared package file has been changed.", "a7df786c885d"));
        }
        try
        {
            Require();
            if(File.Exists(destination)||Directory.Exists(destination))throw new IOException("The destination packet folder is already available.");
            if(File.Exists(working)||Directory.Exists(working))throw new IOException("The packet intermediate folder is already present.");
            Create(working);
            foreach(string relative in directories.Where(value=>value!="").OrderBy(value=>value.Count(c=>c=='/')).ThenBy(value=>value,StringComparer.Ordinal))
                Create(Below(working,relative));
            foreach(var member in fileMembers)
            {
                Require();
                string target=Below(working,member.Name);
                _=LocalShareFiles.ValidateLocalOutputDirectory(Path.GetDirectoryName(target)!);
                string source=LocalShareFiles.ValidatePath(paths[member.Id]);
                string prefix=Path.EndsInDirectorySeparator(directory)?directory:directory+Path.DirectorySeparatorChar;
                if(!source.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)||new FileInfo(source).Length!=member.Bytes)
                    throw new IOException(I18n.Diagnostic("A prepared package file has been changed.", "a7df786c885d"));
                File.Move(source,target,false);paths[member.Id]=target;
                await Verify(member,target).ConfigureAwait(false);
                results.Add(new(member.Id,member.Name,member.Bytes,member.Bytes,"staged",member.Sha256,HashVerified:true));
            }
            string parent=directory;
            foreach(string segment in LocalSendProtocol.RelativeName(relativeTarget).Split('/').SkipLast(1))
            {Require();parent=Below(parent,segment);Create(parent);}
            Require();
            _=LocalShareFiles.ValidatePath(working);
            _=LocalShareFiles.ValidateLocalOutputDirectory(Path.GetDirectoryName(destination)!);
            if(File.Exists(destination)||Directory.Exists(destination))throw new IOException("The destination packet folder is now available.");
            Directory.Move(working,destination);published=true;paths.Clear();
            bool indexed;
            try{indexed=register(destination,results,token);}
            catch(Exception error)when(error is not OutOfMemoryException)
            {
                indexed=false;
            }
            if(!indexed)for(int i=0;i<results.Count;i++)results[i]=results[i] with{State="saved-unindexed",JobId=null};
            return new(new(indexed?"received":"saved-unindexed",destination,results.ToArray(),
                indexed?null:"Package saved. Download history could not be updated."),paths);
        }
        catch(Exception error)when(!published&&error is not OutOfMemoryException)
        {
            foreach(var member in fileMembers.Reverse())
            {
                string current=paths[member.Id],prior=original[member.Id];
                if(current==prior)continue;
                try
                {
                    LocalShareFiles.ValidatePath(current);
                    _=LocalShareFiles.ValidateLocalOutputDirectory(Path.GetDirectoryName(prior)!);
                    File.Move(current,prior,false);paths[member.Id]=prior;
                }
                catch(Exception moveError)when(moveError is IOException or UnauthorizedAccessException or FormatException){}
            }
            foreach(string path in made.OrderByDescending(path=>path.Length))
                try{LocalShareFiles.ValidatePath(path);Directory.Delete(path,false);}
                catch(Exception cleanup)when(cleanup is IOException or UnauthorizedAccessException or FormatException){}
            bool recovery=paths.Any(pair=>pair.Value!=original[pair.Key]);
            string problem=error is OperationCanceledException?"Package takeover has been terminated.":
                error is IOException or FormatException?TvLibrary.Title(error.Message,200):"Package takeover failed.";
            return new(new(recovery?"partial":error is OperationCanceledException?"cancelled":"failed",destination,
                fileMembers.Select(member=>new LocalSendFileResult(member.Id,member.Name,member.Bytes,member.Bytes,"staged",member.Sha256)).ToArray(),
                problem,recovery?working:null),paths);
        }
    }
}
