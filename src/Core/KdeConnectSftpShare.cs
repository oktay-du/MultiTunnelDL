using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record KdeSftpShareRequest(string Session,string Request,string[]? Items=null,string[]? Paths=null,string[]? Folders=null,
    int Minutes=5,int Port=1764,string? Revision=null,bool Confirm=false);
public sealed record KdeSftpShareReview(string Session,string Request,string Revision,string Peer,string Fingerprint,
    WebDavEntry[] Entries,int Minutes,int Port);
public sealed record KdeSftpShareStatus(string State="idle",string? Request=null,DateTimeOffset? Expires=null,
    int Files=0,long SentBytes=0,int Port=0,string? Issue=null);

internal sealed partial class KdeConnectSession
{
    private readonly SemaphoreSlim sftpShareActions=new(1,1);
    private SshShareServer? sftpShare;
    private string? sftpShareRequest;
    private DateTimeOffset sftpShareDeadline;
    private Task sftpShareCleanup=Task.CompletedTask;

    private void ReceiveSftpShareRequest(KdePacket packet)
    {
        if(!packet.Flag("startBrowsing"))return;
        lock(gate)
        {
            if(!status.Paired||sftpShare?.Active==true||sftpShareRequest!=null&&sftpShareDeadline>DateTimeOffset.UtcNow)return;
            sftpShareRequest=Guid.NewGuid().ToString("N");sftpShareDeadline=DateTimeOffset.UtcNow.AddMinutes(1);
            status=status with{SftpShare=new("requested",sftpShareRequest,sftpShareDeadline)};
        }
    }
    private void RefreshSftpShare()
    {
        SshShareServer? server;
        lock(gate)
        {
            server=sftpShare;
            if(server==null)
            {
                if(sftpShareRequest!=null&&sftpShareDeadline<=DateTimeOffset.UtcNow)ClearSftpShare("expired");
                return;
            }
        }
        var view=server.View();
        lock(gate)
        {
            if(sftpShare!=server)return;
            if(!server.Active){ClearSftpShare("expired");return;}
            status=status with{SftpShare=new("serving",sftpShareRequest,view.Until,view.Files,view.SentBytes,view.Port,view.Issue)};
        }
    }
    private void ClearSftpShare(string state="idle")
    {
        lock(gate)
        {
            var previous=sftpShare;sftpShare=null;sftpShareRequest=null;sftpShareDeadline=default;
            status=status with{SftpShare=new(state)};
            if(previous!=null)
            {
                previous.Revoke();
                var cleanup=sftpShareCleanup;
                sftpShareCleanup=Task.Run(async()=>{
                    await cleanup.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                    await previous.DisposeAsync().ConfigureAwait(false);
                });
            }
        }
    }
    internal (string Adapter,string AdapterId,string Peer,string Fingerprint) SftpShareScope(string id,string request)
    {
        RequireCapability(id,KdeConnectWire.Sftp);
        lock(gate)
        {
            if(!review.ShareSftp||sftpShareRequest!=request||sftpShareDeadline<=DateTimeOffset.UtcNow||sftpShare!=null)
                throw new IOException(I18n.Diagnostic("No current file access request.", "6dcadc52ac01"));
            return (review.Adapter,review.AdapterId,peer.ToString(),SshCertificateFingerprint(remote??throw new IOException(I18n.Diagnostic("Device certificate is missing.", "4716853d57da"))));
        }
    }
    private SshShareNative.Key SftpHostKey(SshShareNative runtime)
    {
        byte[] pfx=Convert.FromBase64String(identity.Certificate);
        try
        {
            using var cert=X509CertificateLoader.LoadPkcs12(pfx,null,X509KeyStorageFlags.EphemeralKeySet|X509KeyStorageFlags.Exportable);
            using var rsa=cert.GetRSAPrivateKey()??throw new IOException(I18n.Diagnostic("Own device key is missing.", "f7b15e36c2c8"));
            byte[] der=rsa.ExportRSAPrivateKey();
            try
            {
                char[] pem=PemEncoding.Write("RSA PRIVATE KEY",der);
                byte[] data=new byte[Encoding.ASCII.GetByteCount(pem)+1];
                Encoding.ASCII.GetBytes(pem,data);Array.Clear(pem);
                try
                {
                    var key=SshShareNative.Key.ImportRsa(runtime,data);
                    if(key.Fingerprint==SshCertificateFingerprint(cert))return key;
                    key.Dispose();throw new IOException(I18n.Diagnostic("SSH host key does not match the KDE Connect identity.", "7ef72ef0c0ad"));
                }
                finally{CryptographicOperations.ZeroMemory(data);}
            }
            finally{CryptographicOperations.ZeroMemory(der);}
        }
        finally{CryptographicOperations.ZeroMemory(pfx);}
    }
    internal async Task<KdeSftpShareStatus> StartSftpShare(KdeSftpShareReview view,WebDavLocalEntry[] entries,CancellationToken token)
    {
        await sftpShareActions.WaitAsync(token).ConfigureAwait(false);
        SshShareServer? server=null;
        try
        {
            var scope=SftpShareScope(view.Session,view.Request);
            if(scope.Fingerprint!=view.Fingerprint)throw new IOException(I18n.Diagnostic("KDE Connect coupling has been changed.", "dc1b41bf2691"));
            bool AllowedHere()
            {
                if(!Allowed())return false;
                lock(gate)return status.Paired&&sftpShareRequest==view.Request;
            }
            var share=new SshShareReview(view.Revision,scope.Adapter,scope.AdapterId,scope.Peer,view.Entries,view.Port,view.Minutes,
                false,review.MaximumBytes,false,true,view.Fingerprint,true,false);
            server=new SshShareServer(share,link,peer,null,entries,AllowedHere,
                (_,_,_,_)=>throw new IOException(I18n.Diagnostic("This release only allows reading.", "b49a07784d6b")),
                _=>{},stop.Token,hostKey:SftpHostKey);
            var credentials=server.Access(new(server.Id,true));
            token.ThrowIfCancellationRequested();
            var current=server.View();
            lock(gate)
            {
                if(!status.Paired||sftpShareRequest!=view.Request||sftpShareDeadline<=DateTimeOffset.UtcNow)
                    throw new IOException(I18n.Diagnostic("File access request has been revoked.", "1868c8e5435a"));
                sftpShare=server;status=status with{SftpShare=new("serving",view.Request,current.Until,
                    current.Files,0,credentials.Port)};
            }
            await Write(KdeConnectWire.Sftp,new{ip=credentials.Address,port=credentials.Port,user=credentials.User,
                path="/",multiPaths=new[]{"/"},pathNames=new[]{"MultiTunnelDL"}},token).ConfigureAwait(false);
            server=null;return View().SftpShare!;
        }
        catch
        {
            if(server!=null)
            {
                bool attached;lock(gate)attached=sftpShare==server;
                if(attached)ClearSftpShare("failed");else await server.DisposeAsync().ConfigureAwait(false);
            }
            throw;
        }
        finally{sftpShareActions.Release();}
    }
    internal async Task<bool> CloseSftpShare(KdeSftpClose request,CancellationToken token)
    {
        RequireSession(request.Session);
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("End device release confirm.", "d4b3e300d96c"));
        await sftpShareActions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            bool pending;
            lock(gate)pending=sftpShare==null&&sftpShareRequest!=null;
            ClearSftpShare();
            if(pending&&View().Paired)await Write(KdeConnectWire.Sftp,new{errorMessage="File access was rejected."},token).ConfigureAwait(false);
            return true;
        }
        finally{sftpShareActions.Release();}
    }
}

