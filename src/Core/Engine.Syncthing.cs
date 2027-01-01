using System.Text;

namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    private sealed record SyncthingDraft(SyncthingReview View,WebDavServerDraft Source,byte[] PeerId,WebDavLocalEntry[] Entries,
        string? CheckpointId=null,SyncthingKnownFile[]? Checkpoint=null,SyncthingLinkRoute[]? Alternatives=null);
    private readonly SemaphoreSlim syncthingActions=new(1,1);
    private readonly Dictionary<string,SyncthingSession> syncthingSessions=new(StringComparer.Ordinal);
    private readonly Dictionary<(string Folder,string Path),SyncthingSharedFolder> syncthingSharedFolders=new();
    private string? syncthingSelected;
    private SyncthingStatus syncthingLast=new();
    private static SyncthingDevice SyncthingDeviceView(SyncthingIdentity identity)
    {
        using var certificate=identity.Open();byte[] hash=SyncthingBep.Hash(certificate);
        return new(SyncthingDeviceId.Format(hash),Convert.ToHexStringLower(hash));
    }
    public SyncthingDevice? OwnSyncthingDevice()
    {TvLibrary.Require();lock(gate)return state.SyncthingIdentity==null?null:SyncthingDeviceView(state.SyncthingIdentity);}
    public static SyncthingDevice? SavedSyncthingDevice()
    {TvLibrary.Require();var identity=Storage.Read().SyncthingIdentity;return identity==null?null:SyncthingDeviceView(identity);}
    public SyncthingDevice PrepareSyncthingIdentity(SyncthingIdentityRequest request)
    {
        TvLibrary.Require();if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm your own syncthing device identity.", "7eb57e6bfbaf"));
        lock(gate)
        {
            if(state.SyncthingIdentity==null)
            {
                state.SyncthingIdentity=SyncthingIdentity.Create();
                try{Storage.Save(state);}catch{state.SyncthingIdentity=null;throw;}
            }
            return SyncthingDeviceView(state.SyncthingIdentity);
        }
    }
    private static SyncthingDraft ReviewSyncthing(State state,SyncthingRequest request)
    {
        if(!request.Listen&&request.Port==0)throw new FormatException(I18n.Diagnostic("Specify the syncthing counterpart port.", "1029fc576759"));
        string? sync=string.IsNullOrWhiteSpace(request.SyncDirectory)?null:SyncthingContinuous.Root(request.SyncDirectory);
        if(sync!=null&&((request.Items?.Length??0)+(request.Paths?.Length??0)+(request.Folders?.Length??0)>0||
            !string.IsNullOrWhiteSpace(request.ReceiveDirectory)))
            throw new FormatException(I18n.Diagnostic("Select exactly one common folder for automatic synchronization.", "160cad27cd6b"));
        if(sync==null&&request.PropagateDeletes)throw new FormatException(I18n.Diagnostic("Delete matching is only available during folder synchronization.", "7059cb25a487"));
        var versioning=SyncthingVersionArchive.Normalize(request.Versioning);
        if(sync==null&&versioning.Mode!="off")throw new FormatException(I18n.Diagnostic("File versioning requires a common synchronization folder.", "9bbf21c1bcb8"));
        if(request.Mode is not ("send-receive" or "send-only" or "receive-only")||sync==null&&request.Mode!="send-receive")
            throw new FormatException(I18n.Diagnostic("Select a synchronization mode for the common folder.", "91ca8780a427"));
        if(request.SharePartial&&(sync==null||request.Mode!="send-receive"))throw new FormatException(I18n.Diagnostic("Tested subblocks can only be offered in the expressly released bidirectional synchronization folder.", "c9b0a73f02e3"));
        if(request.Announce&&!request.Listen)throw new FormatException(I18n.Diagnostic("Syncthing visibility is only available in reception mode.", "4d8d6a61d196"));
        bool reconnect=request.Reconnect??(sync!=null||(request.Alternatives?.Length??0)>0);
        if((request.Alternatives?.Length??0)>5||request.Alternatives is {Length:>0}&&(!reconnect||request.Listen))
            throw new FormatException(I18n.Diagnostic("Select up to five replacement routes for an outbound syncthing connection with reconnection.", "2ba77f45d3e7"));
        var source=ReviewWebDavServer(state,new(request.Adapter,request.Peer,request.Items,request.Paths,request.Folders,
            sync??request.ReceiveDirectory,request.Port,request.Minutes,request.MaximumBytes,request.AdapterId));
        var alternatives=new List<SyncthingLinkRoute>();
        var routeKeys=new HashSet<(string AdapterId,string Address,string Peer,int Port)>
        {(source.Link.View.Id,source.Link.View.Address,source.Peer.ToString(),request.Port)};
        foreach(var route in request.Alternatives??[])
        {
            if(route.Port is <1 or >65535)throw new FormatException(I18n.Diagnostic("Select a valid Syncthing replacement port.", "760b3aaec619"));
            var link=LocalLink.Select(route.Adapter,route.AdapterId);var address=link.Peer(route.Peer);
            if(!routeKeys.Add((link.View.Id,link.View.Address,address.ToString(),route.Port)))
                throw new FormatException(I18n.Diagnostic("Double syncthing replacement route.", "0fca029e26e0"));
            alternatives.Add(new(link,address,route.Port));
        }
        SyncthingRoute[] routes=[new(source.Link.View.Address,source.Peer.ToString(),request.Port,source.Link.View.Id),
            ..alternatives.Select(route=>route.View)];
        if(state.SyncthingIdentity==null)throw new IOException(I18n.Diagnostic("Create your own syncthing device ID first and enter it on the opposite site.", "6270006ea6b0"));
        byte[] remote=SyncthingDeviceId.Parse(request.DeviceId);
        string device=SyncthingDeviceId.Format(remote),own=SyncthingDeviceView(state.SyncthingIdentity).DeviceId;
        if(device==own)throw new FormatException(I18n.Diagnostic("Own syncthing device ID is not an opposite.", "ebf125783928"));
        string folder=SyncthingBep.Folder(request.Folder),name=AirDropProtocol.DisplayName(request.Name,80),
            label=AirDropProtocol.DisplayName(request.Label,80);
        var ignores=sync==null?null:SyncthingIgnore.Load(sync);
        var entries=sync==null?source.Entries.Where(item=>item.Name.Length>0&&!(source.Directory!=null&&item.Name=="incoming")).ToArray():
            SyncthingContinuous.Entries(sync,ignores);
        if(ignores!=null&&!ignores.Current())throw new IOException(I18n.Diagnostic("Syncthing exclusion rules were changed during the preview.", "681a16aa5a86"));
        if(entries.Any(item=>item.Bytes>549755813888L)||entries.Where(item=>!item.Directory)
            .Sum(item=>Math.Max(1,(item.Bytes+SyncthingBep.FileBlockSize(item.Bytes)-1)/SyncthingBep.FileBlockSize(item.Bytes)))>262144||
            entries.Select(item=>item.Name.Normalize(NormalizationForm.FormC)).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=entries.Length)
            throw new FormatException(I18n.Diagnostic("Syncthing file selection contains too many blocks or duplicate file names.", "b3e3afdf0834"));
        string? checkpointId=sync==null?null:BroadcastRevision(new{Own=own,Device=device,Folder=folder,Directory=sync.ToUpperInvariant()});
        var checkpoint=state.SyncthingFolders.FirstOrDefault(item=>item.Id==checkpointId);
        SyncthingFolderCheckpoint[] group=sync==null?[]:state.SyncthingFolders.Where(item=>item.Folder==folder&&
            string.Equals(item.Directory,sync,StringComparison.OrdinalIgnoreCase)).ToArray();
        var checkpointFiles=sync==null?null:SyncthingSharedFolder.Merge(group);
        if(sync!=null&&checkpoint==null&&state.SyncthingFolders.Count>=32)
            throw new IOException(I18n.Diagnostic("32 Syncthing folders have already been set up.", "a3b76ae2347f"));
        string revision=BroadcastRevision(new{Source=source.View.Revision,Own=own,Device=device,Folder=folder,Name=name,Label=label,request.Listen,
            SyncDirectory=sync,request.PropagateDeletes,Entries=sync==null?null:entries,
            Checkpoints=group.Select(item=>new{item.Id,item.Updated}).OrderBy(item=>item.Id).ToArray(),Ignore=ignores?.Revision,
            Reconnect=reconnect,request.Announce,request.ResumePartial,request.SharePartial,Versioning=versioning,request.Mode,Routes=routes,
            AlternativeAdapters=alternatives.Select(route=>route.Link.View).ToArray()});
        return new(new(revision,source.View.Adapter,source.View.AdapterId,source.View.Peer,device,folder,name,label,entries.Select(item=>item.View).ToArray(),
            source.View.Receive,request.Port,request.Listen,request.Minutes,request.MaximumBytes,sync,request.PropagateDeletes,ignores?.Revision,ignores?.Count??0,
            reconnect,request.Announce,request.ResumePartial,versioning,request.Mode,routes,request.SharePartial),source,remote,entries,
            checkpointId,checkpointFiles,alternatives.ToArray());
    }
    public static SyncthingReview SavedSyncthingReview(SyncthingRequest request)=>ReviewSyncthing(Storage.Read(),request).View;
    public SyncthingReview PreviewSyncthing(SyncthingRequest request){lock(gate)return ReviewSyncthing(state,request).View;}
    public SyncthingStatus SyncthingCurrent(string? id=null)
    {
        TvLibrary.Require();SyncthingSession? session;SyncthingStatus last;
        lock(gate){session=syncthingSessions.GetValueOrDefault(id??syncthingSelected??"");last=syncthingLast;}
        return session?.View()??(id==null?last:new SyncthingStatus());
    }
    public SyncthingStatus[] SyncthingSessions()
    {
        TvLibrary.Require();SyncthingSession[] sessions;lock(gate)sessions=syncthingSessions.Values.ToArray();
        return sessions.Select(session=>session.View()).ToArray();
    }
    public SyncthingFile[] SyncthingFiles(string? id=null)
    {
        TvLibrary.Require();SyncthingSession? session;lock(gate)session=syncthingSessions.GetValueOrDefault(id??syncthingSelected??"");
        return session?.Files()??[];
    }
    public SyncthingReceipt[] SyncthingHistory(){TvLibrary.Require();lock(gate)return state.SyncthingHistory.OrderByDescending(item=>item.Finished).ToArray();}
    public static SyncthingReceipt[] SavedSyncthingHistory(){TvLibrary.Require();return Storage.Read().SyncthingHistory.OrderByDescending(item=>item.Finished).ToArray();}
    public SyncthingFolderView[] SyncthingFolderViews(){TvLibrary.Require();lock(gate)return FolderViews(state);}
    public static SyncthingFolderView[] SavedSyncthingFolderViews(){TvLibrary.Require();return FolderViews(Storage.Read());}
    private static SyncthingFolderView[] FolderViews(State state)=>state.SyncthingFolders.OrderByDescending(item=>item.Updated)
        .Select(item=>new SyncthingFolderView(item.Id,item.Directory,item.Folder,item.DeviceId,item.Files.Length,item.Updated,
            item.Adapter,item.AdapterId,item.Peer,item.Port,item.Listen,item.PropagateDeletes,item.Reconnect,item.Announce,item.ResumePartial,
            item.Versioning,item.Mode,item.Alternatives,item.SharePartial)).ToArray();
    private static (string Folder,string Path) SharedKey(SyncthingReview view)=>
        (view.Folder,Path.TrimEndingDirectorySeparator(view.SyncDirectory!).ToUpperInvariant());
    private static bool Overlaps(string? left,string? right)
    {
        if(left==null||right==null)return false;
        string first=Path.TrimEndingDirectorySeparator(left),second=Path.TrimEndingDirectorySeparator(right);
        return first.Equals(second,StringComparison.OrdinalIgnoreCase)||
            first.StartsWith(second+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)||
            second.StartsWith(first+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
    }
    private void CheckSyncthingConcurrent(SyncthingDraft draft,SyncthingSession[] active)
    {
        if(active.Length>=8)throw new IOException(I18n.Diagnostic("There are already eight syncthing connections active.", "128ffac4f659"));
        foreach(var session in active)
        {
            var previous=session.Review;var next=draft.View;
            if(previous.DeviceId==next.DeviceId&&previous.Folder==next.Folder)
                throw new IOException(I18n.Diagnostic("This syncthing device is already connected to the folder.", "9baf2e4fd449"));
            if(previous.Listen&&next.Listen&&next.Port>0&&previous.Adapter==next.Adapter&&session.View().Port==next.Port)
                throw new IOException(I18n.Diagnostic("Select another local reception port for this counterpart.", "294e83bb3b52"));
            bool shared=previous.SyncDirectory!=null&&next.SyncDirectory!=null&&SharedKey(previous)==SharedKey(next);
            if(shared&&previous.PropagateDeletes!=next.PropagateDeletes)
                throw new IOException(I18n.Diagnostic("All devices of the same common folder need the same delete matching setting.", "bc131fec1a28"));
            if(shared&&SyncthingVersionArchive.Normalize(previous.Versioning)!=SyncthingVersionArchive.Normalize(next.Versioning))
                throw new IOException(I18n.Diagnostic("All devices of the same common folder require the same file versioning.", "b55fc9fd375e"));
            if(shared&&previous.Mode!=next.Mode)
                throw new IOException(I18n.Diagnostic("All devices of the same common folder need the same synchronization mode.", "2eefc3b8b554"));
            if(!shared&&Overlaps(session.ReceiveRoot,draft.Source.Directory))
                throw new IOException(I18n.Diagnostic("Overlapping receiving folders require a common folder ID and the same synchronization mode.", "114bdca3a264"));
        }
    }
    private void RemoveUnusedSyncthingFolders()
    {
        var used=syncthingSessions.Values.Where(session=>session.Review.SyncDirectory!=null).Select(session=>SharedKey(session.Review)).ToHashSet();
        foreach(var key in syncthingSharedFolders.Keys.Where(key=>!used.Contains(key)).ToArray())
            syncthingSharedFolders.Remove(key);
    }
    public async Task<SyncthingStatus> StartSyncthing(SyncthingRequest request,CancellationToken token)
    {
        if(offlineFixture)throw new IOException(I18n.Diagnostic("Syncthing-BEP is off in offline mode.", "c48349f84939"));
        await syncthingActions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            SyncthingDraft draft;SyncthingSession[] previous;SyncthingIdentity identity;SyncthingSharedFolder? shared=null;
            lock(gate)
            {
                draft=ReviewSyncthing(state,request);
                if(!request.Confirm||request.Revision!=draft.View.Revision)throw new FormatException(I18n.Diagnostic("Confirm Syncthing folder release.", "781341099f22"));
                CheckSyncthingConcurrent(draft,syncthingSessions.Values.Where(session=>session.Active).ToArray());
                identity=state.SyncthingIdentity!;
                previous=syncthingSessions.Values.Where(session=>!session.Active).ToArray();
                foreach(var oldSession in previous)syncthingSessions.Remove(oldSession.Id);
            }
            foreach(var oldSession in previous)await oldSession.DisposeAsync().ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            lock(gate)
            {
                RemoveUnusedSyncthingFolders();
                if(previous.Length>0)
                {
                    draft=ReviewSyncthing(state,request);
                    if(request.Revision!=draft.View.Revision)
                        throw new IOException(I18n.Diagnostic("The common folder was changed during the session change.", "2ae56b23577a"));
                }
                if(draft.View.SyncDirectory!=null)
                {
                    var key=SharedKey(draft.View);
                    if(!syncthingSharedFolders.TryGetValue(key,out shared))
                        syncthingSharedFolders.Add(key,shared=new(draft.Checkpoint??[]));
                }
            }
            var source=draft.Source;
            bool Allowed()=>!LocalUsers.Locked&&Storage.Root==source.Profile&&!lifetime.IsCancellationRequested&&
                AllowsNetworkAction("https","offer")&&(source.Directory==null||AllowsNetworkAction("https","fetch"));
            var session=new SyncthingSession(draft.View,source.Link,source.Peer,draft.PeerId,identity,draft.Entries,source.Directory,Allowed,
                (staging,file,hash,ct)=>PublishPrivateReceivedFile(source.Profile,source.Directory!,staging,file,hash,true,"syncthing","Syncthing BEP",ct),
                receipt=>
                {
                    lock(gate)if(!LocalUsers.Locked&&Storage.Root==source.Profile)
                        _=TrySaveBoundedHistory(state.SyncthingHistory,receipt,256,value=>state.SyncthingHistory=value);
                },lifetime.Token,draft.Checkpoint,files=>
                {
                    if(draft.CheckpointId==null||draft.View.SyncDirectory==null)return;
                    lock(gate)
                    {
                        TvLibrary.Require(source.Profile);
                        if(!Allowed())throw new IOException(I18n.Diagnostic("Syncthing folder release has been revoked.", "ee02930775f2"));
                        var previousFolders=state.SyncthingFolders;
                        var update=new SyncthingFolderCheckpoint(draft.CheckpointId,draft.View.SyncDirectory,draft.View.Folder,
                            draft.View.DeviceId,files,DateTimeOffset.UtcNow,draft.View.Adapter,draft.View.AdapterId,draft.View.Peer,draft.View.Port,
                            draft.View.Listen,draft.View.PropagateDeletes,draft.View.Reconnect,draft.View.Announce,draft.View.ResumePartial,
                            draft.View.Versioning,draft.View.Mode,draft.View.Routes?.Skip(1).ToArray(),draft.View.SharePartial);
                        if(!previousFolders.Any(item=>item.Id==update.Id)&&previousFolders.Count>=32)
                            throw new IOException(I18n.Diagnostic("32 Syncthing folders have already been set up.", "a3b76ae2347f"));
                        // Every saved peer profile of this local folder uses
                        // one causal checkpoint, including disconnected peers.
                        state.SyncthingFolders=[..previousFolders.Where(item=>item.Id!=update.Id).Select(item=>
                            item.Folder==update.Folder&&string.Equals(item.Directory,update.Directory,StringComparison.OrdinalIgnoreCase)?
                                item with{Files=files,Versioning=update.Versioning,Mode=update.Mode}:item),update];
                        try{Storage.Save(state);}catch{state.SyncthingFolders=previousFolders;throw;}
                    }
                },shared:shared,alternatives:draft.Alternatives);
            try
            {
                lock(gate)
                {
                    TvLibrary.Require(source.Profile);
                    if(!Allowed()||token.IsCancellationRequested)throw new IOException(I18n.Diagnostic("Syncthing release has been revoked.", "2d8b26d4f93a"));
                    syncthingSessions.Add(session.Id,session);syncthingSelected=session.Id;
                }
                return session.View();
            }
            catch{await session.DisposeAsync().ConfigureAwait(false);throw;}
        }
        finally{syncthingActions.Release();}
    }
    private SyncthingSession ActiveSyncthing(string id)
    {TvLibrary.Require();lock(gate)return syncthingSessions.GetValueOrDefault(id)??throw new IOException(I18n.Diagnostic("Syncthing connection is not available.", "41650094f9b2"));}
    public SyncthingReceiveReview PreviewSyncthingReceive(SyncthingReceiveRequest request)=>ActiveSyncthing(request.Session).Preview(request);
    public Task<bool> ReceiveSyncthing(SyncthingReceiveRequest request,CancellationToken token)=>ActiveSyncthing(request.Session).Receive(request,token);
    public SyncthingFolderActionReview PreviewSyncthingFolderAction(SyncthingFolderActionRequest request)=>
        ActiveSyncthing(request.Session).PreviewFolderAction(request);
    public Task<SyncthingFolderActionReceipt> ApplySyncthingFolderAction(SyncthingFolderActionRequest request,CancellationToken token)=>
        ActiveSyncthing(request.Session).ApplyFolderAction(request,token);
    public async Task<bool> StopSyncthing(SyncthingStop request,CancellationToken token)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm Syncthing Connection End.", "b2166681a00a"));
        await syncthingActions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            SyncthingSession? session;lock(gate){if(!syncthingSessions.Remove(request.Id,out session))return false;}
            await session!.DisposeAsync().ConfigureAwait(false);
            lock(gate)
            {
                syncthingLast=session.View();
                if(syncthingSelected==request.Id)syncthingSelected=syncthingSessions.Values.LastOrDefault(item=>item.Active)?.Id;
                RemoveUnusedSyncthingFolders();
            }
            return true;
        }
        finally{syncthingActions.Release();}
    }
    private async Task FinishSyncthing()
    {
        await syncthingActions.WaitAsync().ConfigureAwait(false);
        try
        {
            SyncthingSession[] sessions;lock(gate){sessions=syncthingSessions.Values.ToArray();syncthingSessions.Clear();syncthingSelected=null;}
            await Task.WhenAll(sessions.Select(session=>session.DisposeAsync().AsTask())).ConfigureAwait(false);
            lock(gate)syncthingSharedFolders.Clear();
        }
        finally{syncthingActions.Release();}
    }
}
