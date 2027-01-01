using System.Net;
using System.Net.Sockets;

namespace MultiTunnelDL.Core;

public sealed record HuaweiReceiveRequest(string Adapter,string Sender,string Directory,string Name="MultiTunnelDL",int Port=0,
    int Minutes=10,long MaximumBytes=1073741824,string? Fingerprint=null,bool Discovery=true,string? AdapterId=null,
    string? Revision=null,bool Confirm=false);
public sealed record HuaweiReceiveReview(string Revision,string Adapter,string Sender,int Port,int Minutes,long MaximumBytes,
    string? Fingerprint,bool Discovery);
public sealed record HuaweiIncomingOffer(string Revision,string Fingerprint,int Count,long Bytes);
public sealed record HuaweiReceiveStatus(string? Id=null,string State="idle",string? Sender=null,string? Adapter=null,int Port=0,
    DateTimeOffset? Until=null,HuaweiIncomingOffer? Offer=null,string[]? Names=null,long Bytes=0,int Completed=0,string? Issue=null);
public sealed record HuaweiReceiveApproval(string Id,string Revision,string Fingerprint,bool Accept,bool Confirm);

public sealed partial class Engine
{
    private sealed record HuaweiReceiveDraft(LocalLink Link,IPAddress Peer,string Directory,string Name,string Profile,HuaweiReceiveReview View);
    private sealed class HuaweiReceiveOperation(string id,CancellationTokenSource cancellation,Socket listener)
    {
        internal readonly string Id=id;
        internal readonly CancellationTokenSource Stop=cancellation;
        internal readonly Socket Listener=listener;
        internal readonly TaskCompletionSource<bool> Approval=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Task? Work;
    }
    private HuaweiReceiveOperation? huaweiReceive;
    private HuaweiReceiveStatus huaweiReceiveStatus=new();

    private static HuaweiReceiveDraft ReviewHuaweiReceive(State state,HuaweiReceiveRequest request)
    {
        TvLibrary.Require();
        if(!NetworkPermits(state.Settings,"https","fetch")||request.Discovery&&!NetworkPermits(state.Settings,"https","offer"))
            throw new IOException(I18n.Diagnostic("Huawei share reception or visibility is blocked.", "46aab9ab6464"));
        var link=LocalLink.Select(request.Adapter,request.AdapterId);
        var peer=link.Peer(request.Sender);
        if(link.IsIpv6||request.Port is <0 or >65535||request.Minutes is <1 or >120||request.MaximumBytes is <1 or >137438953472L)
            throw new FormatException(I18n.Diagnostic("Check local IPv4 adapter, Huawei transmitter, reception time and storage limit.", "1fcacce40b92"));
        string directory=LocalShareFiles.ValidateLocalOutputDirectory(request.Directory);
        if(!Directory.Exists(directory))throw new FormatException(I18n.Diagnostic("Select an existing local reception folder.", "b6a7a14391f2"));
        string name=TvLibrary.Title(request.Name,60);
        if(name.Length==0)throw new FormatException(I18n.Diagnostic("Enter a device name.", "a9972feb1c7f"));
        string? fingerprint=HuaweiFingerprint(request.Fingerprint);
        string revision=BroadcastRevision(new{Profile=Storage.Root,Link=link.View,Peer=peer.ToString(),Directory=directory,
            Name=name,request.Port,request.Minutes,request.MaximumBytes,Fingerprint=fingerprint,request.Discovery});
        return new(link,peer,directory,name,Storage.Root,new(revision,link.View.Address,peer.ToString(),request.Port,
            request.Minutes,request.MaximumBytes,fingerprint,request.Discovery));
    }

    public HuaweiReceiveReview PreviewHuaweiReceive(HuaweiReceiveRequest request)
    {lock(gate)return ReviewHuaweiReceive(state,request).View;}
    public HuaweiReceiveStatus HuaweiReceiveCurrent()
    {TvLibrary.Require();lock(gate)return huaweiReceiveStatus;}

