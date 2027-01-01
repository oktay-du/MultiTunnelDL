using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

public sealed record CdpReceiveRequest(string Adapter,string Sender,string Directory,int Port=5040,string? AdapterId=null,
    string Name="MultiTunnelDL",int Minutes=10,long MaximumBytes=1073741824,bool Discovery=true,string? Fingerprint=null,
    string? Revision=null,bool Confirm=false,bool Bluetooth=false,NearbyLanPath? Upgrade=null,bool Resume=false,
    NearbyRecoveryPath[]? RecoveryRoutes=null);
public sealed record CdpReceiveReview(string Revision,string Adapter,string AdapterId,string Sender,int Port,string Name,int Minutes,
    long MaximumBytes,bool Discovery,bool PinnedSender,bool Bluetooth=false,NearbyLanPathReview? Upgrade=null,bool Resume=false,
    NearbyRecoveryPathView[]? RecoveryRoutes=null);
public sealed record CdpReceiveOffer(string Id,string Revision,string Sender,string Name,string Fingerprint,
    LocalSendIncomingFile[] Files,long Bytes,string? Link,DateTimeOffset Deadline,bool Resumable=false);
public sealed record CdpReceiveStatus(string? Id=null,string State="idle",string? Adapter=null,int Port=0,DateTimeOffset? Until=null,
    string? Fingerprint=null,string Discovery="off",CdpReceiveOffer? Offer=null,long Bytes=0,int Completed=0,
    string? LastLink=null,string? Issue=null,long TotalBytes=0,int Total=0,string? Transport=null,bool Resumable=false,int Reconnects=0,
    NearbyRecoveryPathView? Route=null,NearbyRecoveryPathView[]? Routes=null);
public sealed record CdpApproval(string Id,string Offer,string Revision,string Fingerprint,bool Accept,bool Confirm=false);
public sealed record CdpStop(string Id,bool Confirm=false);
public sealed record CdpReceipt(string Id,string Direction,string Peer,string? Fingerprint,DateTimeOffset Started,DateTimeOffset Finished,
    string State,LocalSendFileResult[] Files,bool Link,string? Issue=null,int Reconnects=0,NearbyRecoveryPathView[]? RoutesUsed=null);

