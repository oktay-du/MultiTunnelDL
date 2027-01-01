namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    private sealed record SshShareDraft(SshShareReview View,WebDavServerDraft Source);
    private readonly SemaphoreSlim sshShareActions=new(1,1);
    private SshShareServer? sshShareServer;
    private SshShareStatus sshShareLast=new();
    public static bool SshShareRuntimeAvailable()=>SshShareNative.Available();
    private static SshShareDraft ReviewSshShare(State state,SshShareRequest request)
    {
        string? fingerprint=string.IsNullOrWhiteSpace(request.ClientKeyFingerprint)?null:SshFileClient.NormalizeFingerprint(request.ClientKeyFingerprint);
        if(request.RequireKey&&fingerprint==null)throw new FormatException(I18n.Diagnostic("Select the SSH client's SHA-256 fingerprint.", "a0b2a77c21a8"));
        var source=ReviewWebDavServer(state,new(request.Adapter,request.Peer,request.Items,request.Paths,request.Folders,
            request.ReceiveDirectory,request.Port,request.Minutes,request.MaximumBytes,request.AdapterId,Discovery:request.Discovery));
        if(request.PackageUploads&&!source.View.Receive)throw new FormatException(I18n.Diagnostic("Select a receiving folder for folder packs.", "7bdb43f2a695"));
        string revision=BroadcastRevision(new{Source=source.View.Revision,request.AllowScp,request.ManualPublish,Fingerprint=fingerprint,request.RequireKey,request.PackageUploads});
        return new(new(revision,source.View.Adapter,source.View.AdapterId,source.View.Peer,source.View.Entries,source.View.Port,
            source.View.Minutes,source.View.Receive,source.View.MaximumBytes,request.AllowScp,request.ManualPublish,fingerprint,request.RequireKey,
            request.Discovery,request.PackageUploads),source);
    }
    public static SshShareReview SavedSshShareReview(SshShareRequest request)=>ReviewSshShare(Storage.Read(),request).View;
    public SshShareReview PreviewSshShare(SshShareRequest request){lock(gate)return ReviewSshShare(state,request).View;}
    public SshShareStatus SshShareCurrent()
    {TvLibrary.Require();SshShareServer? server;SshShareStatus last;lock(gate){server=sshShareServer;last=sshShareLast;}return server?.View()??last;}
    public PrivateShareReceipt[] SshShareHistory(){TvLibrary.Require();lock(gate)return state.SshShareHistory.OrderByDescending(item=>item.Finished).ToArray();}
    public static PrivateShareReceipt[] SavedSshShareHistory(){TvLibrary.Require();return Storage.Read().SshShareHistory.OrderByDescending(item=>item.Finished).ToArray();}
    public SshShareCredentials SshShareAccess(SshShareAccess request)
    {
        TvLibrary.Require();SshShareServer? server;lock(gate)server=sshShareServer;
        return server?.Access(request)??throw new IOException(I18n.Diagnostic("SSH release is not active.", "3c4e2fe77cb2"));
    }
    public async Task<SshShareStatus> StartSshShare(SshShareRequest request,CancellationToken token)
    {
        if(offlineFixture)throw new IOException(I18n.Diagnostic("SSH Sharing is off in offline mode.", "f570a82a96d6"));
        if(!SshShareRuntimeAvailable())throw new IOException(I18n.Diagnostic("Set up SSH release time first in the device releases.", "9ec34c90ba00"));
        await sshShareActions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            SshShareDraft draft;SshShareServer? previous;
            lock(gate)
            {
                draft=ReviewSshShare(state,request);
                if(!request.Confirm||request.Revision!=draft.View.Revision)throw new FormatException(I18n.Diagnostic("Confirm the exact SSH file sharing.", "bc00bb237c7a"));
                if(sshShareServer?.Active==true)throw new IOException(I18n.Diagnostic("An SSH release is already active.", "7749b7c83c9b"));
                previous=sshShareServer;sshShareServer=null;
            }
            if(previous!=null)await previous.DisposeAsync().ConfigureAwait(false);
            token.ThrowIfCancellationRequested();var source=draft.Source;
            bool Allowed()=>!LocalUsers.Locked&&Storage.Root==source.Profile&&!lifetime.IsCancellationRequested&&
                AllowsNetworkAction("https","offer")&&(source.Directory==null||AllowsNetworkAction("https","fetch"));
            var server=new SshShareServer(draft.View,source.Link,source.Peer,source.Directory,source.Entries,Allowed,
                (staging,file,hash,ct)=>PublishPrivateReceivedFile(source.Profile,source.Directory!,staging,file,hash,true,"sftp","SFTP/SCP release",ct,false),
                receipt=>
                {
                    lock(gate)if(!LocalUsers.Locked&&Storage.Root==source.Profile)
                        _=TrySaveBoundedHistory(state.SshShareHistory,receipt,256,value=>state.SshShareHistory=value);
                },lifetime.Token,(destination,files,ct)=>RegisterReceivedFolder(source.Profile,destination,files,"sftp","SFTP/SCP release",ct));
            try
            {
                lock(gate)
                {
                    TvLibrary.Require(source.Profile);
                    if(!Allowed()||token.IsCancellationRequested)throw new IOException(I18n.Diagnostic("SSH release has been revoked.", "678ed8330140"));
                    sshShareServer=server;
                }
                return server.View();
            }
            catch{await server.DisposeAsync().ConfigureAwait(false);throw;}
        }
        finally{sshShareActions.Release();}
    }
    public bool ApproveSshShare(PrivateShareApproval request)
    {TvLibrary.Require();SshShareServer? server;lock(gate)server=sshShareServer;return server?.Approve(request)??false;}
    public Task<LocalSendFileResult> PublishSshShare(SshSharePublish request,CancellationToken token)
    {
        TvLibrary.Require();SshShareServer? server;lock(gate)server=sshShareServer;
        return server?.Publish(request,token)??throw new IOException(I18n.Diagnostic("SSH release is not active.", "3c4e2fe77cb2"));
    }
    public async Task<bool> StopSshShare(SshShareStop request,CancellationToken token)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("End SSH release confirm.", "3f81e8e1dc68"));
        await sshShareActions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            SshShareServer? server;lock(gate){server=sshShareServer;if(server?.Id!=request.Id)return false;sshShareServer=null;}
            await server!.DisposeAsync().ConfigureAwait(false);lock(gate)sshShareLast=server.View();return true;
        }
        finally{sshShareActions.Release();}
    }
    private async Task FinishSshShare()
    {
        await sshShareActions.WaitAsync().ConfigureAwait(false);
        try
        {
            SshShareServer? server;lock(gate){server=sshShareServer;sshShareServer=null;}
            if(server!=null)await server.DisposeAsync().ConfigureAwait(false);
        }
        finally{sshShareActions.Release();}
    }
}
