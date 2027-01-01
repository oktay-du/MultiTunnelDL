namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    private sealed record SnapcastBroadcastDraft(string Root,SnapcastBroadcastReview Review,LocalLink Link,
        long Modified,string Sample,string Ffmpeg,SnapcastBroadcastRequest Request,IAirPlayReceiveSession? Receiver,AirPlayReceiveOffer? Offer);
    private sealed class SnapcastBroadcastOperation(string id,SnapcastBroadcast broadcast,CancellationTokenSource stop)
    {
        internal readonly string Id=id;
        internal readonly SnapcastBroadcast Broadcast=broadcast;
        internal readonly CancellationTokenSource Stop=stop;
        internal Task? Work;
    }
    private SnapcastBroadcastOperation? snapcastBroadcast;
    private SnapcastBroadcastStatus snapcastBroadcastLast=new();

    private SnapcastBroadcastDraft ReviewSnapcastBroadcast(SnapcastBroadcastRequest request)
    {
        TvLibrary.Require();
        if(!request.Plain||request.Targets is not {Length:>=1 and <=8}||request.Port is <1 or >65535||
            request.BufferMs is <250 or >5000||request.Minutes is <1 or >120||request.WaitForClientsSeconds is <5 or >300)
            throw new FormatException(I18n.Diagnostic("Select file, one to eight private snapcast receivers, share time and unencrypted audio port.", "6696ce008a12"));
        string codec=(request.Codec??"").Trim().ToLowerInvariant();
        if(codec is not ("pcm" or "flac" or "opus" or "ogg")||request.OpusBitrate is <6000 or >512000||
            request.OpusComplexity is <0 or >10||!double.IsFinite(request.VorbisQuality)||request.VorbisQuality is < -.1 or >1||
            request.FlacPredictor is <0 or >4||request.MinimumReady<1||request.MinimumReady>request.Targets.Length)
            throw new FormatException(I18n.Diagnostic("Check snapcast output codec and quality scores.", "60a1344c584c"));
        if((codec is "opus" or "ogg")&&!SnapcastCodec.EncoderAvailable())
            throw new IOException(I18n.Diagnostic("Set up Snapcast Codec Runtime for Opus/Vorbis output.", "cb564cd1ce80"));
        string root=Storage.Root;
        bool live=request.Session!=null||request.Offer!=null||request.OfferRevision!=null;
        if(live?request.File is {Length:>0}||request.Session==null||request.Offer==null||request.OfferRevision==null:
            string.IsNullOrWhiteSpace(request.File))throw new FormatException(I18n.Diagnostic("Select a local file or current AirPlay audio offering.", "92e94e2e218a"));
        var link=LocalLink.Select(request.Adapter,request.AdapterId);
        var targets=request.Targets.Select(target=>
        {
            if(target==null||target.LatencyMs is <-1000 or >2000||target.LatencyMs>=request.BufferMs||
                target.Volume is <0 or >100||target.ClientId is {Length:>128}||target.ClientId?.Any(char.IsControl)==true)
                throw new FormatException(I18n.Diagnostic("Check receiver volume, individual latency and optional client identifier.", "1e0878b9bac6"));
            string peer=link.Peer(target.Peer).ToString();
            return target with{Peer=peer,ClientId=string.IsNullOrWhiteSpace(target.ClientId)?null:target.ClientId.Trim()};
        }).ToArray();
        if(targets.Select(item=>item.Peer).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=targets.Length)
            throw new FormatException(I18n.Diagnostic("Select each Snapcast receiver only once.", "440d8718f0c8"));
        long bytes=0,modified=0;string sample="",filename,ffmpeg;
        IAirPlayReceiveSession? receiver=null;AirPlayReceiveOffer? offer=null;
        if(live)
        {
            lock(gate)receiver=airPlayReceiver;
            offer=receiver?.View().Offer;
            if(receiver==null||receiver.Id!=request.Session||offer==null||offer.Id!=request.Offer||offer.Revision!=request.OfferRevision||
                offer.Kind!="audio"||offer.State!="offered"||offer.Deadline<=DateTimeOffset.UtcNow)
                throw new IOException(I18n.Diagnostic("Select a current AirPlay audio offer.", "898672b2b718"));
            if(targets.Any(target=>target.Peer==offer.Sender))
                throw new FormatException(I18n.Diagnostic("The original AirPlay transmitter cannot be a Snapcast receiver at the same time.", "519f372ff21d"));
            filename=offer.Title;
        }
        else
        {
            filename=LocalShareFiles.ValidatePath(request.File!);
            using var file=LocalShareFiles.Open(filename,true);
            if(file.Length<=0)throw new FormatException(I18n.Diagnostic("Select a non-empty local audio file or video file with sound.", "98dd423b4253"));
            bytes=file.Length;modified=File.GetLastWriteTimeUtc(file.SafeFileHandle).Ticks;sample=LocalShareFiles.SampleSha256(file);
        }
        lock(gate)
        {
            if(!NetworkPermits(state.Settings,"https","offer")||live&&(!NetworkPermits(state.Settings,"https","fetch")||airPlayReceiver!=receiver))
                throw new IOException(I18n.Diagnostic("Local media reception or media release is not permitted.", "381de9e05681"));
            ffmpeg=MediaMuxer.LocalExecutable(state.Settings.HlsFfmpegPath);
        }
        if(ffmpeg.Length==0)throw new IOException(I18n.Diagnostic("FFmpeg in the media dependencies.", "05e895d81dce"));
        var normalized=request with{File=live?null:filename,Adapter=link.View.Address,AdapterId=link.View.Id,Targets=targets,Revision=null,Confirm=false,Codec=codec};
        string revision=BroadcastRevision(new{root,normalized,bytes,modified,sample,ffmpeg});
        return new(root,new(revision,filename,bytes,link.View.Address,link.View.Id,targets,request.Port,
            request.BufferMs,request.Minutes,request.WaitForClientsSeconds,live?"airplay":"file",receiver?.Id,offer?.Id,codec,request.OpusBitrate,request.OpusComplexity,request.VorbisQuality,request.FlacPredictor,request.MinimumReady,request.PauseFileOnDisconnect),
            link,modified,sample,ffmpeg,normalized,receiver,offer);
    }
    public SnapcastBroadcastReview PreviewSnapcastBroadcast(SnapcastBroadcastRequest request)=>ReviewSnapcastBroadcast(request).Review;
    public SnapcastBroadcastStatus SnapcastBroadcastCurrent()
    {TvLibrary.Require();lock(gate)return snapcastBroadcast?.Broadcast.View()??snapcastBroadcastLast;}
    public SnapcastBroadcastStatus StartSnapcastBroadcast(SnapcastBroadcastRequest request)
    {
        if(offlineFixture||!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the selected local Snapcast audio share.", "7c2c12f24c67"));
        var draft=ReviewSnapcastBroadcast(request);
        if(request.Revision!=draft.Review.Revision)throw new IOException(I18n.Diagnostic("The confirmed Snapcast audio release has been changed.", "405cf57678b3"));
        SnapcastBroadcastOperation operation;
        lock(gate)
        {
            TvLibrary.Require(draft.Root);
            if(snapcastBroadcast!=null||!NetworkPermits(state.Settings,"https","offer")||
                draft.Receiver!=null&&(!NetworkPermits(state.Settings,"https","fetch")||airPlayReceiver!=draft.Receiver||airPlayRelay!=null))
                throw new IOException(I18n.Diagnostic("A Snapcast audio share is already running or has been revoked.", "83ea82d68a7d"));
            var stop=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            stop.CancelAfter(TimeSpan.FromMinutes(request.Minutes));
            string id=Guid.NewGuid().ToString("N");
            bool Allowed()
            {
                if(stop.IsCancellationRequested||LocalUsers.Locked||Storage.Root!=draft.Root)return false;
                lock(gate)return snapcastBroadcast?.Id==id&&NetworkPermits(state.Settings,"https","offer")&&
                    (draft.Receiver==null||airPlayReceiver==draft.Receiver&&NetworkPermits(state.Settings,"https","fetch"));
            }
            var broadcast=new SnapcastBroadcast(id,draft.Link,draft.Review.File,draft.Review.Bytes,draft.Modified,draft.Sample,
                draft.Ffmpeg,draft.Request,Allowed,draft.Receiver,draft.Offer);
            operation=new SnapcastBroadcastOperation(id,broadcast,stop);snapcastBroadcast=operation;
        }
        try
        {
            if(draft.Receiver!=null&&draft.Offer!=null&&
                !draft.Receiver.Approve(new(draft.Receiver.Id,draft.Offer.Id,draft.Offer.Revision,true,true)))
                throw new IOException(I18n.Diagnostic("The confirmed AirPlay offer is no longer available.", "4e2a82e33f00"));
        }
        catch
        {
            lock(gate)if(snapcastBroadcast==operation)
            {
                snapcastBroadcastLast=operation.Broadcast.View() with{State="failed",Issue="The AirPlay offer could not be accepted."};
                snapcastBroadcast=null;
            }
            operation.Stop.Dispose();throw;
        }
        lock(gate)
        {
            operation.Work=Task.Run(async()=>
            {
                try{await operation.Broadcast.Run(operation.Stop.Token).ConfigureAwait(false);}
                finally
                {
                    lock(gate)if(snapcastBroadcast==operation)
                    {snapcastBroadcastLast=operation.Broadcast.View();snapcastBroadcast=null;}
                    operation.Stop.Dispose();
                }
            });
            return operation.Broadcast.View();
        }
    }
    public async Task<bool> UpdateSnapcastBroadcast(SnapcastBroadcastUpdate request)
    {
        TvLibrary.Require();
        if(!request.Confirm||request.Volume is <0 or >100||request.LatencyMs is <-1000 or >2000||
            request.Volume==null&&request.LatencyMs==null&&request.Muted==null)
            throw new FormatException(I18n.Diagnostic("Confirm the change of recipient.", "8e7a0061e4dc"));
        SnapcastBroadcastOperation? operation;
        lock(gate)operation=snapcastBroadcast?.Id==request.Id?snapcastBroadcast:null;
        if(operation==null)return false;
        if(request.LatencyMs is {} latency&&latency>=operation.Broadcast.View().BufferMs)
            throw new FormatException(I18n.Diagnostic("The latency correction shall be less than the common audio buffer.", "a88eb2e24d25"));
        return await operation.Broadcast.Update(request).ConfigureAwait(false);
    }
    public bool StopSnapcastBroadcast(PrivateMediaDownloadStop request)
    {
        TvLibrary.Require();
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm to end the local Snapcast audio sharing.", "9e4970df3698"));
        SnapcastBroadcastOperation? operation;lock(gate)operation=snapcastBroadcast?.Id==request.Id?snapcastBroadcast:null;
        if(operation==null)return false;
        try{operation.Stop.Cancel();return true;}catch(ObjectDisposedException){return false;}
    }
    private async Task FinishSnapcastBroadcast()
    {
        Task? work;lock(gate)work=snapcastBroadcast?.Work;
        if(work!=null)await work.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }
}