internal sealed class CdpReceiver:IAsyncDisposable
{
    private sealed class Pending(CdpReceiveOffer view)
    {
        internal readonly CdpReceiveOffer View=view;
        internal readonly TaskCompletionSource<bool> Decision=new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    private sealed class Income(CdpNearShare.File file,string? hash)
    {
        internal readonly CdpNearShare.File File=file;
        internal readonly string? Expected=hash;
        internal string? Staging;
        internal FileStream? Output;
        internal long Bytes;
        internal LocalSendFileResult? Result;
    }
    private readonly object gate=new();
    private readonly string peer;
    private readonly string directory,name;
    private readonly string? expected;
    private readonly long maximum;
    private readonly CdpIdentity identity;
    private readonly Func<bool> allowed;
    private readonly Func<string,LocalSendIncomingFile,string,CancellationToken,LocalSendFileResult> publish;
    private readonly Action<CdpReceipt> history;
    private readonly CancellationTokenSource stop;
    private readonly NearbyRecoveryListener listener;
    private readonly NearbyLanRoute? upgrade;
    private readonly bool resumeEnabled;
    private readonly Task serve,guard,discovery;
    private readonly string fingerprint;
    private CdpReceiveStatus status;
    private Pending? pending;
    private bool disposed;
    internal string Id{get;}=Guid.NewGuid().ToString("N");
    internal bool Active=>!disposed && !stop.IsCancellationRequested && !serve.IsCompleted;
    internal CdpReceiver(CdpReceiveReview review,LocalLink? link,IPAddress? sender,NearbyRecoveryListener listener,string directory,string? expected,CdpIdentity identity,
        Func<bool> allowed,Func<string,LocalSendIncomingFile,string,CancellationToken,LocalSendFileResult> publish,
        Action<CdpReceipt> history,CancellationToken owner,NearbyLanRoute? upgrade=null)
    {
        OfflineTestGuard.RequireLive("Windows-Nahbereichsempfang");
        this.listener=listener;peer=review.Sender;this.directory=directory;this.expected=expected;this.identity=identity;this.allowed=allowed;
        this.publish=publish;this.history=history;name=review.Name;maximum=review.MaximumBytes;this.upgrade=upgrade;
        resumeEnabled=review.Resume;
        using(var certificate=identity.Open())fingerprint=Convert.ToHexStringLower(SHA256.HashData(certificate.RawData));
        stop=CancellationTokenSource.CreateLinkedTokenSource(owner);stop.CancelAfter(TimeSpan.FromMinutes(review.Minutes));
        try
        {
            status=new(Id,"listening",review.Adapter,listener.Port,DateTimeOffset.UtcNow.AddMinutes(review.Minutes),fingerprint,
                review.Bluetooth?"bluetooth":review.Discovery?"starting":"off",Transport:review.Bluetooth?"Bluetooth":"WLAN",Routes:listener.Routes);
            serve=Serve();guard=Guard();
            discovery=review.Discovery && link!=null && sender!=null?CdpDiscovery.Advertise(link,sender,identity,name,Allowed,
                value=>Update(old=>old with{Discovery=value}),stop.Token):Task.CompletedTask;
        }
        catch{stop.Dispose();throw;}
    }
    private bool Allowed()=>!stop.IsCancellationRequested && allowed();
    private void Update(Func<CdpReceiveStatus,CdpReceiveStatus> update)
    {lock(gate)status=update(status);}
    internal CdpReceiveStatus View()
    {lock(gate)return status with{Offer=pending?.View};}
    internal bool Approve(CdpApproval request)
    {
        if(!request.Confirm || request.Id!=Id || !Allowed())throw new FormatException(I18n.Diagnostic("Confirm near-by-sharing offer.", "e8c36e9366d5"));
        lock(gate)
        {
            if(pending is not {} offer || request.Offer!=offer.View.Id || request.Revision!=offer.View.Revision ||
                request.Fingerprint!=offer.View.Fingerprint || offer.View.Deadline<DateTimeOffset.UtcNow)
                throw new FormatException(I18n.Diagnostic("Confirm the current file/link list and sender fingerprint.", "a5a2375cf1c2"));
            return offer.Decision.TrySetResult(request.Accept);
        }
    }
    private async Task Guard()
    {
        try
        {
            while(Allowed() && listener.Available)await Task.Delay(900,stop.Token).ConfigureAwait(false);
            if(!stop.IsCancellationRequested)await stop.CancelAsync().ConfigureAwait(false);
        }
        catch(OperationCanceledException){}
    }
    private async Task Serve()
    {
        try
        {
            while(Allowed())
            {
                var client=await listener.Accept(stop.Token).ConfigureAwait(false);
                using var stream=client.Stream;
                await Transfer(client,stop.Token).ConfigureAwait(false);
            }
        }
        catch(OperationCanceledException){}
        catch(Exception error)when(error is SocketException or IOException or ObjectDisposedException)
        {if(Allowed())Update(old=>old with{Issue="Nearby sharing reception was interrupted."});}
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);await listener.DisposeAsync().ConfigureAwait(false);
            Update(old=>old with{State="closed",Discovery="off"});
        }
    }
    private static LocalSendIncomingFile Metadata(Income item)=>
        new(CdpNearShare.Id(item.File.Content),item.File.Name,item.File.Bytes,LocalSendProtocol.FileType(item.File.Name),item.Expected);
    private async Task Transfer(NearbyAcceptedTransfer client,CancellationToken token)
    {
        DateTimeOffset started=DateTimeOffset.UtcNow;
        string transferId=Guid.NewGuid().ToString("N"),outcome="failed";string? issue=null,peerFingerprint=null,peerUserFingerprint=null;
        var incoming=new List<Income>();CdpNearShare.Offer? offered=null;
        var routesUsed=new List<NearbyRecoveryPathView>();
        if(client.Route!=null)routesUsed.Add(client.Route.View);
        CdpSession? session=null;ulong channel=0;uint message=0;int reconnects=0;
        Update(old=>old with{State="connecting",Issue=null,Bytes=0,Completed=0,LastLink=null,TotalBytes=0,Total=0,
            Transport=client.Transport,Resumable=false,Reconnects=0,Route=client.Route?.View});
        try
        {
            session=await CdpSession.Open(client.Stream,true,identity,name,client.Route?.Link.View.Address??"",client.Route?.Port??0,
                Allowed,token,client.Bluetooth?upgrade:null,client.Bluetooth,client.Route?.Link).ConfigureAwait(false);
            peerFingerprint=session.Fingerprint;peerUserFingerprint=session.UserFingerprint;
            if(expected!=null && !expected.Equals(peerFingerprint,StringComparison.OrdinalIgnoreCase))
                throw new CryptographicException(I18n.Diagnostic("The confirmed nearby-sharing device key has changed.", "3eb3e97b05f8"));
            using(var prepare=CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                // The sending user may first compare the device fingerprint,
                // then perform a bounded transport negotiation.
                prepare.CancelAfter(TimeSpan.FromSeconds(125));
                var connected=await CdpNearShare.ReceiverChannel(session,prepare.Token,resumeEnabled).ConfigureAwait(false);
                channel=connected.Channel;
                (offered,message)=await CdpNearShare.ReadOffer(session,channel,maximum,prepare.Token,connected.Resume).ConfigureAwait(false);
            }
            if(session.ActivePath is {} upgradedPath && !routesUsed.Contains(upgradedPath))routesUsed.Add(upgradedPath);
            if(offered.Resume?.Continuation==true)
            {
                outcome="rejected";issue="No suitable confirmed nearby sharing offer for continuation exists.";
                await CdpNearShare.Decision(session,channel,message,false,token).ConfigureAwait(false);return;
            }
            for(int i=0;i<offered.Files.Length;i++)incoming.Add(new(offered.Files[i],offered.Resume?.Hashes[i]));
            var view=new CdpReceiveOffer(transferId,Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)),peer,
                session.PeerName??"Nearby Sharing",peerFingerprint,incoming.Select(Metadata).ToArray(),offered.Total,offered.Link,
                DateTimeOffset.UtcNow.AddSeconds(90),offered.Resume!=null);
            var approval=new Pending(view);
            lock(gate){pending=approval;status=status with{State="approval",TotalBytes=offered.Total,Total=offered.Files.Length,
                Transport=client.Route?.Transport??session.Transport,Route=session.ActivePath??client.Route?.View};}
            bool accepted=false;
            try{accepted=await approval.Decision.Task.WaitAsync(TimeSpan.FromSeconds(90),token).ConfigureAwait(false);}
            catch(TimeoutException){}
            lock(gate){pending=null;status=status with{State=accepted?"receiving":"listening"};}
            if(!accepted || !Allowed())
            {
                outcome="rejected";await CdpNearShare.Decision(session,channel,message,false,token).ConfigureAwait(false);return;
            }
            if(offered.Link!=null)
            {
                await CdpNearShare.Decision(session,channel,message,true,token).ConfigureAwait(false);
                Update(old=>old with{LastLink=offered.Link,Completed=1});outcome="received";return;
            }
            if(LocalShareFiles.ValidateLocalOutputDirectory(directory)!=directory || !Directory.Exists(directory) ||
                new DriveInfo(Path.GetPathRoot(directory)!).AvailableFreeSpace<offered.Total)
            {
                await CdpNearShare.Decision(session,channel,message,false,token).ConfigureAwait(false);
                throw new IOException(I18n.Diagnostic("The receiving folder or free memory is no longer available.", "c265e6fef322"));
            }
            if(offered.Resume!=null)
            {
                await session.WriteValue(channel,message,offered.Resume.Approval(Offsets(incoming)),token).ConfigureAwait(false);
                Update(old=>old with{Resumable=true});
            }
            while(true)
            {
                try
                {
                    await ReceiveFiles(session,channel,message,incoming,offered.Resume,token).ConfigureAwait(false);
                    break;
                }
                catch(CdpConnectionLostException)when(offered.Resume!=null && reconnects<3 && Allowed() && listener.Available)
                {
                    session.Dispose();session=null;
                    Update(old=>old with{State="reconnecting"});
                    var resumed=await ResumeConnection(offered,incoming,peerFingerprint,peerUserFingerprint,reconnects,routesUsed,token).ConfigureAwait(false);
                    session=resumed.Session;channel=resumed.Channel;message=resumed.Message;reconnects=resumed.Attempts;
                }
                catch
                {
                    if(Allowed() && session!=null)
                    {
                        using var cancel=new CancellationTokenSource(TimeSpan.FromSeconds(2));
                        try{await CdpNearShare.Decision(session,channel,message,false,cancel.Token).ConfigureAwait(false);}
                        catch(Exception error)when(error is IOException or SocketException or OperationCanceledException){}
                    }
                    throw;
                }
            }
            outcome=incoming.All(file=>file.Result?.State=="received")?"received":"partial";
        }
        catch(OperationCanceledException){outcome="cancelled";issue="Nearby sharing reception has been terminated.";}
        catch(Exception error)when(error is not OutOfMemoryException)
        {
            issue=error is IOException or FormatException or CryptographicException?TvLibrary.Title(error.Message,220):
                "The near-sharing transmission could not be completed.";
        }
        finally
        {
            session?.Dispose();
            foreach(var item in incoming)
            {
                item.Output?.Dispose();
                if(item.Staging!=null)
                    try{System.IO.File.Delete(item.Staging);}catch(IOException){}catch(UnauthorizedAccessException){}
            }
            if(incoming.Count>0 && incoming.All(item=>item.Result?.State=="received"))outcome="received";
            else if(outcome!="received" && incoming.Any(item=>item.Result!=null || item.Bytes>0))outcome="partial";
            reconnects=View().Reconnects;
            var receipt=new CdpReceipt(transferId,"receive",peer,peerFingerprint,started,DateTimeOffset.UtcNow,
                outcome,incoming.Select(item=>item.Result??new LocalSendFileResult(CdpNearShare.Id(item.File.Content),item.File.Name,
                    item.File.Bytes,item.Bytes,"not-received")).ToArray(),offered?.Link!=null,issue,reconnects,routesUsed.ToArray());
            lock(gate){pending=null;status=status with{State="listening",Issue=issue};}
            history(receipt);
        }
    }
    private static CdpResumeOffer.Offset[] Offsets(IEnumerable<Income> files)=>
        files.Select(item=>new CdpResumeOffer.Offset(item.File.Content,item.Bytes,item.Result!=null)).ToArray();

    private async Task<(CdpSession Session,ulong Channel,uint Message,int Attempts)> ResumeConnection(CdpNearShare.Offer original,
        List<Income> incoming,string peerFingerprint,string? peerUserFingerprint,int attempts,List<NearbyRecoveryPathView> routesUsed,CancellationToken token)
    {
        var resume=original.Resume??throw new InvalidOperationException(I18n.Diagnostic("Nearby sharing sequel has not been confirmed.", "b3e30b665fee"));
        using var waiting=CancellationTokenSource.CreateLinkedTokenSource(token);
        waiting.CancelAfter(TimeSpan.FromSeconds(100));
        while(attempts<3 && Allowed() && listener.Available)
        {
            attempts++;Update(old=>old with{Reconnects=attempts});
            CdpSession? session=null;ulong channel=0;uint message=0;
            try
            {
                var client=await listener.Accept(waiting.Token).ConfigureAwait(false);
                session=await CdpSession.Open(client.Stream,true,identity,name,client.Route?.Link.View.Address??"",client.Route?.Port??0,
                    Allowed,token,client.Bluetooth?upgrade:null,client.Bluetooth,client.Route?.Link).ConfigureAwait(false);
                if(session.Fingerprint!=peerFingerprint || session.UserFingerprint!=peerUserFingerprint)
                    throw new CryptographicException(I18n.Diagnostic("The confirmed nearby-sharing item has a different device key.", "2f50264cf7b4"));
                using var prepare=CancellationTokenSource.CreateLinkedTokenSource(waiting.Token);
                prepare.CancelAfter(TimeSpan.FromSeconds(40));
                var connected=await CdpNearShare.ReceiverChannel(session,prepare.Token,true).ConfigureAwait(false);
                channel=connected.Channel;
                var parsed=await CdpNearShare.ReadOffer(session,channel,maximum,prepare.Token,connected.Resume).ConfigureAwait(false);
                message=parsed.Message;
                if(parsed.View.Resume is not {Continuation:true} proposed || !resume.Same(proposed) ||
                    !original.Files.SequenceEqual(parsed.View.Files))
                    throw new CryptographicException(I18n.Diagnostic("The confirmed nearby sharing file list does not match.", "dd50581b863f"));
                if(!Allowed() || LocalShareFiles.ValidateLocalOutputDirectory(directory)!=directory || !Directory.Exists(directory))
                    throw new IOException(I18n.Diagnostic("The confirmed nearby sharing reception is no longer available.", "1d5bc7ff5740"));
                foreach(var file in incoming.Where(item=>item.Result==null && item.Output!=null))
                    if(file.Output!.Length!=file.Bytes)
                        throw new IOException(I18n.Diagnostic("The prepared nearby sharing file range has been changed.", "896db419ef40"));
                await session.WriteValue(channel,message,resume.Approval(Offsets(incoming)),prepare.Token).ConfigureAwait(false);
                if(client.Route!=null && !routesUsed.Contains(client.Route.View))routesUsed.Add(client.Route.View);
                if(session.ActivePath is {} upgradedPath && !routesUsed.Contains(upgradedPath))routesUsed.Add(upgradedPath);
                Update(old=>old with{State="receiving",Transport=client.Route?.Transport??session.Transport,Route=session.ActivePath??client.Route?.View});
                var result=session;session=null;return (result,channel,message,attempts);
            }
            catch(Exception error)when(!waiting.IsCancellationRequested && Allowed() &&
                error is IOException or SocketException or FormatException or CryptographicException or OperationCanceledException)
            {
                if(session!=null && channel!=0)
                {
                    using var reject=CancellationTokenSource.CreateLinkedTokenSource(waiting.Token);
                    reject.CancelAfter(TimeSpan.FromSeconds(2));
                    try{await CdpNearShare.Decision(session,channel,message,false,reject.Token).ConfigureAwait(false);}
                    catch(Exception rejection)when(rejection is IOException or SocketException or OperationCanceledException){}
                }
            }
            finally{session?.Dispose();}
        }
        token.ThrowIfCancellationRequested();
        throw new IOException(I18n.Diagnostic("The confirmed nearby-sharing object could not be reconnected in time.", "345a3ff18152"));
    }
    private async Task ReceiveFiles(CdpSession session,ulong channel,uint message,List<Income> incoming,CdpResumeOffer? resume,CancellationToken token)
    {
        foreach(var item in incoming.Where(file=>file.Result==null))
        {
            if(!Allowed() || LocalShareFiles.ValidateLocalOutputDirectory(directory)!=directory || !Directory.Exists(directory))
                throw new IOException(I18n.Diagnostic("Nearby sharing reception has been revoked.", "740771bb497b"));
            if(item.Output==null)
            {
                string staging=Path.Combine(directory,".mtdl-cdp-"+Guid.NewGuid().ToString("N")+".part");
                item.Output=new FileStream(staging,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,65536,FileOptions.Asynchronous);
                item.Staging=staging;
            }
            await CdpNearShare.Download(session,channel,message,item.File,item.Output,count=>
            {
                item.Bytes=count;Update(old=>old with{Bytes=incoming.Sum(file=>file.Bytes)});
            },Allowed,token,item.Bytes).ConfigureAwait(false);
            if(item.Output.Length!=item.File.Bytes || item.Bytes!=item.File.Bytes)
                throw new IOException(I18n.Diagnostic("Nearby sharing file size is not right.", "47c65c059f67"));
            await item.Output.FlushAsync(token).ConfigureAwait(false);item.Output.Flush(true);item.Output.Position=0;
            string digest=Convert.ToHexStringLower(await SHA256.HashDataAsync(item.Output,token).ConfigureAwait(false));
            item.Output.Dispose();item.Output=null;
            if(item.Expected!=null && digest!=item.Expected)
                throw new CryptographicException(I18n.Diagnostic("The nearby-sharing file does not match its confirmed SHA-256 checksum.", "6b29666d427d"));
            if(!Allowed())throw new OperationCanceledException(token);
            item.Result=publish(item.Staging!,Metadata(item),digest,token);item.Staging=null;
            Update(old=>old with{Bytes=incoming.Sum(file=>file.Bytes),Completed=incoming.Count(file=>file.Result!=null)});
        }
        try
        {
            using var confirmation=CancellationTokenSource.CreateLinkedTokenSource(token);
            confirmation.CancelAfter(TimeSpan.FromSeconds(55));
            await CdpNearShare.Decision(session,channel,message,true,confirmation.Token).ConfigureAwait(false);
            if(resume!=null)
            {
                var receipt=await session.ReadValue(channel,confirmation.Token).ConfigureAwait(false);
                if(receipt.Message!=message)throw CdpWire.Invalid();
                resume.VerifyReceipt(receipt.Values);
            }
        }
        catch(Exception error)when(resume!=null && !token.IsCancellationRequested && Allowed() && NearbyTransportInterruption.Recoverable(error))
        {throw new CdpConnectionLostException(error);}
    }
    public async ValueTask DisposeAsync()
    {
        if(disposed)return;disposed=true;
        await stop.CancelAsync().ConfigureAwait(false);await listener.DisposeAsync().ConfigureAwait(false);
        await Task.WhenAll(serve,guard,discovery).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);stop.Dispose();
    }
}
