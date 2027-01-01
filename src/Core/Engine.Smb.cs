using System.Net;

namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    private sealed record SmbDraft(SmbFileReview View,SmbProfile Service,LocalLink Link,IPAddress Peer,string? Directory,
        WindowsShareSelection? Source,string Profile,SmbProfile[] DfsTargets);
    private sealed class SmbOperation(string id,CancellationTokenSource stop)
    {
        internal readonly string Id=id;
        internal readonly CancellationTokenSource Stop=stop;
        internal Task? Work;
    }
    private SmbOperation? smbOperation;
    private SmbFileStatus smbStatus=new();
    public SmbProfileView[] SmbProfiles(){TvLibrary.Require();lock(gate)return state.SmbProfiles.Select(item=>item.View).ToArray();}
    public static SmbProfileView[] SavedSmbProfiles(){TvLibrary.Require();return Storage.Read().SmbProfiles.Select(item=>item.View).ToArray();}
    public SmbReceipt[] SmbHistory(){TvLibrary.Require();lock(gate)return state.SmbHistory.OrderByDescending(item=>item.Finished).ToArray();}
    public static SmbReceipt[] SavedSmbHistory(){TvLibrary.Require();return Storage.Read().SmbHistory.OrderByDescending(item=>item.Finished).ToArray();}
    public async Task<SmbProbeResult> ProbeSmb(SmbProbeRequest request,CancellationToken token)
    {
        TvLibrary.Require();
        if(offlineFixture || !request.Confirm || request.Port is <1 or >65535)throw new FormatException(I18n.Diagnostic("Confirm the individual SMB protocol query.", "6513b5fcda2f"));
        RequireNetworkAction("https","fetch");string profile=Storage.Root;
        var link=LocalLink.Select(request.Adapter,request.AdapterId);var peer=link.Peer(request.Peer);
        using var owner=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        var result=await SmbSession.Probe(link,peer,request.Port,request.AllowLegacy,()=>!LocalUsers.Locked && Storage.Root==profile &&
            AllowsNetworkAction("https","fetch"),owner.Token).ConfigureAwait(false);
        return new(result.Version,result.Server,result.Encryption,(int)result.ReadSize,(int)result.WriteSize,(int)result.TransactionSize,result.Multichannel);
    }
    public SmbProfileView SaveSmbProfile(SmbProfileRequest request)
    {
        TvLibrary.Require();
        if(!request.Confirm || request.Port is <1 or >65535 || request.User==null||request.User.Length>256 ||
            request.User.Any(char.IsControl) || request.Domain==null||request.Domain.Length>256 || request.Domain.Any(char.IsControl) ||
            request.Password?.Length>4096 || request.Password?.Contains('\0')==true || request.ServerId==Guid.Empty)
            throw new FormatException(I18n.Diagnostic("Check SMB profile and login data.", "aace0ed85fe8"));
        var link=LocalLink.Select(request.Adapter,request.AdapterId);var peer=link.Peer(request.Peer);
        string name=AirDropProtocol.DisplayName(request.Name,80),server=SmbClient.ServerName(peer,request.Server);
        string share=LocalSendProtocol.FileName(request.Share),root=SmbClient.PathName(request.Root);
        lock(gate)
        {
            var old=state.SmbProfiles;var previous=request.Id==null?null:old.FirstOrDefault(item=>item.Id==request.Id);
            if(request.Id!=null && previous==null || previous==null && old.Count>=64)
                throw new FormatException(I18n.Diagnostic("SMB profile is not available or the list is full.", "b96c5273f36d"));
            string authentication=request.Authentication??previous?.Authentication??"ntlm";
            if(authentication is not ("ntlm" or "kerberos-account" or "kerberos-current"))
                throw new FormatException(I18n.Diagnostic("Select the SMB account type.", "081ced940955"));
            bool kerberos=authentication!="ntlm",current=authentication=="kerberos-current";
            bool windowsAuth=kerberos&&(request.AllowWindowsAuthentication??(previous?.Authentication==authentication?
                previous.AllowWindowsAuthentication:false));
            if(kerberos&&(!windowsAuth||string.IsNullOrWhiteSpace(request.Server)&&previous==null||System.Net.IPAddress.TryParse(server,out _)||
                server.EndsWith(".ipv6-literal.net",StringComparison.OrdinalIgnoreCase)))
                throw new FormatException(I18n.Diagnostic("Kerberos requires a service name and the explicit release of the Windows domain login.", "4fdc7c2fddd5"));
            if(!current&&string.IsNullOrWhiteSpace(request.User))throw new FormatException(I18n.Diagnostic("Enter an SMB account.", "91cfbdb7a111"));
            string user=current?"":request.User,domain=current?"":request.Domain;
            bool same=previous!=null && previous.Peer==peer.ToString() && previous.Port==request.Port &&
                previous.Server==server && previous.User==user && previous.Domain==domain&&previous.Authentication==authentication;
            string password=current?"":request.Password??(same?previous!.Secret:"");
            if(!current&&password.Length==0)throw new FormatException(I18n.Diagnostic("Provide an SMB account password.", "cfcafcbc6781"));
            bool sameNamespace=previous!=null&&previous.Peer==peer.ToString()&&previous.Port==request.Port&&
                previous.Server==server&&previous.Share==share&&previous.Root==root&&previous.AdapterId==link.View.Id&&
                previous.Adapter==link.View.Address;
            var targets=request.DfsTargetProfiles??(sameNamespace?previous!.DfsTargetProfiles:null)??[];
            if(targets.Length>8||targets.Distinct(StringComparer.Ordinal).Count()!=targets.Length||
                targets.Any(id=>id==previous?.Id||!old.Any(item=>item.Id==id)))
                throw new FormatException(I18n.Diagnostic("Select up to eight other stored SMB target profiles for DFS.", "a97d2e81965d"));
            var mainRoute=new SmbChannelRoute(link.View.Address,peer.ToString(),request.Port,link.View.Id);
            SmbChannelRoute[] routes=request.ChannelRoutes!=null?NormalizeSmbChannels(request.ChannelRoutes,mainRoute,previous?.ChannelRoutes):
                sameNamespace&&previous!.Authentication==authentication?previous.ChannelRoutes??[]:[];
            var updated=new SmbProfile(previous?.Id??Guid.NewGuid().ToString("N"),name,link.View.Address,link.View.Id,peer.ToString(),
                request.Port,server,share,root,user,domain,password,request.RequireEncryption,request.AllowLegacy,
                request.ServerId??(same?previous!.ServerId:null),targets.ToArray(),authentication,windowsAuth,routes.ToArray());
            bool sameTarget=sameNamespace&&previous!.ServerId==updated.ServerId&&previous.RequireEncryption==updated.RequireEncryption&&
                previous.AllowLegacy==updated.AllowLegacy&&previous.Authentication==updated.Authentication&&
                previous.AllowWindowsAuthentication==updated.AllowWindowsAuthentication;
            state.SmbProfiles=old.Where(item=>item.Id!=updated.Id).Select(item=>!sameTarget&&previous!=null&&
                item.DfsTargetProfiles?.Contains(updated.Id)==true?item with{DfsTargetProfiles=item.DfsTargetProfiles.Where(id=>id!=updated.Id).ToArray()}:item)
                .Append(updated).ToList();
            try{Storage.Save(state);return updated.View;}catch{state.SmbProfiles=old;throw;}
        }
    }
    public bool ForgetSmbProfile(SmbForget request)
    {
        TvLibrary.Require();if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Remove SMB profile.", "8f4781d51f8a"));
        lock(gate)
        {
            var old=state.SmbProfiles;if(!old.Any(item=>item.Id==request.Id))return false;
            state.SmbProfiles=old.Where(item=>item.Id!=request.Id).Select(item=>item.DfsTargetProfiles?.Contains(request.Id)==true?
                item with{DfsTargetProfiles=item.DfsTargetProfiles.Where(id=>id!=request.Id).ToArray()}:item).ToList();
            try{Storage.Save(state);return true;}catch{state.SmbProfiles=old;throw;}
        }
    }
    private bool SmbAllowed(string profile,SmbProfile service,string action)
    {
        if(LocalUsers.Locked || Storage.Root!=profile || lifetime.IsCancellationRequested || !AllowsNetworkAction("https",action))return false;
        lock(gate)return state.SmbProfiles.Contains(service);
    }
    private static SmbProfile[] SmbApprovedTargets(State state,SmbProfile service)=>
        (service.DfsTargetProfiles??[]).Select(id=>state.SmbProfiles.FirstOrDefault(item=>item.Id==id&&item.Id!=service.Id))
            .OfType<SmbProfile>().Take(8).ToArray();
    private static SmbChannelRoute[] NormalizeSmbChannels(SmbChannelRoute[] routes,SmbChannelRoute primary,SmbChannelRoute[]? previous)
    {
        if(routes.Length>3)throw new FormatException(I18n.Diagnostic("Select up to three additional SMB channels.", "305bbb066cc9"));
        var result=new List<SmbChannelRoute>();
        foreach(var route in routes)
        {
            if(route.Port is <1 or >65535)throw new FormatException(I18n.Diagnostic("Check SMB channel port.", "2a1736a38295"));
            SmbChannelRoute normalized;
            if(previous?.Contains(route)==true)normalized=route;
            else
            {
                var link=LocalLink.Select(route.Adapter,route.AdapterId);var peer=link.Peer(route.Peer);
                normalized=new(link.View.Address,peer.ToString(),route.Port,link.View.Id);
            }
            if(normalized==primary||result.Contains(normalized))throw new FormatException("Select the same SMB channel only once.");
            result.Add(normalized);
        }
        return result.ToArray();
    }
    private static SmbChannelPolicyReview ReviewSmbChannels(State state,SmbChannelPolicyRequest request)
    {
        TvLibrary.Require();
        var profile=state.SmbProfiles.FirstOrDefault(item=>item.Id==request.Profile)??throw new FormatException(I18n.Diagnostic("Select SMB profile.", "abc82169c5d8"));
        var primary=new SmbChannelRoute(profile.Adapter,profile.Peer,profile.Port,profile.AdapterId);
        var routes=request.Routes==null?profile.ChannelRoutes??[]:NormalizeSmbChannels(request.Routes,primary,profile.ChannelRoutes);
        string revision=BroadcastRevision(new{Profile=Storage.Root,Service=profile.View,Routes=routes});
        return new(revision,profile.View,routes.ToArray());
    }
    public static SmbChannelPolicyReview SavedSmbChannels(SmbChannelPolicyRequest request)=>ReviewSmbChannels(Storage.Read(),request);
    public SmbChannelPolicyReview PreviewSmbChannels(SmbChannelPolicyRequest request)
    {lock(gate)return ReviewSmbChannels(state,request);}
    public SmbProfileView SaveSmbChannels(SmbChannelPolicyRequest request)
    {
        lock(gate)
        {
            var review=ReviewSmbChannels(state,request);
            if(!request.Confirm||request.Revision!=review.Revision)throw new FormatException(I18n.Diagnostic("Check and confirm the exact SMB channel list.", "7c2d9f845757"));
            var old=state.SmbProfiles;
            var profile=old.Single(item=>item.Id==review.Profile.Id) with{ChannelRoutes=review.Routes.ToArray()};
            state.SmbProfiles=old.Select(item=>item.Id==profile.Id?profile:item).ToList();
            try{Storage.Save(state);return profile.View;}catch{state.SmbProfiles=old;throw;}
        }
    }
    private static SmbDfsPolicyReview ReviewSmbDfsPolicy(State state,SmbDfsPolicyRequest request)
    {
        TvLibrary.Require();
        var service=state.SmbProfiles.FirstOrDefault(item=>item.Id==request.Profile)??throw new FormatException(I18n.Diagnostic("Select SMB namespace.", "cbe274fa758d"));
        var ids=request.Targets??service.DfsTargetProfiles??[];
        if(ids.Length>8||ids.Distinct(StringComparer.Ordinal).Count()!=ids.Length||ids.Any(id=>id==service.Id))
            throw new FormatException(I18n.Diagnostic("Select up to eight different SMB target profiles.", "dd5cc80ccac8"));
        var targets=ids.Select(id=>state.SmbProfiles.FirstOrDefault(item=>item.Id==id)??
            throw new FormatException(I18n.Diagnostic("A selected SMB target profile is no longer stored.", "d58949ea16a9"))).Select(item=>item.View).ToArray();
        string revision=BroadcastRevision(new{Profile=Storage.Root,Namespace=service.View,Targets=targets});
        return new(revision,service.View,targets);
    }
    public static SmbDfsPolicyReview SavedSmbDfsPolicy(SmbDfsPolicyRequest request)=>ReviewSmbDfsPolicy(Storage.Read(),request);
    public SmbDfsPolicyReview PreviewSmbDfsPolicy(SmbDfsPolicyRequest request)
    {lock(gate)return ReviewSmbDfsPolicy(state,request);}
    public SmbProfileView SaveSmbDfsPolicy(SmbDfsPolicyRequest request)
    {
        lock(gate)
        {
            var review=ReviewSmbDfsPolicy(state,request);
            if(!request.Confirm||request.Revision!=review.Revision)
                throw new FormatException(I18n.Diagnostic("Check and confirm the exact DFS destination list.", "db360c609795"));
            var old=state.SmbProfiles;
            var service=old.Single(item=>item.Id==review.Namespace.Id) with{DfsTargetProfiles=review.Targets.Select(item=>item.Id).ToArray()};
            state.SmbProfiles=old.Select(item=>item.Id==service.Id?service:item).ToList();
            try{Storage.Save(state);return service.View;}catch{state.SmbProfiles=old;throw;}
        }
    }
    public async Task<SmbDirectory> ListSmb(SmbListRequest request,CancellationToken token)
    {
        TvLibrary.Require();
        if(offlineFixture || !request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm SMB folder retrieval.", "00ee3596291e"));
        RequireNetworkAction("https","fetch");string profile=Storage.Root;SmbProfile service;SmbProfile[] targets;
        lock(gate)
        {
            service=state.SmbProfiles.FirstOrDefault(item=>item.Id==request.Profile)??throw new FormatException(I18n.Diagnostic("Select the saved SMB profile.", "8c0568289554"));
            targets=SmbApprovedTargets(state,service);
        }
        var link=LocalLink.Select(service.Adapter,service.AdapterId);var peer=link.Peer(service.Peer);
        string path=SmbClient.Resource(service,request.Path??service.Root);
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        await using var resolved=await SmbDfsAccess.Open(service,link,peer,targets,path,true,false,
            candidate=>SmbAllowed(profile,candidate,"fetch"),stop.Token).ConfigureAwait(false);
        return await SmbClient.List(resolved.Session,resolved.Path,path,resolved.Opened,resolved.Chain,resolved.Allowed,stop.Token).ConfigureAwait(false);
    }
    public async Task<SmbDfsResult> SmbDfsReferrals(SmbDfsRequest request,CancellationToken token)
    {
        TvLibrary.Require();
        if(offlineFixture||!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm DFS destination query.", "368e2842dab8"));
        RequireNetworkAction("https","fetch");string profile=Storage.Root;SmbProfile service;
        lock(gate)service=state.SmbProfiles.FirstOrDefault(item=>item.Id==request.Profile)??throw new FormatException(I18n.Diagnostic("Select SMB release.", "3e1f3961b88b"));
        var link=LocalLink.Select(service.Adapter,service.AdapterId);var peer=link.Peer(service.Peer);
        string path=SmbClient.Resource(service,request.Path??service.Root);
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        bool Allowed()=>SmbAllowed(profile,service,"fetch")&&link.Available();
        return await SmbDfsAccess.Query(service,link,peer,path,service.RequireEncryption,service.AllowLegacy,Allowed,stop.Token).ConfigureAwait(false);
    }
    private static SmbDraft ReviewSmb(State state,SmbFileRequest request)
    {
        TvLibrary.Require();string profile=Storage.Root;
        var service=state.SmbProfiles.FirstOrDefault(item=>item.Id==request.Profile)??throw new FormatException(I18n.Diagnostic("Select the saved SMB profile.", "8c0568289554"));
        var link=LocalLink.Select(service.Adapter,service.AdapterId);var peer=link.Peer(service.Peer);
        bool upload=request.Item!=null || request.LocalPath!=null;
        if(upload && request.Item!=null && request.LocalPath!=null || upload && request.Directory!=null ||
            request.MaximumBytes is <1 or >1099511627776 || request.Bytes<0 || request.Bytes>request.MaximumBytes)
            throw new FormatException(I18n.Diagnostic("Check SMB file selection or size limit.", "21e11d40963a"));
        if(!NetworkPermits(state.Settings,"https",upload?"offer":"fetch"))throw new IOException(I18n.Diagnostic("SMB file connections are locked in the network functions.", "3dc9cf23850d"));
        string path=SmbClient.Resource(service,request.Path);
        if(path.Length==0 || path.Equals(service.Root,StringComparison.OrdinalIgnoreCase))throw new FormatException("Select a single SMB file.");
        string name=path.Split('/')[^1];string? directory=null;
        WindowsShareSelection? source=null;long? length=request.Bytes;
        if(upload)
        {
            source=ReviewWindowsShare(state,new(request.Item==null?[]:[request.Item],request.LocalPath==null?[]:[request.LocalPath])).Files.Single();
            length=source.Bytes;if(length>request.MaximumBytes)throw new FormatException(I18n.Diagnostic("The SMB file exceeds the size limit.", "5ec4d08b973d"));
        }
        else
        {
            directory=LocalShareFiles.ValidateLocalOutputDirectory(request.Directory??"");
            if(!Directory.Exists(directory) || new DriveInfo(Path.GetPathRoot(directory)!).AvailableFreeSpace<(length??request.MaximumBytes))
                throw new IOException(I18n.Diagnostic("SMB destination folder or free memory is not available.", "eb148b46dc20"));
        }
        var targets=SmbApprovedTargets(state,service);var views=targets.Select(item=>item.View).ToArray();
        string revision=BroadcastRevision(new{Profile=profile,Service=service.View,DfsTargets=views,Link=link.View,Path=path,Directory=directory,Source=source,
            Length=length,request.Modified,request.MaximumBytes});
        return new(new(revision,service.Id,peer.ToString(),service.Share,path,upload,name,length,request.Modified,request.MaximumBytes,
            service.RequireEncryption,service.AllowLegacy,views,service.ChannelRoutes?.ToArray()),service,link,peer,directory,source,profile,targets);
    }
    public static SmbFileReview SavedSmbReview(SmbFileRequest request)=>ReviewSmb(Storage.Read(),request).View;
    public SmbFileReview PreviewSmb(SmbFileRequest request){lock(gate)return ReviewSmb(state,request).View;}
    public SmbFileStatus SmbCurrent(){TvLibrary.Require();lock(gate)return smbStatus;}
    public SmbFileStatus StartSmb(SmbFileRequest request)
    {
        if(offlineFixture)throw new IOException(I18n.Diagnostic("SMB is turned off in offline mode.", "8ddd133c2d04"));
        lock(gate)
        {
            var draft=ReviewSmb(state,request);
            if(!request.Confirm || request.Revision!=draft.View.Revision)throw new FormatException(I18n.Diagnostic("Confirm the exact SMB file transfer.", "c4c8a5b936bc"));
            if(smbOperation!=null)throw new IOException(I18n.Diagnostic("An SMB file transfer is already running.", "865e13ec11b3"));
            var stop=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);stop.CancelAfter(TimeSpan.FromHours(4));
            var operation=new SmbOperation(Guid.NewGuid().ToString("N"),stop);smbOperation=operation;
            smbStatus=new(operation.Id,"connecting",draft.View.Profile,draft.View.Name,draft.View.Upload,Total:draft.View.Bytes);
            operation.Work=Task.Run(()=>RunSmb(operation,draft));return smbStatus;
        }
    }
    public bool StopSmb(SmbStop request)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm to cancel SMB file transfer.", "8f3a78cdea88"));
        SmbOperation? operation;lock(gate)operation=smbOperation?.Id==request.Id?smbOperation:null;
        if(operation==null)return false;
        try{operation.Stop.Cancel();return true;}catch(ObjectDisposedException){return false;}
    }
    private async Task RunSmb(SmbOperation operation,SmbDraft draft)
    {
        var token=operation.Stop.Token;var started=DateTimeOffset.UtcNow;
        string outcome="failed",action=draft.View.Upload?"offer":"fetch";string? staging=null,remotePart=null,issue=null,dialect=null,security=null,authentication=null;
        bool created=false;long bytes=0;LocalSendFileResult? result=null;
        bool Allowed()=>!token.IsCancellationRequested && SmbAllowed(draft.Profile,draft.Service,action);
        Func<bool>? actualRoute=null;
        SmbResolvedTarget[]? resolvedTargets=null;
        Func<SmbChannelView[]>? channelViews=null;
        SmbChannelView[]? channelUsage=null;
        using var guardStop=CancellationTokenSource.CreateLinkedTokenSource(token);
        async Task Guard()
        {
            try
            {
                while(!guardStop.IsCancellationRequested && Allowed() && (Volatile.Read(ref actualRoute)?.Invoke()??true))
                    await Task.Delay(750,guardStop.Token).ConfigureAwait(false);
                if(!guardStop.IsCancellationRequested)await operation.Stop.CancelAsync().ConfigureAwait(false);
            }
            catch(OperationCanceledException){}
        }
        var guard=Guard();
        void Progress(long count)
        {
            bytes=count;channelUsage=channelViews?.Invoke();
            lock(gate)if(smbOperation==operation)smbStatus=smbStatus with{Bytes=count,State=draft.View.Upload?"sending":"receiving",Channels=channelUsage};
        }
        try
        {
            await using var resolved=await SmbDfsAccess.Open(draft.Service,draft.Link,draft.Peer,draft.DfsTargets,draft.View.Path,
                false,draft.View.Upload,candidate=>SmbAllowed(draft.Profile,candidate,action),token).ConfigureAwait(false);
            Volatile.Write(ref actualRoute,resolved.Allowed);resolvedTargets=resolved.Chain;
            var session=resolved.Session;
            channelViews=session.ChannelViews;channelUsage=channelViews();
            var targetReview=draft.View with{Peer=resolved.Target.Peer,Share=resolved.Target.Share,Path=resolved.Path};
            dialect=session.Negotiated.Version;security=session.Security;authentication=session.Authentication;
            lock(gate)if(smbOperation==operation)smbStatus=smbStatus with{Dialect=dialect,Security=security,Target=resolved.Target,
                Authentication=authentication,Channels=channelUsage};
            if(draft.Source is {} source)
            {
                using var file=LocalShareFiles.Open(source.Path);
                if(file.Length!=source.Bytes || File.GetLastWriteTimeUtc(file.Name).Ticks!=source.Modified ||
                    LocalShareFiles.SampleSha256(file)!=source.Sample)throw new IOException(I18n.Diagnostic("The checked SMB source file has been changed.", "1700566c50ae"));
                string hash=await SmbClient.Upload(session,targetReview,file,Progress,value=>remotePart=value,resolved.Allowed,token).ConfigureAwait(false);
                outcome="sent";result=new(operation.Id,draft.View.Name,source.Bytes,bytes,outcome,hash);
            }
            else
            {
                string directory=draft.Directory!;
                if(LocalShareFiles.ValidateLocalOutputDirectory(directory)!=directory)throw new IOException(I18n.Diagnostic("SMB reception folder has been changed.", "ef34e1040600"));
                staging=Path.Combine(directory,".mtdl-smb-"+operation.Id+".part");string hash;
                await using(var output=new FileStream(staging,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,FileOptions.Asynchronous))
                {
                    created=true;hash=await SmbClient.Download(session,targetReview,output,Progress,token,resolved.Opened).ConfigureAwait(false);
                    await output.FlushAsync(token).ConfigureAwait(false);output.Flush(true);
                }
                if(!Allowed()||!resolved.Allowed())throw new OperationCanceledException(token);
                result=PublishPrivateReceivedFile(draft.Profile,directory,staging,new(operation.Id,draft.View.Name,bytes,
                    LocalSendProtocol.FileType(draft.View.Name),null),hash,null,"smb","SMB",token);
                staging=null;outcome=result.State;
            }
        }
        catch(OperationCanceledException){outcome="cancelled";issue="SMB file transfer is terminated.";}
        catch(Exception error)when(error is not OutOfMemoryException){issue=error is IOException or FormatException?
            TvLibrary.Title(error.Message,180):"SMB file transfer failed.";}
        finally
        {
            await guardStop.CancelAsync().ConfigureAwait(false);await guard.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if(created && staging!=null)try{File.Delete(staging);}catch(IOException){}catch(UnauthorizedAccessException){}
            if(remotePart!=null)issue=(issue??"SMB file transfer interrupted.")+" Temporary counter office file: "+remotePart;
            var finalTarget=resolvedTargets?.LastOrDefault();
            channelUsage=channelViews?.Invoke()??channelUsage;
            var receipt=new SmbReceipt(operation.Id,draft.View.Upload?"send":"receive",finalTarget?.Peer??draft.View.Peer,
                finalTarget?.Share??draft.View.Share,started,DateTimeOffset.UtcNow,
                outcome,result??new(operation.Id,draft.View.Name,draft.View.Bytes??bytes,bytes,outcome),dialect,security,issue,resolvedTargets,authentication,channelUsage);
            lock(gate)if(smbOperation==operation)
            {
                smbOperation=null;smbStatus=smbStatus with{State=outcome,Bytes=bytes,Issue=issue,Channels=channelUsage};
                if(!LocalUsers.Locked && Storage.Root==draft.Profile)
                    _=TrySaveBoundedHistory(state.SmbHistory,receipt,256,value=>state.SmbHistory=value);
            }
            operation.Stop.Dispose();
        }
    }
    private async Task FinishSmb()
    {
        Task? transfer;lock(gate)transfer=smbOperation?.Work;
        if(transfer!=null)await transfer.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }
}
