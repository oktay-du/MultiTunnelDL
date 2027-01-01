namespace MultiTunnelDL.Core;

internal sealed record ObexFtpProfile(string Id,string Name,string Peer,bool Authenticated,string User,string Password)
{
    internal ObexFtpProfileView View=>new(Id,Name,Peer,Authenticated,User,Password.Length>0);
}
public sealed record ObexFtpProfileView(string Id,string Name,string Peer,bool Authenticated,string User,bool HasPassword);
public sealed record ObexFtpProfileRequest(string Name,string Peer,bool Authenticated=true,string? User=null,string? Password=null,string? Id=null,bool Confirm=false);
public sealed record ObexFtpForget(string Id,bool Confirm=false);
public sealed record ObexFtpRow(string Name,bool Directory,long? Bytes,string? Modified,string? Permissions,string? Mime);
public sealed record ObexFtpBrowseRequest(string Profile,string[]? Path=null,bool Confirm=false);
public sealed record ObexFtpDirectory(string Profile,string Revision,string[] Path,ObexFtpRow[] Items);
public sealed record ObexFtpActionRequest(string Profile,string Revision,string Action,string? Name=null,string? Target=null,
    string? Directory=null,string? LocalPath=null,string? Item=null,long MaximumBytes=1073741824,bool DirectPut=false,bool Confirm=false);
public sealed record ObexFtpStatus(string? Id=null,string State="idle",string? Profile=null,string? Name=null,long Bytes=0,long? Total=null,
    string? Sha256=null,string? Issue=null,string? Output=null,bool Tree=false,int FilesCompleted=0,int TotalFiles=0,
    string? CurrentFile=null,string? Staging=null);
public sealed record ObexFtpStop(string Id,bool Confirm=false);
public sealed record ObexFtpReceipt(string Id,string Peer,string Action,string Name,string[] Path,string State,long Bytes,
    string? Sha256,DateTimeOffset Finished,string? Issue=null,LocalSendFileResult[]? Files=null,string? Target=null,string? Staging=null);

