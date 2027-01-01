using System.Net;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record KdeConnectForget(string DeviceId,bool Confirm=false);
public sealed record KdeConnectPing(string Session,bool Battery=false,bool Confirm=false);

public sealed partial class Engine
{
    private sealed record KdeDraft(KdeConnectReview View,LocalLink Link,IPAddress Peer,string Directory,string Profile);
    private sealed record KdeShareDraft(KdeConnectShareReview View,WindowsShareSelection[] Sources,string? Text,string? Link,string Profile);
    private readonly SemaphoreSlim kdeActions=new(1,1);
    private KdeConnectSession? kdeSession;
    private KdeConnectStatus kdeLast=new();
    private static KdeDraft ReviewKde(State state,KdeConnectRequest request)
    {
        TvLibrary.Require();
        if(!NetworkPermits(state.Settings,"https","offer") || !NetworkPermits(state.Settings,"https","fetch"))
            throw new IOException(I18n.Diagnostic("Local device releases are blocked in the network functions.", "226a36df59ff"));
        var link=LocalLink.Select(request.Adapter,request.AdapterId);var peer=link.Peer(request.Peer);
        string profile=Storage.Root,name=AirDropProtocol.DisplayName(request.Name,32);
        string? remoteId=string.IsNullOrWhiteSpace(request.RemoteId)?null:request.RemoteId.Trim();
        if(remoteId!=null && !KdeConnectWire.DeviceId(remoteId) || request.Port!=0 && (!KdeConnectWire.ValidPort(request.Port)||remoteId==null))
            throw new FormatException(I18n.Diagnostic("When setting up a direct connection, specify the KDE Connect device ID and a port from 1716 to 1764.", "5d01eb20750b"));
        if(request.Minutes is <1 or >120 || request.MaximumBytes is <1 or >1099511627776)
            throw new FormatException(I18n.Diagnostic("Check KDE Connect Receipt Duration and File Size.", "349e2fa94dd3"));
        if(request.SharePlayerDetails&&!request.SharePlayer)throw new FormatException(I18n.Diagnostic("Activate media release before submitting title details.", "1ef911f7613a"));
        if(request.PausePlayerOnCall&&!request.ReceiveCalls)throw new FormatException(I18n.Diagnostic("Activate call events before the automatic player pause.", "9d2945220206"));
        if(request.ProtocolVersion is not (7 or 8))throw new FormatException(I18n.Diagnostic("Select KDE Connect protocol 7 or 8.", "f8843163bffb"));
        if(request.ProtocolVersion==7&&request.Port!=0)
            throw new FormatException(I18n.Diagnostic("KDE Connect 7 requires a device announcement and the response of the opposite station.", "7863f7af9af1"));
        string directory=LocalShareFiles.ValidateLocalOutputDirectory(request.Directory);
        if(!Directory.Exists(directory))throw new IOException(I18n.Diagnostic("The local KDE Connect receiving folder is not available.", "1b32c03c8203"));
        string revision=BroadcastRevision(new{Profile=profile,Adapter=link.View,Peer=peer.ToString(),Directory=directory,Name=name,
            RemoteId=remoteId,request.Port,request.Minutes,request.MaximumBytes,request.Clipboard,request.RemoteMedia,request.SharePlayer,
            request.SharePlayerDetails,request.ShareBattery,request.FindDevice,request.ProtocolVersion,request.ReceiveNotifications,request.ShareNotifications,request.RemoteInput,request.ReceiveInput,
            request.RemoteCommands,request.ShareCommands,request.RemoteVolume,request.ShareSystemVolume,request.ReceiveCalls,request.PausePlayerOnCall,request.ReceiveConnectivity,request.RemoteSftp,request.ShareSftp,request.RemotePresenter,request.ReceivePresenter});
        return new(new(revision,link.View.Address,link.View.Id,peer.ToString(),name,remoteId,request.Port,request.Minutes,request.MaximumBytes,
            request.Clipboard,request.RemoteMedia,request.SharePlayer,request.SharePlayerDetails,request.ShareBattery,request.FindDevice,request.ProtocolVersion,
            request.ReceiveNotifications,request.ShareNotifications,request.RemoteInput,request.ReceiveInput,request.RemoteCommands,request.ShareCommands,
            request.RemoteVolume,request.ShareSystemVolume,request.ReceiveCalls,request.PausePlayerOnCall,request.ReceiveConnectivity,request.RemoteSftp,request.ShareSftp,request.RemotePresenter,request.ReceivePresenter),
            link,peer,directory,profile);
    }
    public static KdeConnectReview SavedKdeReview(KdeConnectRequest request)=>ReviewKde(Storage.Read(),request).View;
    public KdeConnectReview PreviewKde(KdeConnectRequest request){lock(gate)return ReviewKde(state,request).View;}
    public KdeConnectStatus KdeCurrent()
    {
        TvLibrary.Require();KdeConnectSession? session;KdeConnectStatus last;lock(gate){session=kdeSession;last=kdeLast;}
        return session?.View()??last;
    }
    public KdeConnectPeer[] KdePeers(){TvLibrary.Require();lock(gate)return state.KdeConnectPeers.ToArray();}
    public static KdeConnectPeer[] SavedKdePeers(){TvLibrary.Require();return Storage.Read().KdeConnectPeers.ToArray();}
    public KdeConnectReceipt[] KdeHistory(){TvLibrary.Require();lock(gate)return state.KdeConnectHistory.OrderByDescending(item=>item.Finished).ToArray();}
    public static KdeConnectReceipt[] SavedKdeHistory(){TvLibrary.Require();return Storage.Read().KdeConnectHistory.OrderByDescending(item=>item.Finished).ToArray();}
    public async Task<KdeConnectStatus> StartKde(KdeConnectRequest request,CancellationToken token)
    {
        if(offlineFixture)throw new IOException(I18n.Diagnostic("KDE Connect is off in offline mode.", "b5f38e525ad0"));
        await kdeActions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            KdeDraft draft;KdeConnectSession? previous;KdeConnectIdentity identity;
            lock(gate)
            {
                draft=ReviewKde(state,request);
                if(!request.Confirm || request.Revision!=draft.View.Revision)throw new FormatException(I18n.Diagnostic("Confirm the selected KDE Connect item.", "7e4b75fc9ffd"));
                if(kdeSession?.Active==true)throw new IOException(I18n.Diagnostic("A KDE Connect connection is already running.", "a30d09d32852"));
                previous=kdeSession;kdeSession=null;
                if(state.KdeConnectIdentity==null)
                {
                    state.KdeConnectIdentity=KdeConnectIdentity.Create();
                    try{Storage.Save(state);}catch{state.KdeConnectIdentity=null;throw;}
                }
                identity=state.KdeConnectIdentity;
            }
            if(previous!=null)await previous.DisposeAsync().ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            bool Allowed()=>!LocalUsers.Locked && Storage.Root==draft.Profile && !lifetime.IsCancellationRequested &&
                AllowsNetworkAction("https","offer") && AllowsNetworkAction("https","fetch");
            KdeConnectPeer? Known(string id)
            {
                lock(gate)
                {
                    TvLibrary.Require(draft.Profile);
                    return state.KdeConnectPeers.FirstOrDefault(item=>item.Id==id);
                }
            }
            void Remember(string id,KdeConnectPeer? item)
            {
                lock(gate)
                {
                    TvLibrary.Require(draft.Profile);var old=state.KdeConnectPeers;
                    state.KdeConnectPeers=old.Where(peer=>peer.Id!=id).Concat(item==null?Array.Empty<KdeConnectPeer>():[item]).TakeLast(64).ToList();
                    try{Storage.Save(state);}catch{state.KdeConnectPeers=old;throw;}
                }
            }
            var session=new KdeConnectSession(draft.View,draft.Link,draft.Peer,draft.Directory,identity,Allowed,Known,Remember,
                (staging,file,hash,ct)=>PublishPrivateReceivedFile(draft.Profile,draft.Directory,staging,file,hash,null,"kdeconnect","KDE Connect",ct),
                receipt=>
                {
                    lock(gate)if(!LocalUsers.Locked && Storage.Root==draft.Profile)
                        _=TrySaveBoundedHistory(state.KdeConnectHistory,receipt,128,value=>state.KdeConnectHistory=value);
                },lifetime.Token,CurrentKdeLocalPlayer,(session,player,action,value)=>QueueKdeLocalPlayer(session,draft.Profile,player,action,value),
                action=>RunKdeLocalCommand(draft.Profile,action));
            try
            {
                lock(gate)
                {
                    TvLibrary.Require(draft.Profile);
                    if(!Allowed() || token.IsCancellationRequested)throw new IOException(I18n.Diagnostic("KDE Connect has been revoked.", "4db3bb85bf0a"));
                    kdeSession=session;
                }
                return session.View();
            }
            catch{await session.DisposeAsync().ConfigureAwait(false);throw;}
        }
        finally{kdeActions.Release();}
    }
    private KdeConnectSession KdeSession(string id)
    {
        TvLibrary.Require();lock(gate)return kdeSession!=null && kdeSession.Id==id?kdeSession:
            throw new IOException(I18n.Diagnostic("KDE Connect connection is not available.", "e19c568d7373"));
    }
    public Task<bool> PairKde(KdeConnectPairAction request,CancellationToken token)=>KdeSession(request.Id).RequestPair(request,token);
    public Task<bool> ConfirmKdePair(KdeConnectPairAction request,CancellationToken token)=>KdeSession(request.Id).ConfirmPair(request,token);
    public Task<bool> UnpairKde(KdeConnectStop request,CancellationToken token)=>KdeSession(request.Id).Unpair(request,token);
    public bool ApproveKde(KdeConnectApproval request)=>KdeSession(request.Id).Approve(request);
    public Task<bool> PingKde(KdeConnectPing request,CancellationToken token)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm KDE Connect device request.", "4745ee36946b"));
        return KdeSession(request.Session).Ping(request.Session,request.Battery,token);
    }
    public KdeClipboardReview PreviewKdeClipboard(KdeClipboardRequest request)=>KdeSession(request.Session).ClipboardReview(request);
    public Task<bool> SendKdeClipboard(KdeClipboardRequest request,CancellationToken token)=>KdeSession(request.Session).SendClipboard(request,token);
    public Task<bool> ControlKdeMedia(KdeMediaRequest request,CancellationToken token)=>KdeSession(request.Session).ControlRemoteMedia(request,token);
    public KdeCommandList KdeCommands(KdeCommandListRequest request)=>KdeSession(request.Session).Commands(request);
    public Task<bool> RefreshKdeCommands(KdeCommandListRequest request,CancellationToken token)=>KdeSession(request.Session).RequestCommands(request,token);
    public KdeCommandReview PreviewKdeCommand(KdeCommandRequest request)=>KdeSession(request.Session).CommandReview(request);
    public Task<bool> RunKdeCommand(KdeCommandRequest request,CancellationToken token)=>KdeSession(request.Session).RunRemoteCommand(request,token);
    public KdeVolumeSink[] KdeVolume(KdeVolumeListRequest request)=>KdeSession(request.Session).VolumeSinks(request);
    public Task<bool> RefreshKdeVolume(KdeVolumeListRequest request,CancellationToken token)=>KdeSession(request.Session).RequestVolume(request,token);
    public KdeVolumeReview PreviewKdeVolume(KdeVolumeRequest request)=>KdeSession(request.Session).VolumeReview(request);
    public Task<bool> SetKdeVolume(KdeVolumeRequest request,CancellationToken token)=>KdeSession(request.Session).SetRemoteVolume(request,token);
    public KdeCallEvent[] KdeCalls(KdeCallListRequest request)=>KdeSession(request.Session).CallEvents(request);
    public KdeCallMuteReview PreviewKdeCallMute(KdeCallMuteRequest request)=>KdeSession(request.Session).CallMuteReview(request);
    public Task<bool> MuteKdeCall(KdeCallMuteRequest request,CancellationToken token)=>KdeSession(request.Session).MuteCall(request,token);
    public Task<bool> RequestKdeConnectivity(KdeConnectivityRequest request,CancellationToken token)=>KdeSession(request.Session).RequestConnectivity(request,token);
    public Task<bool> RequestKdeSftp(KdeSftpRequest request,CancellationToken token)=>KdeSession(request.Session).RequestSftp(request,token);
    public Task<KdeSftpDirectory> ListKdeSftp(KdeSftpListRequest request,CancellationToken token)=>KdeSession(request.Session).ListSftp(request,token);
    public KdeSftpFileReview PreviewKdeSftp(KdeSftpFileRequest request)=>KdeSession(request.Session).PreviewSftp(request);
    public Task<LocalSendFileResult> DownloadKdeSftp(KdeSftpFileRequest request,CancellationToken token)=>KdeSession(request.Session).DownloadSftp(request,token);
    public bool CloseKdeSftp(KdeSftpClose request)=>KdeSession(request.Session).CloseSftp(request);
    private string RunKdeLocalCommand(string profile,string action)
    {
        lock(gate)
        {
            TvLibrary.Require(profile);
            if(!NetworkPermits(state.Settings,"https","offer"))throw new IOException(I18n.Diagnostic("Local device release blocked.", "a337b5fe639b"));
            switch(action)
            {
                case "mtdl.queue.hold":Queue(false);return "Start of new waiting downloads stopped.";
                case "mtdl.queue.start":Queue(true);return "Download queue started.";
                case "mtdl.queue.state":return $"Waiting: {state.Jobs.Count(job=>job.Status=="Waiting")} · Active: {running.Count} · Finished: {state.Jobs.Count(job=>job.Status=="Finished")}";
                default:throw new FormatException(I18n.Diagnostic("Unknown multitunnelDL command.", "442ff0a43dfa"));
            }
        }
    }
    public KdeNotificationView[] KdeNotifications(KdeNotificationList request)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm display notifications of the coupled counterpart.", "9193a28e0e5a"));
        return KdeSession(request.Session).Notifications();
    }
    public Task<bool> KdeNotificationControl(KdeNotificationCommand request,CancellationToken token)=>KdeSession(request.Session).NotificationControl(request,token);
    public Task<bool> SendKdeNotification(KdeNotificationPost request,CancellationToken token)=>KdeSession(request.Session).SendNotification(request,token);
    public Task<bool> SendKdeRemoteInput(KdeRemoteInputRequest request,CancellationToken token)=>KdeSession(request.Session).SendRemoteInput(request,token);
    internal string? UpdateKdeInputReady(bool ready)
    {
        KdeConnectSession? session;lock(gate)session=kdeSession;
        return session!=null&&session.SetInputReady(ready&&!LocalUsers.Locked)?session.Id:null;
    }
    internal KdeInboundInput? TakeKdeInput(string id)
    {
        KdeConnectSession? session;lock(gate)session=kdeSession;
        return session?.Id==id&&!LocalUsers.Locked?session.TakeInput():null;
    }
    public Task<bool> FindKdeDevice(KdeFindRequest request,CancellationToken token)=>KdeSession(request.Session).Find(request,token);
    public bool ForgetKde(KdeConnectForget request)
    {
        TvLibrary.Require();
        if(!request.Confirm || !KdeConnectWire.DeviceId(request.DeviceId))throw new FormatException(I18n.Diagnostic("Confirm the stored KDE Connect device.", "891c67ff2cd9"));
        KdeConnectSession? session;lock(gate)session=kdeSession;
        if(session?.Active==true && session.View().RemoteId==request.DeviceId)
            throw new IOException(I18n.Diagnostic("Unplug the active KDE Connect coupling first.", "0be3d5937366"));
        lock(gate)
        {
            var old=state.KdeConnectPeers;if(!old.Any(peer=>peer.Id==request.DeviceId))return false;
            state.KdeConnectPeers=old.Where(peer=>peer.Id!=request.DeviceId).ToList();
            try{Storage.Save(state);return true;}catch{state.KdeConnectPeers=old;throw;}
        }
    }
    private KdeShareDraft ReviewKdeShare(KdeConnectSession session,KdeConnectShareRequest request)
    {
        var connected=session.View();
        if(connected.State!="connected" || !connected.Paired || connected.Fingerprint==null)
            throw new IOException(I18n.Diagnostic("KDE Connect device first connect and pair.", "3847734dda3c"));
        string? text=string.IsNullOrWhiteSpace(request.Text)?null:request.Text;
        string? url=string.IsNullOrWhiteSpace(request.Link)?null:CdpNearShare.Link(request.Link);
        int count=(request.Items?.Length??0)+(request.Paths?.Length??0);
        if((text!=null?1:0)+(url!=null?1:0)+(count>0?1:0)!=1 || count>32 ||
            text!=null && Encoding.UTF8.GetByteCount(text)>16384)
            throw new FormatException(I18n.Diagnostic("Select up to 32 files, a link or text for KDE Connect.", "6e53e65d1766"));
        var sources=count==0?Array.Empty<WindowsShareSelection>():ReviewWindowsShare(state,new(request.Items,request.Paths)).Files;
        var files=sources.Select(file=>new LocalSendFile(file.Id,LocalSendProtocol.FileName(Path.GetFileName(file.Path)),file.Bytes)).ToArray();
        if(files.Select(file=>file.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=files.Length)
            throw new FormatException(I18n.Diagnostic("Duplicate KDE Connect file names.", "bc2afb9266be"));
        string profile=Storage.Root;
        string revision=BroadcastRevision(new{Profile=profile,Session=session.Id,connected.RemoteId,connected.Fingerprint,Files=sources,Text=text,Url=url});
        return new(new(revision,session.Id,connected.RemoteName??connected.Peer!,connected.Fingerprint,files,files.Sum(file=>file.Bytes),
            text!=null,url),sources,text,url,profile);
    }
    public KdeConnectShareReview PreviewKdeShare(KdeConnectShareRequest request)
    {
        var session=KdeSession(request.Session);lock(gate)return ReviewKdeShare(session,request).View;
    }
    public async Task<bool> SendKde(KdeConnectShareRequest request,CancellationToken token)
    {
        var session=KdeSession(request.Session);KdeShareDraft draft;
        lock(gate)
        {
            draft=ReviewKdeShare(session,request);
            if(!request.Confirm || request.Revision!=draft.View.Revision)throw new FormatException(I18n.Diagnostic("Confirm KDE Connect file or text sharing.", "3f5c8cc22f8e"));
        }
        var opened=new List<KdeConnectSession.Outgoing>();
        try
        {
            for(int i=0;i<draft.Sources.Length;i++)
            {
                token.ThrowIfCancellationRequested();var source=draft.Sources[i];var input=LocalShareFiles.Open(source.Path);
                try
                {
                    if(input.Length!=source.Bytes || File.GetLastWriteTimeUtc(input.Name).Ticks!=source.Modified ||
                        LocalShareFiles.SampleSha256(input)!=source.Sample)throw new IOException(I18n.Diagnostic("The verified file has been changed.", "70a064c7a541"));
                    opened.Add(new(draft.View.Files[i],input));
                }
                catch{input.Dispose();throw;}
            }
            TvLibrary.Require(draft.Profile);
            await session.Send(draft.View.Session,draft.View.Fingerprint,opened.ToArray(),draft.Text,draft.Link,token).ConfigureAwait(false);
            return true;
        }
        finally{foreach(var item in opened)item.Input.Dispose();}
    }
    public async Task<bool> StopKde(KdeConnectStop request,CancellationToken token)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm KDE Connect connection end.", "1abf44bf9ef3"));
        await kdeActions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            KdeConnectSession? session;lock(gate){session=kdeSession;if(session?.Id!=request.Id)return false;kdeSession=null;}
            await session!.DisposeAsync().ConfigureAwait(false);lock(gate)kdeLast=session.View();return true;
        }
        finally{kdeActions.Release();}
    }
    private async Task FinishKde()
    {
        await kdeActions.WaitAsync().ConfigureAwait(false);
        try
        {
            KdeConnectSession? session;lock(gate){session=kdeSession;kdeSession=null;}
            if(session!=null)await session.DisposeAsync().ConfigureAwait(false);
        }
        finally{kdeActions.Release();}
    }
}
