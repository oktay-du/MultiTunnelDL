using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

public sealed record QuickShareReceiveRequest(string Adapter,string Sender,string Directory,string Name="MultiTunnelDL",int Port=0,
    int Minutes=10,long MaximumBytes=1073741824,bool Discovery=true,string? Revision=null,bool Confirm=false,bool Bluetooth=false,
    NearbyLanPath? Upgrade=null,bool Resume=false,NearbyRecoveryPath[]? RecoveryRoutes=null,string? AdapterId=null,bool NativeResume=false,
    bool ConnectionsResume=false,NearbyDirectOfferRequest? DirectOffer=null);
public sealed record QuickShareReceiveReview(string Revision,string Adapter,string Sender,string Name,int Port,int Minutes,long MaximumBytes,bool Discovery,bool Bluetooth=false,
    NearbyLanPathReview? Upgrade=null,bool Resume=false,NearbyRecoveryPathView[]? RecoveryRoutes=null,bool NativeResume=false,
    bool ConnectionsResume=false,NearbyDirectOfferReview? DirectOffer=null);
public sealed record QuickShareIncoming(string Id,string Revision,string Name,string Code,LocalSendIncomingFile[] Files,long Bytes,bool Resumable=false,
    bool NativeResume=false,bool Continuation=false,long ExistingBytes=0,bool ConnectionsResume=false,int ConnectionsVersion=0);
public sealed record QuickShareReceiveStatus(string? Id=null,string State="idle",string? Adapter=null,int Port=0,DateTimeOffset? Until=null,
    string? Discovery=null,QuickShareIncoming? Offer=null,long Received=0,int Completed=0,string? Issue=null,string? LastMessage=null,string? Transport=null,
    bool Resumable=false,int Reconnects=0,NearbyRecoveryPathView? Route=null,NearbyRecoveryPathView[]? Routes=null,string? ContinuationProtocol=null);
public sealed record QuickShareReceiveApproval(string Id,string Offer,string Revision,string? Code,bool Accept,bool Confirm);

