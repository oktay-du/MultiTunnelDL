namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    private sealed record SmbShareDraft(SmbShareReview View,WebDavServerDraft Source);
    private readonly SemaphoreSlim smbShareActions=new(1,1);
    private SmbShareServer? smbShareServer;
    private SmbShareStatus smbShareLast=new();
    private static SmbShareDraft ReviewSmbShare(State state,SmbShareRequest request)
    {
        string share=LocalSendProtocol.FileName(request.Share);
        var kerberos=request.Kerberos?.Validate();
        if(share.Length>80||share.EndsWith('$')||request.RequireEncryption&&request.AllowLegacy||kerberos!=null&&request.AllowLegacy)
            throw new FormatException(I18n.Diagnostic("Check SMB share name and encryption setting.", "54c04af33794"));
        var source=ReviewWebDavServer(state,new(request.Adapter,request.Peer,request.Items,request.Paths,request.Folders,
            request.ReceiveDirectory,request.Port,request.Minutes,request.MaximumBytes,request.AdapterId,Discovery:request.Discovery));
        if(request.PackageUploads&&!source.View.Receive)throw new FormatException(I18n.Diagnostic("Select a receiving folder for folder packs.", "7bdb43f2a695"));
        var routes=new List<SmbChannelRoute>();
        var listeners=new HashSet<(string,int)>{(source.View.Adapter,source.View.Port)};
        if((request.ChannelRoutes?.Length??0)>3)throw new FormatException(I18n.Diagnostic("Select a maximum of three additional SMB connection paths.", "2bdbeea74567"));
        foreach(var route in request.ChannelRoutes??[])
        {
            if(route.Port is <1 or >65535)throw new FormatException(I18n.Diagnostic("Specify a fixed TCP port for further SMB connection paths.", "8d1ccc738116"));
            var link=LocalLink.Select(route.Adapter,route.AdapterId);
            var peer=link.Peer(route.Peer);
            if(!listeners.Add((link.View.Address,route.Port)))throw new FormatException(I18n.Diagnostic("An SMB reception path was selected twice.", "925bd17ec7e2"));
            routes.Add(new(link.View.Address,peer.ToString(),route.Port,link.View.Id));
        }
        bool multichannel=request.Multichannel||routes.Count>0;
        string revision=BroadcastRevision(new{Source=source.View.Revision,Share=share,request.RequireEncryption,request.AllowLegacy,Multichannel=multichannel,Routes=routes,
            Kerberos=kerberos,request.PackageUploads});
        return new(new(revision,source.View.Adapter,source.View.AdapterId,source.View.Peer,source.View.Entries,source.View.Port,
            source.View.Minutes,source.View.Receive,source.View.MaximumBytes,share,request.RequireEncryption,request.AllowLegacy,request.Discovery,
            multichannel,routes.ToArray(),kerberos,request.PackageUploads),source);
    }
    public static SmbShareReview SavedSmbShareReview(SmbShareRequest request)=>ReviewSmbShare(Storage.Read(),request).View;
    public SmbShareReview PreviewSmbShare(SmbShareRequest request){lock(gate)return ReviewSmbShare(state,request).View;}
    public SmbShareStatus SmbShareCurrent()
    {TvLibrary.Require();SmbShareServer? server;SmbShareStatus last;lock(gate){server=smbShareServer;last=smbShareLast;}return server?.View()??last;}
    public PrivateShareReceipt[] SmbShareHistory(){TvLibrary.Require();lock(gate)return state.SmbShareHistory.OrderByDescending(item=>item.Finished).ToArray();}
    public static PrivateShareReceipt[] SavedSmbShareHistory(){TvLibrary.Require();return Storage.Read().SmbShareHistory.OrderByDescending(item=>item.Finished).ToArray();}
    public SmbShareCredentials SmbShareAccess(SmbShareAccess request)
    {
        TvLibrary.Require();SmbShareServer? server;lock(gate)server=smbShareServer;
        return server?.Access(request)??throw new IOException(I18n.Diagnostic("SMB release is not active.", "70d1da1ff2d5"));
    }
    public async Task<SmbShareStatus> StartSmbShare(SmbShareRequest request,CancellationToken token)
    {
        if(offlineFixture)throw new IOException(I18n.Diagnostic("SMB sharing is turned off in offline mode.", "0a0801473be4"));
        await smbShareActions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            SmbShareDraft draft;SmbShareServer? previous;
            lock(gate)
            {
                draft=ReviewSmbShare(state,request);
                if(!request.Confirm||request.Revision!=draft.View.Revision)throw new FormatException(I18n.Diagnostic("Confirm the exact SMB release.", "a333a4b64eb8"));
                if(smbShareServer?.Active==true)throw new IOException(I18n.Diagnostic("An SMB release is already active.", "3abba2694629"));
                previous=smbShareServer;smbShareServer=null;
            }
            if(previous!=null)await previous.DisposeAsync().ConfigureAwait(false);
            token.ThrowIfCancellationRequested();var source=draft.Source;
            bool Allowed()=>!LocalUsers.Locked&&Storage.Root==source.Profile&&!lifetime.IsCancellationRequested&&
                AllowsNetworkAction("https","offer")&&(source.Directory==null||AllowsNetworkAction("https","fetch"));
            var server=new SmbShareServer(draft.View,source.Link,source.Peer,source.Directory,source.Entries,Allowed,
                (staging,file,hash,ct)=>PublishPrivateReceivedFile(source.Profile,source.Directory!,staging,file,hash,true,"smb","SMB release",ct,false),
                receipt=>
                {
                    lock(gate)if(!LocalUsers.Locked&&Storage.Root==source.Profile)
                        _=TrySaveBoundedHistory(state.SmbShareHistory,receipt,256,value=>state.SmbShareHistory=value);
                },lifetime.Token,(destination,files,ct)=>RegisterReceivedFolder(source.Profile,destination,files,"smb","SMB release",ct));
            try
            {
                lock(gate)
                {
                    TvLibrary.Require(source.Profile);
                    if(!Allowed()||token.IsCancellationRequested)throw new IOException(I18n.Diagnostic("SMB release has been revoked.", "894abd4a659c"));
                    smbShareServer=server;
                }
                return server.View();
            }
            catch{await server.DisposeAsync().ConfigureAwait(false);throw;}
        }
        finally{smbShareActions.Release();}
    }
    public bool ApproveSmbShare(PrivateShareApproval request)
    {TvLibrary.Require();SmbShareServer? server;lock(gate)server=smbShareServer;return server?.Approve(request)??false;}
    public async Task<bool> StopSmbShare(SmbShareStop request,CancellationToken token)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("End SMB release confirm.", "522163758147"));
        await smbShareActions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            SmbShareServer? server;lock(gate){server=smbShareServer;if(server?.Id!=request.Id)return false;smbShareServer=null;}
            await server!.DisposeAsync().ConfigureAwait(false);lock(gate)smbShareLast=server.View();return true;
        }
        finally{smbShareActions.Release();}
    }
    private async Task FinishSmbShare()
    {
        await smbShareActions.WaitAsync().ConfigureAwait(false);
        try
        {
            SmbShareServer? server;lock(gate){server=smbShareServer;smbShareServer=null;}
            if(server!=null)await server.DisposeAsync().ConfigureAwait(false);
        }
        finally{smbShareActions.Release();}
    }
}
