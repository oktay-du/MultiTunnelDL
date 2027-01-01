using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record FtpShareRequest(string Adapter,string Peer,string[]? Items=null,string[]? Paths=null,string[]? Folders=null,
    string? ReceiveDirectory=null,int Port=0,int Minutes=15,long MaximumBytes=1073741824,string Mode="explicit",
    string? AdapterId=null,string? Revision=null,bool Confirm=false,bool Discovery=false,bool AllowActive=false,bool AllowAtomicUploads=true,bool PackageUploads=false);
public sealed record FtpShareReview(string Revision,string Adapter,string AdapterId,string Peer,WebDavEntry[] Entries,int Port,int Minutes,
    bool Receive,long MaximumBytes,string Mode,bool Discovery=false,bool AllowActive=false,bool AllowAtomicUploads=true,bool PackageUploads=false);
public sealed record FtpShareStatus(string? Id=null,string State="idle",string? Address=null,string? Peer=null,string? Fingerprint=null,
    DateTimeOffset? Until=null,int Files=0,int Uploads=0,long SentBytes=0,long ReceivedBytes=0,int Connected=0,
    FtpShareOffer? Offer=null,string? Issue=null,string? Discovery=null,string? DataMode=null,bool AllowActive=false,int PendingPublications=0,
    PrivateSharePackage[]? Packages=null,bool PackageUploads=false);
public sealed record FtpShareOffer(string Id,string Revision,string File,long? Bytes,long MaximumBytes,DateTimeOffset Deadline,StagedFolderFile[]? FolderFiles=null);
public sealed record FtpShareCredentials(string Address,string User,string Password,string? Fingerprint,string Mode)
{
    public override string ToString()=>"FTP-Freigabezugang";
}
public sealed record FtpShareAccess(string Id,bool Confirm=false);
public sealed record FtpShareApproval(string Id,string Offer,string Revision,bool Accept,bool Confirm=false);
public sealed record FtpShareStop(string Id,bool Confirm=false);
public sealed record FtpShareReceipt(string Id,string Direction,string Peer,DateTimeOffset Started,DateTimeOffset Finished,string State,
    LocalSendFileResult? File,string Mode,string? Issue=null,string? DataMode=null,LocalSendFileResult[]? Files=null,
    string? TreeTarget=null,string? Staging=null);