internal sealed class QuickShareReceiver:IAsyncDisposable
{
    private sealed class Income(QuickShareTransport.Attachment attachment)
    {
        internal readonly QuickShareTransport.Attachment Attachment=attachment;
        internal string? Staging;
        internal Stream? Stream;
        internal IncrementalHash? Digest;
        internal long Bytes;
        internal LocalSendFileResult? Result;
        internal long NativeBase;
        internal long WirePayload=attachment.Id;
        internal long PayloadStarted=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        internal int NextIndex;
        internal string? ExpectedConnectionsHash;
        internal readonly List<QuickShareNativeResume.PayloadPart> NativeParts=[];
        internal void RememberNative()
        {
            long length=Bytes-NativeBase;
            if(length>0&&!NativeParts.Any(part=>part.Id==WirePayload))
                NativeParts.Add(new(WirePayload,PayloadStarted,length));
        }
        internal QuickShareNativeResume.FileState NativeState()=>new(Attachment.AttachmentHash!.Value,Bytes,NativeParts.ToArray());
    }
    private sealed class Transfer(QuickShareIncoming offer)
    {
        internal readonly QuickShareIncoming Offer=offer;
        internal readonly TaskCompletionSource<bool> Decision=new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    private readonly string adapter,sender;
    private readonly string directory;
    private readonly Func<bool> allowed;
    private readonly long maximum;
    private readonly bool resumeEnabled,nativeEnabled,connectionsEnabled;
    private readonly ulong? radio;
    private readonly NearbyRecoveryListener listener;
    private readonly NearbyLanRoute? upgrade;
    private readonly NearbyDirectOffer? directOffer;
    private readonly int initialMedium;
    private QuickShareTransport? activeConnection;
    private readonly CancellationTokenSource lifetime;
    private readonly Func<string,LocalSendIncomingFile,string,CancellationToken,LocalSendFileResult> publish;
    private readonly Action<QuickShareReceipt> history;
    private readonly object gate=new(),closeGate=new();
    private readonly Task serve,guard,discovery;
    private Task? close;
    private Transfer? pending;
    private string state="listening",advertisement="off";
    private string? issue;
    private string? lastMessage;
    private long bytes;
    private int completed;
    private bool resumable;
    private string? continuationProtocol;
    private int reconnects;
    private NearbyRecoveryRoute? activeRoute;
    internal string Id{get;}=Guid.NewGuid().ToString("N");
    internal DateTimeOffset Until{get;}
    internal int Port{get;}
    internal bool Active=>!lifetime.IsCancellationRequested && !serve.IsCompleted;
    internal QuickShareReceiver(QuickShareReceiveReview plan,LocalLink? link,IPAddress? peer,NearbyRecoveryListener listener,string directory,Func<bool> allowed,
        Func<string,LocalSendIncomingFile,string,CancellationToken,LocalSendFileResult> publish,Action<QuickShareReceipt> history,CancellationToken owner,
        NearbyLanRoute? upgrade=null,NearbyDirectOffer? directOffer=null)
    {
        OfflineTestGuard.RequireLive("Quick-Share-Dateiempfang");
        adapter=plan.Adapter;sender=plan.Sender;this.listener=listener;this.directory=directory;this.allowed=allowed;this.publish=publish;this.history=history;
        maximum=plan.MaximumBytes;resumeEnabled=plan.Resume;nativeEnabled=plan.NativeResume;connectionsEnabled=plan.ConnectionsResume;
        radio=plan.Bluetooth?WindowsRfcomm.Address(plan.Sender):null;
        this.upgrade=upgrade;this.directOffer=directOffer;initialMedium=plan.Bluetooth?2:5;
        lifetime=CancellationTokenSource.CreateLinkedTokenSource(owner);
        Until=DateTimeOffset.UtcNow.AddMinutes(plan.Minutes);
        lifetime.CancelAfter(TimeSpan.FromMinutes(plan.Minutes));
        try
        {
            if(!allowed())throw new IOException(I18n.Diagnostic("Quick share release has been revoked.", "fa0b01b53ca4"));
            Port=listener.Port;if(plan.Bluetooth)advertisement="bluetooth";
            serve=Serve();guard=Guard();
            discovery=plan.Discovery && link!=null && peer!=null?QuickShareMdns.Advertise(link.Address,peer,Port,plan.Name,Permitted,
                value=>{lock(gate)advertisement=value;},lifetime.Token):Task.CompletedTask;
        }
        catch{lifetime.Dispose();throw;}
    }
    private bool Permitted()
    {
        if(lifetime.IsCancellationRequested)return false;
        try{return allowed();}
        catch(Exception error)when(error is IOException or UnauthorizedAccessException or FormatException or InvalidOperationException){return false;}
    }
    internal QuickShareReceiveStatus View()
    {
        lock(gate)return new(Id,Active?state:"closed",adapter,Port,Until,advertisement,
            state=="awaiting-approval"?pending?.Offer:null,bytes,completed,issue,Active?lastMessage:null,
            activeConnection?.Medium is {} medium && medium!="WLAN"?medium:
                activeRoute?.Transport??activeConnection?.Medium??(initialMedium==2?"Bluetooth":"WLAN"),resumable,reconnects,
            activeConnection?.ActivePath??activeRoute?.View,listener.Routes,continuationProtocol);
    }
    internal bool Approve(QuickShareReceiveApproval request)
    {
        lock(gate)
        {
            if(!request.Confirm || !Permitted() || request.Id!=Id || pending==null || state!="awaiting-approval" ||
                pending.Offer.Id!=request.Offer || pending.Offer.Revision!=request.Revision ||
                request.Accept && pending.Offer.Code!=request.Code)
                throw new FormatException(I18n.Diagnostic("Confirm the current file list and the four-digit Quick Share code.", "73b276df932b"));
            return pending.Decision.TrySetResult(request.Accept);
        }
    }
    private async Task Guard()
    {
        try
        {
            while(Permitted() && listener.Available)await Task.Delay(1000,lifetime.Token).ConfigureAwait(false);
        }
        catch(OperationCanceledException){}
        finally{if(!lifetime.IsCancellationRequested)await lifetime.CancelAsync().ConfigureAwait(false);}
    }
    private async Task Serve()
    {
        var token=lifetime.Token;
        try
        {
            while(Permitted())
            {
                var client=await listener.Accept(token).ConfigureAwait(false);
                using var stream=client.Stream;
                if(!Permitted())continue;
                await Receive(client,token).ConfigureAwait(false);
            }
        }
        catch(Exception error)when(error is IOException or SocketException or OperationCanceledException or ObjectDisposedException){}
        finally
        {
            await lifetime.CancelAsync().ConfigureAwait(false);await listener.DisposeAsync().ConfigureAwait(false);
            lock(gate){state="closed";pending=null;lastMessage=null;}
        }
    }
    private static string FileId(long id)=>id.ToString(CultureInfo.InvariantCulture);
    private static LocalSendIncomingFile Metadata(QuickShareTransport.Attachment attachment,QuickShareResume? resume=null,string? connectionsHash=null)=>
        new(FileId(attachment.Id),attachment.Name,attachment.Bytes,attachment.Mime,resume?.Hash(attachment.Id)??connectionsHash);
    private async Task Receive(NearbyAcceptedTransfer client,CancellationToken token)
    {
        var started=DateTimeOffset.UtcNow;
        string transferId=Guid.NewGuid().ToString("N"),outcome="failed";
        string? failure=null;
        var incoming=new Dictionary<long,Income>();
        var routesUsed=new List<NearbyRecoveryPathView>();
        if(client.Route!=null)routesUsed.Add(client.Route.View);
        QuickShareResume? resume=null;
        QuickShareNativeResume.Offer? native=null;
        NearbyConnectionsResume? connections=null;
        QuickShareTransport? connection=null;
        lock(gate){state="connecting";issue=null;bytes=0;completed=0;pending=null;resumable=false;reconnects=0;activeRoute=client.Route;continuationProtocol=null;}
        try
        {
            var accepted=await QuickShareTransport.Accept(client.Stream,Permitted,token,client.Bluetooth?upgrade:null,
                client.Bluetooth?2:5,client.Route?.Link,connectionsEnabled,client.Bluetooth&&(connectionsEnabled||directOffer!=null),
                directOffer:client.Bluetooth?directOffer:null).ConfigureAwait(false);
            connection=accepted.Transport;
            lock(gate)activeConnection=connection;
            using(var consent=CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                consent.CancelAfter(TimeSpan.FromSeconds(90));
                await connection.Unpaired(consent.Token).ConfigureAwait(false);
                var introduction=await connection.NextSharing(consent.Token).ConfigureAwait(false);
                if(introduction.Type!=1 || introduction.Sharing==null)throw new IOException(I18n.Diagnostic("Quick-share file list is missing.", "4641c9699d51"));
                if(connection.ActivePath is {} upgradedPath && !routesUsed.Contains(upgradedPath))routesUsed.Add(upgradedPath);
                var files=QuickShareTransport.ReadIntroduction(introduction.Sharing,maximum,allowNativeContinuation:nativeEnabled);
                var proposed=QuickShareResume.ReadOffer(introduction.Sharing,files);
                if(proposed is {} extension)
                {
                    if(extension.Continuation)
                    {
                        extension.Session.Dispose();
                        outcome="rejected";failure="No suitable confirmed quick share offer for continuation exists.";
                        await connection.SendSharing(2,NearbyWire.Write(NearbyWire.Integer(1,2)),consent.Token).ConfigureAwait(false);
                        return;
                    }
                    if(resumeEnabled)resume=extension.Session;
                    else extension.Session.Dispose();
                }
                if(nativeEnabled&&resume==null)
                {
                    native=QuickShareNativeResume.ReadOffer(introduction.Sharing,files);
                    if(native is {Continuation:true})
                    {
                        outcome="rejected";failure="No matching confirmed native quick share offer for continuation exists.";
                        await connection.SendSharing(2,NearbyWire.Write(NearbyWire.Integer(1,2)),consent.Token).ConfigureAwait(false);
                        return;
                    }
                }
                long total=files.Sum(file=>file.Bytes);
                bool lowerRecovery=connectionsEnabled&&connection.ConnectionsReconnectAvailable&&files.All(file=>file.TextType==0);
                var hashes=lowerRecovery&&connection.PrivateConnectionsResume&&resume==null&&native==null?
                    NearbyConnectionsResume.ReadManifest(introduction.Sharing,files):null;
                foreach(var file in files)incoming.Add(file.Id,new(file){ExpectedConnectionsHash=hashes?.GetValueOrDefault(file.Id)});
                var metadata=files.Select(file=>Metadata(file,resume,hashes?.GetValueOrDefault(file.Id))).ToArray();
                string revision=TvLibrary.Hash(System.Text.Json.JsonSerializer.Serialize(new{Id,Transfer=transferId,Files=metadata,
                    Resume=resume!=null,Native=native?.TransferId,Connections=lowerRecovery,Version=lowerRecovery?connection.ConnectionsVersion:0},Storage.Json));
                var offer=new QuickShareIncoming(transferId,revision,accepted.Sender,connection.Code,metadata,total,
                    resume!=null||native!=null||lowerRecovery,native!=null,ConnectionsResume:lowerRecovery,
                    ConnectionsVersion:lowerRecovery?connection.ConnectionsVersion:0);
                var transfer=new Transfer(offer);
                lock(gate){pending=transfer;state="awaiting-approval";}
                bool decision=await transfer.Decision.Task.WaitAsync(consent.Token).ConfigureAwait(false);
                lock(gate){pending=null;state="receiving";}
                if(!decision)
                {await connection.SendSharing(2,NearbyWire.Write(NearbyWire.Integer(1,2)),token).ConfigureAwait(false);outcome="rejected";return;}
                if(!Permitted())throw new OperationCanceledException(token);
                string verified=LocalShareFiles.ValidateLocalOutputDirectory(directory);
                if(verified!=directory || !Directory.Exists(verified))throw new IOException(I18n.Diagnostic("The reception folder has been changed.", "ece7d1ba186c"));
                long diskBytes=files.Where(file=>file.TextType==0).Sum(file=>file.Bytes);
                if(diskBytes>0 && new DriveInfo(Path.GetPathRoot(directory)!).AvailableFreeSpace<diskBytes)
                {await connection.SendSharing(2,NearbyWire.Write(NearbyWire.Integer(1,3)),token).ConfigureAwait(false);outcome="no-space";return;}
                foreach(var file in files.Where(file=>file.TextType!=0))connection.ExpectText(file);
                if(resume!=null)
                {
                    resume.Bind(connection);
                    await connection.SendSharing(2,resume.Response(connection,Offsets(incoming),false),token).ConfigureAwait(false);
                    lock(gate){resumable=true;continuationProtocol="mtdl";}
                }
                else if(native!=null)
                {
                    await connection.SendSharing(2,QuickShareNativeResume.Response(incoming.Values.Select(file=>file.NativeState())),token).ConfigureAwait(false);
                    lock(gate){resumable=true;continuationProtocol="native-sharing";}
                }
                else if(lowerRecovery)
                {
                    connections=new(connection,false,radio.HasValue);
                    await connection.SendSharing(2,NearbyWire.Write(NearbyWire.Integer(1,1)),token).ConfigureAwait(false);
                    lock(gate){resumable=true;continuationProtocol=connections.CanResumePayloads?"connections":"connections-reconnect";}
                }
                else await connection.SendSharing(2,NearbyWire.Write(NearbyWire.Integer(1,1)),token).ConfigureAwait(false);
                if(connectionsEnabled&&!lowerRecovery)
                    lock(gate)continuationProtocol="connections-unavailable";
            }
            while(true)
            {
                try
                {
                    await ReceiveChunks(connection,incoming,resume,native!=null,connections,reconnects>0,token).ConfigureAwait(false);
                    break;
                }
                catch(QuickShareConnectionLostException)when((resume!=null||native!=null||connections!=null) && reconnects<3 && Permitted() &&
                    (connections==null||connections.CanResumePayloads||incoming.Values.All(file=>file.Result!=null||file.NextIndex==0))&&
                    listener.Available && !connection.RemoteEnded)
                {
                    await connection.DisposeAsync().ConfigureAwait(false);connection=null;
                    lock(gate){activeConnection=null;state="reconnecting";}
                    if(connections!=null)
                        connection=await ResumeConnectionsConnection(connections,routesUsed,token).ConfigureAwait(false);
                    else if(native!=null)
                    {
                        foreach(var file in incoming.Values)file.RememberNative();
                        connection=await ResumeNativeConnection(incoming,native,transferId,routesUsed,token).ConfigureAwait(false);
                    }
                    else connection=await ResumeConnection(incoming,resume!,routesUsed,token).ConfigureAwait(false);
                }
            }
            outcome=incoming.Values.All(file=>file.Result?.State=="received")?"received":"partial";
            // Give the sender a short opportunity to receive the last ACK.
            try{await connection.End(token).ConfigureAwait(false);}
            catch(Exception error)when(error is IOException or SocketException or OperationCanceledException){}
        }
        catch(OperationCanceledException){outcome="cancelled";failure="Quick share reception has ended.";}
        catch(Exception error)when(error is not OutOfMemoryException)
        {failure=error is IOException or FormatException or CryptographicException && !error.Message.Contains("://")?
            TvLibrary.Title(error.Message,220):"Quick share reception failed.";}
        finally
        {
            if(connection!=null)await connection.DisposeAsync().ConfigureAwait(false);
            resume?.Dispose();
            connections?.Dispose();
            foreach(var file in incoming.Values)
            {
                file.Stream?.Dispose();file.Digest?.Dispose();
                if(file.Staging!=null)
                    try{File.Delete(file.Staging);}
                    catch(Exception error)when(error is IOException or UnauthorizedAccessException){}
            }
            if(outcome!="received" && incoming.Count>0 && incoming.Values.All(file=>file.Result?.State=="received"))
                outcome="received";
            else if(outcome!="received" && incoming.Values.Any(file=>file.Result!=null))outcome="partial";
            if(incoming.Count>0)
            {
                var receipt=new QuickShareReceipt(transferId,"receive",sender,started,DateTimeOffset.UtcNow,outcome,
                    incoming.Values.Select(file=>file.Result??new LocalSendFileResult(FileId(file.Attachment.Id),file.Attachment.Name,
                        file.Attachment.Bytes,file.Bytes,"not-received")).ToArray(),failure,reconnects,routesUsed.ToArray(),continuationProtocol);
                try{history(receipt);}
                catch(Exception error)when(error is IOException or UnauthorizedAccessException){}
            }
            lock(gate){pending=null;activeConnection=null;state="listening";issue=failure??(outcome=="received"?
                incoming.Values.Any(file=>file.Attachment.TextType!=0)?"transmission received.":"files stored.":null);}
        }
    }
    private static QuickShareResume.Offset[] Offsets(Dictionary<long,Income> incoming)=>
        incoming.Values.Select(file=>new QuickShareResume.Offset(file.Attachment.Id,file.Bytes,file.Result!=null)).ToArray();