    public HuaweiReceiveStatus StartHuaweiReceive(HuaweiReceiveRequest request)
    {
        if(offlineFixture)throw new IOException(I18n.Diagnostic("Huawei Share is off in offline mode.", "d9438060fb83"));
        OfflineTestGuard.RequireLive("Huawei-Share-Dateiempfang");
        lock(gate)
        {
            var draft=ReviewHuaweiReceive(state,request);
            if(!request.Confirm||draft.View.Revision!=request.Revision)
                throw new FormatException(I18n.Diagnostic("Huawei share receiving clearance confirmed again.", "c370f854c69c"));
            if(huaweiReceive!=null)throw new IOException(I18n.Diagnostic("There is already a Huawei share reception.", "6777bba4bf3e"));
            var listener=draft.Link.ListenTcp(draft.View.Port);
            var stop=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            stop.CancelAfter(TimeSpan.FromMinutes(draft.View.Minutes));
            var operation=new HuaweiReceiveOperation(Guid.NewGuid().ToString("N"),stop,listener);
            huaweiReceive=operation;
            huaweiReceiveStatus=new(operation.Id,"listening",draft.View.Sender,draft.View.Adapter,
                ((IPEndPoint)listener.LocalEndPoint!).Port,DateTimeOffset.UtcNow.AddMinutes(draft.View.Minutes));
            operation.Work=Task.Run(()=>RunHuaweiReceive(operation,draft));
            return huaweiReceiveStatus;
        }
    }

    public bool ApproveHuaweiReceive(HuaweiReceiveApproval request)
    {
        TvLibrary.Require();
        lock(gate)
        {
            if(!request.Confirm||huaweiReceive==null||huaweiReceive.Id!=request.Id||huaweiReceiveStatus.State!="approval"||
                huaweiReceiveStatus.Offer is not {} offer||offer.Revision!=request.Revision||
                HuaweiFingerprint(request.Fingerprint)!=offer.Fingerprint)
                throw new FormatException(I18n.Diagnostic("Confirm the current Huawei file offering and device key.", "bb94f6413899"));
            return huaweiReceive.Approval.TrySetResult(request.Accept);
        }
    }

