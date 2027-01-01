using System.Xml;

namespace MultiTunnelDL.Core;

public sealed record WebDavEditRequest(string Profile,string Operation,string Path,string? Destination=null,bool Overwrite=false,bool Deep=true,
    string? LockId=null,int TimeoutSeconds=120,string? PropertyNamespace=null,string? PropertyName=null,string? PropertyValue=null,
    string? Revision=null,bool Confirm=false);
public sealed record WebDavEditReview(string Revision,string Profile,string Peer,string Operation,string Path,string? Destination,bool Overwrite,
    bool Deep,int Resources,int ExistingDestinationResources,string? ETag,string? DestinationETag,string? LockId,int TimeoutSeconds,
    string? PropertyNamespace=null,string? PropertyName=null,string? PropertyValue=null);
public sealed record WebDavRemoteLock(string Id,string Profile,string Path,bool Deep,DateTimeOffset Until);
public sealed record WebDavEditResult(string Operation,string Path,string? Destination,int Status,WebDavRemoteLock? Lock=null);
internal sealed record WebDavClientLease(WebDavRemoteLock View,string Token);

public sealed partial class Engine
{
    private sealed record RemoteLockEntry(string Root,WebDavProfile Service,WebDavClientLease Lease);
    private sealed record WebDavEditDraft(WebDavEditReview View,string Root,WebDavProfile Service,LocalLink Link,System.Net.IPAddress Peer,
        WebDavClientLease? Selected,WebDavClientLease[] Locks);
    private readonly SemaphoreSlim webDavEdits=new(1,1);
    private readonly Dictionary<string,RemoteLockEntry> webDavRemoteLocks=[];
    private void PurgeWebDavLocks()
    {
        foreach(string id in webDavRemoteLocks.Where(pair=>pair.Value.Root!=Storage.Root||pair.Value.Lease.View.Until<=DateTimeOffset.UtcNow||
            !state.WebDavProfiles.Contains(pair.Value.Service)).Select(pair=>pair.Key).ToArray())webDavRemoteLocks.Remove(id);
    }
    public WebDavRemoteLock[] WebDavRemoteLocks()
    {
        TvLibrary.Require();
        lock(gate){PurgeWebDavLocks();return webDavRemoteLocks.Values.Select(value=>value.Lease.View).ToArray();}
    }
    private static async Task<WebDavEntry?> FindWebDavEditResource(WebDavClient client,string path,CancellationToken token)
    {
        string name=WebDavProtocol.PathName(path),parent=WebDavProtocol.Href(WebDavProtocol.Parent(name),true);
        var children=await client.List(parent,token).ConfigureAwait(false);
        return children.SingleOrDefault(item=>WebDavProtocol.PathName(item.Path)==name);
    }
    private static async Task<WebDavEntry[]> WebDavEditTree(WebDavClient client,WebDavEntry? start,bool deep,CancellationToken token)
    {
        if(start==null)return [];
        var found=new Dictionary<string,WebDavEntry>(StringComparer.Ordinal){{start.Path,start}};
        if(deep&&start.Directory)
        {
            var pending=new Stack<WebDavEntry>();pending.Push(start);
            while(pending.TryPop(out var folder))
            {
                foreach(var child in await client.List(folder.Path,token).ConfigureAwait(false))
                {
                    if(found.Count>=1024||!found.TryAdd(child.Path,child))throw new IOException(I18n.Diagnostic("WebDAV folder tree is too large or contains duplicate resources.", "749d6b4a949e"));
                    if(child.Directory)pending.Push(child);
                }
            }
        }
        return found.Values.OrderBy(item=>item.Path,StringComparer.Ordinal).ToArray();
    }
    private async Task<WebDavEditDraft> ReviewWebDavEditCore(WebDavEditRequest request,CancellationToken token)
    {
        TvLibrary.Require();
        if(offlineFixture||!request.Confirm||request.Operation is not ("create-folder" or "move" or "copy" or "delete" or "lock" or "unlock" or "refresh-lock" or
            "set-property" or "remove-property"))throw new FormatException(I18n.Diagnostic("Confirm the WebDAV file operation and metadata retrieval.", "c5c3902bf9c9"));
        RequireNetworkAction("https","fetch");RequireNetworkAction("https","offer");
        if(request.TimeoutSeconds is <30 or >600)throw new FormatException(I18n.Diagnostic("Select WebDAV lock time between 30 and 600 seconds.", "09062b8299f1"));
        string root=Storage.Root;var service=WebDavService(request.Profile);
        var link=LocalLink.Select(service.Adapter,service.AdapterId);var peer=link.Peer(service.Peer);
        string path=WebDavClient.Resource(service,request.Path),name=WebDavProtocol.PathName(path),baseName=WebDavProtocol.PathName(service.Root);
        if(name==baseName||name.Length==0)throw new FormatException(I18n.Diagnostic("Select a resource within the WebDAV root folder.", "df2add64cb88"));
        bool copying=request.Operation is "copy" or "move";
        bool patch=request.Operation is "set-property" or "remove-property";
        if(copying!=(request.Destination!=null)||!copying&&request.Overwrite)throw new FormatException(I18n.Diagnostic("Check WebDAV destination and overwrite option.", "a5f1f3ca61a8"));
        string? destination=copying?WebDavClient.Resource(service,request.Destination!):null;
        if(destination!=null)
        {
            string target=WebDavProtocol.PathName(destination);
            if(target==baseName||WebDavLocks.AtOrBelow(name,target)||WebDavLocks.AtOrBelow(target,name))
                throw new FormatException(I18n.Diagnostic("The source and destination of the WebDAV transfer must not overlap.", "d666eceb5c18"));
        }
        if(patch)
        {
            if(request.PropertyNamespace is not {Length:>0 and <=256} space||space=="DAV:"||!Uri.TryCreate(space,UriKind.Absolute,out _)||
                request.PropertyName is not {Length:>0 and <=96} property||request.PropertyValue?.Length>4096||
                request.Operation=="set-property"&&request.PropertyValue==null||request.Operation=="remove-property"&&request.PropertyValue!=null)
                throw new FormatException(I18n.Diagnostic("Specify custom WebDAV property name and value.", "53a9c6467302"));
            XmlConvert.VerifyNCName(property);
        }
        else if(request.PropertyNamespace!=null||request.PropertyName!=null||request.PropertyValue!=null)
            throw new FormatException(I18n.Diagnostic("Specify WebDAV properties only for property changes.", "8e27121b011f"));
        WebDavClientLease? selected=null;WebDavClientLease[] leases;
        lock(gate)
        {
            PurgeWebDavLocks();
            if(request.Operation is "unlock" or "refresh-lock")
            {
                if(request.LockId==null||!webDavRemoteLocks.TryGetValue(request.LockId,out var held)||held.Root!=root||held.Service!=service||
                    WebDavProtocol.PathName(held.Lease.View.Path)!=name)throw new FormatException(I18n.Diagnostic("Select the stored WebDAV lock of this resource.", "2f9bf97e7837"));
                selected=held.Lease;
            }
            else if(request.LockId!=null)throw new FormatException(I18n.Diagnostic("Provide lock ID only for updating or unlocking a lock.", "2d9a2f35bf30"));
            leases=webDavRemoteLocks.Values.Where(value=>value.Root==root&&value.Service==service&&
                (WebDavLocks.AtOrBelow(WebDavProtocol.PathName(value.Lease.View.Path),name)||WebDavLocks.AtOrBelow(name,WebDavProtocol.PathName(value.Lease.View.Path))||
                 destination!=null&&(WebDavLocks.AtOrBelow(WebDavProtocol.PathName(value.Lease.View.Path),WebDavProtocol.PathName(destination))||
                    WebDavLocks.AtOrBelow(WebDavProtocol.PathName(destination),WebDavProtocol.PathName(value.Lease.View.Path)))))
                .Select(value=>value.Lease).ToArray();
        }
        using var duration=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);duration.CancelAfter(TimeSpan.FromSeconds(90));
        bool Allowed()=>WebDavAllowed(root,service,"fetch")&&WebDavAllowed(root,service,"offer");
        using var client=new WebDavClient(service,link,peer,Allowed);
        WebDavEntry? source=selected!=null?null:await FindWebDavEditResource(client,path,duration.Token).ConfigureAwait(false);
        if(selected==null&&(request.Operation=="create-folder"?source!=null:source==null))
            throw new IOException(request.Operation=="create-folder"?I18n.Diagnostic("The WebDAV destination folder already exists.", "cc300710d672"):I18n.Diagnostic("The WebDAV resource is no longer available.", "5e33001523d2"));
        if(source!=null)path=source.Path;
        WebDavEntry? targetEntry=destination==null?null:await FindWebDavEditResource(client,destination,duration.Token).ConfigureAwait(false);
        if(targetEntry!=null&&!request.Overwrite)throw new IOException(I18n.Diagnostic("The WebDAV target resource already exists.", "70fd219bb659"));
        bool deep=request.Operation is "move" or "delete"||request.Deep;
        var sourceTree=await WebDavEditTree(client,source,deep&&(copying||request.Operation=="delete"),duration.Token).ConfigureAwait(false);
        var targetTree=await WebDavEditTree(client,targetEntry,true,duration.Token).ConfigureAwait(false);
        string revision=BroadcastRevision(new{Root=root,Service=service.View,Link=link.View,request.Operation,Path=path,Destination=destination,request.Overwrite,
            Deep=deep,Source=sourceTree,Target=targetTree,Lock=selected?.View,Locks=leases.Select(value=>value.View).OrderBy(value=>value.Id).ToArray(),
            request.TimeoutSeconds,request.PropertyNamespace,request.PropertyName,request.PropertyValue});
        return new(new(revision,service.Id,peer.ToString(),request.Operation,path,destination,request.Overwrite,deep,sourceTree.Length,targetTree.Length,
            source?.ETag,targetEntry?.ETag,request.LockId,request.TimeoutSeconds,request.PropertyNamespace,request.PropertyName,request.PropertyValue),
            root,service,link,peer,selected,leases);
    }
    public async Task<WebDavEditReview> PreviewWebDavEdit(WebDavEditRequest request,CancellationToken token)
        =>(await ReviewWebDavEditCore(request,token).ConfigureAwait(false)).View;
    public async Task<WebDavEditResult> ExecuteWebDavEdit(WebDavEditRequest request,CancellationToken token)
    {
        await webDavEdits.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var draft=await ReviewWebDavEditCore(request,token).ConfigureAwait(false);
            if(!request.Confirm||request.Revision!=draft.View.Revision)throw new FormatException(I18n.Diagnostic("Re-check and confirm WebDAV file operation.", "27384e8dd36c"));
            using var owner=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
            bool Allowed()=>WebDavAllowed(draft.Root,draft.Service,"fetch")&&WebDavAllowed(draft.Root,draft.Service,"offer");
            using var client=new WebDavClient(draft.Service,draft.Link,draft.Peer,Allowed);
            var result=await client.Edit(draft.View,draft.Selected,draft.Locks,owner.Token).ConfigureAwait(false);
            WebDavRemoteLock? lease=null;
            lock(gate)
            {
                PurgeWebDavLocks();
                if(result.Lease!=null)
                {
                    lease=result.Lease.View;
                    if(Allowed())webDavRemoteLocks[lease.Id]=new(draft.Root,draft.Service,result.Lease);
                }
                else if(draft.Selected!=null)webDavRemoteLocks.Remove(draft.Selected.View.Id);
                if(request.Operation is "delete" or "move")
                    foreach(string id in webDavRemoteLocks.Where(pair=>pair.Value.Service==draft.Service&&pair.Value.Root==draft.Root&&
                        WebDavLocks.AtOrBelow(WebDavProtocol.PathName(draft.View.Path),WebDavProtocol.PathName(pair.Value.Lease.View.Path))).Select(pair=>pair.Key).ToArray())
                        webDavRemoteLocks.Remove(id);
            }
            return new(draft.View.Operation,draft.View.Path,draft.View.Destination,result.Status,lease);
        }
        finally{webDavEdits.Release();}
    }
}
