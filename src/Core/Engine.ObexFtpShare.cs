using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    private readonly SemaphoreSlim obexFtpShareActions=new(1,1);
    private ObexFtpShareServer? obexFtpShare;
    private ObexFtpShareStatus obexFtpShareLast=new();

    private static ObexFtpShareReview ReviewObexFtpShare(State state,ObexFtpShareRequest request)
    {
        TvLibrary.Require();
        if(!NetworkPermits(state.Settings,"https","offer")||
            request.AllowUpload&&!NetworkPermits(state.Settings,"https","fetch"))
            throw new IOException(I18n.Diagnostic("Bluetooth file sharing is locked in the network functions.", "b626c5356c9f"));
        if(request.Minutes is <1 or >120||request.MaximumBytes is <1 or >uint.MaxValue||
            request.Password?.Length>512||request.Password?.Any(char.IsControl)==true)
            throw new FormatException(I18n.Diagnostic("Check duration, file limit and password.", "c6580e1cc927"));
        string peer=WindowsRfcomm.Format(WindowsRfcomm.Address(request.Peer));
        string folder=LocalShareFiles.ValidateLocalOutputDirectory(request.Folder);
        if(!Directory.Exists(folder))throw new IOException(I18n.Diagnostic("The release folder is not available.", "14eeeb4c11c7"));
        string password=request.Password??"";
        string revision=BroadcastRevision(new{Profile=Storage.Root,Peer=peer,Folder=folder,request.Authenticated,
            request.Minutes,request.MaximumBytes,request.AllowUpload,request.AllowManage,
            PasswordHash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(password)))});
        return new(revision,peer,folder,request.Authenticated,request.Minutes,request.MaximumBytes,
            request.AllowUpload,request.AllowManage,password.Length>0);
    }
    public static ObexFtpShareReview SavedObexFtpShareReview(ObexFtpShareRequest request)=>ReviewObexFtpShare(Storage.Read(),request);
    public ObexFtpShareReview PreviewObexFtpShare(ObexFtpShareRequest request)
    {lock(gate)return ReviewObexFtpShare(state,request);}
    public ObexFtpShareStatus ObexFtpShareCurrent()
    {
        TvLibrary.Require();ObexFtpShareServer? server;ObexFtpShareStatus last;
        lock(gate){server=obexFtpShare;last=obexFtpShareLast;}
        return server?.View()??last;
    }
    public async Task<ObexFtpShareStatus> StartObexFtpShare(ObexFtpShareRequest request,CancellationToken token)
    {
        if(offlineFixture)throw new IOException(I18n.Diagnostic("Bluetooth OBEX is turned off in offline mode.", "def9eafe428f"));
        await obexFtpShareActions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ObexFtpShareReview review;ObexFtpShareServer? old;string root=Storage.Root;
            lock(gate)
            {
                review=ReviewObexFtpShare(state,request);
                if(!request.Confirm||request.Revision!=review.Revision)
                    throw new FormatException(I18n.Diagnostic("Confirm the exact Bluetooth folder release.", "3ff49aa241a7"));
                if(obexFtpShare?.Active==true)throw new IOException(I18n.Diagnostic("A Bluetooth folder release is already running.", "28138a7def20"));
                old=obexFtpShare;obexFtpShare=null;
            }
            if(old!=null)await old.DisposeAsync().ConfigureAwait(false);
            bool Allowed()=>!LocalUsers.Locked&&Storage.Root==root&&!lifetime.IsCancellationRequested&&
                AllowsNetworkAction("https","offer")&&(!review.AllowUpload||AllowsNetworkAction("https","fetch"));
            using var opening=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
            opening.Token.ThrowIfCancellationRequested();
            if(!Allowed())throw new IOException(I18n.Diagnostic("Bluetooth folder sharing has been revoked.", "432958f2ffd6"));
            var listener=await WindowsRfcomm.Listen(WindowsRfcomm.Address(review.Peer),RfcommProtocol.ObexFtp,review.Authenticated,opening.Token).ConfigureAwait(false);
            ObexFtpShareServer server;
            try
            {
                server=new ObexFtpShareServer(review,request.Password??"",listener,Allowed,
                    (directory,staging,file,hash,ct)=>PublishPrivateReceivedFile(root,directory,staging,file,hash,null,
                        "obex-ftp","Bluetooth OBEX FTP",ct,false),
                    (directory,files,ct)=>RegisterReceivedFolder(root,directory,files,"obex-ftp","Bluetooth OBEX FTP",ct),lifetime.Token);
            }
            catch{await listener.DisposeAsync().ConfigureAwait(false);throw;}
            try
            {
                lock(gate)
                {
                    if(!Allowed()||token.IsCancellationRequested||ReviewObexFtpShare(state,request).Revision!=review.Revision)
                        throw new IOException(I18n.Diagnostic("Bluetooth folder sharing has been revoked.", "432958f2ffd6"));
                    obexFtpShare=server;
                }
                return server.View();
            }
            catch{await server.DisposeAsync().ConfigureAwait(false);throw;}
        }
        finally{obexFtpShareActions.Release();}
    }
    public bool ApproveObexFtpShare(ObexFtpShareApproval request)
    {TvLibrary.Require();ObexFtpShareServer? server;lock(gate)server=obexFtpShare;return server?.Approve(request)??false;}
    public async Task<bool> StopObexFtpShare(ObexFtpShareStop request,CancellationToken token)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm Bluetooth folder release stop.", "29ea034a1356"));
        await obexFtpShareActions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ObexFtpShareServer? server;
            lock(gate){server=obexFtpShare;if(server?.Id!=request.Id)return false;obexFtpShare=null;}
            await server!.DisposeAsync().ConfigureAwait(false);
            lock(gate)obexFtpShareLast=server.View();
            return true;
        }
        finally{obexFtpShareActions.Release();}
    }
    private async Task FinishObexFtpShare()
    {
        await obexFtpShareActions.WaitAsync().ConfigureAwait(false);
        try
        {
            ObexFtpShareServer? server;lock(gate){server=obexFtpShare;obexFtpShare=null;}
            if(server!=null)await server.DisposeAsync().ConfigureAwait(false);
        }
        finally{obexFtpShareActions.Release();}
    }
}
