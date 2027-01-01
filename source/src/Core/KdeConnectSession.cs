using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record KdeConnectRequest(string Adapter,string Peer,string Directory,string Name="MultiTunnelDL",string? AdapterId=null,
    string? RemoteId=null,int Port=0,int Minutes=15,long MaximumBytes=1073741824,string? Revision=null,bool Confirm=false,
    bool Clipboard=true,bool RemoteMedia=true,bool SharePlayer=false,bool SharePlayerDetails=false,bool ShareBattery=false,bool FindDevice=false,
    int ProtocolVersion=8,bool ReceiveNotifications=false,bool ShareNotifications=false,bool RemoteInput=false,bool ReceiveInput=false,
    bool RemoteCommands=false,bool ShareCommands=false,bool RemoteVolume=false,bool ShareSystemVolume=false,
    bool ReceiveCalls=false,bool PausePlayerOnCall=false,bool ReceiveConnectivity=false,bool RemoteSftp=false,bool ShareSftp=false,bool RemotePresenter=false,bool ReceivePresenter=false);
public sealed record KdeConnectReview(string Revision,string Adapter,string AdapterId,string Peer,string Name,string? RemoteId,int Port,
    int Minutes,long MaximumBytes,bool Clipboard=true,bool RemoteMedia=true,bool SharePlayer=false,bool SharePlayerDetails=false,
    bool ShareBattery=false,bool FindDevice=false,int ProtocolVersion=8,bool ReceiveNotifications=false,bool ShareNotifications=false,bool RemoteInput=false,bool ReceiveInput=false,
    bool RemoteCommands=false,bool ShareCommands=false,bool RemoteVolume=false,bool ShareSystemVolume=false,
    bool ReceiveCalls=false,bool PausePlayerOnCall=false,bool ReceiveConnectivity=false,bool RemoteSftp=false,bool ShareSftp=false,bool RemotePresenter=false,bool ReceivePresenter=false);
public sealed record KdeConnectPeer(string Id,string Name,string Fingerprint,DateTimeOffset Paired,int ProtocolVersion=8);
public sealed record KdeConnectOffer(string Id,string Revision,string Kind,string Name,long? Bytes,string? Content,DateTimeOffset Deadline);
public sealed record KdeConnectStatus(string? Id=null,string State="idle",string? Peer=null,string? RemoteId=null,string? RemoteName=null,
    string? Fingerprint=null,string? OwnFingerprint=null,string? PairCode=null,bool Paired=false,KdeConnectOffer? Offer=null,
    long Bytes=0,long TotalBytes=0,string? Transfer=null,string? LastText=null,string? LastLink=null,int? Battery=null,bool? Charging=null,
    DateTimeOffset? LastPing=null,string? Issue=null,int Port=0,string[]? RemoteCapabilities=null,KdeMediaPlayer[]? Players=null,
    DateTimeOffset? RingRequested=null,bool SharingPlayer=false,int ProtocolVersion=8,int Notifications=0,bool? RemoteKeyboardReady=null,
    bool ReceivesNotifications=false,bool SharesNotifications=false,bool RemoteInput=false,bool ReceivesInput=false,bool InputReady=false,
    bool RemoteCommands=false,bool SharesCommands=false,int RemoteCommandCount=0,
    bool RemoteVolume=false,bool SharesSystemVolume=false,int RemoteVolumeCount=0,
    bool ReceivesCalls=false,bool PausesPlayerOnCall=false,int CallCount=0,bool Ringing=false,
    bool ReceivesConnectivity=false,KdeConnectivityStatus? Connectivity=null,bool RemoteSftp=false,KdeSftpStatus? Sftp=null,bool ShareSftp=false,KdeSftpShareStatus? SftpShare=null,bool RemotePresenter=false,bool ReceivesPresenter=false,KdePresenterStatus? Presenter=null);
public sealed record KdeConnectPairAction(string Id,string? Code=null,bool Confirm=false,bool Accept=true);
public sealed record KdeConnectStop(string Id,bool Confirm=false);
public sealed record KdeConnectApproval(string Id,string Offer,string Revision,bool Accept,bool Confirm=false);
public sealed record KdeConnectShareRequest(string Session,string[]? Items=null,string[]? Paths=null,string? Text=null,string? Link=null,
    string? Revision=null,bool Confirm=false);
