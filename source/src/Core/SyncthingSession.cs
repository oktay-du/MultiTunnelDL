using System.Buffers.Binary;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record SyncthingRoute(string Adapter,string Peer,int Port=22000,string? AdapterId=null);
internal sealed record SyncthingLinkRoute(LocalLink Link,IPAddress Peer,int Port)
{
    internal SyncthingRoute View=>new(Link.View.Address,Peer.ToString(),Port,Link.View.Id);
    internal bool Available()=>Link.Available();
}
public sealed record SyncthingRequest(string Adapter,string Peer,string DeviceId,string Folder,string Name="MultiTunnelDL",string Label="MultiTunnelDL",
    string[]? Items=null,string[]? Paths=null,string[]? Folders=null,string? ReceiveDirectory=null,int Port=22000,bool Listen=false,
    int Minutes=30,long MaximumBytes=1073741824,string? AdapterId=null,string? Revision=null,bool Confirm=false,
    string? SyncDirectory=null,bool PropagateDeletes=false,bool? Reconnect=null,bool Announce=false,bool ResumePartial=true,
    SyncthingVersionOptions? Versioning=null,string Mode="send-receive",SyncthingRoute[]? Alternatives=null,bool SharePartial=false);
public sealed record SyncthingReview(string Revision,string Adapter,string AdapterId,string Peer,string DeviceId,string Folder,string Name,string Label,
    WebDavEntry[] Entries,bool Receive,int Port,bool Listen,int Minutes,long MaximumBytes,string? SyncDirectory=null,bool PropagateDeletes=false,
    string? IgnoreRevision=null,int IgnorePatterns=0,bool Reconnect=false,bool Announce=false,bool ResumePartial=true,
    SyncthingVersionOptions? Versioning=null,string Mode="send-receive",SyncthingRoute[]? Routes=null,bool SharePartial=false);
public sealed record SyncthingDevice(string DeviceId,string Fingerprint);
public sealed record SyncthingIdentityRequest(bool Confirm=false);
public sealed record SyncthingFile(string Name,long Bytes,int Blocks,DateTimeOffset Modified,string Revision);
public sealed record SyncthingStatus(string? Id=null,string State="idle",string? Peer=null,string? OwnDevice=null,string? RemoteDevice=null,
    string? RemoteName=null,string? Folder=null,int Port=0,int Indexed=0,int TotalLocal=0,int RemoteFiles=0,long SentBytes=0,long ReceivedBytes=0,
    string? Receiving=null,long CurrentBytes=0,long CurrentTotal=0,int ReceivedFiles=0,string? Issue=null,
    bool Continuous=false,int Conflicts=0,int DeletedFiles=0,int UpdatedFiles=0,int IgnorePatterns=0,
    int Reconnects=0,DateTimeOffset? NextRetry=null,long VerifiedTransportBytes=0,SyncthingBlockSource[]? BlockSources=null,long ReusedBytes=0,
    int VersionedFiles=0,int PrunedVersions=0,string? VersionIssue=null,string FolderMode="send-receive",
    int LocalDivergences=0,int RemoteDifferences=0,SyncthingRoute? ActiveRoute=null,SyncthingRoute? AttemptRoute=null,int RouteChanges=0,int TemporaryFiles=0,int TemporaryBlocks=0,int PublishedTemporaryBlocks=0,long TemporaryServedBytes=0);
public sealed record SyncthingBlockSource(string DeviceId,string Peer,long Bytes,int Blocks,SyncthingRoute? Route=null,long TemporaryBytes=0);
public sealed record SyncthingReceiveRequest(string Session,string[] Files,string? Revision=null,bool Confirm=false);
public sealed record SyncthingReceiveReview(string Revision,string Session,string DeviceId,string Folder,SyncthingFile[] Files,long Bytes);
public sealed record SyncthingStop(string Id,bool Confirm=false);
public sealed record SyncthingFolderActionRequest(string Session,string Action,string[]? Names=null,string? Revision=null,bool Confirm=false);
public sealed record SyncthingFolderActionItem(string Name,string LocalState,string RemoteState,string Outcome,bool RemoteDelete,bool CanApply);
public sealed record SyncthingFolderActionReview(string Revision,string Session,string Folder,string Action,SyncthingFolderActionItem[] Items,bool Limited);
public sealed record SyncthingFolderActionReceipt(string Session,string Action,int Applied,int Failed,bool Published,string[] Issues);
public sealed record SyncthingReceipt(string Id,string Direction,string Peer,string Folder,DateTimeOffset Started,DateTimeOffset Finished,
    string State,LocalSendFileResult[] Files,string? Issue=null,SyncthingBlockSource[]? BlockSources=null,long ReusedBytes=0,
    SyncthingRoute[]? RoutesUsed=null);