    private async Task<QuickShareTransport> ResumeConnection(Dictionary<long,Income> incoming,QuickShareResume resume,
        List<NearbyRecoveryPathView> routesUsed,CancellationToken token)
    {
        var expected=incoming.Values.Select(file=>file.Attachment).ToArray();
        using var waiting=CancellationTokenSource.CreateLinkedTokenSource(token);
        waiting.CancelAfter(TimeSpan.FromSeconds(90));
        while(reconnects<3 && Permitted())
        {
            lock(gate)reconnects++;
            QuickShareTransport? connection=null;
            try
            {
                var client=await listener.Accept(waiting.Token).ConfigureAwait(false);
                var accepted=await QuickShareTransport.Accept(client.Stream,Permitted,token,client.Bluetooth?upgrade:null,
                    client.Bluetooth?2:5,client.Route?.Link,authenticatedBluetooth:client.Bluetooth&&directOffer!=null,
                    directOffer:client.Bluetooth?directOffer:null).ConfigureAwait(false);
                connection=accepted.Transport;
                using var consent=CancellationTokenSource.CreateLinkedTokenSource(waiting.Token);
                consent.CancelAfter(TimeSpan.FromSeconds(25));
                await connection.Unpaired(consent.Token).ConfigureAwait(false);
                var introduction=await connection.NextSharing(consent.Token).ConfigureAwait(false);
                if(introduction.Type!=1 || introduction.Sharing==null)throw new FormatException(I18n.Diagnostic("Quick share continuation offer is missing.", "ad79e5762cc4"));
                var attachments=QuickShareTransport.ReadIntroduction(introduction.Sharing,maximum);
                var proposed=QuickShareResume.ReadOffer(introduction.Sharing,attachments);
                if(proposed is not {} extension)throw new CryptographicException(I18n.Diagnostic("The counterpart did not send a proof of continuation.", "8f222d0a7a09"));
                using(extension.Session)
                {
                    if(!extension.Continuation || !expected.SequenceEqual(attachments))
                        throw new CryptographicException(I18n.Diagnostic("The confirmed Quick Share file list does not match.", "08fb2c7457e9"));
                    resume.VerifyContinuation(connection,extension.Session,extension.Proof);
                }
                if(!Permitted() || LocalShareFiles.ValidateLocalOutputDirectory(directory)!=directory || !Directory.Exists(directory))
                    throw new IOException(I18n.Diagnostic("The confirmed Quick Share reception is no longer available.", "ba20354b7e6e"));
                foreach(var file in incoming.Values.Where(file=>file.Result==null && file.Stream!=null))
                {
                    if(file.Stream!.Length!=file.Bytes)throw new IOException(I18n.Diagnostic("The cached Quick Share file length is not correct.", "7058a640e41c"));
                    file.Stream.Position=file.Bytes;
                }
                await connection.SendSharing(2,resume.Response(connection,Offsets(incoming),true),consent.Token).ConfigureAwait(false);
                if(client.Route!=null && !routesUsed.Contains(client.Route.View))routesUsed.Add(client.Route.View);
                if(connection.ActivePath is {} upgradedPath && !routesUsed.Contains(upgradedPath))routesUsed.Add(upgradedPath);
                lock(gate){activeConnection=connection;activeRoute=client.Route;state="receiving";}
                var result=connection;connection=null;return result;
            }
            catch(Exception error)when(!waiting.IsCancellationRequested && Permitted() &&
                error is IOException or FormatException or CryptographicException or SocketException or OperationCanceledException)
            {
                if(connection!=null)
                {
                    using var reject=CancellationTokenSource.CreateLinkedTokenSource(waiting.Token);
                    reject.CancelAfter(TimeSpan.FromSeconds(2));
                    try{await connection.SendSharing(2,NearbyWire.Write(NearbyWire.Integer(1,2)),reject.Token).ConfigureAwait(false);}
                    catch(Exception rejection)when(rejection is IOException or OperationCanceledException or ObjectDisposedException or SocketException){}
                }
            }
            finally{if(connection!=null)await connection.DisposeAsync().ConfigureAwait(false);}
        }
        token.ThrowIfCancellationRequested();
        throw new IOException(I18n.Diagnostic("The confirmed Quick Share counterpart could not be reconnected in time.", "7f5249db09f5"));
    }
    private async Task<QuickShareTransport> ResumeNativeConnection(Dictionary<long,Income> incoming,QuickShareNativeResume.Offer original,
        string transferId,List<NearbyRecoveryPathView> routesUsed,CancellationToken token)
    {
        using var waiting=CancellationTokenSource.CreateLinkedTokenSource(token);
        waiting.CancelAfter(TimeSpan.FromSeconds(120));
        while(reconnects<3&&Permitted())
        {
            lock(gate)reconnects++;
            QuickShareTransport? connection=null;bool rejected=false;
            try
            {
                var client=await listener.Accept(waiting.Token).ConfigureAwait(false);
                var accepted=await QuickShareTransport.Accept(client.Stream,Permitted,token,client.Bluetooth?upgrade:null,
                    client.Bluetooth?2:5,client.Route?.Link,authenticatedBluetooth:client.Bluetooth&&directOffer!=null,
                    directOffer:client.Bluetooth?directOffer:null).ConfigureAwait(false);
                connection=accepted.Transport;
                using var consent=CancellationTokenSource.CreateLinkedTokenSource(waiting.Token);
                consent.CancelAfter(TimeSpan.FromSeconds(90));
                await connection.Unpaired(consent.Token).ConfigureAwait(false);
                var introduction=await connection.NextSharing(consent.Token).ConfigureAwait(false);
                if(introduction.Type!=1||introduction.Sharing==null)throw new FormatException(I18n.Diagnostic("The native Quick Share continuation offer is missing.", "3dac0c8de192"));
                var attachments=QuickShareTransport.ReadIntroduction(introduction.Sharing,maximum,allowNativeContinuation:true);
                var offer=QuickShareNativeResume.ReadOffer(introduction.Sharing,attachments);
                if(offer==null||!QuickShareNativeResume.Matches(original,offer))
                    throw new IOException(I18n.Diagnostic("The native Quick Share file list does not match the confirmed offer.", "6b79d3f3f6b4"));
                var remapped=new Dictionary<long,Income>();
                foreach(var attachment in attachments)
                {
                    var file=incoming.Values.Single(item=>item.Attachment.AttachmentHash==attachment.AttachmentHash);
                    if(file.NativeParts.Any(part=>part.Id==attachment.Id))
                        throw new IOException(I18n.Diagnostic("The native Quick Share continuation uses an earlier payload data identifier again.", "a1d15c2479b4"));
                    remapped.Add(attachment.Id,file);
                }
                var metadata=remapped.Values.Select(file=>Metadata(file.Attachment)).ToArray();
                long existing=remapped.Values.Sum(file=>file.Bytes);
                string revision=TvLibrary.Hash(System.Text.Json.JsonSerializer.Serialize(new
                {
                    Id,Transfer=transferId,Native=offer.TransferId,connection.Code,
                    Files=attachments,Existing=remapped.Values.Select(file=>file.NativeState()).ToArray()
                },Storage.Json));
                var decision=new Transfer(new(transferId,revision,accepted.Sender,connection.Code,metadata,
                    metadata.Sum(file=>file.Bytes),true,true,true,existing));
                lock(gate){pending=decision;state="awaiting-approval";activeConnection=connection;activeRoute=client.Route;}
                bool approved=await decision.Decision.Task.WaitAsync(consent.Token).ConfigureAwait(false);
                lock(gate){pending=null;state="reconnecting";}
                if(!approved)
                {
                    rejected=true;
                    await connection.SendSharing(2,NearbyWire.Write(NearbyWire.Integer(1,2)),consent.Token).ConfigureAwait(false);
                    throw new OperationCanceledException(I18n.Diagnostic("The new Quick Share comparison code was rejected.", "517210c4ebde"));
                }
                if(!Permitted()||LocalShareFiles.ValidateLocalOutputDirectory(directory)!=directory||!Directory.Exists(directory))
                    throw new IOException(I18n.Diagnostic("The confirmed Quick Share reception is no longer available.", "ba20354b7e6e"));
                foreach(var file in remapped.Values)
                {
                    if(file.Stream!=null)
                    {
                        if(file.Stream.Length!=file.Bytes)throw new IOException(I18n.Diagnostic("The cached Quick Share file length is not correct.", "7058a640e41c"));
                        file.Stream.Position=file.Bytes;
                    }
                    else if(file.Result==null&&file.Bytes!=0)throw new IOException(I18n.Diagnostic("The local quick-share intermediate is missing.", "1dddf9f574b9"));
                }
                foreach(var file in remapped.Values.Where(file=>file.Result==null&&file.Stream!=null&&file.Bytes==file.Attachment.Bytes))
                    await PublishCompletedFile(file,null,token).ConfigureAwait(false);
                await connection.SendSharing(2,QuickShareNativeResume.Response(remapped.Values.Select(file=>file.NativeState())),
                    consent.Token).ConfigureAwait(false);
                incoming.Clear();
                foreach(var entry in remapped)
                {
                    var file=entry.Value;file.NativeBase=file.Bytes;file.WirePayload=entry.Key;
                    file.NextIndex=0;file.PayloadStarted=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();incoming.Add(entry.Key,file);
                }
                if(client.Route!=null&&!routesUsed.Contains(client.Route.View))routesUsed.Add(client.Route.View);
                if(connection.ActivePath is {} upgradedPath&&!routesUsed.Contains(upgradedPath))routesUsed.Add(upgradedPath);
                lock(gate){activeConnection=connection;activeRoute=client.Route;state="receiving";}
                var result=connection;connection=null;return result;
            }
            catch(Exception error)when(!rejected&&!waiting.IsCancellationRequested&&Permitted()&&
                error is IOException or FormatException or CryptographicException or SocketException or OperationCanceledException)
            {
                if(connection!=null)
                {
                    using var reject=CancellationTokenSource.CreateLinkedTokenSource(waiting.Token);
                    reject.CancelAfter(TimeSpan.FromSeconds(2));
                    try{await connection.SendSharing(2,NearbyWire.Write(NearbyWire.Integer(1,2)),reject.Token).ConfigureAwait(false);}
                    catch(Exception rejection)when(rejection is IOException or SocketException or OperationCanceledException or ObjectDisposedException){}
                }
            }
            finally
            {
                if(connection!=null)
                {
                    lock(gate){pending=null;activeConnection=null;state="reconnecting";}
                    await connection.DisposeAsync().ConfigureAwait(false);
                }
            }
        }
        token.ThrowIfCancellationRequested();
        throw new IOException(I18n.Diagnostic("The native Quick Share counterpart could not be confirmed again.", "77682f83cb28"));
    }
    private async Task<QuickShareTransport> ResumeConnectionsConnection(NearbyConnectionsResume session,List<NearbyRecoveryPathView> routesUsed,
        CancellationToken token)
    {
        using var waiting=CancellationTokenSource.CreateLinkedTokenSource(token);
        waiting.CancelAfter(TimeSpan.FromSeconds(60));
        IPrivatePeerListener? reconnectRadio=null;
        bool allowTcp=session.PrivatePeer&&listener.Routes.Length>0;
        try
        {
            if(radio.HasValue&&session.Bluetooth)
            {
                try
                {
                    reconnectRadio=await WindowsRfcomm.Listen(radio.Value,RfcommProtocol.QuickShareReconnect,true,waiting.Token)
                        .ConfigureAwait(false);
                }
                catch(Exception error)when(allowTcp&&!waiting.IsCancellationRequested&&
                    error is IOException or SocketException or OperationCanceledException){}
            }
            if(reconnectRadio==null&&!allowTcp)throw new IOException(I18n.Diagnostic("No confirmed Google connections reconnection path available.", "e69b07aa87b0"));
            for(int attempt=0;attempt<5&&!waiting.IsCancellationRequested&&Permitted();attempt++)
            {
                NearbyAcceptedTransfer? accepted=null;QuickShareTransport? replacement=null;
                try
                {
                    accepted=await listener.AcceptConnections(reconnectRadio,allowTcp,waiting.Token).ConfigureAwait(false);
                    replacement=await QuickShareTransport.Reconnect(accepted.Stream,session,accepted.Bluetooth?2:5,
                        Permitted,token,waiting.Token,accepted.Route?.Link,authenticatedBluetooth:accepted.Bluetooth).ConfigureAwait(false);
                    if(!Permitted())throw new OperationCanceledException(token);
                    if(accepted.Route!=null&&!routesUsed.Contains(accepted.Route.View))routesUsed.Add(accepted.Route.View);
                    lock(gate)
                    {
                        activeConnection=replacement;activeRoute=accepted.Route;reconnects++;state="receiving";
                    }
                    var result=replacement;replacement=null;accepted=null;return result;
                }
                catch(Exception error)when(!waiting.IsCancellationRequested&&Permitted()&&
                    error is IOException or SocketException or OperationCanceledException or CryptographicException or FormatException){}
                finally
                {
                    if(replacement!=null)await replacement.DisposeAsync().ConfigureAwait(false);
                    accepted?.Stream.Dispose();
                }
            }
            token.ThrowIfCancellationRequested();
            throw new IOException(I18n.Diagnostic("The confirmed Google Connections session could not be resumed.", "c69029aa1932"));
        }
        finally{if(reconnectRadio!=null)await reconnectRadio.DisposeAsync().ConfigureAwait(false);}
    }
    private async Task ReceiveChunks(QuickShareTransport connection,Dictionary<long,Income> incoming,QuickShareResume? resume,bool native,
        NearbyConnectionsResume? connections,bool recovering,CancellationToken token)
    {
        bool indexed=native||connections!=null;
        var confirmed=new HashSet<long>();
        var announced=new Dictionary<long,int>();
        if(connections is {CanResumePayloads:true,PrivatePeer:false}&&recovering)
        {
            // A native peer may use the receiver-initiated form of
            // PAYLOAD_RESUME_TRANSFER_START. The stored index is advanced
            // only after the authenticated block is committed locally.
            var pendingFile=incoming.Values.FirstOrDefault(file=>file.Result==null)??incoming.Values.LastOrDefault();
            if(pendingFile!=null)
            {
                announced[pendingFile.Attachment.Id]=pendingFile.NextIndex;
                await connection.SendConnectionsSignal(NearbyConnectionsResume.Start,pendingFile.Attachment.Id,pendingFile.NextIndex,token)
                    .ConfigureAwait(false);
            }
        }
        async Task Checkpoint(QuickShareTransport.Event message,CancellationToken ct)
        {
            if(connections?.CanResumePayloads!=true||!recovering||message.Sharing==null)
                throw new IOException(I18n.Diagnostic("Unexpected Google Connections resume.", "16843323e7cc"));
            var signal=NearbyConnectionsResume.DecodeSignal(message.Sharing);
            if(!incoming.TryGetValue(signal.Payload,out var file))
                throw new IOException(I18n.Diagnostic("Unknown Google Connections user data status.", "0a137c9bee23"));
            if(signal.Event==NearbyConnectionsResume.Start)
            {
                confirmed.Add(signal.Payload);
                await connection.SendConnectionsSignal(NearbyConnectionsResume.Ack,signal.Payload,file.NextIndex,ct).ConfigureAwait(false);
            }
            else
            {
                if(!announced.TryGetValue(signal.Payload,out int expected)||signal.NextIndex!=expected)
                    throw new IOException(I18n.Diagnostic("Google Connections block score has not been confirmed.", "d7340311d039"));
                confirmed.Add(signal.Payload);
            }
        }
        while(incoming.Values.Any(file=>file.Result==null))
        {
            if(!Permitted())throw new OperationCanceledException(token);
            QuickShareTransport.Event chunk;
            using(var idle=CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                idle.CancelAfter(TimeSpan.FromSeconds(35));
                try{chunk=await connection.Next(idle.Token).ConfigureAwait(false);}
                catch(OperationCanceledException error)when(!token.IsCancellationRequested && !connection.RemoteEnded)
                {throw new QuickShareConnectionLostException(error);}
            }
            if(chunk.Type==102)continue;
            if(chunk.Type==104){await Checkpoint(chunk,token).ConfigureAwait(false);continue;}
            if(chunk.Type!=101 || !incoming.TryGetValue(chunk.Id,out var file) || file.Result!=null ||
                chunk.Total!=file.Attachment.Bytes-(native?file.NativeBase:0) || chunk.Offset!=file.Bytes-(native?file.NativeBase:0) ||
                indexed&&chunk.Index.HasValue&&chunk.Index.Value!=file.NextIndex ||
                connections!=null&&recovering&&file.NextIndex>0&&!confirmed.Contains(chunk.Id)||
                !string.IsNullOrEmpty(chunk.FileName) && chunk.FileName!=file.Attachment.Name &&
                chunk.FileName!=file.Attachment.Name.Split('/')[^1])
                throw new IOException(I18n.Diagnostic("Quick share payload data does not match the confirmed file list.", "aa75c016f9fa"));
            var data=chunk.Data??[];
            if(data.LongLength>file.Attachment.Bytes-file.Bytes || chunk.Last && file.Bytes+data.LongLength!=file.Attachment.Bytes||
                connections!=null&&data.Length==0&&!chunk.Last)
                throw new IOException(I18n.Diagnostic("Quick share file length is not right.", "31ce844580fe"));
            if(file.Stream==null)
            {
                if(file.Attachment.TextType!=0)file.Stream=new MemoryStream((int)file.Attachment.Bytes);
                else
                {
                    if(LocalShareFiles.ValidateLocalOutputDirectory(directory)!=directory || !Directory.Exists(directory))
                        throw new IOException(I18n.Diagnostic("The reception folder has been changed.", "ece7d1ba186c"));
                    string staging=Path.Combine(directory,".mtdl-quickshare-"+Guid.NewGuid().ToString("N")+".part");
                    file.Stream=new FileStream(staging,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,FileOptions.Asynchronous);
                    file.Staging=staging;
                }
                file.Digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            }
            if(data.Length!=0)
            {
                // A network interruption must not cancel a local write that
                // has already received an authenticated complete chunk.
                await file.Stream.WriteAsync(data,token).ConfigureAwait(false);
                file.Digest!.AppendData(data);file.Bytes+=data.Length;
                lock(gate)bytes+=data.Length;
            }
            if(!chunk.Last)
            {
                if(indexed)file.NextIndex=checked(file.NextIndex+1);
                if(connections!=null)confirmed.Add(chunk.Id);
                continue;
            }
            if(file.Attachment.TextType!=0 && file.Stream is MemoryStream message)
            {
                string text=new System.Text.UTF8Encoding(false,true).GetString(message.ToArray());
                if(text.Contains('\0') || !Permitted())throw new IOException("Invalid Quick Share message.");
                message.Dispose();file.Stream=null;file.Digest?.Dispose();file.Digest=null;
                file.Result=new(FileId(file.Attachment.Id),file.Attachment.Name,file.Attachment.Bytes,file.Bytes,"received");
                if(indexed)file.NextIndex=checked(file.NextIndex+1);
                lock(gate){lastMessage=text;completed++;}
                await connection.Acknowledge(chunk.Id,token).ConfigureAwait(false);
                continue;
            }
            await PublishCompletedFile(file,resume,token).ConfigureAwait(false);
            if(indexed)file.NextIndex=checked(file.NextIndex+1);
            if(connections!=null)confirmed.Add(chunk.Id);
            await connection.Acknowledge(chunk.Id,token).ConfigureAwait(false);
        }
        if(resume==null&&!native&&connections==null)return;
        // Keep the confirmed offsets for a short time if the last ACK is
        // lost. The sender closes cleanly once it has all acknowledgements.
        using var finish=CancellationTokenSource.CreateLinkedTokenSource(token);
        finish.CancelAfter(TimeSpan.FromSeconds(25));
        try
        {
            while(!connection.RemoteEnded)
            {
                var message=await connection.Next(finish.Token).ConfigureAwait(false);
                if(message.Type==104){await Checkpoint(message,finish.Token).ConfigureAwait(false);continue;}
                if(message.Type!=102)throw new IOException(I18n.Diagnostic("Unexpected message after Quick Share file completion.", "22654ef92e38"));
            }
        }
        catch(IOException)when(connection.RemoteEnded){}
        catch(OperationCanceledException)when(!token.IsCancellationRequested){}
    }
    private async Task PublishCompletedFile(Income file,QuickShareResume? resume,CancellationToken token)
    {
        if(file.Bytes!=file.Attachment.Bytes||file.Stream==null||file.Digest==null||file.Staging==null||file.Result!=null)
            throw new IOException(I18n.Diagnostic("The full Quick Share file is not yet ready for adoption.", "e983fbe03efa"));
        await file.Stream.FlushAsync(token).ConfigureAwait(false);
        if(file.Stream is FileStream output)output.Flush(true);
        file.Stream.Dispose();file.Stream=null;
        string sha256=Convert.ToHexStringLower(file.Digest.GetHashAndReset());file.Digest.Dispose();file.Digest=null;
        string? expected=resume?.Hash(file.Attachment.Id)??file.ExpectedConnectionsHash;
        if(expected!=null&&!string.Equals(sha256,expected,StringComparison.Ordinal))
            throw new CryptographicException(I18n.Diagnostic("The Quick Share file does not match its confirmed SHA-256 checksum.", "5aa4a999d081"));
        if(!Permitted())throw new OperationCanceledException(token);
        file.Result=publish(file.Staging,Metadata(file.Attachment,resume,file.ExpectedConnectionsHash),sha256,token);file.Staging=null;
        lock(gate)completed++;
    }
    public ValueTask DisposeAsync(){lock(closeGate)return new(close??=Close());}
    private async Task Close()
    {
        await lifetime.CancelAsync().ConfigureAwait(false);await listener.DisposeAsync().ConfigureAwait(false);
        await Task.WhenAll(serve,guard,discovery).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        lifetime.Dispose();
    }
}
