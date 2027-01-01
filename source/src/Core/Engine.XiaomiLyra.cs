using System.Net;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

public sealed record XiaomiLyraIdentityImport(string Directory,bool Confirm);
public sealed record XiaomiLyraIdentityForget(int DeviceType,bool Confirm);
public sealed record XiaomiLyraSendRequest(string Adapter,string Receiver,int Port,string[]? Items=null,string[]? Paths=null,
    string Name="MultiTunnelDL",int Lanes=4,string? AdapterId=null,string? Revision=null,bool Confirm=false);
public sealed record XiaomiLyraReceiveRequest(string Adapter,string Sender,int Port,string Directory,string Name="MultiTunnelDL",
    int Lanes=4,int Minutes=10,long MaximumBytes=1073741824,string? AdapterId=null,string? Revision=null,bool Confirm=false);
public sealed record XiaomiLyraSendReview(string Revision,string Peer,int Port,LocalSendFile[] Files,long Bytes,int Lanes,XiaomiLyraIdentityView Identity);
public sealed record XiaomiLyraReceiveReview(string Revision,string Peer,int Port,int Lanes,int Minutes,long MaximumBytes,XiaomiLyraIdentityView Identity);
public sealed record XiaomiLyraIncoming(string Revision,string Name,LocalSendIncomingFile[] Files,long Bytes);
public sealed record XiaomiLyraStatus(string? Id=null,string State="idle",string? Direction=null,string? Peer=null,string? DeviceId=null,
    string? PeerName=null,XiaomiLyraIncoming? Offer=null,long Bytes=0,long TotalBytes=0,int Completed=0,int Total=0,string? Issue=null);
public sealed record XiaomiLyraApproval(string Id,string Revision,bool Accept,bool Confirm);
public sealed record XiaomiLyraReceipt(string Id,string Direction,string Peer,string? DeviceId,DateTimeOffset Started,DateTimeOffset Finished,
    string State,LocalSendFileResult[] Files,string? Issue=null);

public sealed partial class Engine
{
    private sealed record LyraPeer(LocalLink Link,IPAddress Address,int Port,string Name,string Profile,XiaomiLyraIdentityView Identity);
    private sealed record LyraSendDraft(LyraPeer Peer,XiaomiLyraSendReview View,WindowsShareSelection[] Files);
    private sealed record LyraReceiveDraft(LyraPeer Peer,XiaomiLyraReceiveReview View,string Directory);
    private sealed class LyraOperation(string id,CancellationTokenSource stop)
    {
        internal readonly string Id=id;
        internal readonly CancellationTokenSource Stop=stop;
        internal readonly TaskCompletionSource<bool> Decision=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Task? Work;
    }
    private LyraOperation? lyra;
    private XiaomiLyraStatus lyraStatus=new();

