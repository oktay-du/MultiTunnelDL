using System.Net;

namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    private sealed record SshFileDraft(SshFileReview View,SshFileProfile Service,LocalLink Link,IPAddress Peer,string? Directory,
        WindowsShareSelection? Source,string Profile);
    private sealed class SshFileOperation(string id,CancellationTokenSource stop)
    {
        internal readonly string Id=id;
        internal readonly CancellationTokenSource Stop=stop;
        internal Task? Work;
    }
    private SshFileOperation? sshFileOperation;
    private SshFileStatus sshFileStatus=new();
    public SshFileProfileView[] SshFileProfiles(){TvLibrary.Require();lock(gate)return state.SshFileProfiles.Select(item=>item.View).ToArray();}
    public static SshFileProfileView[] SavedSshFileProfiles(){TvLibrary.Require();return Storage.Read().SshFileProfiles.Select(item=>item.View).ToArray();}
    public SshFileReceipt[] SshFileHistory(){TvLibrary.Require();lock(gate)return state.SshFileHistory.OrderByDescending(item=>item.Finished).ToArray();}
    public static SshFileReceipt[] SavedSshFileHistory(){TvLibrary.Require();return Storage.Read().SshFileHistory.OrderByDescending(item=>item.Finished).ToArray();}
    public async Task<SshFileFingerprint> ProbeSshFile(SshFileProbeRequest request,CancellationToken token)
    {
        TvLibrary.Require();
        if(offlineFixture || !request.Confirm || request.Port is <1 or >65535)throw new FormatException(I18n.Diagnostic("Confirm the SSH host key retrieval.", "cc0f3b35e858"));
        RequireNetworkAction("https","fetch");string profile=Storage.Root;
        var link=LocalLink.Select(request.Adapter,request.AdapterId);var peer=link.Peer(request.Peer);
        using var owner=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        return await SshFileClient.Probe(link,peer,request.Port,request.Legacy,()=>!LocalUsers.Locked && Storage.Root==profile &&
            AllowsNetworkAction("https","fetch"),owner.Token).ConfigureAwait(false);
    }
    public SshFileProfileView SaveSshFileProfile(SshFileProfileRequest request)
    {
        TvLibrary.Require();
        if(!request.Confirm || request.Port is <1 or >65535 || string.IsNullOrWhiteSpace(request.User) || request.User.Length>256 ||
            request.User.Any(char.IsControl) || request.Password?.Length>4096 || request.Password?.Contains('\0')==true ||
            request.Passphrase?.Length>4096 || request.Passphrase?.Contains('\0')==true)
            throw new FormatException(I18n.Diagnostic("Check SSH profile and login data.", "6488a6e057e1"));
        var link=LocalLink.Select(request.Adapter,request.AdapterId);var peer=link.Peer(request.Peer);
        string pin=SshFileClient.NormalizeFingerprint(request.Fingerprint),root=SshFileClient.PathName(request.Root),name=AirDropProtocol.DisplayName(request.Name,80);
        lock(gate)
        {
            var old=state.SshFileProfiles;var previous=request.Id==null?null:old.FirstOrDefault(item=>item.Id==request.Id);
            if(request.Id!=null&&previous==null || previous==null&&old.Count>=64)throw new FormatException(I18n.Diagnostic("SSH profile is missing or the list is full.", "252ff7b8c9de"));
            bool same=previous!=null && previous.Peer==peer.ToString() && previous.Port==request.Port && previous.User==request.User && previous.Fingerprint==pin;
            string password=request.Password??(same?previous!.Password:"");
            string? keyFile=request.KeyFile??(same?previous!.KeyFile:null);
            if(string.IsNullOrWhiteSpace(keyFile))keyFile=null;
            else keyFile=LocalShareFiles.ValidatePath(keyFile);
            string? keyHash=keyFile==null?null:SshFileClient.KeyHash(keyFile);
            string passphrase=keyFile==null?"":request.Passphrase??(same&&previous!.KeyFile==keyFile&&previous.KeyHash==keyHash?previous.Passphrase:"");
            if(password.Length==0&&keyFile==null)throw new FormatException(I18n.Diagnostic("SSH account password or private key file.", "31f1b79e2c2c"));
            var updated=new SshFileProfile(previous?.Id??Guid.NewGuid().ToString("N"),name,link.View.Address,link.View.Id,peer.ToString(),
                request.Port,root,request.User,password,keyFile,keyHash,passphrase,pin,request.Legacy,request.Scp);
            state.SshFileProfiles=old.Where(item=>item.Id!=updated.Id).Append(updated).ToList();
            try{Storage.Save(state);return updated.View;}catch{state.SshFileProfiles=old;throw;}
        }
    }
    public bool ForgetSshFileProfile(SshFileForget request)
    {
        TvLibrary.Require();if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Remove SSH profile.", "cd2a498ecda3"));
        lock(gate)
        {
            var old=state.SshFileProfiles;if(!old.Any(item=>item.Id==request.Id))return false;
            state.SshFileProfiles=old.Where(item=>item.Id!=request.Id).ToList();
            try{Storage.Save(state);return true;}catch{state.SshFileProfiles=old;throw;}
        }
    }
    private bool SshFileAllowed(string profile,SshFileProfile service,string action)
    {
        if(LocalUsers.Locked || Storage.Root!=profile || lifetime.IsCancellationRequested || !AllowsNetworkAction("https",action))return false;
        lock(gate)return state.SshFileProfiles.Contains(service);
    }
    public async Task<SshFileDirectory> ListSshFiles(SshFileListRequest request,CancellationToken token)
    {
        TvLibrary.Require();
        if(offlineFixture || !request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the SFTP folder retrieval.", "c18e52dad160"));
        RequireNetworkAction("https","fetch");string profile=Storage.Root;SshFileProfile service;
        lock(gate)service=state.SshFileProfiles.FirstOrDefault(item=>item.Id==request.Profile)??throw new FormatException(I18n.Diagnostic("Select the saved SSH profile.", "792ed3f9ed8a"));
        var link=LocalLink.Select(service.Adapter,service.AdapterId);var peer=link.Peer(service.Peer);
        string path=SshFileClient.Resource(service,request.Path??service.Root);
        using var owner=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        return await SshFileClient.List(service,link,peer,path,()=>SshFileAllowed(profile,service,"fetch"),owner.Token).ConfigureAwait(false);
    }
    private static SshFileDraft ReviewSshFile(State state,SshFileRequest request)
    {
        TvLibrary.Require();string profile=Storage.Root;
        var service=state.SshFileProfiles.FirstOrDefault(item=>item.Id==request.Profile)??throw new FormatException(I18n.Diagnostic("Select the saved SSH profile.", "792ed3f9ed8a"));
        var link=LocalLink.Select(service.Adapter,service.AdapterId);var peer=link.Peer(service.Peer);
        bool upload=request.Item!=null||request.LocalPath!=null;
        if(upload&&request.Item!=null&&request.LocalPath!=null || upload&&request.Directory!=null ||
            request.MaximumBytes is <1 or >1099511627776 || request.Bytes<0 || request.Bytes>request.MaximumBytes)
            throw new FormatException(I18n.Diagnostic("Check SSH file selection or size limit.", "5d3bc7b7b2eb"));
        if(!NetworkPermits(state.Settings,"https",upload?"offer":"fetch"))throw new IOException(I18n.Diagnostic("SSH file connections are locked in the network functions.", "46e9144e8ad4"));
        string path=SshFileClient.Resource(service,request.Path);
        if(path=="/"||path==service.Root)throw new FormatException(I18n.Diagnostic("Select a single SSH file.", "d6b86b40da85"));
        string name=path.Split('/')[^1];string? directory=null;
        WindowsShareSelection? source=null;long? length=request.Bytes;
        if(upload)
        {
            source=ReviewWindowsShare(state,new(request.Item==null?[]:[request.Item],request.LocalPath==null?[]:[request.LocalPath])).Files.Single();
            length=source.Bytes;if(length>request.MaximumBytes)throw new FormatException(I18n.Diagnostic("The SSH source file exceeds the size limit.", "915349c98b77"));
        }
        else
        {
            directory=LocalShareFiles.ValidateLocalOutputDirectory(request.Directory??"");
            if(!Directory.Exists(directory) || new DriveInfo(Path.GetPathRoot(directory)!).AvailableFreeSpace<(length??request.MaximumBytes))
                throw new IOException(I18n.Diagnostic("SSH receiving folder or free memory is not available.", "e3df2d0095ad"));
        }
        string revision=BroadcastRevision(new{Profile=profile,Service=service.View,service.KeyHash,Link=link.View,Path=path,Directory=directory,
            Source=source,Length=length,request.Modified,request.MaximumBytes});
        return new(new(revision,service.Id,peer.ToString(),path,upload,name,length,request.Modified,request.MaximumBytes,service.Fingerprint,service.Scp?"SCP":"SFTP"),
            service,link,peer,directory,source,profile);
    }
    public static SshFileReview SavedSshFileReview(SshFileRequest request)=>ReviewSshFile(Storage.Read(),request).View;
    public SshFileReview PreviewSshFile(SshFileRequest request){lock(gate)return ReviewSshFile(state,request).View;}
    public SshFileStatus SshFileCurrent(){TvLibrary.Require();lock(gate)return sshFileStatus;}
    public SshFileStatus StartSshFile(SshFileRequest request)
    {
        if(offlineFixture)throw new IOException(I18n.Diagnostic("SSH file transfer is turned off in offline mode.", "ae8d0075cfb5"));
        lock(gate)
        {
            var draft=ReviewSshFile(state,request);
            if(!request.Confirm||request.Revision!=draft.View.Revision)throw new FormatException(I18n.Diagnostic("Confirm the exact SSH file transfer.", "05f60c5a6325"));
            if(sshFileOperation!=null)throw new IOException(I18n.Diagnostic("An SSH file transfer is already running.", "96be77b0927f"));
            var stop=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);stop.CancelAfter(TimeSpan.FromHours(4));
            var operation=new SshFileOperation(Guid.NewGuid().ToString("N"),stop);sshFileOperation=operation;
            sshFileStatus=new(operation.Id,"connecting",draft.View.Profile,draft.View.Name,draft.View.Upload,Total:draft.View.Bytes,Protocol:draft.View.Protocol);
            operation.Work=Task.Run(()=>RunSshFile(operation,draft));return sshFileStatus;
        }
    }
    public bool StopSshFile(SshFileStop request)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm to cancel SSH file transfer.", "dc14ed853569"));
        SshFileOperation? operation;lock(gate)operation=sshFileOperation?.Id==request.Id?sshFileOperation:null;
        if(operation==null)return false;
        try{operation.Stop.Cancel();return true;}catch(ObjectDisposedException){return false;}
    }
    private async Task RunSshFile(SshFileOperation operation,SshFileDraft draft)
    {
        var token=operation.Stop.Token;var started=DateTimeOffset.UtcNow;
        string outcome="failed",action=draft.View.Upload?"offer":"fetch";string? staging=null,remotePart=null,issue=null;
        bool created=false;long bytes=0;LocalSendFileResult? result=null;
        bool Allowed()=>!token.IsCancellationRequested&&SshFileAllowed(draft.Profile,draft.Service,action);
        using var guardStop=CancellationTokenSource.CreateLinkedTokenSource(token);
        async Task Guard()
        {
            try
            {
                while(!guardStop.IsCancellationRequested&&Allowed()&&draft.Link.Available())
                    await Task.Delay(750,guardStop.Token).ConfigureAwait(false);
                if(!guardStop.IsCancellationRequested)await operation.Stop.CancelAsync().ConfigureAwait(false);
            }
            catch(OperationCanceledException){}
        }
        var guard=Guard();
        void Progress(long count)
        {
            bytes=count;lock(gate)if(sshFileOperation==operation)
                sshFileStatus=sshFileStatus with{Bytes=count,State=draft.View.Upload?"sending":"receiving"};
        }
        try
        {
            if(draft.Source is {} source)
            {
                using var file=LocalShareFiles.Open(source.Path);
                if(file.Length!=source.Bytes||File.GetLastWriteTimeUtc(file.Name).Ticks!=source.Modified||
                    LocalShareFiles.SampleSha256(file)!=source.Sample)throw new IOException(I18n.Diagnostic("The checked SSH source file has been changed.", "06b21cacf398"));
                string hash=await SshFileClient.Upload(draft.Service,draft.Link,draft.Peer,draft.View,file,Progress,value=>remotePart=value,Allowed,token)
                    .ConfigureAwait(false);
                outcome="sent";result=new(operation.Id,draft.View.Name,source.Bytes,bytes,outcome,hash);
            }
            else
            {
                string directory=draft.Directory!;
                if(LocalShareFiles.ValidateLocalOutputDirectory(directory)!=directory)throw new IOException(I18n.Diagnostic("SSH reception folder has been changed.", "764e6b80ca75"));
                staging=Path.Combine(directory,".mtdl-ssh-"+operation.Id+".part");string hash;
                await using(var output=new FileStream(staging,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,FileOptions.Asynchronous))
                {
                    created=true;hash=await SshFileClient.Download(draft.Service,draft.Link,draft.Peer,draft.View,output,Progress,Allowed,token).ConfigureAwait(false);
                    await output.FlushAsync(token).ConfigureAwait(false);output.Flush(true);
                }
                if(!Allowed())throw new OperationCanceledException(token);
                result=PublishPrivateReceivedFile(draft.Profile,directory,staging,new(operation.Id,draft.View.Name,bytes,
                    LocalSendProtocol.FileType(draft.View.Name),null),hash,null,draft.Service.Scp?"scp":"sftp",draft.View.Protocol,token);
                staging=null;outcome=result.State;
            }
        }
        catch(OperationCanceledException){outcome="cancelled";issue="SSH file transfer is terminated.";}
        catch(Exception error)when(error is not OutOfMemoryException)
        {
            issue=error is IOException or FormatException?TvLibrary.Title(error.Message,180):
                error is Renci.SshNet.Common.SshAuthenticationException?"SSH application was rejected.":
                "SSH file transfer failed.";
        }
        finally
        {
            await guardStop.CancelAsync().ConfigureAwait(false);await guard.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if(created&&staging!=null)try{File.Delete(staging);}catch(IOException){}catch(UnauthorizedAccessException){}
            if(remotePart!=null)issue=(issue??"SSH file transfer interrupted.")+" Temporary counter office file: "+remotePart;
            var receipt=new SshFileReceipt(operation.Id,draft.View.Upload?"send":"receive",draft.View.Peer,started,DateTimeOffset.UtcNow,outcome,
                result??new(operation.Id,draft.View.Name,draft.View.Bytes??bytes,bytes,outcome),draft.View.Protocol,issue);
            lock(gate)if(sshFileOperation==operation)
            {
                sshFileOperation=null;sshFileStatus=sshFileStatus with{State=outcome,Bytes=bytes,Issue=issue};
                if(!LocalUsers.Locked&&Storage.Root==draft.Profile)_=TrySaveBoundedHistory(state.SshFileHistory,receipt,256,value=>state.SshFileHistory=value);
            }
            operation.Stop.Dispose();
        }
    }
    private async Task FinishSshFiles()
    {
        Task? transfer;lock(gate)transfer=sshFileOperation?.Work;
        if(transfer!=null)await transfer.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }
}
