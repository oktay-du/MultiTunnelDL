namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    private sealed record PrivateFtpDraft(PrivateFtpReview View,PrivateFtpProfile Service,LocalLink Link,System.Net.IPAddress Peer,
        string? Directory,WindowsShareSelection? Source,string Profile);
    private sealed class PrivateFtpOperation(string id,CancellationTokenSource stop)
    {internal readonly string Id=id;internal readonly CancellationTokenSource Stop=stop;internal Task? Work;}
    private PrivateFtpOperation? privateFtpOperation;
    private PrivateFtpStatus privateFtpStatus=new();

    public PrivateFtpProfileView[] PrivateFtpProfiles(){TvLibrary.Require();lock(gate)return state.PrivateFtpProfiles.Select(item=>item.View).ToArray();}
    public static PrivateFtpProfileView[] SavedPrivateFtpProfiles()
    {TvLibrary.Require();return Storage.Read().PrivateFtpProfiles.Select(item=>item.View).ToArray();}
    public PrivateFtpReceipt[] PrivateFtpHistory(){TvLibrary.Require();lock(gate)return state.PrivateFtpHistory.OrderByDescending(item=>item.Finished).ToArray();}
    public static PrivateFtpReceipt[] SavedPrivateFtpHistory()
    {TvLibrary.Require();return Storage.Read().PrivateFtpHistory.OrderByDescending(item=>item.Finished).ToArray();}
    public PrivateFtpProfileView SavePrivateFtpProfile(PrivateFtpProfileRequest request)
    {
        TvLibrary.Require();
        if(!request.Confirm||request.Port is <1 or >65535||request.Mode is not ("explicit" or "implicit" or "plain")||
            request.Mode=="plain"&&!request.AllowPlain||request.DataMode is not ("passive" or "active" or "auto")||
            string.IsNullOrWhiteSpace(request.User)||request.User.Length>250||request.User.Any(char.IsControl)||
            request.Password?.Length>8192||request.Password?.Any(char.IsControl)==true)
            throw new FormatException(I18n.Diagnostic("Check FTP profile, data mode and login type.", "401d86587780"));
        var link=LocalLink.Select(request.Adapter,request.AdapterId);var peer=link.Peer(request.Peer);
        string root=Ftp.PrivatePath(request.Root),name=AirDropProtocol.DisplayName(request.Name,80);
        string? pin=string.IsNullOrWhiteSpace(request.CertificatePin)?null:request.CertificatePin.Trim().ToLowerInvariant();
        if(pin!=null&&(pin.Length!=64||!pin.All(char.IsAsciiHexDigit)))throw new FormatException(I18n.Diagnostic("Specify the FTPS certificate fingerprint as SHA-256.", "e125eed46638"));
        string? tlsName=request.Mode=="plain"?null:Ftp.PrivateTlsName(request.TlsName,peer);
        if(request.Mode=="plain")pin=null;
        lock(gate)
        {
            var old=state.PrivateFtpProfiles;var previous=request.Id==null?null:old.FirstOrDefault(item=>item.Id==request.Id);
            if(request.Id!=null&&previous==null||previous==null&&old.Count>=64)throw new FormatException(I18n.Diagnostic("FTP profile is missing or the list is full.", "9fc595c1d751"));
            bool same=previous!=null&&previous.AdapterId==link.View.Id&&previous.Adapter==link.View.Address&&previous.Peer==peer.ToString()&&
                previous.Port==request.Port&&previous.Mode==request.Mode&&previous.TlsName==tlsName&&previous.CertificatePin==pin&&previous.User==request.User;
            string password=request.Password??(same?previous!.Password:request.User=="anonymous"?"anonymous@":"");
            if(password.Length==0&&request.User!="anonymous")throw new FormatException(I18n.Diagnostic("Enter the FTP private account password.", "520b52e444c5"));
            var updated=new PrivateFtpProfile(previous?.Id??Guid.NewGuid().ToString("N"),name,link.View.Address,link.View.Id,peer.ToString(),request.Port,
                root,request.Mode,request.DataMode,request.User,password,pin,tlsName,request.AtomicUpload);
            state.PrivateFtpProfiles=old.Where(item=>item.Id!=updated.Id).Append(updated).ToList();
            try{Storage.Save(state);return updated.View;}catch{state.PrivateFtpProfiles=old;throw;}
        }
    }
    public bool ForgetPrivateFtpProfile(PrivateFtpForget request)
    {
        TvLibrary.Require();if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Remove FTP profile.", "9a5309f0b7ae"));
        lock(gate)
        {
            var old=state.PrivateFtpProfiles;if(!old.Any(item=>item.Id==request.Id))return false;
            state.PrivateFtpProfiles=old.Where(item=>item.Id!=request.Id).ToList();
            try{Storage.Save(state);return true;}catch{state.PrivateFtpProfiles=old;throw;}
        }
    }
    private bool PrivateFtpAllowed(string root,PrivateFtpProfile service,string action)
    {
        if(LocalUsers.Locked||Storage.Root!=root||lifetime.IsCancellationRequested||
            !AllowsNetworkAction("https",action)||!AllowsNetworkAction("ftp",action))return false;
        lock(gate)return state.PrivateFtpProfiles.Contains(service);
    }
    public async Task<PrivateFtpCertificate> ProbePrivateFtp(PrivateFtpProbeRequest request,CancellationToken token)
    {
        TvLibrary.Require();if(offlineFixture||!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm FTPS certificate verification.", "0a25ca1c5118"));
        RequireNetworkAction("https","fetch");RequireNetworkAction("ftp","fetch");
        string root=Storage.Root;var link=LocalLink.Select(request.Adapter,request.AdapterId);var peer=link.Peer(request.Peer);
        using var owner=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        bool Allowed()=>!owner.IsCancellationRequested&&!LocalUsers.Locked&&Storage.Root==root&&AllowsNetworkAction("https","fetch")&&AllowsNetworkAction("ftp","fetch");
        return await Ftp.InspectPrivateCertificate(link,peer,request,Allowed,owner.Token).ConfigureAwait(false);
    }
    public async Task<PrivateFtpDirectory> ListPrivateFtp(PrivateFtpListRequest request,CancellationToken token)
    {
        TvLibrary.Require();if(offlineFixture||!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm private FTP folder retrieval.", "633f4edfe063"));
        RequireNetworkAction("https","fetch");RequireNetworkAction("ftp","fetch");
        string root=Storage.Root;PrivateFtpProfile service;
        lock(gate)service=state.PrivateFtpProfiles.FirstOrDefault(item=>item.Id==request.Profile)??throw new FormatException(I18n.Diagnostic("Select the stored FTP profile.", "f316bc831a57"));
        var link=LocalLink.Select(service.Adapter,service.AdapterId);var peer=link.Peer(service.Peer);
        string path=Ftp.PrivateResource(service,request.Path);
        using var owner=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        bool Allowed()=>!owner.IsCancellationRequested&&PrivateFtpAllowed(root,service,"fetch");
        await using var session=await Ftp.PrivateSession.Connect(service,link,peer,Allowed,owner.Token).ConfigureAwait(false);
        return await session.List(path,owner.Token).ConfigureAwait(false);
    }
    private static PrivateFtpDraft ReviewPrivateFtp(State state,PrivateFtpRequest request)
    {
        TvLibrary.Require();string profile=Storage.Root;
        var service=state.PrivateFtpProfiles.FirstOrDefault(item=>item.Id==request.Profile)??throw new FormatException(I18n.Diagnostic("Select the stored FTP profile.", "f316bc831a57"));
        var link=LocalLink.Select(service.Adapter,service.AdapterId);var peer=link.Peer(service.Peer);
        bool upload=request.Item!=null||request.LocalPath!=null;
        if(upload&&request.Item!=null&&request.LocalPath!=null||upload&&request.Directory!=null||request.MaximumBytes is <1 or >1099511627776||
            request.Bytes<0||request.Bytes>request.MaximumBytes||!upload&&request.ReplaceExisting||
            request.Modified is {Length:>24}||request.Modified?.Any(char.IsControl)==true)
            throw new FormatException(I18n.Diagnostic("Check FTP file selection and reception limits.", "09cf0f6dfe78"));
        string action=upload?"offer":"fetch";
        if(!NetworkPermits(state.Settings,"https",action)||!NetworkPermits(state.Settings,"ftp",action))
            throw new IOException(I18n.Diagnostic("Private FTP file connections are locked in the network functions.", "6dcfe4f562d2"));
        if(upload&&(!NetworkPermits(state.Settings,"https","fetch")||!NetworkPermits(state.Settings,"ftp","fetch")))
            throw new IOException(I18n.Diagnostic("FTP upload also requires directory checking on the same remote location.", "dfc0be9bf9f1"));
        string path=Ftp.PrivateResource(service,request.Path);
        if(path=="/"||path==service.Root)throw new FormatException(I18n.Diagnostic("Select a specific FTP file.", "faf74ca82d00"));
        string name=LocalSendProtocol.FileName(path.Split('/')[^1]);long? length=request.Bytes;WindowsShareSelection? source=null;string? directory=null;
        if(upload)
        {
            source=ReviewWindowsShare(state,new(request.Item==null?[]:[request.Item],request.LocalPath==null?[]:[request.LocalPath])).Files.Single();
            length=source.Bytes;if(length>request.MaximumBytes)throw new FormatException(I18n.Diagnostic("FTP source file exceeds the size limit.", "3b3ae9d318fe"));
        }
        else
        {
            directory=LocalShareFiles.ValidateLocalOutputDirectory(request.Directory??"");
            if(!Directory.Exists(directory)||new DriveInfo(Path.GetPathRoot(directory)!).AvailableFreeSpace<(length??request.MaximumBytes))
                throw new IOException(I18n.Diagnostic("FTP receiving folder or free memory is not available.", "aa7fde84e880"));
        }
        string revision=BroadcastRevision(new{Profile=profile,Service=service.View,Link=link.View,Path=path,Directory=directory,
            Source=source,Length=length,request.Modified,request.MaximumBytes,request.ReplaceExisting});
        return new(new(revision,service.Id,peer.ToString(),path,name,upload,length,request.Modified,request.MaximumBytes,service.Mode,
            service.DataMode,service.AtomicUpload,request.ReplaceExisting),service,link,peer,directory,source,profile);
    }
    public static PrivateFtpReview SavedPrivateFtpReview(PrivateFtpRequest request)=>ReviewPrivateFtp(Storage.Read(),request).View;
    public PrivateFtpReview PreviewPrivateFtp(PrivateFtpRequest request){lock(gate)return ReviewPrivateFtp(state,request).View;}
    public PrivateFtpStatus PrivateFtpCurrent(){TvLibrary.Require();lock(gate)return privateFtpStatus;}
    public PrivateFtpStatus StartPrivateFtp(PrivateFtpRequest request)
    {
        if(offlineFixture)throw new IOException(I18n.Diagnostic("Private FTP transmission is turned off in offline mode.", "d4e2aeaca719"));
        lock(gate)
        {
            var draft=ReviewPrivateFtp(state,request);
            if(!request.Confirm||request.Revision!=draft.View.Revision)throw new FormatException(I18n.Diagnostic("Confirm the exact private FTP file transfer.", "6d527fada30d"));
            if(privateFtpOperation!=null)throw new IOException(I18n.Diagnostic("A private FTP file transfer is already running.", "e6c1c90ca931"));
            var stop=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);stop.CancelAfter(TimeSpan.FromHours(4));
            var operation=new PrivateFtpOperation(Guid.NewGuid().ToString("N"),stop);privateFtpOperation=operation;
            privateFtpStatus=new(operation.Id,"connecting",draft.View.Profile,draft.View.Name,draft.View.Upload,Total:draft.View.Bytes);
            operation.Work=Task.Run(()=>RunPrivateFtp(operation,draft));return privateFtpStatus;
        }
    }
    public bool StopPrivateFtp(PrivateFtpStop request)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm to cancel private FTP file transfer.", "f22abf130b29"));
        PrivateFtpOperation? operation;lock(gate)operation=privateFtpOperation?.Id==request.Id?privateFtpOperation:null;
        if(operation==null)return false;
        try{operation.Stop.Cancel();return true;}catch(ObjectDisposedException){return false;}
    }
    private async Task RunPrivateFtp(PrivateFtpOperation operation,PrivateFtpDraft draft)
    {
        var token=operation.Stop.Token;var started=DateTimeOffset.UtcNow;long bytes=0;
        string outcome="failed",action=draft.View.Upload?"offer":"fetch";string? staging=null,remotePart=null,issue=null,dataMode=null;
        LocalSendFileResult? result=null;bool created=false;
        bool Allowed()=>!token.IsCancellationRequested&&PrivateFtpAllowed(draft.Profile,draft.Service,action)&&
            (!draft.View.Upload||PrivateFtpAllowed(draft.Profile,draft.Service,"fetch"));
        using var monitor=CancellationTokenSource.CreateLinkedTokenSource(token);
        async Task Guard()
        {
            try
            {
                while(!monitor.IsCancellationRequested&&Allowed()&&draft.Link.Available())await Task.Delay(750,monitor.Token).ConfigureAwait(false);
                if(!monitor.IsCancellationRequested)await operation.Stop.CancelAsync().ConfigureAwait(false);
            }
            catch(OperationCanceledException){}
        }
        var guard=Guard();
        void Progress(long count)
        {
            bytes=count;lock(gate)if(privateFtpOperation==operation)
                privateFtpStatus=privateFtpStatus with{Bytes=count,State=draft.View.Upload?"sending":"receiving"};
        }
        void DataMode(string value)
        {
            dataMode=value;lock(gate)if(privateFtpOperation==operation)privateFtpStatus=privateFtpStatus with{DataMode=value};
        }
        try
        {
            await using var session=await Ftp.PrivateSession.Connect(draft.Service,draft.Link,draft.Peer,Allowed,token).ConfigureAwait(false);
            if(draft.Source is {} source)
            {
                using var input=LocalShareFiles.Open(source.Path);
                if(input.Length!=source.Bytes||File.GetLastWriteTimeUtc(input.Name).Ticks!=source.Modified||
                    LocalShareFiles.SampleSha256(input)!=source.Sample)throw new IOException(I18n.Diagnostic("The FTP source file checked has been changed.", "2af4f6ba11c9"));
                string hash=await session.Upload(draft.View,input,Progress,DataMode,path=>remotePart=path,token).ConfigureAwait(false);
                outcome="sent-unconfirmed";result=new(operation.Id,draft.View.Name,source.Bytes,bytes,outcome,hash);
            }
            else
            {
                string directory=draft.Directory!;
                if(directory!=LocalShareFiles.ValidateLocalOutputDirectory(directory))throw new IOException(I18n.Diagnostic("The FTP reception folder has been changed.", "6ef95eb630a8"));
                staging=Path.Combine(directory,".mtdl-ftp-"+operation.Id+".part");string hash;
                await using(var output=new FileStream(staging,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,FileOptions.Asynchronous))
                {
                    created=true;hash=await session.Download(draft.View,output,Progress,DataMode,token).ConfigureAwait(false);
                    await output.FlushAsync(token).ConfigureAwait(false);output.Flush(true);
                }
                if(!Allowed())throw new OperationCanceledException(token);
                result=PublishPrivateReceivedFile(draft.Profile,directory,staging,new(operation.Id,draft.View.Name,bytes,
                    LocalSendProtocol.FileType(draft.View.Name),null),hash,null,"ftp",draft.Service.Mode=="plain"?"Privates FTP":"Privates FTPS",token);
                staging=null;outcome=result.State;
            }
        }
        catch(OperationCanceledException){outcome=token.IsCancellationRequested?"cancelled":"failed";issue="Private FTP connection has been terminated or reached the time limit.";}
        catch(Exception error)when(error is not OutOfMemoryException)
        {issue=error is IOException or FormatException?TvLibrary.Title(error.Message,180):"The private FTP file transfer failed.";}
        finally
        {
            await monitor.CancelAsync().ConfigureAwait(false);await guard.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if(created&&staging!=null)try{File.Delete(staging);}catch(IOException){}catch(UnauthorizedAccessException){}
            if(remotePart!=null)issue=(issue??"FTP upload not conclusively confirmed.")+" Reverse path: "+remotePart;
            var receipt=new PrivateFtpReceipt(operation.Id,draft.View.Upload?"send":"receive",draft.View.Peer,started,DateTimeOffset.UtcNow,outcome,
                result??new(operation.Id,draft.View.Name,draft.View.Bytes??bytes,bytes,outcome),draft.View.Mode,dataMode,issue);
            lock(gate)if(privateFtpOperation==operation)
            {
                privateFtpOperation=null;privateFtpStatus=privateFtpStatus with{State=outcome,Bytes=bytes,Issue=issue};
                if(!LocalUsers.Locked&&Storage.Root==draft.Profile)_=TrySaveBoundedHistory(state.PrivateFtpHistory,receipt,256,value=>state.PrivateFtpHistory=value);
            }
            operation.Stop.Dispose();
        }
    }
    private async Task FinishPrivateFtp()
    {Task? work;lock(gate)work=privateFtpOperation?.Work;if(work!=null)await work.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);}
}