    public XiaomiLyraIdentityView XiaomiLyraIdentityStatus(bool receiving)
    {TvLibrary.Require();return XiaomiLyraIdentity.Inspect(receiving);}
    public XiaomiLyraIdentityView ImportXiaomiLyraIdentity(XiaomiLyraIdentityImport request)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Xiaomi account identity explicitly confirm.", "bad9389263d5"));
        lock(gate)
        {
            if(XiaomiSessionBusy)throw new IOException(I18n.Diagnostic("The Xiaomi Lyra identity is currently being used.", "8054be70ab3b"));
            return XiaomiLyraIdentity.Import(request.Directory);
        }
    }
    public bool ForgetXiaomiLyraIdentity(XiaomiLyraIdentityForget request)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Remove the selected local Xiaomi identity.", "76eafd704af8"));
        lock(gate)
        {
            if(XiaomiSessionBusy)throw new IOException(I18n.Diagnostic("The Xiaomi Lyra identity is currently being used.", "8054be70ab3b"));
            return XiaomiLyraIdentity.Forget(request.DeviceType);
        }
    }
    private static LyraPeer ReviewLyraPeer(string adapter,string? adapterId,string address,int port,string name,bool receiving)
    {
        var link=LocalLink.Select(adapter,adapterId);
        var peer=link.Peer(address);
        name=TvLibrary.Title(name,60);
        if(link.IsIpv6||port is <1 or >65535||name.Length==0)throw new FormatException(I18n.Diagnostic("Select Lyra IPv4 local endpoint and device name.", "58f6321681c4"));
        var identity=XiaomiLyraIdentity.Inspect(receiving);
        if(!identity.Available)throw new IOException(identity.Issue??I18n.Diagnostic("Create Xiaomi Lyra account identity.", "4c68f94b772f"));
        return new(link,peer,port,name,Storage.Root,identity);
    }
    private static LyraSendDraft ReviewLyraSend(State state,XiaomiLyraSendRequest request)
    {
        TvLibrary.Require();
        if(!NetworkPermits(state.Settings,"https","offer"))throw new IOException(I18n.Diagnostic("Lyra file sharing is locked.", "22604bc0ad68"));
        if(request.Lanes is <1 or >16)throw new FormatException(I18n.Diagnostic("Select between one and 16 Xiaomi file channels.", "1e06c5a4adb0"));
        var peer=ReviewLyraPeer(request.Adapter,request.AdapterId,request.Receiver,request.Port,request.Name,false);
        var own=ReviewWindowsShare(state,new(request.Items,request.Paths)).Files;
        var files=own.Select(file=>new LocalSendFile(file.Id,LocalSendProtocol.FileName(Path.GetFileName(file.Path)),file.Bytes)).ToArray();
        if(files.Length==0||files.Select(file=>file.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=files.Length)
            throw new FormatException(I18n.Diagnostic("Select unique files for Xiaomi Lyra.", "6ab1f71820d2"));
        string revision=BroadcastRevision(new{peer.Profile,Link=peer.Link.View,Peer=peer.Address.ToString(),peer.Port,peer.Name,
            peer.Identity,request.Lanes,Files=own});
        return new(peer,new(revision,peer.Address.ToString(),peer.Port,files,files.Sum(file=>file.Bytes),request.Lanes,peer.Identity),own);
    }
    private static LyraReceiveDraft ReviewLyraReceive(State state,XiaomiLyraReceiveRequest request)
    {
        TvLibrary.Require();
        if(!NetworkPermits(state.Settings,"https","fetch")||!NetworkPermits(state.Settings,"https","offer"))
            throw new IOException(I18n.Diagnostic("Lyra reception or device announcement is blocked.", "622758da6e2a"));
        if(request.Lanes is <1 or >8||request.Minutes is <1 or >120||request.MaximumBytes is <1 or >137438953472L)
            throw new FormatException(I18n.Diagnostic("Check Lyra reception time, channels and memory limit.", "bc529f4b6e0f"));
        var peer=ReviewLyraPeer(request.Adapter,request.AdapterId,request.Sender,request.Port,request.Name,true);
        string directory=LocalShareFiles.ValidateLocalOutputDirectory(request.Directory);
        if(!Directory.Exists(directory))throw new FormatException(I18n.Diagnostic("Select an existing Lyra reception folder.", "b4871d365aa6"));
        string revision=BroadcastRevision(new{peer.Profile,Link=peer.Link.View,Peer=peer.Address.ToString(),peer.Port,peer.Name,
            peer.Identity,request.Lanes,request.Minutes,request.MaximumBytes,Directory=directory});
        return new(peer,new(revision,peer.Address.ToString(),peer.Port,request.Lanes,request.Minutes,
            request.MaximumBytes,peer.Identity),directory);
    }
    public XiaomiLyraSendReview PreviewXiaomiLyraSend(XiaomiLyraSendRequest request)
    {lock(gate)return ReviewLyraSend(state,request).View;}
    public XiaomiLyraReceiveReview PreviewXiaomiLyraReceive(XiaomiLyraReceiveRequest request)
    {lock(gate)return ReviewLyraReceive(state,request).View;}
    public XiaomiLyraStatus XiaomiLyraCurrent()
    {TvLibrary.Require();lock(gate)return lyraStatus;}
    public XiaomiLyraReceipt[] XiaomiLyraHistory()
    {TvLibrary.Require();lock(gate)return state.XiaomiLyraHistory.OrderByDescending(item=>item.Finished).ToArray();}

    public XiaomiLyraStatus StartXiaomiLyraSend(XiaomiLyraSendRequest request)
    {
        if(offlineFixture)throw new IOException(I18n.Diagnostic("Xiaomi Lyra is turned off in offline mode.", "a41f7f72cd84"));
        lock(gate)
        {
            var draft=ReviewLyraSend(state,request);
            if(!request.Confirm||request.Revision!=draft.View.Revision)throw new FormatException(I18n.Diagnostic("Re-confirm Lyra file sharing.", "6da6bb346b1f"));
            if(XiaomiSessionBusy)throw new IOException(I18n.Diagnostic("A Xiaomi Lyra session is already active.", "cb86d7e9c529"));
            return StartLyra(draft.Peer,draft,null);
        }
    }
    public XiaomiLyraStatus StartXiaomiLyraReceive(XiaomiLyraReceiveRequest request)
    {
        if(offlineFixture)throw new IOException(I18n.Diagnostic("Xiaomi Lyra is turned off in offline mode.", "a41f7f72cd84"));
        lock(gate)
        {
            var draft=ReviewLyraReceive(state,request);
            if(!request.Confirm||request.Revision!=draft.View.Revision)throw new FormatException(I18n.Diagnostic("Re-confirm Lyra reception clearance.", "82d09e51c14d"));
            if(XiaomiSessionBusy)throw new IOException(I18n.Diagnostic("A Xiaomi Lyra session is already active.", "cb86d7e9c529"));
            return StartLyra(draft.Peer,null,draft);
        }
    }
    private XiaomiLyraStatus StartLyra(LyraPeer peer,LyraSendDraft? send,LyraReceiveDraft? receive)
    {
        var stop=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        stop.CancelAfter(receive!=null?TimeSpan.FromMinutes(receive.View.Minutes):TimeSpan.FromHours(4));
        var operation=new LyraOperation(Guid.NewGuid().ToString("N"),stop);
        lyra=operation;
        lyraStatus=new(operation.Id,"preparing",send==null?"receive":"send",peer.Address.ToString(),
            TotalBytes:send?.View.Bytes??0,Total:send?.Files.Length??0);
        operation.Work=Task.Run(()=>RunLyra(operation,peer,send,receive));
        return lyraStatus;
    }
    public bool ApproveXiaomiLyra(XiaomiLyraApproval request)
    {
        TvLibrary.Require();
        lock(gate)
        {
            if(!request.Confirm||lyra==null||lyra.Id!=request.Id||lyraStatus.State!="approval"||
                lyraStatus.Offer?.Revision!=request.Revision)throw new FormatException(I18n.Diagnostic("Confirm the current Lyra file offer.", "eac7c5383709"));
            return lyra.Decision.TrySetResult(request.Accept);
        }
    }
    public bool StopXiaomiLyra(LocalSendStop request)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm Lyra session end.", "cd7eda972edf"));
        LyraOperation? operation;
        lock(gate)operation=lyra?.Id==request.Id?lyra:null;
        if(operation==null)return false;
        try{operation.Stop.Cancel();return true;}catch(ObjectDisposedException){return false;}
    }

    private async Task RunLyra(LyraOperation operation,LyraPeer peer,LyraSendDraft? send,LyraReceiveDraft? receive)
    {
        var token=operation.Stop.Token;
        string direction=send!=null?"send":"receive",final="failed";
        string? issue=null,deviceId=null;
        DateTimeOffset started=DateTimeOffset.UtcNow;
        var sources=new List<XiaomiLyraTransfer.Source>();
        var results=send?.View.Files.Select(file=>new LocalSendFileResult(file.Id,file.Name,file.Bytes,0,"pending")).ToList()??[];
        bool Allowed()=>!token.IsCancellationRequested&&!LocalUsers.Locked&&Storage.Root==peer.Profile&&peer.Link.Available()&&
            AllowsNetworkAction("https","offer")&&(receive==null||AllowsNetworkAction("https","fetch"));
        void Change(Func<XiaomiLyraStatus,XiaomiLyraStatus> change)
        {lock(gate)if(lyra==operation)lyraStatus=change(lyraStatus);}
        using var guard=CancellationTokenSource.CreateLinkedTokenSource(token);
        var watcher=Task.Run(async()=>
        {
            try
            {
                while(!guard.IsCancellationRequested&&Allowed())await Task.Delay(750,guard.Token).ConfigureAwait(false);
                if(!guard.IsCancellationRequested)await operation.Stop.CancelAsync().ConfigureAwait(false);
            }
            catch(OperationCanceledException){}
        },CancellationToken.None);
        try
        {
            if(!Allowed())throw new IOException(I18n.Diagnostic("Lyra device release has been revoked.", "e2ed5f0f8973"));
            if(send!=null)
            {
                for(int index=0;index<send.Files.Length;index++)
                {
                    var item=send.Files[index];
                    var stream=LocalShareFiles.Open(item.Path,true);
                    try
                    {
                        if(stream.Length!=item.Bytes||File.GetLastWriteTimeUtc(stream.Name).Ticks!=item.Modified||
                            LocalShareFiles.SampleSha256(stream)!=item.Sample)throw new IOException(I18n.Diagnostic("A selected Lyra file has been modified.", "e808784dc74c"));
                        string hash=Convert.ToHexStringLower(await SHA256.HashDataAsync(stream,token).ConfigureAwait(false));
                        stream.Position=0;
                        sources.Add(new(Guid.NewGuid().ToString(),send.View.Files[index].Name,item.Bytes,hash,stream));
                        results[index]=results[index] with{Sha256=hash};
                    }
                    catch{stream.Dispose();throw;}
                }
            }
            using var identity=XiaomiLyraIdentity.Load(receive!=null);
            if(Convert.ToHexString(SHA256.HashData(identity.Certificate))!=peer.Identity.CertificateFingerprint)
                throw new IOException(I18n.Diagnostic("The selected Xiaomi account identity has been changed.", "6758750bc495"));
            Change(current=>current with{State="connecting"});
            await using var session=await XiaomiLyraSession.Connect(peer.Link,peer.Address,peer.Port,identity,peer.Name,receive!=null,token).ConfigureAwait(false);
            deviceId=session.PeerId;
            Change(current=>current with{State=receive==null?"negotiating":"listening",DeviceId=deviceId,PeerName=session.PeerName});
            await using var media=send!=null?await session.OpenSend(token).ConfigureAwait(false):await session.OpenReceive(token).ConfigureAwait(false);
            using var transfer=CancellationTokenSource.CreateLinkedTokenSource(token);
            var maintain=session.Maintain(transfer.Token);
            async Task Work()
            {
                if(send!=null)
                {
                    await XiaomiLyraTransfer.Send(media,peer.Link,peer.Address,peer.Name,sources,send.View.Lanes,
                        phase=>Change(current=>current with{State=phase}),
                        (index,bytes,acknowledged)=>
                        {
                            if(!Allowed())throw new IOException(I18n.Diagnostic("Lyra file sharing has been revoked.", "c2e96434b4fa"));
                            results[index]=results[index] with{SentBytes=bytes,State=acknowledged?"acknowledged":"sending"};
                            Change(current=>current with{Bytes=results.Sum(item=>item.SentBytes),Completed=results.Count(item=>item.State=="acknowledged")});
                        },transfer.Token).ConfigureAwait(false);
                    final="acknowledged";
                }
                else
                {
                    var draft=receive!;
                    async Task<bool> Approve(XiaomiLyraTransfer.IncomingOffer incoming,CancellationToken cancellation)
                    {
                        var offer=new XiaomiLyraIncoming(BroadcastRevision(new{draft.View.Revision,operation.Id,Device=deviceId,incoming.Files}),
                            incoming.Name,incoming.Files,incoming.Bytes);
                        Change(current=>current with{State="approval",Offer=offer,TotalBytes=offer.Bytes,Total=offer.Files.Length});
                        bool accepted=await operation.Decision.Task.WaitAsync(TimeSpan.FromMinutes(2),cancellation).ConfigureAwait(false);
                        if(accepted&&Allowed())Change(current=>current with{State="receiving"});
                        return accepted&&Allowed();
                    }
                    await XiaomiLyraTransfer.Receive(media,peer.Link,peer.Address,draft.Directory,draft.View.Lanes,draft.View.MaximumBytes,Approve,
                        (staging,file,hash,ct)=>PublishPrivateReceivedFile(peer.Profile,draft.Directory,staging,file,hash,
                            file.ExpectedSha256!=null?true:null,"xiaomi-lyra","Xiaomi Lyra",ct),
                        bytes=>Change(current=>current with{Bytes=bytes}),result=>
                        {
                            results.Add(result);Change(current=>current with{Completed=results.Count});
                        },transfer.Token).ConfigureAwait(false);
                    final="received";
                }
            }
            Task work=Work();
            try
            {
                Task first=await Task.WhenAny(work,maintain).ConfigureAwait(false);
                if(first==maintain&&!work.IsCompleted)
                {
                    await transfer.CancelAsync().ConfigureAwait(false);
                    await work.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                    await maintain.ConfigureAwait(false);
                    throw new IOException(I18n.Diagnostic("The Xiaomi Lyra account session has been terminated.", "377261013f37"));
                }
                await work.ConfigureAwait(false);
            }
            finally
            {
                await transfer.CancelAsync().ConfigureAwait(false);
                await maintain.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                await work.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
        catch(OperationCanceledException){final=token.IsCancellationRequested?"cancelled":"failed";issue="Lyra session terminated or time limit reached.";}
        catch(Exception error)when(error is not OutOfMemoryException){issue=TvLibrary.Title(error.Message,240);}
        finally
        {
            foreach(var source in sources)source.Stream.Dispose();
            await guard.CancelAsync().ConfigureAwait(false);await watcher.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if(send!=null)for(int index=0;index<results.Count;index++)
                if(results[index].State!="acknowledged")results[index]=results[index] with{State="not-confirmed"};
            if(final is not ("acknowledged" or "received")&&results.Any(item=>item.SentBytes>0||item.State is "acknowledged" or "received"))final="partial";
            lock(gate)
            {
                if(lyra==operation)
                {
                    lyra=null;lyraStatus=lyraStatus with{State=final,Issue=issue,Offer=null};
                    if(!LocalUsers.Locked&&Storage.Root==peer.Profile)
                        _=TrySaveBoundedHistory(state.XiaomiLyraHistory,new XiaomiLyraReceipt(operation.Id,direction,peer.Address.ToString(),
                            deviceId,started,DateTimeOffset.UtcNow,final,results.ToArray(),issue),128,value=>state.XiaomiLyraHistory=value);
                }
            }
            operation.Stop.Dispose();
        }
    }
    private async Task FinishXiaomiLyra()
    {
        Task? pending;
        lock(gate)pending=lyra?.Work;
        if(pending!=null)await pending.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }
}
