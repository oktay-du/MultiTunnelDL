using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

internal sealed record AirPlayReceiveLaunch(string Profile,AirPlayReceiveRequest Request);

public sealed partial class Engine
{
    internal event Action<AirPlayReceiveLaunch>? AirPlayReceiveRequested;
    private readonly SemaphoreSlim airPlayReceiveActions=new(1,1);
    private IAirPlayReceiveSession? airPlayReceiver;
    private AirPlayReceiveStatus airPlayReceiveLast=new();
    private sealed record AirPlayCaptureSelection(string Session,string Offer,string Root,string Path,long Maximum);
    private sealed class AirPlayCaptureRun(AirPlayCaptureSelection selection)
    {
        internal readonly AirPlayCaptureSelection Selection=selection;
        internal MirrorCaptureFile? Capture;
        internal MirrorRecordingStatus? Status;
    }
    private readonly object airPlayCaptureApprovalGate=new();
    private AirPlayCaptureSelection? airPlayCaptureSelection;
    private AirPlayCaptureRun? airPlayCaptureRun;
    private sealed record AirPlayReceiveDraft(AirPlayReceiveReview View,LocalLink Link,IPAddress Sender,string Profile);
    public static bool AirPlayCompatibilityAvailable()=>AirPlayCompatibilityReceiver.Available();
    private static AirPlayReceiveDraft ReviewAirPlayReceive(State state,AirPlayReceiveRequest request)
    {
        TvLibrary.Require();
        if(!NetworkPermits(state.Settings,"https","fetch"))throw new IOException(I18n.Diagnostic("Local media reception is blocked in the network functions.", "b91aa67d5133"));
        var link=LocalLink.Select(request.Adapter,request.AdapterId);var sender=link.Peer(request.Sender);
        string name=AirDropProtocol.DisplayName(request.Name,48);
        if(name.Contains('.') || Encoding.UTF8.GetByteCount(name)>48 || request.Port is <0 or >65535 ||
            request.Minutes is <1 or >120 || request.Transient && !request.Pairing)
            throw new FormatException(I18n.Diagnostic("Check AirPlay name, port, pairing and reception time.", "42e6f179a582"));
        if(request.Discovery && !link.View.Multicast)throw new FormatException(I18n.Diagnostic("AirPlay visibility requires a multicast adapter.", "cd2e7ed5cd16"));
        if(request.PreferHevc&&!request.CompatibilityMirror)
            throw new FormatException(I18n.Diagnostic("HEVC is intended for Apple-compatible screen mirroring.", "0b16345c5ba2"));
        if(request.CompatibilityMirror)
        {
            if(link.IsIpv6 || request.DirectMirror || request.Transient || !request.Pairing)
                throw new FormatException(I18n.Diagnostic("Apple screen mirroring requires an IPv4 adapter and PIN coupling.", "556ede2ef88b"));
            if(!AirPlayCompatibilityAvailable())throw new IOException(I18n.Diagnostic("The Apple compatibility receiver must be set up.", "093c7c132164"));
        }
        AirPlaySapBinding? fairPlay=null;
        if(!string.IsNullOrWhiteSpace(request.FairPlayHelper))
        {
            if(!request.DirectMirror||request.CompatibilityMirror||request.Transient)
                throw new FormatException(I18n.Diagnostic("The native FairPlay mirroring requires direct mirroring mode and permanent coupling.", "17b77f67db7d"));
            fairPlay=AirPlayFairPlayReceiver.Review(request.FairPlayHelper);
        }
        string profile=Storage.Root;
        string revision=BroadcastRevision(new{Profile=profile,Link=link.View,Sender=sender.ToString(),request.Port,Name=name,
            request.Minutes,request.Discovery,request.Pairing,request.Transient,request.DirectMirror,request.CompatibilityMirror,request.Ptp,request.PreferHevc,FairPlay=fairPlay});
        return new(new(revision,link.View.Address,link.View.Id,sender.ToString(),request.Port,name,request.Minutes,
            request.Discovery,request.Pairing,request.Transient,request.DirectMirror,request.CompatibilityMirror,request.Ptp&&!request.CompatibilityMirror,
            request.PreferHevc,fairPlay),link,sender,profile);
    }
    public static AirPlayReceiveReview SavedAirPlayReceiveReview(AirPlayReceiveRequest request)=>ReviewAirPlayReceive(Storage.Read(),request).View;
    public AirPlayReceiveReview PreviewAirPlayReceive(AirPlayReceiveRequest request)
    {lock(gate)return ReviewAirPlayReceive(state,request).View;}
    public bool SubmitAirPlayReceive(AirPlayReceiveRequest request)
    {
        Action<AirPlayReceiveLaunch> handler;AirPlayReceiveLaunch launch;
        lock(gate)
        {
            var draft=ReviewAirPlayReceive(state,request);
            if(!request.Confirm || request.Revision!=draft.View.Revision)throw new FormatException(I18n.Diagnostic("Re-check and confirm the AirPlay receiver.", "8ca6f537d9d2"));
            if(offlineFixture || airPlayReceiver?.Active==true)throw new IOException(I18n.Diagnostic("The AirPlay receiver is currently not available.", "aeb60fda020e"));
            handler=AirPlayReceiveRequested??throw new IOException(I18n.Diagnostic("Open the desktop app for AirPlay reception.", "8b9437ec6572"));
            launch=new(draft.Profile,request);
        }
        handler(launch);return true;
    }
    internal async Task<AirPlayReceiveStatus> OpenAirPlayReceive(AirPlayReceiveRequest request,CancellationToken token)
    {
        if(offlineFixture)throw new IOException(I18n.Diagnostic("AirPlay reception is turned off in offline mode.", "d86e169f023f"));
        await airPlayReceiveActions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            AirPlayReceiveDraft draft;IAirPlayReceiveSession? old;AirPlayReceiverIdentity? identity;
            lock(gate)
            {
                draft=ReviewAirPlayReceive(state,request);
                if(!request.Confirm || request.Revision!=draft.View.Revision)throw new FormatException(I18n.Diagnostic("Re-check and confirm AirPlay reception.", "e268cfa77399"));
                if(airPlayReceiver?.Active==true)throw new IOException(I18n.Diagnostic("There is already an AirPlay reception.", "c417e212366f"));
                old=airPlayReceiver;airPlayReceiver=null;
                if(!draft.View.CompatibilityMirror && state.AirPlayReceiverIdentity==null)
                {
                    state.AirPlayReceiverIdentity=AirPlayReceiverIdentity.Create();
                    try{Storage.Save(state);}
                    catch{state.AirPlayReceiverIdentity=null;airPlayReceiver=old;throw;}
                }
                identity=draft.View.CompatibilityMirror?null:state.AirPlayReceiverIdentity;
            }
            if(old!=null)await old.DisposeAsync().ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            bool Allowed()=>!LocalUsers.Locked && Storage.Root==draft.Profile && !lifetime.IsCancellationRequested &&
                AllowsNetworkAction("https","fetch");
            AirPlayReceiverController? Lookup(string id)
            {
                lock(gate)
                    return Allowed() && identity!=null && state.AirPlayReceiverIdentity?.Seed==identity.Seed?
                        state.AirPlayReceiverIdentity.Controllers.FirstOrDefault(item=>item.Identifier==id):null;
            }
            bool Remember(AirPlayReceiverController controller)
            {
                lock(gate)
                {
                    if(!Allowed() || identity==null || state.AirPlayReceiverIdentity is not {} current || current.Seed!=identity.Seed)return false;
                    var paired=current.Controllers.FirstOrDefault(item=>item.Identifier==controller.Identifier);
                    if(paired!=null)return paired.PublicKey==controller.PublicKey;
                    if(current.Controllers.Length>=16)return false;
                    state.AirPlayReceiverIdentity=current with{Controllers=[..current.Controllers,controller]};
                    try{Storage.Save(state);return true;}
                    catch(Exception failure)when(failure is IOException or UnauthorizedAccessException or CryptographicException)
                    {state.AirPlayReceiverIdentity=current;return false;}
                }
            }
            IAirPlayReceiveSession receiver=draft.View.CompatibilityMirror?
                new AirPlayCompatibilityReceiver(draft.View,draft.Link,draft.Sender,Allowed,lifetime.Token):
                new AirPlayReceiver(draft.View,draft.Link,draft.Sender,identity!,Lookup,Remember,Allowed,lifetime.Token);
            try
            {
                lock(gate)
                {
                    TvLibrary.Require(draft.Profile);
                    if(!Allowed() || token.IsCancellationRequested)throw new IOException(I18n.Diagnostic("AirPlay reception has been revoked.", "2ba7176511d7"));
                    airPlayReceiver=receiver;receiver.Start();
                    airPlayCaptureSelection=null;airPlayCaptureRun=null;
                }
                return receiver.View();
            }
            catch{await receiver.DisposeAsync().ConfigureAwait(false);throw;}
        }
        finally{airPlayReceiveActions.Release();}
    }
    public AirPlayReceiveStatus AirPlayReceiveCurrent()
    {
        TvLibrary.Require();IAirPlayReceiveSession? receiver;AirPlayReceiveStatus last;AirPlayCaptureRun? recording;
        lock(gate){receiver=airPlayReceiver;last=airPlayReceiveLast;recording=airPlayCaptureRun;}
        var status=receiver?.View()??last;
        return recording!=null&&recording.Selection.Session==status.Id?status with{Recording=recording.Capture?.View??recording.Status}:status;
    }
    internal string? AirPlayReceivePin()
    {
        TvLibrary.Require();lock(gate)return airPlayReceiver?.Pin;
    }
    public bool ApproveAirPlayReceive(AirPlayReceiveApproval request)
    {
        TvLibrary.Require();
        lock(airPlayCaptureApprovalGate)
        {
            IAirPlayReceiveSession? receiver;lock(gate)receiver=airPlayReceiver;
            if(receiver==null||receiver.Id!=request.Id)return false;
            var offer=receiver.View().Offer;
            if(offer==null||offer.Id!=request.Offer||offer.Revision!=request.Revision||offer.State!="offered")return false;
            if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the specific AirPlay offer.", "19ff44162663"));
            var path=ReviewMirrorRecording(request.RecordingPath,request.MaximumRecordingBytes,".mkv");
            if(path!=null&&(!request.Accept||offer.Kind is not ("audio" or "mirror")))
                throw new FormatException(I18n.Diagnostic("Select an AirPlay screen or audio transmission for recording.", "b4943b39901f"));
            var selection=path==null?null:new AirPlayCaptureSelection(request.Id,offer.Id,Storage.Root,path,request.MaximumRecordingBytes);
            lock(gate)
            {
                if(airPlayReceiver!=receiver)return false;
                airPlayCaptureSelection=selection;
            }
            bool accepted=false;
            try{accepted=receiver.Approve(request);return accepted;}
            finally
            {
                if(!accepted)lock(gate)if(airPlayCaptureSelection==selection)airPlayCaptureSelection=null;
            }
        }
    }
    internal async Task PlayAirPlayReceive(string id,string offer,BroadcastSink sink,CancellationToken token)
    {
        TvLibrary.Require();IAirPlayReceiveSession? receiver;AirPlayCaptureRun? run=null;
        lock(gate)
        {
            receiver=airPlayReceiver;
            if(receiver?.Id==id&&airPlayCaptureSelection is {} selection&&selection.Session==id&&selection.Offer==offer)
            {
                run=new(selection);airPlayCaptureRun=run;airPlayCaptureSelection=null;
            }
        }
        if(receiver?.Id!=id)throw new IOException(I18n.Diagnostic("AirPlay reception is no longer available.", "b2f0d6a46569"));
        Action<ReadOnlyMemory<byte>>? observer=null;bool interrupted=false;
        try
        {
            if(run!=null)
            {
                try
                {
                    var capture=new MirrorCaptureFile(run.Selection.Path,run.Selection.Maximum);
                    lock(gate)run.Capture=capture;
                    observer=capture.EnqueueCopy;sink.Video.AttachCapture(observer);
                }
                catch(Exception error)when(error is IOException or UnauthorizedAccessException)
                {lock(gate)run.Status=new("failed",Issue:TvLibrary.Title(error.Message,180));}
            }
            await receiver.Attach(offer,sink,token).ConfigureAwait(false);
        }
        catch(OperationCanceledException){throw;}
        catch{interrupted=true;throw;}
        finally
        {
            if(observer!=null)sink.Video.DetachCapture(observer);
            if(run?.Capture!=null)
            {
                var value=receiver.View();
                var result=await FinalizeMirrorCapture(run.Capture,run.Selection.Root,"airplay","Airplay recording",
                    interrupted||value.State=="failed"||value.Lost>0).ConfigureAwait(false);
                lock(gate){run.Status=result;run.Capture=null;}
            }
        }
    }
    internal MediaReceiverCommand[] AirPlayReceiveCommands(string id,string offer)
    {
        IAirPlayReceiveSession? receiver;lock(gate)receiver=airPlayReceiver;
        return receiver?.Id==id?receiver.TakeCommands(offer):[];
    }
    internal void AirPlayReceiveFeedback(string id,string offer,MediaReceiverFeedback feedback)
    {
        IAirPlayReceiveSession? receiver;lock(gate)receiver=airPlayReceiver;
        if(receiver?.Id==id)receiver.Feedback(offer,feedback);
    }
    internal byte[]? AirPlayReceivePhoto(string id,string offer)
    {
        TvLibrary.Require();IAirPlayReceiveSession? receiver;lock(gate)receiver=airPlayReceiver;
        return receiver?.Id==id?receiver.TakePhoto(offer):null;
    }
    internal EmbeddedArtwork? AirPlayReceiveArtwork(string id,string offer)
    {
        TvLibrary.Require();IAirPlayReceiveSession? receiver;lock(gate)receiver=airPlayReceiver;
        return receiver?.Id==id?receiver.CurrentArtwork(offer):null;
    }
    public AirPlayArtworkExported ExportAirPlayArtwork(AirPlayArtworkExport request)
    {
        TvLibrary.Require();
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the received title image and local destination path.", "d70c48dc5f96"));
        var image=AirPlayReceiveArtwork(request.Id,request.Offer)??throw new IOException(I18n.Diagnostic("There is no current AirPlay title image.", "813f7b4963f8"));
        string hash=Convert.ToHexStringLower(SHA256.HashData(image.Bytes));
        if(!hash.Equals(request.Sha256,StringComparison.OrdinalIgnoreCase))throw new IOException("The AirPlay title picture has since been changed.");
        string path=LocalShareFiles.ValidateVolumePath(request.Path);
        string folder=LocalShareFiles.ValidatePath(Path.GetDirectoryName(path)!);
        if(!Directory.Exists(folder))throw new IOException(I18n.Diagnostic("The selected destination folder is missing.", "bc46165cbd70"));
        string extension=Path.GetExtension(path).ToLowerInvariant();
        if(image.Mime=="image/jpeg"&&extension is not (".jpg" or ".jpeg")||image.Mime=="image/png"&&extension!=".png")
            throw new FormatException(I18n.Diagnostic("The file extension must match the received image format.", "5804aa547016"));
        bool created=false;
        try
        {
            using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            created=true;output.Write(image.Bytes);output.Flush(true);
            return new(path,image.Bytes.Length,hash,image.Mime);
        }
        catch{if(created)File.Delete(path);throw;}
    }
    internal void CloseAirPlayOffer(string id,string offer)
    {
        IAirPlayReceiveSession? receiver;lock(gate)receiver=airPlayReceiver;
        if(receiver?.Id==id)receiver.CloseOffer(offer);
    }
    public async Task<bool> StopAirPlayReceive(AirPlayReceiveStop request,CancellationToken token)
    {
        TvLibrary.Require();
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the AirPlay reception stop.", "e52b0d0df518"));
        await airPlayReceiveActions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            IAirPlayReceiveSession? receiver;lock(gate)
            {
                receiver=airPlayReceiver;if(receiver?.Id!=request.Id)return false;
                airPlayReceiver=null;airPlayCaptureSelection=null;
            }
            await receiver!.DisposeAsync().ConfigureAwait(false);
            lock(gate)airPlayReceiveLast=receiver.View();return true;
        }
        finally{airPlayReceiveActions.Release();}
    }
    private static AirPlayReceiverPair[] AirPlayPairs(State state)=>(state.AirPlayReceiverIdentity?.Controllers??[])
        .Select(item=>new AirPlayReceiverPair(TvLibrary.Hash(item.Identifier),Convert.ToHexStringLower(SHA256.HashData(
            Convert.FromBase64String(item.PublicKey))),item.Paired)).ToArray();
    public AirPlayReceiverPair[] AirPlayReceiverPairs()
    {TvLibrary.Require();lock(gate)return AirPlayPairs(state);}
    public static AirPlayReceiverPair[] SavedAirPlayReceiverPairs()
    {TvLibrary.Require();return AirPlayPairs(Storage.Read());}
    public bool ForgetAirPlayReceiverPair(AirPlayReceiverForget request)
    {
        TvLibrary.Require();
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the exact paired AirPlay device for removal.", "c3d48ea331d2"));
        lock(gate)
        {
            if(airPlayReceiver?.Active==true)throw new IOException(I18n.Diagnostic("End AirPlay reception before removing it.", "328d998b8a18"));
            if(state.AirPlayReceiverIdentity is not {} stored || !AirPlayPairs(state).Any(item=>item.Id==request.Id &&
                item.Fingerprint.Equals(request.Fingerprint,StringComparison.OrdinalIgnoreCase)))return false;
            state.AirPlayReceiverIdentity=stored with{Controllers=stored.Controllers.Where(item=>TvLibrary.Hash(item.Identifier)!=request.Id).ToArray()};
            try{Storage.Save(state);return true;}
            catch{state.AirPlayReceiverIdentity=stored;throw;}
        }
    }
    private async Task FinishAirPlayReceive()
    {
        await airPlayReceiveActions.WaitAsync().ConfigureAwait(false);
        try
        {
            IAirPlayReceiveSession? receiver;lock(gate){receiver=airPlayReceiver;airPlayReceiver=null;}
            if(receiver!=null)await receiver.DisposeAsync().ConfigureAwait(false);
        }
        finally{airPlayReceiveActions.Release();}
    }
}