internal sealed partial class FtpShareServer:IAsyncDisposable
{
    private sealed class Pending(FtpShareOffer offer)
    {
        internal readonly FtpShareOffer Offer=offer;
        internal readonly TaskCompletionSource<bool> Decision=new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    private sealed class Control(Stream stream)
    {
        internal Stream Stream=stream;
        internal bool Encrypted,LoggedIn,UserAccepted,Pbsz,ProtectedData,Binary=true;
        internal string Folder="";
        internal long Offset;
        internal long? Allocation;
        internal PrivateTcpPeerListener? Passive;
        internal IPEndPoint? Active;
        internal DateTimeOffset DataUntil;
        internal bool EpsvOnly;
        internal bool HasData=>Passive!=null||Active!=null;
        internal string? StageTarget;
        internal StagedUpload? Staged;
        internal bool RenameReady;
        internal PackageUpload? PackageFile;
        internal string? PackageRename;
    }
    private sealed record StagedUpload(string Id,string VirtualPath,string Target,string File,long Bytes,string Hash,DateTimeOffset Started,
        DateTimeOffset Expires,string? DataMode);
    private readonly object gate=new();
    private readonly LocalLink link;
    private readonly IPAddress peer;
    private readonly string? directory;
    private readonly long maximum;
    private readonly string mode;
    private readonly bool allowActive;
    private readonly bool allowAtomic;
    private readonly Dictionary<string,WebDavLocalEntry> entries;
    private readonly PrivateShareStore? packageStore;
    private readonly int initialFiles;
    private readonly FtpShareCredentials credentials;
    private readonly byte[] passwordHash;
    private readonly X509Certificate2? certificate;
    private readonly Func<bool> allowed;
    private readonly Func<string,LocalSendIncomingFile,string,CancellationToken,LocalSendFileResult> publish;
    private readonly Action<FtpShareReceipt> history;
    private readonly PrivateTcpPeerListener listener;
    private readonly CancellationTokenSource stop;
    private readonly SemaphoreSlim workers=new(3,3),uploads=new(1,1);
    private readonly HashSet<Task> sessions=[];
    private readonly Task serve,guard,discovery;
    private Pending? pending;
    private FtpShareStatus status;
    private int disposed;
    internal string Id{get;}=Guid.NewGuid().ToString("N");
    internal bool Active=>Volatile.Read(ref disposed)==0&&!stop.IsCancellationRequested&&!serve.IsCompleted;
    internal FtpShareServer(FtpShareReview review,LocalLink link,IPAddress peer,string? directory,WebDavLocalEntry[] files,
        Func<bool> allowed,Func<string,LocalSendIncomingFile,string,CancellationToken,LocalSendFileResult> publish,
        Action<FtpShareReceipt> history,CancellationToken owner,Func<string,List<LocalSendFileResult>,CancellationToken,bool>? registerFolder=null)
    {
        OfflineTestGuard.RequireLive("Private FTP-Dateifreigabe");
        this.link=link;this.peer=peer;this.directory=directory;maximum=review.MaximumBytes;mode=review.Mode;allowActive=review.AllowActive;
        allowAtomic=review.AllowAtomicUploads&&directory!=null;
        this.allowed=allowed;this.publish=publish;this.history=history;entries=files.ToDictionary(item=>item.Name,StringComparer.OrdinalIgnoreCase);
        stop=CancellationTokenSource.CreateLinkedTokenSource(owner);stop.CancelAfter(TimeSpan.FromMinutes(review.Minutes));
        certificate=mode=="plain"?null:LocalSendProtocol.Certificate(link.Address);
        try{listener=new(link,peer,review.Port);}catch{certificate?.Dispose();stop.Dispose();throw;}
        string scheme=mode switch{"implicit"=>"ftpsi","explicit"=>"ftps",_=>"ftp"};
        string url=new UriBuilder(scheme,link.Address.ToString(),listener.Port,"/").Uri.AbsoluteUri;
        string password=Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));
        credentials=new(url,"mtdl",password,certificate==null?null:LocalSendProtocol.Fingerprint(certificate),mode);
        passwordHash=SHA256.HashData(Encoding.UTF8.GetBytes(password));
        initialFiles=files.Count(item=>!item.Directory);
        status=new(Id,"active",url,peer.ToString(),credentials.Fingerprint,DateTimeOffset.UtcNow.AddMinutes(review.Minutes),
            initialFiles,AllowActive:allowActive,PackageUploads:review.PackageUploads);
        if(review.PackageUploads&&directory!=null&&registerFolder!=null)
            packageStore=new(files,directory,review.MaximumBytes,peer.ToString(),Allowed,publish,
                receipt=>history(new(receipt.Id,receipt.Direction,receipt.Peer,receipt.Started,receipt.Finished,receipt.State,receipt.File,mode,
                    receipt.Issue,Files:receipt.Files,TreeTarget:receipt.TreeTarget,Staging:receipt.Staging)),
                count=>Update(old=>old with{ReceivedBytes=old.ReceivedBytes+count}),nested:true,registerFolder:registerFolder);
        serve=Task.Run(Serve);guard=Task.Run(Guard);
        discovery=review.Discovery?PrivateFileAdvertisement.Start(link,peer,mode=="implicit"?"_ftps":"_ftp",Id,listener.Port,
            ["path=/","tls="+mode],()=>Allowed()&&link.Available(),value=>Update(old=>old with{Discovery=value}),stop.Token):Task.CompletedTask;
    }
    internal FtpShareStatus View()
    {
        var packageOffer=packageStore?.Offer;var packages=packageStore?.Packages();int packageCount=(packageStore?.Files??initialFiles)-initialFiles;
        lock(gate)return status with{Files=entries.Values.Count(item=>!item.Directory)+packageCount,Packages=packages,
            Offer=packageOffer!=null?new(packageOffer.Id,packageOffer.Revision,packageOffer.File,packageOffer.Bytes,maximum,packageOffer.Deadline,packageOffer.FolderFiles):status.Offer};
    }
    private void Update(Func<FtpShareStatus,FtpShareStatus> change){lock(gate)status=change(status);}
    private bool Allowed()=>!stop.IsCancellationRequested&&allowed();
    internal FtpShareCredentials Access(FtpShareAccess request)
    {
        if(request.Id!=Id||!request.Confirm||!Active||!Allowed())throw new FormatException(I18n.Diagnostic("Confirm access to the active FTP release.", "4813dee49c55"));
        return credentials;
    }
    internal bool Approve(FtpShareApproval request)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm FTP file offer.", "4bb6d6908a4e"));
        if(request.Id==Id&&packageStore?.Approve(new(request.Id,request.Offer,request.Revision,request.Accept,true))==true)return true;
        lock(gate)return request.Id==Id&&pending!=null&&pending.Offer.Id==request.Offer&&pending.Offer.Revision==request.Revision&&
            pending.Offer.Deadline>DateTimeOffset.UtcNow&&pending.Decision.TrySetResult(request.Accept);
    }
    private async Task Guard()
    {
        try{while(Allowed()&&link.Available())await Task.Delay(750,stop.Token).ConfigureAwait(false);}
        catch(OperationCanceledException){}
        finally{await stop.CancelAsync().ConfigureAwait(false);}
    }
    private async Task Serve()
    {
        try
        {
            while(Allowed())
            {
                await workers.WaitAsync(stop.Token).ConfigureAwait(false);
                Stream stream;
                try{stream=await listener.Accept(stop.Token).ConfigureAwait(false);}
                catch{workers.Release();throw;}
                var task=Task.Run(()=>Handle(stream));
                lock(gate)sessions.Add(task);
                _=task.ContinueWith(done=>{_=done.Exception;lock(gate)sessions.Remove(done);workers.Release();},
                    CancellationToken.None,TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
            }
        }
        catch(OperationCanceledException){}
        catch(Exception error)when(error is IOException or System.Net.Sockets.SocketException or ObjectDisposedException)
        {if(Allowed())Update(old=>old with{Issue="FTP release was interrupted."});}
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);await listener.DisposeAsync().ConfigureAwait(false);
            Task[] active;lock(gate)active=sessions.ToArray();await Task.WhenAll(active).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            Update(old=>old with{State="closed",Offer=null});
        }
    }
    private async Task<SslStream> Tls(Stream stream,CancellationToken token)
    {
        if(certificate==null)throw new IOException(I18n.Diagnostic("FTP-TLS is not set up.", "2995837df304"));
        var tls=new SslStream(stream,true);
        try
        {
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);deadline.CancelAfter(TimeSpan.FromSeconds(15));
            await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificate=certificate,EnabledSslProtocols=SslProtocols.Tls12|SslProtocols.Tls13,
                CertificateRevocationCheckMode=X509RevocationMode.NoCheck
            },deadline.Token).ConfigureAwait(false);return tls;
        }
        catch{await tls.DisposeAsync().ConfigureAwait(false);throw;}
    }
    private static bool Password(byte[] hash,string value)
    {
        byte[] bytes=Encoding.UTF8.GetBytes(value);
        try{return CryptographicOperations.FixedTimeEquals(SHA256.HashData(bytes),hash);}
        finally{CryptographicOperations.ZeroMemory(bytes);}
    }
    private static ValueTask Reply(Control control,int code,string message,CancellationToken token)=>FtpShareProtocol.Reply(control.Stream,code,message,token);
    private async Task Handle(Stream transport)
    {
        using(transport)
        {
            var control=new Control(transport);int failures=0;bool connected=false;
            try
            {
                if(mode=="implicit"){control.Stream=await Tls(transport,stop.Token).ConfigureAwait(false);control.Encrypted=true;}
                await Reply(control,220,"MultiTunnelDL file share ready",stop.Token).ConfigureAwait(false);
                Update(old=>old with{Connected=old.Connected+1});connected=true;
                while(Allowed())
                {
                    using var idle=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);idle.CancelAfter(TimeSpan.FromMinutes(2));
                    var (command,argument)=await FtpShareProtocol.Read(control.Stream,idle.Token).ConfigureAwait(false);
                    if(control.Staged is {} expired&&expired.Expires<DateTimeOffset.UtcNow)ClearStaged(control,"expired");
                    if(command=="QUIT"){await Reply(control,221,"Goodbye",stop.Token).ConfigureAwait(false);break;}
                    if(command=="NOOP"){await Reply(control,200,"OK",stop.Token).ConfigureAwait(false);continue;}
                    if(command=="FEAT"){await FtpShareProtocol.Features(control.Stream,certificate!=null,stop.Token,allowActive&&!control.EpsvOnly).ConfigureAwait(false);continue;}
                    if(command=="SYST"){await Reply(control,215,"UNIX Type: L8",stop.Token).ConfigureAwait(false);continue;}
                    if(command=="AUTH"&&argument.Equals("TLS",StringComparison.OrdinalIgnoreCase)&&mode=="explicit"&&!control.Encrypted&&!control.LoggedIn)
                    {
                        await Reply(control,234,"Start TLS",stop.Token).ConfigureAwait(false);
                        control.Stream=await Tls(transport,stop.Token).ConfigureAwait(false);control.Encrypted=true;control.UserAccepted=false;continue;
                    }
                    if(command=="USER")
                    {
                        await ClearData(control).ConfigureAwait(false);
                        ClearStaged(control,"relogin");
                        control.LoggedIn=false;control.UserAccepted=false;
                        if(mode!="plain"&&!control.Encrypted){await Reply(control,534,"TLS required",stop.Token).ConfigureAwait(false);continue;}
                        control.UserAccepted=argument==credentials.User;await Reply(control,331,"Password required",stop.Token).ConfigureAwait(false);continue;
                    }
                    if(command=="PASS")
                    {
                        control.LoggedIn=control.UserAccepted&&(mode=="plain"||control.Encrypted)&&Password(passwordHash,argument);
                        if(!control.LoggedIn)await ClearData(control).ConfigureAwait(false);
                        if(!control.LoggedIn && ++failures>=4){await Reply(control,421,"Authentication failed",stop.Token).ConfigureAwait(false);break;}
                        await Reply(control,control.LoggedIn?230:530,control.LoggedIn?"Logged in":"Authentication failed",stop.Token).ConfigureAwait(false);continue;
                    }
                    if(command=="PBSZ")
                    {
                        control.Pbsz=control.Encrypted&&argument=="0";
                        if(!control.Pbsz){control.ProtectedData=false;await ClearData(control).ConfigureAwait(false);}
                        await Reply(control,control.Pbsz?200:503,control.Pbsz?"PBSZ=0":"TLS required",stop.Token).ConfigureAwait(false);continue;
                    }
                    if(command=="PROT")
                    {
                        control.ProtectedData=control.Encrypted&&control.Pbsz&&argument.Equals("P",StringComparison.OrdinalIgnoreCase);
                        if(!control.ProtectedData)await ClearData(control).ConfigureAwait(false);
                        await Reply(control,control.ProtectedData?200:536,control.ProtectedData?"Protected data channel":"Private TLS data channel required",stop.Token).ConfigureAwait(false);
                        continue;
                    }
                    if(!control.LoggedIn){await Reply(control,530,"Login required",stop.Token).ConfigureAwait(false);continue;}
                    try{await Command(control,command,argument,stop.Token).ConfigureAwait(false);}
                    catch(FormatException){await Reply(control,501,"Invalid resource path or argument",stop.Token).ConfigureAwait(false);}
                }
            }
            catch(OperationCanceledException){}
            catch(Exception error)when(error is IOException or SocketException or FormatException or AuthenticationException or ObjectDisposedException or DecoderFallbackException)
            {if(Allowed())Update(old=>old with{Issue="An FTP session was terminated."});}
            finally
            {
                await ClearData(control).ConfigureAwait(false);
                ClearStaged(control,"connection-closed");
                ClearPackageUpload(control);
                if(control.Stream!=transport)await control.Stream.DisposeAsync().ConfigureAwait(false);
                if(connected)Update(old=>old with{Connected=Math.Max(0,old.Connected-1)});
            }
        }
    }
    private WebDavLocalEntry? Entry(string name)
    {
        WebDavLocalEntry? entry;lock(gate)entry=entries.GetValueOrDefault(name);
        return entry??packageStore?.Entry(name);
    }
    private WebDavLocalEntry? MetadataEntry(Control control,string name)
    {
        var stage=control.Staged;
        if(stage!=null&&stage.VirtualPath==name&&stage.Expires>DateTimeOffset.UtcNow)
            return new(name,null,false,stage.Bytes,File.GetLastWriteTimeUtc(stage.File).Ticks,null,"");
        if(control.PackageFile is {} package&&package.Upload.Name==name&&package.Expires>DateTimeOffset.UtcNow)
            return package.Upload.Entry;
        return Entry(name);
    }
    private async Task Command(Control control,string command,string argument,CancellationToken token)
    {
        if(command is not ("RNFR" or "RNTO")){control.RenameReady=false;control.PackageRename=null;}
        switch(command)
        {
            case "OPTS":
                if(argument.StartsWith("MTDL STAGE ",StringComparison.OrdinalIgnoreCase))
                {await ReviewStagedTarget(control,argument[11..],token).ConfigureAwait(false);return;}
                await Reply(control,argument.Equals("UTF8 ON",StringComparison.OrdinalIgnoreCase)?200:501,"UTF8",token).ConfigureAwait(false);return;
            case "TYPE":
                if(argument is "I" or "A"){control.Binary=argument=="I";await Reply(control,200,"Type set",token).ConfigureAwait(false);}
                else await Reply(control,504,"Type not supported",token).ConfigureAwait(false);return;
            case "MODE":case "STRU":
                await Reply(control,command=="MODE"&&argument=="S"||command=="STRU"&&argument=="F"?200:504,"Stream file mode",token).ConfigureAwait(false);return;
            case "PWD":
                await Reply(control,257,"\""+FtpShareProtocol.Display(control.Folder)+"\"",token).ConfigureAwait(false);return;
            case "CWD":case "CDUP":
                string folder=FtpShareProtocol.PathName(control.Folder,command=="CDUP"?"..":argument);
                if(Entry(folder) is {Directory:true} selected){control.Folder=selected.Name;await Reply(control,250,"Directory changed",token).ConfigureAwait(false);}
                else await Reply(control,550,"Directory unavailable",token).ConfigureAwait(false);return;
            case "EPSV":case "PASV":
                await Passive(control,command,argument,token).ConfigureAwait(false);return;
            case "PORT":case "EPRT":
                await ActiveData(control,command,argument,token).ConfigureAwait(false);return;
            case "REST":
                if(long.TryParse(argument,NumberStyles.None,CultureInfo.InvariantCulture,out long offset)&&offset>=0)
                {control.Offset=offset;await Reply(control,350,"Restart position accepted",token).ConfigureAwait(false);}
                else await Reply(control,501,"Invalid restart position",token).ConfigureAwait(false);return;
            case "ALLO":
                if(long.TryParse(argument,NumberStyles.None,CultureInfo.InvariantCulture,out long size)&&size>=0&&size<=maximum)
                {control.Allocation=size;await Reply(control,200,"Allocation noted",token).ConfigureAwait(false);}
                else await Reply(control,552,"Allocation exceeds limit",token).ConfigureAwait(false);return;
            case "SIZE":case "MDTM":case "MLST":
                var entry=MetadataEntry(control,FtpShareProtocol.PathName(control.Folder,argument));
                if(entry==null){await Reply(control,550,"Resource unavailable",token).ConfigureAwait(false);return;}
                if(command=="MLST")
                {
                    await control.Stream.WriteAsync(Encoding.UTF8.GetBytes("250-Listing\r\n "+FtpShareProtocol.Machine(entry,true)+"\r\n250 End\r\n"),token)
                        .ConfigureAwait(false);return;
                }
                if(entry.Directory || command=="MDTM"&&entry.Modified<=0){await Reply(control,550,"File unavailable",token).ConfigureAwait(false);return;}
                await Reply(control,213,command=="SIZE"?entry.Bytes.ToString(CultureInfo.InvariantCulture):
                    new DateTime(entry.Modified,DateTimeKind.Utc).ToString("yyyyMMddHHmmss",CultureInfo.InvariantCulture),token).ConfigureAwait(false);return;
            case "LIST":case "NLST":case "MLSD":
                await List(control,command,argument,token).ConfigureAwait(false);return;
            case "RETR":await Retrieve(control,argument,token).ConfigureAwait(false);return;
            case "STOR":await Store(control,argument,token).ConfigureAwait(false);return;
            case "MKD":case "RMD":case "DELE":
                await PackageOperation(control,command,argument,token).ConfigureAwait(false);return;
            case "RNFR":
                control.PackageRename=null;
                string source=FtpShareProtocol.PathName(control.Folder,argument);
                if(packageStore?.PackageDirectory(source)==true)
                {control.PackageRename=source;control.RenameReady=true;await Reply(control,350,"Confirm the prepared folder destination",token).ConfigureAwait(false);return;}
                if(control.PackageFile is {} packageFile&&packageFile.Upload.Name==source&&packageFile.Expires>DateTimeOffset.UtcNow)
                {control.RenameReady=true;await Reply(control,350,"Confirm the prepared package file",token).ConfigureAwait(false);return;}
                control.RenameReady=control.Staged is {} pendingStage&&pendingStage.VirtualPath==FtpShareProtocol.PathName(control.Folder,argument);
                await Reply(control,control.RenameReady?350:550,control.RenameReady?"Confirm the prepared target":"No staged upload for this name",token).ConfigureAwait(false);return;
            case "RNTO":
                if(control.PackageRename!=null||control.PackageFile!=null&&control.RenameReady)
                {await PublishPackageRename(control,argument,token).ConfigureAwait(false);return;}
                await PublishStaged(control,argument,token).ConfigureAwait(false);return;
            case "ABOR":
                await ClearData(control).ConfigureAwait(false);
                ClearStaged(control,"aborted");
                ClearPackageUpload(control);
                await Reply(control,226,"Transfer closed",token).ConfigureAwait(false);return;
            default:
                await Reply(control,502,"Command unavailable",token).ConfigureAwait(false);return;
        }
    }
    private async Task ReviewStagedTarget(Control control,string encoded,CancellationToken token)
    {
        control.StageTarget=null;
        if(!allowAtomic&&packageStore==null){await Reply(control,502,"Staged uploads are disabled",token).ConfigureAwait(false);return;}
        if(control.Staged!=null||control.PackageFile!=null){await Reply(control,450,"Publish or abort the previous staged upload",token).ConfigureAwait(false);return;}
        string target;
        try
        {
            if(encoded.Length>2800)throw new FormatException();
            string path=new UTF8Encoding(false,true).GetString(Convert.FromBase64String(encoded));
            if(!path.StartsWith('/'))throw new FormatException();
            target=FtpShareProtocol.PathName("",path);
            string parent=WebDavProtocol.Parent(target);string? package=StagedFolderPublisher.PackageRoot(target);
            bool packageTarget=packageStore!=null&&package!=null&&package!=target&&packageStore.PackageDirectory(package)&&
                packageStore.VirtualFolder(parent)&&Entry(target)==null;
            if(TemporaryName(target.Split('/')[^1])||package!=null&&!packageTarget||
                !packageTarget&&(!allowAtomic||!parent.Equals("incoming",StringComparison.OrdinalIgnoreCase)))
                throw new FormatException();
            if(!packageTarget)
            {
                string local=Path.Combine(directory!,target.Split('/')[^1]);
                if(File.Exists(local)||Directory.Exists(local))throw new FormatException();
            }
        }
        catch(Exception error)when(error is FormatException or DecoderFallbackException)
        {await Reply(control,550,"Invalid or existing upload destination",token).ConfigureAwait(false);return;}
        control.StageTarget=target;
        await Reply(control,200,"Staged destination accepted",token).ConfigureAwait(false);
    }
    private static bool TemporaryName(string name)=>name.Length==43&&name.StartsWith(".mtdl-",StringComparison.Ordinal)&&
        name.EndsWith(".part",StringComparison.Ordinal)&&name.AsSpan(6,32).ToString().All(char.IsAsciiHexDigit);
    private void ClearStaged(Control control,string reason)
    {
        control.StageTarget=null;control.RenameReady=false;
        var stage=control.Staged;control.Staged=null;if(stage==null)return;
        try{File.Delete(stage.File);}catch(IOException){}catch(UnauthorizedAccessException){}
        Update(old=>old with{PendingPublications=Math.Max(0,old.PendingPublications-1)});
        history(new(stage.Id,"receive",peer.ToString(),stage.Started,DateTimeOffset.UtcNow,"unpublished",
            new(stage.Id,stage.Target.Split('/')[^1],stage.Bytes,stage.Bytes,"unpublished",stage.Hash),mode,reason,stage.DataMode));
    }
    private async Task PublishStaged(Control control,string argument,CancellationToken token)
    {
        var stage=control.Staged;bool ready=control.RenameReady;control.RenameReady=false;
        if(!ready||stage==null||stage.Expires<DateTimeOffset.UtcNow||stage.Target!=FtpShareProtocol.PathName(control.Folder,argument))
        {await Reply(control,550,"The confirmed staged destination is required",token).ConfigureAwait(false);return;}
        string fileName=stage.Target.Split('/')[^1],target=Path.Combine(directory!,fileName);
        try
        {
            if(!Allowed()||!link.Available()||File.Exists(target)||Directory.Exists(target))throw new IOException("FTP target has been changed.");
            using(var input=LocalShareFiles.Open(stage.File))
            {
                if(input.Length!=stage.Bytes||!string.Equals(Convert.ToHexStringLower(await SHA256.HashDataAsync(input,token).ConfigureAwait(false)),
                    stage.Hash,StringComparison.Ordinal))throw new IOException(I18n.Diagnostic("FTP clip file has been changed.", "71b3d1bffcbe"));
            }
            var result=PublishIncoming(stage.Id,stage.File,fileName,stage.Bytes,stage.Hash,token);
            control.Staged=null;control.StageTarget=null;
            Update(old=>old with{PendingPublications=Math.Max(0,old.PendingPublications-1)});
            history(new(stage.Id,"receive",peer.ToString(),stage.Started,DateTimeOffset.UtcNow,result.State,result,mode,DataMode:stage.DataMode));
        }
        catch(Exception error)when(error is IOException or UnauthorizedAccessException or FormatException)
        {await Reply(control,550,"The staged file could not be published",token).ConfigureAwait(false);return;}
        await Reply(control,250,"Upload published",token).ConfigureAwait(false);
    }
    private LocalSendFileResult PublishIncoming(string id,string staging,string fileName,long bytes,string hash,CancellationToken token)
    {
        var result=publish(staging,new(id,fileName,bytes,LocalSendProtocol.FileType(fileName),null),hash,token);
        try
        {
            string saved=Path.Combine(directory!,result.Name);
            using var savedFile=LocalShareFiles.Open(saved);
            string actual="incoming/"+LocalSendProtocol.FileName(result.Name);
            var entry=new WebDavLocalEntry(actual,saved,false,savedFile.Length,File.GetLastWriteTimeUtc(saved).Ticks,
                LocalShareFiles.SampleSha256(savedFile),"W/\""+hash+"\"");
            lock(gate)entries[actual]=entry;
        }
        catch(Exception error)when(error is IOException or UnauthorizedAccessException or FormatException)
        {Update(old=>old with{Issue="Received file has been saved, but cannot be offered again yet."});}
        Update(old=>old with{Uploads=old.Uploads+1});
        return result;
    }
    private static async Task ClearData(Control control)
    {
        var passive=control.Passive;control.Passive=null;control.Active=null;control.DataUntil=default;
        if(passive!=null)await passive.DisposeAsync().ConfigureAwait(false);
    }
    private async Task ActiveData(Control control,string command,string argument,CancellationToken token)
    {
        await ClearData(control).ConfigureAwait(false);
        if(!allowActive||control.EpsvOnly){await Reply(control,502,"Active data mode is disabled",token).ConfigureAwait(false);return;}
        if(mode!="plain"&&!control.ProtectedData){await Reply(control,536,"PROT P required",token).ConfigureAwait(false);return;}
        try{control.Active=FtpShareProtocol.ActiveEndpoint(command,argument,link,peer);}
        catch(FormatException){await Reply(control,501,"Data endpoint must match the control peer and a port above 1023",token).ConfigureAwait(false);return;}
        control.DataUntil=DateTimeOffset.UtcNow.AddSeconds(65);
        await Reply(control,200,"Active data endpoint accepted",token).ConfigureAwait(false);
    }
    private async Task Passive(Control control,string command,string argument,CancellationToken token)
    {
        await ClearData(control).ConfigureAwait(false);
        if(mode!="plain"&&!control.ProtectedData){await Reply(control,536,"PROT P required",token).ConfigureAwait(false);return;}
        if(command=="EPSV"&&argument.Equals("ALL",StringComparison.OrdinalIgnoreCase))
        {control.EpsvOnly=true;await Reply(control,200,"EPSV accepted",token).ConfigureAwait(false);return;}
        if(control.EpsvOnly&&command=="PASV"){await Reply(control,501,"EPSV only",token).ConfigureAwait(false);return;}
        if(command=="PASV"&&link.IsIpv6){await Reply(control,522,"Use EPSV for IPv6",token).ConfigureAwait(false);return;}
        if(command=="EPSV"&&argument!=""&&argument!=(link.IsIpv6?"2":"1"))
        {await Reply(control,522,"Network protocol not supported ("+(link.IsIpv6?"2":"1")+")",token).ConfigureAwait(false);return;}
        if(command=="PASV"&&argument!=""){await Reply(control,501,"PASV takes no argument",token).ConfigureAwait(false);return;}
        control.Passive=new(link,peer,0);control.DataUntil=DateTimeOffset.UtcNow.AddSeconds(65);
        int port=control.Passive.Port;
        if(command=="EPSV")await Reply(control,229,"Entering Extended Passive Mode (|||"+port+"|)",token).ConfigureAwait(false);
        else await Reply(control,227,"Entering Passive Mode ("+string.Join(",",link.Address.GetAddressBytes())+","+port/256+","+port%256+")",token).ConfigureAwait(false);
    }
    private async Task<bool> Transfer(Control control,Func<Stream,CancellationToken,Task> operation,CancellationToken token,
        Func<CancellationToken,Task>? commit=null)
    {
        var passive=control.Passive;var active=control.Active;control.Passive=null;control.Active=null;
        if(passive==null&&active==null){await Reply(control,425,"Choose a permitted data mode first",token).ConfigureAwait(false);return false;}
        await using(passive)
        {
            if(control.DataUntil<DateTimeOffset.UtcNow || mode!="plain"&&!control.ProtectedData||!Allowed()||!link.Available())
            {await Reply(control,425,"Data endpoint expired",token).ConfigureAwait(false);return false;}
            Update(old=>old with{DataMode=active!=null?"active":"passive"});
            await Reply(control,150,"Opening data connection",token).ConfigureAwait(false);
            try
            {
                using var setup=CancellationTokenSource.CreateLinkedTokenSource(token);setup.CancelAfter(TimeSpan.FromSeconds(15));
                await using(var network=passive!=null?await passive.Accept(setup.Token).ConfigureAwait(false):
                    await link.Connect(active!.Address,active.Port,setup.Token).ConfigureAwait(false))
                {
                    if(mode!="plain")
                    {
                        await using var tls=await Tls(network,setup.Token).ConfigureAwait(false);
                        await operation(tls,token).ConfigureAwait(false);await tls.FlushAsync(token).ConfigureAwait(false);
                        using var shutdown=CancellationTokenSource.CreateLinkedTokenSource(token);shutdown.CancelAfter(TimeSpan.FromSeconds(5));
                        await tls.ShutdownAsync().WaitAsync(shutdown.Token).ConfigureAwait(false);
                    }
                    else{await operation(network,token).ConfigureAwait(false);await network.FlushAsync(token).ConfigureAwait(false);}
                }
                if(commit!=null)
                {
                    if(!Allowed()||!link.Available())throw new IOException(I18n.Diagnostic("FTP release has been terminated.", "8f6a0cb5fb15"));
                    await commit(token).ConfigureAwait(false);
                }
            }
            catch(Exception error)when(error is IOException or SocketException or AuthenticationException or OperationCanceledException or UnauthorizedAccessException)
            {
                if(!token.IsCancellationRequested)await Reply(control,426,"Data transfer failed",token).ConfigureAwait(false);return false;
            }
            await Reply(control,226,"Transfer complete",token).ConfigureAwait(false);return true;
        }
    }
    private async Task List(Control control,string command,string argument,CancellationToken token)
    {
        if(command=="LIST"&&argument.StartsWith('-'))argument=argument.Contains(' ')?argument[(argument.IndexOf(' ')+1)..]:"";
        string name=FtpShareProtocol.PathName(control.Folder,argument);var target=Entry(name);
        if(target==null){await Reply(control,550,"Resource unavailable",token).ConfigureAwait(false);return;}
        WebDavLocalEntry[] rows;
        lock(gate)rows=target.Directory?entries.Values.Where(item=>item.Name.Length>0&&WebDavProtocol.Parent(item.Name).Equals(target.Name,StringComparison.OrdinalIgnoreCase)).ToArray():[target];
        if(target.Directory&&packageStore!=null)rows=rows.Concat(packageStore.Children(target.Name)).DistinctBy(item=>item.Name,StringComparer.OrdinalIgnoreCase).ToArray();
        var text=new StringBuilder();
        foreach(var row in rows)
            text.Append(command=="MLSD"?FtpShareProtocol.Machine(row):command=="NLST"?row.Name.Split('/')[^1]:FtpShareProtocol.LongList(row)).Append("\r\n");
        byte[] bytes=Encoding.UTF8.GetBytes(text.ToString());
        await Transfer(control,async(stream,ct)=>await stream.WriteAsync(bytes,ct).ConfigureAwait(false),token).ConfigureAwait(false);
    }
    private async Task Retrieve(Control control,string argument,CancellationToken token)
    {
        long offset=control.Offset;control.Offset=0;
        var entry=Entry(FtpShareProtocol.PathName(control.Folder,argument));
        if(entry==null||entry.Directory||entry.File==null||offset>entry.Bytes)
        {await Reply(control,550,"File unavailable",token).ConfigureAwait(false);return;}
        if(!control.Binary){await Reply(control,504,"TYPE I required for files",token).ConfigureAwait(false);return;}
        string id=Guid.NewGuid().ToString("N"),outcome="failed";DateTimeOffset started=DateTimeOffset.UtcNow;long sent=0;
        string? dataMode=control.Active!=null?"active":control.Passive!=null?"passive":null;
        try
        {
            using var input=LocalShareFiles.Open(entry.File,true);
            if(input.Length!=entry.Bytes||File.GetLastWriteTimeUtc(input.Name).Ticks!=entry.Modified||LocalShareFiles.SampleSha256(input)!=entry.Sample)
            {await Reply(control,550,"File changed",token).ConfigureAwait(false);return;}
            input.Position=offset;
            bool success=await Transfer(control,async(stream,ct)=>
            {
                byte[] buffer=new byte[65536];
                while(sent<entry.Bytes-offset)
                {
                    if(!Allowed())throw new OperationCanceledException(ct);
                    using var idle=CancellationTokenSource.CreateLinkedTokenSource(ct);idle.CancelAfter(TimeSpan.FromSeconds(30));
                    int count=await input.ReadAsync(buffer.AsMemory(0,(int)Math.Min(buffer.Length,entry.Bytes-offset-sent)),idle.Token).ConfigureAwait(false);
                    if(count==0)throw new EndOfStreamException(I18n.Diagnostic("FTP file has been changed.", "283979940ad0"));
                    await stream.WriteAsync(buffer.AsMemory(0,count),idle.Token).ConfigureAwait(false);
                    sent+=count;Update(old=>old with{SentBytes=old.SentBytes+count});
                }
            },token).ConfigureAwait(false);
            outcome=success?(offset==0?"sent-unconfirmed":"range-sent"):"failed";
        }
        finally{history(new(id,"send",peer.ToString(),started,DateTimeOffset.UtcNow,outcome,new(id,entry.Name,entry.Bytes,sent,outcome),mode,DataMode:dataMode));}
    }
    private async Task Store(Control control,string argument,CancellationToken token)
    {
        long? declared=control.Allocation;control.Allocation=null;long offset=control.Offset;control.Offset=0;
        string name=FtpShareProtocol.PathName(control.Folder,argument);
        if(StagedFolderPublisher.PackageRoot(name)!=null)
        {await StorePackage(control,name,declared,offset,token).ConfigureAwait(false);return;}
        if(directory==null||!WebDavProtocol.Parent(name).Equals("incoming",StringComparison.OrdinalIgnoreCase)||offset!=0||!control.Binary)
        {await Reply(control,550,"Upload not allowed here",token).ConfigureAwait(false);return;}
        if(control.Staged!=null||control.PackageFile!=null){await Reply(control,450,"Publish or abort the previous staged upload",token).ConfigureAwait(false);return;}
        string? stagedTarget=control.StageTarget;control.StageTarget=null;
        if(stagedTarget!=null&&StagedFolderPublisher.PackageRoot(stagedTarget)!=null)
        {await Reply(control,550,"The prepared destination belongs to a folder package",token).ConfigureAwait(false);return;}
        bool atomic=stagedTarget!=null;
        if(atomic&&!TemporaryName(name.Split('/')[^1]))
        {await Reply(control,550,"Staged upload requires a temporary transfer name",token).ConfigureAwait(false);return;}
        if(!control.HasData){await Reply(control,425,"Choose a permitted data mode first",token).ConfigureAwait(false);return;}
        if(!await uploads.WaitAsync(0,token).ConfigureAwait(false)){await Reply(control,450,"Another upload is pending",token).ConfigureAwait(false);return;}
        string id=Guid.NewGuid().ToString("N"),fileName=LocalSendProtocol.FileName((stagedTarget??name).Split('/')[^1]),outcome="rejected";DateTimeOffset started=DateTimeOffset.UtcNow;
        string? staging=null,issue=null;long bytes=0;bool created=false;LocalSendFileResult? result=null;
        string? dataMode=control.Active!=null?"active":control.Passive!=null?"passive":null;
        try
        {
            string target=Path.Combine(directory,fileName);
            if(File.Exists(target)||Directory.Exists(target)){await Reply(control,553,"File already exists",token).ConfigureAwait(false);return;}
            var offer=new FtpShareOffer(id,Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)),fileName,declared,maximum,DateTimeOffset.UtcNow.AddSeconds(35));
            var decision=new Pending(offer);lock(gate){pending=decision;status=status with{Offer=offer};}
            bool yes=false;
            try{yes=await decision.Decision.Task.WaitAsync(TimeSpan.FromSeconds(35),token).ConfigureAwait(false);}catch(TimeoutException){}
            finally{lock(gate){pending=null;status=status with{Offer=null};}}
            if(!yes||!Allowed()){await Reply(control,550,"Upload declined",token).ConfigureAwait(false);return;}
            if(LocalShareFiles.ValidateLocalOutputDirectory(directory)!=directory||!Directory.Exists(directory))
                throw new IOException(I18n.Diagnostic("FTP reception folder is not available.", "e4c4ff886931"));
            long limit=declared??maximum;
            if(new DriveInfo(Path.GetPathRoot(directory)!).AvailableFreeSpace<limit)
            {await Reply(control,452,"Insufficient storage",token).ConfigureAwait(false);return;}
            staging=Path.Combine(directory,".mtdl-ftp-"+id+".part");
            using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            bool success=await Transfer(control,async(stream,ct)=>
            {
                await using(var output=new FileStream(staging,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,FileOptions.Asynchronous))
                {
                    created=true;byte[] buffer=new byte[65536];
                    while(true)
                    {
                        if(!Allowed())throw new OperationCanceledException(ct);
                        using var idle=CancellationTokenSource.CreateLinkedTokenSource(ct);idle.CancelAfter(TimeSpan.FromSeconds(30));
                        int count=await stream.ReadAsync(buffer,idle.Token).ConfigureAwait(false);if(count==0)break;
                        if(count>limit-bytes)throw new IOException(I18n.Diagnostic("FTP file exceeds the reception limit.", "23051598ebf3"));
                        await output.WriteAsync(buffer.AsMemory(0,count),ct).ConfigureAwait(false);digest.AppendData(buffer,0,count);
                        bytes+=count;Update(old=>old with{ReceivedBytes=old.ReceivedBytes+count});
                    }
                    if(declared.HasValue&&bytes!=declared.Value)throw new EndOfStreamException(I18n.Diagnostic("FTP file is incomplete.", "0f4b4f4ad326"));
                    await output.FlushAsync(ct).ConfigureAwait(false);output.Flush(true);
                }
            },token,ct=>
            {
                if(!Allowed()||File.Exists(target)||Directory.Exists(target))throw new IOException("FTP target has been changed.");
                string hash=Convert.ToHexStringLower(digest.GetHashAndReset());
                if(atomic)
                {
                    control.Staged=new(id,name,stagedTarget!,staging,bytes,hash,started,DateTimeOffset.UtcNow.AddMinutes(2),dataMode);
                    staging=null;Update(old=>old with{PendingPublications=old.PendingPublications+1});
                }
                else{result=PublishIncoming(id,staging,fileName,bytes,hash,ct);staging=null;}
                return Task.CompletedTask;
            }).ConfigureAwait(false);
            outcome=result?.State??(control.Staged!=null?"staged":success?"received":"failed");
        }
        catch(IOException error){outcome="failed";issue=TvLibrary.Title(error.Message,160);throw;}
        catch(OperationCanceledException){outcome="cancelled";throw;}
        finally
        {
            if(created&&staging!=null)try{File.Delete(staging);}catch(IOException){}catch(UnauthorizedAccessException){}
            if(control.Staged?.Id!=id)
                history(new(id,"receive",peer.ToString(),started,DateTimeOffset.UtcNow,outcome,result??new(id,fileName,declared??bytes,bytes,outcome),mode,issue,dataMode));
            uploads.Release();
        }
    }
    public async ValueTask DisposeAsync()
    {
        if(Interlocked.Exchange(ref disposed,1)!=0)return;
        await stop.CancelAsync().ConfigureAwait(false);await serve.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await guard.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);await discovery.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        packageStore?.Dispose();certificate?.Dispose();CryptographicOperations.ZeroMemory(passwordHash);stop.Dispose();
    }
}
