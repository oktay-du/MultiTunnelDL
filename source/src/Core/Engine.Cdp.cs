using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record CdpSendRequest(string Adapter,string Receiver,int Port=5040,string? AdapterId=null,string[]? Items=null,string[]? Paths=null,
    string? Link=null,string Name="MultiTunnelDL",string? Fingerprint=null,string? Revision=null,bool Confirm=false,bool Bluetooth=false,
    NearbyLanPath? Upgrade=null,bool Resume=false,NearbyRecoveryPath[]? RecoveryRoutes=null);
public sealed record CdpSendReview(string Revision,string Adapter,string AdapterId,string Receiver,int Port,string Name,LocalSendFile[] Files,
    long Bytes,string? Link,bool PinnedReceiver,bool Bluetooth=false,NearbyLanPathReview? Upgrade=null,bool Resume=false,
    NearbyRecoveryPathView[]? RecoveryRoutes=null);
public sealed record CdpSendStatus(string? Id=null,string State="idle",string? Peer=null,string? Fingerprint=null,string? OwnFingerprint=null,
    long Bytes=0,long TotalBytes=0,int Completed=0,int Total=0,string? Issue=null,string? Transport=null,bool Resumable=false,int Reconnects=0,
    NearbyRecoveryPathView? Route=null);
public sealed record CdpVerify(string Id,string Fingerprint,bool Confirm=false);