internal sealed partial class SyncthingSession:IAsyncDisposable
{
    private sealed class PeerRejected(string message):IOException(message);
    private readonly object gate=new();
    private readonly SyncthingLinkRoute[] routes;
    private SyncthingLinkRoute activeRoute;
    private readonly List<SyncthingRoute> usedRoutes=[];
    private LocalLink link=>Volatile.Read(ref activeRoute).Link;
    private IPAddress peer=>Volatile.Read(ref activeRoute).Peer;
    private readonly byte[] peerId;
    private readonly SyncthingIdentity identity;
    private readonly SyncthingReview review;
    private readonly WebDavLocalEntry[] entries;
    private readonly string? directory;
    private readonly Func<bool> allowed;
    private readonly Func<string,LocalSendIncomingFile,string,CancellationToken,LocalSendFileResult> publish;
    private readonly Action<SyncthingReceipt> history;
    private readonly SyncthingContinuous? continuous;
    private readonly SyncthingSharedFolder? shared;
    private readonly CancellationTokenSource stop;
    private readonly SemaphoreSlim writes=new(1,1),receives=new(1,1);
    private readonly SemaphoreSlim indexWrites=new(1,1);
    private readonly Dictionary<string,BepFile> local=new(StringComparer.Ordinal),remote=new(StringComparer.Ordinal);
    private readonly Dictionary<int,TaskCompletionSource<byte[]>> pending=new();
    private sealed record RemotePartial(byte[] Version,int BlockSize,HashSet<int> Blocks);
    private readonly Dictionary<string,RemotePartial> remotePartial=new(StringComparer.Ordinal);
    private readonly Task work,guard;
    private SslStream? channel;
    private CancellationTokenSource? connectionStop;
    private SyncthingStatus status;
    private bool remoteIndex;
    private bool localIndexReady;
    private long lastPublishedSequence;
    private int disposed,requestId;
    private long reservedBlockBytes;
    internal string Id{get;}=Guid.NewGuid().ToString("N");
    internal bool Active=>Volatile.Read(ref disposed)==0&&!stop.IsCancellationRequested&&!work.IsCompleted;
    internal SyncthingReview Review=>review;
    internal string? ReceiveRoot=>directory;
    internal SyncthingSession(SyncthingReview review,LocalLink link,IPAddress peer,byte[] peerId,SyncthingIdentity identity,WebDavLocalEntry[] entries,
        string? directory,Func<bool> allowed,Func<string,LocalSendIncomingFile,string,CancellationToken,LocalSendFileResult> publish,
        Action<SyncthingReceipt> history,CancellationToken owner,SyncthingKnownFile[]? checkpoint=null,Action<SyncthingKnownFile[]>? save=null,
        SyncthingSharedFolder? shared=null,SyncthingLinkRoute[]? alternatives=null)
    {
        OfflineTestGuard.RequireLive("Syncthing-BEP");
        this.review=review;activeRoute=new(link,peer,review.Port);routes=[activeRoute,..(alternatives??[])];
        this.peerId=peerId;this.identity=identity;this.entries=entries;this.directory=directory;
        this.allowed=allowed;this.publish=publish;this.history=history;this.shared=shared;
        if(review.SyncDirectory!=null)continuous=new(review.SyncDirectory,review.PropagateDeletes,checkpoint??[],
            save??throw new ArgumentNullException(nameof(save)),review.IgnoreRevision,shared,review.Versioning,review.Mode);
        stop=CancellationTokenSource.CreateLinkedTokenSource(owner);stop.CancelAfter(TimeSpan.FromMinutes(review.Minutes));
        status=new(Id,"indexing",peer.ToString(),RemoteDevice:review.DeviceId,Folder:review.Folder,Port:review.Port,TotalLocal:entries.Length,
            Continuous:continuous!=null,IgnorePatterns:review.IgnorePatterns,FolderMode:review.Mode);
        work=Task.Run(Run);guard=Task.Run(Guard);
    }
    internal SyncthingStatus View(){lock(gate)return status;}
    private void Update(Func<SyncthingStatus,SyncthingStatus> change){lock(gate)status=change(status);}
    private bool Allowed()=>!stop.IsCancellationRequested&&allowed();
    private void Require()
    {
        if(!Allowed())throw new OperationCanceledException(stop.Token);
        if(!link.Available())throw new IOException(I18n.Diagnostic("The selected Syncthing adapter is no longer available.", "2a616baf4c08"));
    }
    private async Task Guard()
    {
        try
        {
            while(Allowed())
            {
                if(!link.Available())
                {
                    if(!review.Reconnect||review.Listen)break;
                    CancellationTokenSource? current;lock(gate)current=connectionStop;
                    if(current!=null)try{await current.CancelAsync().ConfigureAwait(false);}catch(ObjectDisposedException){}
                }
                await Task.Delay(750,stop.Token).ConfigureAwait(false);
            }
        }
        catch(OperationCanceledException){}
        finally{await stop.CancelAsync().ConfigureAwait(false);}
    }
    private async Task KeepAlive(CancellationToken token)
    {
        var progress=new PartialAnnouncements();
        long nextPing=Environment.TickCount64+60000;
        while(Allowed()&&!token.IsCancellationRequested)
        {
            await Task.Delay(TimeSpan.FromSeconds(review.SharePartial?5:60),token).ConfigureAwait(false);
            if(review.SharePartial)await AnnounceTemporary(progress,token).ConfigureAwait(false);
            if(Environment.TickCount64>=nextPing)
            {
                await Write(SyncthingBep.Ping,[],token).ConfigureAwait(false);
                nextPing=Environment.TickCount64+60000;
            }
        }
    }
    private async Task Announce(byte[] identity,int port,CancellationToken token)
    {
        try{await PrivateFileDiscovery.AnnounceSyncthing(link,identity,port,Allowed,token).ConfigureAwait(false);}
        catch(OperationCanceledException)when(token.IsCancellationRequested){}
        catch(Exception error)when(error is IOException or SocketException or FormatException)
        {Update(old=>old with{Issue="Syncthing visibility could not be started."});}
    }
    private async Task Run()
    {
        string? issue=null;DateTimeOffset started=DateTimeOffset.UtcNow;
        var sentByFile=new Dictionary<string,HashSet<long>>(StringComparer.Ordinal);
        try
        {
            using var certificate=identity.Open();byte[] own=SyncthingBep.Hash(certificate);
            if(own.AsSpan().SequenceEqual(peerId))throw new IOException(I18n.Diagnostic("Own syncthing device ID as an adjoining point.", "eb85196d96f3"));
            Update(old=>old with{OwnDevice=SyncthingDeviceId.Format(own)});
            ulong shortId=BinaryPrimitives.ReadUInt64BigEndian(own);
            long version=DateTimeOffset.UtcNow.UtcTicks;
            if(continuous!=null)
            {
                var index=await ScanFolder(shortId,true,stop.Token).ConfigureAwait(false);
                Update(old=>old with{Indexed=index.Length,TotalLocal=index.Length});
            }
            else for(int i=0;i<entries.Length;i++)
            {
                if(!Allowed())throw new OperationCanceledException(stop.Token);
                var file=await SyncthingBep.Build(entries[i],shortId,i+1,version+i,stop.Token).ConfigureAwait(false);
                if(!local.TryAdd(file.Name,file))throw new IOException(I18n.Diagnostic("Double syncthing file names after Unicode normalization.", "a9895195373b"));
                Update(old=>old with{Indexed=i+1});
            }
            await using var listener=review.Listen?new PrivateTcpPeerListener(link,peer,review.Port):null;
            if(listener!=null)Update(old=>old with{Port=listener.Port});
            using var announcing=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            var announce=review.Announce&&listener!=null?Announce(own,listener.Port,announcing.Token):Task.CompletedTask;
            try
            {
                int failures=0,preferred=0;
                while(Allowed())
                {
                    DateTimeOffset attempt=DateTimeOffset.UtcNow;
                    using var connect=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                    connect.CancelAfter(TimeSpan.FromSeconds(routes.Length>1?25:90));
                    try
                    {
                        if(listener==null)
                        {
                            int nextRoute=-1;
                            for(int offset=0;offset<routes.Length;offset++)
                            {
                                int candidate=(preferred+offset)%routes.Length;
                                if(routes[candidate].Available()){nextRoute=candidate;break;}
                            }
                            if(nextRoute<0)throw new IOException(I18n.Diagnostic("None of the confirmed Syncthing adapters are currently available.", "c5d14dde5df7"));
                            preferred=nextRoute;Volatile.Write(ref activeRoute,routes[nextRoute]);
                        }
                        Require();
                        var route=Volatile.Read(ref activeRoute);
                        Update(old=>old with{State=listener==null?"connecting":"listening",NextRetry=null,Peer=route.Peer.ToString(),
                            AttemptRoute=route.View with{Port=listener?.Port??route.Port},Port=listener?.Port??route.Port,ActiveRoute=null});
                        await using var stream=listener!=null?await listener.Accept(connect.Token).ConfigureAwait(false):
                            await route.Link.Connect(route.Peer,route.Port,connect.Token).ConfigureAwait(false);
                        await Connected(stream,listener!=null,certificate,own,shortId,sentByFile,connect.Token).ConfigureAwait(false);
                        if(review.Reconnect&&!route.Available())throw new IOException(I18n.Diagnostic("The active syncthing adapter has been disconnected.", "785572c095c8"));
                        break; // A deliberate BEP Close ends the confirmed session.
                    }
                    catch(Exception error)when(review.Reconnect&&Allowed()&&(!review.Listen||link.Available())&&
                        error is not (PeerRejected or AuthenticationException or FormatException)&&
                        error is IOException or SocketException or TimeoutException or OperationCanceledException)
                    {
                        if(DateTimeOffset.UtcNow-attempt>TimeSpan.FromMinutes(2))failures=0;
                        if(++failures>8)throw;
                        preferred=(preferred+1)%routes.Length;
                        int delay=routes.Length>1&&failures<routes.Length?2:Math.Min(60,2<<(failures-1));
                        Update(old=>old with{State="reconnecting",Reconnects=old.Reconnects+1,NextRetry=DateTimeOffset.UtcNow.AddSeconds(delay),
                            ActiveRoute=null,Issue=error is OperationCanceledException?"The opposite office does not answer yet.":TvLibrary.Title(error.Message,180)});
                        await Task.Delay(TimeSpan.FromSeconds(delay),stop.Token).ConfigureAwait(false);
                        if(continuous!=null)
                        {
                            await ScanFolder(shortId,false,stop.Token).ConfigureAwait(false);
                        }
                    }
                }
            }
            finally
            {
                await announcing.CancelAsync().ConfigureAwait(false);
                await announce.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
        catch(OperationCanceledException){}
        catch(Exception error)when(error is not OutOfMemoryException)
        {issue=error is IOException or FormatException?TvLibrary.Title(error.Message,220):"Syncthing connection was interrupted.";}
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);
            continuous?.Dispose();
            lock(gate)
            {
                channel=null;foreach(var request in pending.Values)request.TrySetCanceled();pending.Clear();
                remotePartial.Clear();status=status with{State="closed",Issue=issue??status.Issue,NextRetry=null,ActiveRoute=null,AttemptRoute=null,TemporaryFiles=0,TemporaryBlocks=0,PublishedTemporaryBlocks=0};
            }
            var receipts=local.Values.Where(file=>continuous==null&&!file.Directory&&!file.Deleted&&!file.Invalid&&sentByFile.ContainsKey(file.Name)).Select(file=>
            {
                var offsets=sentByFile[file.Name];long bytes=file.Blocks.Where(block=>offsets.Contains(block.Offset)).Sum(block=>(long)block.Size);
                return new LocalSendFileResult(file.Revision.Length==0?file.Name:file.Revision,file.Name,file.Size,bytes,
                    bytes==file.Size?"blocks-sent-unconfirmed":"partial");
            }).ToArray();
            if(receipts.Length>0)history(new(Id,"send",usedRoutes.LastOrDefault()?.Peer??review.Peer,review.Folder,started,DateTimeOffset.UtcNow,
                "blocks-sent-unconfirmed",receipts,issue,RoutesUsed:usedRoutes.ToArray()));
        }
    }
    private async Task Connected(Stream stream,bool server,System.Security.Cryptography.X509Certificates.X509Certificate2 certificate,byte[] own,
        ulong shortId,Dictionary<string,HashSet<long>> sent,CancellationToken setup)
    {
        await using var tls=await SyncthingBep.Secure(stream,server,certificate,peerId,setup).ConfigureAwait(false);
        string remoteName=await SyncthingBep.Hello(tls,review.Name,setup).ConfigureAwait(false);
        ulong indexId=BinaryPrimitives.ReadUInt64BigEndian(RandomNumberGenerator.GetBytes(8));if(indexId==0)indexId=1;
        var config=SyncthingBep.Config(review.Folder,review.Label,review.Name,own,peerId,local.Values.Where(file=>!file.NeverAdvertise).Select(file=>file.Sequence).DefaultIfEmpty().Max(),
            indexId,continuous!=null?!continuous.ReceiveOnly:local.Count>0,directory!=null&&continuous?.SendOnly!=true);
        await SyncthingBep.Write(tls,SyncthingBep.Cluster,config,setup).ConfigureAwait(false);
        var reply=await SyncthingBep.Read(tls,setup).ConfigureAwait(false);
        if(reply.Type!=SyncthingBep.Cluster||!SyncthingBep.ConfirmFolder(reply.Data,review.Folder,own,peerId))
            throw new PeerRejected(I18n.Diagnostic("The Syncthing folder ID or device sharing does not match on either side.", "1476c8f7e688"));
        using var connection=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        lock(gate)
        {
            channel=tls;connectionStop=connection;remote.Clear();remotePartial.Clear();remoteIndex=false;localIndexReady=false;lastPublishedSequence=0;
            var route=Volatile.Read(ref activeRoute).View with{Port=status.Port};
            int routeChanges=status.RouteChanges+(usedRoutes.Count>0&&usedRoutes[^1]!=route?1:0);
            if(usedRoutes.Count==0||usedRoutes[^1]!=route)usedRoutes.Add(route);
            status=status with{State="connected",RemoteName=remoteName,RemoteFiles=0,Issue=null,ActiveRoute=route,RouteChanges=routeChanges,TemporaryFiles=0,TemporaryBlocks=0,PublishedTemporaryBlocks=0};
        }
        shared?.Register(this);
        var ct=connection.Token;
        var reader=ReadLoop(tls,own,sent,ct);
        var publisher=PublishIndex(shortId,ct);
        var keepalive=KeepAlive(ct);
        try
        {
            var finished=await Task.WhenAny(reader,publisher,keepalive).ConfigureAwait(false);
            await finished.ConfigureAwait(false);
            if(finished==publisher&&continuous==null)await (await Task.WhenAny(reader,keepalive).ConfigureAwait(false)).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
        }
        finally
        {
            shared?.Unregister(this);
            await connection.CancelAsync().ConfigureAwait(false);
            lock(gate)
            {
                channel=null;connectionStop=null;
                foreach(var request in pending.Values)request.TrySetCanceled(ct);
                pending.Clear();remote.Clear();remotePartial.Clear();remoteIndex=false;localIndexReady=false;
                status=status with{RemoteFiles=0,Receiving=null,CurrentBytes=0,CurrentTotal=0,ActiveRoute=null,TemporaryFiles=0,TemporaryBlocks=0,PublishedTemporaryBlocks=0};
            }
            await Task.WhenAll(reader,publisher,keepalive).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }
    private async Task PublishIndex(ulong shortId,CancellationToken token)
    {
        // A fresh index ID requires a full index. Use an empty full index
        // before incremental batches to avoid oversized metadata messages.
        await Write(SyncthingBep.Index,SyncthingBep.IndexMessage(review.Folder,[]),token).ConfigureAwait(false);
        lock(gate)localIndexReady=true;
        await PublishUpdates(shortId,token).ConfigureAwait(false);
        if(continuous!=null)await Synchronize(shortId,token).ConfigureAwait(false);
    }
    private async Task PublishUpdates(ulong shortId,CancellationToken token)
    {
        await indexWrites.WaitAsync(token).ConfigureAwait(false);
        try
        {
            BepFile[] files;
            CancellationTokenSource connection;
            lock(gate)
            {
                if(!localIndexReady||connectionStop==null)throw new IOException(I18n.Diagnostic("Syncthing file index is not available.", "cb5500121eb1"));
                connection=connectionStop;
                files=local.Values.Where(file=>!file.NeverAdvertise&&file.Sequence>lastPublishedSequence).OrderBy(file=>file.Sequence).ToArray();
            }
            var batch=new List<byte[]>();int bytes=0;long sequence=0;
            async Task Flush()
            {
                if(continuous!=null&&!continuous.RulesCurrent)throw new IOException(I18n.Diagnostic("Syncthing exclusion rules have been changed in the exchange of indexes.", "f8c951a45b5d"));
                await Write(SyncthingBep.IndexUpdate,SyncthingBep.IndexMessage(review.Folder,batch),token).ConfigureAwait(false);
                lock(gate)
                {
                    if(connectionStop!=connection)throw new IOException(I18n.Diagnostic("Syncthing connection has been rebuilt.", "add9cb0cac5f"));
                    lastPublishedSequence=sequence;
                }
                batch.Clear();bytes=0;
            }
            foreach(var file in files)
            {
                if(continuous!=null&&!continuous.RulesCurrent)throw new IOException(I18n.Diagnostic("Syncthing exclusion rules have been changed in the exchange of indexes.", "f8c951a45b5d"));
                var encoded=SyncthingBep.File(file,shortId);
                if(bytes+encoded.Length>8*1024*1024&&batch.Count>0)await Flush().ConfigureAwait(false);
                batch.Add(encoded);bytes+=encoded.Length;sequence=file.Sequence;
            }
            if(batch.Count>0)await Flush().ConfigureAwait(false);
        }
        finally{indexWrites.Release();}
    }
    private async Task Synchronize(ulong shortId,CancellationToken token)
    {
        var sync=continuous!;
        var retry=new Dictionary<string,(string Revision,DateTimeOffset Next)>(StringComparer.Ordinal);
        while(Allowed()&&!token.IsCancellationRequested)
        {
            Require();
            BepFile[] changes;
            try{changes=await ScanFolder(shortId,false,token).ConfigureAwait(false);}
            catch(Exception error)when(error is IOException or UnauthorizedAccessException)
            {
                Update(old=>old with{Issue=TvLibrary.Title(error.Message,180)});
                await Task.Delay(TimeSpan.FromSeconds(3),token).ConfigureAwait(false);continue;
            }
            if(changes.Length>0)
            {
                await PublishUpdates(shortId,token).ConfigureAwait(false);
            }
            else Update(old=>old with{IgnorePatterns=sync.RuleCount});
            BepFile[] candidates;
            lock(gate)candidates=remote.Values.OrderBy(file=>file.Deleted?2:file.Directory?0:1)
                .ThenBy(file=>file.Deleted?-file.Name.Count(c=>c=='/'):file.Name.Count(c=>c=='/'))
                .ThenBy(file=>file.Name,StringComparer.Ordinal).ToArray();
            if(candidates.Select(file=>file.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=candidates.Length)
                throw new IOException(I18n.Diagnostic("Syncthing object contains duplicate filenames on Windows.", "cbab5f740790"));
            if(sync.SendOnly)
            {
                Dictionary<string,BepFile> ownFiles;
                lock(gate)ownFiles=new(local,StringComparer.Ordinal);
                int differences=candidates.Count(file=>{
                    if(file.Invalid||!sync.MayTransfer(file.Name))return false;
                    if(!ownFiles.TryGetValue(file.Name,out var own))return !file.Deleted;
                    return !SyncthingContinuous.Same(own,file)&&SyncthingVersions.Compare(own.Version,file.Version)!=1;
                });
                Update(old=>old with{RemoteDifferences=differences});
                await Task.Delay(TimeSpan.FromSeconds(1),token).ConfigureAwait(false);
                continue;
            }
            var names=candidates.Select(file=>file.Name).ToHashSet(StringComparer.Ordinal);
            foreach(string name in retry.Keys.Where(name=>!names.Contains(name)).ToArray())retry.Remove(name);
            foreach(var candidate in candidates)
            {
                Require();token.ThrowIfCancellationRequested();
                if(candidate.Invalid||!sync.MayTransfer(candidate.Name))continue;
                if(retry.TryGetValue(candidate.Name,out var pendingRetry)&&pendingRetry.Revision==candidate.Revision&&DateTimeOffset.UtcNow<pendingRetry.Next)
                    continue;
                BepFile[] updates=[];
                try
                {
                    await sync.Mutations.WaitAsync(token).ConfigureAwait(false);
                    try
                    {
                        // Another authenticated peer may have changed this folder
                        // while our previous index was being transmitted.
                        if(sync.SharedChanged)updates=await ScanFolderLocked(shortId,false,token).ConfigureAwait(false);
                        BepFile? current;bool currentCandidate;
                        lock(gate)
                        {
                            current=local.GetValueOrDefault(candidate.Name);
                            currentCandidate=remote.GetValueOrDefault(candidate.Name)?.Revision==candidate.Revision&&
                                (current!=null||!local.Keys.Any(name=>name.Equals(candidate.Name,StringComparison.OrdinalIgnoreCase)));
                        }
                        if(currentCandidate&&sync.MayTransfer(candidate.Name))
                        {
                            var change=await Reconcile(sync,current,candidate,shortId,token).ConfigureAwait(false);
                            if(change!=null)
                            {
                                sync.Remember(change);
                                lock(gate)local[change.Name]=change;
                                updates=[..updates,change];
                            }
                        }
                    }
                    finally{sync.Mutations.Release();}
                    retry.Remove(candidate.Name);
                }
                catch(Exception error)when(error is IOException or UnauthorizedAccessException or FormatException)
                {
                    retry[candidate.Name]=(candidate.Revision,DateTimeOffset.UtcNow.AddSeconds(15));
                    Update(old=>old with{Issue=TvLibrary.Title(error.Message,180),Receiving=null});
                }
                if(updates.Length>0)await PublishUpdates(shortId,token).ConfigureAwait(false);
            }
            await Task.Delay(TimeSpan.FromSeconds(1),token).ConfigureAwait(false);
        }
    }
    private async Task<BepFile[]> ScanFolder(ulong shortId,bool initial,CancellationToken token)
    {
        var sync=continuous!;
        await sync.Mutations.WaitAsync(token).ConfigureAwait(false);
        try{return await ScanFolderLocked(shortId,initial,token).ConfigureAwait(false);}
        finally{sync.Mutations.Release();}
    }
    private async Task<BepFile[]> ScanFolderLocked(ulong shortId,bool initial,CancellationToken token)
    {
        var sync=continuous!;
        Dictionary<string,BepFile> previous;lock(gate)previous=new(local,StringComparer.Ordinal);
        var changes=await sync.Scan(previous,shortId,initial,token).ConfigureAwait(false);
        lock(gate)
        {
            foreach(var change in changes)
            {
                if(change.NeverAdvertise&&change.Deleted)local.Remove(change.Name);
                else local[change.Name]=change;
            }
            status=status with{Indexed=local.Values.Count(file=>!file.Invalid&&!file.Deleted),
                TotalLocal=local.Count,IgnorePatterns=sync.RuleCount,LocalDivergences=local.Values.Count(file=>file.LocalDivergence)};
        }
        return changes;
    }
    private async Task<BepFile?> Reconcile(SyncthingContinuous sync,BepFile? current,BepFile incoming,ulong shortId,CancellationToken token)
    {
        if(incoming.Version.Length==0||SyncthingVersions.Parse(incoming.Version).Count==0)
            throw new IOException(I18n.Diagnostic("Syncthing version vector is missing.", "c44e37adcaab"));
        int order=current==null?-1:SyncthingVersions.Compare(current.Version,incoming.Version);
        if(sync.ReceiveOnly&&current is {LocalDivergence:true})
            return await ReconcileReceiveOnly(sync,current,incoming,order,token).ConfigureAwait(false);
        if(current?.Invalid==true)
        {
            if(incoming.Deleted)return null;
            order=-1; // A local removal without deletion propagation restores the peer's file.
        }
        if(order==1)return null;
        bool same=current!=null&&!current.Invalid&&SyncthingContinuous.Same(current,incoming);
        if(!same&&current is {Invalid:false,Deleted:false,Directory:false}&&!incoming.Directory&&!incoming.Deleted&&current.Size==incoming.Size)
        {
            string target=sync.Target(incoming.Name,false);
            same=sync.StillMatches(incoming,target,token);
            if(same)current=current with{Size=incoming.Size,BlockSize=incoming.BlockSize,Blocks=incoming.Blocks};
        }
        if(same&&current!=null)
        {
            if(order==0)return null;
            return sync.Sequence(current with{Version=SyncthingVersions.Merge(current.Version,incoming.Version),
                Modified=order==-1?incoming.Modified:current.Modified,Nanos=order==-1?incoming.Nanos:current.Nanos,
                ModifiedBy=order==-1?incoming.ModifiedBy:current.ModifiedBy});
        }
        if(order==0)throw new IOException(I18n.Diagnostic("Syncthing reports different file contents with the same version.", "a5e3f5dd910d"));
        if(current!=null&&!current.Invalid&&!current.Deleted&&!incoming.Deleted&&current.Directory!=incoming.Directory)
            throw new IOException(I18n.Diagnostic("Syncthing conflict between a file and a folder requires a choice.", "8ee2ab1adbe4"));
        if(incoming.Deleted)
        {
            if(!sync.PropagateDeletes||order==2)
            {
                if(sync.ReceiveOnly)return null;
                if(current is {Invalid:false,Deleted:false})
                    return sync.Sequence(current with{Version=SyncthingVersions.Advance(current.Version,shortId,incoming.Version),ModifiedBy=shortId});
                return null;
            }
            string target=sync.Target(incoming.Name,false);
            RequireCurrent(incoming);
            if(current!=null&&!sync.StillMatches(current,target,token))
                throw new IOException(I18n.Diagnostic("Syncthing file was changed locally before the deletion match.", "6eaee8934c22"));
            if(File.Exists(target))
            {
                if(current==null||current.Directory)throw new IOException(I18n.Diagnostic("Syncthing deletion matching hits a new local file.", "60f6e6c103c7"));
                string displaced=sync.ConflictPath(target,current);
                File.Move(target,displaced,false);
                try
                {
                    if(!sync.StillMatches(current,displaced,token,sync.KeepVersions,out string? digest))
                        throw new IOException(I18n.Diagnostic("Syncthing file was changed at the same time as deletion matching.", "854ab84be0ef"));
                    if(sync.KeepVersions)RecordVersion(sync.ArchiveVersion(displaced,current,digest!,"deleted",token));
                    else File.Delete(displaced);
                }
                catch
                {
                    if(File.Exists(displaced)&&!File.Exists(target))File.Move(displaced,target,false);
                    throw;
                }
            }
            else if(Directory.Exists(target))
            {
                if(current==null||!current.Directory)throw new IOException(I18n.Diagnostic("Syncthing deletion matching hits a new local folder.", "a687bb66fe7c"));
                sync.DeleteDirectory(incoming.Name,target,token);
            }
            Update(old=>old with{DeletedFiles=old.DeletedFiles+1,Issue=null});
            return sync.Sequence(incoming with{Local=null});
        }
        if(order==2&&current!=null&&!current.Deleted&&!current.Invalid&&SyncthingContinuous.Winner(current,incoming)>0)
        {
            if(sync.ReceiveOnly)return null;
            if(!incoming.Directory)
            {
                string original=sync.Target(incoming.Name,true);
                string conflict=sync.ConflictPath(original,incoming);
                await FetchContinuous(sync,incoming,conflict,null,false,token).ConfigureAwait(false);
                Update(old=>old with{Conflicts=old.Conflicts+1});
            }
            return sync.Sequence(current with{Version=SyncthingVersions.Advance(current.Version,shortId,incoming.Version),ModifiedBy=shortId});
        }
        string path=sync.Target(incoming.Name,true);
        byte[] version=order==2&&current!=null&&!sync.ReceiveOnly?SyncthingVersions.Advance(incoming.Version,shortId,current.Version):incoming.Version;
        ulong modifiedBy=order==2&&!sync.ReceiveOnly?shortId:incoming.ModifiedBy;
        if(incoming.Directory)
        {
            RequireCurrent(incoming);
            if(File.Exists(path))throw new IOException("Syncthing file blocks the new folder.");
            Directory.CreateDirectory(path);LocalShareFiles.ValidatePath(path);
            var entry=new WebDavLocalEntry(incoming.Name,null,true,0,Directory.GetLastWriteTimeUtc(path).Ticks,null,"");
            return sync.Sequence(incoming with{Version=version,ModifiedBy=modifiedBy,Local=entry});
        }
        bool preserve=order==2&&current is {Deleted:false,Invalid:false};
        bool conflictSaved=await FetchContinuous(sync,incoming,path,current,preserve,token).ConfigureAwait(false);
        if(conflictSaved)Update(old=>old with{Conflicts=old.Conflicts+1});
        using var file=LocalShareFiles.Open(path);
        var localEntry=new WebDavLocalEntry(incoming.Name,path,false,file.Length,File.GetLastWriteTimeUtc(path).Ticks,LocalShareFiles.SampleSha256(file),"");
        return sync.Sequence(incoming with{Version=version,ModifiedBy=modifiedBy,Local=localEntry});
    }
    private async Task<BepFile?> ReconcileReceiveOnly(SyncthingContinuous sync,BepFile current,BepFile incoming,int order,CancellationToken token,
        bool force=false)
    {
        if(!force&&!current.NeverAdvertise&&order is 0 or 1)return null;
        if(!sync.PropagateDeletes&&incoming.Deleted)return null;
        string target=sync.Target(incoming.Name,!incoming.Deleted);
        RequireCurrent(incoming);
        if(!sync.StillMatches(current,target,token))
            throw new IOException(I18n.Diagnostic("Local change in the Reception Only folder was changed again.", "9520c402115d"));
        if(incoming.Deleted)
        {
            // The remote tombstone may remove the cluster version, but never
            // discard a locally modified file that has not been distributed.
            if(current.Local!=null&&File.Exists(target))
            {
                string preserved=sync.ConflictPath(target,current);
                File.Move(target,preserved,false);
                try
                {
                    if(!sync.StillMatches(current,preserved,token))throw new IOException(I18n.Diagnostic("Local change was changed at the same time.", "4229edbd41a1"));
                }
                catch
                {
                    if(File.Exists(preserved)&&!File.Exists(target))File.Move(preserved,target,false);
                    throw;
                }
                Update(old=>old with{Conflicts=old.Conflicts+1});
            }
            else if(Directory.Exists(target))
                throw new IOException(I18n.Diagnostic("A locally modified folder requires a manual conflict decision.", "807ca2c7a3a3"));
            Update(old=>old with{DeletedFiles=old.DeletedFiles+1});
            return sync.Sequence(incoming with{Local=null});
        }
        if(incoming.Directory)
        {
            if(File.Exists(target))throw new IOException("Local file blocks the folder reported by the device.");
            Directory.CreateDirectory(target);LocalShareFiles.ValidatePath(target);
            return sync.Sequence(incoming with{Local=new(incoming.Name,null,true,0,Directory.GetLastWriteTimeUtc(target).Ticks,null,"")});
        }
        if(Directory.Exists(target))throw new IOException(I18n.Diagnostic("Local folder blocks the file reported by the device.", "986dcc2cd024"));
        if(!sync.StillMatches(incoming,target,token))
        {
            var expected=current with{Invalid=false,Deleted=current.Local==null};
            bool preserved=await FetchContinuous(sync,incoming,target,expected,current.Local!=null,token).ConfigureAwait(false);
            if(preserved)Update(old=>old with{Conflicts=old.Conflicts+1});
        }
        using var file=LocalShareFiles.Open(target);
        var localEntry=new WebDavLocalEntry(incoming.Name,target,false,file.Length,File.GetLastWriteTimeUtc(target).Ticks,
            LocalShareFiles.SampleSha256(file),"");
        return sync.Sequence(incoming with{Local=localEntry});
    }
    private sealed record FolderActionCandidate(SyncthingFolderActionItem View,BepFile? Local,BepFile Remote);
    private (SyncthingFolderActionReview View,FolderActionCandidate[] Candidates) ReviewFolderAction(SyncthingFolderActionRequest request)
    {
        var sync=continuous??throw new FormatException(I18n.Diagnostic("Select a running synchronization folder.", "69475f3fb62e"));
        if(request.Session!=Id||!Allowed()||!sync.RulesCurrent||
            (request.Action=="override"?!sync.SendOnly:request.Action=="restore"?!sync.ReceiveOnly:true))
            throw new FormatException(I18n.Diagnostic("The folder action belongs to the selected send-only or receive-only mode.", "2ae67d793905"));
        if(request.Names is {Length:>128}||request.Names!=null&&request.Names.Distinct(StringComparer.Ordinal).Count()!=request.Names.Length)
            throw new FormatException(I18n.Diagnostic("Select up to 128 different files.", "6b51efd78074"));
        Dictionary<string,BepFile> own,other;
        lock(gate)
        {
            if(channel==null||!remoteIndex||!localIndexReady)throw new FormatException(I18n.Diagnostic("First, wait for the full device index.", "3fa8aaaf7169"));
            own=new(local,StringComparer.Ordinal);other=new(remote,StringComparer.Ordinal);
        }
        var candidates=new List<FolderActionCandidate>();
        foreach(var incoming in other.Values.OrderBy(file=>file.Name,StringComparer.Ordinal))
        {
            if(incoming.Invalid||incoming.Name.Split('/').Any(SyncthingContinuous.Reserved)||!sync.MayTransfer(incoming.Name))continue;
            own.TryGetValue(incoming.Name,out var current);
            bool missing=current==null||current.Deleted||current.Invalid&&current.Local==null;
            if(request.Action=="override")
            {
                if(missing&&incoming.Deleted||current!=null&&!current.Invalid&&SyncthingContinuous.Same(current,incoming)||
                    current!=null&&SyncthingVersions.Compare(current.Version,incoming.Version)==1)continue;
                bool delete=missing&&!incoming.Deleted;
                candidates.Add(new(new(incoming.Name,missing?"Missing":current!.Directory?"Folder":"File",
                    incoming.Deleted?"Deleted":incoming.Directory?"Folder":"File",delete?"Delete the removed version":"Distribute local version",
                    delete,!delete||sync.PropagateDeletes),current,incoming));
            }
            else if(current is {LocalDivergence:true}&&(current.NeverAdvertise||SyncthingVersions.Compare(current.Version,incoming.Version)!=1))
            {
                bool permitted=!incoming.Deleted||sync.PropagateDeletes;
                candidates.Add(new(new(incoming.Name,current.Local==null?"Locally missing":"Locally modified",
                    incoming.Deleted?"Deleted":incoming.Directory?"Folder":"File",
                    incoming.Deleted?"Accepting cluster deletion":"Restoring Cluster Version",false,permitted),current,incoming));
            }
        }
        bool limited=request.Names==null&&candidates.Count>128;
        var selected=request.Names==null?candidates.Take(128).ToArray():request.Names.Select(name=>
            candidates.FirstOrDefault(item=>item.View.Name==name)??throw new FormatException(I18n.Diagnostic("A folder deviation has been changed.", "ec4204a4c9c8"))).ToArray();
        string revision=ContentFiles.Hex(SHA256.HashData(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
        {
            Session=Id,review.Folder,request.Action,Files=selected.Select(item=>new
            {
                item.View,Remote=item.Remote.Revision,Local=item.Local==null?null:SyncthingContinuous.Content(item.Local),
                LocalVersion=item.Local?.Version,LocalStamp=item.Local?.Local
            }).ToArray()
        },Storage.Json)));
        return (new(revision,Id,review.Folder,request.Action,selected.Select(item=>item.View).ToArray(),limited),selected);
    }
    internal SyncthingFolderActionReview PreviewFolderAction(SyncthingFolderActionRequest request)=>ReviewFolderAction(request).View;
    internal async Task<SyncthingFolderActionReceipt> ApplyFolderAction(SyncthingFolderActionRequest request,CancellationToken token)
    {
        if(!await receives.WaitAsync(0,token).ConfigureAwait(false))throw new IOException(I18n.Diagnostic("A syncthing file action is already running.", "574f73bda8f3"));
        try{return await ApplyFolderActionCore(request,token).ConfigureAwait(false);}
        finally{receives.Release();}
    }
    private async Task<SyncthingFolderActionReceipt> ApplyFolderActionCore(SyncthingFolderActionRequest request,CancellationToken token)
    {
        var sync=continuous??throw new FormatException(I18n.Diagnostic("Select a running synchronization folder.", "69475f3fb62e"));
        if(!request.Confirm||request.Names is not {Length:>0})throw new FormatException(I18n.Diagnostic("Explicitly confirm selected folder deviations.", "421cea212309"));
        CancellationToken connectionToken;
        lock(gate)connectionToken=connectionStop?.Token??throw new IOException(I18n.Diagnostic("Syncthing connection is not active.", "0a1d9b9853d4"));
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(token,stop.Token,connectionToken);
        var ct=linked.Token;
        await sync.Mutations.WaitAsync(ct).ConfigureAwait(false);
        var changes=new List<BepFile>();var issues=new List<string>();bool published=false;
        try
        {
            var confirmed=ReviewFolderAction(request);
            if(request.Revision!=confirmed.View.Revision||confirmed.Candidates.Any(item=>!item.View.CanApply))
                throw new FormatException(I18n.Diagnostic("Check and confirm the folder deviations again.", "41c4470316c0"));
            ulong ownId=BinaryPrimitives.ReadUInt64BigEndian(SyncthingDeviceId.Parse(View().OwnDevice??
                throw new IOException(I18n.Diagnostic("Own device ID is missing.", "efb0530e26dc"))));
            if(request.Action=="override")
            {
                foreach(var item in confirmed.Candidates)
                {
                    RequireCurrent(item.Remote);ct.ThrowIfCancellationRequested();
                    string target=sync.Target(item.Remote.Name,false);
                    if(item.Local!=null?!sync.StillMatches(item.Local,target,ct):File.Exists(target)||Directory.Exists(target))
                        throw new IOException(I18n.Diagnostic("A local file has been changed. Check folder deviations again.", "2eae199e3b11"));
                    byte[] version=SyncthingVersions.Advance(item.Local?.Version??[],ownId,item.Remote.Version);
                    BepFile file;
                    if(item.View.RemoteDelete)
                    {
                        var now=DateTimeOffset.UtcNow;
                        file=item.Remote with{Size=0,Modified=now.ToUnixTimeSeconds(),Nanos=(int)(now.Ticks%TimeSpan.TicksPerSecond)*100,
                            Version=version,Blocks=[],Local=null,ModifiedBy=ownId,Invalid=false,Deleted=true,LocalDivergence=false,NeverAdvertise=false};
                    }
                    else file=item.Local! with{Version=version,ModifiedBy=ownId,Invalid=false,LocalDivergence=false,NeverAdvertise=false};
                    changes.Add(sync.Sequence(file));
                }
                foreach(var item in confirmed.Candidates)RequireCurrent(item.Remote);
                ct.ThrowIfCancellationRequested();
                sync.Remember(changes);
                lock(gate)foreach(var file in changes)local[file.Name]=file;
            }
            else
            {
                foreach(var item in confirmed.Candidates)
                {
                    try
                    {
                        RequireCurrent(item.Remote);
                        var change=await ReconcileReceiveOnly(sync,item.Local!,item.Remote,
                            SyncthingVersions.Compare(item.Local!.Version,item.Remote.Version),ct,force:true).ConfigureAwait(false);
                        if(change!=null)
                        {
                            sync.Remember(change);lock(gate)local[change.Name]=change;changes.Add(change);
                        }
                    }
                    catch(Exception error)when(!ct.IsCancellationRequested&&error is (IOException or UnauthorizedAccessException or FormatException))
                    {issues.Add(item.View.Name+" · Version could not be restored.");}
                }
            }
        }
        finally{sync.Mutations.Release();}
        if(changes.Count>0)
        {
            try
            {
                ulong ownId=BinaryPrimitives.ReadUInt64BigEndian(SyncthingDeviceId.Parse(View().OwnDevice!));
                await PublishUpdates(ownId,ct).ConfigureAwait(false);published=true;
            }
            catch(Exception error)when(error is IOException or OperationCanceledException or SocketException)
            {issues.Add("The transmission takes place at the next confirmed connection.");}
        }
        return new(Id,request.Action,changes.Count,request.Names.Length-changes.Count,published,issues.ToArray());
    }
    private void RequireCurrent(BepFile incoming)
    {
        Require();
        lock(gate)if(remote.GetValueOrDefault(incoming.Name)?.Revision!=incoming.Revision)
            throw new IOException(I18n.Diagnostic("Syncthing file version has been changed.", "55a5b038a824"));
    }
    private string PartialScope()=>SyncthingPartialFile.Scope(View().OwnDevice??throw new IOException("Own syncthing device ID is missing."),
        review.Folder,directory!,continuous==null?review.DeviceId:null);
    private void RecordReused(long bytes)
    {
        if(bytes>0)Update(old=>old with{CurrentBytes=bytes,ReusedBytes=old.ReusedBytes+bytes});
    }
    private async Task<bool> FetchContinuous(SyncthingContinuous sync,BepFile incoming,string target,BepFile? expected,bool preserve,CancellationToken token)
    {
        if(incoming.Size>review.MaximumBytes)
            throw new IOException(I18n.Diagnostic("The reception limit for this syncthing session has been reached.", "e3b2a4580f4f"));
        string staging=sync.Stage(incoming.Name,PartialScope(),review.ResumePartial),id=Guid.NewGuid().ToString("N");
        string? backup=null;bool created=false,conflictSaved=false;long bytes=0,reused=0;
        var usedSources=new Dictionary<string,SyncthingBlockSource>(StringComparer.Ordinal);
        DateTimeOffset started=DateTimeOffset.UtcNow;string hash;
        try
        {
            Update(old=>old with{Receiving=incoming.Name,CurrentBytes=0,CurrentTotal=incoming.Size});
            await using(var output=await SyncthingPartialFile.Open(staging,incoming,review.ResumePartial,token).ConfigureAwait(false))
            {
                created=true;
                using var partialOffer=review.SharePartial&&shared!=null?shared.PublishTemporary(incoming,output,()=>TemporarySourceAllowed(incoming)):null;
                bytes=reused=output.Bytes;RecordReused(reused);
                if(incoming.Size-bytes>review.MaximumBytes-View().ReceivedBytes)
                    throw new IOException(I18n.Diagnostic("The reception limit for this syncthing session has been reached.", "e3b2a4580f4f"));
                var sources=BlockPeers(incoming);
                int parallel=Math.Clamp(sources.Length,1,4);
                int[] missing=Enumerable.Range(0,incoming.Blocks.Length).Where(number=>!output.HasBlock(number)).ToArray();
                for(int offset=0;offset<missing.Length;offset+=parallel)
                {
                    RequireCurrent(incoming);
                    var batch=missing.Skip(offset).Take(parallel).Select(number=>
                        (Number:number,Task:ReadSharedBlock(incoming,number,sources,token))).ToList();
                    Exception? failure=null;
                    try
                    {
                        while(batch.Count>0)
                        {
                            var finished=await Task.WhenAny(batch.Select(item=>item.Task)).ConfigureAwait(false);
                            var result=batch.First(item=>item.Task==finished);batch.Remove(result);
                            ReceivedBlock received;
                            try{received=await finished.ConfigureAwait(false);}
                            catch(Exception error)when(error is IOException or SocketException or TimeoutException or OperationCanceledException)
                            {failure??=error;continue;}
                            RequireCurrent(incoming);
                            await output.WriteBlock(result.Number,received.Bytes,token).ConfigureAwait(false);
                            if(received.Bytes.Length==0)continue;
                            bytes=output.Bytes;
                            RecordBlockSource(received,received.Bytes.Length,bytes);
                            AddBlockSource(usedSources,received,received.Bytes.Length);
                        }
                    }
                    finally
                    {
                        foreach(var pending in batch)await ((Task)pending.Task).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                    }
                    token.ThrowIfCancellationRequested();
                    if(failure!=null)throw new IOException(I18n.Diagnostic("A syncthing block has not yet been adopted, and successful subblocks remain.", "579b2700366f"),failure);
                }
                hash=await output.Finish(token).ConfigureAwait(false);
            }
            RequireCurrent(incoming);token.ThrowIfCancellationRequested();
            string relative=Path.GetRelativePath(review.SyncDirectory!,target).Replace('\\','/');
            if(!string.Equals(sync.Target(relative,true),target,StringComparison.OrdinalIgnoreCase))
                throw new IOException(I18n.Diagnostic("Syncthing destination path has been changed.", "a03628301dc5"));
            if(expected!=null&&!sync.StillMatches(expected,target,token))
                throw new IOException(I18n.Diagnostic("Syncthing target file has been changed locally.", "720994817021"));
            if(expected is {Deleted:false,Invalid:false,Directory:false}&&File.Exists(target))
            {
                // Keep the displaced version until its block list is checked.
                // If another process edited the file during the final rename,
                // retain that edit as a conflict instead of discarding it.
                backup=sync.ConflictPath(target,expected);
                File.Replace(staging,target,backup,true);created=false;
                if(preserve||!sync.StillMatches(expected,backup,token,sync.KeepVersions,out string? digest))conflictSaved=true;
                else if(sync.KeepVersions)
                {
                    try{RecordVersion(sync.ArchiveVersion(backup,expected,digest!,"replaced",token));backup=null;}
                    catch(Exception error)when(error is IOException or FormatException or UnauthorizedAccessException or System.Text.Json.JsonException)
                    {
                        conflictSaved=true;
                        Update(old=>old with{VersionIssue="Old version was preserved as a conflict file. Check the storage limit or archive."});
                    }
                }
                else{File.Delete(backup);backup=null;}
            }
            else
            {
                File.Move(staging,target,false);created=false;
            }
            try{File.SetLastWriteTimeUtc(target,DateTimeOffset.FromUnixTimeSeconds(incoming.Modified).UtcDateTime.AddTicks(incoming.Nanos/100));}
            catch(ArgumentOutOfRangeException){}
            catch(IOException){}
            history(new(id,"receive",peer.ToString(),review.Folder,started,DateTimeOffset.UtcNow,"received",
                [new LocalSendFileResult(id,relative,bytes,bytes,"received",hash,HashVerified:true)],BlockSources:usedSources.Values.ToArray(),ReusedBytes:reused,
                RoutesUsed:usedSources.Values.Select(source=>source.Route).OfType<SyncthingRoute>().Distinct().ToArray()));
            Update(old=>old with{Receiving=null,ReceivedFiles=old.ReceivedFiles+1,UpdatedFiles=old.UpdatedFiles+1,Issue=null});
            return conflictSaved;
        }
        finally
        {
            if(created&&!review.ResumePartial)try{File.Delete(staging);}catch(IOException){}catch(UnauthorizedAccessException){}
            Update(old=>old with{Receiving=null});
        }
    }
    private void RecordVersion(SyncthingArchiveResult result)
    {
        Update(old=>old with{VersionedFiles=old.VersionedFiles+1,PrunedVersions=old.PrunedVersions+result.Pruned,VersionIssue=result.Issue});
    }
    private async Task ReadLoop(Stream tls,byte[] own,Dictionary<string,HashSet<long>> sent,CancellationToken token)
    {
        while(Allowed()&&!token.IsCancellationRequested)
        {
            using var read=CancellationTokenSource.CreateLinkedTokenSource(token);
            read.CancelAfter(TimeSpan.FromMinutes(3));
            var message=await SyncthingBep.Read(tls,read.Token).ConfigureAwait(false);
            switch(message.Type)
            {
                case SyncthingBep.Cluster:
                    if(!SyncthingBep.ConfirmFolder(message.Data,review.Folder,own,peerId))
                        throw new PeerRejected(I18n.Diagnostic("Syncthing folder release has been cancelled.", "b9d33e00d5dd"));
                    break;
                case SyncthingBep.Index:case SyncthingBep.IndexUpdate:
                    Index(message.Type,message.Data);break;
                case SyncthingBep.Request:
                    await ServeBlock(message.Data,sent,token).ConfigureAwait(false);break;
                case SyncthingBep.Progress:
                    Progress(message.Data);break;
                case SyncthingBep.Response:
                    CompleteBlock(message.Data);break;
                case SyncthingBep.Close:return;
            }
        }
    }
    private async Task Write(int type,byte[] data,CancellationToken token)
    {
        SslStream stream;CancellationToken connectionToken;
        lock(gate)
        {
            stream=channel??throw new IOException(I18n.Diagnostic("Syncthing connection is not available.", "41650094f9b2"));
            connectionToken=connectionStop?.Token??throw new IOException(I18n.Diagnostic("Syncthing connection is not available.", "41650094f9b2"));
        }
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token,stop.Token,connectionToken);deadline.CancelAfter(TimeSpan.FromSeconds(45));
        await writes.WaitAsync(deadline.Token).ConfigureAwait(false);
        try
        {
            Require();deadline.Token.ThrowIfCancellationRequested();
            lock(gate)if(channel!=stream)throw new IOException(I18n.Diagnostic("Syncthing connection has been rebuilt.", "add9cb0cac5f"));
            await SyncthingBep.Write(stream,type,data,deadline.Token).ConfigureAwait(false);
        }
        finally{writes.Release();}
    }
    private void Index(int type,byte[] data)
    {
        if(directory==null)return;
        var message=NearbyWire.Read(data,SyncthingBep.MaximumMessage,8192);
        if(message.String(1,false)!=review.Folder)return;
        if(type==SyncthingBep.IndexUpdate&&!remoteIndex)throw new IOException(I18n.Diagnostic("Syncthing index update without a full index.", "a9a5de5460ef"));
        var update=new Dictionary<string,BepFile?>(StringComparer.Ordinal);
        foreach(byte[] raw in message.Repeated(2))
        {
            try{var item=SyncthingBep.ParseFile(raw,out string name);update[name]=item;}
            catch(FormatException){} // A name that Windows cannot represent is not a transfer offer.
            if(update.Count>4096)throw new IOException(I18n.Diagnostic("Syncthing Index contains too many files.", "793926884e10"));
        }
        lock(gate)
        {
            if(type==SyncthingBep.Index){remote.Clear();remoteIndex=true;}
            foreach(var pair in update)
            {
                if(pair.Value==null||pair.Value.Invalid||continuous==null&&(pair.Value.Directory||pair.Value.Deleted))
                {remote.Remove(pair.Key);continue;}
                remote[pair.Key]=pair.Value;
                if(remote.Count>4096)throw new IOException(I18n.Diagnostic("Syncthing folder contains too many files.", "fbe31b88e947"));
            }
            if(remote.Values.Sum(file=>(long)file.Blocks.Length)>262144)throw new IOException(I18n.Diagnostic("Syncthing folder contains too many file blocks.", "eb1d9d0228e2"));
            status=status with{RemoteFiles=remote.Values.Count(file=>!file.Directory&&!file.Deleted)};
        }
    }
    private void Progress(byte[] raw)
    {
        var message=NearbyWire.Read(raw,SyncthingBep.MaximumMessage,8192);
        if(message.String(1,false)!=review.Folder)return;
        lock(gate)
        {
            foreach(byte[] encoded in message.Repeated(2))
            {
                var update=NearbyWire.Read(encoded,1024*1024,65536);
                string name;
                try{name=LocalSendProtocol.RelativeName(update.String(2)).Normalize(NormalizationForm.FormC);}
                catch(FormatException){continue;}
                long kind=update.Number(1,false),blockSize=update.Number(5,false);
                byte[] version=update.Bytes(3,false);
                if(version.Length==0||version.Length>8192||kind is not (0 or 1)||
                    blockSize!=0&&(blockSize<SyncthingBep.MinimumBlock||blockSize>SyncthingBep.MaximumBlock||
                        (blockSize&(blockSize-1))!=0))throw new IOException(I18n.Diagnostic("Invalid syncthing subblock message.", "e521ad422ba3"));
                var vector=SyncthingVersions.Parse(version);
                if(vector.Count==0)throw new IOException(I18n.Diagnostic("Syncthing subblock message without version vector.", "eab7ba971aaa"));
                byte[] canonical=SyncthingVersions.Encode(vector);
                var indexes=update.RepeatedNumbers(4,65535);
                if(indexes.Any(number=>number is <0 or >=65535)||kind==1&&indexes.Length!=0)
                    throw new IOException(I18n.Diagnostic("Invalid syncthing subblock indices.", "c307c203ebdb"));
                remotePartial.TryGetValue(name,out var existing);
                bool same=existing!=null&&canonical.AsSpan().SequenceEqual(existing.Version);
                if(kind==1)
                {
                    if(same)remotePartial.Remove(name);
                    continue;
                }
                if(existing==null||!same||existing.BlockSize!=0&&blockSize!=0&&existing.BlockSize!=blockSize)
                    existing=new(canonical,(int)blockSize,[]);
                else if(existing.BlockSize==0&&blockSize!=0)existing=existing with{BlockSize=(int)blockSize};
                foreach(long number in indexes)existing.Blocks.Add((int)number);
                remotePartial[name]=existing;
                if(remotePartial.Count>4096||remotePartial.Values.Sum(item=>(long)item.Blocks.Count)>262144)
                    throw new IOException(I18n.Diagnostic("Too many syncthing subblock messages.", "11e7cdbcb096"));
            }
            status=status with{TemporaryFiles=remotePartial.Count,TemporaryBlocks=remotePartial.Values.Sum(item=>item.Blocks.Count)};
        }
    }

