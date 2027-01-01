namespace MultiTunnelDL.Core;

internal sealed partial class NfsShareProtocol
{
    private bool WritableDirectory3(Node node)=>files.Writable&&node.Metadata.Directory&&
        (node.Metadata.Name=="incoming"||files.PackageUploads&&files.VirtualFolder(node.Metadata.Name));

    private XdrWriter Mkdir3(XdrReader reader)
    {
        Node parent=Get(reader);string name=reader.String(1024);var attributes=Attributes(reader);OncRpcServer.End(reader);
        if(!files.PackageUploads||!WritableDirectory3(parent))return Wcc(Result(ReadOnly),parent);
        if(attributes.Size.HasValue||attributes.User.HasValue&&attributes.User!=uid||attributes.Group.HasValue&&attributes.Group!=gid)
            return Wcc(Result(Invalid),parent);
        string path=ChildName(parent,name);
        if(Find(path)!=null)return Wcc(Result(Exists),parent);
        files.CreateFolder(path);var node=Find(path)??throw new NfsStatusException(5);
        return Wcc(Post(Result().Bool(true).Opaque(node.Handle),node),parent);
    }

    private XdrWriter Rmdir3(XdrReader reader)
    {
        Node parent=Get(reader);string path=ChildName(parent,reader.String(1024));OncRpcServer.End(reader);
        if(!files.PackageUploads||!WritableDirectory3(parent)||!files.VirtualFolder(path))return Wcc(Result(ReadOnly),parent);
        var node=Find(path);if(node==null)return Wcc(Result(Missing),parent);
        if(files.Children(path).Length>0||paths.Keys.Any(name=>name.StartsWith(path+"/",StringComparison.OrdinalIgnoreCase)))
            return Wcc(Result(66),parent);
        files.RemoveFolder(path);paths.Remove(path);handles.Remove(Convert.ToHexString(node.Handle));return Wcc(Result(),parent);
    }

    private async Task RenamePackageNodes(string old,string target,CancellationToken token)
    {
        if(states4.Values.Any(state=>WebDavLocks.AtOrBelow(old,state.Node.Metadata.Name)))
            throw new NfsStatusException(10046);
        var publication=await files.PublishPackage(old,target,token).ConfigureAwait(false);
        if(publication.Result.State is not ("received" or "saved-unindexed"))throw new NfsStatusException(Permission);
        foreach(var pair in publication.Renamed)
        {
            if(!paths.Remove(pair.Key,out var node))continue;
            foreach(string alias in paths.Where(item=>ReferenceEquals(item.Value,node)&&WebDavLocks.AtOrBelow(old,item.Key))
                .Select(item=>item.Key).ToArray())paths.Remove(alias);
            node.Upload?.Dispose();node.Upload=null;node.Entry=pair.Value;Change4(node);
            paths[pair.Value.Name]=node;
        }
    }

    private void RemovePackageNode(string path,Node node)
    {
        files.RemovePackageFile(path);
        foreach(string alias in paths.Where(item=>ReferenceEquals(item.Value,node)).Select(item=>item.Key).ToArray())
            paths.Remove(alias);
        node.Upload?.Dispose();node.Upload=null;handles.Remove(Convert.ToHexString(node.Handle));
    }
}
