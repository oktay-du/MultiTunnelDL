using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record QuickShareRequest(string Adapter,string Receiver,int Port,string[]? Items=null,string[]? Paths=null,
    string Name="MultiTunnelDL",string? Revision=null,bool Confirm=false,string? Text=null,string[]? Folders=null,bool Bluetooth=false,
    NearbyLanPath? Upgrade=null,bool Resume=false,NearbyRecoveryPath[]? RecoveryRoutes=null,string? AdapterId=null,bool NativeResume=false,
    bool ConnectionsResume=false,NearbyDirectJoinRequest? DirectJoin=null);
public sealed record QuickShareReview(string Revision,string Receiver,int Port,LocalSendFile[] Files,long Bytes,bool Bluetooth=false,
    NearbyLanPathReview? Upgrade=null,bool Resume=false,NearbyRecoveryPathView[]? RecoveryRoutes=null,bool NativeResume=false,
    bool ConnectionsResume=false,NearbyDirectJoinReview? DirectJoin=null);
public sealed record QuickShareStatus(string? Id=null,string State="idle",string? Code=null,string? Peer=null,string? Name=null,
    long Bytes=0,long TotalBytes=0,int Completed=0,int Total=0,string? Issue=null,string? Transport=null,
    bool Resumable=false,int Reconnects=0,NearbyRecoveryPathView? Route=null,string? ContinuationProtocol=null);
public sealed record QuickShareCode(string Id,string Code,bool Confirm);
public sealed record QuickShareStop(string Id,bool Confirm);
public sealed record QuickShareReceipt(string Id,string Direction,string Peer,DateTimeOffset Started,DateTimeOffset Finished,
    string State,LocalSendFileResult[] Files,string? Issue=null,int Reconnects=0,NearbyRecoveryPathView[]? RoutesUsed=null,
    string? ContinuationProtocol=null);