public sealed record KdeConnectShareReview(string Revision,string Session,string Peer,string Fingerprint,LocalSendFile[] Files,long Bytes,
    bool Text,string? Link);
public sealed record KdeConnectReceipt(string Id,string Direction,string Peer,string Fingerprint,DateTimeOffset Started,DateTimeOffset Finished,
    string State,LocalSendFileResult[] Files,string Kind,string? Issue=null);

internal sealed partial class KdeConnectSession:IAsyncDisposable
{
    internal sealed record Outgoing(LocalSendFile File,FileStream Input);
    private sealed class Pending(KdeConnectOffer view)
    {
        internal readonly KdeConnectOffer View=view;
        internal readonly TaskCompletionSource<bool> Decision=new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    private sealed class Pairing(long timestamp,string code,bool incoming)
    {
        internal readonly long Timestamp=timestamp;
        internal readonly string Code=code;
        internal readonly bool Incoming=incoming;
        internal readonly DateTimeOffset Until=DateTimeOffset.UtcNow.AddSeconds(30);
        internal bool Local,Remote=incoming;
    }
    private readonly object gate=new();
    private readonly SemaphoreSlim writes=new(1,1),pairActions=new(1,1),sendActions=new(1,1);
    private readonly LocalLink link;
    private readonly IPAddress peer;
    private readonly KdeConnectReview review;
    private readonly string directory;
    private readonly KdeConnectIdentity identity;
    private readonly Func<bool> allowed;
    private readonly Func<string,KdeConnectPeer?> known;
    private readonly Action<string,KdeConnectPeer?> remember;
    private readonly Func<string,LocalSendIncomingFile,string,CancellationToken,LocalSendFileResult> publish;
    private readonly Action<KdeConnectReceipt> history;
    private readonly CancellationTokenSource stop;
    private readonly Task work,guard;
    private KdeConnectStatus status;
    private X509Certificate2? own,remote;
    private SslStream? channel;
    private Pairing? pairing;
    private Pending? pending;
    private string[] remoteIncoming=[];
    private int disposed;
    internal string Id{get;}=Guid.NewGuid().ToString("N");
    internal bool Active=>Volatile.Read(ref disposed)==0 && !stop.IsCancellationRequested && !work.IsCompleted;
    internal KdeConnectSession(KdeConnectReview review,LocalLink link,IPAddress peer,string directory,KdeConnectIdentity identity,
        Func<bool> allowed,Func<string,KdeConnectPeer?> known,Action<string,KdeConnectPeer?> remember,
        Func<string,LocalSendIncomingFile,string,CancellationToken,LocalSendFileResult> publish,Action<KdeConnectReceipt> history,CancellationToken owner,
        Func<KdeLocalPlayer?>? player=null,Func<string,KdeLocalPlayer,string,long?,bool>? playerCommand=null,
        Func<string,string>? localCommand=null)
    {
        OfflineTestGuard.RequireLive("KDE Connect");
        this.review=review;this.link=link;this.peer=peer;this.directory=directory;this.identity=identity;this.allowed=allowed;
        this.known=known;this.remember=remember;this.publish=publish;this.history=history;
        this.player=player;this.playerCommand=playerCommand;
        this.localCommand=localCommand;
        stop=CancellationTokenSource.CreateLinkedTokenSource(owner);stop.CancelAfter(TimeSpan.FromMinutes(review.Minutes));
        status=new(Id,review.Port==0?"listening":"connecting",peer.ToString(),ProtocolVersion:review.ProtocolVersion,
            ReceivesNotifications:review.ReceiveNotifications,SharesNotifications:review.ShareNotifications,RemoteInput:review.RemoteInput,ReceivesInput:review.ReceiveInput,
            RemoteCommands:review.RemoteCommands,SharesCommands:review.ShareCommands,RemoteVolume:review.RemoteVolume,SharesSystemVolume:review.ShareSystemVolume,
            ReceivesCalls:review.ReceiveCalls,PausesPlayerOnCall:review.PausePlayerOnCall,ReceivesConnectivity:review.ReceiveConnectivity,RemoteSftp:review.RemoteSftp,Sftp:review.RemoteSftp?new KdeSftpStatus():null,ShareSftp:review.ShareSftp,SftpShare:review.ShareSftp?new KdeSftpShareStatus():null,RemotePresenter:review.RemotePresenter,ReceivesPresenter:review.ReceivePresenter,Presenter:review.ReceivePresenter?new KdePresenterStatus():null);
        work=Task.Run(Run);guard=Task.Run(Guard);
    }
    internal KdeConnectStatus View(){lock(gate)return status;}
    private void Update(Func<KdeConnectStatus,KdeConnectStatus> change){lock(gate)status=change(status);}
    private bool Allowed()=>!stop.IsCancellationRequested && allowed();
    private void Require(){if(!Allowed() || !link.Available())throw new OperationCanceledException(stop.Token);}
    private async Task Guard()
    {
        try
        {
            while(Allowed() && link.Available())
            {
                await Task.Delay(500,stop.Token).ConfigureAwait(false);
                await pairActions.WaitAsync(stop.Token).ConfigureAwait(false);
                try
                {
                    if(pairing!=null && pairing.Until<=DateTimeOffset.UtcNow)
                    {
                        pairing=null;Update(old=>old with{PairCode=null,Issue="coupling has elapsed."});
                        await Write(KdeConnectWire.Pair,new{pair=false},stop.Token).ConfigureAwait(false);
                    }
                }
                finally{pairActions.Release();}
                await RefreshExtras(stop.Token).ConfigureAwait(false);
            }
        }
        catch(OperationCanceledException){}
        catch(IOException){}
        finally{await stop.CancelAsync().ConfigureAwait(false);}
    }
    private async Task Run()
    {
        string? issue=null;
        try
        {
            own=identity.Open();
            Update(old=>old with{OwnFingerprint=KdeConnectWire.Fingerprint(own)});
            using var setup=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            setup.CancelAfter(TimeSpan.FromSeconds(60));
            if(review.Port==0)
            {
                await using var listener=KdeConnectWire.Listen(link,peer);
                Update(old=>old with{State="listening",Port=listener.Port});
                using var advertised=CancellationTokenSource.CreateLinkedTokenSource(setup.Token);
                var announce=Advertise(listener.Port,advertised.Token);
                try
                {
                    using var transport=await listener.Accept(setup.Token).ConfigureAwait(false);
                    await advertised.CancelAsync().ConfigureAwait(false);
                    await Connected(transport,false,setup.Token).ConfigureAwait(false);
                }
                finally{await advertised.CancelAsync().ConfigureAwait(false);await announce.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);}
            }
            else
            {
                using var transport=await link.Connect(peer,review.Port,setup.Token).ConfigureAwait(false);
                await Connected(transport,true,setup.Token).ConfigureAwait(false);
            }
        }
        catch(OperationCanceledException){}
        catch(Exception error)when(error is not OutOfMemoryException)
        {issue=error is IOException or FormatException?TvLibrary.Title(error.Message,220):"KDE Connect connection failed.";}
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);
            ClearNotificationState();ClearSftp();ClearSftpShare();SetPresenterReady(false);
            SetInputReady(false);lastInputState=null;
            lock(gate){pending=null;status=status with{State="closed",Paired=false,PairCode=null,Offer=null,Transfer=null,SharingPlayer=false,Issue=issue??status.Issue,RemoteKeyboardReady=null,InputReady=false};}
        }
    }
    private async Task Advertise(int port,CancellationToken token)
    {
        try
        {
            var packet=KdeConnectWire.Identification(identity.DeviceId,review.Name,port,
                incoming:IncomingCapabilities(),outgoing:OutgoingCapabilities(),protocol:review.ProtocolVersion);
            while(!token.IsCancellationRequested && Allowed())
            {
                await KdeConnectWire.Announce(link,peer,packet,token).ConfigureAwait(false);
                await Task.Delay(2000,token).ConfigureAwait(false);
            }
        }
        catch(OperationCanceledException){}
        catch(Exception error)when(error is IOException or System.Net.Sockets.SocketException)
        {Update(old=>old with{Issue="KDE Connect device announcement could not be delivered."});}
    }
    private async Task Connected(Stream transport,bool outgoing,CancellationToken setup)
    {
        string peerId;KdePacket? plainIdentity=null;
        if(outgoing)
        {
            peerId=review.RemoteId!;
            await transport.WriteAsync(KdeConnectWire.Identification(identity.DeviceId,review.Name,target:peerId,
                protocol:review.ProtocolVersion),setup).ConfigureAwait(false);
        }
        else
        {
            plainIdentity=await KdeConnectWire.ReadPlain(transport,setup).ConfigureAwait(false);
            peerId=KdeConnectWire.ValidateIdentity(plainIdentity,review.RemoteId,review.ProtocolVersion);
            if(review.ProtocolVersion==8&&(plainIdentity.Text("targetDeviceId")!=identity.DeviceId ||
                plainIdentity.Number("targetProtocolVersion")!=KdeConnectWire.Protocol))
                throw new IOException(I18n.Diagnostic("KDE Connect request is intended for another device.", "96ccd85f5933"));
        }
        if(peerId==identity.DeviceId)throw new IOException(I18n.Diagnostic("Own KDE Connect identity as an opposite.", "1f4c3b6fd9db"));
        var trusted=known(peerId);
        await using var tls=await KdeConnectWire.Secure(transport,outgoing,own!,peerId,trusted?.Fingerprint,setup).ConfigureAwait(false);
        remote=new X509Certificate2(tls.RemoteCertificate!);
        var fingerprint=KdeConnectWire.Fingerprint(remote);
        var reader=new KdePacketReader(tls);
        KdePacket identification;
        if(review.ProtocolVersion==8)
        {
            await tls.WriteAsync(KdeConnectWire.Identification(identity.DeviceId,review.Name,secure:true,
                incoming:IncomingCapabilities(),outgoing:OutgoingCapabilities()),setup).ConfigureAwait(false);
            identification=await reader.Read(setup).ConfigureAwait(false);
            KdeConnectWire.ValidateIdentity(identification,peerId);
        }
        else identification=plainIdentity??throw new IOException(I18n.Diagnostic("The older KDE Connect identity was not received.", "b2baeb703934"));
        string name=AirDropProtocol.DisplayName(identification.Text("deviceName"),32);
        if(identification.Body.TryGetProperty("incomingCapabilities",out var capabilities) &&
            capabilities.ValueKind==System.Text.Json.JsonValueKind.Array)
            remoteIncoming=capabilities.EnumerateArray().Where(item=>item.ValueKind==System.Text.Json.JsonValueKind.String)
                .Take(128).Select(item=>item.GetString()!).ToArray();
        lock(gate)
        {
            channel=tls;
            status=status with{State="connected",RemoteId=peerId,RemoteName=name,Fingerprint=fingerprint,Paired=trusted!=null,Issue=null,
                RemoteCapabilities=remoteIncoming};
        }
        try
        {
            while(Allowed())
            {
                var packet=await reader.Read(stop.Token).ConfigureAwait(false);
                if(packet.Type==KdeConnectWire.Pair){await OnPair(packet).ConfigureAwait(false);continue;}
                if(!View().Paired)continue;
                if(packet.Type==KdeConnectWire.Share)await Receive(packet).ConfigureAwait(false);
                else if(packet.Type==KdeConnectWire.Battery)
                {
                    long charge=packet.Number("currentCharge",-1);
                    if(charge is >=0 and <=100)Update(old=>old with{Battery=(int)charge,Charging=packet.Flag("isCharging")});
                }
                else if(packet.Type==KdeConnectWire.Ping)Update(old=>old with{LastPing=DateTimeOffset.UtcNow});
                else await ReceiveExtra(packet).ConfigureAwait(false);
            }
        }
        finally{lock(gate)channel=null;ClearCommands();ClearVolume();ClearCalls();ClearConnectivity();}
    }
    private async Task Write(string type,object body,CancellationToken token,long? size=null,int? port=null)
    {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token,stop.Token);deadline.CancelAfter(TimeSpan.FromSeconds(20));
        await writes.WaitAsync(deadline.Token).ConfigureAwait(false);
        try
        {
            Require();SslStream? tls;lock(gate)tls=channel;
            if(tls==null)throw new IOException(I18n.Diagnostic("KDE Connect is not connected.", "fdcb86ce7493"));
            if(type!=KdeConnectWire.Pair&&!View().Paired)throw new IOException(I18n.Diagnostic("KDE Connect device is no longer coupled.", "1aaa43889adf"));
            await tls.WriteAsync(KdeConnectWire.Packet(type,body,size,port),deadline.Token).ConfigureAwait(false);
        }
        finally{writes.Release();}
    }
    private void RequireSession(string id)
    {
        Require();if(id!=Id || View().State!="connected")throw new IOException(I18n.Diagnostic("KDE Connect is not connected.", "fdcb86ce7493"));
    }
    internal async Task<bool> RequestPair(KdeConnectPairAction request,CancellationToken token)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("KDE Connect coupling.", "3c5e7ab5feb8"));
        await pairActions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            RequireSession(request.Id);
            if(View().Paired || pairing!=null)return false;
            long timestamp=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            pairing=new(timestamp,PairVerification(timestamp),false);
            Update(old=>old with{PairCode=pairing.Code,Issue=null});
            if(review.ProtocolVersion==7)await Write(KdeConnectWire.Pair,new{pair=true},token).ConfigureAwait(false);
            else await Write(KdeConnectWire.Pair,new{pair=true,timestamp},token).ConfigureAwait(false);
            return true;
        }
        finally{pairActions.Release();}
    }
    internal async Task<bool> ConfirmPair(KdeConnectPairAction request,CancellationToken token)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm KDE Connect Comparison Code.", "a3f162d9f48e"));
        await pairActions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            RequireSession(request.Id);
            if(pairing==null || pairing.Until<=DateTimeOffset.UtcNow)return false;
            if(!request.Accept)
            {
                pairing=null;Update(old=>old with{PairCode=null});
                await Write(KdeConnectWire.Pair,new{pair=false},token).ConfigureAwait(false);return true;
            }
            string? supplied=review.ProtocolVersion==7&&request.Code!=null?LocalSendProtocol.Pin(request.Code):request.Code;
            if(!string.Equals(supplied,pairing.Code,StringComparison.OrdinalIgnoreCase))
                throw new FormatException(I18n.Diagnostic("The KDE Connect comparison code does not match.", "aad61e70b94b"));
            pairing.Local=true;
            if(pairing.Incoming)await Write(KdeConnectWire.Pair,new{pair=true},token).ConfigureAwait(false);
            RememberPair();return true;
        }
        finally{pairActions.Release();}
    }
    private void RememberPair()
    {
        if(pairing is not {Local:true,Remote:true})return;
        var view=View();
        remember(view.RemoteId!,new(view.RemoteId!,view.RemoteName!,view.Fingerprint!,DateTimeOffset.UtcNow,review.ProtocolVersion));
        pairing=null;Update(old=>old with{Paired=true,PairCode=null,Issue=null});
    }
    private string PairVerification(long timestamp)=>review.ProtocolVersion==7?
        KdeConnectWire.Fingerprint(remote!):KdeConnectWire.Verification(own!,remote!,timestamp);
    private async Task OnPair(KdePacket packet)
    {
        await pairActions.WaitAsync(stop.Token).ConfigureAwait(false);
        try
        {
            if(!packet.Flag("pair"))
            {
                if(View().Paired)remember(View().RemoteId!,null);
                pairing=null;lastPlayer=null;ClearNotificationState();ClearSftp();ClearSftpShare();SetPresenterReady(false);SetInputReady(false);lastInputState=null;
                Update(old=>old with{Paired=false,PairCode=null,Issue="KDE Connect coupling canceled.",RemoteKeyboardReady=null,InputReady=false});ClearCommands();ClearVolume();ClearCalls();ClearConnectivity();return;
            }
            if(View().Paired)return;
            if(pairing is {Incoming:false} && (review.ProtocolVersion==7||!packet.Has("timestamp")))
            {pairing.Remote=true;RememberPair();return;}
            if(pairing!=null)return;
            long timestamp=packet.Number("timestamp",-1),now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if(review.ProtocolVersion==8&&(timestamp<now-1800 || timestamp>now+1800))return;
            pairing=new(timestamp,PairVerification(timestamp),true);
            Update(old=>old with{PairCode=pairing.Code,Issue=null});
        }
        finally{pairActions.Release();}
    }
    internal async Task<bool> Unpair(KdeConnectStop request,CancellationToken token)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Cancel KDE Connect Coupling.", "2b8e6654c69b"));
        await pairActions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            RequireSession(request.Id);
            await ReleaseRemotePointer().ConfigureAwait(false);
            await ReleasePresenter().ConfigureAwait(false);
            remember(View().RemoteId!,null);pairing=null;lastPlayer=null;ClearNotificationState();ClearSftp();ClearSftpShare();SetPresenterReady(false);SetInputReady(false);lastInputState=null;
            Update(old=>old with{Paired=false,PairCode=null,RemoteKeyboardReady=null,InputReady=false});
            ClearCommands();
            ClearVolume();
            ClearCalls();
            ClearConnectivity();
            await Write(KdeConnectWire.Pair,new{pair=false},token).ConfigureAwait(false);return true;
        }
        finally{pairActions.Release();}
    }
    internal bool Approve(KdeConnectApproval request)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm KDE Connect offer.", "1338f7c39b70"));
        lock(gate)return request.Id==Id && pending!=null && pending.View.Id==request.Offer && pending.View.Revision==request.Revision &&
            pending.View.Deadline>DateTimeOffset.UtcNow && pending.Decision.TrySetResult(request.Accept);
    }
    private async Task<bool> Consent(KdeConnectOffer offer)
    {
        var decision=new Pending(offer);lock(gate){pending=decision;status=status with{Offer=offer};}
        try{return await decision.Decision.Task.WaitAsync(TimeSpan.FromSeconds(25),stop.Token).ConfigureAwait(false)&&Allowed()&&View().Paired;}
        catch(TimeoutException){return false;}
        finally{lock(gate){pending=null;status=status with{Offer=null};}}
    }
    private static string OfferToken()=>Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
    private async Task Receive(KdePacket packet)
    {
        var view=View();string fingerprint=view.Fingerprint!,transfer=Guid.NewGuid().ToString("N");
        DateTimeOffset started=DateTimeOffset.UtcNow;string kind="file",outcome="rejected";string? issue=null,staging=null;
        LocalSendFileResult[] results=[];bool created=false;
        try
        {
            if(packet.Size.HasValue)
            {
                string name=LocalSendProtocol.FileName(packet.Text("filename"));
                if(packet.Type==KdeConnectWire.ClipboardFile)kind="clipboard-file";
                long bytes=packet.Size.Value;
                if(bytes>review.MaximumBytes || packet.Port==null)throw new IOException(I18n.Diagnostic("KDE Connect file exceeds the reception limit.", "1e44c1384684"));
                if(!await Consent(new(transfer,OfferToken(),kind,name,bytes,null,DateTimeOffset.UtcNow.AddSeconds(25))).ConfigureAwait(false))return;
                if(LocalShareFiles.ValidateLocalOutputDirectory(directory)!=directory || !Directory.Exists(directory) ||
                    new DriveInfo(Path.GetPathRoot(directory)!).AvailableFreeSpace<bytes)throw new IOException("The local reception destination is not available.");
                await using var wire=await link.Connect(peer,packet.Port.Value,stop.Token).ConfigureAwait(false);
                await using var tls=await KdeConnectWire.Secure(wire,false,own!,view.RemoteId!,fingerprint,stop.Token).ConfigureAwait(false);
                staging=Path.Combine(directory,".mtdl-kde-"+transfer+".part");
                string hash;
                await using(var output=new FileStream(staging,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,FileOptions.Asynchronous))
                using(var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
                {
                    created=true;
                    Update(old=>old with{Transfer=name,Bytes=0,TotalBytes=bytes});
                    byte[] buffer=new byte[65536];long received=0;
                    while(received<bytes)
                    {
                        Require();if(!View().Paired)throw new IOException(I18n.Diagnostic("KDE Connect coupling canceled.", "831b707096ed"));
                        int count=await tls.ReadAsync(buffer.AsMemory(0,(int)Math.Min(buffer.Length,bytes-received)),stop.Token).ConfigureAwait(false);
                        if(count==0)throw new EndOfStreamException(I18n.Diagnostic("KDE Connect file is incomplete.", "75ba90c69cab"));
                        await output.WriteAsync(buffer.AsMemory(0,count),stop.Token).ConfigureAwait(false);digest.AppendData(buffer,0,count);
                        received+=count;Update(old=>old with{Bytes=received});
                    }
                    await output.FlushAsync(stop.Token).ConfigureAwait(false);output.Flush(true);
                    hash=Convert.ToHexStringLower(digest.GetHashAndReset());
                }
                Require();if(!View().Paired)throw new IOException(I18n.Diagnostic("KDE Connect coupling canceled.", "831b707096ed"));
                results=[publish(staging,new(transfer,name,bytes,LocalSendProtocol.FileType(name),null),hash,stop.Token)];staging=null;
                outcome="received";
            }
            else
            {
                bool linkValue=packet.Has("url");kind=linkValue?"link":"text";
                string value=linkValue?packet.Text("url"):packet.Text("text");
                if(string.IsNullOrWhiteSpace(value) || Encoding.UTF8.GetByteCount(value)>16384)
                    throw new IOException(I18n.Diagnostic("KDE Connect text offering is empty or too large.", "fc5eb1be2ffa"));
                if(linkValue)value=CdpNearShare.Link(value);
                if(!await Consent(new(transfer,OfferToken(),kind,kind=="link"?"Link":"Text",null,value,DateTimeOffset.UtcNow.AddSeconds(25))).ConfigureAwait(false))return;
                Update(old=>linkValue?old with{LastLink=value,LastText=null}:old with{LastText=value,LastLink=null});outcome="received";
            }
        }
        catch(OperationCanceledException){outcome="cancelled";throw;}
        catch(Exception error)when(error is not OutOfMemoryException)
        {outcome="failed";issue=error is IOException or FormatException?TvLibrary.Title(error.Message,220):"KDE Connect offer failed.";}
        finally
        {
            if(created && staging!=null)try{File.Delete(staging);}catch(IOException){}catch(UnauthorizedAccessException){}
            history(new(transfer,"receive",peer.ToString(),fingerprint,started,DateTimeOffset.UtcNow,outcome,results,kind,issue));
            Update(old=>old with{Transfer=null,Issue=issue??old.Issue});
        }
    }
    internal async Task<bool> Ping(string id,bool battery,CancellationToken token)
    {
        RequireSession(id);if(!View().Paired)throw new IOException(I18n.Diagnostic("Couple KDE Connect first.", "1ba34f7bef80"));
        string type=battery?KdeConnectWire.BatteryRequest:KdeConnectWire.Ping;
        if(!remoteIncoming.Contains(type))throw new IOException("The device does not offer this KDE Connect function.");
        await Write(type,battery?new{request=true}:new{request=false},token).ConfigureAwait(false);return true;
    }
    internal async Task Send(string id,string fingerprint,Outgoing[] files,string? text,string? url,CancellationToken token)
    {
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(token,stop.Token);var ct=linked.Token;
        await sendActions.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            RequireSession(id);var view=View();
            if(!view.Paired || view.Fingerprint!=fingerprint || !remoteIncoming.Contains(KdeConnectWire.Share))
                throw new IOException(I18n.Diagnostic("KDE Connect file sharing is not available for this device.", "2545dbec859e"));
            string kind=files.Length!=0?"file":url!=null?"link":"text",transfer=Guid.NewGuid().ToString("N"),outcome="failed";
            DateTimeOffset started=DateTimeOffset.UtcNow;string? issue=null;
            var results=files.Select(item=>new LocalSendFileResult(item.File.Id,item.File.Name,item.File.Bytes,0,"pending")).ToArray();
            try
            {
                if(files.Length==0)
                {
                    if(url!=null)await Write(KdeConnectWire.Share,new{url},ct).ConfigureAwait(false);
                    else await Write(KdeConnectWire.Share,new{text},ct).ConfigureAwait(false);
                    outcome="sent-unconfirmed";return;
                }
                long total=files.Sum(file=>file.File.Bytes);
                for(int index=0;index<files.Length;index++)
                {
                    var item=files[index];var file=item.File;
                    Require();if(!View().Paired)throw new IOException(I18n.Diagnostic("KDE Connect coupling canceled.", "831b707096ed"));
                    await using var listener=KdeConnectWire.Listen(link,peer);
                    Update(old=>old with{Transfer=file.Name,Bytes=0,TotalBytes=file.Bytes});
                    await Write(KdeConnectWire.Share,new{filename=file.Name,numberOfFiles=files.Length,totalPayloadSize=total},
                        ct,file.Bytes,listener.Port).ConfigureAwait(false);
                    using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);deadline.CancelAfter(TimeSpan.FromSeconds(60));
                    await using var wire=await listener.Accept(deadline.Token).ConfigureAwait(false);
                    await using var tls=await KdeConnectWire.Secure(wire,true,own!,view.RemoteId!,fingerprint,deadline.Token).ConfigureAwait(false);
                    long sent=0;byte[] buffer=new byte[65536];
                    using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    while(sent<file.Bytes)
                    {
                        Require();if(!View().Paired)throw new IOException(I18n.Diagnostic("KDE Connect coupling canceled.", "831b707096ed"));
                        int count=await item.Input.ReadAsync(buffer.AsMemory(0,(int)Math.Min(buffer.Length,file.Bytes-sent)),ct).ConfigureAwait(false);
                        if(count==0)throw new EndOfStreamException(I18n.Diagnostic("The shared file has been changed.", "0409968bbad4"));
                        await tls.WriteAsync(buffer.AsMemory(0,count),ct).ConfigureAwait(false);digest.AppendData(buffer,0,count);sent+=count;
                        results[index]=results[index] with{SentBytes=sent,State="sending"};Update(old=>old with{Bytes=sent});
                    }
                    await tls.FlushAsync(ct).ConfigureAwait(false);
                    results[index]=results[index] with{State="sent-unconfirmed",Sha256=Convert.ToHexStringLower(digest.GetHashAndReset())};
                }
                outcome="sent-unconfirmed";
            }
            catch(Exception error)when(error is not OutOfMemoryException)
            {
                outcome=error is OperationCanceledException?"cancelled":"failed";
                issue=error is IOException or FormatException?TvLibrary.Title(error.Message,220):"KDE Connect transmission was interrupted.";throw;
            }
            finally
            {
                history(new(transfer,"send",peer.ToString(),fingerprint,started,DateTimeOffset.UtcNow,outcome,results,kind,issue));
                Update(old=>old with{Transfer=null,Issue=issue??old.Issue});
            }
        }
        finally{sendActions.Release();}
    }
    public async ValueTask DisposeAsync()
    {
        if(Interlocked.Exchange(ref disposed,1)!=0)return;
        await ReleaseRemotePointer().ConfigureAwait(false);
        await ReleasePresenter().ConfigureAwait(false);
        await stop.CancelAsync().ConfigureAwait(false);
        await work.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await guard.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await sendActions.WaitAsync().ConfigureAwait(false);sendActions.Release();
        await pairActions.WaitAsync().ConfigureAwait(false);pairActions.Release();
        await writes.WaitAsync().ConfigureAwait(false);writes.Release();
        await remoteInputActions.WaitAsync().ConfigureAwait(false);remoteInputActions.Release();
        remoteInputActions.Dispose();
        await presenterWrites.WaitAsync().ConfigureAwait(false);presenterWrites.Release();
        await sftpActions.WaitAsync().ConfigureAwait(false);sftpActions.Release();
        await sftpShareActions.WaitAsync().ConfigureAwait(false);sftpShareActions.Release();
        ClearSftpShare();await sftpShareCleanup.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        own?.Dispose();remote?.Dispose();stop.Dispose();
    }
}
