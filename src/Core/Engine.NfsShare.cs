namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    private sealed record NfsShareDraft(NfsShareReview View,WebDavServerDraft Source);
    private readonly SemaphoreSlim nfsShareActions=new(1,1);
    private NfsShareServer? nfsShareServer;
    private NfsShareStatus nfsShareLast=new();
    private static NfsShareDraft ReviewNfsShare(State state,NfsShareRequest request)
    {
        string export=NfsClient.Export(request.Export);
        var kerberos=request.Kerberos?.Validate();
        string? clientPin=RpcTls.Fingerprint(request.ClientFingerprint);
        if(request.Tls&&request.Version=="3"||clientPin!=null&&!request.Tls)
            throw new FormatException(I18n.Diagnostic("RPC-over-TLS is intended for direct NFS-4.x releases.", "edd8a4057226"));
        string? serverPin=request.Tls?(state.NfsTlsIdentity??throw new FormatException(I18n.Diagnostic("Create your own NFS-TLS identity first.", "ed8ce18d3591"))).View().Fingerprint:null;
        if(request.Version is not ("3" or "4.0" or "4.1" or "4.2")||request.MapperPort is <0 or >65535||request.MountPort is <0 or >65535||
            request.Version=="3"&&new[]{request.MapperPort,request.MountPort,request.Port}.Where(port=>port!=0).GroupBy(port=>port).Any(group=>group.Count()>1))
            throw new FormatException(I18n.Diagnostic("For rpcbind, MOUNT and NFS select different ports or automatic ports.", "4164b2c2b8e6"));
        var source=ReviewWebDavServer(state,new(request.Adapter,request.Peer,request.Items,request.Paths,request.Folders,
            request.ReceiveDirectory,request.Port,request.Minutes,request.MaximumBytes,request.AdapterId,Discovery:request.Discovery));
        if(request.PackageUploads&&!source.View.Receive)throw new FormatException(I18n.Diagnostic("Select a receiving folder for folder packs.", "7bdb43f2a695"));
        int mapper=request.Version!="3"?0:request.MapperPort,mount=request.Version!="3"?0:request.MountPort;
        string revision=BroadcastRevision(new{Source=source.View.Revision,Export=export,Mapper=mapper,Mount=mount,request.Uid,request.Gid,
            request.Version,request.Tls,ClientFingerprint=clientPin,ServerFingerprint=serverPin,Kerberos=kerberos,request.PackageUploads});
        return new(new(revision,source.View.Adapter,source.View.AdapterId,source.View.Peer,source.View.Entries,source.View.Port,
            source.View.Minutes,source.View.Receive,source.View.MaximumBytes,export,mapper,mount,request.Uid,request.Gid,request.Discovery,request.Version,
            request.Tls,clientPin,serverPin,kerberos,request.PackageUploads),source);
    }
    public static NfsShareReview SavedNfsShareReview(NfsShareRequest request)=>ReviewNfsShare(Storage.Read(),request).View;
    public NfsShareReview PreviewNfsShare(NfsShareRequest request){lock(gate)return ReviewNfsShare(state,request).View;}
    public NfsShareStatus NfsShareCurrent()
    {TvLibrary.Require();NfsShareServer? server;NfsShareStatus last;lock(gate){server=nfsShareServer;last=nfsShareLast;}return server?.View()??last;}
    public PrivateShareReceipt[] NfsShareHistory(){TvLibrary.Require();lock(gate)return state.NfsShareHistory.OrderByDescending(item=>item.Finished).ToArray();}
    public static PrivateShareReceipt[] SavedNfsShareHistory(){TvLibrary.Require();return Storage.Read().NfsShareHistory.OrderByDescending(item=>item.Finished).ToArray();}
    public async Task<NfsShareStatus> StartNfsShare(NfsShareRequest request,CancellationToken token)
    {
        if(offlineFixture)throw new IOException(I18n.Diagnostic("NFS Sharing is off in offline mode.", "d03f2441df27"));
        await nfsShareActions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            NfsShareDraft draft;NfsShareServer? previous;NfsTlsIdentity? identity;
            lock(gate)
            {
                draft=ReviewNfsShare(state,request);
                if(!request.Confirm||request.Revision!=draft.View.Revision)throw new FormatException(I18n.Diagnostic("Confirm the exact NFS release.", "0ba8a79f73e7"));
                if(nfsShareServer?.Active==true)throw new IOException(I18n.Diagnostic("An NFS release is already active.", "f6f85be48804"));
                identity=request.Tls?state.NfsTlsIdentity:null;
                previous=nfsShareServer;nfsShareServer=null;
            }
            if(previous!=null)await previous.DisposeAsync().ConfigureAwait(false);
            token.ThrowIfCancellationRequested();var source=draft.Source;
            bool Allowed()=>!LocalUsers.Locked&&Storage.Root==source.Profile&&!lifetime.IsCancellationRequested&&
                AllowsNetworkAction("https","offer")&&(source.Directory==null||AllowsNetworkAction("https","fetch"));
            var server=new NfsShareServer(draft.View,source.Link,source.Peer,source.Directory,source.Entries,Allowed,
                (staging,file,hash,ct)=>PublishPrivateReceivedFile(source.Profile,source.Directory!,staging,file,hash,true,"nfs","NCCR release",ct,false),
                receipt=>
                {
                    lock(gate)if(!LocalUsers.Locked&&Storage.Root==source.Profile)
                        _=TrySaveBoundedHistory(state.NfsShareHistory,receipt with{Security=draft.View.Tls?
                            (draft.View.ClientFingerprint==null?"tls":"mutual-tls")+(draft.View.Kerberos!=null?"+"+draft.View.Kerberos.Security:""):
                            draft.View.Kerberos?.Security??"auth-sys"},256,value=>state.NfsShareHistory=value);
                },lifetime.Token,identity,(destination,files,ct)=>RegisterReceivedFolder(source.Profile,destination,files,"nfs","NCCR release",ct));
            try
            {
                lock(gate)
                {
                    TvLibrary.Require(source.Profile);
                    if(!Allowed()||token.IsCancellationRequested)throw new IOException(I18n.Diagnostic("The NFS release was revoked.", "41bb2642e9bd"));
                    nfsShareServer=server;
                }
                return server.View();
            }
            catch{await server.DisposeAsync().ConfigureAwait(false);throw;}
        }
        finally{nfsShareActions.Release();}
    }
    public bool ApproveNfsShare(PrivateShareApproval request)
    {TvLibrary.Require();NfsShareServer? server;lock(gate)server=nfsShareServer;return server?.Approve(request)??false;}
    public Task<LocalSendFileResult> PublishNfsShare(NfsSharePublish request,CancellationToken token)
    {
        TvLibrary.Require();NfsShareServer? server;lock(gate)server=nfsShareServer;
        return server?.Publish(request,token)??throw new IOException(I18n.Diagnostic("NFS release is not active.", "a4b73d585395"));
    }
    public async Task<bool> StopNfsShare(NfsShareStop request,CancellationToken token)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("End NFS release confirm.", "0abe2dec7be6"));
        await nfsShareActions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            NfsShareServer? server;lock(gate){server=nfsShareServer;if(server?.Id!=request.Id)return false;nfsShareServer=null;}
            await server!.DisposeAsync().ConfigureAwait(false);lock(gate)nfsShareLast=server.View();return true;
        }
        finally{nfsShareActions.Release();}
    }
    private async Task FinishNfsShare()
    {
        await nfsShareActions.WaitAsync().ConfigureAwait(false);
        try
        {
            NfsShareServer? server;lock(gate){server=nfsShareServer;nfsShareServer=null;}
            if(server!=null)await server.DisposeAsync().ConfigureAwait(false);
        }
        finally{nfsShareActions.Release();}
    }
}