public sealed partial class Engine
{
    private sealed record QuickFile(WindowsShareSelection Source,QuickShareTransport.Attachment Attachment,string? Text=null);
    private sealed record QuickDraft(QuickShareReview View,ulong? Radio,QuickFile[] Files,string Profile,string Name,
        NearbyLanRoute? Upgrade,NearbyRecoveryRoute? Primary,NearbyRecoveryRoute[] Recovery,NearbyDirectJoin? DirectJoin);
    private sealed class QuickOperation(string id,CancellationTokenSource cancellation)
    {
        internal readonly string Id=id;
        internal readonly CancellationTokenSource Cancellation=cancellation;
        internal TaskCompletionSource<bool> Verified=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Task? Work;
    }
    private QuickOperation? quickShare;
    private QuickShareStatus quickShareStatus=new();
    private static QuickDraft ReviewQuickShare(State state,QuickShareRequest request,WindowsNearbyDevice? nativeDevice=null)
    {
        TvLibrary.Require();
        if(!NetworkPermits(state.Settings,"https","offer"))throw new IOException(I18n.Diagnostic("File sharing is locked in the network functions.", "fce49f6a3544"));
        LocalLink? link=request.Bluetooth?null:LocalLink.Select(request.Adapter,request.AdapterId);
        IPAddress? receiver=link?.Peer(request.Receiver);
        ulong? radio=request.Bluetooth?WindowsRfcomm.Address(request.Receiver):null;
        var upgrade=NearbyLanRoute.Review(request.Upgrade,request.Bluetooth);
        var directJoin=NearbyDirectJoin.Review(request.DirectJoin,request.Bluetooth,nativeDevice);
        if(directJoin!=null&&!NetworkPermits(state.Settings,"https","fetch"))throw new IOException(I18n.Diagnostic("The private WLAN group connection is blocked.", "284bff395746"));
        if(!request.Bluetooth && (link!.IsIpv6 || request.Port is <1 or >65535))throw new FormatException(I18n.Diagnostic("Check local IPv4 adapter and Quick Share port.", "0db68cf06edb"));
        string peer=radio.HasValue?WindowsRfcomm.Format(radio.Value):receiver!.ToString();
        int port=radio.HasValue?0:request.Port;
        var primary=link==null?null:new NearbyRecoveryRoute(link,receiver!,port);
        if(new[]{request.Resume,request.NativeResume,request.ConnectionsResume}.Count(value=>value)>1)
            throw new FormatException(I18n.Diagnostic("Select a Quick Share continuation type.", "8b636c528f04"));
        var recovery=NearbyRecoveryRoute.Review(request.RecoveryRoutes,primary,request.Resume||request.NativeResume||request.ConnectionsResume,false,false);
        string name=TvLibrary.Title(request.Name,60);
        _=QuickShareTransport.EndpointInfo(name);
        if(request.Text!=null)
        {
            if(request.Resume||request.NativeResume||request.ConnectionsResume)throw new FormatException(I18n.Diagnostic("The Quick Share continuation is available for files.", "029b2d35965f"));
            if((request.Items?.Length??0)+(request.Paths?.Length??0)+(request.Folders?.Length??0)!=0 || string.IsNullOrWhiteSpace(request.Text) ||
                request.Text.Contains('\0') || Encoding.UTF8.GetByteCount(request.Text)>LocalSendProtocol.MessageLimit)
                throw new FormatException(I18n.Diagnostic("Enter a single text message with a maximum of 16 KiB.", "dcf619901eee"));
            byte[] bytes=Encoding.UTF8.GetBytes(request.Text);
            string sample=Convert.ToHexStringLower(SHA256.HashData(bytes));
            int type=Uri.TryCreate(request.Text,UriKind.Absolute,out var uri) && uri.Scheme is "https" or "http"?2:1;
            var source=new WindowsShareSelection("message","",bytes.Length,0,sample);
            var attachment=new QuickShareTransport.Attachment(QuickShareTransport.NewPayloadId(),type==2?"Link.txt":"Nachricht.txt","text/plain",bytes.Length,type);
            string textRevision=BroadcastRevision(new{Profile=Storage.Root,Link=link?.View,Receiver=peer,Port=port,request.Bluetooth,Name=name,TextHash=sample,Upgrade=upgrade?.View,DirectJoin=directJoin?.View});
            return new(new(textRevision,peer,port,[new(source.Id,attachment.Name,bytes.Length)],bytes.Length,request.Bluetooth,upgrade?.View,DirectJoin:directJoin?.View),
                radio,[new(source,attachment,request.Text)],Storage.Root,name,upgrade,primary,recovery,directJoin);
        }
        WindowsShareSelection[] selected=(request.Items?.Length??0)+(request.Paths?.Length??0)>0?
            ReviewWindowsShare(state,new(request.Items,request.Paths)).Files:[];
        var sources=selected.Select(file=>(File:file,Name:LocalSendProtocol.FileName(Path.GetFileName(file.Path)))).ToList();
        if(request.Folders is {Length:>32})throw new FormatException(I18n.Diagnostic("Select a maximum of 32 folders.", "1215b9989e7c"));
        foreach(string folder in request.Folders??[])
            foreach(var member in LocalSendProtocol.FolderFiles(folder))
            {
                if(sources.Count>=32)throw new FormatException(I18n.Diagnostic("Up to 32 files are allowed for each transfer.", "b253dd40d038"));
                using var stream=LocalShareFiles.Open(member.Path,true);
                sources.Add((new("path-"+TvLibrary.Hash(stream.Name.ToUpperInvariant()),stream.Name,stream.Length,
                    File.GetLastWriteTimeUtc(stream.Name).Ticks,LocalShareFiles.SampleSha256(stream)),member.Name));
            }
        if(sources.Count==0)throw new FormatException(I18n.Diagnostic("Select files or filled folders.", "85f2962ac788"));
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var item in sources)
            if(!names.Add(item.Name) || !paths.Add(item.File.Path))throw new FormatException("Double Quick Share file or target name.");
        foreach(string target in names)
            for(int slash=target.IndexOf('/');slash>=0;slash=target.IndexOf('/',slash+1))
                if(names.Contains(target[..slash]))throw new FormatException("A target name is used simultaneously as a file and folder.");
        sources.Sort((left,right)=>StringComparer.Ordinal.Compare(left.Name,right.Name));
        var files=sources.Select(item=>new QuickFile(item.File,new(QuickShareTransport.NewPayloadId(),item.Name,
            LocalSendProtocol.FileType(item.Name),item.File.Bytes))).ToArray();
        string revision=BroadcastRevision(new{Profile=Storage.Root,Link=link?.View,Receiver=peer,Port=port,request.Bluetooth,Name=name,Upgrade=upgrade?.View,request.Resume,
            request.NativeResume,request.ConnectionsResume,DirectJoin=directJoin?.View,Recovery=recovery.Select(route=>route.View).ToArray(),
            Files=sources.Select(item=>new{item.File,item.Name}).ToArray()});
        return new(new(revision,peer,port,files.Select(file=>new LocalSendFile(file.Source.Id,file.Attachment.Name,file.Source.Bytes)).ToArray(),
            files.Sum(file=>file.Source.Bytes),request.Bluetooth,upgrade?.View,request.Resume,recovery.Select(route=>route.View).ToArray(),request.NativeResume,
            request.ConnectionsResume,directJoin?.View),
            radio,files,Storage.Root,name,upgrade,primary,recovery,directJoin);
    }
    private WindowsNearbyDevice? QuickShareNativeDevice(QuickShareRequest request)=>request.DirectJoin?.NativeDevice is {} id?ReviewedWindowsDevice("wifi-direct",id):null;
    public static PrivateWifiCard[] QuickShareDirectAdapters(){TvLibrary.Require();return PrivateWifiGroup.Cards();}
    public QuickShareReview PreviewQuickShare(QuickShareRequest request)
    {lock(gate)return ReviewQuickShare(state,request,QuickShareNativeDevice(request)).View;}
    public static QuickShareReview SavedQuickShareReview(QuickShareRequest request)=>ReviewQuickShare(Storage.Read(),request).View;
    public async Task<QuickSharePeer[]> DiscoverQuickShare(QuickShareDiscoveryRequest request,CancellationToken token)
    {
        TvLibrary.Require();
        if(offlineFixture || !request.Confirm || !IPAddress.TryParse(request.Adapter,out var adapter))
            throw new FormatException(I18n.Diagnostic("Confirm Quick Share Device Search on the selected adapter.", "7abc43d480dc"));
        RequireNetworkAction("https","fetch");
        if(!TunerConfig.PrivateAddress(adapter) || request.Seconds is <2 or >15)
            throw new FormatException(I18n.Diagnostic("Select Home Home Adaptor and Search Duration for Quick Share.", "ef7ceefd7c60"));
        _=LocalLink.Select(adapter.ToString());
        string profile=Storage.Root;
        using var operation=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        using var beacon=CancellationTokenSource.CreateLinkedTokenSource(operation.Token);
        var wake=request.Wake?TryBluetoothWake("quick-share",request.Seconds,beacon.Token):null;
        try
        {
            return await QuickShareMdns.Discover(adapter,request.Seconds,
                ()=>!LocalUsers.Locked && Storage.Root==profile && AllowsNetworkAction("https","fetch"),operation.Token).ConfigureAwait(false);
        }
        finally
        {
            await beacon.CancelAsync().ConfigureAwait(false);
            if(wake!=null)await wake.ConfigureAwait(false);
        }
    }
    public QuickShareStatus QuickShareCurrent()
    {TvLibrary.Require();lock(gate)return quickShareStatus;}
    public QuickShareReceipt[] QuickShareHistory()
    {TvLibrary.Require();lock(gate)return state.QuickShareHistory.OrderByDescending(receipt=>receipt.Finished).ToArray();}
    public static QuickShareReceipt[] SavedQuickShareHistory()
    {TvLibrary.Require();return Storage.Read().QuickShareHistory.OrderByDescending(receipt=>receipt.Finished).ToArray();}
    public QuickShareStatus StartQuickShare(QuickShareRequest request)
    {
        if(offlineFixture)throw new IOException(I18n.Diagnostic("Quick Share is turned off in offline mode.", "575ed6c8fe04"));
        lock(gate)
        {
            var draft=ReviewQuickShare(state,request,QuickShareNativeDevice(request));
            if(!request.Confirm || request.Revision!=draft.View.Revision)
                throw new FormatException(I18n.Diagnostic("Check and confirm the Quick Share file selection again.", "07ab31ab50bc"));
            if(quickShare!=null)throw new IOException(I18n.Diagnostic("A quick share transmission is already running.", "b3443fc68ffd"));
            var cancellation=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            cancellation.CancelAfter(TimeSpan.FromHours(4));
            var operation=new QuickOperation(Guid.NewGuid().ToString("N"),cancellation);
            quickShare=operation;
            quickShareStatus=new(operation.Id,"connecting",Peer:draft.View.Receiver,TotalBytes:draft.View.Bytes,Total:draft.Files.Length,
                Transport:draft.Primary?.Transport??"Bluetooth",Route:draft.Primary?.View);
            operation.Work=Task.Run(()=>RunQuickShare(operation,draft));
            return quickShareStatus;
        }
    }
    public bool ConfirmQuickShareCode(QuickShareCode request)
    {
        TvLibrary.Require();
        lock(gate)
        {
            if(quickShare==null || request.Id!=quickShare.Id || quickShareStatus.State!="awaiting-code" ||
                !request.Confirm || request.Code!=quickShareStatus.Code || request.Code.Length!=4)
                throw new FormatException(I18n.Diagnostic("Compare and confirm the four-digit code displayed on the counterpart.", "09060b01f06e"));
            return quickShare.Verified.TrySetResult(true);
        }
    }
    public bool StopQuickShare(QuickShareStop request)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the termination of transmission.", "a11c42559d79"));
        QuickOperation? operation;
        lock(gate)operation=quickShare?.Id==request.Id?quickShare:null;
        if(operation==null)return false;
        try{operation.Cancellation.Cancel();return true;}
        catch(ObjectDisposedException){return false;}
    }
    private async Task RunQuickShare(QuickOperation operation,QuickDraft draft)
    {
        var token=operation.Cancellation.Token;
        var started=DateTimeOffset.UtcNow;
        var opened=new List<(QuickFile File,Stream Stream)>();
        var results=draft.Files.ToDictionary(file=>file.Source.Id,file=>new LocalSendFileResult(file.Source.Id,file.Attachment.Name,file.Attachment.Bytes,0,"pending"));
        QuickShareResume? resume=null;
        QuickShareNativeResume? native=null;
        NearbyConnectionsResume? connections=null;
        var connectionHashes=new Dictionary<long,string>();
        bool resumable=false;int reconnects=0;
        string? continuationProtocol=null;
        string stateName="failed";string? issue=null,lastMedium=null;
        QuickShareTransport? activeConnection=null;
        NearbyRecoveryRoute? activeRoute=draft.Primary;
        var routesUsed=new List<NearbyRecoveryPathView>();
        string Medium()=>activeConnection?.Medium is {} medium && medium!="WLAN"?medium:
            activeRoute?.Transport??activeConnection?.Medium??(draft.Radio.HasValue?"Bluetooth":lastMedium??"WLAN");
        bool Allowed()=>!token.IsCancellationRequested && !LocalUsers.Locked && Storage.Root==draft.Profile && AllowsNetworkAction("https","offer")&&
            (draft.DirectJoin==null||AllowsNetworkAction("https","fetch"));
        using var guardStop=CancellationTokenSource.CreateLinkedTokenSource(token);
        async Task Guard()
        {
            try
            {
                while(!guardStop.IsCancellationRequested && Allowed() && NearbyRecoveryRoute.Available(draft.Primary,draft.Recovery,draft.Radio.HasValue))
                    await Task.Delay(1000,guardStop.Token).ConfigureAwait(false);
                if(!guardStop.IsCancellationRequested)await operation.Cancellation.CancelAsync().ConfigureAwait(false);
            }
            catch(OperationCanceledException){}
        }
        var guard=Guard();
        void Progress(string stage,string? code=null,string? file=null)
        {
            lock(gate)
            {
                if(quickShare!=operation)return;
                quickShareStatus=new(operation.Id,stage,code,draft.View.Receiver,file,results.Values.Sum(item=>item.SentBytes),draft.View.Bytes,
                    results.Values.Count(item=>item.State is "sent" or "acknowledged"),results.Count,
                    Transport:Medium(),Resumable:resumable,Reconnects:reconnects,Route:activeConnection?.ActivePath??activeRoute?.View,
                    ContinuationProtocol:continuationProtocol);
            }
        }
        try
        {
            foreach(var file in draft.Files)
            {
                token.ThrowIfCancellationRequested();
                if(file.Text!=null){opened.Add((file,new MemoryStream(Encoding.UTF8.GetBytes(file.Text),writable:false)));continue;}
                var stream=LocalShareFiles.Open(file.Source.Path,true);bool retained=false;
                try
                {
                    if(stream.Length!=file.Source.Bytes || File.GetLastWriteTimeUtc(stream.Name).Ticks!=file.Source.Modified ||
                        LocalShareFiles.SampleSha256(stream)!=file.Source.Sample)throw new IOException(I18n.Diagnostic("The checked file has been changed.", "4fa07856bb75"));
                    opened.Add((file,stream));retained=true;
                }
                finally{if(!retained)stream.Dispose();}
            }
            if(draft.View.Resume||draft.View.NativeResume||draft.View.ConnectionsResume)
            {
                Progress("preparing");
                var identities=new List<QuickShareResume.Entry>();
                if(draft.View.NativeResume)native=new(operation.Id);
                for(int index=0;index<opened.Count;index++)
                {
                    var item=opened[index];
                    if(!Allowed())throw new OperationCanceledException(token);
                    item.Stream.Position=0;
                    byte[] digest=await SHA256.HashDataAsync(item.Stream,token).ConfigureAwait(false);
                    if(draft.View.ConnectionsResume)
                    {
                        _=NearbyConnectionsResume.DataChunks(item.File.Attachment.Bytes);
                        connectionHashes.Add(item.File.Attachment.Id,Convert.ToHexStringLower(digest));
                    }
                    else if(native==null)identities.Add(new(item.File.Attachment.Id,digest));
                    else opened[index]=(item.File with{Attachment=native.Identify(item.File.Attachment,digest)},item.Stream);
                    item.Stream.Position=0;
                }
                if(draft.View.Resume)resume=new(operation.Id,identities.ToArray());
            }
            var attachments=opened.Select(item=>item.File.Attachment).ToArray();
            QuickShareResume.Offset[] offsets=attachments.Select(file=>new QuickShareResume.Offset(file.Id,0,false)).ToArray();
            // If an upgraded WLAN connection breaks, the next attempt uses the
            // already approved initial Bluetooth endpoint. No other address or
            // adapter is discovered or selected.
            bool useUpgrade=true,preferOriginal=false;
            while(true)
            {
                bool continuation=resumable;
                bool connectionsRetry=connections!=null;
                if(!Allowed())throw new OperationCanceledException(token);
                if(continuation&&native!=null)
                {
                    for(int index=0;index<opened.Count;index++)
                    {
                        var item=opened[index];
                        opened[index]=(item.File with{Attachment=item.File.Attachment with{Id=QuickShareTransport.NewPayloadId()}},item.Stream);
                    }
                    attachments=opened.Select(item=>item.File.Attachment).ToArray();
                }
                try
                {
                    // The published Bluetooth reconnect uses the original
                    // paired device and a different RFCOMM service. Fixed
                    // TCP alternatives require our negotiated session proof.
                    activeRoute=connectionsRetry&&!connections!.PrivatePeer?null:
                        NearbyRecoveryRoute.Select(draft.Primary,draft.Recovery,reconnects,preferOriginal);
                    bool radioRoute=activeRoute==null;
                    Progress(continuation?"reconnecting":"connecting");
                    using var connecting=CancellationTokenSource.CreateLinkedTokenSource(token);
                    connecting.CancelAfter(TimeSpan.FromSeconds(reconnects>0?20:radioRoute?60:15));
                    var stream=radioRoute?
                        await WindowsRfcomm.Connect(draft.Radio!.Value,connectionsRetry?RfcommProtocol.QuickShareReconnect:RfcommProtocol.QuickShare,
                            draft.View.ConnectionsResume||draft.DirectJoin!=null,connecting.Token).ConfigureAwait(false):
                        await activeRoute!.Link.Connect(activeRoute.Peer,activeRoute.Port,connecting.Token).ConfigureAwait(false);
                    await using var connection=connectionsRetry?
                        await QuickShareTransport.Reconnect(stream,connections!,radioRoute?2:5,Allowed,token,connecting.Token,activeRoute?.Link,
                            authenticatedBluetooth:radioRoute).ConfigureAwait(false):
                        await QuickShareTransport.Connect(stream,draft.Name,radioRoute?2:5,Allowed,token,
                            radioRoute && useUpgrade?draft.Upgrade:null,activeRoute?.Link,draft.View.ConnectionsResume,
                            authenticatedBluetooth:radioRoute&&(draft.View.ConnectionsResume||draft.DirectJoin!=null),
                            directJoin:radioRoute&&useUpgrade?draft.DirectJoin:null).ConfigureAwait(false);
                    activeConnection=connection;
                    if(activeRoute!=null && !routesUsed.Contains(activeRoute.View))routesUsed.Add(activeRoute.View);
                    if(connectionsRetry)
                    {
                        using var recovering=CancellationTokenSource.CreateLinkedTokenSource(token);
                        recovering.CancelAfter(TimeSpan.FromSeconds(30));
                        offsets=await connections!.ResumeSender(connection,attachments,
                            id=>results[opened.First(item=>item.File.Attachment.Id==id).File.Source.Id].State=="acknowledged",
                            recovering.Token).ConfigureAwait(false);
                        Progress("resuming");
                    }
                    else using(var consent=CancellationTokenSource.CreateLinkedTokenSource(token))
                    {
                        consent.CancelAfter(TimeSpan.FromSeconds(continuation&&native==null?25:90));
                        await connection.Unpaired(consent.Token).ConfigureAwait(false);
                        var privateManifest=draft.View.ConnectionsResume&&connection.PrivateConnectionsResume?
                            NearbyConnectionsResume.Manifest(attachments,connectionHashes):null;
                        await connection.SendSharing(1,QuickShareTransport.Introduction(attachments,
                            resume?.Introduction(connection,continuation)??privateManifest,native?.TransferId,continuation&&native!=null),consent.Token).ConfigureAwait(false);
                        var remote=connection.NextSharing(consent.Token);
                        if(!continuation||native!=null)
                        {
                            lock(gate)operation.Verified=new(TaskCreationOptions.RunContinuationsAsynchronously);
                            Progress("awaiting-code",connection.Code);
                            var local=operation.Verified.Task.WaitAsync(consent.Token);
                            if(await Task.WhenAny(remote,local).ConfigureAwait(false)==remote)
                            {
                                var response=await remote.ConfigureAwait(false);
                                if(response.Type!=2 || response.Sharing?.Number(1)!=1)
                                {stateName="rejected";return;}
                            }
                            if(!await local.ConfigureAwait(false))throw new OperationCanceledException();
                            Progress("awaiting-receiver");
                        }
                        var accepted=await remote.ConfigureAwait(false);
                        if(accepted.Type!=2 || accepted.Sharing?.Number(1)!=1)
                        {
                            if(continuation)throw new CryptographicException(I18n.Diagnostic("Quick share sequel was rejected.", "0834fdc595e7"));
                            stateName="rejected";return;
                        }
                        if(resume!=null)
                        {
                            if(!continuation)resume.Bind(connection);
                            var confirmed=resume.ReadResponse(connection,accepted.Sharing!,attachments,continuation);
                            if(confirmed==null)
                            {
                                if(continuation)throw new CryptographicException(I18n.Diagnostic("Quick Share sequel was not confirmed.", "0a78158042a2"));
                                resume.Dispose();resume=null;
                            }
                            else
                            {
                                if(confirmed.Zip(offsets).Any(pair=>pair.First.Bytes<pair.Second.Bytes||pair.Second.Complete&&!pair.First.Complete)||
                                    confirmed.Zip(opened).Any(pair=>results[pair.Second.File.Source.Id].State=="acknowledged" && !pair.First.Complete))
                                    throw new CryptographicException(I18n.Diagnostic("An already confirmed Quick Share file is missing in the continuation.", "1493009453f0"));
                                offsets=confirmed;resumable=true;continuationProtocol="mtdl";
                            }
                        }
                        if(native!=null)
                        {
                            LocalSendFileResult Result(QuickShareTransport.Attachment file)=>results[opened.First(item=>item.File.Attachment.Id==file.Id).File.Source.Id];
                            var confirmed=native.ReadResponse(accepted.Sharing!,attachments,continuation,
                                file=>Result(file).SentBytes,file=>Result(file).State=="acknowledged");
                            if(confirmed==null)
                            {
                                if(continuation)throw new IOException(I18n.Diagnostic("The counterpart has not confirmed the native Quick Share file status.", "124bc88d7057"));
                                native=null;
                            }
                            else
                            {
                                offsets=confirmed;resumable=true;continuationProtocol="native-sharing";
                            }
                        }
                        if(draft.View.ConnectionsResume)
                        {
                            if(connection.ConnectionsReconnectAvailable)
                            {
                                connections=new(connection,true,draft.Radio.HasValue);
                                foreach(var file in attachments)connections.RegisterOutgoing(file,connectionHashes[file.Id]);
                                resumable=true;continuationProtocol=connections.CanResumePayloads?"connections":"connections-reconnect";
                            }
                            else continuationProtocol="connections-unavailable";
                        }
                    }
                    if(connection.ActivePath is {} upgradedPath && !routesUsed.Contains(upgradedPath))routesUsed.Add(upgradedPath);
                    lastMedium=Medium();
                    stateName=await SendPayloads(connection,opened,offsets,resume,native,connections,results,Allowed,Progress,token).ConfigureAwait(false);
                    if(results.Values.All(item=>item.State=="acknowledged"))stateName="acknowledged";
                    break;
                }
                catch(Exception error)when((resumable || draft.Recovery.Length>0 && activeConnection==null) && reconnects<3 && Allowed() &&
                    (connections==null||connections.CanReconnect(id=>results[opened.First(item=>item.File.Attachment.Id==id).File.Source.Id].State=="acknowledged"))&&
                    NearbyTransportInterruption.Recoverable(error) && activeConnection?.RemoteEnded!=true)
                {
                    lastMedium=Medium();
                    if(reconnects==0&&resumable&&draft.Radio.HasValue&&activeRoute==null&&lastMedium!="Bluetooth")preferOriginal=true;
                    if(draft.Radio.HasValue && lastMedium!="Bluetooth")useUpgrade=false;
                    activeConnection=null;
                    reconnects++;
                    Progress("reconnecting");
                    await Task.Delay(TimeSpan.FromSeconds(reconnects),token).ConfigureAwait(false);
                }
            }
        }
        catch(OperationCanceledException){stateName=token.IsCancellationRequested?"cancelled":"timed-out";issue="Transfer ended.";}
        catch(Exception error)when(error is not OutOfMemoryException)
        {issue=error is IOException or FormatException or CryptographicException && !error.Message.Contains("://")?
            TvLibrary.Title(error.Message,220):"Quick share connection failed.";}
        finally
        {
            await guardStop.CancelAsync().ConfigureAwait(false);await guard.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            resume?.Dispose();
            connections?.Dispose();
            foreach(var item in opened)item.Stream.Dispose();
            foreach(string id in results.Keys.ToArray())
                if(results[id].State is "pending" or "sending")results[id]=results[id] with{State="not-sent"};
            if(results.Values.All(item=>item.State=="acknowledged"))stateName="acknowledged";
            else if(stateName is not ("acknowledged" or "sent-unconfirmed") && results.Values.Any(item=>item.SentBytes>0 || item.State=="acknowledged"))stateName="partial";
            var receipt=new QuickShareReceipt(operation.Id,"send",draft.View.Receiver,started,DateTimeOffset.UtcNow,stateName,
                results.Values.ToArray(),issue,reconnects,routesUsed.ToArray(),continuationProtocol);
            try
            {
                lock(gate)
                {
                    if(quickShare==operation)
                    {
                        quickShare=null;
                        quickShareStatus=new(operation.Id,stateName,Peer:draft.View.Receiver,Bytes:receipt.Files.Sum(item=>item.SentBytes),
                            TotalBytes:draft.View.Bytes,Completed:receipt.Files.Count(item=>item.State is "sent" or "acknowledged"),
                            Total:receipt.Files.Length,Issue:issue,Transport:Medium(),
                            Resumable:resumable,Reconnects:reconnects,Route:activeConnection?.ActivePath??activeRoute?.View,
                            ContinuationProtocol:continuationProtocol);
                        if(!LocalUsers.Locked && Storage.Root==draft.Profile)
                            _=TrySaveBoundedHistory(state.QuickShareHistory,receipt,128,value=>state.QuickShareHistory=value);
                    }
                }
            }
            finally{operation.Cancellation.Dispose();}
        }
    }
    private async Task FinishQuickShare()
    {
        Task? pending;
        lock(gate)pending=quickShare?.Work;
        if(pending!=null)await pending.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }
    private static async Task<string> SendPayloads(QuickShareTransport connection,List<(QuickFile File,Stream Stream)> opened,
        QuickShareResume.Offset[] offsets,QuickShareResume? resume,QuickShareNativeResume? native,NearbyConnectionsResume? connections,
        Dictionary<string,LocalSendFileResult> results,
        Func<bool> allowed,Action<string,string?,string?> progress,CancellationToken token)
    {
        using var attempt=CancellationTokenSource.CreateLinkedTokenSource(token);
        var acknowledgements=new ConcurrentDictionary<long,bool>();
        var ready=new ConcurrentDictionary<long,bool>();
        var failed=new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        var known=opened.Select(item=>item.File.Attachment.Id).ToHashSet();
        for(int index=0;index<opened.Count;index++)
        {
            var offset=offsets[index];var item=opened[index];
            string id=item.File.Source.Id;
            results[id]=results[id] with{SentBytes=offset.Bytes,State=offset.Complete?"acknowledged":"pending",
                Sha256=resume?.Hash(offset.Id)??native?.Hash(item.File.Attachment)??connections?.Hash(offset.Id),
                HashVerified=offset.Complete&&(resume!=null||connections?.PrivatePeer==true)?true:null};
            if(offset.Complete){ready[offset.Id]=true;acknowledgements[offset.Id]=true;}
        }
        var monitor=Task.Run(async ()=>
        {
            try
            {
                while(!attempt.IsCancellationRequested)
                {
                    var message=await connection.Next(attempt.Token).ConfigureAwait(false);
                    if(message.Type==102 && ready.ContainsKey(message.Id))acknowledgements[message.Id]=true;
                    else if(message.Type==103 && known.Contains(message.Id))throw new IOException("The counterpart has rejected a file.");
                    else if(message.Type==101)throw new IOException(I18n.Diagnostic("Unexpected payload data of the Quick Share counterpart.", "3e11455862e9"));
                    else if(message.Type==104&&connections!=null)
                    {
                        if(message.Sharing==null)throw new IOException(I18n.Diagnostic("Invalid Google Connections continuation.", "adcb4be8cf72"));
                        var signal=NearbyConnectionsResume.DecodeSignal(message.Sharing);
                        var checkpoint=offsets.FirstOrDefault(value=>value.Id==signal.Payload)
                            ??throw new IOException(I18n.Diagnostic("Unknown Google Connections user data status.", "0a137c9bee23"));
                        var item=opened.First(value=>value.File.Attachment.Id==signal.Payload).File.Attachment;
                        int index=checkpoint.Complete?NearbyConnectionsResume.DataChunks(item.Bytes)+1:
                            NearbyConnectionsResume.IndexAt(item.Bytes,checkpoint.Bytes);
                        if(signal.NextIndex!=index)
                            throw new IOException(I18n.Diagnostic("Google Connections block level changed after resuming.", "0a208e97c676"));
                        if(signal.Event==NearbyConnectionsResume.Start)
                            await connection.SendConnectionsSignal(NearbyConnectionsResume.Ack,signal.Payload,index,attempt.Token).ConfigureAwait(false);
                    }
                }
            }
            catch(Exception error)when(error is not OutOfMemoryException)
            {
                if(!attempt.IsCancellationRequested)
                {
                    failed.TrySetResult(error);
                    await attempt.CancelAsync().ConfigureAwait(false);
                }
            }
        });
        bool allSent=false;
        void ApplyAcknowledgements()
        {
            foreach(var item in opened)
                if(acknowledgements.ContainsKey(item.File.Attachment.Id))
                    results[item.File.Source.Id]=results[item.File.Source.Id] with{State="acknowledged",SentBytes=item.File.Attachment.Bytes,
                        HashVerified=resume!=null||connections?.PrivatePeer==true?true:null};
        }
        try
        {
            var buffer=new byte[connections==null?512*1024:NearbyConnectionsResume.ChunkBytes];
            for(int index=0;index<opened.Count;index++)
            {
                var item=opened[index];var offset=offsets[index];
                if(offset.Complete)continue;
                if(!allowed())throw new OperationCanceledException(token);
                string id=item.File.Source.Id;var attachment=item.File.Attachment;
                using var digest=resume==null&&native==null&&connections==null?IncrementalHash.CreateHash(HashAlgorithmName.SHA256):null;
                results[id]=results[id] with{State="sending"};
                long position=offset.Bytes;
                int chunkIndex=connections==null?0:NearbyConnectionsResume.IndexAt(attachment.Bytes,position);
                item.Stream.Position=position;
                native?.RecordSent(attachment,0);
                while(position<attachment.Bytes)
                {
                    attempt.Token.ThrowIfCancellationRequested();
                    int wanted=(int)Math.Min(buffer.Length,attachment.Bytes-position);
                    int count;
                    if(connections!=null)
                    {
                        // A reconnect checkpoint is a stable chunk index,
                        // so short disk reads must not alter the block layout.
                        try{await item.Stream.ReadExactlyAsync(buffer.AsMemory(0,wanted),attempt.Token).ConfigureAwait(false);}
                        catch(EndOfStreamException){throw new IOException(I18n.Diagnostic("The confirmed Quick Share file has been shortened.", "dd45aeabd1c1"));}
                        count=wanted;
                    }
                    else count=await item.Stream.ReadAsync(buffer.AsMemory(0,wanted),attempt.Token).ConfigureAwait(false);
                    if(count==0)throw new IOException(I18n.Diagnostic("Quick-Share file has been shortened.", "c74f473def2e"));
                    digest?.AppendData(buffer,0,count);
                    if(connections!=null)
                    {
                        connections.Attempt(attachment.Id,chunkIndex);
                        if(connections.CanResumePayloads)
                            await connection.SendConnectionsChunk(attachment,position,chunkIndex,buffer.AsSpan(0,count).ToArray(),false,
                                attempt.Token).ConfigureAwait(false);
                        else await connection.SendChunk(attachment,position,buffer.AsSpan(0,count).ToArray(),false,attempt.Token).ConfigureAwait(false);
                        chunkIndex++;
                    }
                    else if(native!=null)
                        await connection.SendNativeChunk(attachment,position,offset.Bytes,chunkIndex++,buffer.AsSpan(0,count).ToArray(),false,attempt.Token).ConfigureAwait(false);
                    else await connection.SendChunk(attachment,position,buffer.AsSpan(0,count).ToArray(),false,attempt.Token).ConfigureAwait(false);
                    position+=count;results[id]=results[id] with{SentBytes=position};
                    native?.RecordSent(attachment,position-offset.Bytes);
                    ApplyAcknowledgements();progress("sending",null,attachment.Name);
                }
                ready[attachment.Id]=true;
                if(connections!=null)
                {
                    connections.Attempt(attachment.Id,chunkIndex);
                    if(connections.CanResumePayloads)
                        await connection.SendConnectionsChunk(attachment,position,chunkIndex,[],true,attempt.Token).ConfigureAwait(false);
                    else await connection.SendChunk(attachment,position,[],true,attempt.Token).ConfigureAwait(false);
                }
                else if(native!=null)
                    await connection.SendNativeChunk(attachment,position,offset.Bytes,chunkIndex,[],true,attempt.Token).ConfigureAwait(false);
                else await connection.SendChunk(attachment,position,[],true,attempt.Token).ConfigureAwait(false);
                string? hash=item.File.Text!=null?null:resume?.Hash(attachment.Id)??native?.Hash(attachment)??connections?.Hash(attachment.Id)??
                    Convert.ToHexStringLower(digest!.GetHashAndReset());
                results[id]=results[id] with{State="sent",Sha256=hash};
                ApplyAcknowledgements();progress("sending",null,attachment.Name);
            }
            allSent=true;
            progress("awaiting-acknowledgement",null,null);
            long deadline=Environment.TickCount64+(resume==null&&native==null&&connections==null?3000:12000);
            while(Environment.TickCount64<deadline && acknowledgements.Count<opened.Count)
                await Task.Delay(100,attempt.Token).ConfigureAwait(false);
            ApplyAcknowledgements();
            if((resume!=null||connections?.PrivatePeer==true)&&acknowledgements.Count!=opened.Count)
                throw new QuickShareConnectionLostException(new TimeoutException(I18n.Diagnostic("File confirmation missing.", "c6841a2aab88")));
            try{await connection.End(token).ConfigureAwait(false);}
            catch(Exception error)when(error is IOException or OperationCanceledException or ObjectDisposedException){}
            return acknowledgements.Count==opened.Count?"acknowledged":"sent-unconfirmed";
        }
        catch(OperationCanceledException)when(!token.IsCancellationRequested && failed.Task.IsCompletedSuccessfully)
        {
            ApplyAcknowledgements();
            if(acknowledgements.Count==opened.Count)return "acknowledged";
            var error=failed.Task.Result;
            if(resume==null&&allSent&&(connection.RemoteEnded||native==null&&connections?.PrivatePeer!=true&&
                NearbyTransportInterruption.Recoverable(error)))return "sent-unconfirmed";
            throw error;
        }
        finally
        {
            await attempt.CancelAsync().ConfigureAwait(false);
            await monitor.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            ApplyAcknowledgements();
        }
    }
}
