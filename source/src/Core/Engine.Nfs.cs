using System.Net;

namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    private sealed record NfsDraft(NfsFileReview View,NfsProfile Service,LocalLink Link,IPAddress Peer,string? Directory,
        WindowsShareSelection? Source,string Profile);
    private sealed class NfsOperation(string id,CancellationTokenSource stop)
    {
        internal readonly string Id=id;
        internal readonly CancellationTokenSource Stop=stop;
        internal Task? Work;
    }
    private NfsOperation? nfsOperation;
    private NfsFileStatus nfsStatus=new();
    public NfsProfileView[] NfsProfiles(){TvLibrary.Require();lock(gate)return state.NfsProfiles.Select(item=>item.View).ToArray();}
    public static NfsProfileView[] SavedNfsProfiles(){TvLibrary.Require();return Storage.Read().NfsProfiles.Select(item=>item.View).ToArray();}
    public NfsReceipt[] NfsHistory(){TvLibrary.Require();lock(gate)return state.NfsHistory.OrderByDescending(item=>item.Finished).ToArray();}
    public static NfsReceipt[] SavedNfsHistory(){TvLibrary.Require();return Storage.Read().NfsHistory.OrderByDescending(item=>item.Finished).ToArray();}
    public NfsTlsIdentityView? NfsTlsIdentityStatus(){TvLibrary.Require();lock(gate)return state.NfsTlsIdentity?.View();}
    public static NfsTlsIdentityView? SavedNfsTlsIdentityStatus(){TvLibrary.Require();return Storage.Read().NfsTlsIdentity?.View();}
    public NfsTlsIdentityView PrepareNfsTlsIdentity(NfsTlsIdentityRequest request)
    {
        TvLibrary.Require();
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Create your own NFS-TLS identity.", "d59fab7235d7"));
        lock(gate)
        {
            if(state.NfsTlsIdentity==null)
            {
                state.NfsTlsIdentity=NfsTlsIdentity.Create();
                try{Storage.Save(state);}catch{state.NfsTlsIdentity=null;throw;}
            }
            return state.NfsTlsIdentity.View();
        }
    }
    public async Task<NfsProbeResult> ProbeNfs(NfsProbeRequest request,CancellationToken token)
    {
        TvLibrary.Require();
        if(offlineFixture||!request.Confirm||request.Version is not ("3" or "4.0" or "4.1" or "4.2")||request.MapperPort is <1 or >65535||
            request.Version!="3"&&(request.NfsPort is <1 or >65535)||request.Tls&&request.Version=="3"||
            request.MutualTls&&!request.Tls||(request.Groups?.Length??0)>16)
            throw new FormatException(I18n.Diagnostic("Confirm NFS port query for the individual counterpart.", "87372344050b"));
        RequireNetworkAction("https","fetch");string profile=Storage.Root;
        var link=LocalLink.Select(request.Adapter,request.AdapterId);var peer=link.Peer(request.Peer);
        using var owner=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        bool Allowed()=>!LocalUsers.Locked&&Storage.Root==profile&&AllowsNetworkAction("https","fetch")&&link.Available();
        if(request.Version!="3")
        {
            if(request.Tls)
            {
                string? fingerprint=RpcTls.Fingerprint(request.TlsFingerprint);
                NfsTlsIdentity? identity=null;
                if(request.MutualTls)
                {
                    if(fingerprint==null)throw new FormatException(I18n.Diagnostic("Confirm server fingerprint before mutual TLS login.", "4c7bfd4d0d63"));
                    lock(gate)identity=state.NfsTlsIdentity??throw new FormatException(I18n.Diagnostic("Create your own NFS-TLS identity first.", "ed8ce18d3591"));
                }
                using var deadline=CancellationTokenSource.CreateLinkedTokenSource(owner.Token);deadline.CancelAfter(TimeSpan.FromSeconds(15));
                await using var connection=await link.Connect(peer,request.NfsPort,deadline.Token).ConfigureAwait(false);
                await using var tls=await RpcTls.Client(connection,peer,fingerprint,identity,fingerprint==null,deadline.Token).ConfigureAwait(false);
                if(!Allowed()||tls.RemoteCertificate==null)throw new IOException(I18n.Diagnostic("NFS-TLS test has been revoked.", "9294b821a343"));
                string observed=LocalSendProtocol.Fingerprint(tls.RemoteCertificate);
                if(!request.TransportOnly&&request.Version is ("4.1" or "4.2")&&fingerprint!=null)
                {
                    await tls.DisposeAsync().ConfigureAwait(false);
                    await using var mounted=await Nfs4.Mount(link,peer,request.NfsPort,"/",new(request.Uid,request.Gid,request.Groups??[]),
                        Allowed,owner.Token,fingerprint,identity,minor:request.Version=="4.2"?2U:1U).ConfigureAwait(false);
                    return new(0,request.NfsPort,request.Version,observed,true);
                }
                return new(0,request.NfsPort,request.Version,observed);
            }
            if(!request.TransportOnly&&request.Version is ("4.1" or "4.2"))
            {
                await using var mounted=await Nfs4.Mount(link,peer,request.NfsPort,"/",new(request.Uid,request.Gid,request.Groups??[]),
                    Allowed,owner.Token,minor:request.Version=="4.2"?2U:1U).ConfigureAwait(false);
                return new(0,request.NfsPort,request.Version,ProtocolVerified:true);
            }
            await using var direct=await OncRpc.Connect(link,peer,request.NfsPort,Allowed,null,owner.Token).ConfigureAwait(false);
            _=await direct.Call(100003,4,0,new XdrWriter(),owner.Token).ConfigureAwait(false);
            return new(0,request.NfsPort,request.Version);
        }
        int mount=await OncRpc.Port(link,peer,request.MapperPort,100005,3,Allowed,owner.Token).ConfigureAwait(false);
        int nfs=await OncRpc.Port(link,peer,request.MapperPort,100003,3,Allowed,owner.Token).ConfigureAwait(false);
        return new(mount,nfs);
    }
    public NfsProfileView SaveNfsProfile(NfsProfileRequest request)
    {
        TvLibrary.Require();
        string? fingerprint=RpcTls.Fingerprint(request.TlsFingerprint);
        string security=request.Security??"auth-sys";bool kerberos=RpcGssOptions.IsKerberos(security);
        if(security!="auth-sys"&&!kerberos||kerberos&&(!request.AllowWindowsAuthentication||!OperatingSystem.IsWindows())||
            request.KerberosUser?.Length>256||request.KerberosUser?.Any(char.IsControl)==true||
            request.KerberosDomain?.Length>256||request.KerberosDomain?.Any(char.IsControl)==true||
            request.KerberosPassword?.Length>4096||request.KerberosPassword?.Contains('\0')==true)
            throw new FormatException(I18n.Diagnostic("Check NFS Kerberos profile and Windows login sharing.", "dcaa4fffbd76"));
        string? kerberosServer=kerberos?RpcGssOptions.ServerName(request.KerberosServer):null;
        string? kerberosUser=kerberos&&!string.IsNullOrWhiteSpace(request.KerberosUser)?request.KerberosUser.Trim():null;
        string? kerberosDomain=kerberosUser!=null&&!string.IsNullOrWhiteSpace(request.KerberosDomain)?request.KerberosDomain.Trim():null;
        if(!request.Confirm||request.Version is not ("3" or "4.0" or "4.1" or "4.2")||request.MapperPort is <1 or >65535||request.MountPort is <0 or >65535||request.NfsPort is <0 or >65535||
            request.Version!="3"&&request.NfsPort==0||fingerprint!=null&&request.Version=="3"||request.MutualTls&&fingerprint==null||
            (request.Groups?.Length??0)>16)throw new FormatException(I18n.Diagnostic("Check NFS profile, ports and AUTH_SYS groups.", "01c777bc466d"));
        var link=LocalLink.Select(request.Adapter,request.AdapterId);var peer=link.Peer(request.Peer);
        string name=AirDropProtocol.DisplayName(request.Name,80),export=NfsClient.Export(request.Export),root=SmbClient.PathName(request.Root);
        lock(gate)
        {
            if(request.MutualTls&&state.NfsTlsIdentity==null)throw new FormatException(I18n.Diagnostic("Create your own NFS-TLS identity first.", "ed8ce18d3591"));
            var old=state.NfsProfiles;var previous=request.Id==null?null:old.FirstOrDefault(item=>item.Id==request.Id);
            if(request.Id!=null&&previous==null||previous==null&&old.Count>=64)throw new FormatException(I18n.Diagnostic("NFS profile is missing or the list is full.", "474bf16740f1"));
            bool same=previous!=null&&previous.AdapterId==link.View.Id&&previous.Adapter==link.View.Address&&previous.Peer==peer.ToString()&&
                previous.Security==security&&previous.KerberosServer==kerberosServer&&previous.KerberosUser==kerberosUser&&previous.KerberosDomain==kerberosDomain;
            string? password=kerberosUser==null?null:request.KerberosPassword??(same?previous!.KerberosPassword:null);
            if(kerberosUser!=null&&string.IsNullOrEmpty(password))throw new FormatException(I18n.Diagnostic("Enter Kerberos account password or use current Windows login.", "35e23b88fdbb"));
            NfsLayoutRoute[] layoutRoutes=ReviewNfsLayoutRoutes(request.LayoutRoutes??
                (same&&previous!=null&&previous.Version==request.Version&&previous.TlsFingerprint==fingerprint?previous.LayoutRoutes:null)??[],
                request.Version,fingerprint,kerberos);
            bool layoutWrites=request.AllowWrite&&layoutRoutes.Length>0&&(request.LayoutWrites??(same&&previous?.LayoutWrites==true));
            if(request.LayoutWrites==true&&!layoutWrites)throw new FormatException(I18n.Diagnostic("pNFS write access requires write sharing and confirmed data servers.", "2ef661b5b189"));
            string layoutMode=request.LayoutMode??(same?previous?.LayoutMode:null)??"auto";
            if(layoutMode is not ("auto" or "file" or "flex"))throw new FormatException(I18n.Diagnostic("Unknown pNFS layout type.", "8a2714e173bf"));
            bool layoutLoose=!kerberos&&layoutRoutes.Length>0&&layoutMode!="file"&&(request.LayoutLoose??(same&&previous?.LayoutLoose==true));
            if(request.LayoutLoose==true&&!layoutLoose)throw new FormatException(I18n.Diagnostic("Loose Flexfiles coupling requires confirmed TLS data servers and AUTH_SYS.", "bfee74358594"));
            var updated=new NfsProfile(previous?.Id??Guid.NewGuid().ToString("N"),name,link.View.Address,link.View.Id,peer.ToString(),request.MapperPort,
                request.Version!="3"?0:request.MountPort,request.NfsPort,export,root,request.Uid,request.Gid,
                (request.Groups??[]).Distinct().ToArray(),request.AllowWrite,request.Version,fingerprint,request.MutualTls,
                security,kerberosServer,kerberosUser,kerberosDomain,password,kerberos&&request.AllowWindowsAuthentication,layoutRoutes,layoutWrites,layoutMode,layoutLoose);
            state.NfsProfiles=old.Where(item=>item.Id!=updated.Id).Append(updated).ToList();
            try{Storage.Save(state);return updated.View;}catch{state.NfsProfiles=old;throw;}
        }
    }
    private static NfsLayoutRoute[] ReviewNfsLayoutRoutes(NfsLayoutRoute[] input,string version,string? fingerprint,bool kerberos)
    {
        if(input.Length==0)return [];
        if(input.Length>8||version is not ("4.1" or "4.2")||fingerprint==null)
            throw new FormatException(I18n.Diagnostic("Select up to eight pNFS data servers for a confirmed NFSv4.1-/4.2-TLS profile.", "321a3f58ec1c"));
        var result=new List<NfsLayoutRoute>();
        foreach(var route in input)
        {
            if(route.Port is <1 or >65535)throw new FormatException(I18n.Diagnostic("Invalid pNFS data server port.", "19d05b21bb11"));
            var link=LocalLink.Select(route.Adapter,route.AdapterId);var peer=link.Peer(route.Peer);
            string pin=RpcTls.Fingerprint(route.TlsFingerprint)??throw new FormatException(I18n.Diagnostic("For each pNFS data server, confirm its TLS fingerprint.", "4eb17cb94856"));
            string? server=kerberos?RpcGssOptions.ServerName(route.KerberosServer):null;
            var checkedRoute=new NfsLayoutRoute(link.View.Address,peer.ToString(),pin,route.Port,link.View.Id,server);
            if(result.Any(item=>item.AdapterId==checkedRoute.AdapterId&&item.Adapter==checkedRoute.Adapter&&item.Peer==checkedRoute.Peer&&item.Port==checkedRoute.Port))
                throw new FormatException(I18n.Diagnostic("A pNFS data server path was entered several times.", "e493ee2e68ae"));
            result.Add(checkedRoute);
        }
        return result.ToArray();
    }
    public bool ForgetNfsProfile(NfsForget request)
    {
        TvLibrary.Require();if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Remove NFS profile.", "18c9c5662297"));
        lock(gate)
        {
            var old=state.NfsProfiles;if(!old.Any(item=>item.Id==request.Id))return false;
            state.NfsProfiles=old.Where(item=>item.Id!=request.Id).ToList();
            try{Storage.Save(state);return true;}catch{state.NfsProfiles=old;throw;}
        }
    }
    private bool NfsAllowed(string profile,NfsProfile service,string action)
    {
        if(LocalUsers.Locked||Storage.Root!=profile||lifetime.IsCancellationRequested||!AllowsNetworkAction("https",action))return false;
        lock(gate)return state.NfsProfiles.Contains(service);
    }
    private async Task<INfsFileSession> MountNfs(NfsProfile service,LocalLink link,IPAddress peer,Func<bool> allowed,CancellationToken token,
        Action<NfsLayoutStatus>? layoutReport=null)
    {
        if(service.Security is not (null or "auth-sys" or "krb5" or "krb5i" or "krb5p"))
            throw new FormatException(I18n.Diagnostic("Unknown NFS authentication mode.", "df540e3b67a0"));
        if(service.Version is "4.0" or "4.1" or "4.2")
        {
            NfsTlsIdentity? identity=null;
            if(service.MutualTls)
                lock(gate)identity=state.NfsTlsIdentity??throw new IOException(I18n.Diagnostic("No NFS-TLS identity.", "0bf565db043e"));
            NfsLayoutOptions? layouts=service.LayoutRoutes is {Length:>0} routes&&layoutReport!=null?
                new(routes,service.Identity,identity,service.Kerberos,layoutReport,service.LayoutWrites,service.LayoutMode??"auto",service.LayoutLoose):null;
            return await Nfs4.Mount(link,peer,service.NfsPort,service.Export,service.Identity,allowed,token,service.TlsFingerprint,identity,
                minor:service.Version switch{"4.2"=>2U,"4.1"=>1U,_=>0U},kerberos:service.Kerberos,layouts:layouts).ConfigureAwait(false);
        }
        if(service.Version is not (null or "3"))throw new FormatException(I18n.Diagnostic("Unknown NFS protocol version.", "c0612ff587a2"));
        return await Nfs3.Mount(link,peer,service.MapperPort,service.MountPort,service.NfsPort,service.Export,service.Identity,allowed,token,service.Kerberos).ConfigureAwait(false);
    }
    public async Task<NfsEntry[]> ListNfs(NfsListRequest request,CancellationToken token)
    {
        TvLibrary.Require();if(offlineFixture||!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm NFS folder retrieval.", "f3e656d39c98"));
        RequireNetworkAction("https","fetch");string profile=Storage.Root;NfsProfile service;
        lock(gate)service=state.NfsProfiles.FirstOrDefault(item=>item.Id==request.Profile)??throw new FormatException(I18n.Diagnostic("Select the saved NFS profile.", "e8b6dac70cc6"));
        var link=LocalLink.Select(service.Adapter,service.AdapterId);var peer=link.Peer(service.Peer);
        string path=NfsClient.Resource(service,request.Path??service.Root);
        using var owner=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        await using var mounted=await MountNfs(service,link,peer,()=>NfsAllowed(profile,service,"fetch")&&link.Available(),owner.Token).ConfigureAwait(false);
        return await mounted.Directory(path,owner.Token).ConfigureAwait(false);
    }
    private static NfsDraft ReviewNfs(State state,NfsFileRequest request)
    {
        TvLibrary.Require();string profile=Storage.Root;
        var service=state.NfsProfiles.FirstOrDefault(item=>item.Id==request.Profile)??throw new FormatException(I18n.Diagnostic("Select the saved NFS profile.", "e8b6dac70cc6"));
        var link=LocalLink.Select(service.Adapter,service.AdapterId);var peer=link.Peer(service.Peer);
        bool upload=request.Item!=null||request.LocalPath!=null;
        if(upload&&(!service.AllowWrite||request.Item!=null&&request.LocalPath!=null||request.Directory!=null)||
            request.MaximumBytes is <1 or >1099511627776||request.Bytes<0||request.Bytes>request.MaximumBytes)
            throw new FormatException(I18n.Diagnostic("Check NFS file selection, write share or size limit.", "94db5f60cfae"));
        if(!NetworkPermits(state.Settings,"https",upload?"offer":"fetch"))throw new IOException(I18n.Diagnostic("NFS file connections are locked in the network functions.", "7853a6f9658c"));
        string path=NfsClient.Resource(service,request.Path);
        if(path.Length==0||path==service.Root)throw new FormatException(I18n.Diagnostic("Select a single NFS file.", "71d5e2b15ab0"));
        string name=path.Split('/')[^1];string? directory=null;long? length=request.Bytes;WindowsShareSelection? source=null;
        if(upload)
        {
            source=ReviewWindowsShare(state,new(request.Item==null?[]:[request.Item],request.LocalPath==null?[]:[request.LocalPath])).Files.Single();
            length=source.Bytes;if(length>request.MaximumBytes)throw new FormatException(I18n.Diagnostic("The NFS file exceeds the size limit.", "33bb9852a87d"));
        }
        else
        {
            directory=LocalShareFiles.ValidateLocalOutputDirectory(request.Directory??"");
            if(!Directory.Exists(directory)||new DriveInfo(Path.GetPathRoot(directory)!).AvailableFreeSpace<(length??request.MaximumBytes))
                throw new IOException(I18n.Diagnostic("NFS destination folder or free memory is not available.", "316eebc55c1d"));
        }
        string revision=BroadcastRevision(new{Profile=profile,Service=service.View,Link=link.View,Path=path,Directory=directory,Source=source,
            Length=length,request.Modified,request.MaximumBytes});
        return new(new(revision,service.Id,peer.ToString(),service.Export,path,upload,name,length,request.Modified,request.MaximumBytes,
            service.View.Version,service.TlsFingerprint!=null,service.MutualTls,service.View.Security,upload&&service.LayoutWrites),
            service,link,peer,directory,source,profile);
    }
    public static NfsFileReview SavedNfsReview(NfsFileRequest request)=>ReviewNfs(Storage.Read(),request).View;
    public NfsFileReview PreviewNfs(NfsFileRequest request){lock(gate)return ReviewNfs(state,request).View;}
    public NfsFileStatus NfsCurrent(){TvLibrary.Require();lock(gate)return nfsStatus;}
    public NfsFileStatus StartNfs(NfsFileRequest request)
    {
        if(offlineFixture)throw new IOException(I18n.Diagnostic("NFS is turned off in offline mode.", "81777ad08c36"));
        lock(gate)
        {
            var draft=ReviewNfs(state,request);
            if(!request.Confirm||request.Revision!=draft.View.Revision)throw new FormatException(I18n.Diagnostic("Confirm the exact NFS file transfer.", "dd7dc7de6328"));
            if(nfsOperation!=null)throw new IOException(I18n.Diagnostic("An NFS file transfer is already running.", "950435e1549a"));
            var stop=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);stop.CancelAfter(TimeSpan.FromHours(4));
            var operation=new NfsOperation(Guid.NewGuid().ToString("N"),stop);nfsOperation=operation;
            nfsStatus=new(operation.Id,"connecting",draft.View.Profile,draft.View.Name,draft.View.Upload,Total:draft.View.Bytes,
                Security:DescribeNfsSecurity(draft.View));
            operation.Work=Task.Run(()=>RunNfs(operation,draft));return nfsStatus;
        }
    }
    public bool StopNfs(NfsStop request)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm to cancel NFS file transfer.", "2bb57d1c2c14"));
        NfsOperation? operation;lock(gate)operation=nfsOperation?.Id==request.Id?nfsOperation:null;
        if(operation==null)return false;
        try{operation.Stop.Cancel();return true;}catch(ObjectDisposedException){return false;}
    }
    private async Task RunNfs(NfsOperation operation,NfsDraft draft)
    {
        var token=operation.Stop.Token;var started=DateTimeOffset.UtcNow;
        string outcome="failed",action=draft.View.Upload?"offer":"fetch";string? staging=null,remotePart=null,issue=null;
        bool created=false;long bytes=0;LocalSendFileResult? result=null;
        bool Allowed()=>!token.IsCancellationRequested&&NfsAllowed(draft.Profile,draft.Service,action);
        using var guardStop=CancellationTokenSource.CreateLinkedTokenSource(token);
        async Task Guard()
        {
            try
            {
                while(!guardStop.IsCancellationRequested&&Allowed()&&draft.Link.Available())await Task.Delay(750,guardStop.Token).ConfigureAwait(false);
                if(!guardStop.IsCancellationRequested)await operation.Stop.CancelAsync().ConfigureAwait(false);
            }
            catch(OperationCanceledException){}
        }
        var guard=Guard();
        NfsLayoutStatus? layout=null;
        void LayoutReport(NfsLayoutStatus value)
        {
            layout=value;lock(gate)if(nfsOperation==operation)nfsStatus=nfsStatus with{Layout=value};
        }
        void Progress(long count)
        {bytes=count;lock(gate)if(nfsOperation==operation)nfsStatus=nfsStatus with{Bytes=count,State=draft.View.Upload?"sending":"receiving"};}
        try
        {
            await using var mounted=await MountNfs(draft.Service,draft.Link,draft.Peer,Allowed,token,
                draft.View.Upload&&!draft.View.LayoutWrites?null:LayoutReport).ConfigureAwait(false);
            if(draft.Source is {} source)
            {
                using var file=LocalShareFiles.Open(source.Path);
                if(file.Length!=source.Bytes||File.GetLastWriteTimeUtc(file.Name).Ticks!=source.Modified||
                    LocalShareFiles.SampleSha256(file)!=source.Sample)throw new IOException(I18n.Diagnostic("The tested NFS source file has been changed.", "3fa045be92cf"));
                string hash=await mounted.Upload(draft.View,file,Progress,value=>remotePart=value,token).ConfigureAwait(false);
                outcome="sent";result=new(operation.Id,draft.View.Name,source.Bytes,bytes,outcome,hash);
            }
            else
            {
                string directory=draft.Directory!;
                if(LocalShareFiles.ValidateLocalOutputDirectory(directory)!=directory)throw new IOException(I18n.Diagnostic("NFS reception folder has been changed.", "7fc680bdca57"));
                staging=Path.Combine(directory,".mtdl-nfs-"+operation.Id+".part");string hash;
                await using(var output=new FileStream(staging,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,FileOptions.Asynchronous))
                {
                    created=true;hash=await mounted.Download(draft.View,output,Progress,token).ConfigureAwait(false);
                    await output.FlushAsync(token).ConfigureAwait(false);output.Flush(true);
                }
                if(!Allowed())throw new OperationCanceledException(token);
                result=PublishPrivateReceivedFile(draft.Profile,directory,staging,new(operation.Id,draft.View.Name,bytes,
                    LocalSendProtocol.FileType(draft.View.Name),null),hash,null,"nfs","NFS v"+draft.View.Version,token);
                staging=null;outcome=result.State;
            }
        }
        catch(OperationCanceledException){outcome="cancelled";issue="NFS file transfer ended.";}
        catch(Exception error)when(error is not OutOfMemoryException){issue=error is IOException or FormatException?TvLibrary.Title(error.Message,180):"NFS file transfer failed.";}
        finally
        {
            await guardStop.CancelAsync().ConfigureAwait(false);await guard.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if(created&&staging!=null)try{File.Delete(staging);}catch(IOException){}catch(UnauthorizedAccessException){}
            if(remotePart!=null)issue=(issue??"The NFS temporary file remained.")+" Counterpart file: "+remotePart;
            var receipt=new NfsReceipt(operation.Id,draft.View.Upload?"send":"receive",draft.View.Peer,draft.View.Export,started,DateTimeOffset.UtcNow,outcome,
                result??new(operation.Id,draft.View.Name,draft.View.Bytes??bytes,bytes,outcome),issue,
                DescribeNfsSecurity(draft.View),layout);
            lock(gate)if(nfsOperation==operation)
            {
                nfsOperation=null;nfsStatus=nfsStatus with{State=outcome,Bytes=bytes,Issue=issue};
                if(!LocalUsers.Locked&&Storage.Root==draft.Profile)_=TrySaveBoundedHistory(state.NfsHistory,receipt,256,value=>state.NfsHistory=value);
            }
            operation.Stop.Dispose();
        }
    }
    private async Task FinishNfs()
    {Task? transfer;lock(gate)transfer=nfsOperation?.Work;if(transfer!=null)await transfer.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);}
    private static string DescribeNfsSecurity(NfsFileReview review)=>review.Security=="auth-sys"?
        (review.Tls?(review.MutualTls?"mutual-tls":"tls"):"auth-sys"):
        review.Security+(review.Tls?(review.MutualTls?"+mutual-tls":"+tls"):"");
}
