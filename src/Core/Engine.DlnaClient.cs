namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    private sealed record DlnaClientEntry(string Root,DlnaClientLibrary Library,DateTimeOffset Until,string? SavedId=null);
    private sealed record DlnaClientRevision(DlnaClientEntry Entry,DlnaClientBrowse Request,DlnaClientPage Page,DateTimeOffset Until);
    private readonly Dictionary<string,DlnaClientEntry> dlnaClientLibraries=new(StringComparer.Ordinal);
    private readonly Dictionary<string,DlnaClientRevision> dlnaClientPages=new(StringComparer.Ordinal);
    private readonly SemaphoreSlim dlnaClientActions=new(1,1);
    private const int DlnaPageLimit=256;
    private PrivateMediaOperation? dlnaClientDownload;
    private PrivateMediaDownloadStatus dlnaClientStatus=new();
    internal event Action<DlnaClientPlayLaunch>? DlnaClientPlayRequested;
    private bool DlnaClientAllowed(string root,LocalTheaterBinding binding)
    {
        if(LocalUsers.Locked||Storage.Root!=root||lifetime.IsCancellationRequested||!AllowsNetworkAction("https","fetch"))return false;
        try{return LocalLink.Select(binding.Adapter,binding.AdapterId).Available();}
        catch(Exception error)when(error is IOException or FormatException or System.Net.NetworkInformation.NetworkInformationException){return false;}
    }
    private bool DlnaSavedEndpointCurrent(DlnaClientEntry entry)
    {
        lock(gate)return entry.SavedId==null||state.DlnaSavedLibraries.Any(item=>item.Id==entry.SavedId&&SameDlnaEndpoint(item.Endpoint,entry.Library.Endpoint));
    }
    private bool DlnaClientAllowed(DlnaClientEntry entry)=>
        DlnaSavedEndpointCurrent(entry)&&DlnaClientAllowed(entry.Root,entry.Library.Endpoint.Binding);
    private void CleanDlnaClient()
    {
        var now=DateTimeOffset.UtcNow;
        foreach(var id in dlnaClientLibraries.Where(item=>item.Value.Until<=now||item.Value.Root!=Storage.Root||
            !DlnaSavedEndpointCurrent(item.Value)).Select(item=>item.Key).ToArray())
            dlnaClientLibraries.Remove(id);
        foreach(var id in dlnaClientPages.Where(item=>item.Value.Until<=now||!dlnaClientLibraries.ContainsKey(item.Value.Entry.Library.Id)).Select(item=>item.Key).ToArray())
            dlnaClientPages.Remove(id);
    }
    private DlnaClientEntry GetDlnaClient(string id)
    {
        lock(gate)
        {
            CleanDlnaClient();
            if(!dlnaClientLibraries.TryGetValue(id,out var entry)||!DlnaClientAllowed(entry))
                throw new IOException(I18n.Diagnostic("Re-select the local DLNA library.", "78cc0c7f77d2"));
            return entry;
        }
    }
    public DlnaSavedLibrary[] DlnaSavedLibraries()
    {
        TvLibrary.Require();lock(gate)return state.DlnaSavedLibraries.OrderBy(item=>item.Name,StringComparer.CurrentCultureIgnoreCase).ToArray();
    }
    public static DlnaSavedLibrary[] SavedDlnaLibraries()
    {
        TvLibrary.Require();return Storage.Read().DlnaSavedLibraries.OrderBy(item=>item.Name,StringComparer.CurrentCultureIgnoreCase).ToArray();
    }
    private static bool SameDlnaEndpoint(DlnaClientEndpoint left,DlnaClientEndpoint right)=>
        left.Description==right.Description&&left.Control==right.Control&&left.Service==right.Service&&left.Binding==right.Binding&&
        left.DeviceId==right.DeviceId&&(left.DeviceId!=null||left.Name==right.Name);
    public DlnaSavedLibrary SaveDlnaLibrary(DlnaSaveLibrary request)
    {
        TvLibrary.Require();
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the verified DLNA library store.", "0d6e9e122070"));
        lock(gate)
        {
            var entry=GetDlnaClient(request.Library);var endpoint=entry.Library.Endpoint;
            string name=AirDropProtocol.DisplayName(request.Name,100);
            if(string.IsNullOrWhiteSpace(name))throw new FormatException(I18n.Diagnostic("Enter a name for the library.", "baf8de8a19ea"));
            var previous=state.DlnaSavedLibraries;
            var existing=request.Id==null?previous.FirstOrDefault(item=>SameDlnaEndpoint(item.Endpoint,endpoint)):
                previous.FirstOrDefault(item=>item.Id==request.Id);
            if(request.Id!=null&&existing==null)throw new IOException(I18n.Diagnostic("The stored DLNA library is missing.", "5c104a85eb96"));
            if(existing==null&&previous.Count>=64)throw new IOException(I18n.Diagnostic("There are already 64 DLNA libraries stored.", "593c13887437"));
            if(previous.Any(item=>item.Id!=existing?.Id&&SameDlnaEndpoint(item.Endpoint,endpoint)))
                throw new FormatException(I18n.Diagnostic("This DLNA library is already stored.", "dcef5b329fd5"));
            var result=new DlnaSavedLibrary(existing?.Id??Guid.NewGuid().ToString("N"),name,endpoint,DateTimeOffset.UtcNow);
            state.DlnaSavedLibraries=previous.Where(item=>item.Id!=result.Id).Append(result).ToList();
            try{Storage.Save(state);}catch{state.DlnaSavedLibraries=previous;throw;}
            var savedEntry=entry with{SavedId=result.Id};
            dlnaClientLibraries[entry.Library.Id]=savedEntry;
            foreach(string revision in dlnaClientPages.Where(item=>item.Value.Entry.Library.Id==entry.Library.Id).Select(item=>item.Key).ToArray())
                dlnaClientPages[revision]=dlnaClientPages[revision] with{Entry=savedEntry};
            CleanDlnaClient();
            return result;
        }
    }
    public bool ForgetDlnaLibrary(DlnaOpenLibrary request)
    {
        TvLibrary.Require();
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Remove the stored DLNA library.", "c5d02a3b4ba8"));
        lock(gate)
        {
            var previous=state.DlnaSavedLibraries;
            if(!previous.Any(item=>item.Id==request.Id))return false;
            state.DlnaSavedLibraries=previous.Where(item=>item.Id!=request.Id).ToList();
            try{Storage.Save(state);}catch{state.DlnaSavedLibraries=previous;throw;}
            var removed=previous.Single(item=>item.Id==request.Id);
            foreach(var id in dlnaClientLibraries.Where(item=>SameDlnaEndpoint(item.Value.Library.Endpoint,removed.Endpoint)).Select(item=>item.Key).ToArray())
                dlnaClientLibraries.Remove(id);
            CleanDlnaClient();return true;
        }
    }
    public async Task<DlnaClientLibrary> OpenDlnaLibrary(DlnaOpenLibrary request,CancellationToken token)
    {
        TvLibrary.Require();
        if(offlineFixture||!request.Confirm)throw new FormatException(I18n.Diagnostic("Open the stored DLNA library confirm.", "3e6c4e72ba71"));
        DlnaSavedLibrary saved;string root=Storage.Root;
        lock(gate)saved=state.DlnaSavedLibraries.SingleOrDefault(item=>item.Id==request.Id)??throw new IOException(I18n.Diagnostic("The stored DLNA library is missing.", "5c104a85eb96"));
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);stop.CancelAfter(TimeSpan.FromSeconds(40));
        await dlnaClientActions.WaitAsync(stop.Token).ConfigureAwait(false);
        try{return await OpenDlnaLibraryCore(saved,root,stop.Token).ConfigureAwait(false);}
        finally{dlnaClientActions.Release();}
    }
    private async Task<DlnaClientLibrary> OpenDlnaLibraryCore(DlnaSavedLibrary saved,string root,CancellationToken token)
    {
        var endpoint=saved.Endpoint;
        bool Allowed()=>DlnaClientAllowed(root,endpoint.Binding);
        var current=await DlnaLibraryClient.Describe(new(endpoint.Description,endpoint.Binding,true),Allowed,token).ConfigureAwait(false);
        var approved=current.SingleOrDefault(item=>SameDlnaEndpoint(item,endpoint))??
            throw new IOException(I18n.Diagnostic("The device identity or service endpoint has been changed. Check and save the library again.", "7dd9a8c386d3"));
        string[] search=await DlnaLibraryClient.Capabilities(approved,"GetSearchCapabilities","SearchCaps",Allowed,token).ConfigureAwait(false);
        string[] sort=await DlnaLibraryClient.Capabilities(approved,"GetSortCapabilities","SortCaps",Allowed,token).ConfigureAwait(false);
        lock(gate)
        {
            if(!Allowed()||!state.DlnaSavedLibraries.Contains(saved))throw new IOException("The DLNA release was revoked.");
            CleanDlnaClient();
            if(dlnaClientLibraries.Count>=64)dlnaClientLibraries.Remove(dlnaClientLibraries.MinBy(item=>item.Value.Until).Key);
            var library=new DlnaClientLibrary(Guid.NewGuid().ToString("N"),approved,search,sort);
            dlnaClientLibraries[library.Id]=new(root,library,DateTimeOffset.UtcNow.AddMinutes(30),saved.Id);
            return library;
        }
    }
    public async Task<DlnaClientLibrary[]> ReviewDlnaClient(DlnaClientReview request,CancellationToken token)
    {
        TvLibrary.Require();
        if(offlineFixture||!request.Confirm||request.Binding==null)throw new FormatException(I18n.Diagnostic("Confirm the private DLNA device address.", "d71336baee5f"));
        string root=Storage.Root;
        bool Allowed()=>DlnaClientAllowed(root,request.Binding);
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        stop.CancelAfter(TimeSpan.FromSeconds(25));
        await dlnaClientActions.WaitAsync(stop.Token).ConfigureAwait(false);
        try
        {
            var endpoints=await DlnaLibraryClient.Describe(request,Allowed,stop.Token).ConfigureAwait(false);
            lock(gate)
            {
                TvLibrary.Require(root);
                if(!Allowed())throw new IOException(I18n.Diagnostic("The DLNA release was revoked.", "545d68c6b2b1"));
                CleanDlnaClient();
                var result=new List<DlnaClientLibrary>();
                foreach(var endpoint in endpoints)
                {
                    if(dlnaClientLibraries.Count>=64)dlnaClientLibraries.Remove(dlnaClientLibraries.MinBy(item=>item.Value.Until).Key);
                    var library=new DlnaClientLibrary(Guid.NewGuid().ToString("N"),endpoint,[],[]);
                    dlnaClientLibraries[library.Id]=new(root,library,DateTimeOffset.UtcNow.AddMinutes(30));
                    result.Add(library);
                }
                return result.ToArray();
            }
        }
        finally{dlnaClientActions.Release();}
    }
    public async Task<DlnaClientLibrary> SelectDlnaClient(DlnaClientSelect request,CancellationToken token)
    {
        TvLibrary.Require();
        if(offlineFixture||!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the chosen DLNA library.", "44f245a6ec6c"));
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        stop.CancelAfter(TimeSpan.FromSeconds(40));
        await dlnaClientActions.WaitAsync(stop.Token).ConfigureAwait(false);
        try
        {
            var entry=GetDlnaClient(request.Library);
            bool Allowed()=>DlnaClientAllowed(entry);
            var endpoint=entry.Library.Endpoint;
            var search=await DlnaLibraryClient.Capabilities(endpoint,"GetSearchCapabilities","SearchCaps",Allowed,stop.Token).ConfigureAwait(false);
            var sort=await DlnaLibraryClient.Capabilities(endpoint,"GetSortCapabilities","SortCaps",Allowed,stop.Token).ConfigureAwait(false);
            var library=entry.Library with{SearchFields=search,SortFields=sort};
            lock(gate)
            {
                if(!Allowed()||!dlnaClientLibraries.ContainsKey(library.Id))throw new IOException(I18n.Diagnostic("The DLNA release was revoked.", "545d68c6b2b1"));
                dlnaClientLibraries[library.Id]=entry with{Library=library,Until=DateTimeOffset.UtcNow.AddMinutes(30)};
            }
            return library;
        }
        finally{dlnaClientActions.Release();}
    }
    public async Task<DlnaClientPage> BrowseDlnaClient(DlnaClientBrowse request,CancellationToken token)
    {
        TvLibrary.Require();
        if(offlineFixture||!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the call of the local media catalogue.", "9b92c15bd588"));
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        stop.CancelAfter(TimeSpan.FromSeconds(25));
        await dlnaClientActions.WaitAsync(stop.Token).ConfigureAwait(false);
        try{return await BrowseDlnaClientCore(request,stop.Token).ConfigureAwait(false);}
        finally{dlnaClientActions.Release();}
    }
    private async Task<DlnaClientPage> BrowseDlnaClientCore(DlnaClientBrowse request,CancellationToken token)
    {
        if(request.ExpectedUpdateId is {Length:>64})throw new FormatException(I18n.Diagnostic("Invalid DLNA catalogue version.", "c2bc3e9ab73c"));
        if(!string.IsNullOrEmpty(request.ExpectedUpdateId))
        {
            if(!uint.TryParse(request.ExpectedUpdateId,System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out uint expected))
                throw new FormatException(I18n.Diagnostic("Invalid DLNA catalogue version.", "c2bc3e9ab73c"));
            request=request with{ExpectedUpdateId=expected.ToString(System.Globalization.CultureInfo.InvariantCulture)};
        }
        var entry=GetDlnaClient(request.Library);
        bool Allowed()=>DlnaClientAllowed(entry);
        var page=await DlnaLibraryClient.Browse(entry.Library,request,Allowed,token).ConfigureAwait(false);
        bool changed=!string.IsNullOrWhiteSpace(request.ExpectedUpdateId)&&!string.IsNullOrWhiteSpace(page.UpdateId)&&
            request.ExpectedUpdateId!=page.UpdateId;
        if(changed&&request.Start>0)
        {
            request=request with{Start=0,ExpectedUpdateId=null};
            page=await DlnaLibraryClient.Browse(entry.Library,request,Allowed,token).ConfigureAwait(false);
        }
        request=request with{ExpectedUpdateId=null};
        lock(gate)
        {
            if(!Allowed()||!dlnaClientLibraries.ContainsKey(request.Library))throw new IOException(I18n.Diagnostic("The DLNA release was revoked.", "545d68c6b2b1"));
            CleanDlnaClient();
            if(!string.IsNullOrWhiteSpace(page.UpdateId))
                foreach(string revision in dlnaClientPages.Where(item=>item.Value.Page.Library==request.Library&&
                    item.Value.Page.ObjectId==page.ObjectId&&item.Value.Page.Query==page.Query&&
                    !string.IsNullOrWhiteSpace(item.Value.Page.UpdateId)&&item.Value.Page.UpdateId!=page.UpdateId).Select(item=>item.Key).ToArray())
                    dlnaClientPages.Remove(revision);
            if(dlnaClientPages.Count>=DlnaPageLimit)dlnaClientPages.Remove(dlnaClientPages.MinBy(item=>item.Value.Until).Key);
            entry=entry with{Until=DateTimeOffset.UtcNow.AddMinutes(30)};
            dlnaClientLibraries[request.Library]=entry;
            page=page with{Revision=Guid.NewGuid().ToString("N"),CatalogChanged=changed};
            dlnaClientPages[page.Revision]=new(entry,request,page,DateTimeOffset.UtcNow.AddMinutes(5));
            return page;
        }
    }
    public PrivateMediaDownloadStatus DlnaClientCurrent(){TvLibrary.Require();lock(gate)return dlnaClientStatus;}
    public async Task<DlnaClientVersionStatus> CheckDlnaClientVersion(DlnaClientVersionRequest request,CancellationToken token)
    {
        TvLibrary.Require();
        if(offlineFixture||!request.Confirm||
            request.Expected!=null&&!uint.TryParse(request.Expected,System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out _))
            throw new FormatException(I18n.Diagnostic("Confirm the examination of the selected local DLNA library.", "315971e77db0"));
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        stop.CancelAfter(TimeSpan.FromSeconds(20));
        await dlnaClientActions.WaitAsync(stop.Token).ConfigureAwait(false);
        try
        {
            var entry=GetDlnaClient(request.Library);
            bool Allowed()=>DlnaClientAllowed(entry);
            string current=await DlnaLibraryClient.SystemUpdateId(entry.Library.Endpoint,Allowed,stop.Token).ConfigureAwait(false);
            lock(gate)
            {
                if(!Allowed()||!dlnaClientLibraries.ContainsKey(request.Library))
                    throw new IOException(I18n.Diagnostic("The DLNA release was revoked.", "545d68c6b2b1"));
                dlnaClientLibraries[request.Library]=entry with{Until=DateTimeOffset.UtcNow.AddMinutes(30)};
            }
            return new(request.Library,current,request.Expected!=null&&
                uint.Parse(request.Expected,System.Globalization.CultureInfo.InvariantCulture)!=uint.Parse(current,System.Globalization.CultureInfo.InvariantCulture));
        }
        finally{dlnaClientActions.Release();}
    }
    private (DlnaClientRevision Review,DlnaClientItem Item,DlnaClientResource Resource) DlnaSelection(
        string library,string revision,string objectId,int resourceIndex)
    {
        lock(gate)
        {
            CleanDlnaClient();
            if(!dlnaClientPages.TryGetValue(revision,out var reviewed)||reviewed.Page.Library!=library||
                !DlnaClientAllowed(reviewed.Entry))
                throw new IOException(I18n.Diagnostic("The media page has been changed or expired.", "4789eaf286a3"));
            var item=reviewed.Page.Items.SingleOrDefault(x=>x.Id==objectId&&!x.Container)??throw new FormatException(I18n.Diagnostic("Select a media object.", "c5951b01b5ee"));
            if(resourceIndex<0||resourceIndex>=item.Resources.Length)throw new FormatException(I18n.Diagnostic("Select a media source that is displayed.", "18c53453cacb"));
            return (reviewed,item,item.Resources[resourceIndex]);
        }
    }
    internal DlnaClientPlayLaunch ReviewDlnaClientPlay(DlnaClientPlay request)
    {
        TvLibrary.Require();
        if(offlineFixture||!request.Confirm||request.MaximumBytes is <1 or >1099511627776L)
            throw new FormatException(I18n.Diagnostic("Confirm the selected DLNA playback.", "d3f7c366d55f"));
        var (review,item,resource)=DlnaSelection(request.Library,request.Revision,request.Item,request.Resource);
        long maximum=DlnaLibraryClient.ImageMime(resource.Mime)?Math.Min(request.MaximumBytes,32*1024*1024L):request.MaximumBytes;
        if(!DlnaLibraryClient.Viewable(resource)||resource.Bytes>maximum)
            throw new FormatException(I18n.Diagnostic("Select an available image, audio or video source.", "b0bc7e6e808c"));
        return new(review.Entry.Root,request,item.Name,resource.Mime);
    }
    public bool SubmitDlnaClientPlay(DlnaClientPlay request)
    {
        var launch=ReviewDlnaClientPlay(request);
        var handler=DlnaClientPlayRequested??throw new IOException(I18n.Diagnostic("Open the desktop app for DLNA playback.", "8c56b9e00092"));
        handler(launch);return true;
    }
    internal async Task PlayReviewedDlnaClient(DlnaClientPlayLaunch launch,BroadcastSink sink,CancellationToken token)
    {
        try
        {
            TvLibrary.Require(launch.Root);
            if(launch.Image||ReviewDlnaClientPlay(launch.Request)!=launch)throw new IOException(I18n.Diagnostic("The DLNA playback selection has been changed.", "3593542e8bec"));
            var (review,item,resource)=DlnaSelection(launch.Request.Library,launch.Request.Revision,launch.Request.Item,launch.Request.Resource);
            var entry=review.Entry;
            using var stop=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);stop.CancelAfter(TimeSpan.FromHours(4));
            long nextAdapterCheck=0;bool adapterAvailable=false;
            bool Allowed()
            {
                if(stop.IsCancellationRequested||LocalUsers.Locked||Storage.Root!=entry.Root||!AllowsNetworkAction("https","fetch"))return false;
                long now=Environment.TickCount64;
                if(now>=nextAdapterCheck)
                {
                    adapterAvailable=DlnaClientAllowed(entry);nextAdapterCheck=now+500;
                }
                return adapterAvailable;
            }
            using var preflight=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);preflight.CancelAfter(TimeSpan.FromSeconds(30));
            var fresh=await DlnaLibraryClient.Browse(entry.Library,review.Request,Allowed,preflight.Token).ConfigureAwait(false);
            if(!fresh.Items.Any(x=>x.Id==item.Id&&!x.Container&&x.Resources.Contains(resource)))
                throw new IOException(I18n.Diagnostic("The confirmed medium has been changed.", "8d87e7f414b5"));
            await DlnaLibraryClient.Play(entry.Library.Endpoint,resource,sink,launch.Request.MaximumBytes,Allowed,stop.Token).ConfigureAwait(false);
        }
        finally{sink.Video.Dispose();sink.Audio.Dispose();}
    }
    internal async Task<byte[]> ReadReviewedDlnaImage(DlnaClientPlayLaunch launch,CancellationToken token)
    {
        TvLibrary.Require(launch.Root);
        if(!launch.Image||ReviewDlnaClientPlay(launch.Request)!=launch)throw new IOException(I18n.Diagnostic("The DLNA image selection has been changed.", "81c90871f0d3"));
        var (review,item,resource)=DlnaSelection(launch.Request.Library,launch.Request.Revision,launch.Request.Item,launch.Request.Resource);
        var entry=review.Entry;
        long nextCheck=0;bool adapterAvailable=false;
        bool Allowed()
        {
            if(LocalUsers.Locked||Storage.Root!=entry.Root||!AllowsNetworkAction("https","fetch")||lifetime.IsCancellationRequested)return false;
            long now=Environment.TickCount64;
            if(now>=nextCheck){adapterAvailable=DlnaClientAllowed(entry);nextCheck=now+500;}
            return adapterAvailable;
        }
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);stop.CancelAfter(TimeSpan.FromSeconds(45));
        var fresh=await DlnaLibraryClient.Browse(entry.Library,review.Request,Allowed,stop.Token).ConfigureAwait(false);
        if(!fresh.Items.Any(x=>x.Id==item.Id&&!x.Container&&x.Resources.Contains(resource)))
            throw new IOException(I18n.Diagnostic("The confirmed picture has been changed.", "ccb5582fa826"));
        return await DlnaLibraryClient.ReadImage(entry.Library.Endpoint,resource,launch.Request.MaximumBytes,Allowed,stop.Token).ConfigureAwait(false);
    }
    internal async Task<(byte[] Bytes,string Mime,string Title,string Root)> ReadDlnaClientArtwork(DlnaClientArtworkRequest request,CancellationToken token)
    {
        TvLibrary.Require();
        if(offlineFixture||!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the selected DLNA cover.", "d489aaba9d6b"));
        DlnaClientRevision review;DlnaClientItem item;
        lock(gate)
        {
            CleanDlnaClient();
            if(!dlnaClientPages.TryGetValue(request.Revision,out var found)||found.Page.Library!=request.Library||
                !DlnaClientAllowed(found.Entry))throw new IOException(I18n.Diagnostic("The media page has been changed or expired.", "4789eaf286a3"));
            review=found;item=review.Page.Items.SingleOrDefault(entry=>entry.Id==request.Item&&entry.ArtworkUrl!=null)??
                throw new FormatException(I18n.Diagnostic("Select a media object with the cover displayed.", "e602b2983ee5"));
        }
        var entry=review.Entry;
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        stop.CancelAfter(TimeSpan.FromSeconds(45));
        long nextCheck=0;bool adapterAvailable=false;
        bool Allowed()
        {
            if(stop.IsCancellationRequested||LocalUsers.Locked||Storage.Root!=entry.Root||!AllowsNetworkAction("https","fetch")||
                !DlnaSavedEndpointCurrent(entry))return false;
            long now=Environment.TickCount64;
            if(now>=nextCheck){adapterAvailable=DlnaClientAllowed(entry);nextCheck=now+500;}
            return adapterAvailable;
        }
        var fresh=await DlnaLibraryClient.Browse(entry.Library,review.Request,Allowed,stop.Token).ConfigureAwait(false);
        if(!fresh.Items.Any(candidate=>candidate.Id==item.Id&&candidate.ArtworkUrl==item.ArtworkUrl))
            throw new IOException(I18n.Diagnostic("The confirmed cover has been changed.", "e69583769923"));
        var result=await DlnaLibraryClient.ReadArtwork(entry.Library.Endpoint,item.ArtworkUrl!,Allowed,stop.Token).ConfigureAwait(false);
        if(!Allowed())throw new IOException(I18n.Diagnostic("The DLNA cover retrieval has been revoked.", "4e584df98f96"));
        return(result.Bytes,result.Mime,item.Name,entry.Root);
    }
    public async Task<DlnaClientArtworkResult> ExportDlnaClientArtwork(DlnaClientArtworkRequest request,CancellationToken token)
    {
        var result=await ReadDlnaClientArtwork(request,token).ConfigureAwait(false);
        string hash=ContentFiles.Hex(System.Security.Cryptography.SHA256.HashData(result.Bytes));
        string? saved=null;
        if(request.Output!=null)
        {
            TvLibrary.Require(result.Root);token.ThrowIfCancellationRequested();
            string target=LocalShareFiles.ValidateVolumePath(request.Output);
            string directory=LocalShareFiles.ValidateLocalOutputDirectory(Path.GetDirectoryName(target)!);
            string name=LocalSendProtocol.FileName(Path.GetFileName(target));
            string extension=Path.GetExtension(name).ToLowerInvariant();
            bool matches=result.Mime.ToLowerInvariant() switch
            {
                "image/jpeg" or "image/jpg"=>extension is ".jpg" or ".jpeg","image/png"=>extension==".png",
                "image/bmp" or "image/x-ms-bmp"=>extension==".bmp",_=>false
            };
            if(!matches||!Directory.Exists(directory)||File.Exists(target)||Directory.Exists(target))
                throw new FormatException(I18n.Diagnostic("Select a new local cover destination with the appropriate file extension.", "2a3c02e7956d"));
            string id=Guid.NewGuid().ToString("N"),staging=Path.Combine(directory,".mtdl-dlna-artwork-"+id+".part");
            bool created=false;
            try
            {
                await using(var file=new FileStream(staging,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,FileOptions.Asynchronous))
                {
                    created=true;
                    await file.WriteAsync(result.Bytes,token).ConfigureAwait(false);
                }
                TvLibrary.Require(result.Root);token.ThrowIfCancellationRequested();
                var receipt=PublishPrivateReceivedFile(result.Root,directory,staging,new(id,name,result.Bytes.Length,result.Mime,null),
                    hash,null,"dlna","DLNA-Cover",token);
                saved=Path.Combine(directory,receipt.Name);
            }
            finally{try{if(created&&File.Exists(staging))File.Delete(staging);}catch(IOException){}catch(UnauthorizedAccessException){}}
        }
        return new(request.Library,request.Item,result.Mime,result.Bytes.Length,hash,saved);
    }
    public PrivateMediaDownloadStatus StartDlnaClientDownload(DlnaClientDownload request)
    {
        TvLibrary.Require();
        if(offlineFixture||!request.Confirm||request.MaximumBytes is <1 or >1099511627776L)
            throw new FormatException(I18n.Diagnostic("Confirm the selected DLNA file retrieval and size limit.", "ef88c79c2462"));
        lock(gate)
        {
            var (reviewed,item,resource)=DlnaSelection(request.Library,request.Revision,request.Item,request.Resource);
            if(resource.Bytes>request.MaximumBytes)throw new IOException(I18n.Diagnostic("The media source exceeds the size limit.", "d489aa118375"));
            string name=LocalSendProtocol.FileName(request.FileName);
            string directory=LocalShareFiles.ValidateLocalOutputDirectory(request.Directory);
            if(!Directory.Exists(directory)||new DriveInfo(Path.GetPathRoot(directory)!).AvailableFreeSpace<
                (resource.Bytes??Math.Min(request.MaximumBytes,32*1024*1024L)))throw new IOException(I18n.Diagnostic("Receiving folder or free memory is missing.", "1c79301b6d5f"));
            if(dlnaClientDownload!=null)throw new IOException(I18n.Diagnostic("A DLNA file retrieval is already running.", "e0a9b87637aa"));
            var stop=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);stop.CancelAfter(TimeSpan.FromHours(4));
            var operation=new PrivateMediaOperation(Guid.NewGuid().ToString("N"),stop);
            dlnaClientDownload=operation;
            dlnaClientStatus=new(operation.Id,"connecting",request.Library,name,Total:resource.Bytes);
            operation.Work=Task.Run(()=>RunDlnaClientDownload(operation,reviewed,item.Id,resource,name,directory,request.MaximumBytes));
            return dlnaClientStatus;
        }
    }
    private async Task RunDlnaClientDownload(PrivateMediaOperation operation,DlnaClientRevision reviewed,string objectId,
        DlnaClientResource resource,string name,string directory,long maximum)
    {
        string staging=Path.Combine(directory,".mtdl-dlna-"+operation.Id+".part");
        var entry=reviewed.Entry;var token=operation.Stop.Token;
        long lastAdapterCheck=long.MinValue;bool adapterAvailable=false;
        bool Allowed()
        {
            if(token.IsCancellationRequested||LocalUsers.Locked||Storage.Root!=entry.Root||!AllowsNetworkAction("https","fetch"))return false;
            long now=Environment.TickCount64;
            if(lastAdapterCheck==long.MinValue||now-lastAdapterCheck>=500)
            {
                adapterAvailable=DlnaClientAllowed(entry);
                lastAdapterCheck=now;
            }
            return adapterAvailable;
        }
        string stage="failed";string? issue=null;
        try
        {
            using var preflight=CancellationTokenSource.CreateLinkedTokenSource(token);preflight.CancelAfter(TimeSpan.FromSeconds(30));
            var fresh=await DlnaLibraryClient.Browse(entry.Library,reviewed.Request,Allowed,preflight.Token).ConfigureAwait(false);
            if(!fresh.Items.Any(x=>x.Id==objectId&&!x.Container&&x.Resources.Contains(resource)))
                throw new IOException(I18n.Diagnostic("The confirmed medium has been changed.", "8d87e7f414b5"));
            if(!Allowed()||LocalShareFiles.ValidateLocalOutputDirectory(directory)!=directory)
                throw new IOException(I18n.Diagnostic("DLNA file retrieval has been revoked.", "0383ba9a626e"));
            var result=await DlnaLibraryClient.Download(entry.Library.Endpoint,resource,staging,maximum,Allowed,(bytes,total)=>
            {
                lock(gate)if(dlnaClientDownload==operation)dlnaClientStatus=dlnaClientStatus with{State="downloading",Bytes=bytes,Total=total};
            },token).ConfigureAwait(false);
            if(!DlnaClientAllowed(entry))throw new IOException(I18n.Diagnostic("The local DLNA connection was revoked.", "18424ec54a70"));
            var published=PublishPrivateReceivedFile(entry.Root,directory,staging,new(operation.Id,name,result.Bytes,resource.Mime,null),
                result.Hash,null,"dlna","DLNA library",token);
            lock(gate)if(dlnaClientDownload==operation)dlnaClientStatus=dlnaClientStatus with{Name=published.Name,Bytes=result.Bytes,Total=result.Bytes};
            stage=published.State=="received"?"completed":"saved-unindexed";
        }
        catch(OperationCanceledException){stage="cancelled";issue="DLNA file retrieval has ended.";}
        catch(Exception error)when(error is not OutOfMemoryException){issue=TvLibrary.Title(error.Message,180);}
        finally
        {
            try{if(File.Exists(staging))File.Delete(staging);}catch(IOException){}catch(UnauthorizedAccessException){}
            lock(gate)if(dlnaClientDownload==operation){dlnaClientStatus=dlnaClientStatus with{State=stage,Issue=issue};dlnaClientDownload=null;}
            operation.Stop.Dispose();
        }
    }
    public bool StopDlnaClientDownload(PrivateMediaDownloadStop request)
    {
        TvLibrary.Require();if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm to cancel DLNA file retrieval.", "0eca595cc2a3"));
        PrivateMediaOperation? operation;lock(gate)operation=dlnaClientDownload?.Id==request.Id?dlnaClientDownload:null;
        if(operation==null)return false;
        try{operation.Stop.Cancel();return true;}catch(ObjectDisposedException){return false;}
    }
    private async Task FinishDlnaClient()
    {
        Task? work;lock(gate)work=dlnaClientDownload?.Work;
        if(work!=null)await work.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await dlnaClientActions.WaitAsync().ConfigureAwait(false);
        try{lock(gate){dlnaClientPages.Clear();dlnaClientLibraries.Clear();}}
        finally{dlnaClientActions.Release();}
    }
}
