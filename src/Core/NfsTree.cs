namespace MultiTunnelDL.Core;

internal sealed partial class Nfs3
{
    public async Task<NfsAttributes> InspectTreePath(string path,CancellationToken token)=>
        (await Resolve(path,token).ConfigureAwait(false)).Attributes;

    public async Task EnsureNewTreeTarget(string path,CancellationToken token)
    {
        path=SmbClient.PathName(path);
        if(path=="")throw new FormatException(I18n.Diagnostic("Select a new NFS subfolder.", "7b5071f450de"));
        var parent=await Resolve(WebDavProtocol.Parent(path),token).ConfigureAwait(false);
        if(!parent.Attributes.Directory)throw new IOException(I18n.Diagnostic("NFS target is not a folder.", "23e8146bd083"));
        try{_=await Lookup(parent.Handle,path.Split('/')[^1],token).ConfigureAwait(false);}
        catch(NfsStatusException error)when(error.Status==2){return;}
        throw new IOException(I18n.Diagnostic("The NCCR target is already in place.", "6ba6e56f0800"));
    }

    public async Task CreateTreeDirectory(string path,CancellationToken token)
    {
        await EnsureNewTreeTarget(path,token).ConfigureAwait(false);
        var parent=await Resolve(WebDavProtocol.Parent(path),token).ConfigureAwait(false);
        var args=File(parent.Handle).String(path.Split('/')[^1])
            .Bool(true).UInt(0x1c0).Bool(false).Bool(false).Bool(false).UInt(0).UInt(0);
        var reply=await Call(9,args,token).ConfigureAwait(false);Check(reply);
        if(reply.Bool())_=Handle(reply);
        _=Post(reply);Wcc(reply);
        var created=await Resolve(path,token).ConfigureAwait(false);
        if(!created.Attributes.Directory)throw new IOException(I18n.Diagnostic("NFS did not confirm the new folder.", "d2f6b53ba2aa"));
    }

    public async Task PublishTree(string staging,string target,CancellationToken token)
    {
        staging=SmbClient.PathName(staging);target=SmbClient.PathName(target);
        if(WebDavProtocol.Parent(staging)!=WebDavProtocol.Parent(target)||staging==target)
            throw new FormatException(I18n.Diagnostic("Publish NFS folders only within the same target directory.", "25d861e4eaf5"));
        var before=await Resolve(staging,token).ConfigureAwait(false);
        if(!before.Attributes.Directory)throw new IOException(I18n.Diagnostic("The NFS interface is not available.", "85e4aaa96fd3"));
        await EnsureNewTreeTarget(target,token).ConfigureAwait(false);
        var parent=await Resolve(WebDavProtocol.Parent(target),token).ConfigureAwait(false);
        var reply=await rpc.Call(Program,Version,14,File(parent.Handle).String(staging.Split('/')[^1])
            .Opaque(parent.Handle).String(target.Split('/')[^1]),token,TimeSpan.FromHours(4)).ConfigureAwait(false);
        Check(reply);Wcc(reply);Wcc(reply);
        var after=await Resolve(target,token).ConfigureAwait(false);
        if(!after.Attributes.Directory||after.Attributes.FileId!=before.Attributes.FileId||!after.Handle.AsSpan().SequenceEqual(before.Handle))
            throw new IOException(I18n.Diagnostic("The publication of the NCCR could not be clearly assigned.", "b01980773692"));
    }
}

internal sealed partial class Nfs4
{
    public async Task<NfsAttributes> InspectTreePath(string path,CancellationToken token)=>
        (await Resolve(path,token).ConfigureAwait(false)).Attributes;

    public async Task EnsureNewTreeTarget(string path,CancellationToken token)
    {
        path=SmbClient.PathName(path);
        if(path=="")throw new FormatException(I18n.Diagnostic("Select a new NFSv4 subfolder.", "157d3ecd0388"));
        var parent=await Resolve(WebDavProtocol.Parent(path),token).ConfigureAwait(false);
        if(!parent.Attributes.Directory)throw new IOException(I18n.Diagnostic("NFSv4 target is not a folder.", "733e6e9483ca"));
        try{_=await Lookup(parent.Handle,path.Split('/')[^1],token).ConfigureAwait(false);}
        catch(NfsStatusException error)when(error.Status==2){return;}
        throw new IOException(I18n.Diagnostic("The NFSv4 target is already in place.", "de203da7ecba"));
    }

    public async Task CreateTreeDirectory(string path,CancellationToken token)
    {
        await EnsureNewTreeTarget(path,token).ConfigureAwait(false);
        var parent=await Resolve(WebDavProtocol.Parent(path),token).ConfigureAwait(false);
        // NF4DIR has no additional union payload; mode is attribute 33.
        var args=new XdrWriter().UInt(2).String(path.Split('/')[^1]).Raw(Bitmap([0,1U<<1]).Bytes())
            .Opaque(new XdrWriter().UInt(0x1c0).Bytes());
        var reply=await Compound(token,File(parent.Handle),new Operation(6,args)).ConfigureAwait(false);
        Expect(reply,PutFile);Expect(reply,6);ChangeInfo(reply);_=ReadBitmap(reply);
        var created=await Resolve(path,token).ConfigureAwait(false);
        if(!created.Attributes.Directory)throw new IOException(I18n.Diagnostic("NFSv4 did not confirm the new folder.", "552e8a3ef465"));
    }

    public async Task PublishTree(string staging,string target,CancellationToken token)
    {
        staging=SmbClient.PathName(staging);target=SmbClient.PathName(target);
        if(WebDavProtocol.Parent(staging)!=WebDavProtocol.Parent(target)||staging==target)
            throw new FormatException(I18n.Diagnostic("Publish NFSv4 folders only within the same destination directory.", "9af990771a19"));
        var before=await Resolve(staging,token).ConfigureAwait(false);
        if(!before.Attributes.Directory)throw new IOException(I18n.Diagnostic("The NFSv4 intermediate folder is not available.", "1ef97fb97f59"));
        await EnsureNewTreeTarget(target,token).ConfigureAwait(false);
        var parent=await Resolve(WebDavProtocol.Parent(target),token).ConfigureAwait(false);
        var reply=await CompoundRawCore(token,minor>=1,TimeSpan.FromHours(4),File(parent.Handle),new(SaveFile),File(parent.Handle),
            new(29,new XdrWriter().String(staging.Split('/')[^1]).String(target.Split('/')[^1]))).ConfigureAwait(false);
        Expect(reply,PutFile);Expect(reply,SaveFile);Expect(reply,PutFile);Expect(reply,29);ChangeInfo(reply);ChangeInfo(reply);
        var after=await Resolve(target,token).ConfigureAwait(false);
        if(!after.Attributes.Directory||after.Attributes.FileId!=before.Attributes.FileId||!after.Handle.AsSpan().SequenceEqual(before.Handle))
            throw new IOException(I18n.Diagnostic("NFSv4 publication could not be clearly assigned.", "e5530fc959ed"));
    }
}