    private bool HasTemporary(BepFile file,int? number=null)
    {
        if(!Allowed())return false;
        lock(gate)
        {
            return channel!=null&&connectionStop!=null&&remoteIndex&&remotePartial.TryGetValue(file.Name,out var progress)&&
                (progress.BlockSize==0||progress.BlockSize==file.BlockSize)&&
                SyncthingVersions.Compare(progress.Version,file.Version)==0&&
                (number.HasValue?progress.Blocks.Contains(number.Value):progress.Blocks.Any(index=>index<file.Blocks.Length));
        }
    }

    private async Task ServeBlock(byte[] raw,Dictionary<string,HashSet<long>> sent,CancellationToken token)
    {
        var request=NearbyWire.Read(raw,65536);
        long id=request.Number(1,false),offset=request.Number(4,false),length=request.Number(5,false);
        string name=request.String(3,false);byte[] expected=request.Bytes(6,false);
        if(id<int.MinValue||id>int.MaxValue)return;
        byte[] data=[];int code=2;bool fromTemporary=false;
        if(request.String(2,false)==review.Folder&&request.Number(7,false)==1&&review.SharePartial&&expected.Length==32)
        {
            var temporary=await ReadSharedTemporary(name,offset,length,expected,request.Has(9)?request.Number(9):null,token).ConfigureAwait(false);
            if(temporary!=null){data=temporary;code=0;fromTemporary=true;}
        }
        BepFile? file=null;BepBlock? block=null;
        lock(gate)local.TryGetValue(name,out file);
        if(request.String(2,false)==review.Folder&&file is {Deleted:false,Invalid:false}&&file.Local?.File!=null&&
            (continuous==null||continuous.MayTransfer(name))&&length>=0&&length<=SyncthingBep.MaximumBlock&&
            offset>=0&&(expected.Length==0||expected.Length==32))
        {
            long index=offset/file.BlockSize;
            if(index<file.Blocks.Length)
            {
                var candidate=file.Blocks[(int)index];
                if(candidate.Offset==offset&&candidate.Size==length)block=candidate;
            }
        }
        if(block!=null&&!fromTemporary)
        {
            try
            {
                Require();using var input=LocalShareFiles.Open(file!.Local!.File!,true);
                if(input.Length!=file.Size||System.IO.File.GetLastWriteTimeUtc(input.Name).Ticks!=file.Local.Modified)
                    throw new IOException(I18n.Diagnostic("Syncthing source file has been changed.", "e8eec86ff969"));
                input.Position=offset;data=new byte[block.Size];await input.ReadExactlyAsync(data,token).ConfigureAwait(false);
                byte[] hash=SHA256.HashData(data);
                if(!hash.AsSpan().SequenceEqual(block.Hash)||expected.Length>0&&!hash.AsSpan().SequenceEqual(expected))
                    throw new IOException(I18n.Diagnostic("Syncthing block does not match the index.", "23a3069a2ff3"));
                if(continuous!=null&&!continuous.MayTransfer(name))throw new IOException(I18n.Diagnostic("Syncthing exclusion rules have been changed.", "80c161f44141"));
                code=0;
            }
            catch(IOException){data=[];code=3;}
        }
        var response=NearbyWire.Write(NearbyWire.Integer(1,id),NearbyWire.Data(2,data),NearbyWire.Integer(3,code));
        await Write(SyncthingBep.Response,response,token).ConfigureAwait(false);
        if(code==0)
        {
            if(!sent.TryGetValue(name,out var offsets))sent[name]=offsets=[];
            offsets.Add(offset);Update(old=>old with{SentBytes=old.SentBytes+data.Length,TemporaryServedBytes=old.TemporaryServedBytes+(fromTemporary?data.Length:0)});
        }
    }
    private void CompleteBlock(byte[] raw)
    {
        var response=NearbyWire.Read(raw,SyncthingBep.MaximumMessage);long value=response.Number(1,false);
        if(value<int.MinValue||value>int.MaxValue)return;
        TaskCompletionSource<byte[]>? completion;
        lock(gate){if(!pending.Remove((int)value,out completion))return;}
        if(response.Number(3,false)!=0)completion.TrySetException(new IOException(I18n.Diagnostic("Syncthing counterpart does not provide the block.", "c177306a65a6")));
        else completion.TrySetResult(response.Bytes(2,false));
    }
    private sealed record BlockPeer(SyncthingSession Session,BepFile File,bool Temporary=false);
    private sealed record ReceivedBlock(SyncthingSession Source,SyncthingRoute Route,byte[] Bytes,bool Temporary=false);
    private BlockPeer[] BlockPeers(BepFile incoming)
    {
        var candidates=new List<BlockPeer>{new(this,incoming)};
        if(shared!=null)
            foreach(var session in shared.Peers().Where(peer=>peer.Id!=Id).OrderBy(peer=>peer.Id,StringComparer.Ordinal))
                if(session.FindMatchingFile(incoming) is {} file)candidates.Add(new(session,file));
                else if(session.HasTemporary(incoming))candidates.Add(new(session,incoming,true));
        return candidates.ToArray();
    }
    private BepFile? FindMatchingFile(BepFile incoming)
    {
        BepFile? file;lock(gate)
        {
            if(channel==null||connectionStop==null||!remoteIndex)return null;
            file=remote.GetValueOrDefault(incoming.Name);
        }
        if(file is not {Directory:false,Deleted:false,Invalid:false}||file.Size!=incoming.Size||
            file.BlockSize!=incoming.BlockSize||file.Blocks.Length!=incoming.Blocks.Length||!Allowed())return null;
        return SyncthingContinuous.Same(file,incoming)?file:null;
    }
    private async Task<ReceivedBlock> ReadSharedBlock(BepFile incoming,int number,BlockPeer[] sources,CancellationToken token)
    {
        var block=incoming.Blocks[number];
        if(block.Size==0)return new(this,Volatile.Read(ref activeRoute).View,[]);
        Exception? last=null;
        for(int attempt=0;attempt<sources.Length;attempt++)
        {
            var source=sources[(number+attempt)%sources.Length];
            try
            {
                RequireCurrent(incoming);
                if(source.Temporary&&!source.Session.HasTemporary(incoming,number))continue;
                return await source.Session.ReadConfirmedBlock(source.File,block,number,token,source.Temporary).ConfigureAwait(false);
            }
            catch(Exception error)when(error is IOException or SocketException or TimeoutException or OperationCanceledException)
            {
                token.ThrowIfCancellationRequested();
                RequireCurrent(incoming);last=error;
            }
        }
        throw new IOException(I18n.Diagnostic("No confirmed syncthing device provided the expected file block.", "74eac1afc81d"),last);
    }
    private async Task<ReceivedBlock> ReadConfirmedBlock(BepFile file,BepBlock block,int number,CancellationToken token,bool temporary=false)
    {
        if(temporary){if(!HasTemporary(file,number))throw new IOException(I18n.Diagnostic("The announced syncthing subblock is no longer available.", "1ff4064b2eb4"));}
        else RequireCurrent(file);
        CancellationToken connection;SyncthingRoute route;
        lock(gate)
        {
            connection=connectionStop?.Token??throw new IOException(I18n.Diagnostic("Syncthing block source is separate.", "09a556232974"));
            route=status.ActiveRoute??throw new IOException(I18n.Diagnostic("Syncthing block route is not yet confirmed.", "4cf0f6d1ee8c"));
        }
        using var scope=CancellationTokenSource.CreateLinkedTokenSource(token,stop.Token,connection);
        byte[] data=block.Size==0?[]:await RequestBlock(file,block,number,scope.Token,temporary).ConfigureAwait(false);
        scope.Token.ThrowIfCancellationRequested();
        if(!temporary)RequireCurrent(file);
        return new(this,route,data,temporary);
    }
    private static string BlockSourceKey(string device,SyncthingRoute? route)=>device+"|"+route?.AdapterId+"|"+route?.Adapter+"|"+route?.Peer+"|"+route?.Port;
    private void RecordBlockSource(ReceivedBlock source,int count,long completed)
    {
        Update(old=>
        {
            var sources=(old.BlockSources??[]).ToDictionary(item=>BlockSourceKey(item.DeviceId,item.Route),StringComparer.Ordinal);
            AddBlockSource(sources,source,count);
            return old with{CurrentBytes=completed,ReceivedBytes=old.ReceivedBytes+count,BlockSources=sources.Values.ToArray()};
        });
    }
    private static void AddBlockSource(Dictionary<string,SyncthingBlockSource> sources,ReceivedBlock source,int count)
    {
        string key=BlockSourceKey(source.Source.review.DeviceId,source.Route);
        var entry=sources.GetValueOrDefault(key)??new(source.Source.review.DeviceId,source.Route.Peer,0,0,source.Route);
        sources[key]=entry with{Bytes=entry.Bytes+count,Blocks=entry.Blocks+1,TemporaryBytes=entry.TemporaryBytes+(source.Temporary?count:0)};
    }
    private async Task<byte[]> RequestBlock(BepFile file,BepBlock block,int number,CancellationToken token,bool temporary=false)
    {
        long previous;
        do
        {
            previous=Interlocked.Read(ref reservedBlockBytes);
            if(block.Size>review.MaximumBytes-previous)throw new IOException(I18n.Diagnostic("The receiving limit of the confirmed syncthing block source has been reached.", "be1d16f2d7bf"));
        }
        while(Interlocked.CompareExchange(ref reservedBlockBytes,previous+block.Size,previous)!=previous);
        bool verified=false;
        int id=Interlocked.Increment(ref requestId);var completion=new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock(gate)pending.Add(id,completion);
        try
        {
            await Write(SyncthingBep.Request,NearbyWire.Write(NearbyWire.Integer(1,id),NearbyWire.Text(2,review.Folder),NearbyWire.Text(3,file.Name),
                NearbyWire.Integer(4,block.Offset),NearbyWire.Integer(5,block.Size),NearbyWire.Data(6,block.Hash),NearbyWire.Integer(7,temporary?1:0),NearbyWire.Integer(9,number)),token).ConfigureAwait(false);
            byte[] data=await completion.Task.WaitAsync(TimeSpan.FromSeconds(45),token).ConfigureAwait(false);
            if(data.Length!=block.Size||!SHA256.HashData(data).AsSpan().SequenceEqual(block.Hash))throw new IOException("Syncthing block check failed.");
            verified=true;
            Update(old=>old with{VerifiedTransportBytes=old.VerifiedTransportBytes+data.Length});
            return data;
        }
        finally
        {
            lock(gate)pending.Remove(id);
            if(!verified)Interlocked.Add(ref reservedBlockBytes,-block.Size);
        }
    }
    private static SyncthingFile FileView(BepFile file)=>new(file.Name,file.Size,file.Blocks.Length,
        DateTimeOffset.FromUnixTimeSeconds(file.Modified).AddTicks(file.Nanos/100),file.Revision);
    internal SyncthingFile[] Files(){lock(gate)return remote.Values.Where(file=>!file.Directory&&!file.Deleted&&!file.Invalid).OrderBy(file=>file.Name,StringComparer.Ordinal).Select(FileView).ToArray();}
    private (SyncthingReceiveReview View,BepFile[] Files) ReviewReceive(SyncthingReceiveRequest request)
    {
        if(continuous!=null)throw new IOException(I18n.Diagnostic("The folder is automatically synchronized.", "e0be3f4188f8"));
        if(request.Session!=Id||directory==null||View().State!="connected")throw new IOException(I18n.Diagnostic("Syncthing reception is not connected.", "bbc8d57e1ddd"));
        if(request.Files.Length is <1 or >32||request.Files.Distinct(StringComparer.Ordinal).Count()!=request.Files.Length)
            throw new FormatException(I18n.Diagnostic("Select up to 32 syncthing files.", "5450dd253275"));
        BepFile[] files;lock(gate)files=request.Files.Select(name=>remote.GetValueOrDefault(name)??throw new IOException(I18n.Diagnostic("Syncthing file is no longer available.", "f9d0f88b2618"))).ToArray();
        long total=0;
        foreach(var file in files)
        {
            if(file.Size>review.MaximumBytes-total)throw new IOException(I18n.Diagnostic("Syncthing file selection exceeds the receiving limit.", "eb6db48e5477"));
            total+=file.Size;
        }
        string revision=Convert.ToHexStringLower(SHA256.HashData(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new{Session=Id,Directory=directory,
            Files=files.Select(file=>new{file.Name,file.Revision}).ToArray()},Storage.Json)));
        return(new(revision,Id,review.DeviceId,review.Folder,files.Select(FileView).ToArray(),total),files);
    }
    internal SyncthingReceiveReview Preview(SyncthingReceiveRequest request)=>ReviewReceive(request).View;
    private async Task<CancellationToken> WaitForFile(BepFile file,CancellationToken token)
    {
        DateTimeOffset? indexWait=null;
        while(Allowed())
        {
            token.ThrowIfCancellationRequested();
            lock(gate)
            {
                if(status.State=="connected"&&remoteIndex&&localIndexReady&&connectionStop is {} connected&&!connected.IsCancellationRequested)
                {
                    if(remote.TryGetValue(file.Name,out var current))
                    {
                        if(current.Revision!=file.Revision)throw new IOException(I18n.Diagnostic("Syncthing file version has been changed.", "bd53e6d8d54e"));
                        return connected.Token;
                    }
                    // The peer may send an empty full index followed by batches.
                    indexWait??=DateTimeOffset.UtcNow;
                    if(DateTimeOffset.UtcNow-indexWait.Value>TimeSpan.FromSeconds(30))
                        throw new IOException(I18n.Diagnostic("The previously confirmed file is missing from the new Syncthing index.", "d5d56f83bb9f"));
                }
                else indexWait=null;
            }
            await Task.Delay(300,token).ConfigureAwait(false);
        }
        throw new OperationCanceledException(stop.Token);
    }
    internal async Task<bool> Receive(SyncthingReceiveRequest request,CancellationToken token)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm syncthing file selection.", "24820de2774b"));
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(token,stop.Token);var ct=linked.Token;
        if(!await receives.WaitAsync(0,ct).ConfigureAwait(false))throw new IOException(I18n.Diagnostic("Syncthing file reception is already running.", "4215fb71ed6e"));
        string id=Guid.NewGuid().ToString("N"),outcome="failed";DateTimeOffset started=DateTimeOffset.UtcNow;var results=new List<LocalSendFileResult>();string? issue=null;
        long reused=0;var usedSources=new Dictionary<string,SyncthingBlockSource>(StringComparer.Ordinal);
        try
        {
            var draft=ReviewReceive(request);
            if(request.Revision!=draft.View.Revision)throw new FormatException(I18n.Diagnostic("Syncthing index has been changed. Check file selection again.", "7da8a9ad50c3"));
            if(LocalShareFiles.ValidateLocalOutputDirectory(directory!)!=directory||!Directory.Exists(directory))
                throw new IOException(I18n.Diagnostic("Syncthing reception folder is not available.", "4bba885cb0f1"));
            foreach(BepFile file in draft.Files)
            {
                string temporary=SyncthingPartialFile.Name(directory!,PartialScope(),file.Name,review.ResumePartial);
                bool created=false,firstOpen=true;long bytes=0;
                try
                {
                    while(true)
                    {
                        var connection=await WaitForFile(file,ct).ConfigureAwait(false);
                        using var transfer=CancellationTokenSource.CreateLinkedTokenSource(ct,connection);
                        var attempt=transfer.Token;
                        try
                        {
                            string hash;
                            Update(old=>old with{Receiving=file.Name,CurrentBytes=bytes,CurrentTotal=file.Size});
                            await using(var output=await SyncthingPartialFile.Open(temporary,file,review.ResumePartial,attempt).ConfigureAwait(false))
                            {
                                created=true;
                                bytes=output.Bytes;
                                if(firstOpen){reused+=bytes;RecordReused(bytes);firstOpen=false;}
                                else Update(old=>old with{CurrentBytes=bytes});
                                if(file.Size-bytes>review.MaximumBytes-View().ReceivedBytes)
                                    throw new IOException(I18n.Diagnostic("The reception limit for this syncthing session has been reached.", "e3b2a4580f4f"));
                                for(int i=0;i<file.Blocks.Length;i++)
                                {
                                    if(output.HasBlock(i))continue;
                                    var result=await ReadConfirmedBlock(file,file.Blocks[i],i,attempt).ConfigureAwait(false);
                                    await output.WriteBlock(i,result.Bytes,attempt).ConfigureAwait(false);bytes=output.Bytes;
                                    if(result.Bytes.Length>0)
                                    {
                                        RecordBlockSource(result,result.Bytes.Length,bytes);
                                        AddBlockSource(usedSources,result,result.Bytes.Length);
                                    }
                                }
                                hash=await output.Finish(attempt).ConfigureAwait(false);
                            }
                            RequireCurrent(file);attempt.ThrowIfCancellationRequested();
                            var published=publish(temporary,new(Guid.NewGuid().ToString("N"),file.Name,bytes,LocalSendProtocol.FileType(file.Name),null),hash,attempt);
                            created=false;results.Add(published);Update(old=>old with{ReceivedFiles=old.ReceivedFiles+1});
                            break;
                        }
                        catch(Exception error)when(review.Reconnect&&review.ResumePartial&&!ct.IsCancellationRequested&&
                            error is (IOException or OperationCanceledException or SocketException)&&
                            (connection.IsCancellationRequested||!link.Available()||error is SocketException||error.InnerException is SocketException))
                        {
                            CancellationTokenSource? interrupted;
                            lock(gate)interrupted=connectionStop is {} current&&current.Token==connection?current:null;
                            if(interrupted!=null)try{await interrupted.CancelAsync().ConfigureAwait(false);}catch(ObjectDisposedException){}
                            Update(old=>old with{Receiving=file.Name,Issue="Tested subblocks are retained. Wait for the confirmed counter-station."});
                        }
                    }
                }
                finally{if(created&&!review.ResumePartial)try{System.IO.File.Delete(temporary);}catch(IOException){}catch(UnauthorizedAccessException){}}
            }
            outcome="received";return true;
        }
        catch(OperationCanceledException){outcome="cancelled";issue="Syncthing file reception ended.";throw;}
        catch(Exception error)when(error is not OutOfMemoryException){issue=error is IOException or FormatException?TvLibrary.Title(error.Message,180):"Syncthing file reception failed.";throw;}
        finally
        {
            if(results.Count>0&&outcome!="received")outcome="partial";
            history(new(id,"receive",peer.ToString(),review.Folder,started,DateTimeOffset.UtcNow,outcome,results.ToArray(),issue,
                BlockSources:usedSources.Values.ToArray(),ReusedBytes:reused,
                RoutesUsed:usedSources.Values.Select(source=>source.Route).OfType<SyncthingRoute>().Distinct().ToArray()));
            Update(old=>old with{Receiving=null,Issue=issue??old.Issue});receives.Release();
        }
    }
    public async ValueTask DisposeAsync()
    {
        if(Interlocked.Exchange(ref disposed,1)!=0)return;
        await stop.CancelAsync().ConfigureAwait(false);await work.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await guard.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await receives.WaitAsync().ConfigureAwait(false);receives.Release();await writes.WaitAsync().ConfigureAwait(false);writes.Release();
        continuous?.Dispose();stop.Dispose();
    }
}