public sealed partial class Engine
{
    private sealed record CdpSelected(WindowsShareSelection Source,CdpNearShare.File File);
    private sealed record CdpDraft(CdpSendReview View,ulong? Radio,CdpSelected[] Files,string? Pin,string Profile,
        NearbyLanRoute? Upgrade,NearbyRecoveryRoute? Primary,NearbyRecoveryRoute[] Recovery);
    private sealed record CdpReceiveDraft(CdpReceiveReview View,LocalLink? Link,IPAddress? Sender,ulong? Radio,string Directory,string? Pin,string Profile,
        NearbyLanRoute? Upgrade,NearbyRecoveryRoute? Primary,NearbyRecoveryRoute[] Recovery);
    private sealed class CdpOperation(string id,CancellationTokenSource stop)
    {
        internal readonly string Id=id;
        internal readonly CancellationTokenSource Stop=stop;
        internal readonly TaskCompletionSource<bool> Verified=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Task? Work;
    }
    private readonly SemaphoreSlim cdpReceiveActions=new(1,1);
    private CdpOperation? cdpOperation;
    private CdpReceiver? cdpReceiver;
    private CdpSendStatus cdpSendStatus=new();
    private CdpReceiveStatus cdpReceiveLast=new();
    private CdpIdentity LocalCdpIdentity()
    {
        if(state.CdpIdentity is {} identity)return identity;
        identity=CdpIdentity.Create();state.CdpIdentity=identity;
        try{Storage.Save(state);return identity;}
        catch{state.CdpIdentity=null;throw;}
    }
    private static string CdpName(string name)
    {
        string result=AirDropProtocol.DisplayName(name,60);
        if(Encoding.UTF8.GetByteCount(result)>120)throw new FormatException(I18n.Diagnostic("The near-sharing device name is too long.", "abe5a7db4ee5"));
        return result;
    }
    private static CdpDraft ReviewCdp(State state,CdpSendRequest request)
    {
        TvLibrary.Require();
        if(!NetworkPermits(state.Settings,"https","offer"))throw new IOException(I18n.Diagnostic("Local file shares are locked in the network functions.", "bb6826475196"));
        LocalLink? link=request.Bluetooth?null:LocalLink.Select(request.Adapter,request.AdapterId);
        IPAddress? receiver=link?.Peer(request.Receiver);ulong? radio=request.Bluetooth?WindowsRfcomm.Address(request.Receiver):null;
        var upgrade=NearbyLanRoute.Review(request.Upgrade,request.Bluetooth,allowLinkLocal:true);
        if(!request.Bluetooth && request.Port is <1 or >65535)throw new FormatException(I18n.Diagnostic("Invalid nearby sharing port.", "d681c33ac586"));
        string peer=radio.HasValue?WindowsRfcomm.Format(radio.Value):receiver!.ToString();
        int actualPort=radio.HasValue?0:request.Port;
        var primary=link==null?null:new NearbyRecoveryRoute(link,receiver!,actualPort);
        var recovery=NearbyRecoveryRoute.Review(request.RecoveryRoutes,primary,request.Resume,true,false);
        string? pin=string.IsNullOrWhiteSpace(request.Fingerprint)?null:LocalSendProtocol.Pin(request.Fingerprint);
        string name=CdpName(request.Name),profile=Storage.Root;
        string? url=request.Link==null?null:CdpNearShare.Link(request.Link);
        if(url!=null && request.Resume)throw new FormatException(I18n.Diagnostic("Nearby sharing continuation is available for files.", "8292f180ab45"));
        var count=(request.Items?.Length??0)+(request.Paths?.Length??0);
        if(url!=null && count!=0 || url==null && count is <1 or >32)
            throw new FormatException(I18n.Diagnostic("Select a link address or up to 32 finished local files.", "c987d6b48780"));
        var files=url==null?ReviewWindowsShare(state,new(request.Items,request.Paths)).Files:[];
        var selected=files.Select((file,index)=>new CdpSelected(file,new((uint)index,CdpNearShare.FileName(Path.GetFileName(file.Path)),file.Bytes))).ToArray();
        long bytes=0;var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var file in selected)
        {
            if(!names.Add(file.File.Name) || file.File.Bytes<0 || file.File.Bytes>CdpNearShare.MaximumBytes-bytes)
                throw new FormatException(I18n.Diagnostic("Duplicate names or too large file selection for nearby sharing.", "b3eb96210827"));
            bytes+=file.File.Bytes;
        }
        string revision=BroadcastRevision(new{Profile=profile,Link=link?.View,Receiver=peer,Port=actualPort,request.Bluetooth,Name=name,
            Files=selected,Url=url,Pin=pin,Upgrade=upgrade?.View,request.Resume,Recovery=recovery.Select(route=>route.View).ToArray()});
        return new(new(revision,link?.View.Address??"Bluetooth",link?.View.Id??"",peer,actualPort,name,selected.Select(file=>
            new LocalSendFile(file.Source.Id,file.File.Name,file.File.Bytes)).ToArray(),bytes,url,pin!=null,request.Bluetooth,upgrade?.View,
            request.Resume,recovery.Select(route=>route.View).ToArray()),radio,selected,pin,profile,upgrade,primary,recovery);
    }
    public static CdpSendReview SavedCdpReview(CdpSendRequest request)=>ReviewCdp(Storage.Read(),request).View;
    public CdpSendReview PreviewCdp(CdpSendRequest request){lock(gate)return ReviewCdp(state,request).View;}
    public CdpSendStatus CdpCurrent(){TvLibrary.Require();lock(gate)return cdpSendStatus;}
    public static CdpReceipt[] SavedCdpHistory(){TvLibrary.Require();return Storage.Read().CdpHistory.OrderByDescending(item=>item.Finished).ToArray();}
    public CdpReceipt[] CdpHistory(){TvLibrary.Require();lock(gate)return state.CdpHistory.OrderByDescending(item=>item.Finished).ToArray();}
    public async Task<CdpPeer[]> DiscoverCdp(CdpDiscoveryRequest request,CancellationToken token)
    {
        TvLibrary.Require();
        if(offlineFixture || !request.Confirm || request.Seconds is <2 or >20)
            throw new FormatException(I18n.Diagnostic("Confirm the limited Windows near range search.", "d7062efb3526"));
        RequireNetworkAction("https","fetch");
        var link=LocalLink.Select(request.Adapter,request.AdapterId);
        var peer=string.IsNullOrWhiteSpace(request.Peer)?null:link.Peer(request.Peer);
        string profile=Storage.Root;
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        return await CdpDiscovery.Discover(link,peer,request.Seconds,()=>!LocalUsers.Locked && Storage.Root==profile &&
            !lifetime.IsCancellationRequested && AllowsNetworkAction("https","fetch"),stop.Token).ConfigureAwait(false);
    }
    public CdpSendStatus StartCdp(CdpSendRequest request)
    {
        if(offlineFixture)throw new IOException(I18n.Diagnostic("Nearby Sharing is off in offline mode.", "4a2160a7c495"));
        lock(gate)
        {
            var draft=ReviewCdp(state,request);
            if(!request.Confirm || request.Revision!=draft.View.Revision)throw new FormatException(I18n.Diagnostic("Confirm the exact file or link sharing.", "5f1d86adaeae"));
            if(cdpOperation!=null)throw new IOException(I18n.Diagnostic("A near-by-sharing transmission is already running.", "f6216d2e4c7e"));
            var identity=LocalCdpIdentity();var stop=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            stop.CancelAfter(TimeSpan.FromHours(4));
            var operation=new CdpOperation(Guid.NewGuid().ToString("N"),stop);cdpOperation=operation;
            cdpSendStatus=new(operation.Id,"connecting",draft.View.Receiver,TotalBytes:draft.View.Bytes,Total:draft.Files.Length,
                Transport:draft.Primary?.Transport??"Bluetooth",Route:draft.Primary?.View);
            operation.Work=Task.Run(()=>RunCdp(operation,draft,identity));return cdpSendStatus;
        }
    }
    public bool VerifyCdp(CdpVerify request)
    {
        TvLibrary.Require();lock(gate)
        {
            if(!request.Confirm || cdpOperation?.Id!=request.Id || cdpSendStatus.State!="awaiting-fingerprint" ||
                cdpSendStatus.Fingerprint!=LocalSendProtocol.Pin(request.Fingerprint))
                throw new FormatException(I18n.Diagnostic("Confirm the fingerprint of the selected nearby-sharing recipient.", "479bc9c4e024"));
            return cdpOperation.Verified.TrySetResult(true);
        }
    }
    public bool StopCdp(CdpStop request)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Nearby sharing cancellation.", "479eb07acac4"));
        CdpOperation? operation;lock(gate)operation=cdpOperation?.Id==request.Id?cdpOperation:null;
        if(operation==null)return false;
        try{operation.Stop.Cancel();return true;}catch(ObjectDisposedException){return false;}
    }
    private async Task RunCdp(CdpOperation operation,CdpDraft draft,CdpIdentity identity)
    {
        var token=operation.Stop.Token;var started=DateTimeOffset.UtcNow;
        var opened=new List<CdpNearShare.Outgoing>();
        var results=draft.Files.ToDictionary(file=>file.File.Content,file=>new LocalSendFileResult(file.Source.Id,file.File.Name,file.File.Bytes,0,"pending"));
        string outcome="failed";string? issue=null,peerFingerprint=null,peerUserFingerprint=null,ownFingerprint=null;
        NearbyRecoveryRoute? activeRoute=draft.Primary;
        NearbyRecoveryPathView? routeView=activeRoute?.View;
        string transport=activeRoute?.Transport??"Bluetooth";
        var routesUsed=new List<NearbyRecoveryPathView>();
        CdpResumeSendState? resume=null;int reconnects=0;
        bool Allowed()=>!token.IsCancellationRequested && !LocalUsers.Locked && Storage.Root==draft.Profile &&
            !lifetime.IsCancellationRequested && AllowsNetworkAction("https","offer");
        using var guardStop=CancellationTokenSource.CreateLinkedTokenSource(token);
        async Task Guard()
        {
            try
            {
                while(!guardStop.IsCancellationRequested && Allowed() && NearbyRecoveryRoute.Available(draft.Primary,draft.Recovery,draft.Radio.HasValue))
                    await Task.Delay(900,guardStop.Token).ConfigureAwait(false);
                if(!guardStop.IsCancellationRequested)await operation.Stop.CancelAsync().ConfigureAwait(false);
            }
            catch(OperationCanceledException){}
        }
        var guard=Guard();
        void Progress(string stage)
        {
            lock(gate)if(cdpOperation==operation)
                cdpSendStatus=new(operation.Id,stage,draft.View.Receiver,peerFingerprint,ownFingerprint,
                    results.Values.Sum(file=>file.SentBytes),draft.View.Bytes,results.Values.Count(file=>file.State=="sent"),results.Count,
                    Transport:transport,Resumable:resume?.Approved==true,Reconnects:reconnects,Route:routeView);
        }
        try
        {
            using(var cert=identity.Open())ownFingerprint=Convert.ToHexStringLower(SHA256.HashData(cert.RawData));
            foreach(var selected in draft.Files)
            {
                token.ThrowIfCancellationRequested();var input=LocalShareFiles.Open(selected.Source.Path,true);
                bool retained=false;
                try
                {
                    if(input.Length!=selected.Source.Bytes || File.GetLastWriteTimeUtc(input.Name).Ticks!=selected.Source.Modified ||
                        LocalShareFiles.SampleSha256(input)!=selected.Source.Sample)throw new IOException(I18n.Diagnostic("The local file checked has been changed.", "ab2bac107dd5"));
                    opened.Add(new(selected.File,input));retained=true;
                }
                finally{if(!retained)input.Dispose();}
            }
            if(draft.View.Resume)
            {
                Progress("preparing");
                var hashes=new List<string>();
                foreach(var file in opened)
                {
                    if(!Allowed())throw new OperationCanceledException(token);
                    file.Data.Position=0;
                    hashes.Add(Convert.ToHexStringLower(await SHA256.HashDataAsync(file.Data,token).ConfigureAwait(false)));
                    file.Data.Position=0;
                    results[file.File.Content]=results[file.File.Content] with{Sha256=hashes[^1]};
                }
                resume=new(new(Guid.ParseExact(operation.Id,"N"),hashes.ToArray()));
            }
            bool useUpgrade=true,preferOriginal=false;
            while(true)
            {
                bool continuation=resume?.Approved==true;
                bool openedSession=false;
                if(!Allowed())throw new OperationCanceledException(token);
                try
                {
                    activeRoute=NearbyRecoveryRoute.Select(draft.Primary,draft.Recovery,reconnects,preferOriginal);
                    routeView=activeRoute?.View;
                    bool radioRoute=activeRoute==null;
                    transport=activeRoute?.Transport??"Bluetooth";
                    Progress(continuation?"reconnecting":"connecting");
                    using var connect=CancellationTokenSource.CreateLinkedTokenSource(token);
                    connect.CancelAfter(TimeSpan.FromSeconds(reconnects>0?20:radioRoute?60:8));
                    using var stream=radioRoute?
                        await WindowsRfcomm.Connect(draft.Radio!.Value,RfcommProtocol.Cdp,false,connect.Token).ConfigureAwait(false):
                        await activeRoute!.Link.Connect(activeRoute.Peer,activeRoute.Port,connect.Token).ConfigureAwait(false);
                    using var session=await CdpSession.Open(stream,false,identity,draft.View.Name,activeRoute?.Link.View.Address??"",
                        activeRoute?.Port??0,Allowed,token,radioRoute && useUpgrade?draft.Upgrade:null,radioRoute,activeRoute?.Link).ConfigureAwait(false);
                    openedSession=true;
                    if(activeRoute!=null && !routesUsed.Contains(activeRoute.View))routesUsed.Add(activeRoute.View);
                    if(draft.Pin!=null && draft.Pin!=session.Fingerprint ||
                        continuation && (peerFingerprint!=session.Fingerprint || peerUserFingerprint!=session.UserFingerprint))
                        throw new CryptographicException(I18n.Diagnostic("The confirmed nearby-sharing recipient has another key.", "321843860313"));
                    peerFingerprint=session.Fingerprint;peerUserFingerprint=session.UserFingerprint;
                    if(!continuation && draft.Pin==null)
                    {
                        Progress("awaiting-fingerprint");
                        if(!await operation.Verified.Task.WaitAsync(TimeSpan.FromSeconds(90),token).ConfigureAwait(false))
                            throw new OperationCanceledException(token);
                    }
                    transport=activeRoute?.Transport??session.Transport;
                    if(radioRoute && useUpgrade && draft.Upgrade!=null)
                    {
                        Progress("switching-transport");
                        await session.UpgradeLan(token).ConfigureAwait(false);
                        transport=session.Transport;
                        routeView=session.ActivePath??routeView;
                        if(session.ActivePath is {} upgradedPath && !routesUsed.Contains(upgradedPath))routesUsed.Add(upgradedPath);
                    }
                    bool sent=await CdpNearShare.Upload(session,opened.ToArray(),draft.View.Link,(stage,content,bytes)=>
                    {
                        if(stage=="sending" && results.TryGetValue(content,out var file))
                            results[content]=file with{SentBytes=bytes,State=bytes==file.Bytes?"sent":"sending"};
                        Progress(stage);
                    },Allowed,token,resume,continuation).ConfigureAwait(false);
                    outcome=sent?"sent":"rejected";
                    if(sent)
                        foreach(uint file in results.Keys.ToArray())results[file]=results[file] with{SentBytes=results[file].Bytes,
                            State="sent",HashVerified=resume?.Approved==true?true:null};
                    break;
                }
                catch(Exception error)when((resume?.Approved==true || draft.Recovery.Length>0 && !openedSession) && reconnects<3 &&
                    Allowed() && NearbyTransportInterruption.Recoverable(error))
                {
                    if(reconnects==0&&resume?.Approved==true&&draft.Radio.HasValue&&activeRoute==null&&transport!="Bluetooth")preferOriginal=true;
                    if(draft.Radio.HasValue && transport!="Bluetooth")useUpgrade=false;
                    reconnects++;
                    Progress("reconnecting");
                    await Task.Delay(TimeSpan.FromSeconds(reconnects),token).ConfigureAwait(false);
                }
            }
        }
        catch(OperationCanceledException){outcome="cancelled";issue="Nearby sharing transmission has been terminated.";}
        catch(Exception error)when(error is not OutOfMemoryException)
        {issue=error is IOException or CryptographicException or FormatException?TvLibrary.Title(error.Message,220):"Nearby sharing connection failed.";}
        finally
        {
            await guardStop.CancelAsync().ConfigureAwait(false);await guard.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            foreach(var file in opened)file.Data.Dispose();
            if(outcome!="sent")
                foreach(uint key in results.Keys.ToArray())results[key]=results[key] with{State=results[key].SentBytes>0?"sent-unconfirmed":"not-sent"};
            var receipt=new CdpReceipt(operation.Id,"send",draft.View.Receiver,peerFingerprint,started,DateTimeOffset.UtcNow,outcome,
                results.Values.ToArray(),draft.View.Link!=null,issue,reconnects,routesUsed.ToArray());
            try
            {
                lock(gate)if(cdpOperation==operation)
                {
                    cdpOperation=null;
                    cdpSendStatus=new(operation.Id,outcome,draft.View.Receiver,peerFingerprint,ownFingerprint,
                        results.Values.Sum(file=>file.SentBytes),draft.View.Bytes,results.Values.Count(file=>file.State=="sent"),results.Count,issue,transport,
                        resume?.Approved==true,reconnects,routeView);
                    if(!LocalUsers.Locked && Storage.Root==draft.Profile)
                        _=TrySaveBoundedHistory(state.CdpHistory,receipt,128,value=>state.CdpHistory=value);
                }
            }
            finally{operation.Stop.Dispose();}
        }
    }
    private static CdpReceiveDraft ReviewCdpReceive(State state,CdpReceiveRequest request)
    {
        TvLibrary.Require();
        if(!NetworkPermits(state.Settings,"https","fetch"))throw new IOException(I18n.Diagnostic("File reception is locked in the network functions.", "9687d87a44e2"));
        LocalLink? link=request.Bluetooth?null:LocalLink.Select(request.Adapter,request.AdapterId);
        IPAddress? sender=link?.Peer(request.Sender);ulong? radio=request.Bluetooth?WindowsRfcomm.Address(request.Sender):null;
        var upgrade=NearbyLanRoute.Review(request.Upgrade,request.Bluetooth,allowLinkLocal:true);
        string peer=radio.HasValue?WindowsRfcomm.Format(radio.Value):sender!.ToString();
        if(request.Port is <0 or >65535 || request.Minutes is <1 or >120 || request.MaximumBytes is <1 or >CdpNearShare.MaximumBytes ||
            !request.Bluetooth && request.Discovery && (link!.IsIpv6 || request.Port!=CdpDiscovery.TransferPort))
            throw new FormatException(I18n.Diagnostic("Check the reception port, duration or memory limit. UDP visibility uses IPv4 and TCP port 5040.", "41696bfa6925"));
        string directory=LocalShareFiles.ValidateLocalOutputDirectory(request.Directory);
        if(!Directory.Exists(directory) || new DriveInfo(Path.GetPathRoot(directory)!).AvailableFreeSpace<request.MaximumBytes)
            throw new IOException(I18n.Diagnostic("The selected receiving folder or free memory is not available.", "8ca35163acd4"));
        string name=CdpName(request.Name),profile=Storage.Root;string? pin=string.IsNullOrWhiteSpace(request.Fingerprint)?null:LocalSendProtocol.Pin(request.Fingerprint);
        int actualPort=request.Bluetooth?0:request.Port;bool discovery=request.Discovery && !request.Bluetooth;
        var primary=link==null?null:new NearbyRecoveryRoute(link,sender!,actualPort);
        var recovery=NearbyRecoveryRoute.Review(request.RecoveryRoutes,primary,request.Resume,true,true);
        string revision=BroadcastRevision(new{Profile=profile,Link=link?.View,Sender=peer,Directory=directory,Name=name,
            Port=actualPort,request.Minutes,request.MaximumBytes,Discovery=discovery,request.Bluetooth,Pin=pin,Upgrade=upgrade?.View,request.Resume,
            Recovery=recovery.Select(route=>route.View).ToArray()});
        return new(new(revision,link?.View.Address??"Bluetooth",link?.View.Id??"",peer,actualPort,name,request.Minutes,request.MaximumBytes,
            discovery,pin!=null,request.Bluetooth,upgrade?.View,request.Resume,recovery.Select(route=>route.View).ToArray()),
            link,sender,radio,directory,pin,profile,upgrade,primary,recovery);
    }
    public static CdpReceiveReview SavedCdpReceiveReview(CdpReceiveRequest request)=>ReviewCdpReceive(Storage.Read(),request).View;
    public CdpReceiveReview PreviewCdpReceive(CdpReceiveRequest request){lock(gate)return ReviewCdpReceive(state,request).View;}
    public CdpReceiveStatus CdpReceiveCurrent()
    {TvLibrary.Require();CdpReceiver? receiver;CdpReceiveStatus last;lock(gate){receiver=cdpReceiver;last=cdpReceiveLast;}return receiver?.View()??last;}
    public async Task<CdpReceiveStatus> StartCdpReceive(CdpReceiveRequest request,CancellationToken token)
    {
        if(offlineFixture)throw new IOException(I18n.Diagnostic("Nearby Sharing is off in offline mode.", "4a2160a7c495"));
        await cdpReceiveActions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            CdpReceiveDraft draft;CdpReceiver? old;CdpIdentity identity;
            lock(gate)
            {
                draft=ReviewCdpReceive(state,request);
                if(!request.Confirm || request.Revision!=draft.View.Revision)throw new FormatException(I18n.Diagnostic("Confirm near-by-sharing reception.", "25a8543870d3"));
                if(cdpReceiver?.Active==true)throw new IOException(I18n.Diagnostic("A nearby sharing reception session is already open.", "8eaeb07c4402"));
                identity=LocalCdpIdentity();old=cdpReceiver;cdpReceiver=null;
            }
            if(old!=null)await old.DisposeAsync().ConfigureAwait(false);token.ThrowIfCancellationRequested();
            bool Allowed()=>!LocalUsers.Locked && Storage.Root==draft.Profile && !lifetime.IsCancellationRequested && AllowsNetworkAction("https","fetch");
            using var opening=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
            var listener=await NearbyRecoveryListener.Open(draft.Primary,draft.Radio,RfcommProtocol.Cdp,draft.Recovery,opening.Token).ConfigureAwait(false);
            CdpReceiver receiver;
            try{receiver=new CdpReceiver(draft.View,draft.Link,draft.Sender,listener,draft.Directory,draft.Pin,identity,Allowed,
                (staging,file,hash,ct)=>PublishPrivateReceivedFile(draft.Profile,draft.Directory,staging,file,hash,
                    file.ExpectedSha256!=null?true:null,"cdp","Nearby Sharing",ct),
                receipt=>
                {
                    lock(gate)if(!LocalUsers.Locked && Storage.Root==draft.Profile)
                        _=TrySaveBoundedHistory(state.CdpHistory,receipt,128,value=>state.CdpHistory=value);
                },lifetime.Token,draft.Upgrade);}
            catch{await listener.DisposeAsync().ConfigureAwait(false);throw;}
            try
            {
                lock(gate)
                {
                    TvLibrary.Require(draft.Profile);
                    if(!Allowed() || token.IsCancellationRequested)throw new IOException(I18n.Diagnostic("Nearby sharing reception has been revoked.", "740771bb497b"));
                    cdpReceiver=receiver;
                }
                return receiver.View();
            }
            catch{await receiver.DisposeAsync().ConfigureAwait(false);throw;}
        }
        finally{cdpReceiveActions.Release();}
    }
    public bool ApproveCdpReceive(CdpApproval request)
    {TvLibrary.Require();CdpReceiver? receiver;lock(gate)receiver=cdpReceiver;return receiver?.Approve(request)??false;}
    public async Task<bool> StopCdpReceive(CdpStop request,CancellationToken token)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm near-by-sharing reception stop.", "8ab011f81482"));
        await cdpReceiveActions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            CdpReceiver? receiver;
            lock(gate){receiver=cdpReceiver;if(receiver?.Id!=request.Id)return false;cdpReceiver=null;}
            await receiver!.DisposeAsync().ConfigureAwait(false);lock(gate)cdpReceiveLast=receiver.View();return true;
        }
        finally{cdpReceiveActions.Release();}
    }
    private async Task FinishCdp()
    {
        Task? send;lock(gate)send=cdpOperation?.Work;
        if(send!=null)await send.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await cdpReceiveActions.WaitAsync().ConfigureAwait(false);
        try
        {
            CdpReceiver? receiver;lock(gate){receiver=cdpReceiver;cdpReceiver=null;}
            if(receiver!=null)await receiver.DisposeAsync().ConfigureAwait(false);
        }
        finally{cdpReceiveActions.Release();}
    }
}
