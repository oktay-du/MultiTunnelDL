using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    private LocalSendReceiver? nearbyReceiver;
    private readonly SemaphoreSlim nearbyReceiveActions=new(1,1);
    private sealed record NearbyReceiveDraft(LocalSendReceiveReview View,LocalSendProtocol.Endpoint[] Endpoints,string Directory,
        string? SenderFingerprint,string Profile);
    private static NearbyReceiveDraft ReviewReceive(State state,LocalSendReceiveRequest request)
    {
        TvLibrary.Require();
        if(!NetworkPermits(state.Settings,"https","fetch"))throw new IOException(I18n.Diagnostic("File reception is locked in the network functions.", "9687d87a44e2"));
        var endpoint=LocalSendProtocol.ReviewEndpoint(new(request.Adapter,request.Sender,request.Port,request.AdapterId));
        if(request.Alternatives is {Length:>3})throw new FormatException(I18n.Diagnostic("Select a maximum of four LocalSend reception paths.", "3db33664e9b0"));
        var endpoints=new[]{endpoint}.Concat((request.Alternatives??[]).Select(route=>
            LocalSendProtocol.ReviewEndpoint(new(route.Adapter,route.Sender,route.Port,route.AdapterId)))).ToArray();
        if(endpoints.GroupBy(route=>(route.Adapter,route.Port)).Any(group=>group.Count()>1))
            throw new FormatException(I18n.Diagnostic("Select one transmitter for each receiving address and port.", "6b411a66b4e0"));
        if(request.Minutes is <1 or >120 || request.MaximumBytes is <1 or >137438953472L)
            throw new FormatException(I18n.Diagnostic("Select the reception time from 1 to 120 minutes and the storage limit up to 128 GiB.", "f1256cf71c16"));
        string folder=LocalShareFiles.ValidateLocalOutputDirectory(request.Directory);
        if(!Directory.Exists(folder))throw new IOException(I18n.Diagnostic("The selected receiving folder is not available.", "714e33a454e6"));
        var drive=new DriveInfo(Path.GetPathRoot(folder)!);
        if(drive.AvailableFreeSpace<request.MaximumBytes)throw new IOException(I18n.Diagnostic("The reception limit is higher than the free memory.", "d597c3ed449c"));
        string? fingerprint=string.IsNullOrWhiteSpace(request.SenderFingerprint)?null:LocalSendProtocol.Pin(request.SenderFingerprint);
        string profile=Storage.Root;
        var routes=endpoints.Select(route=>route.ReceiveView).ToArray();
        string revision=TvLibrary.Hash(JsonSerializer.Serialize(new{Profile=profile,Routes=routes,
            Folder=folder,request.Minutes,request.MaximumBytes,request.RequirePin,request.Resume,
            SenderFingerprint=fingerprint},Storage.Json));
        return new(new(revision,endpoint.Adapter.ToString(),endpoint.Receiver.ToString(),endpoint.Port,request.Minutes,
            request.MaximumBytes,request.RequirePin,fingerprint!=null,routes,request.Resume),endpoints,folder,fingerprint,profile);
    }
    public static LocalSendReceiveReview SavedNearbyReceive(LocalSendReceiveRequest request)=>ReviewReceive(Storage.Read(),request).View;
    public LocalSendReceiveReview PreviewNearbyReceive(LocalSendReceiveRequest request)
    {
        lock(gate)return ReviewReceive(state,request).View;
    }
    public async Task<LocalSendReceiveStart> StartNearbyReceive(LocalSendReceiveRequest request,CancellationToken token)
    {
        if(offlineFixture)throw new IOException(I18n.Diagnostic("Home network reception is off in offline mode.", "78c1814ef6bf"));
        TvLibrary.Require();
        await nearbyReceiveActions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            NearbyReceiveDraft reviewed;
            LocalSendReceiver? previous;
            lock(gate)
            {
                reviewed=ReviewReceive(state,request);
                if(!request.Confirm || request.Revision!=reviewed.View.Revision)
                    throw new FormatException(I18n.Diagnostic("Re-check and confirm the release of the receiver.", "fe72eda34ac0"));
                previous=nearbyReceiver;
                if(previous?.Active==true)throw new IOException(I18n.Diagnostic("There is already a LocalSend reception.", "ebc390948228"));
                nearbyReceiver=null;
            }
            if(previous!=null)await previous.DisposeAsync().ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            bool Allowed()=>!LocalUsers.Locked && Storage.Root==reviewed.Profile && !lifetime.IsCancellationRequested &&
                AllowsNetworkAction("https","fetch");
            var endpoints=reviewed.Endpoints.Select(route=>route.Bind()).ToArray();
            if(endpoints.GroupBy(route=>(route.Adapter,route.Port)).Any(group=>group.Count()>1))
                throw new FormatException(I18n.Diagnostic("Select one transmitter for each receiving address and port.", "6b411a66b4e0"));
            var created=new LocalSendReceiver(endpoints,reviewed.Directory,request.MaximumBytes,request.Minutes,request.RequirePin,request.Resume,
                reviewed.SenderFingerprint,Allowed,(staging,file,hash,verified,ct)=>PublishNearby(reviewed,staging,file,hash,verified,ct),
                receipt=>
                {
                    lock(gate)
                        if(!LocalUsers.Locked && Storage.Root==reviewed.Profile)
                            _=TrySaveBoundedHistory(state.LocalSendHistory,receipt,128,value=>state.LocalSendHistory=value);
                },lifetime.Token);
            try
            {
                token.ThrowIfCancellationRequested();
                lock(gate)
                {
                    TvLibrary.Require(reviewed.Profile);
                    if(!Allowed())throw new IOException(I18n.Diagnostic("The home network reception was revoked.", "1a8766364081"));
                    nearbyReceiver=created;
                }
                return created.StartView;
            }
            catch{await created.DisposeAsync().ConfigureAwait(false);throw;}
        }
        finally{nearbyReceiveActions.Release();}
    }
    public LocalSendReceiveStatus NearbyReceiveStatus()
    {
        TvLibrary.Require();
        LocalSendReceiver? receiver;
        lock(gate)receiver=nearbyReceiver;
        return receiver?.View()??new();
    }
    public bool ApproveNearbyReceive(LocalSendReceiveApproval request)
    {
        TvLibrary.Require();
        LocalSendReceiver? receiver;
        lock(gate)receiver=nearbyReceiver;
        return receiver?.Approve(request)??throw new FormatException(I18n.Diagnostic("There is no file login.", "5fe7b9355cc9"));
    }
    public async Task<bool> StopNearbyReceive(LocalSendStop request,CancellationToken token)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the stop of home network reception.", "cb561564f0c4"));
        await nearbyReceiveActions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            LocalSendReceiver? receiver;
            lock(gate)
            {
                receiver=nearbyReceiver;
                if(receiver?.Id!=request.Id)return false;
                nearbyReceiver=null;
            }
            await receiver!.DisposeAsync().ConfigureAwait(false);return true;
        }
        finally{nearbyReceiveActions.Release();}
    }
    private async Task FinishNearbyReceive()
    {
        await nearbyReceiveActions.WaitAsync().ConfigureAwait(false);
        try
        {
            LocalSendReceiver? receiver;
            lock(gate){receiver=nearbyReceiver;nearbyReceiver=null;}
            if(receiver!=null)await receiver.DisposeAsync().ConfigureAwait(false);
        }
        finally{nearbyReceiveActions.Release();}
    }
    private LocalSendFileResult PublishNearby(NearbyReceiveDraft reviewed,string staging,LocalSendIncomingFile file,string hash,bool verified,CancellationToken token)
        =>PublishPrivateReceivedFile(reviewed.Profile,reviewed.Directory,staging,file,hash,verified,"localsend","LocalSend",token);
    private LocalSendFileResult PublishPrivateReceivedFile(string profile,string directory,string staging,LocalSendIncomingFile file,string hash,
        bool? verified,string kind,string source,CancellationToken token,bool renameOnConflict=true,bool requiresNetwork=true)
    {
        lock(gate)
        {
            TvLibrary.Require(profile);if(requiresNetwork)RequireNetworkAction("https","fetch");token.ThrowIfCancellationRequested();
            if(LocalShareFiles.ValidateLocalOutputDirectory(directory)!=directory)
                throw new IOException(I18n.Diagnostic("The reception folder has been changed.", "ece7d1ba186c"));
            string relative=LocalSendProtocol.RelativeName(file.Name);
            string[] segments=relative.Split('/');
            string targetFolder=directory;
            foreach(string segment in segments.Take(segments.Length-1))
            {
                token.ThrowIfCancellationRequested();
                targetFolder=LocalShareFiles.ValidateLocalOutputDirectory(Path.Combine(targetFolder,segment));
                Directory.CreateDirectory(targetFolder);
                LocalShareFiles.ValidatePath(targetFolder);
            }
            token.ThrowIfCancellationRequested();
            string saved=FinishDownload(staging,targetFolder,segments[^1],renameOnConflict?"rename":"skip");
            string savedName=Path.GetRelativePath(directory,saved).Replace('\\','/');
            string id=Guid.NewGuid().ToString("N")[..12];
            var job=new DownloadItem(id,kind+"-completed:"+id,source)
            {
                Kind=kind,Status="Finished",File=saved,Bytes=file.Bytes,Total=file.Bytes,OwnedOutput=true,
                CompletedAt=DateTimeOffset.UtcNow,SearchSource=source+(kind=="apple-usb"?" · USB":" · Home network")
            };
            if(kind=="apple-usb")job.Checksum=new("SHA256",hash.ToUpperInvariant(),null,DateTimeOffset.UtcNow);
            var events=state.TaskEvents.ToArray();long sequence=state.TaskEventSequence;
            state.Jobs.Add(job);TaskEvent(job,"created");TaskEvent(job,"finished");
            try
            {
                Storage.Save(state);
                return new(file.Id,savedName,file.Bytes,file.Bytes,"received",hash,id,verified);
            }
            catch(Exception error)when(error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                state.Jobs.Remove(job);state.TaskEvents.Clear();state.TaskEvents.AddRange(events);state.TaskEventSequence=sequence;
                return new(file.Id,savedName,file.Bytes,file.Bytes,"saved-unindexed",hash,HashVerified:verified);
            }
        }
    }
}