    public bool StopHuaweiReceive(LocalSendStop request)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Huawei file reception end confirm.", "2a997b595858"));
        HuaweiReceiveOperation? operation;
        lock(gate)operation=huaweiReceive?.Id==request.Id?huaweiReceive:null;
        if(operation==null)return false;
        try{operation.Stop.Cancel();return true;}
        catch(ObjectDisposedException){return false;}
    }

    private async Task RunHuaweiReceive(HuaweiReceiveOperation operation,HuaweiReceiveDraft draft)
    {
        var token=operation.Stop.Token;
        var started=DateTimeOffset.UtcNow;
        var results=new List<LocalSendFileResult>();
        string stateName="failed";
        string? issue=null,fingerprint=null;
        bool allowed()=>!token.IsCancellationRequested&&!LocalUsers.Locked&&Storage.Root==draft.Profile&&
            AllowsNetworkAction("https","fetch")&&draft.Link.Available()&&(!draft.View.Discovery||AllowsNetworkAction("https","offer"));
        void Change(Func<HuaweiReceiveStatus,HuaweiReceiveStatus> change)
        {lock(gate)if(huaweiReceive==operation)huaweiReceiveStatus=change(huaweiReceiveStatus);}
        using var guard=CancellationTokenSource.CreateLinkedTokenSource(token);
        var watcher=Task.Run(async()=>
        {
            try
            {
                while(!guard.IsCancellationRequested&&allowed())await Task.Delay(750,guard.Token).ConfigureAwait(false);
                if(!guard.IsCancellationRequested)await operation.Stop.CancelAsync().ConfigureAwait(false);
            }
            catch(OperationCanceledException){}
        },CancellationToken.None);
        try
        {
            if(!allowed())throw new IOException(I18n.Diagnostic("Huawei Receipt Release is not available.", "42aa196e7813"));
            using var identity=HuaweiShareIdentity.Load();
            using var advertising=CancellationTokenSource.CreateLinkedTokenSource(token);
            Task? advertise=null;
            if(draft.View.Discovery)
            {
                int port=((IPEndPoint)operation.Listener.LocalEndPoint!).Port;
                advertise=Task.Run(async()=>
                {
                    try{await HuaweiDiscovery.Announce(draft.Link,draft.Peer,port,identity,draft.Name,allowed,advertising.Token).ConfigureAwait(false);}
                    catch(OperationCanceledException){}
                    catch(Exception error)when(error is IOException or SocketException or UnauthorizedAccessException)
                    {Change(current=>current with{Issue="Visibility: "+TvLibrary.Title(error.Message,160)});}
                },CancellationToken.None);
            }
            NetworkStream stream;
            try{stream=await draft.Link.AcceptTcp(operation.Listener,draft.Peer,token).ConfigureAwait(false);}
            finally
            {
                await advertising.CancelAsync().ConfigureAwait(false);
                if(advertise!=null)await advertise.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
            using(stream)
            {
                operation.Listener.Dispose();
                Change(current=>current with{State="connecting",Issue=null});
                async Task<bool> Approve(HuaweiShareReceiver.Offer remote,CancellationToken cancellation)
                {
                    fingerprint=remote.Fingerprint;
                    var offer=new HuaweiIncomingOffer(BroadcastRevision(new{draft.View.Revision,operation.Id,remote.Fingerprint,remote.Count,remote.Bytes}),
                        remote.Fingerprint,remote.Count,remote.Bytes);
                    Change(current=>current with{State="approval",Offer=offer});
                    bool accepted=await operation.Approval.Task.WaitAsync(TimeSpan.FromSeconds(60),cancellation).ConfigureAwait(false);
                    if(accepted&&allowed())Change(current=>current with{State="negotiating"});
                    return accepted&&allowed();
                }
                await HuaweiShareReceiver.Receive(stream,draft.Link,draft.Peer,identity,draft.Name,draft.Directory,draft.View.Fingerprint,
                    draft.View.MaximumBytes,Approve,names=>Change(current=>current with{State="receiving",Names=names}),
                    (staging,file,hash,ct)=>PublishPrivateReceivedFile(draft.Profile,draft.Directory,staging,file,hash,null,"huawei-share","Huawei Share",ct),
                    bytes=>Change(current=>current with{Bytes=bytes}),result=>
                    {
                        results.Add(result);Change(current=>current with{Completed=results.Count});
                    },token).ConfigureAwait(false);
                stateName="received";
            }
        }
        catch(OperationCanceledException){stateName=token.IsCancellationRequested?"cancelled":"failed";issue="Huawei reception has been terminated or reached its time limit.";}
        catch(Exception error)when(error is not OutOfMemoryException){issue=TvLibrary.Title(error.Message,240);}
        finally
        {
            operation.Listener.Dispose();
            await guard.CancelAsync().ConfigureAwait(false);
            await watcher.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if(stateName!="received"&&results.Count>0)stateName="partial";
            lock(gate)
            {
                if(huaweiReceive==operation)
                {
                    huaweiReceive=null;
                    huaweiReceiveStatus=huaweiReceiveStatus with{State=stateName,Offer=null,Issue=issue};
                    if(!LocalUsers.Locked&&Storage.Root==draft.Profile&&fingerprint!=null)
                    {
                        var receipt=new HuaweiShareReceipt(operation.Id,draft.View.Sender,fingerprint,started,DateTimeOffset.UtcNow,
                            stateName,results.ToArray(),issue,"receive");
                        _=TrySaveBoundedHistory(state.HuaweiShareHistory,receipt,128,value=>state.HuaweiShareHistory=value);
                    }
                }
            }
            operation.Stop.Dispose();
        }
    }

    private async Task FinishHuaweiReceive()
    {
        Task? pending;
        lock(gate)pending=huaweiReceive?.Work;
        if(pending!=null)await pending.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }
}
