namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    private sealed record WebRtcDraft(WebRtcReview View,LocalLink Link,System.Net.IPAddress Peer,string? Directory,string Profile);
    private sealed record WebRtcSendDraft(WebRtcSendReview View,WindowsShareSelection[] Files,string Profile);
    private readonly SemaphoreSlim webRtcActions=new(1,1);
    private WebRtcSession? webRtcSession;
    private WebRtcStatus webRtcLast=new();
    public static bool WebRtcRuntimeAvailable()=>WebRtcApi.Available();
    private static WebRtcDraft ReviewWebRtc(State state,WebRtcRequest request)
    {
        TvLibrary.Require();
        if(!NetworkPermits(state.Settings,"https","offer")||
            request.Directory!=null&&!NetworkPermits(state.Settings,"https","fetch"))throw new IOException(I18n.Diagnostic("Private device releases are blocked.", "fe3bcccf4330"));
        if(request.Minutes is <1 or >120||request.MaximumBytes is <1 or >1099511627776L)throw new FormatException(I18n.Diagnostic("Check WebRTC duration and file size limit.", "b85070e749dd"));
        var link=LocalLink.Select(request.Adapter,request.AdapterId);var peer=link.Peer(request.Peer);
        string profile=Storage.Root;
        string? directory=string.IsNullOrWhiteSpace(request.Directory)?null:LocalShareFiles.ValidateLocalOutputDirectory(request.Directory);
        if(directory!=null&&!Directory.Exists(directory))throw new IOException(I18n.Diagnostic("WebRTC reception folder is not available.", "5402f06c903d"));
        string revision=BroadcastRevision(new{Profile=profile,Link=link.View,Peer=peer.ToString(),Directory=directory,request.Offer,request.Minutes,request.MaximumBytes});
        return new(new(revision,link.View.Address,link.View.Id,peer.ToString(),request.Offer,directory!=null,request.Minutes,request.MaximumBytes),
            link,peer,directory,profile);
    }
    public static WebRtcReview SavedWebRtcReview(WebRtcRequest request)=>ReviewWebRtc(Storage.Read(),request).View;
    public WebRtcReview PreviewWebRtc(WebRtcRequest request){lock(gate)return ReviewWebRtc(state,request).View;}
    public WebRtcStatus WebRtcCurrent(){TvLibrary.Require();lock(gate)return webRtcSession?.View()??webRtcLast;}
    public WebRtcReceipt[] WebRtcHistory(){TvLibrary.Require();lock(gate)return state.WebRtcHistory.OrderByDescending(item=>item.Finished).ToArray();}
    public static WebRtcReceipt[] SavedWebRtcHistory(){TvLibrary.Require();return Storage.Read().WebRtcHistory.OrderByDescending(item=>item.Finished).ToArray();}
    public async Task<WebRtcStatus> StartWebRtc(WebRtcRequest request,CancellationToken token)
    {
        if(offlineFixture)throw new IOException(I18n.Diagnostic("WebRTC is off in offline mode.", "140e5cd9358a"));
        if(!WebRtcRuntimeAvailable())throw new IOException(I18n.Diagnostic("Set up WebRTC runtime first in the device shares.", "5359cdf9e5fd"));
        await webRtcActions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            WebRtcDraft draft;WebRtcSession? previous;
            lock(gate)
            {
                draft=ReviewWebRtc(state,request);
                if(!request.Confirm||request.Revision!=draft.View.Revision)throw new FormatException(I18n.Diagnostic("confirm WebRTC device connection.", "3643acabd1ec"));
                if(webRtcSession?.Active==true)throw new IOException(I18n.Diagnostic("A private WebRTC connection is already active.", "39584d6db90b"));
                previous=webRtcSession;webRtcSession=null;
            }
            if(previous!=null)await previous.DisposeAsync().ConfigureAwait(false);
            bool Allowed()=>!LocalUsers.Locked&&Storage.Root==draft.Profile&&!lifetime.IsCancellationRequested&&
                AllowsNetworkAction("https","offer")&&(draft.Directory==null||AllowsNetworkAction("https","fetch"));
            if(!Allowed()||token.IsCancellationRequested)throw new OperationCanceledException(token);
            var session=new WebRtcSession(draft.View,draft.Link,draft.Peer,draft.Directory,Allowed,
                (staging,file,hash,ct)=>PublishPrivateReceivedFile(draft.Profile,draft.Directory!,staging,file,hash,true,"webrtc","WebRTC",ct),
                receipt=>
                {
                    lock(gate)if(!LocalUsers.Locked&&Storage.Root==draft.Profile)
                        _=TrySaveBoundedHistory(state.WebRtcHistory,receipt,256,value=>state.WebRtcHistory=value);
                },lifetime.Token);
            try
            {
                await session.Prepare(token).ConfigureAwait(false);
                lock(gate)
                {
                    TvLibrary.Require(draft.Profile);if(!Allowed()||token.IsCancellationRequested)throw new OperationCanceledException(token);
                    webRtcSession=session;
                }
                return session.View();
            }
            catch{await session.DisposeAsync().ConfigureAwait(false);throw;}
        }
        finally{webRtcActions.Release();}
    }
    private WebRtcSession ActiveWebRtc(string id)
    {
        TvLibrary.Require();lock(gate)return webRtcSession!=null&&webRtcSession.Id==id&&webRtcSession.Active?
            webRtcSession:throw new IOException(I18n.Diagnostic("WebRTC connection is not available.", "da9e99a778eb"));
    }
    public WebRtcDescription WebRtcDescription(WebRtcAccess request)=>ActiveWebRtc(request.Id).Description(request);
    public Task<WebRtcStatus> WebRtcRemote(WebRtcRemoteRequest request,CancellationToken token)=>ActiveWebRtc(request.Id).Remote(request,token);
    public bool ApproveWebRtc(WebRtcApproval request)=>ActiveWebRtc(request.Id).Approve(request);
    private WebRtcSendDraft ReviewWebRtcSend(WebRtcSendRequest request)
    {
        TvLibrary.Require();_=ActiveWebRtc(request.Id);
        var selection=ReviewWindowsShare(state,new(request.Items,request.Paths)).Files;
        if(selection.Length is <1 or >32)throw new FormatException(I18n.Diagnostic("Select up to 32 files for WebRTC shipping.", "16988062a52c"));
        var files=selection.Select(file=>new LocalSendFile(file.Id,LocalSendProtocol.FileName(Path.GetFileName(file.Path)),file.Bytes)).ToArray();
        if(files.Select(file=>file.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=files.Length)
            throw new FormatException(I18n.Diagnostic("Duplicate WebRTC file names.", "3fc408c95def"));
        string profile=Storage.Root;
        string revision=BroadcastRevision(new{Profile=profile,request.Id,Files=selection});
        return new(new(revision,request.Id,files,files.Sum(file=>file.Bytes)),selection,profile);
    }
    public WebRtcSendReview PreviewWebRtcSend(WebRtcSendRequest request){lock(gate)return ReviewWebRtcSend(request).View;}
    public WebRtcStatus SendWebRtc(WebRtcSendRequest request)
    {
        if(offlineFixture)throw new IOException(I18n.Diagnostic("WebRTC is off in offline mode.", "140e5cd9358a"));
        WebRtcSendDraft draft;WebRtcSession session;
        lock(gate)
        {
            draft=ReviewWebRtcSend(request);
            if(!request.Confirm||request.Revision!=draft.View.Revision)throw new FormatException(I18n.Diagnostic("The exact WebRTC files confirm.", "a59c0f6af1f2"));
            session=ActiveWebRtc(request.Id);
            session.StartSend(async token=>
            {
                foreach(var selected in draft.Files)
                {
                    token.ThrowIfCancellationRequested();TvLibrary.Require(draft.Profile);
                    using var input=LocalShareFiles.Open(selected.Path);
                    if(input.Length!=selected.Bytes||File.GetLastWriteTimeUtc(input.Name).Ticks!=selected.Modified||LocalShareFiles.SampleSha256(input)!=selected.Sample)
                        throw new IOException(I18n.Diagnostic("The confirmed WebRTC file has been changed.", "1869f854b75a"));
                    await session.SendFile(LocalSendProtocol.FileName(Path.GetFileName(selected.Path)),input,token).ConfigureAwait(false);
                }
            });
        }
        return session.View();
    }
    public async Task<bool> StopWebRtc(WebRtcStop request,CancellationToken token)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("confirm WebRTC connection end.", "0f111aeaacb2"));
        await webRtcActions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            WebRtcSession? session;lock(gate){session=webRtcSession;if(session?.Id!=request.Id)return false;webRtcSession=null;}
            await session!.DisposeAsync().ConfigureAwait(false);lock(gate)webRtcLast=session.View();return true;
        }
        finally{webRtcActions.Release();}
    }
    private async Task FinishWebRtc()
    {
        await webRtcActions.WaitAsync().ConfigureAwait(false);
        try
        {
            WebRtcSession? session;lock(gate){session=webRtcSession;webRtcSession=null;}
            if(session!=null)await session.DisposeAsync().ConfigureAwait(false);
        }
        finally{webRtcActions.Release();}
    }
}