public sealed partial class Engine
{
    private (KdeSftpShareReview View,WebDavLocalEntry[] Entries,KdeConnectSession Session) ReviewKdeSftpShare(KdeSftpShareRequest request)
    {
        var session=KdeSession(request.Session);
        var scope=session.SftpShareScope(request.Session,request.Request);
        if(request.Minutes is <1 or >15||!KdeConnectWire.ValidPort(request.Port))
            throw new FormatException(I18n.Diagnostic("Select 1–15 minutes and port 1716–1764.", "96be3515a664"));
        WebDavServerDraft source;
        lock(gate)source=ReviewWebDavServer(state,new(scope.Adapter,scope.Peer,request.Items,request.Paths,request.Folders,
            Port:request.Port,Minutes:request.Minutes,AdapterId:scope.AdapterId));
        string revision=BroadcastRevision(new{Session=request.Session,request.Request,source.View.Revision,scope.Fingerprint});
        return (new(request.Session,request.Request,revision,scope.Peer,scope.Fingerprint,source.View.Entries,request.Minutes,request.Port),
            source.Entries,session);
    }
    public KdeSftpShareReview PreviewKdeSftpShare(KdeSftpShareRequest request)=>ReviewKdeSftpShare(request).View;
    public Task<KdeSftpShareStatus> StartKdeSftpShare(KdeSftpShareRequest request,CancellationToken token)
    {
        var draft=ReviewKdeSftpShare(request);
        if(!request.Confirm||request.Revision!=draft.View.Revision)throw new FormatException(I18n.Diagnostic("Confirm the selected files and folders.", "0486570bf6ef"));
        return draft.Session.StartSftpShare(draft.View,draft.Entries,token);
    }
    public Task<bool> CloseKdeSftpShare(KdeSftpClose request,CancellationToken token)=>KdeSession(request.Session).CloseSftpShare(request,token);
}