public sealed partial class Engine
{
    private sealed record ObexFtpBrowseEntry(string Root,ObexFtpProfile Service,ObexFtpDirectory Directory,DateTimeOffset Until);
    private sealed record ObexFtpDraft(ObexFtpBrowseEntry Browse,ObexFtpActionRequest Request,ObexFtpRow? Row,
        WindowsShareSelection? Source,string? Directory,string Name);
    private sealed class ObexFtpOperation(string id,CancellationTokenSource stop)
    {internal readonly string Id=id;internal readonly CancellationTokenSource Stop=stop;internal Task? Work;}
    private readonly Dictionary<string,ObexFtpBrowseEntry> obexFtpBrowses=new(StringComparer.Ordinal);
    private ObexFtpOperation? obexFtpOperation;
    private ObexFtpStatus obexFtpStatus=new();
    public ObexFtpProfileView[] ObexFtpProfiles(){TvLibrary.Require();lock(gate)return state.ObexFtpProfiles.Select(profile=>profile.View).ToArray();}
    public static ObexFtpProfileView[] SavedObexFtpProfiles(){TvLibrary.Require();return Storage.Read().ObexFtpProfiles.Select(profile=>profile.View).ToArray();}
    public ObexFtpReceipt[] ObexFtpHistory(){TvLibrary.Require();lock(gate)return state.ObexFtpHistory.OrderByDescending(item=>item.Finished).ToArray();}
    public static ObexFtpReceipt[] SavedObexFtpHistory(){TvLibrary.Require();return Storage.Read().ObexFtpHistory.OrderByDescending(item=>item.Finished).ToArray();}
    public ObexFtpProfileView SaveObexFtp(ObexFtpProfileRequest request)
    {
        TvLibrary.Require();
        if(!request.Confirm||request.User?.Any(char.IsControl)==true||request.Password?.Any(char.IsControl)==true||
            request.User?.Length>20||request.Password?.Length>512)
            throw new FormatException(I18n.Diagnostic("Bluetooth file server and confirm access.", "4019a76e916a"));
        string peer=WindowsRfcomm.Format(WindowsRfcomm.Address(request.Peer));
        string name=AirDropProtocol.DisplayName(request.Name,80);
        lock(gate)
        {
            var previous=request.Id==null?null:state.ObexFtpProfiles.FirstOrDefault(profile=>profile.Id==request.Id);
            if(request.Id!=null&&previous==null||previous==null&&state.ObexFtpProfiles.Count>=128)throw new FormatException(I18n.Diagnostic("Bluetooth file server profile is missing or the list is full.", "d9ba5702f403"));
            bool same=previous!=null&&previous.Peer==peer&&previous.Authenticated==request.Authenticated;
            string user=request.User??(same?previous!.User:"");
            string password=request.Password??(same&&user==previous!.User?previous.Password:"");
            if(System.Text.Encoding.UTF8.GetByteCount(user)>20)throw new FormatException(I18n.Diagnostic("The OBEX username shall contain a maximum of 20 UTF-8 bytes.", "27fa3e58fc0f"));
            var profile=new ObexFtpProfile(previous?.Id??Guid.NewGuid().ToString("N"),name,peer,request.Authenticated,user,password);
            var old=state.ObexFtpProfiles;
            state.ObexFtpProfiles=old.Where(item=>item.Id!=profile.Id).Append(profile).ToList();
            try{Storage.Save(state);}catch{state.ObexFtpProfiles=old;throw;}
            foreach(string revision in obexFtpBrowses.Where(entry=>entry.Value.Service.Id==profile.Id).Select(entry=>entry.Key).ToArray())
                obexFtpBrowses.Remove(revision);
            return profile.View;
        }
    }
    public bool ForgetObexFtp(ObexFtpForget request)
    {
        TvLibrary.Require();if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Remove the Bluetooth file server profile.", "684208df670c"));
        lock(gate)
        {
            var old=state.ObexFtpProfiles;if(!old.Any(profile=>profile.Id==request.Id))return false;
            state.ObexFtpProfiles=old.Where(profile=>profile.Id!=request.Id).ToList();
            try{Storage.Save(state);}catch{state.ObexFtpProfiles=old;throw;}
            foreach(string revision in obexFtpBrowses.Where(entry=>entry.Value.Service.Id==request.Id).Select(entry=>entry.Key).ToArray())
                obexFtpBrowses.Remove(revision);
            return true;
        }
    }
    private bool ObexFtpAllowed(string root,ObexFtpProfile service,bool write)
    {
        if(LocalUsers.Locked||Storage.Root!=root||lifetime.IsCancellationRequested)return false;
        lock(gate)return state.ObexFtpProfiles.Contains(service)&&NetworkPermits(state.Settings,"https","fetch")&&
            (!write||NetworkPermits(state.Settings,"https","offer"));
    }
    private static async Task<ObexFtpClient> OpenObexFtp(ObexFtpProfile profile,Func<bool> allowed,CancellationToken token)
    {
        using var connecting=CancellationTokenSource.CreateLinkedTokenSource(token);connecting.CancelAfter(TimeSpan.FromSeconds(60));
        if(!allowed())throw new IOException(I18n.Diagnostic("Bluetooth file server sharing has been revoked.", "4018548c3bd1"));
        var stream=await WindowsRfcomm.Connect(WindowsRfcomm.Address(profile.Peer),RfcommProtocol.ObexFtp,profile.Authenticated,connecting.Token).ConfigureAwait(false);
        var client=new ObexFtpClient(stream,allowed);
        try{await client.Connect(profile,connecting.Token).ConfigureAwait(false);return client;}
        catch{await client.DisposeAsync().ConfigureAwait(false);throw;}
    }
    public async Task<ObexFtpDirectory> BrowseObexFtp(ObexFtpBrowseRequest request,CancellationToken token)
    {
        TvLibrary.Require();if(offlineFixture||!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm Bluetooth folder retrieval.", "9473120fc430"));
        string root=Storage.Root;ObexFtpProfile profile;
        lock(gate)profile=state.ObexFtpProfiles.SingleOrDefault(item=>item.Id==request.Profile)??throw new FormatException(I18n.Diagnostic("Select a Bluetooth file server profile.", "da702004f31c"));
        string[] path=ObexFtpProtocol.Path(request.Path);
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);deadline.CancelAfter(TimeSpan.FromMinutes(2));
        bool Allowed()=>!deadline.IsCancellationRequested&&ObexFtpAllowed(root,profile,false);
        await using var client=await OpenObexFtp(profile,Allowed,deadline.Token).ConfigureAwait(false);
        await client.MoveTo(path,deadline.Token).ConfigureAwait(false);
        var rows=await client.List(deadline.Token).ConfigureAwait(false);
        lock(gate)
        {
            if(!Allowed())throw new IOException(I18n.Diagnostic("Bluetooth file server sharing has been revoked.", "4018548c3bd1"));
            var now=DateTimeOffset.UtcNow;
            foreach(string key in obexFtpBrowses.Where(entry=>entry.Value.Until<=now).Select(entry=>entry.Key).ToArray())obexFtpBrowses.Remove(key);
            if(obexFtpBrowses.Count>=64)obexFtpBrowses.Remove(obexFtpBrowses.MinBy(entry=>entry.Value.Until).Key);
            var view=new ObexFtpDirectory(profile.Id,Guid.NewGuid().ToString("N"),path,rows);
            obexFtpBrowses[view.Revision]=new(root,profile,view,now.AddMinutes(5));return view;
        }
    }
    private ObexFtpDraft ReviewObexFtp(ObexFtpActionRequest request)
    {
        TvLibrary.Require();
        if(!obexFtpBrowses.TryGetValue(request.Revision,out var browse)||browse.Service.Id!=request.Profile||browse.Until<=DateTimeOffset.UtcNow||
            !ObexFtpAllowed(browse.Root,browse.Service,request.Action!="download"))
            throw new FormatException(I18n.Diagnostic("Reload Bluetooth folders and check the release.", "016cce2ed12f"));
        if(request.Action is not ("download" or "upload" or "mkdir" or "delete" or "rename" or "copy")||
            request.MaximumBytes is <1 or >uint.MaxValue||request.DirectPut&&request.Action!="upload")
            throw new FormatException(I18n.Diagnostic("Check Bluetooth file action and file boundary.", "21362420b0a5"));
        ObexFtpRow? row=null;WindowsShareSelection? source=null;string? directory=null;
        string name=ObexFtpProtocol.Segment(request.Name);
        if(request.Action is "download" or "delete" or "rename" or "copy")
        {
            row=browse.Directory.Items.SingleOrDefault(item=>item.Name==name)??throw new FormatException(I18n.Diagnostic("Select a visible Bluetooth object.", "720290a3b063"));
        }
        if(request.Action=="download")
        {
            if(row!.Directory||row.Bytes>request.MaximumBytes||request.Directory==null||request.LocalPath!=null||request.Item!=null)
                throw new FormatException(I18n.Diagnostic("Select a single Bluetooth file and its receiving folder.", "341e0027ad40"));
            directory=LocalShareFiles.ValidateLocalOutputDirectory(request.Directory);
            long space=row.Bytes??Math.Min(request.MaximumBytes,32*1024*1024L);
            if(!Directory.Exists(directory)||new DriveInfo(Path.GetPathRoot(directory)!).AvailableFreeSpace<space)
                throw new IOException(I18n.Diagnostic("Receiving folder or free memory is not available.", "7582ac3bc7d2"));
            _=LocalSendProtocol.FileName(name);
        }
        if(request.Action=="upload")
        {
            if((request.LocalPath==null)==(request.Item==null))throw new FormatException(I18n.Diagnostic("Select a local file or library title.", "91b713ea3151"));
            source=ReviewWindowsShare(state,new(request.Item==null?null:[request.Item],request.LocalPath==null?null:[request.LocalPath])).Files.Single();
            if(source.Bytes>request.MaximumBytes||source.Bytes>uint.MaxValue)throw new FormatException(I18n.Diagnostic("Bluetooth upload exceeds the file limit.", "fe12f8a9287b"));
        }
        if(request.Action is "rename" or "copy")_=ObexFtpProtocol.Segment(request.Target);
        return new(browse,request,row,source,directory,name);
    }
    public ObexFtpStatus StartObexFtp(ObexFtpActionRequest request)
    {
        if(offlineFixture||!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the specific Bluetooth file action.", "5515b57243b8"));
        lock(gate)
        {
            var draft=ReviewObexFtp(request);
            if(obexFtpOperation!=null)throw new IOException(I18n.Diagnostic("A Bluetooth file server action is already running.", "daa80e10e904"));
            var stop=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);stop.CancelAfter(TimeSpan.FromHours(4));
            var operation=new ObexFtpOperation(Guid.NewGuid().ToString("N"),stop);
            obexFtpBrowses.Remove(request.Revision);obexFtpOperation=operation;
            obexFtpStatus=new(operation.Id,"connecting",request.Profile,draft.Name,Total:draft.Row?.Bytes??draft.Source?.Bytes);
            operation.Work=Task.Run(()=>RunObexFtp(operation,draft));return obexFtpStatus;
        }
    }
    public ObexFtpStatus ObexFtpCurrent(){TvLibrary.Require();lock(gate)return obexFtpStatus;}
    public bool StopObexFtp(ObexFtpStop request)
    {
        TvLibrary.Require();if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm Bluetooth cancel file action.", "eb96649ab336"));
        ObexFtpOperation? operation;lock(gate)operation=obexFtpOperation?.Id==request.Id?obexFtpOperation:null;
        if(operation==null)return false;
        try{operation.Stop.Cancel();return true;}catch(ObjectDisposedException){return false;}
    }
    private async Task RunObexFtp(ObexFtpOperation operation,ObexFtpDraft draft)
    {
        var token=operation.Stop.Token;string stage="failed";string? issue=null,hash=null,output=null,staging=null,remoteTemporary=null;
        bool Allowed()=>!token.IsCancellationRequested&&ObexFtpAllowed(draft.Browse.Root,draft.Browse.Service,draft.Request.Action!="download");
        void Progress(string stage,long bytes,long? total)
        {
            lock(gate)if(obexFtpOperation==operation)obexFtpStatus=obexFtpStatus with{State=stage,Bytes=bytes,Total=total};
        }
        try
        {
            await using var client=await OpenObexFtp(draft.Browse.Service,Allowed,token).ConfigureAwait(false);
            await client.MoveTo(draft.Browse.Directory.Path,token).ConfigureAwait(false);
            var current=await client.List(token).ConfigureAwait(false);
            if(draft.Row!=null&&!current.Contains(draft.Row))throw new IOException("The selected Bluetooth object has been changed.");
            if(!Allowed())throw new IOException(I18n.Diagnostic("Bluetooth file server sharing has been revoked.", "4018548c3bd1"));
            void Unoccupied(string value)
            {if(current.Any(row=>string.Equals(row.Name,value,StringComparison.OrdinalIgnoreCase)))throw new IOException("The Bluetooth target already exists.");}
            switch(draft.Request.Action)
            {
                case "download":
                {
                    string directory=draft.Directory!;
                    if(LocalShareFiles.ValidateLocalOutputDirectory(directory)!=directory)throw new IOException(I18n.Diagnostic("Receiving folder has been changed.", "3bd53185b1d0"));
                    staging=Path.Combine(directory,".mtdl-obexftp-"+operation.Id+".part");
                    var drive=new DriveInfo(Path.GetPathRoot(directory)!);
                    (long Bytes,string Hash) result;
                    await using(var file=new FileStream(staging,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,FileOptions.Asynchronous))
                    {
                        result=await client.Download(draft.Name,file,draft.Request.MaximumBytes,draft.Row?.Bytes,(bytes,total)=>
                        {
                            if(drive.AvailableFreeSpace<Math.Min(1048576,Math.Max(0,draft.Request.MaximumBytes-bytes)))
                                throw new IOException(I18n.Diagnostic("Too little free memory for the Bluetooth file.", "ee0e216be0bd"));
                            Progress("downloading",bytes,total);
                        },token).ConfigureAwait(false);
                        await file.FlushAsync(token).ConfigureAwait(false);file.Flush(true);
                    }
                    if(!Allowed())throw new IOException(I18n.Diagnostic("Bluetooth file server sharing has been revoked.", "4018548c3bd1"));
                    hash=result.Hash;
                    var receipt=PublishPrivateReceivedFile(draft.Browse.Root,directory,staging,
                        new(operation.Id,draft.Name,result.Bytes,draft.Row?.Mime??LocalSendProtocol.FileType(draft.Name),null),
                        result.Hash,null,"obex-ftp","Bluetooth OBEX FTP",token);
                    output=Path.Combine(directory,receipt.Name);staging=null;break;
                }
                case "upload":
                {
                    var source=draft.Source!;
                    if(!draft.Request.DirectPut)Unoccupied(draft.Name);
                    using var file=LocalShareFiles.Open(source.Path);
                    if(file.Length!=source.Bytes||File.GetLastWriteTimeUtc(file.Name).Ticks!=source.Modified||LocalShareFiles.SampleSha256(file)!=source.Sample)
                        throw new IOException(I18n.Diagnostic("The confirmed local file has been changed.", "65088992f6ee"));
                    file.Position=0;
                    string name=draft.Request.DirectPut?draft.Name:".mtdl-"+operation.Id+".part";
                    if(!draft.Request.DirectPut){Unoccupied(name);remoteTemporary=name;}
                    try
                    {
                        hash=await client.Upload(name,file,source.Bytes,bytes=>Progress("uploading",bytes,source.Bytes),token).ConfigureAwait(false);
                        if(!Allowed())throw new IOException(I18n.Diagnostic("Bluetooth file server sharing has been revoked.", "4018548c3bd1"));
                        var verified=await client.Download(name,Stream.Null,source.Bytes,source.Bytes,
                            (bytes,total)=>Progress("verifying",bytes,total),token).ConfigureAwait(false);
                        if(verified.Hash!=hash||verified.Bytes!=source.Bytes)throw new IOException(I18n.Diagnostic("Bluetooth upload does not match the source byte-like.", "901410bea119"));
                        if(!draft.Request.DirectPut)
                        {
                            var after=await client.List(token).ConfigureAwait(false);
                            if(after.Any(row=>string.Equals(row.Name,draft.Name,StringComparison.OrdinalIgnoreCase)))throw new IOException("The Bluetooth target has now been taken.");
                            await client.Rename(name,draft.Name,false,token).ConfigureAwait(false);remoteTemporary=null;
                        }
                    }
                    catch
                    {
                        if(remoteTemporary!=null&&Allowed())
                        {
                            using var cleanup=new CancellationTokenSource(TimeSpan.FromSeconds(10));
                            try{await client.Abort(cleanup.Token).ConfigureAwait(false);await client.Delete(remoteTemporary,cleanup.Token).ConfigureAwait(false);remoteTemporary=null;}
                            catch(Exception error)when(error is IOException or OperationCanceledException){}
                        }
                        throw;
                    }
                    break;
                }
                case "mkdir":Unoccupied(draft.Name);await client.CreateFolder(draft.Name,token).ConfigureAwait(false);break;
                case "delete":
                    if(draft.Row!.Directory)
                    {
                        await client.MoveTo([..draft.Browse.Directory.Path,draft.Name],token).ConfigureAwait(false);
                        if((await client.List(token).ConfigureAwait(false)).Length!=0)throw new IOException(I18n.Diagnostic("The Bluetooth folder still contains files.", "a5cd80782e9e"));
                        await client.MoveTo(draft.Browse.Directory.Path,token).ConfigureAwait(false);
                    }
                    await client.Delete(draft.Name,token).ConfigureAwait(false);break;
                case "rename":case "copy":
                    Unoccupied(draft.Request.Target!);
                    await client.Rename(draft.Name,draft.Request.Target!,draft.Request.Action=="copy",token).ConfigureAwait(false);break;
            }
            stage="completed";
        }
        catch(OperationCanceledException){stage="cancelled";issue="Bluetooth file action has ended.";}
        catch(Exception error)when(error is not OutOfMemoryException){issue=TvLibrary.Title(error.Message,180);}
        finally
        {
            if(remoteTemporary!=null)issue=(issue??"")+" Temporary Bluetooth object: "+remoteTemporary;
            try{if(staging!=null&&File.Exists(staging))File.Delete(staging);}catch(IOException){}catch(UnauthorizedAccessException){}
            lock(gate)if(obexFtpOperation==operation)
            {
                obexFtpStatus=obexFtpStatus with{State=stage,Issue=issue,Sha256=hash,Output=output};obexFtpOperation=null;
                if(!LocalUsers.Locked&&Storage.Root==draft.Browse.Root)
                {
                    var receipt=new ObexFtpReceipt(operation.Id,draft.Browse.Service.Peer,draft.Request.Action,draft.Name,draft.Browse.Directory.Path,
                        stage,obexFtpStatus.Bytes,hash,DateTimeOffset.UtcNow,issue);
                    _=TrySaveBoundedHistory(state.ObexFtpHistory,receipt,128,value=>state.ObexFtpHistory=value);
                }
            }
            operation.Stop.Dispose();
        }
    }
    private async Task FinishObexFtp()
    {
        Task? task;lock(gate){task=obexFtpOperation?.Work;obexFtpBrowses.Clear();}
        if(task!=null)await task.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }
}
