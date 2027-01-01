namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    private sealed record FtpShareDraft(FtpShareReview View,WebDavServerDraft Source);
    private readonly SemaphoreSlim ftpShareActions=new(1,1);
    private FtpShareServer? ftpShareServer;
    private FtpShareStatus ftpShareLast=new();
    private static FtpShareDraft ReviewFtpShare(State state,FtpShareRequest request)
    {
        string mode=request.Mode.ToLowerInvariant();
        if(mode is not ("explicit" or "implicit" or "plain"))throw new FormatException(I18n.Diagnostic("Select Explicit FTPS, Implicit FTPS or FTP.", "6e1a022293e6"));
        if(!NetworkPermits(state.Settings,"ftp","offer") || request.ReceiveDirectory!=null&&!NetworkPermits(state.Settings,"ftp","fetch"))
            throw new IOException(I18n.Diagnostic("FTP releases are blocked in the network functions.", "accca4f0295e"));
        var source=ReviewWebDavServer(state,new(request.Adapter,request.Peer,request.Items,request.Paths,request.Folders,
            request.ReceiveDirectory,request.Port,request.Minutes,request.MaximumBytes,request.AdapterId,Discovery:request.Discovery));
        if(request.PackageUploads&&!source.View.Receive)throw new FormatException(I18n.Diagnostic("Select a receiving folder for folder packs.", "7bdb43f2a695"));
        bool atomic=request.AllowAtomicUploads&&source.Directory!=null;
        string revision=BroadcastRevision(new{Source=source.View.Revision,Mode=mode,request.AllowActive,Atomic=atomic,request.PackageUploads});
        return new(new(revision,source.View.Adapter,source.View.AdapterId,source.View.Peer,source.View.Entries,source.View.Port,
            source.View.Minutes,source.View.Receive,source.View.MaximumBytes,mode,request.Discovery,request.AllowActive,atomic,request.PackageUploads),source);
    }
    public static FtpShareReview SavedFtpShareReview(FtpShareRequest request)=>ReviewFtpShare(Storage.Read(),request).View;
    public FtpShareReview PreviewFtpShare(FtpShareRequest request){lock(gate)return ReviewFtpShare(state,request).View;}
    public FtpShareStatus FtpShareCurrent()
    {TvLibrary.Require();FtpShareServer? server;FtpShareStatus last;lock(gate){server=ftpShareServer;last=ftpShareLast;}return server?.View()??last;}
    public FtpShareReceipt[] FtpShareHistory(){TvLibrary.Require();lock(gate)return state.FtpShareHistory.OrderByDescending(item=>item.Finished).ToArray();}
    public static FtpShareReceipt[] SavedFtpShareHistory(){TvLibrary.Require();return Storage.Read().FtpShareHistory.OrderByDescending(item=>item.Finished).ToArray();}
    public FtpShareCredentials FtpShareCredentials(FtpShareAccess request)
    {
        TvLibrary.Require();FtpShareServer? server;lock(gate)server=ftpShareServer;
        return server?.Access(request)??throw new IOException(I18n.Diagnostic("FTP release is not active.", "e4c8b506fa6a"));
    }
    public async Task<FtpShareStatus> StartFtpShare(FtpShareRequest request,CancellationToken token)
    {
        if(offlineFixture)throw new IOException(I18n.Diagnostic("FTP Sharing is off in offline mode.", "7104d4506dd6"));
        await ftpShareActions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            FtpShareDraft draft;FtpShareServer? previous;
            lock(gate)
            {
                draft=ReviewFtpShare(state,request);
                if(!request.Confirm||request.Revision!=draft.View.Revision)throw new FormatException(I18n.Diagnostic("Confirm the exact FTP release.", "3a05f03c347d"));
                if(ftpShareServer?.Active==true)throw new IOException(I18n.Diagnostic("An FTP release is already active.", "9e52288f2f0e"));
                previous=ftpShareServer;ftpShareServer=null;
            }
            if(previous!=null)await previous.DisposeAsync().ConfigureAwait(false);
            token.ThrowIfCancellationRequested();var source=draft.Source;
            string protocol=draft.View.Mode=="plain"?"FTP":"FTPS";
            bool Allowed()=>!LocalUsers.Locked&&Storage.Root==source.Profile&&!lifetime.IsCancellationRequested&&
                AllowsNetworkAction("https","offer")&&AllowsNetworkAction("ftp","offer")&&
                (source.Directory==null||AllowsNetworkAction("https","fetch")&&AllowsNetworkAction("ftp","fetch"));
            var server=new FtpShareServer(draft.View,source.Link,source.Peer,source.Directory,source.Entries,Allowed,
                (staging,file,hash,ct)=>PublishPrivateReceivedFile(source.Profile,source.Directory!,staging,file,hash,null,"ftp",protocol+"- Release",ct,false),
                receipt=>
                {
                    lock(gate)if(!LocalUsers.Locked&&Storage.Root==source.Profile)
                        _=TrySaveBoundedHistory(state.FtpShareHistory,receipt,256,value=>state.FtpShareHistory=value);
                },lifetime.Token,(destination,files,ct)=>RegisterReceivedFolder(source.Profile,destination,files,"ftp",protocol+"- Release",ct));
            try
            {
                lock(gate)
                {
                    TvLibrary.Require(source.Profile);
                    if(!Allowed()||token.IsCancellationRequested)throw new IOException(I18n.Diagnostic("FTP clearance has been revoked.", "34584fb2823f"));
                    ftpShareServer=server;
                }
                return server.View();
            }
            catch{await server.DisposeAsync().ConfigureAwait(false);throw;}
        }
        finally{ftpShareActions.Release();}
    }
    public bool ApproveFtpShare(FtpShareApproval request)
    {TvLibrary.Require();FtpShareServer? server;lock(gate)server=ftpShareServer;return server?.Approve(request)??false;}
    public async Task<bool> StopFtpShare(FtpShareStop request,CancellationToken token)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("End FTP release confirm.", "14dbe9e5363c"));
        await ftpShareActions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            FtpShareServer? server;lock(gate){server=ftpShareServer;if(server?.Id!=request.Id)return false;ftpShareServer=null;}
            await server!.DisposeAsync().ConfigureAwait(false);lock(gate)ftpShareLast=server.View();return true;
        }
        finally{ftpShareActions.Release();}
    }
    private async Task FinishFtpShare()
    {
        await ftpShareActions.WaitAsync().ConfigureAwait(false);
        try
        {
            FtpShareServer? server;lock(gate){server=ftpShareServer;ftpShareServer=null;}
            if(server!=null)await server.DisposeAsync().ConfigureAwait(false);
        }
        finally{ftpShareActions.Release();}
    }
}
