using System.Security.Cryptography;
using System.Text.Json;

namespace MultiTunnelDL.Core;

internal sealed partial class WebDavWorkspace
{
    private sealed record WorkspaceFolder(WebDavStagedTree View,StagedFolderMember[] Members);

    private WorkspaceFolder? FolderDraft(string name)
    {
        if(!folders.Any(path=>path==name)||!Inside(name)||StagedFolderPublisher.PackageRoot(name)!=null)return null;
        var tree=Tree(name).OrderBy(path=>path,StringComparer.Ordinal).ToArray();
        if(tree.Length>1024||tree.Any(path=>!Mutable(path)||StagedFolderPublisher.PackageRoot(path)!=null))return null;
        var members=tree.Select(path=>
        {
            string relative=path==name?"":path[(name.Length+1)..];
            if(folders.Contains(path))return new StagedFolderMember(path,relative,true,null,0,null);
            var stage=stages[path];return new StagedFolderMember(stage.Id,relative,false,stage.File,stage.Bytes,stage.Hash);
        }).ToArray();
        var files=members.Select(member=>new StagedFolderFile(member.Name,member.Directory,member.Bytes,member.Sha256)).ToArray();
        var evidence=members.Select(member=>new{member.Id,member.Name,member.Directory,member.Bytes,member.Sha256});
        string revision=Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new{name,Members=evidence},Storage.Json)));
        bool locked=!locks.Allows(name,true,new HashSet<string>());
        string local=Path.Combine(directory,name["incoming/".Length..].Replace('/',Path.DirectorySeparatorChar));
        return new(new(name,revision,files.Sum(file=>file.Bytes),files,local,locked),members);
    }

    internal WebDavStagedTree[] StagedTrees()
    {
        lock(gate)return folders.OrderBy(name=>name,StringComparer.Ordinal).Select(FolderDraft).OfType<WorkspaceFolder>()
            .Select(item=>item.View).ToArray();
    }

    internal async Task<StagedFolderResult> PublishTree(WebDavPublishTree request,Func<string,List<LocalSendFileResult>,CancellationToken,bool> register,
        CancellationToken token)
    {
        Require(token);WorkspaceFolder draft;
        lock(gate)draft=FolderDraft(request.Name)??throw new FormatException(I18n.Diagnostic("A fully prepared WebDAV folder is not available.", "a8f888fd9e05"));
        if(!request.Confirm||draft.View.Revision!=request.Revision||draft.View.Locked)
            throw new FormatException(I18n.Diagnostic("Confirm the exact unlocked WebDAV folder for takeover.", "cff65facfc4f"));
        string relative=request.Name["incoming/".Length..];
        var publication=await StagedFolderPublisher.Publish(directory,relative,draft.Members,()=>allowed()&&
            locks.Allows(request.Name,true,new HashSet<string>()),register,token).ConfigureAwait(false);
        lock(gate)
        {
            if(publication.Result.State is "received" or "saved-unindexed")
            {
                foreach(var member in draft.Members)
                {
                    string name=member.Name==""?request.Name:request.Name+"/"+member.Name;
                    if(member.Directory)
                    {
                        folders.Remove(name);continue;
                    }
                    var stage=stages[name];
                    stages.Remove(name);owned.Remove(stage.File);
                    string saved=Path.Combine(publication.Result.Target,member.Name.Replace('/',Path.DirectorySeparatorChar));
                    entries[name]=stage.Entry with{File=saved};
                }
                locks.RemoveTree(request.Name);
            }
            else
            {
                foreach(var member in draft.Members.Where(item=>!item.Directory))
                {
                    string name=request.Name+"/"+member.Name;var stage=stages[name];
                    if(publication.RemainingPaths.TryGetValue(stage.Id,out var path)&&path!=stage.File)
                    {
                        owned.Remove(stage.File);owned[path]=stage.Bytes;
                        stage=stage with{File=path,RetainOnDispose=true};stages[name]=stage;entries[name]=stage.Entry;
                    }
                }
            }
        }
        return publication.Result;
    }
}
